// ---------------------------------------------------------------------------
// FilterWindow.cs —— "筛选删除"主窗口（UGUI，独立 Overlay Canvas）
// 结构：blocker(吃点击) → 面板(圆角深底) = 标题行 + 搜索行 + 可滚动建筑列表 + 底部操作行
// 行为：
//   - 打开时后台并行扫描当前星球 entityPool，按 ItemProto 分组统计数量
//   - 点击行 = 选中/取消该建筑类型（橙色高亮）
//   - "拆除所选" → 主线程分帧泵逐个拆解（两种模式）：
//     2.0.0 全拆模式：列表类型全选 → UX助手"初始化行星"同款直拆（不收集目标，
//     直通 entityPool 逐体推进），但仍做完整聚合返还（物流站货+机器内容+建筑本体）。
//     筛选模式：并行收集所选类型目标 → 队列泵。
//     两者执行步都是快速三件套 Before/Remove(true)/On + 组件级内容直调
//     （绕过原版 TakeBackItemsInEntity 包装器的 GC.Collect 风暴——大批量拆
//     仓库/物流站时的卡顿主源），物资按类型聚合入包，不销毁任何玩家物资；
//     可在配置关掉（聚合返还=false）退回原版 DoDismantleObject 逐对象路径；
//     聚合通道异常时自动熔断回退，物资不丢（待写队列会安全落袋）。
//   - 窗口打开期间置 VFInput.inputing/onGUI/onGUIOperate 屏蔽游戏输入（经验文档成熟方案）
//   - ESC / 点遮罩 / 点关闭 关窗；离开星球、建设面板关闭、游戏退出 自动收起
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    internal class RowData
    {
        public int protoId;
        public string name;
        public int count;
        public bool selected;
        public Sprite icon;
    }

    internal class RowUI
    {
        public Image bg;
        public FdHover hover;
        public RowData data;
    }

    internal class FilterWindow
    {
        // ---- 布局常量（窗口像素尺寸，y 向下）----
        private const float W = 560f, H = 470f;
        private const float HeaderH = 44f;
        private const float SearchY = 50f, SearchH = 30f;
        private const float ListY = 88f, ListH = 300f;
        private const float RowH = 34f, RowGap = 4f;
        private const int Columns = 4;                        // 每行 4 种建筑（用户指定）
        private const float CellGapX = 6f;
        private const float FooterY = 398f, FooterBtnH = 30f;
        private const int MaxVisibleRows = 400;

        // ---- 静态门面 ----
        private static FilterWindow _s;                    // 单例（非 Mono，由 FdPlugin.Update 驱动）
        private static Font _font;
        private static Sprite _winBg, _rowBg, _pillBg;

        private RectTransform _canvas;
        private RectTransform _window;
        private Image _blocker;               // 全屏遮罩：开窗时吃游戏点击，关窗必须一起隐藏（否则全游戏点不动）
        private RectTransform _content;
        private Text _title, _summary, _progress;
        private Button _btnSelectAll, _btnClear, _btnClose, _btnDemolish;
        private Image _btnDemolishImg;
        private Text _btnDemolishLabel;
        private InputField _searchInput;
        private ScrollRect _scroll;

        private readonly List<RowData> _rows = new List<RowData>(64);
        private readonly List<RowUI> _rowUIs = new List<RowUI>(64);
        private readonly HashSet<int> _selected = new HashSet<int>();

        private bool _open;
        private int _planetId = -999;
        private string _planetName = "";
        private string _search = "";
        private float _searchDebounce;
        private bool _searchDirty;

        // 扫描任务（后台线程只算数量，名字/图标主线程查 LDB）
        private volatile bool _scanRunning;
        private volatile bool _scanDone;
        private Dictionary<int, int> _scanResult;
        private PlanetFactory _scanFactory;
        private string _scanError;

        // 拆除泵（主线程）
        private readonly Queue<int> _pending = new Queue<int>();
        private int _pendingTotal, _pendingDone, _pendingFailed;
        private int _demolishPlanetId = -1;   // 拆除目标所属星球：换星球必须中止，防 objId 撞新星球的实体
        private bool _demolishRunning;
        private readonly FdRefundAggregator _agg = new FdRefundAggregator();   // 1.6.0 聚合返还器
        // 4.2.72：熔断丝由 static 改成实例字段。原 static 版置位后进程内永不复位（Shutdown/Close/
        // AbortDemolish/BeginDemolish/换星球都不清），一次熔断 = 本进程所有存档恒走逐对象返还，
        // 静默性能回退。实例字段 + BeginDemolish 开头清零，熔断只影响当前这次任务。
        private bool _aggBroken;
        // 4.2.72：拆除完成文案暂存。完成帧把结果存这里、不直接写 _progress——否则紧接着的 KickScan
        // 同步把进度改成"统计中…"，扫描落地后 ApplyScanIfDone 再写"没有可拆建筑"/空串，玩家永远
        // 看不到拆除数量/返还统计。改由 ApplyScanIfDone 把这句补显示出来。
        private string _pendingResultText;
        private int _pumpFrames;                                               // 1.7.0 极速模式：泵已运行帧数（落袋/文字降频用）
        private bool _uxMode;                                                  // 2.0.0 全拆模式（全选=UX助手初始化同款+完整返还）
        private int _uxCursor;                                                 // 全拆模式：entityPool 游标（1 起步）
        private readonly HashSet<int> _beltPathsSeen = new HashSet<int>();     // 2.3.1 皮带货物按路径聚合（同路径多段只扫一次）
        private int _uxPhase;                                                  // 2.2.0 全拆阶段：0=普通建筑 1=仓储类收尾 2=传送带最后

        // ================= 静态门面 =================

        internal static bool HasSelection { get { return _s != null && _s._selected.Count > 0; } }
        internal static bool IsBusy { get { return _s != null && _s._demolishRunning; } }
        internal static bool IsOpen { get { return _s != null && _s._open; } }

        /// <summary>搜索框正在输入中（热键轮询用它让路，避免打字触发开关键）。</summary>
        internal static bool SearchFocused()
        {
            return _s != null && _s._open && _s._searchInput != null && _s._searchInput.isFocused;
        }

        internal static void ToggleOpen()
        {
            Ensure();
            if (_s._open) _s.Close();
            else _s.Open();
        }

        internal static void OnBuildMenuClosed()
        {
            if (_s != null && _s._open) _s.Close();
        }

        internal static void Shutdown()
        {
            if (_s == null) return;
            _s.Close();
            try { _s._agg.SafeFlush(); } catch { }   // 退出/热重载前：已拆未落袋的物资最后冲一次背包
            if (_s._canvas != null) UnityEngine.Object.Destroy(_s._canvas.gameObject);
            _s = null;
        }

        /// <summary>FdPlugin.Update 每帧驱动。</summary>
        internal static void TickStatic()
        {
            if (_s != null) _s.Tick();
        }

        private static void Ensure()
        {
            if (_s != null) return;
            _s = new FilterWindow();
        }

        /// <summary>共享中文字体（FilterButtonController 的小标签也用它）。统一走 UguiHost 三层降级 + 存活自愈。</summary>
        internal static Font SharedFont { get { Ensure(); EnsureFont(); return _font; } }

        // ================= 生命周期 =================

        private FilterWindow()
        {
            EnsureFont();
            EnsureSprites();
            UguiHost.OnFontRebuilt(OnSharedFontRebuilt);   // 共享字体重建时把自己的 Text 一并重挂
        }

        private static void EnsureFont()
        {
            if (_font != null) return;
            Font f = UguiHost.SharedFont();                // 三层降级 + 字形探针由 UguiHost 统一处理
            if (f != null) _font = f;
        }

        /// <summary>UguiHost 字体重建广播：换字体 + 重挂本窗口 Canvas 下全部 Text（含已打开窗口的旧 Text）。</summary>
        private static void OnSharedFontRebuilt()
        {
            _font = null;
            Font f = UguiHost.SharedFont();
            if (f == null) return;
            _font = f;
            try
            {
                if (_s != null && _s._canvas != null)
                {
                    Text[] ts = _s._canvas.GetComponentsInChildren<Text>(true);
                    for (int i = 0; i < ts.Length; i++) ts[i].font = f;
                }
            }
            catch (Exception ex) { FdPlugin.Error("筛选窗口重挂字体失败：" + ex.Message); }
        }

        private static void EnsureSprites()
        {
            if (_winBg != null) return;
            _winBg = UguiKit.SpriteFrom(UguiKit.GenRounded(64, 64, 10f,
                new Color(1f, 1f, 1f, 1f), new Color(0f, 0f, 0f, 0f), 0f), new Vector4(14f, 14f, 14f, 14f));
            _rowBg = UguiKit.SpriteFrom(UguiKit.GenRounded(64, 64, 7f,
                new Color(1f, 1f, 1f, 1f), new Color(0f, 0f, 0f, 0f), 0f), new Vector4(10f, 10f, 10f, 10f));
            _pillBg = _rowBg;
        }

        private void Open()
        {
            if (!EnsureCanvas()) return;
            PlanetData p = SafeLocalPlanet();
            int pid = p != null ? p.id : -1;
            if (pid != _planetId || _rows.Count == 0)
            {
                _planetId = pid;
                _planetName = p != null && !string.IsNullOrEmpty(p.name) ? p.name : L10n.T("未知星球", "Unknown planet");
                _selected.Clear();
                KickScan();
            }
            if (_searchInput != null && (_searchInput.text ?? "") != _search) _searchInput.text = _search;
            UguiKit.SetText(_title, L10n.T("筛选删除", "Filter Demolish") + " · " + _planetName);
            UpdateDemolishLabel();
            UpdateSummary();
            if (_blocker != null) UguiKit.SetOn(_blocker, true);
            UguiKit.SetOn(_window.gameObject, true);
            _open = true;
        }

        private void Close()
        {
            _open = false;
            if (_window != null) UguiKit.SetOn(_window.gameObject, false);
            if (_blocker != null) UguiKit.SetOn(_blocker, false);   // 关键：遮罩必须一起关，否则全游戏点不动
            if (_searchInput != null && EventSystemSafeCurrent() != null && _searchInput.isFocused)
                _searchInput.DeactivateInputField();
        }

        private static UnityEngine.EventSystems.EventSystem EventSystemSafeCurrent()
        {
            try { return UnityEngine.EventSystems.EventSystem.current; } catch { return null; }
        }

        // ================= 每帧 =================

        private void Tick()
        {
            UguiKit.TickBounce();

            bool gameOn = GameMain.instance != null && GameMain.data != null;
            if (!gameOn)
            {
                AbortDemolish();
                if (_open) Close();
                return;
            }

            // 星球追踪（无论窗口开否）：换星球 = 中止拆除 + 清选择（防 objId 落到新星球的实体上）
            PlanetData p = SafeLocalPlanet();
            int pid = p != null ? p.id : -1;
            if (pid != _planetId)
            {
                _planetId = pid;
                _planetName = p != null && !string.IsNullOrEmpty(p.name) ? p.name : L10n.T("未知星球", "Unknown planet");
                _selected.Clear();
                AbortDemolish();
                if (_open) { KickScan(); Close(); }
                else _rows.Clear();
            }

            // 拆除泵：窗口关着也继续拆（关窗不中断任务）
            PumpDemolish();

            if (!_open) return;
            if (_window == null) { _open = false; return; }   // Canvas 被销毁：回到关闭态

            UIBuildMenu bm = SafeBuildMenu();
            if (bm == null || !bm.gameObject.activeInHierarchy) { Close(); return; }

            // 屏蔽游戏输入（经验文档成熟方案：inputing 让移动/数字键/快捷键全部让路）
            // ★ v3.3.7 注：本窗口是模态窗口——开窗期间全屏 Blocker 已挡掉一切世界点击，
            //   所以这里无条件 inputing 是“模态”语义的一部分（与官方全屏 UI 打字一致），
            //   不属于“窗口开着却压死世界操作”的红线场景；关窗即恢复（每帧重算，无残留）。
            VFInput.inputing = true;
            VFInput.onGUI = true;
            VFInput.onGUIOperate = true;

            if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; }

            // 搜索去抖
            if (_searchDirty)
            {
                _searchDebounce -= Time.unscaledDeltaTime;
                if (_searchDebounce <= 0f) { _searchDirty = false; ApplyFilter(); }
            }

            ApplyScanIfDone();
        }

        // ================= 扫描 =================

        private void KickScan()
        {
            PlanetData p = SafeLocalPlanet();
            PlanetFactory f = p != null ? p.factory : null;
            if (f == null)
            {
                _rows.Clear();
                RebuildList();
                UpdateSummary();
                // 4.2.72：完成文案优先（拆除后星球可能已空，无 factory 也要能显示统计）
                UguiKit.SetText(_progress, TakePendingResult(L10n.T("当前星球没有可拆除的建筑。", "No demolishable buildings on this planet.")));
                return;
            }
            if (_scanRunning) return;
            _scanRunning = true;
            _scanDone = false;
            _scanError = null;
            _scanFactory = f;
            bool parallel = FdPlugin.CfgParallelScan != null && FdPlugin.CfgParallelScan.Value;
            // 4.2.72：这里的"统计中…"会覆盖完成帧刚写的进度；完成文案已暂存在 _pendingResultText，
            // 由 ApplyScanIfDone 在扫描落地后补显示（不再被这句吞掉）。
            UguiKit.SetText(_progress, L10n.T("统计中…（多线程）", "Scanning… (multithreaded)"));
            PlanetFactory factory = f;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Dictionary<int, int> r = null;
                string err = null;
                try { r = DemolishEngine.ScanCounts(factory, parallel); }
                catch (Exception ex) { err = ex.Message; }
                _scanResult = r;
                _scanError = err;
                _scanDone = true;
            });
        }

        private void ApplyScanIfDone()
        {
            if (!_scanDone) return;
            _scanDone = false;
            _scanRunning = false;

            // 跨星球防护（P1）：结果属于别的星球（扫描期间飞走了）→ 作废并按当前星球重扫，
            // 否则旧星球列表会套进新星球的窗口，全选+拆除会误拆另一星球的同名建筑
            PlanetFactory curFactory = null;
            try
            {
                PlanetData cp = SafeLocalPlanet();
                curFactory = cp != null ? cp.factory : null;
            }
            catch { }
            if (_scanFactory != null && _scanFactory != curFactory)
            {
                // 结果属于别的星球（扫描期间切了星球）→ 作废重扫，防旧列表套进新星球
                _scanResult = null;
                KickScan();
                return;
            }

            if (_scanError != null)
            {
                FdPlugin.Warn("扫描失败：" + _scanError);
                _pendingResultText = null;   // 4.2.72：扫描失败时进度行只放错误，完成文案丢弃（日志已留痕）
                UguiKit.SetText(_progress, L10n.T("统计失败：", "Scan failed: ") + _scanError);
                return;
            }
            Dictionary<int, int> counts = _scanResult ?? new Dictionary<int, int>();
            _scanResult = null;

            _rows.Clear();
            foreach (var kv in counts)
            {
                ItemProto proto = LDB.items.Select(kv.Key);
                if (proto == null) continue;
                RowData rd = new RowData();
                rd.protoId = kv.Key;
                rd.name = proto.name ?? ("#" + kv.Key);
                rd.count = kv.Value;
                rd.selected = _selected.Contains(kv.Key);
                try { rd.icon = proto.iconSprite; } catch { rd.icon = null; }
                _rows.Add(rd);
            }
            _rows.Sort((a, b) =>
            {
                int c = b.count.CompareTo(a.count);
                if (c != 0) return c;
                return string.CompareOrdinal(a.name, b.name);
            });

            // 清掉已消失的类型选择
            _selected.RemoveWhere(id =>
            {
                for (int i = 0; i < _rows.Count; i++)
                    if (_rows[i].protoId == id) return false;
                return true;
            });

            RebuildList();
            UpdateSummary();
            UpdateDemolishLabel();
            // 4.2.72：待显示的拆除完成文案优先（完成帧→KickScan→这里），没有再按原逻辑写
            if (_rows.Count == 0)
                UguiKit.SetText(_progress, TakePendingResult(L10n.T("当前星球没有可拆除的建筑。", "No demolishable buildings on this planet.")));
            else
                UguiKit.SetText(_progress, TakePendingResult(""));
        }

        /// <summary>4.2.72：取走待显示的完成文案（取一次即清空），没有则返回 fallback。
        /// 用于"完成帧写文案 → 同帧 KickScan 改写进度 → 扫描落地补显示"这条链路。</summary>
        private string TakePendingResult(string fallback)
        {
            string s = _pendingResultText;
            if (string.IsNullOrEmpty(s)) return fallback;
            _pendingResultText = null;
            return s;
        }

        // ================= 拆除泵 =================

        private void BeginDemolish()
        {
            if (_demolishRunning || _selected.Count == 0) return;
            // 4.2.72：每次新任务开头清熔断丝与上次残留的完成文案——熔断/结果文案不跨任务累积，
            // 换星球/中止/重开都能重新尝试聚合返还、且不会把旧统计显示成新结果。
            _aggBroken = false;
            _pendingResultText = null;
            PlanetData p = SafeLocalPlanet();
            PlanetFactory f = p != null ? p.factory : null;
            if (f == null) { UguiKit.SetText(_progress, L10n.T("当前星球没有可拆除的建筑。", "No demolishable buildings on this planet.")); return; }

            // 2.0.0 全拆模式：勾选了列表里全部类型 → UX助手"初始化行星"同款方案
            // （直通 entityPool 逐体拆，不收集目标、不走筛选引擎），但仍做完整聚合返还。
            if (IsFullSelection())
            {
                EntityData[] pool = f.entityPool;
                int count = 0;
                int limit = Math.Min(f.entityCursor, pool.Length);
                for (int i = 1; i < limit; i++)
                    if (pool[i].id != 0) count++;
                if (count == 0) { UguiKit.SetText(_progress, L10n.T("当前星球没有可拆除的建筑。", "No demolishable buildings on this planet.")); return; }

                _uxMode = true;
                _uxCursor = 1;
                _uxPhase = 0;
                _beltPathsSeen.Clear();
                _pending.Clear();
                _pendingTotal = count;
                _pendingDone = 0;
                _pendingFailed = 0;
                _agg.ResetJob();
                _pumpFrames = 0;
                _demolishRunning = true;
                _demolishPlanetId = p.id;
                SetActionButtonsEnabled(false);
                UpdateDemolishLabel();
                FdPlugin.Info("全拆模式开始（UX助手初始化同款+完整返还）：" + count + " 个实体。");
                return;
            }

            _uxMode = false;
            _uxPhase = 0;
            _beltPathsSeen.Clear();
            HashSet<int> filter = new HashSet<int>(_selected);
            bool parallel = FdPlugin.CfgParallelScan != null && FdPlugin.CfgParallelScan.Value;
            List<int> targets = DemolishEngine.CollectTargets(f, filter, parallel);
            if (targets.Count == 0) { UguiKit.SetText(_progress, L10n.T("选中的类型在星球上没有实例。", "Selected types have no instances on this planet.")); return; }

            _pending.Clear();
            // 2.2.0 队列按 [普通建筑 → 仓储类 → 传送带] 三桶重排——普通建筑轻快，
            // 仓储类（物流塔/箱子/储罐/配送器）内容盘点最重集中在收尾，传送带数量最大放最后扫尾。
            EntityData[] tpool = f.entityPool;
            for (int phase = 0; phase <= 2; phase++)
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    int id = targets[i];
                    if (id <= 0 || id >= tpool.Length)
                    {
                        if (phase == 0) _pending.Enqueue(id);   // 越界防御：按普通阶段入队
                        continue;
                    }
                    if (PhaseOf(tpool[id]) == phase) _pending.Enqueue(id);
                }
            }
            _pendingTotal = targets.Count;
            _pendingDone = 0;
            _pendingFailed = 0;
            _agg.ResetJob();
            _pumpFrames = 0;
            _demolishRunning = true;
            _demolishPlanetId = p.id;
            SetActionButtonsEnabled(false);
            UpdateDemolishLabel();
            FdPlugin.Info("批量拆除开始：" + _pendingTotal + " 个目标（"
                + (UseAggregate() ? "聚合返还" : "原版逐对象返还")
                + (UseTurbo() ? "，极速模式" : "") + "）。");
        }

        /// <summary>2.0.0 全拆判定：当前列表里的类型全部被勾选（含"全选"按钮）→ 视为
        /// "清空星球"，走 UX助手初始化同款直拆方案。
        /// 4.6.2 安全修正：_rows 为空（扫描未完成/未跑）时绝不能判定全拆——否则任何
        /// 早期选择都会被当成"清空星球"直接全拆（实测：rows 未落地时选 1 类也会拆光全星球）。</summary>
        private bool IsFullSelection()
        {
            return _rows.Count > 0 && _selected.Count >= _rows.Count;
        }

        /// <summary>1.7.0 极速模式：牺牲帧率换吞吐（十万级拆除用）。默认开——
        /// 只在任务深队列时才真正消耗大预算，少量拆除完全不受影响。</summary>
        private static bool UseTurbo()
        {
            return FdPlugin.CfgTurbo == null || FdPlugin.CfgTurbo.Value;
        }

        /// <summary>1.6.0：是否走聚合返还路径（配置开关 + 熔断丝状态）。
        /// 4.2.72：改实例方法——熔断丝是实例字段（每次任务开头复位），不再整局残留。</summary>
        private bool UseAggregate()
        {
            return !_aggBroken &&
                   (FdPlugin.CfgAggregateRefund == null || FdPlugin.CfgAggregateRefund.Value);
        }

        private void AbortDemolish()
        {
            if (!_demolishRunning) return;
            _demolishRunning = false;
            _demolishPlanetId = -1;
            _uxMode = false;
            _uxCursor = 0;
            _uxPhase = 0;
            _beltPathsSeen.Clear();
            _pending.Clear();
            _pendingResultText = null;   // 4.2.72：中止后不再补显示这次任务的完成文案（任务已作废）
            if (_agg.HasPending)
            {
                _agg.SafeFlush();   // 已拆掉的实体物资必须落袋，中止也不能丢
                FdPlugin.Info("拆除中止：待返还物资已安全入包（累计 " + _agg.TotalCount + " 件）。");
            }
            SetActionButtonsEnabled(true);
            UpdateDemolishLabel();
        }

        private void PumpDemolish()
        {
            if (!_demolishRunning) return;
            if (GameMain.isPaused) return;                   // 暂停时不动游戏状态（GameMain.isPaused 为静态属性）

            PlanetData p = SafeLocalPlanet();
            if (p == null || p.id != _demolishPlanetId)
            {
                AbortDemolish();
                UguiKit.SetText(_progress, "");
                if (p != null) FdPlugin.Warn("拆除中止：目标星球已变化。");
                return;
            }

            PlayerAction_Build ab = GetActionBuild();
            PlanetFactory f = p.factory;
            if (ab == null || f == null) { AbortDemolish(); UguiKit.SetText(_progress, L10n.T("拆除中止：找不到玩家建造动作。", "Aborted: player build action not found.")); return; }

            bool turbo = UseTurbo();
            int batch = turbo
                ? (FdPlugin.CfgTurboBatch != null && FdPlugin.CfgTurboBatch.Value > 0
                    ? FdPlugin.CfgTurboBatch.Value : 4000)
                : (FdPlugin.CfgBatchPerFrame != null && FdPlugin.CfgBatchPerFrame.Value > 0
                    ? FdPlugin.CfgBatchPerFrame.Value : 1000);
            float budgetMs = turbo
                ? (FdPlugin.CfgTurboBudget != null && FdPlugin.CfgTurboBudget.Value > 0.5f
                    ? FdPlugin.CfgTurboBudget.Value : 45f)
                : (FdPlugin.CfgMsPerFrame != null && FdPlugin.CfgMsPerFrame.Value > 0.5f
                    ? FdPlugin.CfgMsPerFrame.Value : 6f);
            EntityData[] pool = f.entityPool;

            // 时间预算泵：每帧最多消耗 budgetMs 毫秒做拆除，到时立即让出——
            // 游戏拆除必须主线程（Unity 对象/工厂状态），多线程不可行，但恒定帧耗时=不卡顿。
            // 1.7.0 极速模式：预算放大到 ~45ms/帧（帧率会掉，拆完自动恢复），计时采样和
            // 进度文字/物资落袋都降频，把每帧开销全让给真正的拆除调用。长痛不如短痛。
            long budgetTicks = (long)(budgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            int done = 0;
            int sampleMask = turbo ? 63 : 7;   // 每 N 个对象才看一次表：极速 64、普通 8
            _pumpFrames++;

            // 2.0.0 全拆模式：不经过目标队列，直接从 entityPool 游标逐体推进——
            // 空位（id==0）零成本跳过，与 UXAssist DismantleAll 的遍历方式一致。
            // 2.2.0 三阶段：阶段0 普通建筑 → 阶段1 仓储类（物流塔/箱子，实测卡顿最重）
            // → 阶段2 传送带最后统一扫尾（数量最大）。
            int uxLimit = _uxMode ? Math.Min(f.entityCursor, pool.Length) : 0;
            if (_uxMode)
            {
                int skips = 0;
                while (done < batch && _uxCursor < uxLimit)
                {
                    int objId = _uxCursor++;
                    EntityData ed = pool[objId];
                    // 空位/阶段过滤跳过不计 done → 原实现整段跳过期间不看表，大基地换阶段时
                    // 单帧可整遍扫池。每 256 次跳过看一次表，超预算立即让帧（游标可跨帧续扫）。
                    if (ed.id == 0) { if (SkipBudgetExceeded(++skips, start, budgetTicks)) break; continue; }  // 空位：已拆/从未使用
                    if (PhaseOf(ed) != _uxPhase) { if (SkipBudgetExceeded(++skips, start, budgetTicks)) break; continue; }  // 阶段过滤：普通→仓储→传送带
                    done++;
                    _pendingDone++;
                    bool ok;
                    try
                    {
                        ok = UseAggregate()
                            ? DemolishBatchStep(f, ab, objId)   // 全拆：聚合返还（物流站货+机器内容+建筑本体）
                            : ab.DoDismantleObject(objId);      // 聚合通道熔断时的兜底
                    }
                    catch (Exception ex) { _pendingFailed++; FdPlugin.Warn("全拆 #" + objId + " 异常：" + ex.Message); continue; }
                    if (!ok) _pendingFailed++;

                    if ((done & sampleMask) == 0 &&
                        (System.Diagnostics.Stopwatch.GetTimestamp() - start) >= budgetTicks) break;
                }

                // 阶段推进：游标到头=本阶段扫完，与 done 是否顶到 batch 无关——
                // 顶满 batch 恰逢游标耗尽时若不推进，finalFrame 会误判任务完成、跳过仓储/皮带阶段
                if (_uxPhase <= 1 && _uxCursor >= uxLimit)
                {
                    _uxPhase++;
                    _uxCursor = 1;
                }
            }
            else
            {
                while (done < batch && _pending.Count > 0)
                {
                    int objId = _pending.Dequeue();
                    done++;
                    _pendingDone++;
                    if (objId <= 0 || objId >= pool.Length) { _pendingFailed++; continue; }
                    if (pool[objId].id == 0) { continue; }      // 已被玩家手动拆掉：不算失败
                    bool ok;
                    try
                    {
                        ok = UseAggregate()
                            ? DemolishBatchStep(f, ab, objId)   // 1.6.0 聚合返还路径
                            : ab.DoDismantleObject(objId);      // 原版逐对象路径（配置关闭/熔断后）
                    }
                    catch (Exception ex) { _pendingFailed++; FdPlugin.Warn("拆除 #" + objId + " 异常：" + ex.Message); continue; }
                    if (!ok) _pendingFailed++;

                    if ((done & sampleMask) == 0 &&
                        (System.Diagnostics.Stopwatch.GetTimestamp() - start) >= budgetTicks) break;
                }
            }

            bool finalFrame = _uxMode ? (_uxCursor >= uxLimit) : (_pending.Count == 0);

            // 1.6.0：累积的物资真正落袋（每类型一次入包 + 一次汇总弹字）。
            // 1.7.0 极速模式：每 30 帧才落袋一次（约半秒一次），末帧必落——
            // 少几十次背包调用，多余的开销全还给拆除本体。
            // 返还通道炸了就熔断，后续帧回退原版逐对象路径。
            if (UseAggregate() && _agg.HasPending &&
                (!turbo || finalFrame || (_pumpFrames % 30) == 0))
            {
                if (!_agg.Flush(ab.player))
                {
                    _aggBroken = true;   // 4.2.72：熔断只作用于本次任务（BeginDemolish 开头复位）
                    FdPlugin.Warn("聚合返还已熔断：本任务剩余目标改走原版逐对象返还。已入包部分不丢。");
                    // 4.2.72：Warn 受 CfgEnableLog 闸门（默认无输出）→ 补一条 Error 级留痕，
                    // 否则"熔断后整局慢一倍"在日志里完全看不见。
                    FdPlugin.Error("聚合返还已熔断：本次任务后续目标改走原版逐对象返还（物资不丢，仅性能回退）；下次拆除任务自动重试聚合通道。");
                }
            }

            if (!turbo || finalFrame || (_pumpFrames % 5) == 0)
            {
                // 4.2.72：阶段模板整句走 L10n.T（string.Format 的模板不能只译片段，语序会坏）
                string stage = _uxMode
                    ? (_uxPhase == 2 ? L10n.T("传送带收尾… {0}/{1}{2}", "Belts finishing… {0}/{1}{2}")
                     : _uxPhase == 1 ? L10n.T("清仓收尾… {0}/{1}{2}", "Storage finishing… {0}/{1}{2}")
                     : L10n.T("全拆中… {0}/{1}{2}", "Demolishing all… {0}/{1}{2}"))
                    : L10n.T("正在拆除… {0}/{1}{2}", "Demolishing… {0}/{1}{2}");
                UguiKit.SetText(_progress, string.Format(stage,
                    _pendingDone, _pendingTotal,
                    _pendingFailed > 0 ? L10n.T("（失败 ", " (failed ") + _pendingFailed + L10n.T("）", ")") : ""));
            }

            if (finalFrame)
            {
                _demolishRunning = false;
                SetActionButtonsEnabled(true);
                string refundNote = "";
                if (_agg.TotalCount > 0)
                {
                    refundNote = L10n.T("，返还 ", ", refunded ") + _agg.TypesTouched
                        + L10n.T(" 种/", " types /") + _agg.TotalCount + L10n.T(" 件物资", " items");
                    if (_agg.LostValue > 0)
                        refundNote += L10n.T("，背包已满未入包 ", ", inventory full, ") + _agg.LostValue
                            + L10n.T(" 件", " items left out");
                }
                // 4.2.72：完成文案存进 _pendingResultText，不直接 SetText——紧接着的 KickScan 会同步写
                // "统计中…"，真正显示交给 ApplyScanIfDone（扫描落地后补上这句）。
                _pendingResultText = string.Format(
                    _uxMode
                        ? L10n.T("全拆完成：拆除 {0} 个建筑{1}{2}。", "Demolish-all done: {0} buildings removed{1}{2}.")
                        : L10n.T("完成：拆除 {0} 个建筑{1}{2}。", "Done: {0} buildings removed{1}{2}."),
                    _pendingTotal - _pendingFailed, refundNote,
                    _pendingFailed > 0 ? L10n.T("，失败 ", ", failed ") + _pendingFailed : "");
                FdPlugin.Info((_uxMode ? "全拆完成：" : "批量拆除完成：") + (_pendingTotal - _pendingFailed) + "/" + _pendingTotal
                    + (_agg.TotalCount > 0
                        ? "，返还 " + _agg.TypesTouched + " 种/" + _agg.TotalCount + " 件"
                          + (_agg.LostValue > 0 ? "，未入包 " + _agg.LostValue + " 件" : "")
                        : ""));
                KickScan();
                _uxMode = false;
                _uxCursor = 0;
                _uxPhase = 0;
                _beltPathsSeen.Clear();
            }
        }

        /// <summary>2.3.1 批量拆除步（UXAssist RecreatePlanet 对齐版，IL 反编译核实）：
        /// 物流站 = 库存+无人机/舰船/曲率引擎聚合记账 → 星系注销+本地重置（不做星系注销的话
        /// 其它星球的星际航线仍指向本站，跨星物流直接坏掉）；机器/仓储内容 = UxPlanetWipe.
        /// CollectEntityContents 纯读聚合（原版 TakeBack 链每体一次 TryAddItemToPackage+弹字，
        /// 仓储类还内联 GC.Collect 风暴——全部绕开）；皮带货物 = 按 CargoPath 原始字节扫描
        /// 聚合（同路径多段只扫一次），拆除时传 false 不再走 _return_items 回收；建筑本体 =
        /// ObjectAssetValue 聚合记账（完整返还）。骨架仍是 Before → Notify → 成就 →
        /// RemoveEntityWithComponents → On → 场景通知。</summary>
        private bool DemolishBatchStep(PlanetFactory f, PlayerAction_Build ab, int objId)
        {
            EntityData[] pool = f.entityPool;
            if (objId <= 0 || objId >= pool.Length || pool[objId].id == 0) return false;
            int protoId = pool[objId].protoId;
            ItemProto proto = LDB.items.Select(protoId);
            if (proto == null) return false;

            // 满电蓄电池特例（照抄原版 DoDismantleObject IL）：满电时按满电变体返还，保证电不算丢。
            // 任何字段变化导致判断失败 → 按普通变体返还（不致命），绝不拖垮拆除本身。
            try
            {
                PowerSystem ps = f.powerSystem;
                if (pool[objId].powerAccId > 0 && ps != null && ps.accPool != null &&
                    pool[objId].powerAccId < ps.accPool.Length)
                {
                    PowerAccumulatorComponent acc = ps.accPool[pool[objId].powerAccId];
                    if (acc.curEnergy >= acc.maxEnergy && proto.HeatValue == 0)
                    {
                        ItemProto full = LDB.items.Select(protoId + 1);
                        if (full != null && full.ModelIndex == proto.ModelIndex) protoId += 1;
                    }
                }
            }
            catch (Exception ex) { FdPlugin.Warn("蓄电池变体判断失败（按普通变体返还）：" + ex.Message); }

            // —— 快速三件套（原版 DismantleFinally objId>0 分支的骨架，去掉逐对象开销）——
            f.BeforeDismantleObject(objId);           // 模组前置钩子（beforeDismantle 事件）
            ab.NotifyDismantled(objId);               // 拆除统计

            GameScenarioLogic scenario = GameMain.gameScenario;
            if (scenario != null && scenario.achievementLogic != null)
                scenario.achievementLogic.NotifyBeforeDismantleEntity(f.planet.id, protoId, objId);

            // 4.7.5 修复（联机 Host 崩溃 DispenserComponent.InternalTick NRE）：
            // 此处原先调 UxPlanetWipe.DeregisterStationGalactic（UXAssist RecreatePlanet 抄来的
            // 星系注销+sc.Reset()）。但 Reset() 会把 StationComponent.id 置 0，导致随后
            // RemoveEntityWithComponents → PlanetTransport.RemoveStationComponent 的入口守卫
            // stationPool[id].id != 0 直接提前退出——本地站不注销不回收，连接其存储的配送器
            // storage.bottomStorage 悬挂，下一帧运输 tick 空引用。走原版 RemoveEntityWithComponents
            // 时星系注销本来就会在 RemoveStationComponent 内部完成（IL_030a →
            // GalacticTransport.RemoveStationComponent），前置注销既多余又有害，删除。
            // 站点物资（库存/无人机/舰船/曲率引擎）仍需在拆除前聚合读取——原版拆除会清零 storage。
            try
            {
                int stationId = pool[objId].stationId;
                if (stationId > 0 && f.transport != null && f.transport.stationPool != null &&
                    stationId < f.transport.stationPool.Length)
                {
                    StationComponent sc = f.transport.stationPool[stationId];
                    if (sc != null && sc.id == stationId)
                    {
                        if (sc.storage != null)
                        {
                            for (int si = sc.storage.Length - 1; si >= 0; si--)
                            {
                                StationStore st = sc.storage[si];
                                if (st.count > 0) _s._agg.Add(st.itemId, st.count, st.inc);
                            }
                        }
                        int drones = sc.idleDroneCount + sc.workDroneCount;
                        int ships = sc.idleShipCount + sc.workShipCount;
                        if (drones > 0) _s._agg.Add(5001, drones, 0);
                        if (ships > 0) _s._agg.Add(5002, ships, 0);
                        if (sc.warperCount > 0) _s._agg.Add(1210, sc.warperCount, 0);
                        // 4.7.5：不再调 DeregisterStationGalactic —— 见上方注释。
                    }
                }
            }
            catch (Exception ex) { FdPlugin.Warn("物流站回收异常（继续拆除）：" + ex.Message); }

            // 机器/仓储内容 → 纯读聚合（2.3.1：不再逐项直调原版 TakeBack 链——
            // 那条链每体一次 TryAddItemToPackage + 弹字，仓储类还内联 GC.Collect 风暴）
            EntityData edAll = pool[objId];
            UxPlanetWipe.CollectEntityContents(f, edAll, _s._agg);

            // 皮带货物按路径聚合（同一条 CargoPath 上几十段皮带只扫一次原始货物缓冲）
            if (edAll.beltId > 0 && f.cargoTraffic != null)
                UxPlanetWipe.CollectBeltEntityCargo(f, edAll, _s._agg, _beltPathsSeen);

            // 本体建筑返还：聚合记账（替代原版每体一次 TryAddItemToPackage + UIItemup）
            int value = ab.ObjectAssetValue(objId);
            _s._agg.Add(protoId, value);

            // 4.7.6 修复（联机 Host 崩溃 DispenserComponent.InternalTick NRE，第 2 处）：
            // 配送器的 storage 指向它所服务的储物仓/仓储塔的 StorageComponent
            // （PlanetTransport.ConnectToDispenser(dispenserId, storageId) 绑定）。本批删除
            // 已连接的储物仓时，RemoveEntityWithComponents → RemoveStorageComponent →
            // SetEmpty() 只把被拆的 StorageComponent.bottomStorage 置 null，不解除配送器
            // 连接（原版手拆单座同样裸奔，批量放大成必炸）。配送器下一帧 InternalTick 解引用
            // storage.bottomStorage.entityId → NRE。拆除前把引用该 StorageComponent 的
            // 配送器指针清掉（InternalTick 的 storage==null 守卫会安全跳过）；三个缓存指针
            // 一并清，防 StorageComponent 池化复用后错绑到新仓储。
            DisconnectDispensersOfStorage(f, objId);

            // 引擎拆除。2.3.1：皮带上的货已按路径聚合记账，皮带头传 false——不再走
            // _return_items 的皮带货物回收（避免同批货物二次入账）；非皮带保持 true
            // 与原版正常拆除一致（拆除时落在机器格子上的物品仍回收到货运）。
            f.RemoveEntityWithComponents(objId, pool[objId].beltId <= 0);
            f.OnDismantleObject(objId);               // 模组后置钩子（onDismantle 事件）

            if (scenario != null) scenario.NotifyOnDismantleEntity(f.planet.id, protoId, objId);
            return true;
        }

        /// <summary>4.7.6：拆除 storageId>0 的实体前，解除引用其 StorageComponent 的配送器
        /// 连接（root cause：RemoveStorageComponent→SetEmpty 只清被拆对象的 bottomStorage，
        /// 配送器仍持有该对象指针，InternalTick 解引用 storage.bottomStorage.entityId NRE）。
        /// IL 证据：ConnectToDispenser(dispenserId, storageId) 赋 dispenser.storage；
        /// FactoryStorage.RemoveStorageComponent 无任何配送器解除逻辑；
        /// DispenserComponent.InternalTick IL_0079 storage==null → ret（清指针即安全）。</summary>
        private static void DisconnectDispensersOfStorage(PlanetFactory f, int objId)
        {
            try
            {
                EntityData ed = f.entityPool[objId];
                if (ed.storageId <= 0 || f.factoryStorage == null ||
                    f.factoryStorage.storagePool == null || ed.storageId >= f.factoryStorage.storagePool.Length)
                    return;
                StorageComponent sc = f.factoryStorage.storagePool[ed.storageId];
                if (sc == null || sc.id == 0) return;

                PlanetTransport transport = f.transport;
                if (transport == null || transport.dispenserPool == null) return;
                int cursor = transport.dispenserCursor;
                if (cursor >= transport.dispenserPool.Length) cursor = transport.dispenserPool.Length - 1;
                for (int i = 1; i <= cursor; i++)
                {
                    DispenserComponent dp = transport.dispenserPool[i];
                    if (dp == null || dp.id == 0) continue;
                    if (dp.storage == sc)
                    {
                        dp.storage = null;
                        if (dp.insertStorageSearchStart == sc) dp.insertStorageSearchStart = null;
                        if (dp.pickStorageSearchStart == sc) dp.pickStorageSearchStart = null;
                    }
                }
            }
            catch (Exception ex) { FdPlugin.Warn("配送器解除连接异常（继续拆除）：" + ex.Message); }
        }

        /// <summary>2.1.0 可储存建筑判定（物流塔/仓库/储罐/配送器）：内容盘点最重、
        /// 拆除时卡顿最明显的类型 → 排序上放到最后集中处理。</summary>
        private static bool IsStorageEntity(EntityData ed)
        {
            return ed.stationId > 0 || ed.storageId > 0 || ed.tankId > 0 || ed.dispenserId > 0;
        }

        /// <summary>2.2.0 拆除排序阶段：0=普通建筑 → 1=仓储类收尾（物流塔/箱子等，
        /// 卡顿最重）→ 2=传送带最后扫尾（数量最大，工厂主体清完再统一清皮带）。</summary>
        private static int PhaseOf(EntityData ed)
        {
            if (ed.beltId > 0) return 2;
            if (IsStorageEntity(ed)) return 1;
            return 0;
        }

        /// <summary>全拆泵跳过密集段的中途让帧（性能）：空位/阶段过滤的 continue 不计入 done，
        /// 原实现整段跳过期间不看表，超大基地换阶段时可单帧整遍扫池；每 256 次跳过看一次表，
        /// 超预算即让帧，_uxCursor 跨帧续扫（语义不变）。</summary>
        private static bool SkipBudgetExceeded(int skips, long start, long budgetTicks)
        {
            return (skips & 255) == 0 &&
                   (System.Diagnostics.Stopwatch.GetTimestamp() - start) >= budgetTicks;
        }

        // 2.3.1：TakeBackContentsDirect / TakeBackPowerGenDirect / TakeBackPowerExcDirect
        // 已删除——内容返还统一走 UxPlanetWipe.CollectEntityContents 纯读聚合，
        // 不再逐项直调原版 TakeBack 链（去弹字、去背包调用、去 GC.Collect 风暴）。

        private static PlayerAction_Build GetActionBuild()
        {
            try
            {
                Player p = GameMain.mainPlayer;
                if (p == null) return null;
                PlayerController c = p.controller;
                if (c == null) return null;
                return c.actionBuild;
            }
            catch { return null; }
        }

        // ================= UI 构建 =================

        private bool EnsureCanvas()
        {
            if (_window != null) return true;
            try
            {
                CanvasScaler scaler;
                _canvas = UguiKit.EnsureCanvas("FilterDemolish_Ugui", 30000, out scaler);
                scaler.scaleFactor = 1f;
                if (_font == null) EnsureFont();
                BuildUI();
                return _window != null;
            }
            catch (Exception ex)
            {
                FdPlugin.Error("窗口创建失败：" + ex);
                _canvas = null; _window = null;
                return false;
            }
        }

        private void BuildUI()
        {
            // 遮罩：点击关窗（默认隐藏，随 Open/Close 同步显隐）
            _blocker = UguiKit.MakeBlocker(_canvas);
            Button bb = _blocker.gameObject.AddComponent<Button>();
            bb.targetGraphic = _blocker;
            bb.transition = Selectable.Transition.None;
            bb.onClick.AddListener(Close);
            UguiKit.SetOn(_blocker, false);   // 初始隐藏：不吃任何点击

            // 窗口本体（屏幕中心）
            _window = UguiKit.NewRect(_canvas, "FD_Window", 0f, 0f, W, H);
            _window.anchorMin = new Vector2(0.5f, 0.5f);
            _window.anchorMax = new Vector2(0.5f, 0.5f);
            _window.pivot = new Vector2(0.5f, 0.5f);
            _window.anchoredPosition = Vector2.zero;
            UguiHost.ApplyWindowScale(_window);   // 全局界面缩放（UI/界面缩放，默认 0.9）
            Image winImg = _window.gameObject.GetComponent<Image>();
            if (winImg == null) winImg = _window.gameObject.AddComponent<Image>();
            winImg.sprite = _winBg;
            winImg.type = Image.Type.Sliced;
            winImg.pixelsPerUnitMultiplier = 1f;
            winImg.color = new Color(0.12f, 0.14f, 0.17f, 0.97f);
            winImg.raycastTarget = true;

            Color neutral = new Color(0.28f, 0.33f, 0.38f, 0.95f);
            Color accent = new Color(0.85f, 0.45f, 0.10f, 0.97f);

            // 标题行
            _title = UguiKit.NewText(_window, "title", 16f, 0f, 380f, HeaderH, 17,
                new Color(0.92f, 0.95f, 1f), TextAnchor.MiddleLeft, true, _font);
            _title.text = L10n.T("筛选删除", "Filter Demolish");
            Text closeX = null;
            _btnClose = UguiKit.NewPill(_window, "btnClose", W - 16f - 30f, (HeaderH - 30f) * 0.5f, 30f, 30f,
                "X", 15, _pillBg, neutral, _font, Close);
            closeX = UguiKit.PillLabel(_btnClose);
            _summary = UguiKit.NewText(_window, "summary", 300f, 0f, W - 300f - 56f, HeaderH, 13,
                new Color(0.7f, 0.76f, 0.84f), TextAnchor.MiddleRight, false, _font);
            MakeTitleDraggable();   // 标题行 = 拖动把柄

            // 搜索行
            _searchInput = MakeSearchInput(_window, 16f, SearchY, 240f, SearchH);
            _btnSelectAll = UguiKit.NewPill(_window, "btnAll", 266f, SearchY, 58f, SearchH,
                L10n.T("全选", "All"), 13, _pillBg, neutral, _font, OnClickSelectAll);
            _btnClear = UguiKit.NewPill(_window, "btnClear", 330f, SearchY, 58f, SearchH,
                L10n.T("清空", "Clear"), 13, _pillBg, neutral, _font, OnClickClear);
            Text searchTip = UguiKit.NewText(_window, "searchTip", 398f, SearchY, W - 398f - 16f, SearchH, 12,
                new Color(0.55f, 0.62f, 0.7f), TextAnchor.MiddleLeft, false, _font);
            searchTip.text = L10n.T("输入名称 / ID 过滤", "Filter by name / ID");

            // 列表（滚动）
            BuildList();

            // 底部
            _progress = UguiKit.NewText(_window, "progress", 16f, FooterY + 2f, 320f, FooterBtnH + 20f, 13,
                new Color(0.85f, 0.88f, 0.92f), TextAnchor.MiddleLeft, false, _font);
            _btnDemolish = UguiKit.NewPill(_window, "btnDemolish", 352f, FooterY, 122f, FooterBtnH,
                L10n.T("拆除所选", "Demolish selected"), 14, _pillBg, accent, _font, OnClickDemolish);
            _btnDemolishImg = _btnDemolish.GetComponent<Image>();
            _btnDemolishLabel = UguiKit.PillLabel(_btnDemolish);
        }

        private void MakeTitleDraggable()
        {
            // 标题整行作为拖动把柄
            RectTransform handle = (_title.transform as RectTransform);
            UguiKit.MakeDraggable(handle, _window);
            _title.raycastTarget = true;                    // 拖动需要吃事件（文本本身不挡按钮）
        }

        private InputField MakeSearchInput(Transform parent, float x, float y, float w, float h)
        {
            RectTransform rt = UguiKit.NewRect(parent, "search", x, y, w, h);
            Image bg = rt.gameObject.AddComponent<Image>();
            bg.sprite = _rowBg;
            bg.type = Image.Type.Sliced;
            bg.pixelsPerUnitMultiplier = 1f;
            bg.color = new Color(0.2f, 0.24f, 0.29f, 0.95f);
            bg.raycastTarget = true;
            Text txt = UguiKit.NewText(rt, "txt", 8f, 0f, w - 16f, h, 13,
                new Color(0.92f, 0.95f, 1f), TextAnchor.MiddleLeft, false, _font);
            Text ph = UguiKit.NewText(rt, "ph", 8f, 0f, w - 16f, h, 13,
                new Color(0.5f, 0.56f, 0.64f), TextAnchor.MiddleLeft, false, _font);
            ph.text = L10n.T("搜索建筑…", "Search buildings…");
            InputField inp = rt.gameObject.AddComponent<InputField>();
            inp.textComponent = txt;
            inp.text = "";
            inp.placeholder = ph;
            inp.targetGraphic = bg;
            inp.transition = Selectable.Transition.None;
            UguiKit.AttachFocusGlow(inp);
            inp.onValueChanged.AddListener(s =>
            {
                _search = s ?? "";
                _searchDirty = true;
                _searchDebounce = 0.25f;
            });
            return inp;
        }

        private void BuildList()
        {
            RectTransform viewport = UguiKit.NewRect(_window, "viewport", 16f, ListY, W - 32f, ListH);
            RectMask2D mask = viewport.gameObject.AddComponent<RectMask2D>();
            Image vpBg = viewport.gameObject.GetComponent<Image>();
            if (vpBg == null) vpBg = viewport.gameObject.AddComponent<Image>();
            vpBg.sprite = _rowBg;
            vpBg.type = Image.Type.Sliced;
            vpBg.color = new Color(0.08f, 0.10f, 0.13f, 0.6f);
            vpBg.raycastTarget = true;                      // 吃列表区点击，防止穿透

            _content = UguiKit.NewRect(viewport, "content", 0f, 0f, W - 32f, 0f);
            _content.anchorMin = new Vector2(0f, 1f);
            _content.anchorMax = new Vector2(1f, 1f);
            _content.pivot = new Vector2(0f, 1f);
            _content.anchoredPosition = Vector2.zero;

            GridLayoutGroup grid = _content.gameObject.AddComponent<GridLayoutGroup>();
            float listW = W - 32f;
            float cellW = Mathf.Floor((listW - (Columns - 1) * CellGapX) / Columns);
            grid.cellSize = new Vector2(cellW, RowH);
            grid.spacing = new Vector2(CellGapX, RowGap);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = Columns;
            grid.padding = new RectOffset(0, 0, 2, 6);
            grid.childAlignment = TextAnchor.UpperLeft;
            ContentSizeFitter csf = _content.gameObject.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _scroll = viewport.gameObject.AddComponent<ScrollRect>();
            _scroll.content = _content;
            _scroll.viewport = viewport;
            _scroll.horizontal = false;
            _scroll.vertical = true;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 20f;
            _scroll.vertical = true;
            _ = mask;                                       // keep reference (mask 已挂)
        }

        // ================= 列表行 =================

        private void RebuildList()
        {
            if (_content == null) return;
            for (int i = _content.childCount - 1; i >= 0; i--)
                UnityEngine.Object.DestroyImmediate(_content.GetChild(i).gameObject);
            _rowUIs.Clear();

            string q = (_search ?? "").Trim();
            int made = 0;
            for (int i = 0; i < _rows.Count && made < MaxVisibleRows; i++)
            {
                RowData rd = _rows[i];
                if (q.Length > 0 && !MatchSearch(rd, q)) continue;
                _rowUIs.Add(BuildRow(rd));
                made++;
            }
            // CanvasForceRebuild：布局组件下一帧自动排；行多时首帧滚动条位置重置为顶
            if (_scroll != null) _scroll.verticalNormalizedPosition = 1f;
        }

        private static bool MatchSearch(RowData rd, string q)
        {
            if (rd.name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0) return true;
            return rd.protoId.ToString().Contains(q);
        }

        private RowUI BuildRow(RowData rd)
        {
            float listW = W - 32f;
            float cellW = Mathf.Floor((listW - (Columns - 1) * CellGapX) / Columns);
            RectTransform rt = UguiKit.NewRect(_content, "row_" + rd.protoId, 0f, 0f, cellW, RowH);
            // GridLayoutGroup 接管尺寸与位置，无需 LayoutElement

            Image bg = rt.gameObject.AddComponent<Image>();
            bg.sprite = _rowBg;
            bg.type = Image.Type.Sliced;
            bg.pixelsPerUnitMultiplier = 1f;
            bg.raycastTarget = true;
            bg.color = rd.selected ? SelColor() : IdleColor();

            Image icon = UguiKit.NewImage(rt, "icon", 5f, (RowH - 24f) * 0.5f, 24f, 24f, rd.icon,
                Color.white, Image.Type.Simple, false);
            icon.preserveAspect = true;

            Text name = UguiKit.NewText(rt, "name", 33f, 0f, cellW - 38f, RowH, 12,
                new Color(0.92f, 0.95f, 1f), TextAnchor.MiddleLeft, false, _font);
            name.text = rd.name;

            Button b = rt.gameObject.AddComponent<Button>();
            b.targetGraphic = bg;
            b.transition = Selectable.Transition.None;
            int pid = rd.protoId;
            b.onClick.AddListener(() => OnRowClick(pid));

            FdHover h = rt.gameObject.AddComponent<FdHover>();
            h.Bg = bg;
            h.Base = bg.color;

            RowUI ui = new RowUI();
            ui.bg = bg;
            ui.hover = h;
            ui.data = rd;
            return ui;
        }

        private void OnRowClick(int protoId)
        {
            if (_demolishRunning) return;
            if (_selected.Contains(protoId)) _selected.Remove(protoId);
            else _selected.Add(protoId);
            for (int i = 0; i < _rowUIs.Count; i++)
            {
                RowUI r = _rowUIs[i];
                if (r == null || r.data == null || r.data.protoId != protoId) continue;
                r.data.selected = _selected.Contains(protoId);
                Color c = r.data.selected ? SelColor() : IdleColor();
                if (r.bg != null) r.bg.color = c;
                if (r.hover != null) r.hover.Base = c;
                break;
            }
            UpdateSummary();
            UpdateDemolishLabel();
        }

        private static Color SelColor() { return new Color(0.48f, 0.31f, 0.10f, 0.96f); }
        private static Color IdleColor() { return new Color(0.22f, 0.26f, 0.31f, 0.85f); }

        // ================= 小操作 =================

        private void OnClickSelectAll()
        {
            if (_demolishRunning) return;
            string q = (_search ?? "").Trim();
            for (int i = 0; i < _rows.Count; i++)
            {
                RowData rd = _rows[i];
                if (q.Length > 0 && !MatchSearch(rd, q)) continue;
                rd.selected = true;
                if (!_selected.Contains(rd.protoId)) _selected.Add(rd.protoId);
            }
            RefreshRowVisuals();
            UpdateSummary();
            UpdateDemolishLabel();
        }

        private void OnClickClear()
        {
            if (_demolishRunning) return;
            _selected.Clear();
            for (int i = 0; i < _rows.Count; i++) _rows[i].selected = false;
            RefreshRowVisuals();
            UpdateSummary();
            UpdateDemolishLabel();
        }

        private void OnClickDemolish() { BeginDemolish(); }

        private void RefreshRowVisuals()
        {
            for (int i = 0; i < _rowUIs.Count; i++)
            {
                RowUI r = _rowUIs[i];
                if (r == null || r.data == null) continue;
                Color c = r.data.selected ? SelColor() : IdleColor();
                if (r.bg != null) r.bg.color = c;
                if (r.hover != null) r.hover.Base = c;
            }
        }

        private void ApplyFilter()
        {
            RebuildList();
        }

        private void UpdateSummary()
        {
            if (_summary == null) return;
            int types = _rows.Count;
            long total = 0, hitSel = 0;
            for (int i = 0; i < _rows.Count; i++)
            {
                total += _rows[i].count;
                if (_rows[i].selected) hitSel += _rows[i].count;
            }
            // 4.2.72：整句模板走 L10n.T（语序随语言变，别只译片段）
            UguiKit.SetText(_summary, string.Format(
                L10n.T("共 {0} 类 · {1} 个 · 已选 {2} 类（命中 {3}）",
                       "{0} types · {1} items · {2} selected ({3} hit)"),
                types, total, _selected.Count, hitSel));
        }

        private void UpdateDemolishLabel()
        {
            if (_btnDemolishLabel == null) return;
            Color accent = new Color(0.85f, 0.45f, 0.10f, 0.97f);
            if (_demolishRunning)
            {
                UguiKit.SetText(_btnDemolishLabel, L10n.T("拆除中…", "Demolishing…"));
                if (_btnDemolish != null) _btnDemolish.interactable = false;
                if (_btnDemolishImg != null) _btnDemolishImg.color = DimColor(accent);
                return;
            }
            // 4.2.72：全拆/筛选两种按钮文案都走 L10n.T（数字与单位后缀分开译，避免语序错）
            UguiKit.SetText(_btnDemolishLabel, IsFullSelection()
                ? L10n.T("全拆星球 (", "Demolish planet (") + _selected.Count + L10n.T("类)", " types)")
                : L10n.T("拆除所选 (", "Demolish selected (") + _selected.Count + ")");
            if (_btnDemolish != null) _btnDemolish.interactable = true;
            if (_btnDemolishImg != null) _btnDemolishImg.color = accent;
        }

        private void SetActionButtonsEnabled(bool on)
        {
            Color neutral = new Color(0.28f, 0.33f, 0.38f, 0.95f);
            SetPill(_btnSelectAll, on, neutral);
            SetPill(_btnClear, on, neutral);
            UpdateDemolishLabel();
        }

        private static void SetPill(Button b, bool on, Color baseColor)
        {
            if (b == null) return;
            b.interactable = on;
            Image img = b.GetComponent<Image>();
            if (img != null) img.color = on ? baseColor : DimColor(baseColor);
        }

        private static Color DimColor(Color c)
        {
            return new Color(c.r * 0.45f, c.g * 0.45f, c.b * 0.45f, c.a * 0.8f);
        }

        // ================= 安全取值 =================

        private static PlanetData SafeLocalPlanet()
        {
            try { return GameMain.localPlanet; } catch { return null; }
        }

        private static UIBuildMenu SafeBuildMenu()
        {
            try
            {
                UIRoot root = UIRoot.instance;
                if (root == null) return null;
                UIGame ug = root.uiGame;
                if (ug == null) return null;
                return ug.buildMenu;
            }
            catch { return null; }
        }
    }
}
