using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 轨道计算器（戴森球设置）内嵌 UI + 业务逻辑。
    /// 用户 m17425：取消独立小窗，四个子页签（戴森云规划/戴森球生成/射线角度计算器/轨道弹射计算器）
    /// 直接内嵌进主窗口「戴森球设置」页签容器，按工具箱尺寸（480 宽 / UgX=8 / UgW=464）重排。
    /// UGUI 模式 = EnsureEmbedded（由主窗口 BuildUgTabOrbit 调用，构建进页签容器）+ TickEmbedded
    /// （UguiTickMain 每帧驱动，内部 10Hz 节流 + ForceUi 交互零延迟）；
    /// IMGUI 回退模式 = 主窗口 DrawWindow 通过公开访问器直接渲染（同一套状态与逻辑）。
    /// 扫描分帧：Update 仅当主窗口可见且停在本页签时步进（每帧 ≤4 纬度步，双扫描并行）。
    /// 破坏性操作单击直接执行（m02156 用户取消双击确认）。
    /// </summary>
    public class OrbitCalcUI : MonoBehaviour
    {
        // ---- 喵喵工具箱配色常量（FilterWindow 同源，全局统一不许各窗口自配色）----
        private static readonly Color PanelBg = new Color(0.20f, 0.24f, 0.29f, 0.95f); // 信息面板/已占用层
        private static readonly Color Neutral = new Color(0.28f, 0.33f, 0.38f, 0.95f); // 中性按钮
        private static readonly Color Accent = new Color(0.85f, 0.45f, 0.10f, 0.97f);  // 橙色强调（选中/柱条）
        private static readonly Color GreenOp = new Color(0.16f, 0.52f, 0.24f, 0.97f); // 绿=主操作
        private static readonly Color RedOp = new Color(0.62f, 0.16f, 0.14f, 0.97f);   // 红=危险
        private static readonly Color YellowOp = new Color(0.72f, 0.56f, 0.10f, 0.97f); // m18286：黄=停转（用户指定按钮背景色）
        private static readonly Color BarBg = new Color(0.08f, 0.10f, 0.13f, 0.60f);   // 柱状图底
        private static readonly Color TextMain = new Color(0.92f, 0.95f, 1.00f);
        private static readonly Color TextSub = new Color(0.70f, 0.76f, 0.84f);
        private static readonly Color WarnRed = new Color(1.00f, 0.45f, 0.42f); // m17810：应力等级不足红字
        private static readonly Color SailGreen = new Color(0.45f, 0.92f, 0.50f); // m17854：太阳帆寿命绿字

        // m19492（用户）：Orbit/ 全量接入 L10n（游戏语言中文→中文，否则英文）；静态串改属性按帧求值
        private static string[] TabNames => new[]
        {
            L10n.T("戴森云规划", "Dyson Cloud"),
            L10n.T("戴森球生成", "Sphere Layers"),
            L10n.T("射线角度计算器", "Ray Receiver"),
            L10n.T("轨道弹射计算器", "Orbit Ejector"),
            L10n.T("建设进度", "Build Progress"),
        };
        // 五子页签五种颜色（用户 m01480 起）：蓝=云规划，紫=球生成，绿=射线角度，橙=弹射计算，青=建设进度
        private static readonly Color[] TabColors =
        {
            new Color(0.16f, 0.42f, 0.78f, 0.97f),
            new Color(0.52f, 0.30f, 0.75f, 0.97f),
            new Color(0.16f, 0.52f, 0.24f, 0.97f),
            new Color(0.85f, 0.45f, 0.10f, 0.97f),
            new Color(0.14f, 0.60f, 0.58f, 0.97f),
        };

        // 说明长文（UGUI 内嵌与 IMGUI 回退共用，单一来源；m19492 属性化接 L10n）
        internal static string CloudDescText => L10n.T(
            "规划说明：规划全部 20 条轨道（槽位 1..20），含官方轨道 #1（m01860）；\n" +
            "法向按斐波那契球面均匀分布，半径统一取当前星系最大轨道半径（自动钳制避开行星轨道）；\n" +
            "效果：行星任意位置、任意时刻都有轨道帆在天顶附近，弹射器与接收器可见窗口最大化。\n" +
            "安全：只创建空槽位/编辑空轨道；已有帆的轨道（含 #1）自动跳过并记日志，绝不覆盖清空。",
            "Plan: creates all 20 orbits (slots 1..20), including the official orbit #1 (m01860);\n" +
            "normals follow a Fibonacci-sphere uniform distribution; radii all use the system's largest orbit radius (auto-clamped to clear planetary orbits);\n" +
            "Effect: sail orbits stay near the zenith from anywhere on the planet at any time — maximizes the visibility window of ejectors and receivers.\n" +
            "Safety: only empty slots are created / only empty orbits are edited; orbits already holding sails (incl. #1) are skipped and logged — nothing is ever overwritten or wiped.");
        internal static string CloudFibText => L10n.T(
            "什么是斐波那契分布？\n" +
            "斐波那契数列 1,1,2,3,5,8,13…（每项=前两项之和），相邻两项之比无限逼近黄金比例 ≈1.618。\n" +
            "由此得到\"黄金角\"≈137.5°：每新增一个点，就在球面上转过 137.5°——这个角度是黄金比例的产物，\n" +
            "转任何别的角度都会让点开始成串堆积，唯有 137.5° 让点永远不重叠、永远均匀铺开（向日葵籽、松果就是这么长的）。\n" +
            "本模组 20 条轨道即按此排布：第 k 条轨道的高度取 (2k−1)/20，方位角取 k×137.5°——\n" +
            "结果是从行星上任何位置、任何时刻望向天空，附近总有轨道帆，接收器与弹射器的可见窗口最大化。",
            "What is a Fibonacci distribution?\n" +
            "The Fibonacci sequence 1,1,2,3,5,8,13… (each term = the sum of the previous two); the ratio of neighboring terms converges to the golden ratio ≈ 1.618.\n" +
            "This yields the \"golden angle\" ≈ 137.5°: each new point turns another 137.5° around the sphere — a product of the golden ratio itself.\n" +
            "Any other angle makes the points start clumping; only 137.5° keeps them never overlapping, always evenly spread (that is how sunflower seeds and pinecone scales grow).\n" +
            "This mod's 20 orbits follow the same layout: orbit k takes height (2k−1)/20 and azimuth k×137.5° —\n" +
            "so from any spot on the planet, at any moment, a sail orbit is always nearby, maximizing the visibility window of receivers and ejectors.");
        internal static string SphereDescText => L10n.T(
            "说明：选好空层级后点击 = 把蓝图粘贴到该新建层（官方 FromBase64String 路径）。\n" +
            "半径规则：先看已规划层是否已占住最大轨道半径——已占住则 −1000 m，否则直接用最大轨道半径；\n" +
            "官方 QueryLayerRadius 钳制后创建。失败自动回滚新建层，绝不覆盖已有层（● 为已占用）。\n" +
            "删除：主线程摘层（官方 RemoveLayer 同序）→ 后台线程释放节点/框架/球壳池（IL 取证无 Unity API）\n" +
            "→ 完成后主线程重建模型，期间可继续游玩。删除不可恢复，选层后单击即删。",
            "Usage: pick an empty layer, then click = paste the blueprint onto that new layer (official FromBase64String path).\n" +
            "Radius rule: if a planned layer already occupies the max orbit radius, the new layer goes to maxRadius − 1000 m; otherwise it takes the max orbit radius;\n" +
            "created through the official QueryLayerRadius clamp. On failure the new layer is rolled back — existing layers are never overwritten (● = occupied).\n" +
            "Delete: layers are removed on the main thread (same order as official RemoveLayer) → node/frame/shell pools are freed on a background thread (IL-verified: no Unity API)\n" +
            "→ the model is rebuilt on the main thread afterwards; you can keep playing meanwhile. Deletion is irreversible — select a layer and click to delete.");
        internal static string BandsHeaderGamma => L10n.T(
            "<color=#FF7369>纬度带</color>单日平均光度（当前季节 · 720 时刻，+90° → −90°）",   // 用户 m01099；m19208 纬度带三字红；m19886 全年→单日（快自转行星全年各纬度均分≈50%）
            "<color=#FF7369>Latitude band</color> single-day avg light rate (current season · 720 ticks, +90° → −90°)");   // m19886
        internal static string BandsHeaderEjector => L10n.T(
            "<color=#FF7369>纬度带</color>联合周期窗口平均发射占比（公转×自转 · 720 时刻，+90° → −90°）", // 用户 m01099；m19208 纬度带三字红；m19886 全年→单日仅射线；弹射器按联合周期（m25439 方向）
            "<color=#FF7369>Latitude band</color> joint-period avg launch share (orbit×spin · 720 ticks, +90° → −90°)");

        private int _tab;   // 子页签：0=云规划 1=球生成 2=射线 3=弹射 4=建设进度

        // ================= 业务状态（扫描/规划/贴蓝图，UGUI 与 IMGUI 共用） =================
        private GammaScanner _gamma;
        private EjectorScanner _ejector;
        private ScanSamples _samples;
        private string _status = "";
        private int _statusTab = -1;    // m17622：状态串所属页签（-1=全局）；TickUi 只在本页签显示，修复跨页签残留
        private bool _scanning;         // m17622：扫描结束沿（true→false）时清进度串

        private readonly CloudPlanner _cloudPlanner = new CloudPlanner();
        // m02156：双击确认机制整体移除（_confirmCloud/_confirmSphere/_confirmDelete 六字段随之删除，grep 确认无残留引用）

        private readonly SphereBlueprintPlanner _spherePaster = new SphereBlueprintPlanner();
        private int _sphereLayerSel;
        private string _log = "";       // 操作日志文本（业务）

        private readonly List<Button> _orbitBtns = new List<Button>();
        private int _lastSelDrawn = -1;   // m19242：轨道胶囊选中染色只在 _orbitSel 变化或重建后刷新（免 10Hz 全量重写）
        private readonly List<string> _orbitNames = new List<string>();
        private readonly List<int> _orbitIds = new List<int>();
        private readonly List<float> _orbitRadii = new List<float>();
        private readonly List<Vector3> _orbitUps = new List<Vector3>();
        private int _orbitSel;
        private bool _occlusionOn = true;
        private bool _allOrbitsOn = true; // 综合 ≤20 层已规划轨道（默认开）

        // ================= 内嵌 UGUI 句柄（EnsureEmbedded 构建；TeardownEmbedded 清空） =================
        private RectTransform _embRoot;    // = 主窗口「戴森球设置」页签容器（所有权在主窗口，这里只引用）
        private bool _embBuilt;
        private Font _embFont;
        private Sprite _pillSpr;           // 自建胶囊 sprite（本类所有，teardown 销毁）
        private Text _txtPlanet, _txtStatus;
        private readonly Button[] _subBtns = new Button[5];
        private readonly RectTransform[] _tabPanes = new RectTransform[5];

        // 子页签 0：戴森云规划
        private Text _cloudInfo, _cloudDesc;
        private Button _btnCloud;
        private Text _txtSailLife; // m17854：太阳帆寿命绿字

        // 子页签 1：戴森球生成
        private readonly List<Button> _layerBtns = new List<Button>();
        private Text _sphereInfo, _sphereDesc;
        private Button _btnPaste, _btnDelete, _btnStopRot;
        private Text _txtSphereLog;

        // 子页签 2：射线角度计算器
        private RectTransform _gammaResult;
        private LatBands _gammaBars;
        private Text _gammaAdvice, _gammaEstimate;
        private Button _btnGammaCalc;
        private Slider _gammaRateSlider;    // m07572：射线角度倍率滑条（1~30，默认 1）
        private Text _gammaRateLabel;       // 倍率当前值显示
        private Button _gammaTargetBtn;           // m19068：目标行星筛选下拉按钮
        private RectTransform _gammaPopRect;
        private bool _gammaPopOpen;

        // 子页签 3：轨道弹射计算器
        private RectTransform _orbitGrid;
        private RectTransform _ejResult;
        private LatBands _ejBars;
        private Text _ejAdvice, _ejEmpty;
        private Button _btnEjCalc;
        private Button _ejTargetBtn;
        private RectTransform _ejPopRect;
        private bool _ejPopOpen;

        // m19068（用户）：计算器目标行星筛选——null = 当前星球（默认）；其余可建造行星从内到外
        private PlanetData _calcTargetPlanet;

        // 星系评分（m18781：射线/弹射两页签各一个全行星排行榜，气巨/冰巨 EPlanetType.Gas 除外；
        // m18869：样式=纬度带柱状图同款，评分=全纬度带平均 Σ带百分比÷带数）
        private Button _btnGammaRank, _btnEjRank;
        private RectTransform _rankGammaRect, _rankEjRect;
        private RankBoard _rankGammaBoard, _rankEjBoard;

        // 子页签 4：戴森球建设进度（用户：筛选有戴森球的星系，结构/细胞/总体三种进度条）
        private Text _progHint, _progDetail;
        private float _stDumpT;   // 无球诊断节流
        private readonly List<Button> _progBtns = new List<Button>();   // 星系选择胶囊（容量 15，5 列×3 行）
        private int _progSel;
        private ProgressBars _progBars;
        // —— 成就版式（用户 mockup：里程碑墙 + 本次纪录 + 速率徽章，替代旧信息块）——
        private RectTransform _achRoot;                    // 成就区容器（整体显隐）
        private Text _progRate;                            // 速率徽章 ▲/▼
        private readonly Text[] _recV = new Text[3];       // 纪录卡数值（峰值/最快增速/累计发电）
        private readonly Text[] _recS = new Text[3];       // 纪录卡副注
        private readonly Image[] _msBg = new Image[8];     // 里程碑格底
        private readonly Image[] _msFill = new Image[8];   // 里程碑进度条填充
        private readonly Text[] _msName = new Text[8];
        private readonly Text[] _msProg = new Text[8];
        private readonly bool[] _msWas = new bool[8];      // 上次已达成（检测新达成→闪亮）
        private int _flashIdx = -1;
        private float _flashUntil;
        private double _recPeak;                           // 会话峰值发电 W
        private string _recPeakAt = "";
        private double _recRate;                           // 会话最快增速 W/min
        private double _instRate;                          // 当前 1 分钟趋势 W/min
        private double _lastAllW;
        private float _lastAllT = -999f;
        private bool _lastValid;
        private int _nRate;
        private double _cumJ;                              // 会话累计发电 J（allW·dt 积分）
        private ProgGraph _progGraph;             // 发电三条滚动折线（壳层/云/全星系总）
        private float _lastProg = -10f;   // 进度页 0.5s 节流（数据变化慢）
        private bool _rankRunning;            // 评分进行中（Update 分帧推进）
        private bool _rankGammaMode;          // true=射线接收器评分，false=轨道弹射器评分
        private List<PlanetData> _rankPlanets;
        private int _rankIdx;
        private SteppedGridScanner _rankScan;
        private readonly List<RankEntry> _rankEntries = new List<RankEntry>();
        private List<RankEntry> _rankGammaResult, _rankEjResult;   // 各自排行榜（完成时排序填充；teardown 重建后经 Tick 恢复显示）

        private class RankEntry { public string Name; public float Score; }

        // ================= 生命周期 =================

        public static OrbitCalcUI Instance { get; private set; }

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void Update()
        {
            SelfTestTick();   // mST：DSPMIAO_SELFTEST=1 时读档后自动开窗跳进度页（无人值守复现崩溃用）
            // 分帧扫描步进：只在主窗口可见且停在「戴森球设置」页签时推进，其余时刻零开销
            BlueprintOffsetPlugin p = BlueprintOffsetPlugin.Instance;
            if (p == null || !p._showWindow || p._uiTab != 1) return;
            if (!InGame()) return;
            try
            {
                // 后台删层完成检查（用户 m01033）：完成后主线程 RebuildModels 并刷新日志
                string freeLog = _spherePaster.PollFreeCompletion();
                if (freeLog != null) _log = freeLog;
                if (_gamma != null && !_gamma.Finished)
                {   // m01655：两个扫描并行推进（各自独立 worker），不再 else-if 串行——否则
                    // 一个扫描未完时另一个点计算毫无反应，要"多试几次"才能轮到
                    _gamma.Step(4); // 每帧 ≤4 纬度步
                }
                if (_ejector != null && !_ejector.Finished)
                {
                    _ejector.Step(4);
                }
                // m17622：进度串只属于发起它的页签（_statusTab），扫描全部结束后立即清空——
                // 修复「接收器扫描中… 纬度 90°」在出结果后仍挂在底部的残留
                bool anyRunning = (_gamma != null && !_gamma.Finished) || (_ejector != null && !_ejector.Finished);
                if (anyRunning)
                {
                    _statusTab = _tab;   // 进度串跟着当前页签走
                    if (_gamma != null && !_gamma.Finished && _ejector != null && !_ejector.Finished)
                        _status = string.Format(L10n.T("接收器扫描中… 纬度 {0:F0}° ／ 弹射器扫描中… 纬度 {1:F0}°", "Receiver scanning… lat {0:F0}° ／ Ejector scanning… lat {1:F0}°"),
                            Mathf.Min(90f, _gamma.CurrentLat), Mathf.Min(90f, _ejector.CurrentLat));
                    else if (_gamma != null && !_gamma.Finished)
                        _status = string.Format(L10n.T("接收器扫描中… 纬度 {0:F0}°", "Receiver scanning… lat {0:F0}°"), Mathf.Min(90f, _gamma.CurrentLat));
                    else
                        _status = string.Format(L10n.T("弹射器扫描中… 纬度 {0:F0}°", "Ejector scanning… lat {0:F0}°"), Mathf.Min(90f, _ejector.CurrentLat));
                }
                else if (_scanning)
                {   // 刚从"有扫描"转"无扫描"：清进度串（结果区本身就是完成反馈）；m19492 双语标记匹配
                    _scanning = false;
                    if (_status != null && (_status.Contains("扫描中") || _status.Contains("Scanning")
                        || _status.Contains(L10n.T("戴森云为空", "Dyson cloud is empty"))))
                        _status = "";
                }
                if (anyRunning) _scanning = true;

                // 星系评分推进（m18781）：分帧逐行星扫描，每帧 ≤4 纬度步（与主扫描同一防卡顿规格）
                TickRankStep();
            }
            catch (Exception ex)
            {   // m01530：异常静默中断会让 UI 表现为"崩了/按钮失灵"，必须显式落日志
                Debug.LogError("[DSPMiaoToolbox][Orbit] Update 异常：" + ex);
                _status = L10n.T("内部异常：", "Internal error: ") + ex.Message;
            }
        }

        private static bool InGame()
        {
            return GameMain.instance != null && GameMain.data != null && GameMain.data.localPlanet != null && GameMain.data.localPlanet.star != null;
        }

        private float _stInGameT;  // 自检：进游戏累计秒
        private bool _stDone;
        private float _stLoadT = -10f;
        private int _stLogged;
        private int _stLoadStage;  // 自检读档：0=开窗 1=选条目载入

        /// <summary>自检：按类型名找场景内实例（含未激活，跳过 prefab）。</summary>
        private static MonoBehaviour FindSceneInstance(string typeName)
        {
            MonoBehaviour[] all = Resources.FindObjectsOfTypeAll<MonoBehaviour>();
            for (int i = 0; i < all.Length; i++)
            {
                MonoBehaviour mb = all[i];
                if (mb != null && mb.GetType().Name == typeName && mb.gameObject.scene.IsValid()) return mb;
            }
            return null;
        }

        /// <summary>自检模式（环境变量 DSPMIAO_SELFTEST=1）：主菜单自动点“继续”读档，进游戏 12s 后开窗→戴森球页→进度子页签。</summary>
        private void SelfTestTick()
        {
            if (_stDone) return;
            // mST：标记文件开关（插件目录 selftest.on），环境变量经 Steam 间接启动时不可靠
            string marker = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(GetType().Assembly.Location), "selftest.on");
            if (!System.IO.File.Exists(marker)) return;
            if (_stLogged == 0) { _stLogged = 1; Debug.Log("[ST] 自检模式 ON（标记文件存在）"); }
            if (!InGame())
            {
                _stInGameT = 0f;
                float now = Time.realtimeSinceStartup;
                if (now - _stLoadT > 6f)
                {
                    _stLoadT = now;
                    TryAutoLoad();
                }
                return;
            }
            _stInGameT += Time.deltaTime;
            if (_stInGameT < 12f) return;
            _stDone = true;
            Debug.Log("[ST] 0 自检触发：开窗→戴森球页→进度子页签");
            BlueprintOffsetPlugin p = BlueprintOffsetPlugin.Instance;
            if (p != null) { p._showWindow = true; p._uiTab = 1; }
            SubTab = 4;
            ForceUi();
        }

        /// <summary>取存档条目的文件名（反射常见属性名，取不到返回空串）。</summary>
        private static string EntryName(object entry)
        {
            if (entry == null) return "";
            string[] props = { "saveName", "fileName", "name", "title" };
            foreach (string p in props)
            {
                var pi = entry.GetType().GetProperty(p, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (pi != null && pi.GetValue(entry) is string s && s.Length > 0) return s;
            }
            return "";
        }

        /// <summary>主菜单反射触发“继续游戏”（无人值守读档）。</summary>
        private void TryAutoLoad()
        {
            try
            {
                // 两段式：先点开“载入游戏”窗口，再选第一条存档 → LoadSelectedGame()
                if (_stLoadStage == 0)
                {
                    MonoBehaviour menu = FindSceneInstance("UIMainMenu");
                    System.Reflection.MethodInfo open = menu == null ? null : menu.GetType().GetMethod("OnLoadGameButtonClick",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    if (open == null) { Debug.Log("[ST] 未找到 UIMainMenu.OnLoadGameButtonClick"); return; }
                    Debug.Log("[ST] 打开载入游戏窗口");
                    open.Invoke(menu, null);
                    _stLoadStage = 1;
                    _stLoadT = Time.time;
                    return;
                }
                // stage 1：等窗口条目就绪
                MonoBehaviour win = FindSceneInstance("UILoadGameWindow");
                if (win == null) { Debug.Log("[ST] 载入窗口未出现"); _stLoadStage = 0; return; }
                System.Reflection.FieldInfo entriesF = win.GetType().GetField("entries",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                System.Collections.IEnumerable entries = entriesF == null ? null : entriesF.GetValue(win) as System.Collections.IEnumerable;
                object first = null;
                if (entries != null)
                    foreach (object e in entries)
                    {
                        if (e == null) continue;
                        // 跳过 _autosave/_autosave_errored/_lastexit 等自动档（损坏档常排最前导致读档失败循环）
                        if (EntryName(e).StartsWith("_")) continue;
                        first = e; break;
                    }
                if (first == null) { Debug.Log("[ST] 载入窗口条目未就绪"); return; }
                var selProp = first.GetType().GetProperty("selected"); if (selProp != null) selProp.SetValue(first, true);
                System.Reflection.MethodInfo load = win.GetType().GetMethod("LoadSelectedGame",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (load == null) { Debug.Log("[ST] 未找到 LoadSelectedGame"); return; }
                Debug.Log("[ST] 自动读档触发（LoadSelectedGame）");
                load.Invoke(win, null);
                _stLoadStage = 0;
                _stLoadT = Time.time + 24f;   // 已发起读档：30s 内不再重试（含读盘时间）
            }
            catch (Exception ex)
            {
                Debug.LogError("[ST] 自动读档失败：" + ex);
            }
        }

        // ================= IMGUI 回退渲染用的公开访问器（同一套状态与逻辑） =================

        /// <summary>子页签：0=戴森云规划 1=戴森球生成 2=射线角度 3=轨道弹射。</summary>
        public int SubTab { get { return _tab; } set { _tab = Mathf.Clamp(value, 0, 4); } }

        /// <summary>建设进度页当前选中的星系序号（IMGUI 兜底版与 UGUI 共用）。</summary>
        public int ProgressSel { get { return _progSel; } set { _progSel = Mathf.Max(0, value); } }
        public string StatusText { get { return _status; } }
        public string LogText { get { return _log; } }
        public ScanOutput GammaOutput { get { return _gamma != null && _gamma.Output != null && _gamma.Output.done ? _gamma.Output : null; } }
        public ScanOutput EjectorOutput { get { return _ejector != null && _ejector.Output != null && _ejector.Output.done ? _ejector.Output : null; } }
        /// <summary>当前戴森云轨道标签列表（调 RefreshOrbitList() 后读取）。</summary>
        public IReadOnlyList<string> OrbitLabels { get { return _orbitNames; } }
        public int OrbitSel { get { return _orbitSel; } set { _orbitSel = value; } }
        public bool AllOrbits { get { return _allOrbitsOn; } set { _allOrbitsOn = value; } }
        public bool OcclusionOn { get { return _occlusionOn; } set { _occlusionOn = value; } }
        /// <summary>选中层级 1..kMaxLayerCount；0 = 未选。</summary>
        public int SphereLayerSel { get { return _sphereLayerSel; } set { _sphereLayerSel = value; } }
        public int LayerMax { get { return DysonSphere.kMaxLayerCount; } }
        public bool LayerOccupied(int n)
        {
            DysonSphere s = CloudPlanner.LocalSphere();
            return s != null && n >= 1 && n <= DysonSphere.kMaxLayerCount && s.layersIdBased[n] != null;
        }

        public string PlanetInfoText()
        {
            if (!InGame()) return L10n.T("请先进入游戏并降落在一颗行星上。", "Enter the game and land on a planet first.");
            PlanetData planet = GameMain.data.localPlanet;
            StarData star = planet.star;
            bool locked = Mathf.Approximately((float)planet.rotationPeriod, (float)planet.orbitalPeriod);
            return string.Format(L10n.T(
                "行星：{0}    恒星：{1}（光度 {2:F2}）\n地轴倾角 {3:F1}°    轨道倾角 {4:F1}°    公转周期 {5:F0}s    自转周期 {6:F0}s{7}",
                "Planet: {0}    Star: {1} (luminosity {2:F2})\nAxial tilt {3:F1}°    Orbit incl {4:F1}°    Orbit period {5:F0}s    Rotation period {6:F0}s{7}"),
                planet.displayName, star.displayName, star.luminosity,
                planet.obliquity, planet.orbitInclination, planet.orbitalPeriod, planet.rotationPeriod,
                locked ? L10n.T("（潮汐锁定）", " (tidally locked)") : "");
        }

        /// <summary>云规划信息行；null = 当前没有戴森云数据。</summary>
        public string CloudInfoText()
        {
            DysonSphere sphere = CloudPlanner.LocalSphere();
            if (sphere == null || sphere.swarm == null || sphere.swarm.orbits == null) return null;
            DysonSwarm swarm = sphere.swarm;
            int used = 0; long sails = 0;
            for (int i = 0; i < swarm.orbits.Length; i++)
                if (swarm.orbits[i].id > 0 && swarm.orbits[i].enabled) { used++; sails += swarm.orbits[i].count; }
            float minR = 0f;
            sphere.QuerySwarmRadius(ref minR);
            return string.Format(L10n.T(
                "当前戴森云：{0}/{1} 条轨道启用，共 {2} 面太阳帆，功率 {3:F2} GW\n安全最小轨道半径：{4:F0} m（恒星 Dyson 半径 {5:F0} m）",
                "Current cloud: {0}/{1} orbits enabled, {2} solar sails total, {3:F2} GW\nSafe minimum orbit radius: {4:F0} m (star Dyson radius {5:F0} m)"),
                used, DysonSwarm.kMaxOrbit, sails, (double)swarm.energyGenCurrentTick * 60.0 / 1000000.0 / 1000.0,
                minR, sphere.starData.dysonRadius * 40000.0);
        }

        /// <summary>球生成信息行；null = 当前没有戴森球数据。</summary>
        public string SphereInfoText()
        {
            DysonSphere sphere = CloudPlanner.LocalSphere();
            if (sphere == null || sphere.starData == null) return null;
            return string.Format(L10n.T(
                "戴森球：{0}/{1} 层    轨道半径范围 {2:F0} ~ {3:F0} m（层间距 {4:F0} m）\n蓝图：{5}",
                "Sphere: {0}/{1} layers    orbit radius range {2:F0} ~ {3:F0} m (layer gap {4:F0} m)\nBlueprint: {5}"),
                sphere.layerCount, DysonSphere.kMaxLayerCount, sphere.minOrbitRadius, sphere.maxOrbitRadius, DysonSphere.kMinOrbitInterval,
                // m17945：空路径 = 内置60节点足球 蓝图（模组自带，不依赖本机文件）
                string.IsNullOrEmpty(_spherePaster.blueprintPath) ? L10n.T("内置蓝图（60节点足球）", "Built-in blueprint (60-node geodesic)") : _spherePaster.blueprintPath);
        }

        /// <summary>m07572：角度倍率行文案。</summary>
        private static string GammaRateText()
        {
            // m07797：滑条语义 = 对日角度计算间隔（节流每帧重算），1=每帧原版，越大越省 CPU
            // m07970：SampleAndHoldSim 在场时它自带 gamma 降频层 → 本滑条让位（直通）
            if (GammaAngleRateFeature.SashEnabled)
                return L10n.T(
                    "检测到 SampleAndHoldSim：其自带 gamma 降频，本滑条自动让位（不生效）",
                    "SampleAndHoldSim detected: it already throttles gamma — this slider yields (inactive)");
            return L10n.T(
                "对日角度计算间隔：" + GammaAngleRateFeature.Rate + " tick（1=每帧重算·原版；越大重算越稀、间隔内线性外推，功率连续不闪）",
                "Sun-angle recompute interval: " + GammaAngleRateFeature.Rate + " ticks (1 = every frame, vanilla; higher = less recomputing, linearly interpolated in between — smooth power, no flicker)");
        }

        /// <summary>射线估算行；null = 无扫描结果或原型功率未知。</summary>
        public string GammaEstimateText()        {
            ScanOutput o = GammaOutput;
            if (o == null) return null;
            float protoMw = GammaProtoMw();
            if (protoMw <= 0f) return null;
            // 官方口径（PowerGeneratorComponent.MaxOutputCurrent_Gamma）：
            // capacity = strength × (1+warmup×1.5) × (催化剂>0?catAb:1) × (1+增幅) × (产物>0?8:1) × genEnergyPerTick
            // 光子模式满预热（无透镜/无增幅）= genEnergyPerTick × 2.5 × 8 = ×20；游戏 UI 显示同值。
            float peakMw = protoMw * 20f;
            return string.Format(L10n.T(
                "单台接收器（无透镜、满预热、光子模式）估算：平均 {0:F1} MW / 峰值 {1:F1} MW",
                "Single receiver estimate (no lens, fully warmed, photon mode): avg {0:F1} MW / peak {1:F1} MW"),
                o.bestBandScore * peakMw, peakMw);
        }

        /// <summary>
        /// 戴森球应力系统等级（m17810）。游戏没有直接的“等级”字段——每级应力科技给
        /// history.dysonNodeLatitude 累加 10°（UnlockTechFunction IL_0451 分支，节点纬度上限度数），
        /// 等级 = Round(lat ÷ 10)；0~6 级。-1 = 不在游戏内，无法判断。
        /// </summary>
        public static int StressTechLevel()
        {
            if (GameMain.instance == null || GameMain.data == null || GameMain.data.history == null) return -1;
            return Mathf.RoundToInt(GameMain.data.history.dysonNodeLatitude * 0.1f);
        }

        /// <summary>应力等级不足（&lt;6 级）的红字警告；满级或无法判断返回 null。</summary>
        public static string StressWarnText()
        {
            int lv = StressTechLevel();
            if (lv < 0 || lv >= 6) return null;
            return string.Format(L10n.T(
                "⚠ 戴森球应力系统仅 {0} 级（节点纬度上限 {1}°，满级 6 级 = 60°）——全球分布蓝图的高纬度节点超出上限，粘贴后无法形成完整戴森球。请先把应力系统研究到 6 级。",
                "⚠ Dyson sphere stress system is only level {0} (node latitude cap {1}°; max level 6 = 60°) — high-latitude nodes of the global-layout blueprint exceed the cap and cannot form a complete sphere after pasting. Research the stress system to level 6 first."),
                lv, lv * 10);
        }

        /// <summary>
        /// 当前太阳帆寿命（m17854）。history.solarSailLife（秒，浮点）= 模式基础值 + 太阳帆寿命科技逐级累加
        /// （UnlockTechFunction IL_02FC 分支直接 add），即戴森云里每张帆的当前寿命。
        /// null = 不在游戏内无法判断。
        /// </summary>
        public static string SailLifeText()
        {
            if (GameMain.instance == null || GameMain.data == null || GameMain.data.history == null) return null;
            float s = GameMain.data.history.solarSailLife;
            return string.Format(L10n.T(
                "当前太阳帆寿命科技：戴森云帆寿命 {0:F0} 秒（约 {1} 分钟）。",
                "Current solar-sail lifetime tech: cloud sail lifetime {0:F0} s (≈ {1} min)."), s, (s / 60f).ToString("F1"));
        }

        public void RefreshOrbitList() { _orbitIds.Clear(); RefreshOrbitPills(); }

        internal static string Pct(float v) { return (v * 100f).ToString("F1") + "%"; }

        // ================= 行动作（UGUI 按钮与 IMGUI 回退共用） =================

        public void CalcGamma()
        {
            // m19068：目标行星可筛选（默认当前星球）——sphereFactor 按该行星日距算（target 语义见 m18922）
            PlanetData planet = _calcTargetPlanet != null ? _calcTargetPlanet : GameMain.data.localPlanet;
            _ejector = null;
            // m19886：射线接收器改用自转周期窗口（当前季节单日平均）——快自转行星
            // 全年平均所有纬度≈50%（昼夜均分），只有单日窗口能给出纬度梯度
            _samples = ScanSamples.SampleCache.Get(planet, OrbitMath.SampleCount, false, ScanSamples.SampleWindowMode.RotationDay);
            _gamma = new GammaScanner();
            _gamma.target = planet;
            _gammaBars.ResetAnim();   // m19148：每次点击计算都重新演示一遍（从 0 同时生长）
            _gamma.Start(_samples);
        }

        public void CalcEjector()
        {
            PlanetData planet = _calcTargetPlanet != null ? _calcTargetPlanet : GameMain.data.localPlanet;   // m19068
            if (_orbitIds.Count == 0)
            {
                // m01692（审查 P2）：全轨道模式同样依赖戴森云数据，空云必须给反馈而非静默返回
                _status = L10n.T("戴森云为空：请先发射太阳帆（或在戴森云规划页一键生成轨道）再计算",
                    "Dyson cloud is empty: launch solar sails first (or one-click generate orbits on the Dyson Cloud tab), then calculate.");
                _statusTab = _tab;   // m17622：只在本页签显示
                return;
            }
            _gamma = null;
            // 弹射器发射窗口用联合周期窗口（公转×自转最小公共周期）：窗口受自转相位影响，
            // 仅铺公转周期会让评分随点击时刻漂移（离线实证 r=3.17 躺平 6.5%/相位 15%）。
            _samples = ScanSamples.SampleCache.Get(planet, OrbitMath.SampleCount, _occlusionOn, ScanSamples.SampleWindowMode.Joint);
            _ejector = new EjectorScanner();
            if (_allOrbitsOn)
            {
                // 综合已规划全部轨道（≤20 层自动轨道），按当前戴森云实际规划
                _ejector.multiUps = _orbitUps.ToArray();
                _ejector.multiRadii = _orbitRadii.ToArray();
            }
            else
            {
                _orbitSel = Mathf.Clamp(_orbitSel, 0, _orbitIds.Count - 1);
                _ejector.orbitId = _orbitIds[_orbitSel];
                _ejector.orbitUp = _orbitUps[_orbitSel];
                _ejector.orbitRadius = _orbitRadii[_orbitSel];
            }
            _ejector.occlusionOn = _occlusionOn;
            // m18498：玩家当前纬度（行星本地坐标 y 分量 = 北轴），用于在纬度收益表中标注当前档；
            // m19068：目标是其它星球时当前纬度无意义，不标注
            bool onTargetPlanet = planet == GameMain.data.localPlanet;
            Vector3 ppos = GameMain.mainPlayer != null ? GameMain.mainPlayer.position : Vector3.zero;
            float pmag = ppos.magnitude;
            _ejector.currentLatDeg = onTargetPlanet && pmag > 1f
                ? Mathf.Asin(Mathf.Clamp(ppos.y / pmag, -1f, 1f)) * Mathf.Rad2Deg : 999f;
            _ejBars.ResetAnim();   // m19148：每次点击计算都重新演示一遍（从 0 同时生长）
            _ejector.Start(_samples);
        }

        // ================= 星系评分（m18781：射线/弹射全行星排行榜，从高到低） =================

        /// <summary>启动当前恒星系全行星评分。只算可建造行星：气巨/冰巨同为 EPlanetType.Gas，直接排除。</summary>
        public void RunRank(bool gamma)
        {
            if (!InGame()) return;
            StarData star = GameMain.data.localStar;
            if (star == null || star.planets == null) { _status = L10n.T("当前不在恒星系内", "Not inside a star system"); _statusTab = gamma ? 2 : 3; return; }
            if (!gamma && _orbitIds.Count == 0)
            {   // 弹射器评分依赖戴森云轨道（综合/单选都以云为数据源）
                _status = L10n.T("戴森云为空：请先发射太阳帆（或在戴森云规划页一键生成轨道）再评分",
                    "Dyson cloud is empty: launch solar sails first (or one-click generate orbits on the Dyson Cloud tab), then rank.");
                _statusTab = 3; ForceUi(); return;
            }
            List<PlanetData> ps = new List<PlanetData>();
            for (int i = 0; i < star.planetCount; i++)
            {
                PlanetData p = star.planets[i];
                if (p != null && p.type != EPlanetType.Gas) ps.Add(p);
            }
            if (ps.Count == 0) { _status = L10n.T("本恒星系没有可建造行星", "No buildable planets in this system"); _statusTab = gamma ? 2 : 3; ForceUi(); return; }
            _rankGammaMode = gamma;
            _rankPlanets = ps;
            _rankIdx = 0;
            _rankEntries.Clear();
            _rankScan = null;
            _rankRunning = true;
            _statusTab = gamma ? 2 : 3;
            _status = string.Format(L10n.T("星系评分 0/{0}…", "Ranking 0/{0}…"), ps.Count);
            StartRankPlanet();
            ForceUi();
        }

        private void StartRankPlanet()
        {
            PlanetData planet = _rankPlanets[_rankIdx];
            bool occ = !_rankGammaMode && _occlusionOn;
            // m19886：接收器评分用单自转窗口（当前季节单日平均）；弹射器评分用联合周期窗口
            // （公转×自转最小公共周期）——发射窗口随点击时刻漂移的根因即自转相位未纳入（离线实证）。
            ScanSamples.SampleWindowMode winMode = _rankGammaMode
                ? ScanSamples.SampleWindowMode.RotationDay
                : ScanSamples.SampleWindowMode.Joint;
            ScanSamples samples = ScanSamples.SampleCache.Get(planet, OrbitMath.SampleCount, occ, winMode);
            SteppedGridScanner scan;
            if (_rankGammaMode)
            {   // 接收器评分：无遮挡（与 CalcGamma 一致）；m18922 注入目标行星——
                // sphereFactor 必须按被评行星的 sunDistance 算（近的行星会饱和到 100%）
                GammaScanner gs = new GammaScanner();
                gs.target = planet;
                scan = gs;
            }
            else
            {   // 弹射器评分：跟随页面开关（综合全部轨道/单轨、行星遮挡），云属于恒星系，对全行星通用
                EjectorScanner es = new EjectorScanner();
                if (_allOrbitsOn)
                {
                    es.multiUps = _orbitUps.ToArray();
                    es.multiRadii = _orbitRadii.ToArray();
                }
                else
                {
                    int sel = Mathf.Clamp(_orbitSel, 0, _orbitIds.Count - 1);
                    es.orbitId = _orbitIds[sel];
                    es.orbitUp = _orbitUps[sel];
                    es.orbitRadius = _orbitRadii[sel];
                }
                es.occlusionOn = occ;
                scan = es;
            }
            scan.Start(samples);
            _rankScan = scan;
            _status = string.Format(L10n.T("星系评分 {0}/{1}：{2} 扫描中…", "Ranking {0}/{1}: {2} scanning…"), _rankIdx + 1, _rankPlanets.Count, planet.displayName);
        }

        /// <summary>Update() 每帧调用：推进当前评分扫描（每帧 ≤4 纬度步），完成一颗自动切下一颗。</summary>
        private void TickRankStep()
        {
            if (!_rankRunning || _rankPlanets == null || _rankPlanets.Count == 0) return;
            try
            {
                if (_rankScan == null || _rankScan.Finished)
                {
                    FinishRankPlanet();
                    if (!_rankRunning) return;
                }
                _rankScan.Step(4);
            }
            catch (Exception ex)
            {
                _rankRunning = false;
                _status = L10n.T("星系评分失败：", "Ranking failed: ") + ex.Message;
                Debug.LogError("[DSPMiaoToolbox][Orbit] 星系评分异常：" + ex);
            }
        }

        private void FinishRankPlanet()
        {
            PlanetData planet = _rankPlanets[_rankIdx];
            ScanOutput o = _rankScan != null ? _rankScan.Output : null;
            RankEntry e = new RankEntry();
            e.Name = planet.displayName;
            // m18869：评分公式 = Σ(12 个纬度带百分比) ÷ 带数 —— 全纬度带平均，而非只取最优带
            if (o != null && o.done && o.bandAvg != null && o.bandAvg.Length > 0)
            {
                float sum = 0f;
                for (int b = 0; b < o.bandAvg.Length; b++) sum += o.bandAvg[b];
                e.Score = sum / o.bandAvg.Length;
            }
            _rankEntries.Add(e);
            _rankIdx++;
            if (_rankIdx >= _rankPlanets.Count)
            {   // 全部完成：从高到低排序写入排行榜
                List<RankEntry> ranked = new List<RankEntry>(_rankEntries);
                ranked.Sort(delegate (RankEntry a, RankEntry b) { return b.Score.CompareTo(a.Score); });
                if (_rankGammaMode) _rankGammaResult = ranked; else _rankEjResult = ranked;
                _rankRunning = false;
                _rankScan = null;
                _status = string.Format(L10n.T("星系评分完成：共 {0} 颗可建造行星", "Ranking done: {0} buildable planets"), _rankEntries.Count);
                ForceUi();
            }
            else
            {
                StartRankPlanet();
            }
        }

        public void RunCloudPlan()
        {   // m02156（用户）：双击确认取消，单击直接执行；m17622：EnsureLocalSphere 按需建球（跨星系迁移后不再失灵）
            DysonSphere sphere = CloudPlanner.EnsureLocalSphere();
            if (sphere == null || sphere.swarm == null) { _status = L10n.T("无法创建戴森球数据（需先进入游戏并降落在一颗行星上）", "Cannot create Dyson sphere data (enter the game and land on a planet first)"); _statusTab = _tab; return; }
            _cloudPlanner.CreateMissingOrbits(sphere);   // 创建空槽位（不覆盖任何已有帆）
            _cloudPlanner.EnablePlannedOrbits(sphere.swarm);
            int removed = _cloudPlanner.TrimExcessOrbits(sphere.swarm);   // m18699：清理旧版多建的超限轨道（官方上限 20，只清 0 帆轨道）
            _orbitSel = 0;
            float minR = 0f;
            sphere.QuerySwarmRadius(ref minR);
            _status = string.Format(L10n.T("云规划完成：全部 {0} 条轨道（含官方#1），半径 ≥ {1:F0} m", "Cloud planning done: all {0} orbits (incl. official #1), radius ≥ {1:F0} m"), DysonSwarm.kMaxOrbit, minR); // m01860 文本随 20 轨道改造更新
            if (removed > 0) _status += string.Format(L10n.T("；清理 {0} 条超限空轨道", "; cleaned {0} over-limit empty orbits"), removed);
            _statusTab = _tab;
            ForceUi();
        }

        public void RunPaste()
        {   // m02156（用户）：双击确认取消，单击直接执行；m17622：EnsureLocalSphere 按需建球（原遇 null 静默返回）
            DysonSphere sphere = CloudPlanner.EnsureLocalSphere();
            if (sphere == null) { _log = L10n.T("无法创建戴森球数据（需先进入游戏并降落在一颗行星上）", "Cannot create Dyson sphere data (enter the game and land on a planet first)"); ForceUi(); return; }
            int maxLayer = DysonSphere.kMaxLayerCount;
            if (_sphereLayerSel < 1)
                _log = L10n.T("请先在上方层级格点选一个空白层级（1~", "Pick an empty layer in the grid above first (1~") + maxLayer + L10n.T("）", ")");
            else
            {
                _log = _spherePaster.PasteBlueprintLayer(sphere, _sphereLayerSel);
                if (_log.StartsWith(L10n.T("粘贴成功", "Paste OK"))) _sphereLayerSel = 0;   // m19492：双语前缀与 SphereBlueprintPlanner 一致
            }
            ForceUi();
        }

        public void RunDelete()
        {   // m02156（用户）：双击确认取消，单击直接执行；m17622：EnsureLocalSphere 按需建球（原遇 null 静默返回）
            DysonSphere sphere = CloudPlanner.EnsureLocalSphere();
            if (sphere == null) { _log = L10n.T("无法创建戴森球数据（需先进入游戏并降落在一颗行星上）", "Cannot create Dyson sphere data (enter the game and land on a planet first)"); ForceUi(); return; }
            if (_sphereLayerSel < 1)
                _log = L10n.T("请先在上方层级格点选一个要删除的层级（● 为已占用层）", "Pick a layer to delete in the grid above first (● = occupied)");
            else
            {
                _log = _spherePaster.RemoveBlueprintLayer(sphere, _sphereLayerSel);
                if (_log.StartsWith(L10n.T("第", "Layer ")) && _log.Contains(L10n.T("已摘除", "removed"))) _sphereLayerSel = 0;   // m19492：双语匹配
            }
            ForceUi();
        }

        public void RunStopRotation()
        {   // m18217（用户）：一键让所有已生成层 orbitAngularSpeed=0（球停止公转）。
            // 反作弊安全：ABN_DysonSphereConstruct 只查 已建成点数×0.9×0.25−500 vs 火箭产量（1503），
            // 不检查任何旋转状态（game-abn-dyson.il.txt 全文无 orbitAngularSpeed/currentAngle 引用）
            DysonSphere sphere = CloudPlanner.EnsureLocalSphere();
            if (sphere == null) { _log = L10n.T("无法创建戴森球数据（需先进入游戏并降落在一颗行星上）", "Cannot create Dyson sphere data (enter the game and land on a planet first)"); ForceUi(); return; }
            int n = 0;
            for (int i = 1; i < sphere.layersIdBased.Length; i++)
            {   // i 从 1 起：layersIdBased[0] 恒 null（AddLayerOnId IL_00AE 对 id≤0 跳过赋值）
                DysonSphereLayer layer = sphere.layersIdBased[i];
                if (layer == null) continue;
                layer.orbitAngularSpeed = 0f;   // Layer.GameTick: currentAngle += ω×0.01666667 → ω=0 即停转
                n++;
            }
            _log = n > 0
                ? L10n.T("已将 ", "Zeroed the angular velocity of ") + n + L10n.T(" 层角速度清零，戴森球不再旋转", " layers — the sphere no longer rotates")
                : L10n.T("当前没有已生成的戴森球层", "No generated sphere layers");
            ForceUi();
        }

        // ================= 内嵌 UGUI（构建进主窗口页签容器，工具箱尺寸） =================

        private static Text NewLabel(Transform parent, string name, float x, float y, float w, float h, int size, Color c, Font font, bool wrap = false)
        {
            return UguiKit.NewText(parent, name, x, y, w, h, size, c, TextAnchor.UpperLeft, false, font, wrap);
        }

        /// <summary>
        /// 构建/重建内嵌 UI（主窗口 BuildUgTabOrbit 调用）。容器由主窗口所有；
        /// 主窗口 teardown/rebuild 会换新容器，这里按容器引用变化自动重建。
        /// 返回内容总高度（供主窗口贴合窗口高度）；构建失败返回 -1（原因已落日志）。
        /// </summary>
        public float EnsureEmbedded(RectTransform container, Font font)
        {
            if (container == null || font == null) return -1f;
            if (_embBuilt && _embRoot == container) { container.sizeDelta = new Vector2(480f, _embH); return _embH; }
            TeardownEmbedded();
            _embRoot = container;
            _embFont = font;
            try
            {
                _pillSpr = UguiKit.SpriteFrom(UguiKit.GenRounded(32, 32, 8f, Color.white, Color.clear, 0f),
                    new Vector4(10f, 10f, 10f, 10f));

                float y = 0f;
                _txtPlanet = NewLabel(container, "orbPlanet", 8f, y, 464f, 50f, 12, TextSub, font, true); y += 54f;

                // 子页签胶囊 ×5：前 4 个一行（110×24，x = 8 + i*114），第 5 个「建设进度」独占第二行
                for (int i = 0; i < 5; i++)
                {
                    string name = TabNames[i];
                    int idx = i;
                    _subBtns[i] = UguiKit.NewPill(container, "osub" + i,
                        i < 4 ? 8f + i * 114f : 8f, i < 4 ? y : y + 26f, 110f, 24f, name, 12, _pillSpr,
                        Neutral, font, () => { _tab = idx; ForceUi(); }); // m01903：页签点击绕过 10Hz 节流，高亮零延迟
                }
                y += 56f;

                float paneTop = y;
                for (int i = 0; i < 5; i++)
                    _tabPanes[i] = UguiKit.NewRect(container, "opane" + i, 0f, paneTop, 480f, 100f);

                // 构建（返回各自量高，容器取最大——无裁剪 mask，过高也不会截断）
                float hMax = 0f;
                hMax = Mathf.Max(hMax, BuildCloudPane(_tabPanes[0], _pillSpr, font));
                hMax = Mathf.Max(hMax, BuildSpherePane(_tabPanes[1], _pillSpr, font));
                hMax = Mathf.Max(hMax, BuildGammaPane(_tabPanes[2], _pillSpr, font));
                hMax = Mathf.Max(hMax, BuildEjectorPane(_tabPanes[3], _pillSpr, font));
                hMax = Mathf.Max(hMax, BuildProgressPane(_tabPanes[4], _pillSpr, font));
                Debug.Log("[ST] 构建完成 hMax=" + hMax);   // mST：自检 checkpoint
                for (int i = 0; i < 5; i++) _tabPanes[i].sizeDelta = new Vector2(480f, hMax);

                y = paneTop + hMax;
                _txtStatus = NewLabel(container, "orbStatus", 8f, y, 464f, 18f, 12, TextSub, font, true);
                y += 20f;

                _embH = y;
                container.sizeDelta = new Vector2(480f, y);
                _embBuilt = true;
                _lastUi = -10f; // m01903：构建完立即刷一轮内容
                return y;
            }
            catch (Exception ex)
            {
                Debug.LogError("[DSPMiaoToolbox][Orbit][UGUI] 内嵌构建失败：" + ex);
                TeardownEmbedded();
                return -1f;
            }
        }

        private float _embH; // 已构建内容高度（EnsureEmbedded 返回值缓存）

        /// <summary>主窗口 teardown/rebuild 时清空全部句柄并销毁自建 sprite（容器里的对象随主窗口销毁）。</summary>
        public void TeardownEmbedded()
        {
            _embBuilt = false;
            _embRoot = null;
            _embH = 0f;
            _embFont = null;
            _txtPlanet = null; _txtStatus = null;
            for (int i = 0; i < 5; i++) { _subBtns[i] = null; _tabPanes[i] = null; }
            _cloudInfo = null; _cloudDesc = null; _btnCloud = null; _txtSailLife = null;
            _layerBtns.Clear();
            _sphereInfo = null; _sphereDesc = null; _btnPaste = null; _btnDelete = null; _btnStopRot = null; _txtSphereLog = null;
            _gammaResult = null; _gammaBars = null; _gammaAdvice = null; _gammaEstimate = null; _btnGammaCalc = null;
            _gammaRateSlider = null; _gammaRateLabel = null;
            _gammaTargetBtn = null; _gammaPopRect = null; _gammaPopOpen = false;   // m19068
            _btnGammaRank = null; _rankGammaRect = null; _rankGammaBoard = null;
            _orbitGrid = null; _orbitBtns.Clear(); _lastSelDrawn = -1;
            _ejResult = null; _ejBars = null; _ejAdvice = null; _ejEmpty = null; _btnEjCalc = null;
            _ejTargetBtn = null; _ejPopRect = null; _ejPopOpen = false;            // m19068
            _btnEjRank = null; _rankEjRect = null; _rankEjBoard = null;
            _rankRunning = false; _rankScan = null; _rankPlanets = null;
            _progHint = null; _progDetail = null; _progBtns.Clear(); _progSel = 0; _progBars = null;
            _progGraph = null;   // mST：teardown 必须连图一起清，否则残废对象被 TickProgress 复用
            if (_pillSpr != null) { Destroy(_pillSpr); _pillSpr = null; } // m01692（审查 P2）：防每帧重建泄漏
            _lastUi = -10f;
        }

        /// <summary>UguiTickMain 每帧驱动；visible = 主窗口可见且停在本页签。内部 10Hz 节流。</summary>
        public void TickEmbedded(bool visible)
        {
            if (!visible || !_embBuilt || _embRoot == null) return;
            float now = Time.realtimeSinceStartup;
            if (now - _lastUi < 0.1f) return;
            _lastUi = now;
            TickUi();
        }

        /// <summary>交互回调调用：下一帧立即 TickUi（跳过节流），保证点击反馈零延迟。</summary>
        private void ForceUi() { _lastUi = -10f; }

        // ================= 每帧同步（布局每帧算、内容变化才写） =================

        private float _lastUi = -10f;
        private float _lastPills = -10f; // m01692（审查 P1）：轨道列表 0.5s 节流，避免每帧 GC 分配

        private void TickUi()
        {
            if (!_embBuilt) return;

            UguiKit.SetText(_txtPlanet, PlanetInfoText());
            // m17622：状态串只显示在发起它的页签（_statusTab==-1 为全局），修复"戴森云为空…"等串页残留
            UguiKit.SetText(_txtStatus, _statusTab == -1 || _statusTab == _tab ? _status : "");

            if (!InGame())
            {
                for (int i = 0; i < 5; i++) UguiKit.SetOn(_tabPanes[i], false);
                return;
            }

            for (int i = 0; i < 5; i++)
            {
                UguiKit.SetOn(_tabPanes[i], _tab == i);
                UguiKit.SetPillColor(_subBtns[i], _tab == i ? TabColors[i] : Neutral);
            }

            // m01692（审查 P0）：分发索引必须与 pane 构建索引一致（云=0 球=1 射线=2 弹射=3 进度=4）
            if (_tab == 2) TickGamma();
            else if (_tab == 3) TickEjector();
            else if (_tab == 4) TickProgress();
            else if (_tab == 0) TickCloud();
            else TickSphere();
        }

        // ---------- 子页签 0：戴森云规划 ----------
        private float BuildCloudPane(RectTransform pane, Sprite pillSpr, Font font)
        {
            float y = 0f;
            _cloudInfo = NewLabel(pane, "cloudInfo", 8f, y, 464f, 46f, 12, TextMain, font, true); y += 50f;
            _btnCloud = UguiKit.NewPill(pane, "btnCloud", 8f, y, 464f, 26f, "", 12, pillSpr, GreenOp, font, RunCloudPlan); y += 30f;
            _cloudDesc = NewLabel(pane, "cloudDesc", 8f, y, 464f, 118f, 12, TextSub, font, true);
            _cloudDesc.text = CloudDescText; y += 122f;
            _txtSailLife = NewLabel(pane, "sailLife", 8f, y, 464f, 20f, 12, SailGreen, font); y += 24f; // m17854：红框位绿字
            NewLabel(pane, "cloudFib", 8f, y, 464f, 150f, 12, TextSub, font, true).text = CloudFibText; y += 154f;
            return y;
        }

        private void TickCloud()
        {   // m17622：按钮常驻（它正是"无云→生成云"的入口），只按数据有无切换信息行文案——
            // 原先无云时把按钮藏掉，跨星系迁移（新恒星 dysonSpheres[index]==null）后按钮永久丢失
            string info = CloudInfoText();
            UguiKit.SetOn(_btnCloud.gameObject, true);
            UguiKit.SetText(_txtSailLife, SailLifeText()); // m17854：帆寿命实时跟随科技等级（10Hz 节流）
            Text lt = UguiKit.PillLabel(_btnCloud);
            if (lt == null) lt = _btnCloud.GetComponentInChildren<Text>(true);
            UguiKit.SetText(lt, L10n.T("一键生成 20 轨道均匀戴森云（斐波那契分布，含官方轨道 #1，单击直接执行）",
                "One-click: generate 20 uniform cloud orbits (Fibonacci layout, incl. official orbit #1 — single click runs it)"));
            if (info == null)
            {
                UguiKit.SetText(_cloudInfo, L10n.T(
                    "当前恒星还没有戴森云数据——直接点下方按钮即可一键生成（首次会自动创建戴森球数据）。\n若提示无法创建，请先进游戏降落到一颗行星上。",
                    "This star has no Dyson cloud data yet — just click the button below to generate in one click (the first time auto-creates sphere data).\nIf it says creation failed, enter the game and land on a planet first."));
                return;
            }
            UguiKit.SetText(_cloudInfo, info);
        }

        // ---------- 子页签 1：戴森球生成 ----------
        private float BuildSpherePane(RectTransform pane, Sprite pillSpr, Font font)
        {
            float y = 0f;
            NewLabel(pane, "lblLayer", 8f, y, 464f, 16f, 12, TextSub, font).text =
                L10n.T("层级选择（空层=粘贴目标，● 层=删除目标，均可点选）",
                    "Layer picker (empty layer = paste target, ● layer = delete target — both clickable)");
            y += 20f;
            int rows = (DysonSphere.kMaxLayerCount + 4) / 5;
            for (int n = 1; n <= DysonSphere.kMaxLayerCount; n++)
            {
                int layer = n;
                Button b = UguiKit.NewPill(pane, "layer" + n, 8f + (n - 1) % 5 * 92f, y + (n - 1) / 5 * 26f,
                    88f, 22f, n.ToString(), 12, pillSpr, Neutral, font, () => { _sphereLayerSel = layer; ForceUi(); });
                _layerBtns.Add(b);
            }
            y += rows * 26f + 4f;
            _sphereInfo = NewLabel(pane, "sphereInfo", 8f, y, 464f, 48f, 12, TextMain, font, true); y += 52f;
            _btnPaste = UguiKit.NewPill(pane, "btnPaste", 8f, y, 464f, 26f, "", 12, pillSpr, GreenOp, font, RunPaste); y += 30f;
            _btnDelete = UguiKit.NewPill(pane, "btnDelete", 8f, y, 464f, 26f, "", 12, pillSpr, RedOp, font, RunDelete); y += 30f;
            _btnStopRot = UguiKit.NewPill(pane, "btnStopRot", 8f, y, 464f, 26f, "", 12, pillSpr, YellowOp, font, RunStopRotation); y += 30f;
            _sphereDesc = NewLabel(pane, "sphereDesc", 8f, y, 464f, 148f, 12, TextSub, font, true);
            _sphereDesc.text = SphereDescText; y += 152f;
            _txtSphereLog = NewLabel(pane, "sphereLog", 8f, y, 464f, 48f, 12, TextSub, font, true); y += 52f;
            return y;
        }

        private void TickSphere()
        {   // m17622：层级格/粘贴/删除常驻（粘贴本身就会按需创建戴森球数据），无数据只换信息行文案——
            // 原先无球时整体隐藏，跨星系迁移后按钮永久丢失
            string info = SphereInfoText();
            UguiKit.SetOn(_btnPaste.gameObject, true);
            UguiKit.SetOn(_btnDelete.gameObject, true);
            UguiKit.SetOn(_btnStopRot.gameObject, true);
            for (int i = 0; i < _layerBtns.Count; i++)
            {
                int n = i + 1;
                bool occupied = LayerOccupied(n);
                UguiKit.SetOn(_layerBtns[i].gameObject, true);
                UguiKit.SetText(UguiKit.PillLabel(_layerBtns[i]), n + (occupied ? " ●" : ""));
                UguiKit.SetPillColor(_layerBtns[i], _sphereLayerSel == n ? Accent : (occupied ? PanelBg : Neutral));
            }
            if (info == null)
            {
                UguiKit.SetText(_sphereInfo, L10n.T(
                    "当前恒星还没有戴森球数据——选好层级直接点下方按钮即可（首次粘贴会自动创建戴森球数据）。",
                    "This star has no Dyson sphere data yet — pick a layer and click a button below (the first paste auto-creates sphere data)."));
            }
            else
            {
                UguiKit.SetText(_sphereInfo, info);
            }
            UguiKit.SetText(UguiKit.PillLabel(_btnPaste),
                L10n.T("粘贴蓝图生成戴森球层（60节点足球，单击直接执行）",
                    "Paste blueprint as a new sphere layer (60-node geodesic — single click runs it)"));
            UguiKit.SetText(UguiKit.PillLabel(_btnDelete),
                L10n.T("删除所选层（点选 ● 层后单击执行，后台线程释放防卡顿，不返还太阳帆）",
                    "Delete selected layer (pick a ● layer then click; freed on a background thread to avoid stutter — sails are NOT refunded)"));
            UguiKit.SetText(UguiKit.PillLabel(_btnStopRot),
                L10n.T("戴森球不旋转（角速度=0，对所有已生成层生效）",
                    "Stop sphere rotation (ω=0 — applies to all generated layers)"));
            // m17810：应力系统 <6 级时日志位显示红字警告（红框位置），满级时照常显示操作日志
            string warn = StressWarnText();
            if (warn != null)
            {
                UguiKit.SetText(_txtSphereLog, warn);
                _txtSphereLog.color = WarnRed;
            }
            else
            {
                UguiKit.SetText(_txtSphereLog, _log);
                _txtSphereLog.color = TextSub;
            }
        }

        // ---------- 子页签 2：射线角度计算器 ----------
        private float BuildGammaPane(RectTransform pane, Sprite pillSpr, Font font)
        {
            // m07670/m07685/m07704（用户）：文本行留顶部第一行不动；滑条与文本间空一行（滑条在第三行）；滑条与目标行星间再空一行；底部留一行。
            float y = 0f;
            // m07572/m07797（用户）：对日角度计算间隔滑条 1~30（默认 1=每帧重算，原版）。节流 EnergyCap_Gamma_Req。
            _gammaRateLabel = NewLabel(pane, "gammaRateLabel", 8f, y + 4f, 464f, 16f, 12, TextMain, font);
            UguiKit.SetText(_gammaRateLabel, GammaRateText());
            y += 56f;
            _gammaRateSlider = UguiKit.NewSlider(pane, "gammaRateSlider", 8f, y, 464f, 16f,
                GammaAngleRateFeature.MinRate, GammaAngleRateFeature.MaxRate, GammaAngleRateFeature.Rate, true,
                new Color(0.18f, 0.20f, 0.24f, 0.9f), new Color(0.35f, 0.78f, 0.42f, 0.9f), new Color(0.95f, 0.95f, 0.98f, 1f),
                v =>
                {
                    int r = Mathf.RoundToInt(v);
                    GammaAngleRateFeature.SetRate(r);
                    UguiKit.SetText(_gammaRateLabel, GammaRateText());
                });
            y += 26f;
            y += 28f;   // m07695：目标行星行前再空一行
            // m19068（用户）：红框位置加目标行星筛选——默认当前星球，其它星球从内到外，免去逐星球跑图
            BuildTargetPicker(pane, pillSpr, font, ref _gammaTargetBtn, ref _gammaPopRect, ref _gammaPopOpen, y); y += 28f;
            _gammaTargetBtn.onClick.AddListener(() => ToggleTargetPop(true));
            _btnGammaCalc = UguiKit.NewPill(pane, "btnGamma", 8f, y, 464f, 26f,
                L10n.T("计算目标行星射线接收器最优经纬度（单日平均·当前季节，720 时刻）",
                    "Calc the target planet's optimal ray-receiver lat/long (single-day avg · current season, 720 ticks)"), 12, pillSpr, GreenOp, font, CalcGamma); y += 30f;
            _gammaResult = UguiKit.NewRect(pane, "gammaResult", 8f, y, 464f, 364f);
            _gammaBars = LatBands.Build(_gammaResult, font);
            _gammaAdvice = NewLabel(_gammaResult, "advice", 0f, 250f, 464f, 90f, 12, TextMain, font, true);
            _gammaEstimate = NewLabel(_gammaResult, "estimate", 0f, 344f, 464f, 16f, 12, TextSub, font);
            y += 368f;
            // m18905（用户）：评分按钮从页签顶部移到评分榜正上方（与估算行、榜单相邻）
            _btnGammaRank = UguiKit.NewPill(pane, "btnGammaRank", 8f, y, 464f, 26f,
                RankBtnText(), 12, pillSpr, GreenOp, font,
                () => RunRank(true)); y += 30f;
            _rankGammaRect = UguiKit.NewRect(pane, "rankGamma", 8f, y, 464f, 176f);
            _rankGammaBoard = RankBoard.Build(_rankGammaRect, font);
            y += 180f;
            return y + 28f;   // m07670：底部再留一行 → 窗口总高 +56（两行）
        }

        private void TickGamma()
        {
            ScanOutput o = GammaOutput;
            UguiKit.SetOn(_gammaResult, o != null);
            // m19242（审查）：评分榜展示/动画移出早退——只点星系评分、没点过计算时排行榜也要显示和推进
            if (o != null)
            {
                _gammaBars.Set(o, BandsHeaderGamma);
                _gammaBars.Tick(Time.deltaTime);
                UguiKit.SetText(_gammaAdvice, o.advice);
                string est = GammaEstimateText();
                UguiKit.SetOn(_gammaEstimate.gameObject, est != null);
                if (est != null) UguiKit.SetText(_gammaEstimate, est);
            }
            else
            {
                _gammaBars.ResetAnim();
            }
            if (_rankGammaResult != null) UguiKit.SetOn(_rankGammaRect.gameObject, true);
            _rankGammaBoard.Set(_rankGammaResult, L10n.T(
                "── 星系评分：射线接收器（全纬度带均分÷带数，从高到低） ──",
                "── Galaxy rank: ray receiver (avg over latitude bands ÷ band count, high → low) ──"));
            _rankGammaBoard.Tick(Time.deltaTime);   // m19148：排行榜条形生长动画
        }

        // ---------- 子页签 3：轨道弹射计算器 ----------
        private float BuildEjectorPane(RectTransform pane, Sprite pillSpr, Font font)
        {
            float y = 0f;
            NewLabel(pane, "lblOrbit", 8f, y, 464f, 16f, 12, TextSub, font).text = L10n.T(
                "目标轨道（点选单个轨道计算）：",
                "Target orbits (click one orbit to calculate):");
            y += 20f;
            _orbitGrid = UguiKit.NewRect(pane, "orbitGrid", 8f, y, 464f, 62f);
            _ejEmpty = NewLabel(pane, "ejEmpty", 8f, y, 464f, 16f, 12, TextSub, font);
            _ejEmpty.text = L10n.T("（戴森云为空——先到『戴森云规划』生成轨道）",
                "(Dyson cloud is empty — generate orbits on the Dyson Cloud tab first)");
            // m19242（用户）：胶囊只显示编号（#1~#30），10 列窄胶囊；21~30 条轨道 3 行 ×20px = 62px 网格即够，
            // 相比旧 5 列×5 行布局收回 74px 高度（m19001 的 +48px 面板加高随之作废）
            y += 66f;
            UguiKit.NewToggle(pane, "tgAllOrbits", 8f, y, 16f,
                L10n.T("综合已规划全部轨道计算（任一轨道开窗即可发射，忽略上方单选；默认）",
                    "Calculate over ALL planned orbits (any orbit's window allows launch; ignores the single pick above; default)"),
                440f, 12, TextMain, font, _allOrbitsOn, v => _allOrbitsOn = v); y += 20f;
            UguiKit.NewToggle(pane, "tgOcclusion", 8f, y, 16f,
                L10n.T("考虑行星遮挡（包络 半径+120 m，与游戏本体一致）",
                    "Account for planet occlusion (envelope radius+120 m, same as the vanilla game)"), 440f, 12, TextMain, font, _occlusionOn,
                v => _occlusionOn = v); y += 24f;
            // m19068：目标行星筛选（红框位置），同射线页
            BuildTargetPicker(pane, pillSpr, font, ref _ejTargetBtn, ref _ejPopRect, ref _ejPopOpen, y); y += 28f;
            _ejTargetBtn.onClick.AddListener(() => ToggleTargetPop(false));
            _btnEjCalc = UguiKit.NewPill(pane, "btnEj", 8f, y, 464f, 26f,
                L10n.T("计算目标行星轨道弹射器最优经纬度（联合周期窗口占比，720 时刻）",
                    "Calc the target planet's optimal orbit-ejector lat/long (year window share, 720 ticks)"), 12, pillSpr, GreenOp, font, CalcEjector); y += 30f;
            _ejResult = UguiKit.NewRect(pane, "ejResult", 8f, y, 464f, 350f);
            _ejBars = LatBands.Build(_ejResult, font);
            _ejAdvice = NewLabel(_ejResult, "advice", 0f, 250f, 464f, 96f, 12, TextMain, font, true);
            y += 354f;
            _btnEjRank = UguiKit.NewPill(pane, "btnEjRank", 8f, y, 464f, 26f,
                RankBtnText(), 12, pillSpr, GreenOp, font,
                () => RunRank(false)); y += 30f;
            _rankEjRect = UguiKit.NewRect(pane, "rankEj", 8f, y, 464f, 176f);
            _rankEjBoard = RankBoard.Build(_rankEjRect, font);
            y += 180f;
            return y;
        }

        // ---------- 目标行星筛选（m19068：默认当前星球，其它可建造行星从内到外，点行即选） ----------

        /// <summary>星系评分按钮文案（射线/弹射两页共用，m19492 接 L10n）。</summary>
        private static string RankBtnText()
        {
            return L10n.T("星系评分：全行星排行榜（可建造行星，气巨/冰巨除外，从高到低）",
                "Rank planets: full-system leaderboard (buildable planets only, gas/ice giants excluded, high → low)");
        }

        private string TargetLabel()
        {
            PlanetData p = _calcTargetPlanet;
            PlanetData cur = GameMain.data != null ? GameMain.data.localPlanet : null;
            if (p == null || p == cur) return L10n.T("目标行星：当前星球 ▾", "Target planet: current ▾");
            return L10n.T("目标行星：", "Target planet: ") + p.displayName + " ▾";
        }

        private void BuildTargetPicker(RectTransform pane, Sprite pillSpr, Font font,
            ref Button btn, ref RectTransform pop, ref bool open, float y)
        {
            btn = UguiKit.NewPill(pane, "btnTarget", 8f, y, 464f, 24f, TargetLabel(), 12, pillSpr, Neutral, font, null);
            pop = UguiKit.NewRect(pane, "targetPop", 8f, y + 26f, 464f, 0f);
            UguiKit.SetOn(pop.gameObject, false);
        }

        /// <summary>展开/收起目标行星下拉（懒重建：每次展开重建行列表并按当前选择着色）。</summary>
        private void ToggleTargetPop(bool gamma)
        {
            if (gamma) _gammaPopOpen = !_gammaPopOpen; else _ejPopOpen = !_ejPopOpen;
            RefreshTargetPop();
        }

        private void RefreshTargetPop()
        {
            List<PlanetData> ps = BuildablePlanets();
            BuildPop(_gammaPopRect, ps, _gammaPopOpen);
            BuildPop(_ejPopRect, ps, _ejPopOpen);
        }

        /// <summary>可建造行星（内→外，star.planets 顺序即轨道序）；气巨/冰巨 EPlanetType.Gas 排除，与星系评分一致。</summary>
        private List<PlanetData> BuildablePlanets()
        {
            List<PlanetData> ps = new List<PlanetData>();
            StarData star = GameMain.data != null ? GameMain.data.localStar : null;
            if (star != null && star.planets != null)
                for (int i = 0; i < star.planetCount; i++)
                {
                    PlanetData p = star.planets[i];
                    if (p != null && p.type != EPlanetType.Gas) ps.Add(p);
                }
            return ps;
        }

        private void BuildPop(RectTransform pop, List<PlanetData> ps, bool open)
        {
            if (pop == null) return;
            for (int i = pop.childCount - 1; i >= 0; i--) Destroy(pop.GetChild(i).gameObject);
            UguiKit.SetOn(pop.gameObject, open);
            if (!open) return;
            pop.SetAsLastSibling();   // m19068：展开时置顶——面板里按钮/结果都是后建的兄弟节点，不置顶会被盖住点不到
            PlanetData cur = GameMain.data != null ? GameMain.data.localPlanet : null;
            AddPickRow(pop, null, cur != null
                ? L10n.T("当前星球：", "Current planet: ") + cur.displayName + L10n.T("（默认）", " (default)")
                : L10n.T("当前星球（默认）", "Current planet (default)"), 0);
            int row = 1;
            for (int i = 0; i < ps.Count; i++)
            {
                PlanetData p = ps[i];
                if (p == cur) continue;   // 当前星球已在首行
                AddPickRow(pop, p, p.displayName, row++);
            }
            pop.sizeDelta = new Vector2(464f, row * 24f);
        }

        private void AddPickRow(RectTransform pop, PlanetData p, string label, int row)
        {
            PlanetData chosen = p;
            bool selected = p == _calcTargetPlanet;
            Button b = UguiKit.NewPill(pop, "row" + row, 0f, row * 24f, 464f, 22f, label, 11, _pillSpr,
                selected ? Accent : Neutral, _embFont, () =>
                {
                    _calcTargetPlanet = chosen;
                    CloseTargetPops();
                });
            UguiKit.SetPillColor(b, selected ? Accent : Neutral);
        }

        private void CloseTargetPops()
        {
            _gammaPopOpen = false; _ejPopOpen = false;
            if (_gammaTargetBtn != null) UguiKit.SetText(UguiKit.PillLabel(_gammaTargetBtn), TargetLabel());
            if (_ejTargetBtn != null) UguiKit.SetText(UguiKit.PillLabel(_ejTargetBtn), TargetLabel());
            if (_gammaPopRect != null) UguiKit.SetOn(_gammaPopRect.gameObject, false);
            if (_ejPopRect != null) UguiKit.SetOn(_ejPopRect.gameObject, false);
        }

        /// <summary>轨道选择胶囊：轨道集变化时重建（懒重建，不每帧 Destroy）；每 0.5s 的变化比对全程零分配。
        /// m19242（用户）：胶囊只显示编号（#1~#30），10 列窄胶囊（42px），3 行容纳 30 条轨道。</summary>
        private void RefreshOrbitPills()
        {
            DysonSphere sphere = CloudPlanner.LocalSphere();
            DysonSwarm swarm = sphere != null ? sphere.swarm : null;
            // 零分配比对：逐项对齐既有列表，任一不一致（id/半径/法向/条数）即判定重建
            int n = 0;
            bool changed = false;
            if (swarm != null && swarm.orbits != null)
            {
                for (int i = 0; i < swarm.orbits.Length; i++)
                {
                    SailOrbit o = swarm.orbits[i];
                    if (o.id <= 0 || !o.enabled) continue;
                    if (n < _orbitIds.Count && _orbitIds[n] == o.id
                        && Mathf.Approximately(_orbitRadii[n], o.radius) && _orbitUps[n] == o.up) { n++; continue; }
                    changed = true;
                    break;
                }
            }
            if (n != _orbitIds.Count) changed = true;
            if (!changed) return;

            _orbitIds.Clear(); _orbitRadii.Clear(); _orbitUps.Clear(); _orbitNames.Clear();
            if (swarm != null && swarm.orbits != null)
                for (int i = 0; i < swarm.orbits.Length; i++)
                {
                    SailOrbit o = swarm.orbits[i];
                    if (o.id <= 0 || !o.enabled) continue;
                    _orbitIds.Add(o.id);
                    _orbitRadii.Add(o.radius);
                    _orbitUps.Add(o.up);
                    _orbitNames.Add("#" + o.id);   // m19242：只留编号
                }

            for (int i = 0; i < _orbitBtns.Count; i++) Destroy(_orbitBtns[i].gameObject);
            _orbitBtns.Clear();
            _lastSelDrawn = -1;   // 重建后强制重刷一次选中染色
            UguiKit.SetOn(_ejEmpty, _orbitIds.Count == 0);
            for (int i = 0; i < _orbitNames.Count; i++)
            {
                string label = _orbitNames[i];
                int idx = i;
                Button b = UguiKit.NewPill(_orbitGrid, "orbit" + i, 4f + (i % 10) * 46f, 2f + (i / 10) * 20f,
                    42f, 16f, label, 10, _pillSpr, Neutral, _embFont, () => { _orbitSel = idx; ForceUi(); });
                _orbitBtns.Add(b);
            }
        }

        private void TickEjector()
        {
            float now = Time.realtimeSinceStartup;
            if (now - _lastPills > 0.5f) { _lastPills = now; RefreshOrbitPills(); }
            _orbitSel = _orbitIds.Count > 0 ? Mathf.Clamp(_orbitSel, 0, _orbitIds.Count - 1) : 0;
            if (_orbitSel != _lastSelDrawn)
            {
                for (int i = 0; i < _orbitBtns.Count; i++)
                    UguiKit.SetPillColor(_orbitBtns[i], i == _orbitSel ? Accent : Neutral);
                _lastSelDrawn = _orbitSel;
            }

            ScanOutput o = EjectorOutput;
            UguiKit.SetOn(_ejResult, o != null);
            if (o != null)
            {
                _ejBars.Set(o, BandsHeaderEjector);
                _ejBars.Tick(Time.deltaTime);
                UguiKit.SetText(_ejAdvice, o.advice);
            }
            else
            {
                _ejBars.ResetAnim();
            }
            if (_rankEjResult != null) UguiKit.SetOn(_rankEjRect.gameObject, true);
            _rankEjBoard.Set(_rankEjResult, L10n.T(
                "── 星系评分：轨道弹射器（全纬度带均分÷带数，从高到低） ──",
                "── Galaxy rank: orbit ejector (avg over latitude bands ÷ band count, high → low) ──"));
            _rankEjBoard.Tick(Time.deltaTime);   // m19148：排行榜条形生长动画
        }

        // ---------- 子页签 4：戴森球建设进度（用户：筛选有戴森球的星系，结构点数/细胞点数/总体三种进度条，风格统一弹射器页） ----------

        /// <summary>有戴森球（非空）的星系列表；UGUI 每次进度页刷新与 IMGUI 重绘共用。空存档返回空表。</summary>
        public struct ProgSys
        {
            public int StarIndex;
            public string Name;
        }

        public List<ProgSys> ProgressSystems()
        {
            List<ProgSys> list = new List<ProgSys>();
            GameData data = GameMain.data;
            if (data == null || data.galaxy == null || data.dysonSpheres == null) return list;
            for (int i = 0; i < data.galaxy.starCount && i < data.dysonSpheres.Length; i++)
            {
                DysonSphere ds = data.dysonSpheres[i];
                if (ds != null && !ds.isEmpty)
                {   // m10504：星名取星系表本体——存档里 dysonSphere.starData 可能是空名桩
                    // （displayName 兜底成"戴森球"），galaxy.stars[i] 才是真实恒星。
                    StarData star = (data.galaxy.stars != null && i < data.galaxy.stars.Length)
                        ? data.galaxy.stars[i] : ds.starData;
                    if (star != null) list.Add(new ProgSys { StarIndex = i, Name = star.displayName });
                }
            }
            return list;
        }

        /// <summary>UI 仿真诊断：把星系恒星表与戴森球表的对应关系写进游戏日志（invoke 通道调用）。</summary>
        public static string DebugGalaxyDump()
        {
            var sb = new System.Text.StringBuilder();
            GameData data = GameMain.data;
            if (data?.galaxy?.stars == null) return "no galaxy";
            for (int i = 0; i < data.galaxy.starCount; i++)
            {
                StarData st2 = data.galaxy.stars[i];
                DysonSphere ds2 = data.dysonSpheres != null && i < data.dysonSpheres.Length ? data.dysonSpheres[i] : null;
                sb.Append(i).Append(" id=").Append(st2.id).Append(" name=").Append(st2.name)
                  .Append(" disp=").Append(st2.displayName)
                  .Append(" ds=").Append(ds2 != null ? (!ds2.isEmpty ? "yes" : "empty") : "null").Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>结构/细胞/总体三百分比（总体 = 已建成点数合计 ÷ 规划点数合计；分母为 0 视作 0%）。</summary>
        public static void SpherePcts(DysonSphere s, out float overall, out float st, out float ce)
        {
            long stT = s.totalStructurePoint, stC = s.totalConstructedStructurePoint;
            long ceT = s.totalCellPoint, ceC = s.totalConstructedCellPoint;
            st = stT > 0 ? Mathf.Clamp01(stC / (float)stT) : 0f;
            ce = ceT > 0 ? Mathf.Clamp01(ceC / (float)ceT) : 0f;
            long tot = stT + ceT;
            overall = tot > 0 ? Mathf.Clamp01((stC + ceC) / (float)tot) : 0f;
        }

        private static string Num(long v)
        {
            return v.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>选中星系的明细串（条形下方一行：原始点数对照）。</summary>
        public string ProgressDetailText()
        {
            DysonSphere s = ProgressSelectedSphere();
            if (s == null) return "";
            return L10n.T("结构点数 ", "Structure pts ") + Num(s.totalConstructedStructurePoint) + " / " + Num(s.totalStructurePoint)
                + L10n.T(" · 细胞点数 ", " · Cell pts ") + Num(s.totalConstructedCellPoint) + " / " + Num(s.totalCellPoint);
        }

        public DysonSphere ProgressSelectedSphere()
        {
            List<ProgSys> sys = ProgressSystems();
            if (sys == null || sys.Count == 0) return null;
            return GameMain.data.dysonSpheres[sys[Mathf.Clamp(_progSel, 0, sys.Count - 1)].StarIndex];
        }

        private float BuildProgressPane(RectTransform pane, Sprite pillSpr, Font font)
        {
            float y = 0f;
            _progHint = NewLabel(pane, "progHint", 8f, y, 464f, 18f, 12, TextSub, font); y += 22f;
            // 星系选择胶囊：容量 15（5 列×3 行，88×22，与层级格同款），无球星系对应胶囊隐藏
            RectTransform grid = UguiKit.NewRect(pane, "progGrid", 8f, y, 464f, 80f);
            for (int i = 0; i < 15; i++)
            {
                int idx = i;
                Button b = UguiKit.NewPill(grid, "pSys" + i, (i % 5) * 92f, (i / 5) * 26f, 88f, 22f, "", 11, pillSpr,
                    Neutral, font, () => { _progSel = idx; ForceUi(); });
                UguiKit.SetOn(b.gameObject, false);
                _progBtns.Add(b);
            }
            y += 84f;
            _progBars = ProgressBars.Build(pane, font, 106f, 146f);
            _progDetail = NewLabel(pane, "progDetail", 20f, 172f, 464f, 18f, 12, TextSub, font);
            // 成就版式（用户 mockup：里程碑墙 + 本次纪录 + 速率徽章，替代旧信息块）
            BuildAchievements(pane, pillSpr, font);
            // 底部单条曲线：全星系总发电 · 最近 60s（用户 mockup：三条小图版式废弃）
            _progGraph = ProgGraph.Build(pane, 448f, font, single: true);
            return 516f;
        }

        private void TickProgress()
        {
            try
            {
                float now = Time.realtimeSinceStartup;
                bool refresh = now - _lastProg > 1.0f;   // 数据变化慢：重算 1s 一次，条形动画每帧推进
                _progBars.Tick(Time.deltaTime);
                if (!refresh) return;
                _lastProg = now;

            List<ProgSys> sys = ProgressSystems();
            bool has = sys != null && sys.Count > 0;
            UguiKit.SetOn(_progBars.Root, has);
            UguiKit.SetOn(_progDetail.gameObject, has);
            if (_achRoot != null) UguiKit.SetOn(_achRoot.gameObject, has);
            if (_progGraph != null) { _progGraph.SetOn(has); if (!has) _progGraph.Reset(); }
            if (!has)
            {
                // m11909：一次性诊断——用户报"进度页空白不显示"，需确认 dysonSpheres 惰性实例化问题
                if (Time.realtimeSinceStartup - _stDumpT > 30f)
                {
                    _stDumpT = Time.realtimeSinceStartup;
                    int nonNull = 0;
                    if (GameMain.data?.dysonSpheres != null)
                        for (int i = 0; i < GameMain.data.dysonSpheres.Length; i++)
                            if (GameMain.data.dysonSpheres[i] != null) nonNull++;
                    Debug.Log("[ST] 进度页无球：galaxy.starCount=" + (GameMain.data?.galaxy?.starCount ?? -1)
                        + " dysonSpheres.len=" + (GameMain.data?.dysonSpheres?.Length ?? -1) + " 非null=" + nonNull
                        + "\n" + DebugGalaxyDump());
                }
                UguiKit.SetText(_progHint, L10n.T(
                    "当前存档还没有任何戴森球——造出第一个节点后再来这里看建设进度。",
                    "No dyson sphere in this save yet — come back once the first node exists."));
                for (int i = 0; i < _progBtns.Count; i++) UguiKit.SetOn(_progBtns[i].gameObject, false);
                return;
            }
            UguiKit.SetText(_progHint, L10n.T("已筛选出 ", "Found ") + sys.Count + L10n.T(" 个有戴森球的星系（点选切换）：", " star system(s) with a sphere (click to switch):"));
            if (_progSel >= sys.Count) _progSel = sys.Count - 1;
            for (int i = 0; i < _progBtns.Count; i++)
            {
                bool on = i < sys.Count;
                UguiKit.SetOn(_progBtns[i].gameObject, on);
                if (on)
                {
                    Text lb = UguiKit.PillLabel(_progBtns[i]);
                    UguiKit.SetText(lb, sys[i].Name);
                    UguiKit.SetPillColor(_progBtns[i], i == _progSel ? TabColors[4] : Neutral);
                }
            }
            DysonSphere s = GameMain.data.dysonSpheres[sys[_progSel].StarIndex];
            SpherePcts(s, out float overall, out float st, out float ce);
            _progBars.Set(overall, st, ce);
            UguiKit.SetText(_progDetail, ProgressDetailText());
            // 全星系总发电（所有星系戴森球+戴森云；内部值 ×60 = 瓦特，与统计页口径一致）
            long allGen = 0;
            for (int i = 0; i < GameMain.data.dysonSpheres.Length; i++)
            {
                DysonSphere d = GameMain.data.dysonSpheres[i];
                if (d != null && !d.isEmpty) allGen += d.energyGenCurrentTick;
            }
            if (_progGraph != null)
            {
                _progGraph.SetOn(true);
                _progGraph.Push(0f, 0f, allGen * 60f);   // single 模式只画全星系总一条线
            }
                UpdateAchievements(s, allGen);
            }
            catch (Exception ex)
            {
                Debug.LogError("[ST] TickProgress 异常：" + ex);
            }
        }

        private static readonly Color TitleGold = new Color(1f, 0.82f, 0.54f);
        private static readonly Color MsDoneBg = new Color(0.18f, 0.32f, 0.18f, 0.97f);   // 里程碑=已达成 绿底
        private static readonly Color MsNearBg = new Color(0.36f, 0.28f, 0.13f, 0.97f);   // 接近达成 黄底
        private static readonly Color MsDoneTx = new Color(0.72f, 0.92f, 0.66f);
        private static readonly Color MsNearTx = new Color(1f, 0.82f, 0.54f);
        private static readonly Color RecRed = new Color(0.92f, 0.40f, 0.32f);            // 发电下跌红

        /// <summary>
        /// 成就区（用户 mockup 版式）：里程碑墙 4×2（绿=已达成/黄=接近带进度条/灰=远期，
        /// 新达成闪亮 3s）→ 本次纪录 3 卡（峰值/最快增速/累计发电，会话内统计）→ 速率徽章。
        /// </summary>
        private void BuildAchievements(RectTransform pane, Sprite pillSpr, Font font)
        {
            _achRoot = UguiKit.NewRect(pane, "pAch", 8f, 196f, 464f, 246f);
            BuildSectionTitle(_achRoot, 0f, font, "里程碑", "Milestones");
            string[] zh = { "首帆入轨", "首个节点", "帆 1万", "发电 10 GW", "云 5万", "帆 10万", "发电 300 GW", "完整壳层" };
            string[] en = { "First sail", "First node", "10k sails", "10 GW gen", "50k sails", "100k sails", "300 GW gen", "Full shell" };
            for (int i = 0; i < 8; i++)
            {
                RectTransform tile = UguiKit.NewRect(_achRoot, "pMs" + i, (i % 4) * 114f, 18f + (i / 4) * 70f, 110f, 64f);
                Image bg = tile.gameObject.AddComponent<Image>();
                bg.sprite = pillSpr;
                bg.type = Image.Type.Sliced;
                bg.color = Neutral;
                bg.raycastTarget = false;
                _msBg[i] = bg;
                _msName[i] = UguiKit.NewText(tile, "pMsN" + i, 2f, 40f, 106f, 18f, 12, TextMain, TextAnchor.MiddleCenter, true, font);
                _msProg[i] = UguiKit.NewText(tile, "pMsP" + i, 2f, 26f, 106f, 14f, 10, TextSub, TextAnchor.MiddleCenter, false, font);
                UguiKit.NewImage(tile, "pMsBB" + i, 4f, 10f, 102f, 4f, null, BarBg);
                _msFill[i] = UguiKit.NewImage(tile, "pMsBF" + i, 4f, 10f, 102f, 4f, null, Accent);
                UguiKit.SetText(_msName[i], L10n.T(zh[i], en[i]));
            }
            BuildSectionTitle(_achRoot, 156f, font, "本次纪录", "Session records");
            string[] ks = { "历史峰值发电", "最快增长", "累计发电" };
            string[] ksEn = { "Peak generation", "Fastest growth", "Energy generated" };
            for (int c = 0; c < 3; c++)
            {
                RectTransform card = UguiKit.NewRect(_achRoot, "pRec" + c, c * 157f, 174f, 150f, 48f);
                Image bgc = card.gameObject.AddComponent<Image>();
                bgc.sprite = pillSpr;
                bgc.type = Image.Type.Sliced;
                bgc.color = new Color(0.24f, 0.28f, 0.33f, 0.95f);
                bgc.raycastTarget = false;
                Text k = UguiKit.NewText(card, "pRecK" + c, 8f, 34f, 134f, 12f, 10, TextSub, TextAnchor.MiddleLeft, false, font);
                UguiKit.SetText(k, L10n.T(ks[c], ksEn[c]));
                _recV[c] = UguiKit.NewText(card, "pRecV" + c, 8f, 18f, 134f, 17f, 14, TitleGold, TextAnchor.MiddleLeft, true, font);
                _recS[c] = UguiKit.NewText(card, "pRecS" + c, 8f, 4f, 134f, 12f, 10, TextSub, TextAnchor.MiddleLeft, false, font);
            }
            _progRate = UguiKit.NewText(_achRoot, "pRate", 0f, 228f, 464f, 16f, 12, SailGreen, TextAnchor.MiddleLeft, true, font);
            UguiKit.SetText(_progRate, "");
        }

        private void BuildSectionTitle(RectTransform parent, float y, Font font, string zh, string en)
        {
            UguiKit.NewImage(parent, "pSt" + y, 0f, y + 2f, 3f, 13f, null, Accent);
            Text t = UguiKit.NewText(parent, "pStT" + y, 9f, y, 220f, 16f, 12, TitleGold, TextAnchor.MiddleLeft, true, font);
            t.text = L10n.T(zh, en);
        }

        /// <summary>成就区每秒刷新：纪录 3 卡、速率徽章（▲绿/▼红）、8 格里程碑状态与闪亮。</summary>
        private void UpdateAchievements(DysonSphere s, long allGen)
        {
            float now = Time.realtimeSinceStartup;
            int sails = s.swarm != null ? s.swarm.sailCount : 0;
            long stT = s.totalStructurePoint, stC = s.totalConstructedStructurePoint;
            double allW = allGen * 60.0;   // 每 tick 能量 ×60 = 瓦特

            // —— 本次纪录（会话内统计）——
            double dt = now - _lastAllT;
            if (_lastValid && dt >= 0.2 && dt <= 10.0)
            {
                _instRate = (allW - _lastAllW) / dt * 60.0;          // W/min
                if (_nRate >= 4 && _instRate > _recRate) _recRate = _instRate;
                _cumJ += allW * dt;                                   // W·s = J
            }
            _nRate++;
            _lastAllW = allW;
            _lastAllT = now;
            _lastValid = true;
            if (allW > _recPeak) { _recPeak = allW; _recPeakAt = System.DateTime.Now.ToString("HH:mm"); }
            if (_recV[0] != null) UguiKit.SetText(_recV[0], PowWStr(_recPeak));
            if (_recV[1] != null) UguiKit.SetText(_recV[1], "+ " + RateValStr(_recRate) + L10n.T("/分", "/min"));
            if (_recV[2] != null) UguiKit.SetText(_recV[2], EnergyStr(_cumJ));
            if (_recS[0] != null) UguiKit.SetText(_recS[0], _recPeakAt);
            if (_recS[1] != null) UguiKit.SetText(_recS[1], L10n.T("太阳帆期间", "during sail phase"));
            if (_recS[2] != null) UguiKit.SetText(_recS[2], L10n.T("本次会话", "this session"));

            // —— 速率徽章：当前 1 分钟趋势 ——
            if (_progRate != null)
            {
                if (_nRate < 4) UguiKit.SetText(_progRate, "");
                else
                {
                    bool up = _instRate >= 0;
                    UguiKit.SetColor(_progRate, up ? SailGreen : RecRed);
                    UguiKit.SetText(_progRate, (up ? "▲ +" : "▼ -") + RateValStr(Math.Abs(_instRate)) + L10n.T("/分钟", "/min"));
                }
            }

            // —— 里程碑 8 格 ——
            float stPct = stT > 0 ? stC / (float)stT : 0f;
            bool[] done =
            {
                sails >= 1, stC >= 1, sails >= 10000, allW >= 1e10,
                sails >= 50000, sails >= 100000, allW >= 3e11, stT > 0 && stC >= stT,
            };
            double[] cur = { sails, stC, sails, allW, sails, sails, allW, stPct };
            double[] thr = { 1, 1, 10000, 1e10, 50000, 100000, 3e11, 1 };
            for (int i = 0; i < 8; i++)
            {
                if (done[i] && !_msWas[i]) { _flashIdx = i; _flashUntil = now + 3f; }   // 新达成→闪亮 3s
                _msWas[i] = done[i];
                float frac = Mathf.Clamp01((float)(cur[i] / thr[i]));
                Color bg = done[i] ? MsDoneBg : (frac >= 0.25f ? MsNearBg : Neutral);
                if (i == _flashIdx && now < _flashUntil) bg = Color.Lerp(bg, new Color(1f, 1f, 1f, 0.97f), 0.35f);
                Color tx = done[i] ? MsDoneTx : (frac >= 0.25f ? MsNearTx : TextSub);
                if (_msBg[i] != null && _msBg[i].color != bg) _msBg[i].color = bg;
                if (_msName[i] != null) UguiKit.SetColor(_msName[i], tx);
                if (_msProg[i] != null)
                {
                    UguiKit.SetColor(_msProg[i], tx);
                    UguiKit.SetText(_msProg[i], done[i] ? L10n.T("已达成", "Done")
                        : i == 7 ? Num(stPct * 100f) + "%"
                        : (i == 3 || i == 6) ? PairStr(cur[i], thr[i])
                        : FmtCnt(cur[i]) + " / " + FmtCnt(thr[i]));
                }
                if (_msFill[i] != null) _msFill[i].rectTransform.sizeDelta = new Vector2(Mathf.Max(2f, 102f * frac), 4f);
            }
        }

        /// <summary>纯瓦特格式化（不再 ×60）：W/kW/MW/GW 千进制。</summary>
        private static string PowWStr(double w)
        {
            double a = Math.Abs(w);
            string sg = w < 0 ? "-" : "";
            if (a >= 1e9) return sg + Num(a / 1e9) + " GW";
            if (a >= 1e6) return sg + Num(a / 1e6) + " MW";
            if (a >= 1e3) return sg + Num(a / 1e3) + " kW";
            return sg + Num(a) + " W";
        }

        /// <summary>增速数值（W/min 的数值+单位，不带“/分”后缀，调用方按语言补）。</summary>
        private static string RateValStr(double wPerMin)
        {
            return PowWStr(Math.Abs(wPerMin));
        }

        /// <summary>能量格式化（J → kJ/MJ/GJ/TJ）。</summary>
        private static string EnergyStr(double j)
        {
            double a = Math.Abs(j);
            if (a >= 1e12) return Num(a / 1e12) + " TJ";
            if (a >= 1e9) return Num(a / 1e9) + " GJ";
            if (a >= 1e6) return Num(a / 1e6) + " MJ";
            return Num(a / 1e3) + " kJ";
        }

        /// <summary>同单位比值串（如 “223 / 300 GW”）。</summary>
        private static string PairStr(double cur, double thr)
        {
            string u = thr >= 1e9 ? " GW" : thr >= 1e6 ? " MW" : thr >= 1e3 ? " kW" : " W";
            double d = thr >= 1e9 ? 1e9 : thr >= 1e6 ? 1e6 : thr >= 1e3 ? 1e3 : 1;
            return Num(cur / d) + " / " + Num(thr / d) + u;
        }

        private static string Num(double v)
        {
            return v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string FmtCnt(double v)
        {
            return v >= 1e8 ? Num(v / 1e8) + L10n.T("亿", "00M") : v.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 发电三个独立小曲线图（用户：竖排、各自独立纵轴、从下往上爬的滚动曲线）——
        /// 最近 60s 窗口、1s 一采样；纵轴按窗口 [min,max] 归一（外扩 8% 余量），
        /// 线宽 2.6、最新点带亮点，波动铺满全图高，肉眼可见爬坡。
        /// </summary>
        private class ProgGraph
        {
            public const int MaxPts = 61;              // 60s 窗口 + 当前点
            private const int SeriesN = 3;             // 0=壳层 1=云 2=全星系总
            private const float PW = 464f;             // 单图宽（竖排全宽）
            private const float PH = 40f;              // 单图高
            private const float Step = 60f;            // 行距（标题行 18 + 图 40 + 间隔）
            private static readonly Color[] LineCols =
            {
                new Color(0.85f, 0.45f, 0.10f, 0.97f), // Accent 橙=壳层
                new Color(0.45f, 0.92f, 0.50f, 0.97f), // SailGreen 绿=云
                new Color(0.16f, 0.42f, 0.78f, 0.97f), // 蓝=全星系总
            };
            public RectTransform Root;                 // 三个小图的共同容器（整体显隐）
            private readonly float[][] _hist = new float[SeriesN][];
            private readonly Image[][] _segs = new Image[SeriesN][];
            private readonly Image[] _dot = new Image[SeriesN];
            private readonly Text[] _cur = new Text[SeriesN];
            private Text _delta;                       // single 模式：每分钟发电增长大数字（替代曲线，用户 m11809）
            private int _n;                            // 有效采样数
            private int _sn;                           // 显示条数（single 模式=1）
            private int[] _map;                        // 显示序→数据序映射（single={2}）

            public static ProgGraph Build(Transform parent, float y, Font font, bool single = false)
            {
                ProgGraph pg = new ProgGraph();
                pg._map = single ? new[] { 2 } : new[] { 0, 1, 2 };
                pg._sn = pg._map.Length;
                pg.Root = UguiKit.NewRect(parent, "pGraph", 12f, y, 464f, pg._sn * Step);
                string[] names = { L10n.T("壳层发电", "Shell gen"), L10n.T("云发电", "Swarm gen"), L10n.T("全星系总", "All systems") };
                for (int s = 0; s < pg._sn; s++)
                {
                    int ix = pg._map[s];
                    float yBase = s * Step;
                    Text title = UguiKit.NewText(pg.Root, "pGt" + s, 0f, yBase, 100f, 16f, 11, TextSub, TextAnchor.MiddleLeft, false, font);
                    title.text = single ? L10n.T("全星系总发电 · 每分钟增长", "All systems gen · growth/min") : names[ix];
                    pg._cur[s] = UguiKit.NewText(pg.Root, "pGc" + s, 100f, yBase, PW - 100f, 16f, 11, TextSub, TextAnchor.MiddleRight, false, font);
                    UguiKit.NewImage(pg.Root, "pGBg" + s, 0f, yBase + 18f, PW, PH, null, BarBg);   // 底板
                    pg._hist[ix] = new float[MaxPts];   // mST：按数据序（ix）分配，Push 以 _map[s] 访问——此前按显示序分配导致 single 模式 hist[2] null 崩溃
                    if (single)
                    {
                        // 用户 m11809：曲线去掉，换成每分钟发电量增长数量（大号居中）
                        pg._delta = UguiKit.NewText(pg.Root, "pGDelta" + s, 8f, yBase + 22f, PW - 16f, PH - 6f, 22, LineCols[ix], TextAnchor.MiddleCenter, true, font);
                        continue;
                    }
                    pg._segs[s] = new Image[MaxPts - 1];
                    for (int i = 0; i < MaxPts - 1; i++)
                    {
                        // 线段：pivot 中点、锚点容器左上，运行时摆位旋转
                        GameObject go = new GameObject("pGS" + s + "_" + i, typeof(RectTransform));
                        RectTransform rt = (RectTransform)go.transform;
                        rt.SetParent(pg.Root, false);
                        rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                        rt.pivot = new Vector2(0.5f, 0.5f);
                        rt.sizeDelta = new Vector2(1f, 2.6f);
                        Image img = go.AddComponent<Image>();
                        img.color = LineCols[ix];
                        img.raycastTarget = false;
                        pg._segs[s][i] = img;
                    }
                    Image dot = UguiKit.NewImage(pg.Root, "pGD" + s, 0f, 0f, 4.5f, 4.5f, null, LineCols[ix]);   // 最新点亮点
                    pg._dot[s] = dot;
                }
                pg.SetOn(false);
                return pg;
            }

            /// <summary>推入一个采样点（瓦特）并重绘。</summary>
            public void Push(float shell, float swarm, float all)
            {
                // mST：精确 null 定位（line 684 之外 Teardown 未清 _progGraph 可能留下残废对象）
                if (_map == null || _hist == null) throw new Exception("ProgGraph 未构建：map/hist null");
                for (int s = 0; s < _sn; s++)
                    if (_map[s] < 0 || _map[s] >= SeriesN || _hist[_map[s]] == null) throw new Exception("ProgGraph hist[" + (s < _sn ? s : -1) + "] null");
                float[] v = { shell, swarm, all };
                if (_n >= MaxPts)
                {
                    for (int s = 0; s < _sn; s++) System.Array.Copy(_hist[_map[s]], 1, _hist[_map[s]], 0, MaxPts - 1);
                    _n = MaxPts - 1;
                }
                for (int s = 0; s < _sn; s++) _hist[_map[s]][_n] = v[_map[s]];
                for (int s = 0; s < _sn; s++)
                    if (_segs[s] == null) continue;   // delta 模式（single）：无折线段
                    else if (_dot[s] == null) throw new Exception("ProgGraph dot[" + s + "] null");
                _n++;
                Refresh(v);
            }

            public void Reset() { _n = 0; Refresh(new float[SeriesN]); }

            private void Refresh(float[] cur)
            {
                for (int s = 0; s < _sn; s++)
                {
                    int ix = _map[s];
                    float minV = float.MaxValue, maxV = 0f;
                    for (int i = 0; i < _n; i++)
                    {
                        minV = Mathf.Min(minV, _hist[ix][i]);
                        maxV = Mathf.Max(maxV, _hist[ix][i]);
                    }
                    if (_n == 0) { minV = 0f; maxV = 1f; }
                    // 纵轴 = 窗口 [min,max] 外扩 8%：波动铺满全图高，肉眼可见爬坡
                    float pad = Mathf.Max((maxV - minV) * 0.08f, maxV * 0.001f + 1f);
                    float lo = minV - pad, hi = maxV + pad;
                    float yTop = s * Step + 18f;
                    Func<float, float> mapY = v => yTop + PH - 2.6f - Mathf.Clamp01((v - lo) / (hi - lo)) * (PH - 5.2f);
                    if (_segs[s] == null)
                    {
                        // delta 模式（single）：60s 窗口首尾差 → 每分钟增长（瓦特/分钟）
                        if (_delta != null)
                        {
                            double dmin = 0d;
                            if (_n >= 2)
                            {
                                float span = _hist[ix][_n - 1] - _hist[ix][0];   // 窗口跨度≈60s
                                dmin = span * 60.0 / Mathf.Max(1, _n - 1);       // 瓦特每分钟
                            }
                            string sign = dmin >= 0 ? "▲ +" : "▼ -";
                            UguiKit.SetText(_delta, sign + PowStr((long)(Math.Abs(dmin) / 60.0)) + L10n.T("/分钟", "/min"));   // PowStr 入参是内部每 tick 值
                            _delta.color = dmin >= 0 ? new Color(0.45f, 0.92f, 0.50f) : RecRed;
                        }
                    }
                    else
                    {
                        bool show = _n >= 2;
                    for (int i = 0; i < MaxPts - 1; i++)
                    {
                        Image seg = _segs[s][i];
                        if (seg == null) continue;   // mST：已销毁跳过（Unity fake-null）
                        bool on = show && i < _n - 1;
                        if (seg.gameObject.activeSelf != on) seg.gameObject.SetActive(on);
                        if (!on) continue;
                        float x0 = i / (float)(MaxPts - 1) * PW;
                        float x1 = (i + 1) / (float)(MaxPts - 1) * PW;
                        float y0 = mapY(_hist[ix][i]);
                        float y1 = mapY(_hist[ix][i + 1]);
                        RectTransform rt = seg.rectTransform;
                        rt.anchoredPosition = new Vector2((x0 + x1) * 0.5f, -((y0 + y1) * 0.5f));
                        rt.sizeDelta = new Vector2(Mathf.Max(1.5f, Vector2.Distance(new Vector2(x0, y0), new Vector2(x1, y1))), 2.6f);
                        float ang = Mathf.Atan2(-(y1 - y0), x1 - x0) * Mathf.Rad2Deg;
                        rt.localRotation = Quaternion.Euler(0f, 0f, ang);
                    }
                    Image d = _dot[s];
                    bool don = _n >= 1;
                    if (d.gameObject.activeSelf != don) d.gameObject.SetActive(don);
                    if (don)
                    {
                        float dx = (_n - 1) / (float)(MaxPts - 1) * PW;
                        float dy = mapY(_hist[ix][_n - 1]);
                        RectTransform rt = d.rectTransform;
                        rt.anchoredPosition = new Vector2(dx - 2.25f, -(dy + 2.25f));
                    }
                    }
                    if (_cur[s] != null) UguiKit.SetText(_cur[s], PowStr((long)(cur[ix] / 60.0)));   // m11944：hist 存瓦特，PowStr 入参要回除 60——原来虚高 60 倍
                }
            }

            public void SetOn(bool on)
            {
                if (Root != null) UguiKit.SetOn(Root.gameObject, on);
            }
        }

        /// <summary>发电量格式化：内部值为每 tick（1/60s）能量，×60 得瓦特，再千进制 W/kW/MW/GW/TW。</summary>
        private static string PowStr(long v)
        {
            double a = Math.Abs((double)v) * 60.0;   // 60 tick/s
            string sg = v < 0 ? "-" : "";
            if (a >= 1e12) return sg + (a / 1e12).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " TW";
            if (a >= 1e9) return sg + (a / 1e9).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " GW";
            if (a >= 1e6) return sg + (a / 1e6).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " MW";
            if (a >= 1e3) return sg + (a / 1e3).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " kW";
            return sg + a.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " W";
        }

        /// <summary>字节量格式化（1024 进制 B/KB/MB/GB）。</summary>
        private static string ByteStr(long b)
        {
            double a = System.Math.Abs((double)b);
            if (a >= 1073741824) return (a / 1073741824).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " GB";
            if (a >= 1048576) return (a / 1048576).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " MB";
            if (a >= 1024) return (a / 1024).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " KB";
            return a.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " B";
        }

        /// <summary>
        /// 建设进度三行条（总体/结构点数/细胞点数）——样式照弹射器页纬度带柱状图（用户：
        /// BarBg 底 + Accent 橙条 + 百分比文字，同款 0.55s 生长动画，单时钟无错峰）。
        /// </summary>
        private class ProgressBars
        {
            private const int Rows = 3;
            public RectTransform Root;
            private readonly Text[] _labels = new Text[Rows];
            private readonly Image[] _fills = new Image[Rows];
            private readonly Text[] _pcts = new Text[Rows];

            // —— 动画状态（与 LatBands 同配方：入场生长 + 目标变化平滑过渡）——
            private readonly float[] _targetW = new float[Rows];
            private readonly float[] _targetV = new float[Rows];
            private readonly float[] _fromW = new float[Rows];
            private readonly float[] _fromV = new float[Rows];
            private readonly float[] _shownW = new float[Rows];
            private readonly float[] _shownV = new float[Rows];
            private float _animT;
            private bool _animActive;
            private bool _everShown;
            private const float GrowTime = 0.55f;

            public static ProgressBars Build(RectTransform parent, Font font, float y0, float y2)
            {
                ProgressBars pb = new ProgressBars();
                pb.Root = UguiKit.NewRect(parent, "pBarsRoot", 0f, 0f, parent.rect.width, 120f);   // m11909：独立根——原来误指 pane，"无球隐藏"会把整页藏掉
                parent = pb.Root;
                string[] names =
                {
                    L10n.T("总体", "Overall"),
                    L10n.T("结构点数", "Structure"),
                    L10n.T("细胞点数", "Cell"),
                };
                for (int r = 0; r < Rows; r++)
                {
                    // 前两行（总体/结构点数）从 y0 排；第三行（细胞点数）用 y2——给中间插入的发电信息块让位
                    float y = r < 2 ? y0 + r * 20f : y2;
                    pb._labels[r] = UguiKit.NewText(parent, "pLbl" + r, 12f, y, 78f, 16f, 11, TextMain, TextAnchor.MiddleLeft, false, font);
                    pb._labels[r].text = names[r];
                    Image bg = UguiKit.NewImage(parent, "pBg" + r, 94f, y + 1f, 286f, 13f, null, BarBg);
                    bg.raycastTarget = false;
                    pb._fills[r] = UguiKit.NewImage(parent, "pFl" + r, 94f, y + 1f, 10f, 13f, null, Accent);
                    pb._fills[r].raycastTarget = false;
                    pb._pcts[r] = UguiKit.NewText(parent, "pPc" + r, 384f, y, 92f, 16f, 11, TextSub, TextAnchor.MiddleLeft, false, font);
                }
                return pb;
            }

            /// <summary>记录目标值（幂等），同 LatBands.Set：首显从 0 生长，变化时平滑过渡。</summary>
            public void Set(float overall, float st, float ce)
            {
                bool changed = false;
                float[] vals = { overall, st, ce };
                for (int r = 0; r < Rows; r++)
                {
                    float w = 10f + 276f * Mathf.Clamp01(vals[r]);
                    if (Mathf.Abs(w - _targetW[r]) > 0.5f) changed = true;
                    _targetW[r] = w;
                    _targetV[r] = Mathf.Clamp01(vals[r]);
                }
                if (!_animActive && changed)
                {
                    bool fresh = !_everShown;
                    for (int r = 0; r < Rows; r++)
                    {
                        _fromW[r] = fresh ? 0f : _shownW[r];
                        _fromV[r] = fresh ? 0f : _shownV[r];
                    }
                    _animT = 0f;
                    _animActive = true;
                    _everShown = true;
                }
            }

            public void Tick(float dt)
            {
                if (!_animActive) return;
                _animT += dt;
                bool done = true;
                for (int r = 0; r < Rows; r++)
                {
                    float t = Mathf.Clamp01(_animT / GrowTime);
                    if (t < 1f) done = false;
                    float e = 1f - (1f - t) * (1f - t) * (1f - t);   // cubic ease-out
                    _shownW[r] = t >= 1f ? _targetW[r] : Mathf.Lerp(_fromW[r], _targetW[r], e);
                    _shownV[r] = t >= 1f ? _targetV[r] : Mathf.Lerp(_fromV[r], _targetV[r], e);
                    Vector2 sd = _fills[r].rectTransform.sizeDelta;
                    if (Mathf.Abs(sd.x - _shownW[r]) > 0.3f) _fills[r].rectTransform.sizeDelta = new Vector2(_shownW[r], 13f);
                    UguiKit.SetText(_pcts[r], Pct(_shownV[r]));
                }
                if (done) _animActive = false;
            }
        }

        // ---------- 纬度带横向柱状图（用户 m01099：15° 一带，+90°→−90°，条长=带均分；464 宽规格） ----------
        private class LatBands
        {
            private Text _header;
            private Image[] _fills = new Image[12];
            private Text[] _labels = new Text[12];
            private Text[] _pcts = new Text[12];

            // —— 动画状态（m19026 用户 A+C-lite：入场生长 + 目标变化平滑过渡；
            //    m19148 用户：每次点击计算重播一遍，且每条同时启动——去掉行间错峰）——
            private readonly float[] _targetW = new float[12];   // 目标宽度 px
            private readonly float[] _targetV = new float[12];   // 目标带均值（0~1）
            private readonly float[] _fromW = new float[12];     // 本轮动画起点宽度
            private readonly float[] _fromV = new float[12];     // 本轮动画起点数值
            private readonly float[] _shownW = new float[12];    // 当前显示宽度
            private readonly float[] _shownV = new float[12];    // 当前显示数值
            private float _animT;                                // 本轮动画时钟（秒）
            private bool _animActive;                            // 动画进行中（到位后休眠，不再写 UI）
            private bool _forceAnim;                             // m19148：ResetAnim 后即使数据未变也强制重播一次
            private bool _everShown;
            private const float GrowTime = 0.55f;                // 单行生长时长

            public static LatBands Build(RectTransform parent, Font font)
            {
                LatBands lb = new LatBands();
                lb._header = UguiKit.NewText(parent, "hdr", 0f, 0f, 464f, 16f, 12, TextSub, TextAnchor.MiddleLeft, false, font, false, true);   // m19469：表头带 <color=#FF7369>纬度带</color>，需 richText
                const int bandDeg = 15;
                for (int b = 0; b < 12; b++)
                {
                    int topLat = 90 - b * bandDeg;
                    int botLat = topLat - bandDeg;
                    float y = 16f + b * 19f;
                    lb._labels[b] = UguiKit.NewText(parent, "lb" + b, 0f, y, 56f, 16f, 11, TextMain, TextAnchor.MiddleLeft, false, font);
                    lb._labels[b].text = string.Format("{0,3}~{1,3}", topLat, botLat);
                    Image bg = UguiKit.NewImage(parent, "barBg" + b, 60f, y + 1f, 246f, 13f, null, BarBg);
                    bg.raycastTarget = false;
                    lb._fills[b] = UguiKit.NewImage(parent, "bar" + b, 60f, y + 1f, 10f, 13f, null, Accent);
                    lb._fills[b].raycastTarget = false;
                    lb._pcts[b] = UguiKit.NewText(parent, "pc" + b, 312f, y, 56f, 16f, 11, TextSub, TextAnchor.MiddleLeft, false, font);
                }
                return lb;
            }

            /// <summary>记录目标值（幂等）：TickGamma/TickEjector 每帧调用，目标未变则不动动画时钟；
            /// 首次显示从 0 波浪生长，已在显示时目标变化则从当前宽度平滑过渡到新值。</summary>
            public void Set(ScanOutput o, string header)
            {
                UguiKit.SetText(_header, header);
                bool changed = false;
                for (int b = 0; b < 12 && b < o.bandAvg.Length; b++)
                {
                    // m00371 用户：条长固定 0~100% 绝对刻度（不再按带内最高值归一化——
                    // 全带 50% 左右时应显示半条而非涨满）
                    float w = 10f + 236f * Mathf.Clamp01(o.bandAvg[b]);
                    if (Mathf.Abs(w - _targetW[b]) > 0.5f) changed = true;
                    _targetW[b] = w;
                    _targetV[b] = o.bandAvg[b];
                }
                if (!_animActive && (changed || _forceAnim))
                {
                    bool fresh = !_everShown || _forceAnim;   // m19148：强制重播一律从 0 开始
                    for (int b = 0; b < 12; b++)
                    {
                        _fromW[b] = fresh ? 0f : _shownW[b];
                        _fromV[b] = fresh ? 0f : _shownV[b];
                    }
                    _animT = 0f;
                    _animActive = true;
                    _everShown = true;
                    _forceAnim = false;
                }
            }

            /// <summary>输出消失（重置/未计算）或重新点击计算时调用：立即清零条宽，下次 Set 从 0 同时重新生长。</summary>
            public void ResetAnim()
            {
                _animActive = false;
                _everShown = false;
                _forceAnim = true;
                for (int b = 0; b < 12; b++)
                {
                    _shownW[b] = 0f; _shownV[b] = 0f;
                    _fills[b].rectTransform.sizeDelta = new Vector2(0f, 13f);
                }
            }

            /// <summary>每帧推进（仅页签可见时被调）；全部到位后自动休眠。挂现有 Update 分帧路径，无协程无新依赖。</summary>
            public void Tick(float dt)
            {
                if (!_animActive) return;
                _animT += dt;
                bool done = true;
                for (int b = 0; b < 12; b++)
                {
                    // m19148：每条同时启动（单时钟，无行间错峰）
                    float t = Mathf.Clamp01(_animT / GrowTime);
                    if (t < 1f) done = false;
                    float e = 1f - (1f - t) * (1f - t) * (1f - t);   // cubic ease-out
                    _shownW[b] = t >= 1f ? _targetW[b] : Mathf.Lerp(_fromW[b], _targetW[b], e);
                    _shownV[b] = t >= 1f ? _targetV[b] : Mathf.Lerp(_fromV[b], _targetV[b], e);
                    Vector2 sd = _fills[b].rectTransform.sizeDelta;
                    if (Mathf.Abs(sd.x - _shownW[b]) > 0.3f) _fills[b].rectTransform.sizeDelta = new Vector2(_shownW[b], 13f);
                    UguiKit.SetText(_pcts[b], Pct(_shownV[b]));
                }
                if (done) _animActive = false;
            }
        }

        /// <summary>
        /// 星系评分排行榜（m18869 用户：样式照纬度带柱状图制作——排名. 行星名 + 横向条 + 百分比）。
        /// 条长固定 0~100% 绝对刻度（m00371 用户：不再按最高分归一化）；最多 8 行（恒星系可建造行星数上限），空行隐藏。
        /// </summary>
        private class RankBoard
        {
            private const int MaxRows = 8;
            private Text _header;
            private readonly Text[] _names = new Text[MaxRows];
            private readonly Image[] _fills = new Image[MaxRows];
            private readonly Text[] _pcts = new Text[MaxRows];

            // —— 动画状态（m19148 用户：排行榜条形同款生长动画；每条同时启动，单时钟无错峰）——
            private readonly float[] _targetW = new float[MaxRows];   // 目标宽度 px
            private readonly float[] _targetV = new float[MaxRows];   // 目标评分（0~1）
            private readonly string[] _lastName = new string[MaxRows]; // m19242：已写名称引用（免 10Hz 重复 Format 分配）
            private readonly float[] _lastPct = new float[MaxRows];    // m19242：已写百分比数值（免重复 Pct() 分配）
            private float _animT;
            private bool _animActive;
            private const float GrowTime = 0.55f;

            public static RankBoard Build(RectTransform parent, Font font)
            {
                RankBoard rb = new RankBoard();
                rb._header = UguiKit.NewText(parent, "rankHdr", 0f, 0f, 464f, 16f, 12, TextSub, TextAnchor.MiddleLeft, false, font);
                for (int r = 0; r < MaxRows; r++)
                {
                    float y = 18f + r * 19f;
                    rb._names[r] = UguiKit.NewText(parent, "rankName" + r, 0f, y, 120f, 16f, 11, TextMain, TextAnchor.MiddleLeft, false, font);
                    Image bg = UguiKit.NewImage(parent, "rankBg" + r, 124f, y + 1f, 246f, 13f, null, BarBg);
                    bg.raycastTarget = false;
                    rb._fills[r] = UguiKit.NewImage(parent, "rankBar" + r, 124f, y + 1f, 10f, 13f, null, Accent);
                    rb._fills[r].raycastTarget = false;
                    rb._pcts[r] = UguiKit.NewText(parent, "rankPct" + r, 376f, y, 88f, 16f, 11, TextSub, TextAnchor.MiddleLeft, false, font);
                }
                rb.Set(null, "");
                return rb;
            }

            public void Set(List<RankEntry> entries, string header)
            {
                bool has = entries != null && entries.Count > 0;
                UguiKit.SetOn(_header.gameObject, has);
                if (!has)
                {
                    for (int r = 0; r < MaxRows; r++) { _targetW[r] = 0f; _targetV[r] = 0f; SetRow(r, null, false); }
                    _animActive = false;
                    return;
                }
                UguiKit.SetText(_header, header);
                // 先算目标并检测变化（与上次请求比较），再决定是否开新一轮动画
                bool changed = false;
                for (int r = 0; r < MaxRows; r++)
                {
                    RankEntry e = r < entries.Count ? entries[r] : null;
                    // m00371 用户：条长固定 0~100% 绝对刻度（不再按榜首归一化）
                    float w = e != null ? 10f + 236f * Mathf.Clamp01(e.Score) : 0f;
                    if (Mathf.Abs(w - _targetW[r]) > 0.5f) changed = true;
                    _targetW[r] = w;
                    _targetV[r] = e != null ? e.Score : 0f;
                }
                if (!_animActive && changed) { _animT = 0f; _animActive = true; }
                for (int r = 0; r < MaxRows; r++)
                    SetRow(r, r < entries.Count ? entries[r] : null, _animActive);
            }

            /// <summary>写名称/显隐；animHold=动画接管条宽与百分比时跳过直写（避免一帧满条闪烁）。</summary>
            private void SetRow(int r, RankEntry e, bool animHold)
            {
                bool on = e != null;
                UguiKit.SetOn(_names[r].gameObject, on);
                UguiKit.SetOn(_fills[r].gameObject, on);
                UguiKit.SetOn(_pcts[r].gameObject, on);
                if (!on) { _lastName[r] = null; return; }
                if (!ReferenceEquals(e.Name, _lastName[r]))
                {
                    UguiKit.SetText(_names[r], string.Format("{0}. {1}", r + 1, e.Name));
                    _lastName[r] = e.Name;
                }
                if (animHold) return;
                float w = 10f + 236f * Mathf.Clamp01(e.Score);
                Vector2 sd = _fills[r].rectTransform.sizeDelta;
                if (Mathf.Abs(sd.x - w) > 0.5f) _fills[r].rectTransform.sizeDelta = new Vector2(w, 13f);
                if (Mathf.Abs(e.Score - _lastPct[r]) > 1e-4f)
                {
                    UguiKit.SetText(_pcts[r], Pct(e.Score));
                    _lastPct[r] = e.Score;
                }
            }

            /// <summary>每帧推进：所有行同一时钟从 0 生长到目标宽度（m19148：每条同时启动），到位休眠。</summary>
            public void Tick(float dt)
            {
                if (!_animActive) return;
                _animT += dt;
                bool done = true;
                for (int r = 0; r < MaxRows; r++)
                {
                    if (_targetW[r] <= 0f) continue;
                    float t = Mathf.Clamp01(_animT / GrowTime);
                    if (t < 1f) done = false;
                    float e = 1f - (1f - t) * (1f - t) * (1f - t);   // cubic ease-out
                    Vector2 sd = _fills[r].rectTransform.sizeDelta;
                    if (Mathf.Abs(sd.x - _targetW[r]) > 0.3f || t < 1f)
                        _fills[r].rectTransform.sizeDelta = new Vector2(Mathf.Lerp(0f, _targetW[r], e), 13f);
                    UguiKit.SetText(_pcts[r], Pct(Mathf.Lerp(0f, _targetV[r], e)));
                }
                if (done) _animActive = false;
            }
        }

        // ---------- 工具 ----------

        /// <summary>射线接收器基准功率（MW）：genEnergyPerTick×60/1000000（1 unit/tick = 1 J，游戏 KMG UI 同口径）。</summary>
        private static float GammaProtoMw()
        {
            try
            {
                ItemProto[] arr = LDB.items.dataArray;
                for (int i = 0; i < arr.Length; i++)
                {
                    ItemProto p = arr[i];
                    if (p == null || p.prefabDesc == null) continue;
                    if (p.prefabDesc.gammaRayReceiver)
                        return (float)p.prefabDesc.genEnergyPerTick / 1000000f * 60f;
                }
            }
            catch (Exception) { }
            return 0f;
        }
    }
}
