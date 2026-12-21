// PetFeature.cs —— 宠物系统并入工具箱（4.8.0，原独立模组 DSPMiaoPet 1.3.8 合并）
// 组成：
//   PetFeature：入口 Init/Tick/LateTick + 独立版让位检测 + UIHARNESS 心跳
//   PetTab：工具箱第 6 页签「宠物」（_uiTab==5）UGUI 内容 + 每帧同步 + IMGUI 兜底
//   PetUi / PetHotkey：兼容层（PetCatalog/PetTestHook 原引用点的最小替换，
//                       独立版的浮窗/F8 热键已按合并规范丢弃，逻辑文件零改动）
// 版式约定与原 PetUi 一致（W=440→480 顶满工具箱、RowH=52、SlotH=44），
// 但改为工具箱页签风格（UgHeader/UguiKit 胶囊/滚动列表）。
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace DSPBlueprintOffset
{
    /// <summary>宠物系统入口：配置全部并入工具箱主 cfg（BepInEx/config/DSPBlueprintOffset.cfg），
    /// 独立版 DSPMiaoPet 在装则整体休眠让位（避免两只猫/两个方块）。</summary>
    internal static class PetFeature
    {
        internal const string StandaloneGuid = "miaomiaodouyin.DSPMiaoPet";
        /// <summary>独立版在装 → 本页签退化为提示 + 只读列表，不初始化任何宠物逻辑。</summary>
        internal static bool StandalonePresent;
        private static BepInEx.Logging.ManualLogSource _log;
        private static float _detectUntil = -1f;   // <0：不再检测；启动后 300s 内每 2s 复查（BepInEx 按序加载，独立版可能在工具箱 Awake 之后才入列）
        private static float _detectNext;

        internal static void Init(ConfigFile cfg, BepInEx.Logging.ManualLogSource log)
        {
            _log = log;
            try
            {
                StandalonePresent = false;
                DetectStandalone();
            }
            catch (Exception) { StandalonePresent = false; }
            if (StandalonePresent)
            {
                YieldToStandalone();
                return;
            }
            try
            {
                PetCatalog.Init(cfg);
                BlockOrangeCat.Register(cfg, log);
                StrangeCube.Register(cfg, log);
                PetCatalog.ApplySaved();
                PetTab.MarkDirty();
                if (_log != null) _log.LogInfo("[Pets] 宠物系统已就绪 / pet system ready（DSPBlueprintOffset.cfg）");
                _detectUntil = Time.realtimeSinceStartup + 300f;
                _detectNext = Time.realtimeSinceStartup + 2f;
            }
            catch (Exception e)
            {
                PetCatalog.LastError = "init:" + e.GetType().Name;
                if (_log != null) _log.LogError("[Pets] Init 失败: " + e);
            }
        }

        /// <summary>独立版检测：PluginInfos 字典 + 已加载程序集双通道（BepInEx 5 逐个跑 Awake，
        /// 后加载的独立版在工具箱 Init 时还不在 PluginInfos，故需延迟复查）。</summary>
        private static void DetectStandalone()
        {
            try
            {
                var pis = BepInEx.Bootstrap.Chainloader.PluginInfos;
                if (pis != null && pis.ContainsKey(StandaloneGuid)) { StandalonePresent = true; return; }
            }
            catch (Exception) { }
            try
            {
                foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm != null && asm.GetName().Name == "DSPMiaoPet") { StandalonePresent = true; return; }
                }
            }
            catch (Exception) { }
        }

        /// <summary>让位：卸掉工具箱已生成的宠物（若有），窗口页签转为提示态。</summary>
        private static void YieldToStandalone()
        {
            _detectUntil = -1f;
            if (_log != null) _log.LogWarning("[Pets] 检测到独立版 DSPMiaoPet，工具箱宠物页休眠让位（请卸载独立版以启用工具箱宠物）");
            try { PetCatalog.UnloadActive(); } catch (Exception) { }
            try { PetUi.RefreshIfOpen(); } catch (Exception) { }
            try { PetTab.MarkDirty(); } catch (Exception) { }
        }

        /// <summary>每帧推进（主线程 Update，顺序沿用独立版 MiaoPetPlugin.Update，
        /// 去掉了浮窗 TickStatic 与 F8 热键——页签化后无独立 UI/热键）。</summary>
        internal static void Tick()
        {
            // 启动窗口期内持续复查独立版（迟到发现 → 卸宠物休眠）
            if (!StandalonePresent && _detectUntil > 0f)
            {
                if (Time.realtimeSinceStartup >= _detectUntil) { _detectUntil = -1f; }
                else if (Time.realtimeSinceStartup >= _detectNext)
                {
                    _detectNext = Time.realtimeSinceStartup + 2f;
                    DetectStandalone();
                    if (StandalonePresent) { YieldToStandalone(); return; }
                }
            }
            if (StandalonePresent) return;
            try
            {
                PetTestHook.TickForceSail();
                PetCatalog.TickVisibility();
                PetTestHook.TickSim();
                PetTestHook.TickForceLp();
                StrangeCubeCombat.Tick();
                TickHeartbeat();
            }
            catch (Exception) { }
        }

        /// <summary>LateUpdate 段（同独立版：再刷一次强制航行，保证帧尾状态正确）。</summary>
        internal static void LateTick()
        {
            if (StandalonePresent) return;
            try { PetTestHook.TickForceSail(); }
            catch (Exception) { }
        }

        #region UIHARNESS 心跳（沿用独立版实现：写环境变量指向的文件，2s 节流，供无头仿真看门狗检测卡死）
        private static string _hbPath;
        private static float _hbNext;
        private static void TickHeartbeat()
        {
            try
            {
                if (_hbPath == null)
                {
                    _hbPath = System.Environment.GetEnvironmentVariable("UIHARNESS_HEARTBEAT") ?? "";
                    if (_hbPath.Length == 0) { _hbPath = ""; return; }
                }
                if (_hbPath.Length == 0 || Time.realtimeSinceStartup < _hbNext) return;
                _hbNext = Time.realtimeSinceStartup + 2f;
                System.IO.File.WriteAllText(_hbPath, System.DateTime.UtcNow.ToString("o"));
            }
            catch (Exception) { }
        }
        #endregion
    }

    /// <summary>工具箱第 6 页签「宠物」：总开关 + 宠物选择行 + 状态/预留空位列表。</summary>
    internal static class PetTab
    {
        internal const int TabIndex = 5;          // 页签 5：宠物（0 偏移/1 戴森球/2 快捷键/3 农场/4 航路/5 宠物）
        private const float X = 8f;
        private const float W = 464f;             // 页面内容宽（窗口 480 - 两侧 8）
        private const float RowH = 52f, RowGap = 6f;
        private const float SlotH = 44f, SlotGap = 0f;
        private const int ReservedSlots = 40;     // 预留空位数（含 1 条说明行）
        private const float VisRows = 8f;         // 可见区约 8 行，其余滚动

        private static RectTransform _page;
        private static Font _font;
        private static Button _switchBtn;
        private static Text _switchLabel, _status;
        private static Text _rowsHeader;
        private static RectTransform _viewport, _content;
        private static ScrollRect _scroll;
        private static Text[] _slots;
        private static Image[] _rowBgs;           // 每只宠物一行的底图（选中/悬停变色）
        private static Text[] _rowStates;         // 每行右侧状态字
        private static string[] _rowIds;          // 行 → PetCatalog entry Id
        private static float _pageH;
        private static bool _dirty = true;

        internal static float PageH { get { return _pageH; } }
        internal static bool IsOpen
        {
            get { var i = BlueprintOffsetPlugin.Instance; return i != null && i._showWindow && i._uiTab == TabIndex; }
        }

        internal static void MarkDirty() { _dirty = true; }
        /// <summary>独立页签时代的 PetUi.ToggleOpen 兼容入口（PetCatalog 引用）。</summary>
        internal static void ToggleOpen()
        {
            var i = BlueprintOffsetPlugin.Instance;
            if (i == null) return;
            if (IsOpen) i._showWindow = false;
            else { i._showWindow = true; i._uiTab = TabIndex; }
        }

        /// <summary>构建页面（EnsureUguiMain 的 BuildUgTabPet 调用；照抄 BuildUgTabRoute 模式）。</summary>
        internal static float BuildPage(RectTransform c, Font f, Sprite pill)
        {
            _font = f;
            float y = BlueprintOffsetPlugin.UgHeader(c, 0f, "宠物", "Pets", f) + 4f;

            if (PetFeature.StandalonePresent)
            {
                // 独立版在装：整页只读提示，不提供开关
                UguiKit.NewText(c, "petYield", X, y, W, 30f, 13, new Color(0.95f, 0.65f, 0.30f),
                    TextAnchor.UpperLeft, false, f, true).text =
                    L10n.T("检测到独立版 DSPMiaoPet：本页已休眠让位\n卸载独立版后重启游戏即可启用工具箱宠物",
                           "Standalone DSPMiaoPet detected: this tab is dormant\nRemove it and restart to use toolbox pets");
                y += 40f;
                _status = null;
                _switchBtn = null;
                BuildSlotList(c, f, ref y);
                _pageH = y + 6f;
                _dirty = true;
                return _pageH;
            }

            // 总开关（胶囊 110x26，样式同其它页签主开关）
            _switchBtn = UguiKit.NewPill(c, "petSwitch", X, y + 2f, 110f, 26f,
                L10n.T("已启用", "Enabled"), 14, pill, new Color(0.20f, 0.50f, 0.28f, 0.97f), f, OnSwitch);
            _switchLabel = UguiKit.PillLabel(_switchBtn);
            UguiKit.NewText(c, "petSwitchCap", X + 118f, y + 6f, W - 118f, 18f, 12, new Color(0.72f, 0.78f, 0.85f),
                TextAnchor.UpperLeft, false, f, true).text =
                L10n.T("宠物系统总开关（写入主配置「猫宠物/PetCat 启用」）",
                       "Master switch (writes main cfg \u201c猫宠物/PetCat 启用\u201d)");
            y += 34f;

            // 当前状态行
            _status = UguiKit.NewText(c, "petStatus", X, y, W, 30f, 12, new Color(0.72f, 0.78f, 0.85f),
                TextAnchor.UpperLeft, false, f, true);
            y += 34f;

            // 宠物选择
            _rowsHeader = UguiKit.NewText(c, "petRowsHdr", X, y, W, 18f, 12, new Color(0.55f, 0.60f, 0.68f),
                TextAnchor.UpperLeft, false, f);
            _rowsHeader.text = L10n.T("宠物选择", "Pet selection");
            y += 20f;

            var entries = PetCatalog.Entries;
            int n = entries != null ? entries.Count : 0;
            if (_rowBgs == null || _rowBgs.Length != n)
            {
                _rowBgs = n > 0 ? new Image[n] : new Image[0];
                _rowStates = new Text[n];
                _rowIds = new string[n];
            }
            var rowBgSprite = UguiKit.SpriteFrom(UguiKit.GenRounded(64, 64, 8f, Color.white, Color.clear, 0f),
                new Vector4(10f, 10f, 10f, 10f));
            for (int i = 0; i < n; i++)
            {
                var e = entries[i];
                _rowIds[i] = e.Id;
                RectTransform row = UguiKit.NewRect(c, "petRow" + i, X, y, W, RowH);
                Image bg = row.gameObject.AddComponent<Image>();
                bg.sprite = rowBgSprite;
                bg.type = Image.Type.Sliced;
                bg.color = new Color(0.16f, 0.17f, 0.21f, 0.85f);
                _rowBgs[i] = bg;
                UguiKit.NewText(row, "name", 10f, 8f, 250f, 20f, 14, new Color(0.95f, 0.96f, 0.98f),
                    TextAnchor.MiddleLeft, true, f).text = e.DispName;
                UguiKit.NewText(row, "desc", 10f, 30f, 330f, 14f, 11, new Color(0.62f, 0.68f, 0.76f),
                    TextAnchor.MiddleLeft, false, f).text = e.DispDesc;
                _rowStates[i] = UguiKit.NewText(row, "state", RowH * -1f + 60f, 14f, 116f, 18f, 11,
                    new Color(0.62f, 0.68f, 0.76f), TextAnchor.MiddleRight, false, f);
                Button btn = row.gameObject.AddComponent<Button>();
                btn.transition = Selectable.Transition.ColorTint;
                btn.targetGraphic = bg;
                var hover = row.gameObject.AddComponent<PetRowHover>();
                hover.Owner = i;
                string id = e.Id;
                btn.onClick.AddListener(() => OnPick(id));
                hover.OnClick = () => OnPick(id);
                y += RowH + RowGap;
            }

            // 状态/预留空位列表（滚动，可见约 8 行）
            BuildSlotList(c, f, ref y);

            _pageH = y + 6f;
            _dirty = true;
            return _pageH;
        }

        private static void BuildSlotList(RectTransform c, Font f, ref float y)
        {
            UguiKit.NewText(c, "petListHdr", X, y, W, 16f, 12, new Color(0.55f, 0.60f, 0.68f),
                TextAnchor.UpperLeft, false, f).text =
                L10n.T("状态与预留空位（滚动查看）", "Status & reserved slots (scrollable)");
            y += 20f;

            RectTransform viewport = UguiKit.NewRect(c, "petView", X, y, W, VisRows * SlotH);
            viewport.gameObject.AddComponent<RectMask2D>();
            Image vi = viewport.gameObject.AddComponent<Image>();
            vi.color = new Color(0.06f, 0.10f, 0.16f, 0.85f);
            vi.raycastTarget = true;
            _viewport = viewport;

            RectTransform content = UguiKit.NewRect(viewport, "petContent", 0f, 0f, W, VisRows * SlotH);
            content.pivot = new Vector2(0f, 1f);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            _content = content;

            _scroll = viewport.gameObject.AddComponent<ScrollRect>();
            _scroll.vertical = true;
            _scroll.horizontal = false;
            _scroll.content = content;
            _scroll.viewport = viewport;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 26f;
            _scroll.content = content;

            if (_slots == null || _slots.Length < ReservedSlots)
            {
                _slots = new Text[ReservedSlots];
                for (int i = 0; i < ReservedSlots; i++)
                    _slots[i] = UguiKit.NewText(content, "petSlot" + i, 6f, i * SlotH, W - 12f, SlotH, 12,
                        new Color(0.82f, 0.88f, 0.95f), TextAnchor.MiddleLeft, false, f);
            }
            else
            {
                for (int i = 0; i < ReservedSlots; i++)
                    _slots[i] = UguiKit.NewText(content, "petSlot" + i, 6f, i * SlotH, W - 12f, SlotH, 12,
                        new Color(0.82f, 0.88f, 0.95f), TextAnchor.MiddleLeft, false, f);
            }
            _content.sizeDelta = new Vector2(0f, ReservedSlots * SlotH);
            y += VisRows * SlotH + 6f;
        }

        /// <summary>每帧同步（UguiTickMain 的 tabPet 分支调用；窗口未开时早退）。</summary>
        internal static void Sync()
        {
            if (_page == null && _switchBtn == null && _status == null) return;
            if (!IsOpen) return;
            try
            {
                if (PetFeature.StandalonePresent) return;
                bool on = PetCatalog.SystemEnabled;
                if (_switchBtn != null)
                {
                    UguiKit.SetPillColor(_switchBtn, on ? new Color(0.20f, 0.50f, 0.28f, 0.97f) : new Color(0.40f, 0.40f, 0.45f, 0.90f));
                    if (_switchLabel != null) UguiKit.SetText(_switchLabel, on ? L10n.T("已启用", "Enabled") : L10n.T("已关闭", "Disabled"));
                }
                if (_status != null)
                {
                    var curEntry = PetCatalog.Find(PetCatalog.CurrentId);
                    string pet = curEntry != null ? curEntry.DispName : L10n.T("（无）", "(none)");
                    string err = PetCatalog.LastError;
                    string extra = string.IsNullOrEmpty(err) || err == "ok" ? "" : "\n" + L10n.T("最近错误: ", "Last error: ") + err;
                    UguiKit.SetText(_status, L10n.T("当前宠物：", "Current pet: ") + pet
                        + (on ? "" : L10n.T("（总开关关）", " (master off)"))
                        + L10n.T(" · 航行时自动隐藏 · 配置位于 DSPBlueprintOffset.cfg", " · hidden while sailing · config in DSPBlueprintOffset.cfg") + extra);
                }
                if (_dirty || _rowBgs != null)
                {
                    string cur = PetCatalog.CurrentId;
                    var entries = PetCatalog.Entries;
                    if (entries != null)
                    {
                        for (int i = 0; i < _rowBgs.Length && i < entries.Count; i++)
                        {
                            bool sel = entries[i].Id == cur && PetCatalog.SystemEnabled;
                            if (_rowBgs[i] != null)
                                _rowBgs[i].color = sel
                                    ? new Color(0.48f, 0.31f, 0.10f, 0.92f)   // 选中：橙（同独立版选中行）
                                    : new Color(0.16f, 0.17f, 0.21f, 0.85f);
                            if (_rowStates[i] != null)
                                _rowStates[i].text = sel ? L10n.T("使用中", "In use") : L10n.T("点击启用", "Click to use");
                        }
                    }
                    _dirty = false;
                }
            }
            catch (Exception) { }
        }

        private static void OnSwitch()
        {
            if (PetFeature.StandalonePresent) return;
            PetCatalog.SetSystemEnabled(!PetCatalog.SystemEnabled);
            _dirty = true;
        }

        private static void OnPick(string id)
        {
            if (PetFeature.StandalonePresent) return;
            PetCatalog.Select(id);
            _dirty = true;
        }

        /// <summary>IMGUI 兜底（OnGUI 未启用 uGUI 时的同内容简版）。</summary>
        internal static void DrawImgui()
        {
            if (PetFeature.StandalonePresent)
            {
                GUILayout.Label(L10n.T("检测到独立版 DSPMiaoPet：本页已休眠让位，卸载独立版后重启即可启用。",
                    "Standalone DSPMiaoPet detected: this tab is dormant; remove it and restart."));
                return;
            }
            bool on = PetCatalog.SystemEnabled;
            if (GUILayout.Button((on ? L10n.T("宠物系统：已启用", "Pets: enabled") : L10n.T("宠物系统：已关闭", "Pets: disabled")) + L10n.T("（点击切换）", " (toggle)")))
            {
                PetCatalog.SetSystemEnabled(!on);
            }
            var curE = PetCatalog.Find(PetCatalog.CurrentId);
            GUILayout.Label(L10n.T("当前宠物：", "Current pet: ") + (curE != null ? curE.Name : L10n.T("（无）", "(none)")));
            var entries = PetCatalog.Entries;
            if (entries != null)
            {
                string cur = PetCatalog.CurrentId;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (GUILayout.Button((e.Id == cur ? "[√] " : "[ ] ") + e.DispName + " — " + e.DispDesc))
                        PetCatalog.Select(e.Id);
                }
            }
            GUILayout.Label(L10n.T("状态与预留空位：", "Status & reserved slots:"));
            for (int i = 0; i < ReservedSlots; i++)
            {
                string t = i == 0 ? L10n.T("＋ 预留空位 · 以后加入其它宠物", "+ reserved slot · future pets go here") : "";
                GUILayout.Label(t);
            }
        }

        /// <summary>页签重建/窗口销毁时调用：丢掉指向已销毁控件的引用（照 AutoRouteUi.Forget）。</summary>
        internal static void Forget()
        {
            _page = null;
            _switchBtn = null;
            _switchLabel = null;
            _status = null;
            _rowsHeader = null;
            _viewport = null;
            _content = null;
            _scroll = null;
            _slots = null;
            _rowBgs = null;
            _rowStates = null;
            _rowIds = null;
            _dirty = true;
            _pageH = 0f;
        }
    }

    /// <summary>宠物行悬停高亮（独立版 HoverTint 换成 Button+Hover 双通道；点击走 PetCatalog.Select）。</summary>
    internal sealed class PetRowHover : MonoBehaviour, IPointerClickHandler
    {
        internal int Owner;
        internal Action OnClick;
        public void OnPointerClick(PointerEventData e)
        {
            if (e != null && e.button != PointerEventData.InputButton.Left) return;
            if (OnClick != null) OnClick();
        }
        private void OnMouseEnter() { }
        private void OnMouseExit() { }
    }

    /// <summary>PetUi 兼容层：PetCatalog/PetTestHook 引用的浮窗 API 最小替换（页签化后无独立浮窗）。</summary>
    internal static class PetUi
    {
        internal static bool IsOpen { get { return PetTab.IsOpen; } }
        internal static void ToggleOpen() { PetTab.ToggleOpen(); }
        /// <summary>列表/选中变化 → 页签文字/配色需要刷新。</summary>
        internal static void RefreshIfOpen() { PetTab.MarkDirty(); }
        /// <summary>独立版浮窗自检输出引用；页签化后用 PetCatalog.LastError 汇报。</summary>
        internal static string LastError { get { return PetCatalog.LastError; } }
    }

    /// <summary>PetHotkey 兼容层：独立版 F8 热键已按用户要求不保留，这里只留常量供旧引用。</summary>
    internal static class PetHotkey
    {
        internal const string Display = "妙妙工具箱 · 宠物页签";
    }
}
