using System;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 传送带定高输入（合并版新增功能）：
    ///
    ///   拉传送带时按快捷键（默认 LeftAlt + C，cfg 可改）打开高度输入框；
    ///   输入高度后点【应用】按钮（或按回车），当前传送带路径立即抬到该高度；再按一次快捷键关闭输入框，
    ///   已确认的高度继续生效（直到退出建造 / 切换物品，或再次输入 0 回车取消）。
    ///
    /// 实现原理：
    ///   规划阶段把原生“传送带高度”状态 BuildTool_Path.altitude 清零（贴地规划，
    ///   路径水平走向、爬坡限制、连接逻辑全部原生），随后在 DeterminePreviews
    ///   后置补丁里，把每个预览节点沿径向精确抬升「输入的高度」——浮点米、
    ///   支持小数点后 4 位、不做层数取整：输入 3.63 米就是恰好离地 3.63 米
    ///   （格单位 = 输入 × 1.333333 米）。建造/存档/蓝图存的是节点真实坐标，精确高度原样保留。
    ///   续拉已有带子 / 连接建筑时，起点节点是定住的真实端点（不重复抬升），保证接缝不脱开。
    ///
    /// 交互细节：
    ///   - 输入框打开期间：VFInput.inputing 置真（屏蔽机甲移动、建造栏数字键等游戏键位）、
    ///     鼠标停在窗口上时 onGUI 置真（点击不穿透到世界）、Esc 不再取消建造（只关输入框）。
    ///   - 「工具箱-拉带按 Shift 保持高度」激活时本补丁自动让位（不写 altitude）。
    ///   - 解除定高（退出建造 / 输入 0 回车）会把工具残留的
    ///     altitude 归零，只归还我们自己写过的状态，不影响玩家用原版键位手动调的高度。
    /// </summary>
    internal static class BeltHeightInput
    {
        /// <summary>原版一个高度格（=1 层）的米数。与 DeterminePreviews 里的 1.333333 常量一致。</summary>
        internal const float LayerMeters = 1.3333334f;

        private const int WindowId = 0x4251;              // IMGUI 窗口 id（蓝图窗口用 0x4250，避开）
        private const string FieldControl = "bh_height_field";
        private const string BhDefaultHotkey = "LeftAlt + C";

        // ---------------- 配置（DSPBlueprintOffset.cfg，「快捷键修改」页可改快捷键） ----------------
        internal static ConfigEntry<string> HotkeyEntry;     // 开/关输入框的快捷键（按一次开、再按一次关）
        internal static ConfigEntry<string> UnitEntry;       // 输入单位：格（默认）/ 米
        internal static ConfigEntry<string> LastInputEntry;  // 上次输入框的内容（预填用）
        internal static ConfigEntry<int> MaxLayersEntry;     // 格数上限（正负同限）

        internal static KeyCode bhMain = KeyCode.LeftAlt;
        internal static KeyCode[] bhMods = new KeyCode[0];

        // ---------------- 运行期状态 ----------------
        private static bool _windowOpen;      // 输入框是否打开（打字中）
        private static string _inputText = "";
        private static Rect _winRect;
        private static bool _winPlaced;
        private static bool _armed;           // 已确认的定高是否生效中
        private static float _heightMeters;   // 确认的精确高度（米，可为负 = 向下）
        private static string _lastInput = ""; // 上次成功确认的输入原文（下次预填）
        private static BuildTool_Path _lastTool; // 最后一次写过 altitude 的工具实例（解除时归零用）
        private static Vector3 _prevEnd;      // 上一帧预览末节点位置（识别“续拉”的定住起点）
        private static bool _hasPrevEnd;
        private static bool _tickLogged;
        private static bool _guiBroken;

        // 4.2.72：IMGUI 三行动态文本的脏键缓存。原实现每帧都要 string.Format + 浮点 ToString +
        // 快捷键拼接（每帧数次小字符串堆分配，长时间挂机累积 GC 抖动）。这里只缓存结果串本身，
        // 脏键是纯值/引用比较（零分配）：高度、单位模式、生效开关、输入文本、快捷键。
        private static string _statusCache;              // 状态行（生效中…/未启用）
        private static string _hintCache;                // 解析提示行
        private static string _tailCache;                // 底部快捷键提示行
        private static float _cacheH = float.NaN;        // 高度键（NaN 与任何值不等 → 首次必重建）
        private static int _cacheUnit = -1;              // 单位键（-1 = 未初始化）
        private static bool _cacheArmed;                 // 生效开关键
        private static string _cacheInput;               // 提示行输入文本键（只存引用，比较用内容比较）
        private static string _cacheHotkey;              // 底部提示的快捷键键
        private static int _cacheMaxLayers = int.MinValue; // 提示行格数上限键（上限改了钳制值就变）

        /// <summary>输入框当前是否打开。EscLogic 前置、输入屏蔽读取。</summary>
        internal static bool WindowOpen { get { return _windowOpen; } }

        /// <summary>定高是否生效中（补丁读取）。</summary>
        internal static bool Armed { get { return _armed; } }

        /// <summary>生效中的精确高度（米，补丁读取；可为负）。</summary>
        internal static float HeightMeters { get { return _heightMeters; } }

        /// <summary>补丁回报工具实例（解除定高时把残留 altitude 归零）。</summary>
        internal static void NoteTool(BuildTool_Path tool)
        {
            _lastTool = tool;
        }

        /// <summary>补丁每帧回报预览末节点位置（用于识别“续拉”时被定住的起点节点）。</summary>
        internal static void NotePreviewEnd(Vector3 pos)
        {
            _prevEnd = pos;
            _hasPrevEnd = true;
        }

        /// <summary>起点节点是否为已定住的真实端点（续拉接缝：不能再抬，否则与已建带脱节）。</summary>
        internal static bool IsPinnedBegin(Vector3 beginPos)
        {
            return _hasPrevEnd && (beginPos - _prevEnd).sqrMagnitude < 0.0001f;
        }

        private static void ClearContinuation()
        {
            _hasPrevEnd = false;
            _prevEnd = Vector3.zero;
        }

        // ---------------- 初始化 / 快捷键 ----------------

        internal static void Init(ConfigFile cfg)
        {
            HotkeyEntry = cfg.Bind("传送带定高/BeltHeightInput", "快捷键", BhDefaultHotkey,
                "拉传送带时按该键打开高度输入框，再按一次关闭；输入高度 → 回车应用。" +
                "键名用 KeyCode 枚举名、+ 分隔、顺序随意，必须有且只有一个主键。示例：LeftAlt + C、LeftAlt + H");
            UnitEntry = cfg.Bind("传送带定高/BeltHeightInput", "输入单位", "格",
                "输入框数值的单位：格（原版传送带高度格，1 格 = 1.333333 米）或 米。" +
                "高度按输入值精确生效（支持小数点后 4 位，不取整到层）。输入时可加后缀临时切换：4格=4格高、4c=4格、5m=5米。");
            LastInputEntry = cfg.Bind("传送带定高/BeltHeightInput", "上次输入", "",
                "记住上次输入框的内容（含单位后缀），下次打开输入框时自动预填，直接回车即可重复使用。");
            MaxLayersEntry = cfg.Bind("传送带定高/BeltHeightInput", "格数上限", 64,
                "允许输入的最大格数（正负同限），防止误输入离谱数值。原版 1 格 = 1.333333 米。");

            ParseHotkey();
            UguiHost.OnFontRebuilt(OnSharedFontRebuilt);   // 4.3.5：语言切换/字体重建 → 缓存失效 + UGUI 窗口重建
        }

        /// <summary>4.3.5：共享字体重建/语言切换广播（UguiHost.OnFontRebuilt）。
        /// IMGUI 文本缓存键不含语言，必须整体失效；UGUI 静态文字（标题/「高度」标签/「应 用」按钮）
        /// 只在建窗时写一次，销毁窗口根让下一帧重建——否则语言切换后窗口停在旧语言
        /// （动态行每帧 L10n.T 会跟随，静态行不跟随，出现混排）。</summary>
        private static void OnSharedFontRebuilt()
        {
            InvalidateBeltHeightCache();
            if (_ugRoot != null) { UnityEngine.Object.Destroy(_ugRoot.gameObject); _ugRoot = null; }
            _ugBuilt = false;
            _ugStatusText = null;
            _ugUnitText = null;
            _ugHintText = null;
            _ugTailText = null;
            _ugInput = null;
            _ugSyncPending = true;   // 重建后把当前输入写回新控件（与开窗同路径）
        }

        /// <summary>解析快捷键（非法时退回默认 LeftAlt）。</summary>
        internal static void ParseHotkey()
        {
            KeyCode main;
            KeyCode[] mods;
            if (DSPMiaoToolbox.HotkeyHub.TryParse(HotkeyEntry != null ? HotkeyEntry.Value : null, out main, out mods))
            {
                bhMain = main;
                bhMods = mods ?? new KeyCode[0];
            }
            else
            {
                bhMain = KeyCode.C;
                bhMods = new KeyCode[] { KeyCode.LeftAlt };
            }
        }

        /// <summary>UI「快捷键设置」用：读快捷键原文。</summary>
        internal static string GetHotkeyText()
        {
            try { return HotkeyEntry != null ? HotkeyEntry.Value : BhDefaultHotkey; }
            catch { return BhDefaultHotkey; }
        }

        /// <summary>UI「快捷键设置」用：写快捷键并立即生效、写盘。成功返回规范化文本。</summary>
        internal static string TrySetHotkey(KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                if (HotkeyEntry == null) { return null; }
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, modifiers);
                if (!string.Equals(HotkeyEntry.Value, text, StringComparison.Ordinal))
                {
                    HotkeyEntry.Value = text;
                    ParseHotkey();
                    BuildFeatures.SaveQuiet();
                }
                return text;
            }
            catch
            {
                return null;
            }
        }

        // ---------------- 每帧按键 / 生命周期（BlueprintOffsetPlugin.Update 最先调用） ----------------

        internal static void TickKeys()
        {
            if (!_tickLogged)
            {
                _tickLogged = true;
                try
                {
                    BlueprintOffsetPlugin.LogToolbox("[BH] 传送带定高监听已启动：快捷键=" + GetHotkeyText() +
                        "（按一次打开输入框、再按一次关闭），单位=" + (UnitEntry != null ? UnitEntry.Value : "格"));
                }
                catch { }
            }

            try
            {
                BuildTool_Path tool = ActiveBeltTool();

                if (_windowOpen)
                {
                    if (tool == null)
                    {
                        // 打字期间退出了传送带建造 → 关闭并解除
                        CloseWindow(false);
                        Disarm(true, "退出传送带建造");
                        return;
                    }
                    // 再按一次快捷键 → 关闭输入框（未应用的输入作废）
                    // 快捷键配置成无修饰键（如裸 "C"）时跳过轮询关闭：窗口打开期间在输入框里
                    // 打到该字母会立即关窗丢输入（inputing 在窗口打开期间恒 true，无法防）
                    if (bhMods != null && bhMods.Length > 0 && KeyDownWithMods(bhMain, bhMods))
                    {
                        CloseWindow(false);
                    }
                    return;
                }

                if (_armed && tool == null)
                {
                    // 已生效期间退出传送带建造（换物品/Esc 收起建造）→ 解除并归还 altitude
                    Disarm(true, "退出传送带建造");
                    return;
                }

                // 按下快捷键 → 打开输入框（游戏自己的文本框打字时不触发）
                if (tool != null && !VFInput.inputing && KeyDownWithMods(bhMain, bhMods))
                {
                    OpenWindow();
                }
            }
            catch
            {
                // 不允许影响游戏输入
            }
        }

        // ---------------- 输入屏蔽（VFInput.UpdateGameStates 后置里调用） ----------------

        /// <summary>
        /// 输入框打开期间屏蔽游戏输入：
        ///   inputing=true → 机甲移动(RTS/SailPoser)、建造栏数字键、各 UI 快捷键全部让路
        ///   （游戏对 uGUI 输入框打字就是这么处理的，标志每帧被游戏重算，不会残留）；
        ///   鼠标停在窗口上 → onGUI=true，点击不穿透到世界。
        /// </summary>
        internal static void ApplyInputBlock()
        {
            if (!_windowOpen) { return; }
            try
            {
                // ★ UGUI 模式：_winRect 不再被 GUI.Window 更新，改用缓存的 UGUI 根屏幕矩形
                //   （照抄 BpQuickOffsetUse.ApplyInputBlock 的 _ugScreenRect 方案，y 向上）。
                if (UguiHost.UseUgui(UguiHost.FBeltHeight))
                {
                    Vector2 mpUp = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
                    if (_ugScreenRect.Contains(mpUp))
                    {
                        VFInput.inputing = true;
                        // ★ UGUI 模式绝不能 ResetInputAxes()：当帧鼠标/键盘输入被清零，
                        //   EventSystem 收不到点击 → UGUI 按钮/输入框失灵（IMGUI 分支不受影响）。
                        VFInput.onGUI = true;
                        VFInput.onGUIOperate = true;
                    }
                    return;
                }

                // ★ 红线整改（v3.3.7）：不再无条件 inputing=true。
                //   游戏在 inputing=true 期间会停用官方组合键（含 Ctrl+C 复制 / Ctrl+V 粘贴）——
                //   旧实现窗口一开就压死官方复制粘贴，即使鼠标早已回到世界。现在只有鼠标停在
                //   窗口上（正在打字/点按钮）才让路，鼠标离开窗口后官方快捷键立即恢复。
                Vector2 mp = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                if (_winRect.Contains(mp))
                {
                    VFInput.inputing = true;
                    Input.ResetInputAxes();
                    VFInput.onGUI = true;
                    VFInput.onGUIOperate = true;
                }
            }
            catch
            {
                // 不允许影响游戏输入系统
            }
        }

        // ---------------- 输入框 UI（BlueprintOffsetPlugin.OnGUI 里调用） ----------------

        internal static void OnGUIWindow()
        {
            if (UguiHost.UseUgui(UguiHost.FBeltHeight)) { return; }   // UGUI 模式：渲染交给 UguiTickBeltHeight
            if (!_windowOpen || _guiBroken) { return; }
            try
            {
                if (!_winPlaced)
                {
                    _winRect = new Rect(Screen.width * 0.5f - 165f, Screen.height * 0.62f, 330f, 172f);
                    _winPlaced = true;
                }
                _winRect = GUI.Window(WindowId, _winRect, DrawWindow,
                    DSPBlueprintOffset.L10n.T("传送带定高", "Belt Height"));

                // 输入框保持焦点：打开期间键盘一律进输入框，不会漏到游戏键位
                if (Event.current != null && Event.current.type == EventType.Layout &&
                    GUI.GetNameOfFocusedControl() != FieldControl)
                {
                    GUI.FocusControl(FieldControl);
                }
            }
            catch (Exception ex)
            {
                // IMGUI 一旦异常每帧都会复现：只关一次窗口并停绘，避免刷屏
                _guiBroken = true;
                CloseWindow(false);
                BlueprintOffsetPlugin.LogToolbox("[BH] 输入框绘制异常已停用：" + ex.Message);
            }
        }

        private static void DrawWindow(int id)
        {
            // 4.2.72：状态行改走脏键缓存——原来每帧 string.Format + 两次浮点 ToString（堆分配）；
            // 高度/单位/开关没变就直接复用上次的串。
            GUILayout.Label(StatusText());

            GUILayout.BeginHorizontal();
            GUILayout.Label(DSPBlueprintOffset.L10n.T("高度", "Height"), GUILayout.Width(48f));
            GUI.SetNextControlName(FieldControl);
            _inputText = GUILayout.TextField(_inputText ?? string.Empty, 24, GUILayout.Width(120f));
            GUILayout.Label(CurrentUnitMode() == 0
                ? DSPBlueprintOffset.L10n.T("米", "m")
                : DSPBlueprintOffset.L10n.T("格", "grid"), GUILayout.Width(34f));
            GUILayout.EndHorizontal();

            // 4.2.72：同样缓存——输入文本/高度/单位没变就不重新解析拼串
            GUILayout.Label(HintText());

            // 应用按钮：点击即按当前输入生效（主要操作方式；回车在输入框内也顺手可用）
            Color oldBg = GUI.backgroundColor;
            GUI.backgroundColor = BlueprintOffsetPlugin.ApplyGreen;   // 「应用」统一绿色
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("应 用", "Apply"), GUILayout.Height(28f)))
            {
                Confirm();
            }
            GUI.backgroundColor = oldBg;

            // 4.2.72：底部快捷键提示也缓存（GetHotkeyText 拼接 + 两个候选串原来每帧新建）
            GUILayout.Label(TailText());
            GUILayout.Space(2f);
            GUI.DragWindow();

            // 按键处理（KeyDown 只在非 Layout 事件里来）。
            // 注意：输入框获得焦点时会把 Return 的 KeyDown 消费掉（事件类型变为 Used），
            // 只查 KeyDown 永远等不到回车 —— 之前“回车没反应”就是这个原因，所以这里两种都查。
            Event e = Event.current;
            if (e == null) { return; }
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                e.Use();
                CloseWindow(false);
                return;
            }
            if ((e.type == EventType.Used || e.type == EventType.KeyDown) &&
                (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) &&
                GUI.GetNameOfFocusedControl() == FieldControl)
            {
                Confirm();
            }
        }

        private static string ParseHint()
        {
            float meters;
            if (TryParseHeight(_inputText, out meters))
            {
                if (meters == 0f)
                {
                    return DSPBlueprintOffset.L10n.T(
                        "空 / 0 = 恢复贴地；高度按输入精确生效（最多 4 位小数），1 格 = 1.333333 米",
                        "Empty / 0 = back to ground; height is applied exactly (up to 4 decimals), 1 grid = 1.333333 m");
                }
                return DSPBlueprintOffset.L10n.T(
                        "将精确抬升 ", "Will lift exactly ")
                     + meters.ToString("0.####", CultureInfo.InvariantCulture)
                     + DSPBlueprintOffset.L10n.T(" 米（", " m (")
                     + (meters / LayerMeters).ToString("0.####", CultureInfo.InvariantCulture)
                     + DSPBlueprintOffset.L10n.T(" 格），点【应用】生效", " grid), press Apply");
            }
            return DSPBlueprintOffset.L10n.T(
                "请输入数字（最多 4 位小数）；后缀切单位：4格=4格高，5m=5米",
                "Enter a number (up to 4 decimals); unit suffix: 4c = 4 grid high, 5m = 5 m");
        }

        /// <summary>4.2.72：界面缓存全失效（高度/开关/单位/输入变了就调一次，下一帧按需重建）。</summary>
        private static void InvalidateBeltHeightCache()
        {
            _cacheH = float.NaN;
            _cacheUnit = -1;
            _cacheArmed = false;
            _statusCache = null;
            _hintCache = null;
            _tailCache = null;
            _cacheInput = null;
            _cacheHotkey = null;
            _cacheMaxLayers = int.MinValue;
        }

        /// <summary>4.2.72：状态行缓存版——键（高度/单位/开关）不变时直接返回上次的串，零分配。</summary>
        private static string StatusText()
        {
            int unit = CurrentUnitMode();
            if (_statusCache != null && _cacheH == _heightMeters && _cacheUnit == unit && _cacheArmed == _armed)
            {
                return _statusCache;
            }
            _cacheH = _heightMeters;
            _cacheUnit = unit;
            _cacheArmed = _armed;
            _statusCache = _armed
                ? string.Format(
                    DSPBlueprintOffset.L10n.T("生效中：{0:0.####} 米（{1:0.####} 格）—— 新拉的传送带都在这个高度",
                        "Active: {0:0.####} m ({1:0.####} grid) — newly pulled belts will use this height"),
                    _heightMeters, _heightMeters / LayerMeters)
                : DSPBlueprintOffset.L10n.T("未启用（传送带贴地）", "Inactive (belts snap to ground)");
            return _statusCache;
        }

        /// <summary>4.2.72：解析提示行缓存版（ParseHint 内含解析+ToString+拼接，只在输入或单位真变了才重算）。
        /// 输入文本用内容比较（Ordinal，无分配），_cacheInput 只存引用不拷贝。</summary>
        private static string HintText()
        {
            int unit = CurrentUnitMode();
            int maxL = 64;
            try { if (MaxLayersEntry != null && MaxLayersEntry.Value > 0) maxL = MaxLayersEntry.Value; } catch { }
            if (_hintCache != null && _cacheUnit == unit && _cacheH == _heightMeters &&
                _cacheMaxLayers == maxL &&
                string.Equals(_cacheInput, _inputText, StringComparison.Ordinal))
            {
                return _hintCache;
            }
            _cacheInput = _inputText;          // 只存引用：下次用内容比较判脏，避免每帧拷贝字符串
            _cacheUnit = unit;
            _cacheH = _heightMeters;
            _cacheMaxLayers = maxL;            // 格数上限参与钳制，改了要重算（否则提示里的米数会旧）
            _hintCache = ParseHint();
            return _hintCache;
        }

        /// <summary>4.2.72：底部快捷键提示缓存版（快捷键改了 _cacheHotkey 不等 → 自动重建）。</summary>
        private static string TailText()
        {
            string hk = GetHotkeyText();
            if (_tailCache != null && string.Equals(_cacheHotkey, hk, StringComparison.Ordinal))
            {
                return _tailCache;
            }
            _cacheHotkey = hk;
            _tailCache = DSPBlueprintOffset.L10n.T(
                "Esc=取消   " + hk + " 再按一次=关闭",
                "Esc = cancel   " + hk + " again = close");
            return _tailCache;
        }

        // ---------------- 应用 / 取消 ----------------

        private static void Confirm()
        {
            float meters;
            if (!TryParseHeight(_inputText, out meters))
            {
                Tip(DSPBlueprintOffset.L10n.T(
                    "高度格式无法识别：「" + (_inputText ?? "") + "」，请重新输入",
                    "Unrecognised height: \"" + (_inputText ?? "") + "\", please re-enter"));
                return;
            }

            bool wasArmed = _armed;
            _heightMeters = meters;
            _armed = meters != 0f;
            // 4.2.72：应用后高度/开关都换了 → 三行缓存整体失效，下一帧重建（不是每帧重建）
            InvalidateBeltHeightCache();
            _lastInput = (_inputText ?? "").Trim();

            if (LastInputEntry != null)
            {
                try { LastInputEntry.Value = _lastInput; BuildFeatures.SaveQuiet(); } catch { }
            }

            CloseWindow(true);
            if (meters == 0f)
            {
                // 0 = 解除：工具残留 altitude 归零，立刻恢复贴地
                Disarm(true, DSPBlueprintOffset.L10n.T("输入 0", "input 0"));
                if (!wasArmed) { Tip(DSPBlueprintOffset.L10n.T("传送带定高：已是贴地状态", "Belt height: already at ground level")); }
            }
            else
            {
                Tip(string.Format(
                    DSPBlueprintOffset.L10n.T("传送带定高：精确抬升 {0:0.####} 米（{1:0.####} 格）已应用",
                        "Belt height: lifted exactly {0:0.####} m ({1:0.####} grid) applied"),
                    meters, meters / LayerMeters));
                BlueprintOffsetPlugin.LogToolbox("[BH] 定高已应用：精确 " +
                    meters.ToString("0.####", CultureInfo.InvariantCulture) + " 米（快捷键=" + GetHotkeyText() + "）");
            }
        }

        /// <summary>解除定高。resetTool=true 时把工具残留的 altitude 归零（只归还我们自己写过的状态）。</summary>
        private static void Disarm(bool resetTool, string reason)
        {
            bool was = _armed;
            _armed = false;
            _heightMeters = 0f;
            // 4.2.72：解除后状态行要回到「未启用」，缓存失效一次（避免沿用生效中的旧串）
            InvalidateBeltHeightCache();
            ClearContinuation();
            if (resetTool && _lastTool != null)
            {
                try { _lastTool.altitude = 0; } catch { }
            }
            if (was)
            {
                Tip(DSPBlueprintOffset.L10n.T("传送带定高已解除（" + reason + "），恢复贴地",
                    "Belt height removed (" + reason + "), belts snap to ground again"));
                BlueprintOffsetPlugin.LogToolbox("[BH] 定高已解除（" + reason + "）");
            }
        }

        private static void CloseWindow(bool confirmed)
        {
            if (_windowOpen && !confirmed)
            {
                BlueprintOffsetPlugin.LogToolbox("[BH] 输入框已关闭（未应用的输入作废）");
            }
            _windowOpen = false;
            _inputText = "";
        }

        private static void OpenWindow()
        {
            _windowOpen = true;
            _inputText = _lastInput ?? string.Empty;
            _ugSyncPending = true;             // UGUI：本次内容写进 InputField（只此一次，防覆盖打字）
            if (!_winPlaced)
            {
                _winRect = new Rect(Screen.width * 0.5f - 165f, Screen.height * 0.62f, 330f, 172f);
                _winPlaced = true;
            }
            BlueprintOffsetPlugin.LogToolbox("[BH] 输入框已打开（快捷键=" + GetHotkeyText() +
                (_armed ? "，当前定高 " + _heightMeters.ToString("0.####", CultureInfo.InvariantCulture) + " 米" : "，未启用") + "）");
        }

        // ---------------- 解析 / 小工具 ----------------

        /// <summary>
        /// 解析输入：空=0（解除）；纯数字按当前单位（格/米，cfg「输入单位」）；
        /// 后缀 格/c/layer=按格，m/米=按米。高度按输入精确生效（四舍五入到小数点后 4 位），
        /// 量级钳制到 ±格数上限。返回 false 表示格式不认识。
        /// </summary>
        private static bool TryParseHeight(string text, out float meters)
        {
            meters = 0f;
            // 归一化：全角数字/句号→半角、中文句号→小数点、多敲的小数点折叠、去零宽字符（再 Trim）
            string t = NumericParse.NormalizeInput(text ?? "");
            if (t.Length == 0) { return true; }   // 空 = 贴地

            int unit = CurrentUnitMode();          // 0=米 1=格
            string low = t.ToLowerInvariant();
            if (EndsWith(low, "m") || EndsWith(t, "米"))
            {
                unit = 0;
                t = t.Substring(0, t.Length - 1).Trim();   // “m”和“米”都是 1 个字符
            }
            else if (EndsWith(low, "c") || EndsWith(low, "layer") || EndsWith(t, "层") || EndsWith(t, "格"))
            {
                unit = 1;
                if (EndsWith(t, "层") || EndsWith(t, "格")) { t = t.Substring(0, t.Length - 1); }
                else if (EndsWith(low, "layer")) { t = t.Substring(0, t.Length - 5); }
                else { t = t.Substring(0, t.Length - 1); }
                t = t.Trim();
            }

            float v;
            if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
            {
                return false;
            }

            // 小数点后最多 4 位（四舍五入）
            v = Mathf.Round(v * 10000f) / 10000f;

            int maxL = 64;
            try { if (MaxLayersEntry != null && MaxLayersEntry.Value > 0) { maxL = MaxLayersEntry.Value; } } catch { }

            meters = unit == 0 ? v : v * LayerMeters;
            float maxMeters = maxL * LayerMeters;
            meters = Mathf.Clamp(meters, -maxMeters, maxMeters);
            meters = Mathf.Round(meters * 10000f) / 10000f;
            return true;
        }

        private static bool EndsWith(string s, string suffix)
        {
            return !string.IsNullOrEmpty(s) && s.EndsWith(suffix, StringComparison.Ordinal);
        }

        private static int CurrentUnitMode()
        {
            try
            {
                string u = UnitEntry != null ? UnitEntry.Value : null;
                return (u == "格" || u == "层") ? 1 : 0;   // “层”保留为“格”的兼容别名
            }
            catch
            {
                return 0;
            }
        }

        private static bool KeyDownWithMods(KeyCode main, KeyCode[] mods)
        {
            try
            {
                // 3.3.2 起顺序无关：主键/修饰键不分先后，凑齐当帧触发一次
                return DSPMiaoToolbox.HotkeyHub.ComboPressed(main, mods);
            }
            catch { return false; }
        }

        /// <summary>当前激活的传送带建造工具（选着传送带且处于建造状态时非空）。</summary>
        internal static BuildTool_Path ActiveBeltTool()
        {
            try
            {
                Player p = GameMain.mainPlayer;
                if (p == null) { return null; }
                PlayerController c = p.controller;
                if (c == null || c.actionBuild == null) { return null; }
                return c.actionBuild.activeTool as BuildTool_Path;
            }
            catch
            {
                return null;
            }
        }

        private static void Tip(string msg)
        {
            try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
        }

        #region 传送带定高输入框 UGUI 渲染层（UI/Mode=UGUI 时启用；异常自动回退 IMGUI）

        // 架构见 docs\DSP-IMGUI-to-UGUI-经验.md + BpQuickOffsetUse 偏移窗口同款套路：
        // 逻辑（_inputText/Confirm/Disarm/CloseWindow）一行不动，InputField.onValueChanged
        // 直接写回 _inputText，onSubmit 走与「应用」按钮相同的 Confirm（仅窗口开着时）。
        private static RectTransform _ugRoot;          // 窗口根（330×172，canvas 中心锚点；开=SetOn）
        private static Text _ugStatusText;             // 状态行（生效中…/未启用，SetText 去抖）
        private static Text _ugUnitText;               // 输入框右侧单位（米/格，随 cfg 变）
        private static Text _ugHintText;               // 解析提示行（ParseHint，SetText 去抖）
        private static Text _ugTailText;               // 底部快捷键提示（配置改了跟着变）
        private static InputField _ugInput;            // 高度输入框
        private static Rect _ugScreenRect;             // UGUI 根屏幕矩形（y 向上，ApplyInputBlock 用）
        private static readonly Vector3[] _ugCorners = new Vector3[4];
        private static bool _ugBuilt;
        private static bool _ugSyncPending;            // 只在开窗时把 _inputText 写进控件（防每帧覆盖用户输入）

        /// <summary>构建一次窗口层级（330×172；初始位置与 IMGUI 版一致：水平居中、62% 屏高；标题栏可拖动）。</summary>
        private static void EnsureUguiBeltHeight()
        {
            if (_ugBuilt) return;
            RectTransform canvas = UguiHost.EnsureCanvas();
            if (canvas == null) return;
            Font f = UguiHost.Font;
            Color bgCol = new Color(0.13f, 0.13f, 0.14f, 0.96f);
            Sprite pill = UguiKit.SpriteFrom(UguiKit.GenRounded(32, 32, 8f, Color.white, Color.clear, 0f), new Vector4(8f, 8f, 8f, 8f));

            // 根：330×172，屏幕定位（canvas 中心锚点；ScreenToCanvas 把 IMGUI 左上坐标翻成 y 向上）
            _ugRoot = UguiKit.NewRect(canvas, "BH_HeightWin", 0f, 0f, 330f, 172f);
            _ugRoot.anchorMin = new Vector2(0.5f, 0.5f);
            _ugRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _ugRoot.pivot = new Vector2(0.5f, 0.5f);
            _ugRoot.anchoredPosition = UguiHost.ScreenToCanvas(Screen.width * 0.5f - 165f, Screen.height * 0.62f);
            UguiHost.ApplyWindowScale(_ugRoot);   // 全局界面缩放（UI/界面缩放，默认 0.9）
            UguiKit.NewImage(_ugRoot, "bg", 0f, 0f, 330f, 172f, pill, bgCol, Image.Type.Sliced, true);

            // 标题栏（拖动手柄）+ 标题文字（与 IMGUI GUI.Window 标题一致）
            RectTransform title = UguiKit.NewRect(_ugRoot, "title", 0f, 0f, 330f, 26f);
            Image titleBg = title.gameObject.AddComponent<Image>();
            titleBg.color = new Color(0f, 0f, 0f, 0f);
            titleBg.raycastTarget = true;                 // 拖动手柄必须可点
            UguiKit.MakeDraggable(title, _ugRoot);
            UguiKit.NewText(title, "t", 8f, 0f, 314f, 26f, 15, Color.white, TextAnchor.MiddleLeft, true, f)
                .text = DSPBlueprintOffset.L10n.T("传送带定高", "Belt Height");

            // 状态行（生效中…/未启用）
            _ugStatusText = UguiKit.NewText(_ugRoot, "status", 8f, 30f, 314f, 32f, 12,
                new Color(1f, 0.85f, 0.4f), TextAnchor.MiddleLeft, false, f, true);

            // 高度行：标签(48 宽) + 输入框(120 宽) + 单位（与 IMGUI 版 DrawWindow 的列位置对齐）
            UguiKit.NewText(_ugRoot, "hLb", 8f, 66f, 48f, 22f, 14, Color.white, TextAnchor.MiddleLeft, false, f)
                .text = DSPBlueprintOffset.L10n.T("高度", "Height");
            _ugInput = NewUguiInputField(_ugRoot, "hField", 58f, 66f, 120f, 22f, f);
            _ugUnitText = UguiKit.NewText(_ugRoot, "hUnit", 182f, 66f, 40f, 22f, 14,
                new Color(0.85f, 0.85f, 0.85f), TextAnchor.MiddleLeft, false, f);

            // 解析提示行（ParseHint，每帧 SetText 去抖）
            _ugHintText = UguiKit.NewText(_ugRoot, "hint", 8f, 92f, 314f, 28f, 12,
                new Color(0.8f, 0.8f, 0.8f), TextAnchor.MiddleLeft, false, f, true);

            // 「应 用」按钮：统一绿色（与 IMGUI 版 backgroundColor=ApplyGreen 一致）
            UguiKit.NewPill(_ugRoot, "applyBtn", 90f, 124f, 150f, 26f,
                DSPBlueprintOffset.L10n.T("应 用", "Apply"), 14, pill,
                BlueprintOffsetPlugin.ApplyGreen, f, Confirm);

            // 底部快捷键提示
            _ugTailText = UguiKit.NewText(_ugRoot, "tail", 8f, 154f, 314f, 16f, 12,
                new Color(0.7f, 0.7f, 0.7f), TextAnchor.MiddleLeft, false, f);

            _ugBuilt = true;
            _ugSyncPending = true;
        }

        /// <summary>InputField 工厂（照抄 BpQuickOffsetUse.NewInputFieldCore 风格）：背景即点击区，Text 永不 raycast；回车=Confirm。</summary>
        private static InputField NewUguiInputField(Transform parent, string name, float x, float y,
            float w, float h, Font font)
        {
            RectTransform rt = UguiKit.NewRect(parent, name, x, y, w, h);
            Image bg = rt.gameObject.AddComponent<Image>();
            bg.color = new Color(0f, 0.2f, 0.28f, 0.9f);
            bg.raycastTarget = true;                      // 背景即点击区
            InputField inp = rt.gameObject.AddComponent<InputField>();
            inp.targetGraphic = bg;
            inp.transition = Selectable.Transition.ColorTint;
            inp.lineType = InputField.LineType.SingleLine;
            Text txt = UguiKit.NewText(rt, "text", 6f, 0f, w - 12f, h, 14, Color.white, TextAnchor.MiddleLeft, false, font);
            inp.textComponent = txt;
            inp.text = string.Empty;
            inp.onValueChanged.AddListener(s => _inputText = s);
            inp.onSubmit.AddListener(s => { if (_windowOpen) Confirm(); });   // 回车 = 应用（仅窗口开着时）
            UguiKit.AttachFocusGlow(inp);                 // 聚焦高亮（点击输入框明显变色）
            return inp;
        }

        /// <summary>UGUI 每帧同步（接线点：BlueprintOffsetPlugin.Update → UguiHost.Tick 之后调用；Esc 关窗也在这里兜底）。</summary>
        internal static void UguiTickBeltHeight()
        {
            if (!UguiHost.UseUgui(UguiHost.FBeltHeight) || !_windowOpen)
            {
                UguiKit.SetOn(_ugRoot, false);
                return;
            }
            try
            {
                if (UguiHost.EnsureCanvas() == null) return;
                EnsureUguiBeltHeight();
                if (_ugRoot == null) return;
                UguiKit.SetOn(_ugRoot, true);

                // 屏幕矩形缓存（ApplyInputBlock 用）：GetWorldCorners → min/max；
                // 缩放恒 1 时 canvas 单位 = 屏幕像素（y 向上），存 y 向上的 Rect。
                _ugRoot.GetWorldCorners(_ugCorners);
                _ugScreenRect = Rect.MinMaxRect(_ugCorners[0].x, _ugCorners[0].y, _ugCorners[2].x, _ugCorners[2].y);

                // 开窗时才把 _inputText 写进控件（防每帧覆盖用户正在输入的内容）
                if (_ugSyncPending)
                {
                    _ugSyncPending = false;
                    if (_ugInput != null) _ugInput.text = _inputText ?? string.Empty;
                }

                // 动态文本（SetText 去抖，只有变化才写）
                UguiKit.SetText(_ugStatusText, _armed
                    ? string.Format(
                        DSPBlueprintOffset.L10n.T("生效中：{0:0.####} 米（{1:0.####} 格）—— 新拉的传送带都在这个高度",
                            "Active: {0:0.####} m ({1:0.####} grid) — newly pulled belts will use this height"),
                        _heightMeters, _heightMeters / LayerMeters)
                    : DSPBlueprintOffset.L10n.T("未启用（传送带贴地）", "Inactive (belts snap to ground)"));
                UguiKit.SetText(_ugUnitText, CurrentUnitMode() == 0
                    ? DSPBlueprintOffset.L10n.T("米", "m")
                    : DSPBlueprintOffset.L10n.T("格", "grid"));
                UguiKit.SetText(_ugHintText, ParseHint());
                UguiKit.SetText(_ugTailText, DSPBlueprintOffset.L10n.T(
                    "Esc=取消   " + GetHotkeyText() + " 再按一次=关闭",
                    "Esc = cancel   " + GetHotkeyText() + " again = close"));

                // ★ Esc 关闭（UGUI 模式 OnGUI 不跑，走与 IMGUI 相同的关闭路径：不应用输入）
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    CloseWindow(false);
                }
            }
            catch (Exception ex)
            {
                // 全身兜底：销毁 UGUI 根 + 清空引用，落回 IMGUI（该功能被 UguiHost 标记回退，
                // OnGUIWindow 的 UseUgui 变 false，恢复画 IMGUI 窗口）
                UguiHost.FallBack(UguiHost.FBeltHeight, "传送带定高输入框", ex);
                if (_ugRoot != null) { UnityEngine.Object.Destroy(_ugRoot.gameObject); _ugRoot = null; }
                _ugBuilt = false;
                _ugStatusText = null;
                _ugUnitText = null;
                _ugHintText = null;
                _ugTailText = null;
                _ugInput = null;
            }
        }

        #endregion
    }

    /// <summary>
    /// 精确定高（核心补丁）：规划层高清零 → 原版按贴地规划出路径形状，
    /// 然后把每个预览节点沿径向精确抬升「输入高度」（浮点米，不取整到层）。
    /// 续拉已有带子时，起点节点是已建带的真实端点（与上一帧预览末节点重合），
    /// 保持不动以免接缝脱开；连接建筑（startObjectId&gt;0）的端口同理保持原位。
    /// 「拉带按 Shift 保持高度」激活时让位。
    /// </summary>
    [HarmonyPatch(typeof(BuildTool_Path), "DeterminePreviews")]
    internal static class Patch_BeltHeightAltitude
    {
        private static void Postfix(BuildTool_Path __instance)
        {
            try
            {
                if (!BeltHeightInput.Armed) { return; }
                if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) { return; }

                // 规划层清零：先按贴地规划（同时清掉原版键位在本帧开头做的逐层增减）
                __instance.altitude = 0;
                BeltHeightInput.NoteTool(__instance);

                float lift = BeltHeightInput.HeightMeters;
                if (lift == 0f) { return; }

                var bps = __instance.buildPreviews;
                if (bps == null || bps.Count == 0) { return; }

                // 起点（第一段 begin）为已定住的真实端点时不重复抬升，保证接缝不脱开；
                // 终点对称处理：终点悬停在建筑/机器端口上（castObjectId != 0）时，最后一段的
                // lpos2 就是精确端口位置，同样不抬升（否则带子终点悬在端口上方 → 连接失败/死带）
                bool firstPinned = __instance.startObjectId != 0 || BeltHeightInput.IsPinnedBegin(bps[0].lpos);
                bool lastPinned = __instance.castObjectId != 0;

                for (int i = 0; i < bps.Count; i++)
                {
                    BuildPreview bp = bps[i];
                    if (bp == null) { continue; }
                    bool isLast = (i == bps.Count - 1);
                    if (!(i == 0 && firstPinned)) { bp.lpos = Lift(bp.lpos, lift); }
                    if (!(isLast && lastPinned)) { bp.lpos2 = Lift(bp.lpos2, lift); }
                }

                BeltHeightInput.NotePreviewEnd(bps[bps.Count - 1].lpos2);
            }
            catch
            {
                // 不允许影响建造流程
            }
        }

        /// <summary>沿径向精确抬升：|v| += lift（方向不变）。</summary>
        private static Vector3 Lift(Vector3 v, float lift)
        {
            float m = v.magnitude;
            return m > 0.001f ? v * ((m + lift) / m) : v;
        }
    }

    /// <summary>输入框打开期间，Esc 只用于关闭输入框，不再取消当前传送带摆放。</summary>
    [HarmonyPatch(typeof(BuildTool_Path), "EscLogic")]
    internal static class Patch_BeltHeightEscGuard
    {
        private static bool Prefix()
        {
            return !BeltHeightInput.WindowOpen && !BeltHoverBuild.WindowOpen;
        }
    }
}
