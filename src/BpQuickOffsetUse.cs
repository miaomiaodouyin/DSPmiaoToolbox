using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 蓝图快速偏移输出（蓝图框选模式，默认 Alt+V）：
    ///   蓝图模式下框选建筑后按 Alt+V 弹出 X/Y/Z 偏移对话框（单位：格，精确到小数点后 4 位），
    ///   回车（或点「输出蓝图」）= 把偏移写入当前框选蓝图并立即进入粘贴模式 ——
    ///   等效于原版蓝图面板的【立即使用】按钮，只是带上了输入的偏移。
    /// 与「悬浮传送带」（Alt+V）上下文互斥：本功能只在蓝图框选工具激活时触发，
    /// 悬浮传送带只在手持传送带悬停传送带时触发，互不干扰。
    /// </summary>
    internal static class BpQuickOffsetUse
    {
        private const int WindowId = 0x4254;              // IMGUI 窗口 id（0x4250 工具箱 / 0x4251 定高 / 0x4252 悬浮带，避开）
        private const string FieldX = "bq_field_x";
        private const string FieldY = "bq_field_y";
        private const string FieldZ = "bq_field_z";
        private const string FieldSX = "bq_field_sx";
        private const string FieldSY = "bq_field_sy";
        private const string FieldSZ = "bq_field_sz";
        private const string FieldRot = "bq_field_rot";
        private const string DefaultHotkey = "LeftAlt + V";
        private const float MinOffsetZ = -0.1f;           // 与工具箱「坐标偏移」同口径
        private const float MaxOffsetZ = 48.1f;

        // ---------------- 配置（DSPBlueprintOffset.cfg，「快捷键修改」页可改） ----------------
        internal static ConfigEntry<string> HotkeyEntry;

        internal static KeyCode bqMain = KeyCode.LeftAlt;
        internal static KeyCode[] bqMods = new KeyCode[] { KeyCode.V };

        // ---------------- 运行期状态 ----------------
        private static bool _windowOpen;
        private static string _inX = "0";
        private static string _inY = "0";
        private static string _inZ = "0";
        private static string _lsx = "1.0";             // 线性变换：缩放 X/Y/Z
        private static string _lsy = "1.0";
        private static string _lsz = "1.0";
        private static string _lrot = "0";              // 线性变换：旋转角度（度）
        private static int _lxAnchor;                   // X 缩放基准：0=最左，1=中心，2=最右
        private static int _lyAnchor;                   // Y 缩放/旋转基准：0=包围盒中心，1=左侧中点，2=右侧中点，3=原点
        private static int _lrotCombo;                  // 0=逆时针·同向，1=逆时针·反向，2=顺时针·同向，3=顺时针·反向
        private static Rect _winRect;
        private static bool _winPlaced;
        private static bool _guiBroken;
        private static bool _pendingFocusX;               // 开窗后首帧把焦点放到平移 X（一次性）
        private static string _status = "";

        /// <summary>输入框当前是否打开（EscLogic / 输入屏蔽读取）。</summary>
        internal static bool WindowOpen { get { return _windowOpen; } }

        // ---------------- 初始化 / 快捷键 ----------------

        internal static void Init(ConfigFile cfg)
        {
            HotkeyEntry = cfg.Bind("蓝图快速偏移输出/BpQuickOffsetUse", "快捷键", DefaultHotkey,
                "蓝图框选模式下按该键打开 X/Y/Z 偏移对话框（单位：格，精确到小数点后 4 位），" +
                "回车 = 偏移并立即进入粘贴模式（等效原版蓝图面板的「立即使用」按钮）。" +
                "与「悬浮传送带」上下文互斥（蓝图框选模式优先触发本功能）。" +
                "键名用 KeyCode 枚举名、+ 分隔，示例：LeftAlt + V");
            ParseHotkey();
            UguiHost.OnFontRebuilt(OnSharedFontRebuilt);   // 4.3.5：语言切换/字体重建 → UGUI 窗口重建
        }

        /// <summary>4.3.5：共享字体重建/语言切换广播（UguiHost.OnFontRebuilt）。
        /// UGUI 静态文字（标题/轴标签/按钮）只在建窗时写一次，销毁窗口根让下一帧重建，
        /// 否则语言切换后停在旧语言；动态行（已选建筑计数/状态）每帧 L10n.T 自动跟随。</summary>
        private static void OnSharedFontRebuilt()
        {
            if (_ugRoot != null) { UnityEngine.Object.Destroy(_ugRoot.gameObject); _ugRoot = null; }
            _ugBuilt = false;
            _ugFields = null;
            _ugCountText = null;
            _ugStatusText = null;
            _ugSegX = null;
            _ugSegY = null;
            _ugSegR = null;
            _ugSyncPending = true;   // 重建后把当前字段值写回新控件（与开窗同路径）
        }

        internal static void ParseHotkey()
        {
            KeyCode main;
            KeyCode[] mods;
            if (DSPMiaoToolbox.HotkeyHub.TryParse(HotkeyEntry != null ? HotkeyEntry.Value : null, out main, out mods))
            {
                bqMain = main;
                bqMods = mods ?? new KeyCode[0];
            }
            else
            {
                bqMain = KeyCode.V;
                bqMods = new KeyCode[] { KeyCode.LeftAlt };
            }
        }

        internal static string GetHotkeyText()
        {
            try { return HotkeyEntry != null ? HotkeyEntry.Value : DefaultHotkey; }
            catch { return DefaultHotkey; }
        }

        internal static string TrySetHotkey(KeyCode main, KeyCode[] mods)
        {
            try
            {
                if (HotkeyEntry == null) { return null; }
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, mods);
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

        // ---------------- 每帧轮询（BlueprintOffsetPlugin.Update 调用） ----------------

        internal static void Tick()
        {
            try
            {
                BuildTool_BlueprintCopy tool = CopyTool();
                if (_windowOpen)
                {
                    // ★ Esc 关闭对话框（死局兜底）：不管游戏当前屏蔽状态如何，Esc 都能直接关窗。
                    //   关窗后游戏输入立即恢复，可重新框选或退出蓝图模式。
                    try
                    {
                        if (Input.GetKeyDown(KeyCode.Escape))
                        {
                            CloseWindow(false);
                            Tip(DSPBlueprintOffset.L10n.T("偏移对话框已关闭（Esc），可重新框选", "Offset dialog closed (Esc) — frame-select again anytime"));
                        }
                    }
                    catch { }
                    if (tool == null)
                    {
                        // 退出了蓝图框选模式 → 关闭对话框（未应用的输入作废）
                        CloseWindow(false);
                        Tip(DSPBlueprintOffset.L10n.T("已退出蓝图框选模式，偏移对话框已关闭",
                            "Left blueprint select mode — offset dialog closed"));
                    }
                    return;
                }

                if (VFInput.inputing) { return; }
                if (BeltHeightInput.WindowOpen || BeltHoverBuild.WindowOpen) { return; }
                if (tool == null) { return; }
                try { if (tool.blueprint == null) { return; } }
                catch { return; }

                if (KeyDownWithMods(bqMain, bqMods))
                {
                    OpenWindow();
                }
            }
            catch
            {
                // 不允许影响游戏输入
            }
        }

        private static BuildTool_BlueprintCopy CopyTool()
        {
            try
            {
                Player p = GameMain.mainPlayer;
                if (p == null) { return null; }
                PlayerController c = p.controller;
                if (c == null || c.actionBuild == null) { return null; }
                return c.actionBuild.activeTool as BuildTool_BlueprintCopy;
            }
            catch
            {
                return null;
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

        // ---------------- 输入屏蔽（VFInput.UpdateGameStates 后置里调用） ----------------

        internal static void ApplyInputBlock()
        {
            // 4.2.72：_guiBroken（窗口因 IMGUI 异常被停用）时窗口一个像素都画不出来，
            // 但 _windowOpen 仍为 true —— 原来这里只判 _windowOpen，于是屏幕中央 340×540
            // 区域继续 VFInput.inputing=true + ResetInputAxes()，玩家看到的是
            // 「中间一大块点不动、框选/拖拽全失灵，却没有任何窗口」，无从判断是谁在吞输入。
            if (!_windowOpen || _guiBroken) { return; }
            try
            {
                // ★ 只在鼠标位于窗口上时才屏蔽游戏键位/点击穿透。
                //   旧实现无条件置 VFInput.inputing=true：只要对话框开着，游戏的框选拖拽、
                //   Esc/退出热键全部被吞掉 —— 「先按出 UI 再框选」直接死局（无法框选也无法退出）。
                //   现在鼠标不在窗口上时游戏输入完全正常：可以拖框选建筑（选择结果实时反馈到
                //   「已选建筑」计数）、可以退出蓝图模式；鼠标回到窗口上时自动恢复屏蔽，
                //   在输入框里打字不会受游戏键位干扰。
                Vector2 mp = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                if (UguiHost.UseUgui(UguiHost.FQuickOffset))
                {
                    // UGUI 模式：_winRect 不再被 GUI.Window 更新（没人写它），改用缓存的
                    // UGUI 根屏幕矩形（GetWorldCorners → min/max；缩放恒 1，像素 1:1）。
                    // _ugScreenRect 按 y 向上（Unity 世界/屏幕坐标）存储，鼠标用 y 向上坐标直接比对。
                    Vector2 mpUp = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
                    if (_ugScreenRect.Contains(mpUp))
                    {
                        VFInput.inputing = true;
                        // ★ UGUI 模式绝不能 ResetInputAxes()：当帧鼠标/键盘输入被清零，
                        //   EventSystem 收不到点击 → UGUI 按钮/输入框失灵（IMGUI 分支不受影响）。
                        VFInput.onGUI = true;
                        VFInput.onGUIOperate = true;
                    }
                }
                else if (_winRect.Contains(mp))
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
            if (UguiHost.UseUgui(UguiHost.FQuickOffset)) { return; }   // UGUI 模式下不画 IMGUI（渲染层可插拔）
            if (!_windowOpen || _guiBroken) { return; }
            try
            {
                if (!_winPlaced)
                {
                    _winRect = new Rect(Screen.width * 0.5f - 170f, Screen.height * 0.5f, 340f, 540f);
                    _winPlaced = true;
                }
                _winRect = GUI.Window(WindowId, _winRect, DrawWindow,
                    DSPBlueprintOffset.L10n.T("蓝图偏移输出 (Alt+V)", "Blueprint Offset & Use (Alt+V)"));

                // 开窗后自动把焦点放到平移 X（方便直接键入偏移）。
                // 旧的“焦点保持（每帧把焦点拉回输入框）”已移除：它让键盘焦点永远在输入框上，
                // 配合输入屏蔽把框选/Esc 全部锁死（先开窗再框选 = 死局）。现在焦点跟随点击
                // 自然流动：点进输入框键入，点外/框选时焦点离开 → 游戏输入恢复正常。
                if (_pendingFocusX && Event.current != null && Event.current.type == EventType.Layout)
                {
                    GUI.FocusControl(FieldX);
                    _pendingFocusX = false;
                }
            }
            catch (Exception ex)
            {
                _guiBroken = true;
                CloseWindow(false);
                BlueprintOffsetPlugin.LogToolbox("[BQ] 偏移对话框绘制异常已停用：" + ex.Message);
            }
        }

        private static void DrawWindow(int id)
        {
            int count = 0;
            try
            {
                BuildTool_BlueprintCopy tool = CopyTool();
                if (tool != null && tool.blueprint != null && tool.blueprint.buildings != null)
                {
                    count = tool.blueprint.buildings.Length;
                }
            }
            catch { }

            GUILayout.Label(DSPBlueprintOffset.L10n.T(
                "已选建筑：" + count + " 个 —— 输出顺序：先缩放/旋转（绕基准点），再按 X/Y/Z 平移",
                "Selected buildings: " + count + " — order: scale/rotate around anchor first, then offset by X/Y/Z"));

            // 行 1：平移（格）
            // 行 1：平移 X/Y（格）
            GUILayout.BeginHorizontal();
            GUILayout.Label(DSPBlueprintOffset.L10n.T("平移", "Move"), GUILayout.Width(44f));
            GUILayout.Label("X", GUILayout.Width(18f));
            GUI.SetNextControlName(FieldX);
            _inX = GUILayout.TextField(_inX ?? "0", 24, GUILayout.Width(90f));
            GUILayout.Label("Y", GUILayout.Width(18f));
            GUI.SetNextControlName(FieldY);
            _inY = GUILayout.TextField(_inY ?? "0", 24, GUILayout.Width(90f));
            GUILayout.Label(DSPBlueprintOffset.L10n.T("格", "grid"), GUILayout.Width(34f));
            GUILayout.EndHorizontal();

            // 行 2：平移 Z（高度格）
            GUILayout.BeginHorizontal();
            GUILayout.Label("", GUILayout.Width(44f));
            GUILayout.Label("Z", GUILayout.Width(18f));
            GUI.SetNextControlName(FieldZ);
            _inZ = GUILayout.TextField(_inZ ?? "0", 24, GUILayout.Width(90f));
            GUILayout.Label(DSPBlueprintOffset.L10n.T("格（高度）", "grid (height)"), GUILayout.Width(90f));
            GUILayout.EndHorizontal();

            // 行 3：缩放 X/Y（倍率，1=不变）
            GUILayout.BeginHorizontal();
            GUILayout.Label(DSPBlueprintOffset.L10n.T("缩放", "Scale"), GUILayout.Width(44f));
            GUILayout.Label("X", GUILayout.Width(18f));
            GUI.SetNextControlName(FieldSX);
            _lsx = GUILayout.TextField(_lsx ?? "1.0", 20, GUILayout.Width(90f));
            GUILayout.Label("Y", GUILayout.Width(18f));
            GUI.SetNextControlName(FieldSY);
            _lsy = GUILayout.TextField(_lsy ?? "1.0", 20, GUILayout.Width(90f));
            GUILayout.Label(DSPBlueprintOffset.L10n.T("倍率", "ratio"), GUILayout.Width(34f));
            GUILayout.EndHorizontal();

            // 行 4：缩放 Z（高度倍率）
            GUILayout.BeginHorizontal();
            GUILayout.Label("", GUILayout.Width(44f));
            GUILayout.Label("Z", GUILayout.Width(18f));
            GUI.SetNextControlName(FieldSZ);
            _lsz = GUILayout.TextField(_lsz ?? "1.0", 20, GUILayout.Width(90f));
            GUILayout.Label(DSPBlueprintOffset.L10n.T("倍率（高度）", "ratio (height)"), GUILayout.Width(90f));
            GUILayout.EndHorizontal();

            // 行 5：旋转（度，正=逆时针）
            GUILayout.BeginHorizontal();
            GUILayout.Label(DSPBlueprintOffset.L10n.T("旋转", "Rot"), GUILayout.Width(44f));
            GUI.SetNextControlName(FieldRot);
            _lrot = GUILayout.TextField(_lrot ?? "0", 20, GUILayout.Width(90f));
            GUILayout.Label(DSPBlueprintOffset.L10n.T("度（正=逆时针）", "deg (+ = CCW)"), GUILayout.Width(130f));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label(DSPBlueprintOffset.L10n.T("X 基准", "X anchor"), GUILayout.Width(66f));
            _lxAnchor = GUILayout.SelectionGrid(_lxAnchor, new string[] {
                DSPBlueprintOffset.L10n.T("最左", "Left"),
                DSPBlueprintOffset.L10n.T("中心", "Center"),
                DSPBlueprintOffset.L10n.T("最右", "Right")
            }, 3, Array.Empty<GUILayoutOption>());
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(DSPBlueprintOffset.L10n.T("Y/旋基准", "Y/rot"), GUILayout.Width(66f));
            _lyAnchor = GUILayout.SelectionGrid(_lyAnchor, new string[] {
                DSPBlueprintOffset.L10n.T("中心", "Center"),
                DSPBlueprintOffset.L10n.T("左中", "Left"),
                DSPBlueprintOffset.L10n.T("右中", "Right"),
                DSPBlueprintOffset.L10n.T("原点", "Origin")
            }, 4, Array.Empty<GUILayoutOption>());
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(DSPBlueprintOffset.L10n.T("方向·朝向", "Dir·face"), GUILayout.Width(66f));
            _lrotCombo = GUILayout.SelectionGrid(_lrotCombo, new string[] {
                DSPBlueprintOffset.L10n.T("逆·同", "CCW same"),
                DSPBlueprintOffset.L10n.T("逆·反", "CCW opp"),
                DSPBlueprintOffset.L10n.T("顺·同", "CW same"),
                DSPBlueprintOffset.L10n.T("顺·反", "CW opp")
            }, 4, Array.Empty<GUILayoutOption>());
            GUILayout.EndHorizontal();

            GUILayout.Label(DSPBlueprintOffset.L10n.T(
                "回车 / 点下方按钮 = 输出变换后的蓝图并进入粘贴模式",
                "Enter / button = apply transform and enter paste mode"));

            if (_status.Length > 0)
            {
                GUILayout.Label(_status);
            }

            GUILayout.BeginHorizontal();
            Color oldBg = GUI.backgroundColor;
            GUI.backgroundColor = BlueprintOffsetPlugin.ApplyGreen;
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("输出蓝图", "Use blueprint now"), GUILayout.Height(30f)))
            {
                Confirm();
            }
            GUI.backgroundColor = new Color(0.4f, 0.4f, 0.45f);
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("清 零", "Reset"), GUILayout.Width(56f), GUILayout.Height(30f)))
            {
                _inX = "0"; _inY = "0"; _inZ = "0";
                _lsx = "1.0"; _lsy = "1.0"; _lsz = "1.0"; _lrot = "0";
            }
            GUI.backgroundColor = new Color(0.75f, 0.34f, 0.34f);          // 深红（亮红×0.75）＝关闭
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("关 闭", "Close"), GUILayout.Width(56f), GUILayout.Height(30f)))
            {
                CloseWindow(false);
                Tip(DSPBlueprintOffset.L10n.T("偏移对话框已关闭，可重新框选", "Offset dialog closed — frame-select again anytime"));
            }
            GUI.backgroundColor = oldBg;
            GUILayout.EndHorizontal();

            GUILayout.Label(DSPBlueprintOffset.L10n.T(
                "Esc=取消（不偏移不粘贴）",
                "Esc = cancel (no offset, no paste)"));
            GUILayout.Space(2f);
            GUI.DragWindow();

            Event e = Event.current;
            if (e == null) { return; }
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                e.Use();
                CloseWindow(false);
                return;
            }
            if ((e.type == EventType.Used || e.type == EventType.KeyDown) &&
                (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
            {
                string fc = GUI.GetNameOfFocusedControl();
                if (fc == FieldX || fc == FieldY || fc == FieldZ ||
                    fc == FieldSX || fc == FieldSY || fc == FieldSZ || fc == FieldRot)
                {
                    Confirm();
                }
            }
        }

        #region 偏移窗口 UGUI 渲染层（UI/Mode=UGUI 时启用；异常自动回退 IMGUI）

        // 架构见 docs\DSP-IMGUI-to-UGUI-经验.md + GiantMinerPlacer 筛选窗口同款套路：
        // 逻辑（_inX.._lrot/_lxAnchor/_lyAnchor/_lrotCombo/Confirm）不动，IMGUI 每帧读字段
        // 改为 UGUI 事件写回（onValueChanged 直接赋值，语义等价——Confirm 仍读同一批字段）。
        private static RectTransform _ugRoot;              // 窗口根（340×540，canvas 中心锚点；开=SetOn）
        private static Text _ugCountText;                  // 顶部说明行（已选建筑 N 个）
        private static Text _ugStatusText;                 // 状态行（_status 镜像）
        private static InputField[] _ugFields;             // 0..6 = X/Y/Z/SX/SY/SZ/Rot
        private static List<Toggle> _ugSegX;               // X 基准 3 选（互斥）
        private static List<Toggle> _ugSegY;               // Y/旋基准 4 选（互斥）
        private static List<Toggle> _ugSegR;               // 方向·朝向 4 选（互斥）
        private static Rect _ugScreenRect;                 // UGUI 根的屏幕矩形（y 向上，ApplyInputBlock 用）
        private static readonly Vector3[] _ugCorners = new Vector3[4];
        private static bool _ugBuilt;
        private static bool _ugSyncPending;                // 只在开窗/清零时把字段值写进 InputField（防每帧覆盖用户输入）

        // 行内布局常量（沿用 IMGUI 版 DrawWindow 的列位置，y 向下）
        private const float UgLabelX = 8f, UgLabelW = 44f, UgKeyW = 16f, UgFieldW = 80f, UgRowH = 22f;

        /// <summary>构建一次窗口层级（340×540，屏幕居中，标题栏可拖动）。</summary>
        private static void EnsureUguiOffset()
        {
            if (_ugBuilt) return;
            RectTransform canvas = UguiHost.EnsureCanvas();
            if (canvas == null) return;
            Font f = UguiHost.Font;
            Color bgCol = new Color(0.13f, 0.13f, 0.14f, 0.96f);
            Sprite pill = UguiKit.SpriteFrom(UguiKit.GenRounded(32, 32, 8f, Color.white, Color.clear, 0f), new Vector4(8f, 8f, 8f, 8f));

            // 根：340×540，屏幕居中（锚点中心）
            _ugRoot = UguiKit.NewRect(canvas, "BQ_OffsetWin", 0f, 0f, 340f, 540f);
            _ugRoot.anchorMin = new Vector2(0.5f, 0.5f);
            _ugRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _ugRoot.pivot = new Vector2(0.5f, 0.5f);
            UguiHost.ApplyWindowScale(_ugRoot);   // 全局界面缩放（UI/界面缩放，默认 0.9）
            UguiKit.NewImage(_ugRoot, "bg", 0f, 0f, 340f, 540f, pill, bgCol, Image.Type.Sliced, true);

            // 标题栏（拖动手柄）+ 标题文字
            RectTransform title = UguiKit.NewRect(_ugRoot, "title", 0f, 0f, 340f, 28f);
            Image titleBg = title.gameObject.AddComponent<Image>();
            titleBg.color = new Color(0f, 0f, 0f, 0f);
            titleBg.raycastTarget = true;                 // 拖动手柄必须可点
            UguiKit.MakeDraggable(title, _ugRoot);
            UguiKit.NewText(title, "t", 8f, 0f, 324f, 28f, 15, Color.white, TextAnchor.MiddleLeft, true, f)
                .text = DSPBlueprintOffset.L10n.T("蓝图偏移输出 (Alt+V)", "Blueprint Offset & Use (Alt+V)");

            // 顶部说明行（已选建筑数，每帧 SetText 去抖）
            _ugCountText = UguiKit.NewText(_ugRoot, "count", UgLabelX, 32f, 324f, 20f, 13,
                new Color(0.9f, 0.9f, 0.9f), TextAnchor.MiddleLeft, false, f, true);

            // 5 行文本输入：X/Y/Z 平移、SX/SY/SZ 缩放、Rot 旋转（行/列与 IMGUI 版一致）
            BuildInputRows(f);
            _ugSegX = new List<Toggle>(3);
            _ugSegY = new List<Toggle>(4);
            _ugSegR = new List<Toggle>(4);
            BuildSegRows(f);

            // 中部说明 + 状态行
            UguiKit.NewText(_ugRoot, "hint", UgLabelX, 284f, 324f, 18f, 13, new Color(0.8f, 0.8f, 0.8f),
                TextAnchor.MiddleLeft, false, f, true).text = DSPBlueprintOffset.L10n.T(
                "回车 / 点下方按钮 = 输出变换后的蓝图并进入粘贴模式",
                "Enter / button = apply transform and enter paste mode");
            _ugStatusText = UguiKit.NewText(_ugRoot, "status", UgLabelX, 308f, 324f, 36f, 13,
                new Color(1f, 0.85f, 0.4f), TextAnchor.MiddleLeft, false, f, true);

            // 按钮行：输出蓝图（绿）/ 清零 / 关闭（深红）—— 高度 26/字号 13-14（主窗口规格）
            UguiKit.NewPill(_ugRoot, "okBtn", 8f, 480f, 150f, 26f,
                DSPBlueprintOffset.L10n.T("输出蓝图", "Use blueprint now"), 14, pill,
                BlueprintOffsetPlugin.ApplyGreen, f, Confirm);
            UguiKit.NewPill(_ugRoot, "resetBtn", 168f, 480f, 56f, 26f,
                DSPBlueprintOffset.L10n.T("清 零", "Reset"), 13, pill, new Color(0.4f, 0.4f, 0.45f, 1f), f, UguiReset);
            UguiKit.NewPill(_ugRoot, "closeBtn", 234f, 480f, 98f, 26f,
                DSPBlueprintOffset.L10n.T("关 闭", "Close"), 13, pill, new Color(0.75f, 0.34f, 0.34f, 1f), f, () =>
                {
                    CloseWindow(false);
                    Tip(DSPBlueprintOffset.L10n.T("偏移对话框已关闭，可重新框选", "Offset dialog closed — frame-select again anytime"));
                });

            // 尾部提示行
            UguiKit.NewText(_ugRoot, "tail", UgLabelX, 516f, 324f, 18f, 12, new Color(0.7f, 0.7f, 0.7f),
                TextAnchor.MiddleLeft, false, f).text = DSPBlueprintOffset.L10n.T(
                "Esc=取消（不偏移不粘贴）", "Esc = cancel (no offset, no paste)");

            _ugBuilt = true;
            _ugSyncPending = true;
        }

        /// <summary>5 行输入（与 IMGUI 版 DrawWindow 行 1~5 逐行对应）。返回该 InputField。</summary>
        private static InputField NewInputField(Transform parent, string name, float y, string rowLabel,
            string keyLabel, float fieldX, string unitLabel, Action<string> onWrite, Font font)
        {
            if (rowLabel != null)
                UguiKit.NewText(parent, name + "_lb", UgLabelX, y, UgLabelW, UgRowH, 14,
                    Color.white, TextAnchor.MiddleLeft, false, font).text = rowLabel;
            if (keyLabel != null)
                UguiKit.NewText(parent, name + "_key", fieldX - UgKeyW, y, UgKeyW, UgRowH, 14,
                    Color.white, TextAnchor.MiddleLeft, false, font).text = keyLabel;
            InputField inp = NewInputFieldCore(parent, name, fieldX, y, UgFieldW, UgRowH, font, onWrite);
            if (unitLabel != null)
                UguiKit.NewText(parent, name + "_unit", fieldX + UgFieldW + 4f, y, 110f, UgRowH, 14,
                    new Color(0.85f, 0.85f, 0.85f), TextAnchor.MiddleLeft, false, font).text = unitLabel;
            return inp;
        }

        /// <summary>InputField 工厂：RectTransform + Image 背景 + InputField + Text 子物体。Text 永不 raycast。</summary>
        private static InputField NewInputFieldCore(Transform parent, string name, float x, float y,
            float w, float h, Font font, Action<string> onWrite)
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
            if (onWrite != null) inp.onValueChanged.AddListener(s => onWrite(s));
            inp.onSubmit.AddListener(s => { if (_windowOpen) Confirm(); });   // 回车 = 输出蓝图
            UguiKit.AttachFocusGlow(inp);                 // 聚焦高亮（点击输入框明显变色）
            return inp;
        }

        /// <summary>按 IMGUI 版行序构建 7 个输入框（行 1: X/Y 平移；行 2: Z；行 3: SX/SY；行 4: SZ；行 5: Rot）。</summary>
        private static void BuildInputRows(Font f)
        {
            float xKey = UgLabelX + UgLabelW;                     // "X"/"Y"/"Z" 列
            float xF1 = xKey + UgKeyW;                            // 第一个输入框
            float xF2 = xF1 + UgFieldW + UgKeyW;                  // 第二个输入框（同 IMGUI 90 宽列距）
            float xUnit = xF2 + UgFieldW + 4f;
            _ugFields = new InputField[7];
            _ugFields[0] = NewInputField(_ugRoot, "fX", 62f, DSPBlueprintOffset.L10n.T("平移", "Move"),
                "X", xF1, DSPBlueprintOffset.L10n.T("格", "grid"), s => _inX = s, f);
            // 行 1 的 Y：与 X 同行不同列（工厂只画 key+输入+单位，标签传 null）
            _ugFields[1] = NewInputField(_ugRoot, "fY", 62f, null, "Y", xF2,
                DSPBlueprintOffset.L10n.T("格", "grid"), s => _inY = s, f);
            _ugFields[2] = NewInputField(_ugRoot, "fZ", 88f, null, "Z", xF1,
                DSPBlueprintOffset.L10n.T("格（高度）", "grid (height)"), s => _inZ = s, f);
            _ugFields[3] = NewInputField(_ugRoot, "fSX", 114f, DSPBlueprintOffset.L10n.T("缩放", "Scale"),
                "X", xF1, DSPBlueprintOffset.L10n.T("倍率", "ratio"), s => _lsx = s, f);
            _ugFields[4] = NewInputField(_ugRoot, "fSY", 114f, null, "Y", xF2,
                DSPBlueprintOffset.L10n.T("倍率", "ratio"), s => _lsy = s, f);
            _ugFields[5] = NewInputField(_ugRoot, "fSZ", 140f, null, "Z", xF1,
                DSPBlueprintOffset.L10n.T("倍率（高度）", "ratio (height)"), s => _lsz = s, f);
            _ugFields[6] = NewInputField(_ugRoot, "fRot", 166f, DSPBlueprintOffset.L10n.T("旋转", "Rot"),
                null, xF1, DSPBlueprintOffset.L10n.T("度（正=逆时针）", "deg (+ = CCW)"), s => _lrot = s, f);
        }

        /// <summary>三行互斥选择组（X 基准 / Y 旋基准 / 方向朝向）。</summary>
        private static void BuildSegRows(Font f)
        {
            NewSeg(_ugRoot, "segX", 196f, DSPBlueprintOffset.L10n.T("X 基准", "X anchor"),
                new string[] { DSPBlueprintOffset.L10n.T("最左", "Left"), DSPBlueprintOffset.L10n.T("中心", "Center"), DSPBlueprintOffset.L10n.T("最右", "Right") },
                f, () => _lxAnchor, v => _lxAnchor = v, _ugSegX);
            NewSeg(_ugRoot, "segY", 224f, DSPBlueprintOffset.L10n.T("Y/旋基准", "Y/rot"),
                new string[] { DSPBlueprintOffset.L10n.T("中心", "Center"), DSPBlueprintOffset.L10n.T("左中", "Left"), DSPBlueprintOffset.L10n.T("右中", "Right"), DSPBlueprintOffset.L10n.T("原点", "Origin") },
                f, () => _lyAnchor, v => _lyAnchor = v, _ugSegY);
            NewSeg(_ugRoot, "segR", 252f, DSPBlueprintOffset.L10n.T("方向·朝向", "Dir·face"),
                new string[] { DSPBlueprintOffset.L10n.T("逆·同", "CCW same"), DSPBlueprintOffset.L10n.T("逆·反", "CCW opp"), DSPBlueprintOffset.L10n.T("顺·同", "CW same"), DSPBlueprintOffset.L10n.T("顺·反", "CW opp") },
                f, () => _lrotCombo, v => _lrotCombo = v, _ugSegR);
        }

        /// <summary>一行互斥 Toggle 组：选中写状态，同步用 SetIsOnWithoutNotify（不触发 onChanged）。</summary>
        private static void NewSeg(Transform parent, string name, float y, string label,
            string[] options, Font font, Func<int> get, Action<int> set, List<Toggle> bag)
        {
            UguiKit.NewText(parent, name + "_lb", UgLabelX, y, 66f, 24f, 14, Color.white,
                TextAnchor.MiddleLeft, false, font).text = label;
            float bx = UgLabelX + 66f;
            float cw = (340f - 8f - bx) / options.Length;
            for (int i = 0; i < options.Length; i++)
            {
                int idx = i;   // 闭包捕获
                Toggle tg = UguiKit.NewToggle(parent, name + "_" + i, bx + i * cw, y, 16f,
                    options[i], (int)cw - 22f, 13, new Color(0.9f, 0.9f, 0.9f), font, get() == idx, v =>
                    {
                        if (v) set(idx);
                        SyncSeg(bag, get());
                    });
                bag.Add(tg);
            }
        }

        /// <summary>把一组的勾选标记刷成当前状态值（不触发 onChanged）。</summary>
        private static void SyncSeg(List<Toggle> bag, int value)
        {
            for (int i = 0; i < bag.Count; i++)
            {
                if (bag[i] != null) bag[i].SetIsOnWithoutNotify(i == value);
            }
        }

        /// <summary>「清零」：7 字段复位（与 IMGUI 版按钮同款），再让 UGUI 同步一轮初始值。</summary>
        private static void UguiReset()
        {
            _inX = "0"; _inY = "0"; _inZ = "0";
            _lsx = "1.0"; _lsy = "1.0"; _lsz = "1.0"; _lrot = "0";
            _ugSyncPending = true;
        }

        /// <summary>把当前字段值写进 InputField / Toggle（开窗与清零后调用一次；赋值会原样触发 onValueChanged 写回，值相同无副作用）。</summary>
        private static void SyncUguiFieldValues()
        {
            if (_ugFields == null) return;
            string[] vals = new string[] { _inX, _inY, _inZ, _lsx, _lsy, _lsz, _lrot };
            for (int i = 0; i < 7 && i < _ugFields.Length; i++)
            {
                if (_ugFields[i] != null) _ugFields[i].text = vals[i] ?? "0";
            }
            SyncSeg(_ugSegX, _lxAnchor);
            SyncSeg(_ugSegY, _lyAnchor);
            SyncSeg(_ugSegR, _lrotCombo);
        }

        /// <summary>UGUI 每帧同步（BlueprintOffsetPlugin.Update → UguiHost.Tick 之后调用；Esc 也在这里兜底）。</summary>
        internal static void UguiTickOffset()
        {
            if (!UguiHost.UseUgui(UguiHost.FQuickOffset) || !_windowOpen)
            {
                UguiKit.SetOn(_ugRoot, false);
                return;
            }
            try
            {
                if (UguiHost.EnsureCanvas() == null) return;
                EnsureUguiOffset();
                if (_ugRoot == null) return;
                UguiKit.SetOn(_ugRoot, true);

                // 屏幕矩形缓存（ApplyInputBlock 用）：GetWorldCorners → min/max，
                // 缩放恒 1 时 canvas 单位 = 屏幕像素（y 向上），存 y 向上的 Rect。
                _ugRoot.GetWorldCorners(_ugCorners);
                _ugScreenRect = Rect.MinMaxRect(_ugCorners[0].x, _ugCorners[0].y, _ugCorners[2].x, _ugCorners[2].y);

                // 开窗/清零时才把字段值写进控件（key 防每帧覆盖用户正在输入的内容）
                if (_ugSyncPending)
                {
                    _ugSyncPending = false;
                    SyncUguiFieldValues();
                }

                // 顶部说明行（已选建筑 N 个，SetText 去抖）
                int count = 0;
                BuildTool_BlueprintCopy tool = CopyTool();
                if (tool != null && tool.blueprint != null && tool.blueprint.buildings != null)
                {
                    count = tool.blueprint.buildings.Length;
                }
                UguiKit.SetText(_ugCountText, DSPBlueprintOffset.L10n.T(
                    "已选建筑：" + count + " 个 —— 输出顺序：先缩放/旋转（绕基准点），再按 X/Y/Z 平移",
                    "Selected buildings: " + count + " — order: scale/rotate around anchor first, then offset by X/Y/Z"));

                // 状态行（_status 镜像，SetText 去抖）
                UguiKit.SetText(_ugStatusText, _status);

                // ★ Esc 关闭（UGUI 模式 OnGUI 不跑，Tick 里那套 Esc 处理照样执行，这里是双保险；
                //   谁先执行谁关窗，另一方看到 _windowOpen=false 直接跳过，不会重复弹 Tip）
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    CloseWindow(false);
                    Tip(DSPBlueprintOffset.L10n.T("偏移对话框已关闭（Esc），可重新框选", "Offset dialog closed (Esc) — frame-select again anytime"));
                }
            }
            catch (Exception ex)
            {
                // 全身兜底：销毁 UGUI 根 + 清空构建标志，自然落回 IMGUI（UI/Mode 仍为 UGUI，
                // 但该功能被 UguiHost 标记回退，OnGUIWindow 恢复画 IMGUI 窗口）
                UguiHost.FallBack(UguiHost.FQuickOffset, "快速偏移窗口", ex);
                if (_ugRoot != null) { UnityEngine.Object.Destroy(_ugRoot.gameObject); _ugRoot = null; }
                _ugBuilt = false;
                _ugFields = null;
                _ugCountText = null;
                _ugStatusText = null;
                _ugSegX = null;
                _ugSegY = null;
                _ugSegR = null;
            }
        }

        #endregion

        // ---------------- 确认：偏移 + UseToPasteNow ----------------

        private static void Confirm()
        {
            BuildTool_BlueprintCopy tool = CopyTool();
            if (tool == null)
            {
                Tip(DSPBlueprintOffset.L10n.T("已不在蓝图框选模式", "Not in blueprint select mode"));
                CloseWindow(false);
                return;
            }

            // 刷新框选（public 方法，与 UseToPasteNow 内部第一步一致）
            try { tool.RefreshBlueprintData(); } catch { }

            BlueprintData bp = null;
            try { bp = tool.blueprint; } catch { }
            if (bp == null || bp.buildings == null || bp.buildings.Length == 0)
            {
                Tip(DSPBlueprintOffset.L10n.T("框选为空：请先框选建筑再偏移输出", "Empty selection: frame-select buildings first"));
                return;
            }

            // 统一输出：先做线性变换（缩放/旋转，默认 1/0 = 不变换），再按 X/Y/Z 平移（格）。
            float ox;
            if (!TryParseCell(_inX, out ox)) { Tip(BadNum("X", _inX)); return; }
            float oy;
            if (!TryParseCell(_inY, out oy)) { Tip(BadNum("Y", _inY)); return; }
            float oz;
            if (!TryParseCell(_inZ, out oz)) { Tip(BadNum("Z", _inZ)); return; }

            float sx;
            if (!TryParseScale(_lsx, 1f, out sx)) { Tip(BadNum("缩放 X", _lsx)); return; }
            float sy;
            if (!TryParseScale(_lsy, 1f, out sy)) { Tip(BadNum("缩放 Y", _lsy)); return; }
            float sz;
            if (!TryParseScale(_lsz, 1f, out sz)) { Tip(BadNum("缩放 Z", _lsz)); return; }
            float rot;
            if (!TryParseScale(_lrot, 0f, out rot)) { Tip(BadNum("旋转角度", _lrot)); return; }

            if (sx == 0f || sy == 0f || sz == 0f)
            {
                Tip(DSPBlueprintOffset.L10n.T("缩放比例不能为 0", "Scale cannot be 0"));
                return;
            }

            bool hasLinear = !(sx == 1f && sy == 1f && sz == 1f && Mathf.Abs(rot) < 0.0001f);
            bool hasOffset = (ox != 0f || oy != 0f || oz != 0f);

            // ★ 变换必须写在【克隆副本】上：原版 UseToPasteNow 第一步会 RefreshBlueprintData()
            //   重新生成 tool.blueprint，直接改 tool.blueprint 会被覆盖（2.23.17 首版无偏移的原因）。
            BlueprintData outBp;
            try { outBp = bp.Clone(); }
            catch (Exception ex)
            {
                Tip(DSPBlueprintOffset.L10n.T("蓝图克隆失败：", "Could not clone blueprint: ") + ex.Message);
                return;
            }

            if (hasLinear)
            {
                string ltErr = BlueprintOffsetPlugin.LinearTransformBlueprint(
                    outBp, sx, sy, sz, rot,
                    _lxAnchor, _lyAnchor, _lrotCombo / 2, _lrotCombo % 2,
                    out outBp);
                if (ltErr != null)
                {
                    Tip(ltErr);
                    return;
                }
            }

            if (hasOffset)
            {
                string offErr = OffsetBlueprint(outBp, ox, oy, oz);
                if (offErr != null)
                {
                    Tip(offErr);
                    return;
                }
            }

            string actionName;
            if (hasLinear && hasOffset)
            {
                actionName = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("缩放/旋转 ({0:F2}, {1:F2}, {2:F2})×{3:F2}° + 平移 ({4:F4}, {5:F4}, {6:F4})",
                        "scale/rot ({0:F2}, {1:F2}, {2:F2}) ×{3:F2}° + move ({4:F4}, {5:F4}, {6:F4})"),
                    sx, sy, sz, rot, ox, oy, oz);
            }
            else if (hasLinear)
            {
                actionName = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("线性变换 (缩放 {0:F4}, {1:F4}, {2:F4}；旋转 {3:F4}°)", "linear (scale {0:F4}, {1:F4}, {2:F4}; rot {3:F4}°)"),
                    sx, sy, sz, rot);
            }
            else if (hasOffset)
            {
                actionName = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("偏移 ({0:F4}, {1:F4}, {2:F4})", "offset ({0:F4}, {1:F4}, {2:F4})"),
                    ox, oy, oz);
            }
            else
            {
                actionName = DSPBlueprintOffset.L10n.T("原样（未偏移未变换）", "as-is (no offset, no transform)");
            }

            // 原版 UseToPasteNow 同款交接（变换已写入副本）：
            //   blueprintClipboard = 副本 → OpenBlueprintPasteMode(副本, path, false) → openFromCopy = true
            Player p = GameMain.mainPlayer;
            PlayerController c = (p != null) ? p.controller : null;
            if (c == null || c.actionBuild == null)
            {
                Tip(DSPBlueprintOffset.L10n.T("玩家状态异常，无法进入粘贴模式", "Player state invalid — cannot enter paste mode"));
                return;
            }

            // 2.23.25 修复：OpenBlueprintPasteMode 内部有多个【无提示静默早退】分支——
            //   ① GameMain.history.blueprintLimit == 0（蓝图功能未解锁）；
            //   ② blueprintMode==1 且框选蓝图 hasErrorInserterData（分拣器连线有错，
            //      原版 UseToPasteNow 本来就会在此之前中止）；
            //   ③ 气态巨星（gasItems 非空且长度 > 0，无法建造；地表与太空照常放行）。
            // 原实现不做任何前置检查就写入 blueprintClipboard 并弹"粘贴模式已激活"，
            // 游戏实际没进粘贴模式，还留下 clipboard 残留副作用。现在命中任一条件
            // 就明确提示并放弃交接（原版 UseToPasteNow 的前置检查同款语义）。
            string blocked = null;
            try
            {
                if (GameMain.data != null && GameMain.data.history != null && GameMain.data.history.blueprintLimit == 0)
                {
                    blocked = DSPBlueprintOffset.L10n.T(
                        "蓝图功能尚未解锁，无法进入粘贴模式（原版同样无法使用）",
                        "Blueprint mode is not unlocked — paste mode unavailable (vanilla would abort too)");
                }
            }
            catch { }
            try
            {
                if (blocked == null && tool.hasErrorInserterData)
                {
                    blocked = DSPBlueprintOffset.L10n.T(
                        "框选蓝图含分拣器错误连线，已取消输出（原版【立即使用】同样会中止）",
                        "The selection has sorter wiring errors — output cancelled (vanilla Use-Now would abort too)");
                }
            }
            catch { }
            try
            {
                // 2.23.26 修复：上一版把原版条件抄反了。原版 OpenBlueprintPasteMode 只在
                // 【气态巨星】(gasItems 非空且长度 > 0，无法建造) 才静默早退；行星地表
                // (gasItems == null) 与太空 (localPlanet == null) 都照常进入粘贴模式。
                // 上一版把 gasItems==null 当拦截条件，导致地表按 Alt+V 全部被误拦。
                if (blocked == null && GameMain.localPlanet != null &&
                    GameMain.localPlanet.gasItems != null && GameMain.localPlanet.gasItems.Length > 0)
                {
                    blocked = DSPBlueprintOffset.L10n.T(
                        "气态巨星无法建造，不能进入粘贴模式",
                        "Gas giants cannot host buildings — paste mode unavailable");
                }
            }
            catch { }
            if (blocked != null) { Tip(blocked); return; }

            CloseWindow(true);
            try
            {
                c.actionBuild.blueprintClipboard = outBp;
                c.OpenBlueprintPasteMode(outBp, tool.blueprintPath, false);
                c.actionBuild.blueprintPasteTool.openFromCopy = true;
            }
            catch (Exception ex)
            {
                Tip(DSPBlueprintOffset.L10n.T("进入粘贴模式失败：", "Failed to enter paste mode: ") + ex.Message);
                BlueprintOffsetPlugin.LogToolbox("[BQ] 进入粘贴模式异常：" + ex);
                return;
            }

            Tip(string.Format(
                DSPBlueprintOffset.L10n.T("蓝图已{0}，粘贴模式已激活", "Blueprint {0} — paste mode active"),
                actionName));
            BlueprintOffsetPlugin.LogToolbox("[BQ] 蓝图快速输出：" + actionName + "，建筑 " + bp.buildings.Length + " 个，已进入粘贴模式");
        }

        /// <summary>把偏移写入蓝图（备份/回滚/Z 越界校验，与工具箱「坐标偏移」同口径）。返回 null=成功，否则为错误文本。</summary>
        private static string OffsetBlueprint(BlueprintData bp, float ox, float oy, float oz)
        {
            BlueprintBuilding[] buildings = bp.buildings;
            if (buildings == null || buildings.Length == 0)
            {
                return DSPBlueprintOffset.L10n.T("偏移异常：蓝图建筑列表为空", "Offset error: building list is empty");
            }

            float[] backup = new float[buildings.Length * 6];
            for (int i = 0; i < buildings.Length; i++)
            {
                BlueprintBuilding b = buildings[i];
                if (b == null) { continue; }
                backup[i * 6 + 0] = b.localOffset_x;
                backup[i * 6 + 1] = b.localOffset_y;
                backup[i * 6 + 2] = b.localOffset_z;
                backup[i * 6 + 3] = b.localOffset_x2;
                backup[i * 6 + 4] = b.localOffset_y2;
                backup[i * 6 + 5] = b.localOffset_z2;
            }

            try
            {
                for (int i = 0; i < buildings.Length; i++)
                {
                    BlueprintBuilding b = buildings[i];
                    if (b == null) { continue; }
                    b.localOffset_x = Round4(b.localOffset_x + ox);
                    b.localOffset_y = Round4(b.localOffset_y + oy);
                    b.localOffset_z = Round4(b.localOffset_z + oz);
                    b.localOffset_x2 = Round4(b.localOffset_x2 + ox);
                    b.localOffset_y2 = Round4(b.localOffset_y2 + oy);
                    b.localOffset_z2 = Round4(b.localOffset_z2 + oz);
                }

                bp.CheckBuildingData();

                for (int i = 0; i < buildings.Length; i++)
                {
                    if (buildings[i] == null) { continue; }
                    float z = buildings[i].localOffset_z;
                    float z2 = buildings[i].localOffset_z2;
                    if (z > MinOffsetZ && z < MaxOffsetZ && z2 > MinOffsetZ && z2 < MaxOffsetZ) { continue; }
                    Rollback(buildings, backup);
                    bp.CheckBuildingData();
                    return string.Format(
                        CultureInfo.InvariantCulture,
                        DSPBlueprintOffset.L10n.T(
                            "第 {0} 个建筑高度超出游戏接受范围（z={1:F4} / z2={2:F4}，需在 {3:F1}~{4:F1} 之间），已取消",
                            "Building {0} height exceeds game range (z={1:F4} / z2={2:F4}, must be {3:F1}~{4:F1}) — cancelled"),
                        i, z, z2, MinOffsetZ, MaxOffsetZ);
                }

                return null;
            }
            catch (Exception ex)
            {
                Rollback(buildings, backup);
                try { bp.CheckBuildingData(); } catch { }
                return DSPBlueprintOffset.L10n.T("偏移异常：", "Offset error: ") + ex.Message;
            }
        }

        private static void Rollback(BlueprintBuilding[] buildings, float[] backup)
        {
            for (int i = 0; i < buildings.Length; i++)
            {
                BlueprintBuilding b = buildings[i];
                if (b == null) { continue; }
                b.localOffset_x = backup[i * 6 + 0];
                b.localOffset_y = backup[i * 6 + 1];
                b.localOffset_z = backup[i * 6 + 2];
                b.localOffset_x2 = backup[i * 6 + 3];
                b.localOffset_y2 = backup[i * 6 + 4];
                b.localOffset_z2 = backup[i * 6 + 5];
            }
        }

        // ---------------- 解析 / 小工具 ----------------

        private static bool TryParseCell(string text, out float value)
        {
            value = 0f;
            string t = NumericParse.NormalizeInput(text ?? "");
            if (t.Length == 0) { value = 0f; return true; }   // 空 = 0（不偏移该轴）
            float v;
            if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
            {
                return false;
            }
            value = Mathf.Round(v * 10000f) / 10000f;         // 精确到小数点后 4 位
            return true;
        }

        /// <summary>解析倍率/角度：空 = 默认值（缩放 1、旋转 0），数字按 4 位小数取整。</summary>
        private static bool TryParseScale(string text, float emptyValue, out float value)
        {
            value = emptyValue;
            string t = NumericParse.NormalizeInput(text ?? "");
            if (t.Length == 0) { value = emptyValue; return true; }
            float v;
            if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
            {
                return false;
            }
            value = Mathf.Round(v * 10000f) / 10000f;
            return true;
        }

        private static float Round4(float v)
        {
            return Mathf.Round(v * 10000f) / 10000f;
        }

        private static string BadNum(string axis, string text)
        {
            return DSPBlueprintOffset.L10n.T(
                axis + " 轴数值无法识别：「" + (text ?? "") + "」，请输入数字（最多 4 位小数）",
                axis + " value not recognised: \"" + (text ?? "") + "\" — enter a number (up to 4 decimals)");
        }

        private static void CloseWindow(bool confirmed)
        {
            if (_windowOpen && !confirmed)
            {
                BlueprintOffsetPlugin.LogToolbox("[BQ] 偏移对话框已关闭（未应用的输入作废）");
            }
            _windowOpen = false;
            _inX = "0"; _inY = "0"; _inZ = "0";
            _status = "";
            UguiKit.SetOn(_ugRoot, false);   // 两种模式都隐藏 UGUI 根（IMGUI 模式下 _ugRoot 为 null，去抖直接跳过）
        }

        private static void OpenWindow()
        {
            // 4.2.72：_guiBroken 只有置 true、从无复位点 —— 一次 IMGUI 异常后 DrawWindow 永久早退
            // （234 行 `if (!_windowOpen || _guiBroken) return;`），按快捷键窗口再也不出现，
            // 玩家只能重启游戏。重开即重新尝试绘制：这里先自愈。
            _guiBroken = false;
            _windowOpen = true;
            _inX = "0"; _inY = "0"; _inZ = "0";
            _status = "";
            _pendingFocusX = true;   // 开窗后首帧聚焦平移 X（方便直接键入偏移）
            _ugSyncPending = true;   // UGUI 模式：开窗时把字段初始值写进 InputField（key 防每帧覆盖用户输入）
            if (!_winPlaced)
            {
                _winRect = new Rect(Screen.width * 0.5f - 170f, Screen.height * 0.5f, 340f, 540f);
                _winPlaced = true;
            }
            BlueprintOffsetPlugin.LogToolbox("[BQ] 蓝图偏移对话框已打开（快捷键=" + GetHotkeyText() + "）");
        }

        private static void Tip(string msg)
        {
            try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
        }
    }
}
