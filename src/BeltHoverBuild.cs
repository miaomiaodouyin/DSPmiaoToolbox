using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.EventSystems;   // 保留：注释引用 EventSystem 语义（v3.3.7 起不再主动抢焦点）
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 悬浮传送带快速生成（重制版）：手持传送带且鼠标悬停任意一格传送带时按 Alt+V，
    /// 弹出设置窗口；窗口只设置当前悬停传送带的 Z 轴（不动 XY 轴），
    /// 在悬停那格传送带的正上/下方生成一格同向传送带。
    ///
    /// 生成规则（重制要点）：
    ///   1. 生成【手持等级】的传送带——手持哪一级就生成哪一级（protoId 取
    ///      player.inhandItemId，即建造工具的手持物品 id），与悬停带的型号无关；
    ///   2. 完全免料——不检查、不消耗背包与物流清单里的任何物品：
    ///      直接 AddPrebuildDataWithComponents 后把 itemRequired 清零再 BuildFinally；
    ///   3. 高度口径 = 离地层：以悬停带正下方的有效地面/地基表面（QueryModifiedHeight）
    ///      为 0 层，输入 = 目标 Z 层数（绝对，不叠加悬停带自身高度）。
    ///      targetRadius = 地基面半径 + 输入 × 1.333333，刻意【不加 0.2 实体基准】——
    ///      原版「建造高度」提示的层数 = (半径 − realRadius) / 1.333333（不减 0.2），
    ///      加 0.2 会让建造高度恒偏 +0.15 层（实测 3.63 → 3.78 的根源）；
    ///      生成后建造高度显示 = 输入，精确对齐。窗口与提示也按同一口径显示。
    ///      高度严格按输入落位，不做任何贴地/地基钳制，仅保留半径 ≥ realRadius×20%
    ///      的退化保护。
    /// 需要手持传送带（建造工具激活）。原传送带定高功能（Alt+C）不受影响。
    /// </summary>
    internal static class BeltHoverBuild
    {
        private const int WindowId = 0x4252;               // IMGUI 窗口 id（0x4250 工具箱 / 0x4251 定高，避开）
        private const string FieldControl = "hoverbuild-field";  // Z 偏移输入框控件名（保持焦点用）

        /// <summary>传送带实体基准离地偏移（径向米）。与悬停坐标 GroundOffset、原版 altitude 公式里的 0.2 同源。</summary>
        internal const float BeltBaseMeters = 0.2f;

        private static bool _windowOpen;                   // 输入框是否打开
        private static bool _winPlaced;
        private static bool _guiBroken;
        private static Rect _winRect;                      // 输入框位置（首次打开时初始化）
        private static string _inputText = "0";            // 输入框内容（预填 0，回车 = 同高复制）
        private static int _hoverObjId;                    // 悬停的传送带实体 id（0 = 无效）
        private static int _inhandProtoId;                 // 手持传送带的物品 id（生成用）
        private static float _diagAt = -99f;               // 未触发诊断日志的节流时间
        private static float _geomWarnAt = -99f;           // 路径结点兜底日志的节流时间
        private static bool _logOnce;                      // 启动日志只打一次（带版本号，便于核对实际加载版本）

        /// <summary>本插件版本号（窗口与日志里显示，用来核对游戏实际加载的 DLL 版本）。</summary>
        internal static readonly string VersionText =
            typeof(BeltHoverBuild).Assembly.GetName().Version.ToString(3);

        /// <summary>悬浮带输入框是否打开（EscLogic 前置等处查询）。</summary>
        internal static bool WindowOpen { get { return _windowOpen; } }
        private static GUIStyle _labelWrap;                // 说明文字样式（自动换行；OnGUI 里懒创建）

        /// <summary>每帧检测悬浮传送带快捷键（默认 Alt+V，cfg 可改；由插件 Update 调用）。窗口打开时再按一次 = 关闭。</summary>
        internal static void Tick()
        {
            try
            {
                if (!_logOnce)
                {
                    _logOnce = true;
                    BlueprintOffsetPlugin.LogToolbox("[悬浮带] 快捷键监听已启动 v" + VersionText +
                        "（手持哪级生成哪级、免料；层数以悬停带脚下地面/地基为 0 层）");
                }

                bool combo = BuildFeatures.KeyDownWithMods(BuildFeatures.hbbMain, BuildFeatures.hbbMods);

                BuildTool_Path tool = BeltHeightInput.ActiveBeltTool();

                if (_windowOpen)
                {
                    // 窗口打开期间：快捷键再按一次 = 关闭；退出传送带建造 = 自动关闭
                    if (tool == null) { _windowOpen = false; return; }
                    if (combo) { _windowOpen = false; Tip(DSPBlueprintOffset.L10n.T("悬浮传送带输入框已关闭", "Hover belt input closed")); }
                    return;
                }

                if (!combo) { _diagAt = -99f; return; }
                if (BeltHeightInput.WindowOpen) { return; }             // 定高窗口开着：让位
                if (VFInput.inputing) { return; }                       // 正在打字：不触发

                // 组合键已按下：逐条件诊断（每次按键只记一条日志，便于远程排查）
                string reason;
                if (tool == null) { reason = "手里未选中传送带（需手持传送带）"; }
                else if (tool.castObjectId == 0) { reason = "鼠标未悬停在建筑上"; }
                else if (!tool.ObjectIsBelt(tool.castObjectId)) { reason = "鼠标悬停的不是传送带"; }
                else { reason = null; }

                if (reason != null)
                {
                    if (Time.unscaledTime >= _diagAt)
                    {
                        _diagAt = Time.unscaledTime + 3f;
                        BlueprintOffsetPlugin.LogToolbox("[悬浮带] 未触发：" + reason);
                    }
                    return;
                }

                PlanetFactory factory = tool.factory;
                if (factory == null || factory.planet == null || factory.cargoTraffic == null) { return; }

                // castObjectId 可能为负：游戏 BuildTool_Path 悬停到「已放置但未完工的预构建物」时写入的是
                // -objId（BuildTool_Path.cs 里 objType==None ? castAll[i].objId : -castAll[i].objId），
                // 而 ObjectIsBelt(负数) 会走 prebuildPool 并返回 true，于是上面两道门槛全部放行。
                // 直接拿它当 entityPool 下标会抛 IndexOutOfRange（并被下面的 catch 吞成“按键没反应”）。
                int hoverObjId = tool.castObjectId;
                if (hoverObjId <= 0 || hoverObjId >= factory.entityPool.Length)
                {
                    if (Time.unscaledTime >= _diagAt)
                    {
                        _diagAt = Time.unscaledTime + 3f;
                        BlueprintOffsetPlugin.LogToolbox("[悬浮带] 未触发：悬停对象是在建预构建物或实体池外 id=" + hoverObjId);
                    }
                    return;
                }
                if (factory.entityPool[hoverObjId].beltId <= 0)
                {
                    if (Time.unscaledTime >= _diagAt)
                    {
                        _diagAt = Time.unscaledTime + 3f;
                        BlueprintOffsetPlugin.LogToolbox("[悬浮带] 未触发：悬停对象无传送带数据");
                    }
                    return;
                }

                // 生成用的型号 = 手持传送带等级（player.inhandItemId 即建造工具的手持物品 id）；
                // 万一取不到（极端情况）退回悬停带型号，保证功能不中断
                int inhand = 0;
                try { inhand = tool.player != null ? tool.player.inhandItemId : 0; } catch { }
                if (inhand <= 0) { inhand = factory.entityPool[hoverObjId].protoId; }

                _hoverObjId = hoverObjId;
                _inhandProtoId = inhand;
                _inputText = "";                   // 开窗留空（聚焦后直接打数字；回车空 = 0 层同高复制）
                _ugSyncPending = true;             // UGUI：开窗内容写进 InputField（只此一次）
                _windowOpen = true;
                if (!_winPlaced)
                {
                    _winRect = new Rect(Screen.width * 0.5f - 132f, Screen.height * 0.42f, 264f, 232f);
                    _winPlaced = true;
                }
            }
            catch (Exception ex)
            {
                // 不允许影响游戏输入，但不能静默：限频记一条，否则功能“按键没反应”时无从排查
                if (Time.unscaledTime >= _diagAt)
                {
                    _diagAt = Time.unscaledTime + 3f;
                    BlueprintOffsetPlugin.LogToolbox("[悬浮带] 异常：" + ex.GetType().Name + " " + ex.Message);
                }
            }
        }

        /// <summary>输入屏蔽：窗口打开期间打字进输入框、鼠标停在窗口上不穿透（VFInput 后置里调用）。</summary>
        internal static void ApplyInputBlock()
        {
            if (!_windowOpen) { return; }
            try
            {
                // ★ UGUI 模式：_winRect 不再被 GUI.Window 更新，改用缓存的 UGUI 根屏幕矩形
                //   （照抄 BpQuickOffsetUse.ApplyInputBlock 的 _ugScreenRect 方案，y 向上）。
                if (UguiHost.UseUgui(UguiHost.FHoverBuild))
                {
                    Vector2 mpUp = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
                    if (_ugScreenRect.Contains(mpUp))
                    {
                        VFInput.inputing = true;
                        // ★ UGUI 模式绝不能 ResetInputAxes()：它会把当帧鼠标/键盘输入清零，
                        //   EventSystem 之后再处理点击时全收不到 → UGUI 按钮/输入框失灵。
                        //   只置 VFInput 标志让游戏侧让路即可（游戏读 VFInput，不读原始键）。
                        VFInput.onGUI = true;
                        VFInput.onGUIOperate = true;
                    }
                    return;
                }

                // ★ 红线整改（v3.3.7）：不再无条件 inputing=true。
                //   游戏在 inputing=true 期间停用官方组合键（含 Ctrl+C 复制 / Ctrl+V 粘贴）——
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

        /// <summary>输入框绘制（由 BlueprintOffsetPlugin.OnGUI 调用）。</summary>
        internal static void OnGUIWindow()
        {
            if (UguiHost.UseUgui(UguiHost.FHoverBuild)) { return; }   // UGUI 模式：渲染交给 UguiTickHoverBuild
            if (!_windowOpen || _guiBroken) { return; }
            try
            {
                _winRect = GUI.Window(WindowId, _winRect, DrawWindow,
                    DSPBlueprintOffset.L10n.T("悬浮传送带", "Hover Belt"));
            }
            catch (Exception ex)
            {
                _guiBroken = true;
                _windowOpen = false;
                BlueprintOffsetPlugin.LogToolbox("[悬浮带] 窗口绘制异常已停用：" + ex.Message);
            }
        }

        private static void DrawWindow(int id)
        {
            if (_labelWrap == null)
            {
                _labelWrap = new GUIStyle(GUI.skin.label);
                _labelWrap.fontSize = 12;
                _labelWrap.wordWrap = true;
                _labelWrap.normal.textColor = new Color(0.85f, 0.9f, 0.95f, 1f);
            }

            GUILayout.Label(DSPBlueprintOffset.L10n.T(
                "在鼠标所指传送带正上/下方生成一格同向悬浮带（只改 Z，不动 XY）。",
                "Creates one same-direction hover belt above/below the belt under your cursor (Z only, XY unchanged)."), _labelWrap);

            // 悬停带当前高度参考 + 版本号（核对游戏实际加载的 DLL 版本）
            GUILayout.Label(HoverInfoText() + "   v" + VersionText, _labelWrap);

            // 手持等级（生成的型号）
            GUILayout.Label(DSPBlueprintOffset.L10n.T("手持（生成此等级）：", "In hand (built tier): ") + InhandText(), _labelWrap);

            GUILayout.BeginHorizontal();
            GUILayout.Label(DSPBlueprintOffset.L10n.T("离地(层)", "Layers"), GUILayout.Width(70f));
            GUI.SetNextControlName(FieldControl);
            _inputText = GUILayout.TextField(_inputText ?? string.Empty, 24);
            GUILayout.EndHorizontal();

            // 输入框保持焦点（打字不丢焦点）
            if (Event.current != null && Event.current.type == EventType.Layout &&
                GUI.GetNameOfFocusedControl() != FieldControl)
            {
                GUI.FocusControl(FieldControl);
            }

            // Esc 关闭输入框（不取消当前传送带摆放：EscLogic 已被前置拦截）
            Event esc = Event.current;
            if (esc != null && esc.type == EventType.KeyDown && esc.keyCode == KeyCode.Escape)
            {
                esc.Use();
                _windowOpen = false;
                BlueprintOffsetPlugin.LogToolbox("[悬浮带] 输入框已关闭（Esc）");
            }

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("生成", "Build"), GUILayout.Height(26f)))
            {
                float value;
                if (TryParseValue(_inputText, out value))
                {
                    if (Build(_hoverObjId, _inhandProtoId, value)) { _windowOpen = false; }
                }
                else
                {
                    Tip(DSPBlueprintOffset.L10n.T(
                        "高度格式无法识别：「" + (_inputText ?? "") + "」，请重新输入",
                        "Unrecognised height: \"" + (_inputText ?? "") + "\", please re-enter"));
                }
            }
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("取消", "Cancel"), GUILayout.Height(26f)))
            {
                _windowOpen = false;
            }
            GUILayout.EndHorizontal();

            // 回车（主键盘/小键盘）= 生成。
            // 注意：输入框有焦点时会把 Return 的 KeyDown 消费掉（事件类型变为 Used），
            // 只查 KeyDown 永远等不到回车（定高输入框同款坑），所以 KeyDown 和 Used 都要查；
            // 且要求焦点在输入框上，避免窗口内点完按钮后误触
            Event enter = Event.current;
            if (enter != null && (enter.type == EventType.Used || enter.type == EventType.KeyDown) &&
                (enter.keyCode == KeyCode.Return || enter.keyCode == KeyCode.KeypadEnter) &&
                GUI.GetNameOfFocusedControl() == FieldControl)
            {
                enter.Use();
                float value;
                if (TryParseValue(_inputText, out value))
                {
                    if (Build(_hoverObjId, _inhandProtoId, value)) { _windowOpen = false; }
                }
                else
                {
                    Tip(DSPBlueprintOffset.L10n.T("高度格式无法识别：「" + (_inputText ?? "") + "」，请重新输入",
                        "Unrecognised height format: \"" + (_inputText ?? "") + "\" — please re-enter"));
                }
            }

            GUILayout.Label(HelpTextCached(), _labelWrap);
            GUI.DragWindow();
        }

        /// <summary>HelpText 按语言缓存（IMGUI 每帧 Layout+Repaint 各一次，原实现每次都拼接整段双语文案）。</summary>
        private static string _helpCached;
        private static bool _helpCachedZh;
        private static string HelpTextCached()
        {
            bool zh = DSPBlueprintOffset.L10n.IsChinese;
            if (_helpCached == null || _helpCachedZh != zh)
            {
                _helpCached = HelpText();
                _helpCachedZh = zh;
            }
            return _helpCached;
        }

        /// <summary>悬停带当前高度的展示文本（离地层为主、海平面 Z 括号参考；含地基平台）。</summary>
        private static string HoverInfoText()
        {
            try
            {
                PlanetFactory f = GameMain.localPlanet != null ? GameMain.localPlanet.factory : null;
                float r; Vector3 mid; float g; Vector3 p1; Vector3 p2;
                if (f != null && f.planet != null &&
                    GetHoverBeltGeometry(f, _hoverObjId, out r, out mid, out g, out p1, out p2))
                {
                    if (g > 0f)
                    {
                        return DSPBlueprintOffset.L10n.T("悬停带：离地 ", "Hovered: ") + F4(LayersAbove(r, g)) +
                            DSPBlueprintOffset.L10n.T(" 层", " layers above ground") +
                            DSPBlueprintOffset.L10n.T("（海平面 Z ", " (sea-level Z ") + F4(LayersAbove(r, f.planet.realRadius)) +
                            DSPBlueprintOffset.L10n.T("）", ")");
                    }
                    return DSPBlueprintOffset.L10n.T("悬停带：Z ", "Hovered: Z ") + F4(LayersAbove(r, f.planet.realRadius)) +
                        DSPBlueprintOffset.L10n.T(" 格（离地未知）", " grid (above-ground unknown)");
                }
            }
            catch
            {
                // 展示失败不影响功能
            }
            return DSPBlueprintOffset.L10n.T("悬停带：（数据不可用）", "Hovered belt: (data unavailable)");
        }

        /// <summary>手持传送带的展示文本（名称 + 物品 id），生成用的就是这一级。</summary>
        private static string InhandText()
        {
            try
            {
                ItemProto ip = LDB.items.Select(_inhandProtoId);
                if (ip != null) { return ip.name + "（id " + _inhandProtoId + "）"; }
            }
            catch
            {
                // 展示失败不影响功能
            }
            return "id " + _inhandProtoId;
        }

        private static string HelpText()
        {
            return DSPBlueprintOffset.L10n.T(
                "输入 = 目标 Z 层数，0 层 = 悬停带正下方的地基面/地面（与「建造高度」显示同口径）：" +
                "悬停贴地带输 3.63 → 建造高度 3.63；输 -0.5 → 地基面下方 0.5（可埋地隐藏走线）。" +
                "正负不限、不钳制。生成手持等级的传送带、完全免料。回车生成。",
                "Input = target Z layers, with 0 = the foundation/ground right under the hovered belt " +
                "(same convention as the vanilla \"build height\" display): hovering a ground belt and typing 3.63 " +
                "reads 3.63 in build height; -0.5 sits 0.5 below the foundation (hidden routing allowed). " +
                "Positive or negative, no clamping. Builds the belt tier in hand, completely free. Enter to build.");
        }

        /// <summary>
        /// 半径（米）→ 层数：(半径 − 基准半径) / 1.333333。
        /// 刻意【不减 0.2 实体基准】，与原版「建造高度」显示同口径
        /// （datum 传 realRadius = 海平面口径；传地面半径 = 离地口径）。
        /// </summary>
        private static float LayersAbove(float radius, float datum)
        {
            return (radius - datum) / BeltHeightInput.LayerMeters;
        }

        /// <summary>不变文化格式化到 4 位小数。</summary>
        private static string F4(float v)
        {
            return v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        /// <summary>解析输入（浮点，最多 4 位小数，可为负）。空串按 0 处理（与 UGUI 输入框行为一致）。其余失败返回 false。</summary>
        private static bool TryParseValue(string text, out float value)
        {
            value = 0f;
            string t = NumericParse.NormalizeInput(text ?? "");
            if (t.Length == 0) { t = "0"; }   // 空输入 = 0 层（IMGUI 路径不再报"格式无法识别：「」"）
            if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) { return false; }
            if (float.IsNaN(v) || float.IsInfinity(v)) { return false; }
            value = Mathf.Round(v * 10000f) / 10000f;
            return true;
        }

        /// <summary>
        /// 读取悬停传送带的几何信息：
        /// 起点结点以【实体位置 entity.pos】为绝对权威（悬停坐标同源、建造后不变）——
        /// path.pointPos 与实体位置不重合时（超长带/合并路径/索引越界读到缓冲区脏数据，
        /// 典型症状：锚定到地底固定深度），整段改用实体链推导：
        /// 终点 = path.belts 里以下一结点号为起点的带子的实体位置，找不到则用实体朝向估算。
        /// 输出：两端平均半径 beltRadius、中点方向 mid、有效地面半径 groundRadius
        /// （离地锚定的 0 层基准，含地基平台）、两端结点坐标 p1/p2。数据不可用返回 false。
        /// </summary>
        private static bool GetHoverBeltGeometry(PlanetFactory factory, int hoverObjId,
            out float beltRadius, out Vector3 mid, out float groundRadius, out Vector3 p1, out Vector3 p2)
        {
            beltRadius = 0f; mid = Vector3.zero; groundRadius = -1f; p1 = Vector3.zero; p2 = Vector3.zero;
            if (factory == null || factory.cargoTraffic == null || factory.planet == null) { return false; }
            if (hoverObjId <= 0 || hoverObjId >= factory.entityPool.Length) { return false; }
            EntityData hoverEnt = factory.entityPool[hoverObjId];
            int beltId = hoverEnt.beltId;
            if (beltId <= 0 || beltId >= factory.cargoTraffic.beltPool.Length) { return false; }
            BeltComponent belt = factory.cargoTraffic.beltPool[beltId];
            if (belt.id == 0 || belt.segPathId <= 0 || belt.segPathId >= factory.cargoTraffic.pathPool.Length) { return false; }
            CargoPath path = factory.cargoTraffic.pathPool[belt.segPathId];
            if (path == null || path.pointPos == null || path.pointRot == null) { return false; }

            int i0 = belt.segPivotOffset + belt.segIndex;
            int i1 = belt.segPivotOffset + belt.segIndex + belt.segLength;
            if (i0 < 0 || i1 < 0 || i1 >= path.pointPos.Length || i0 >= path.pointPos.Length) { return false; }

            // ★ 起点 = 实体位置（绝对权威）。路径结点必须与实体位置重合（<0.5m），
            //   否则视为脏数据（同一字节缓冲区其它段被解释成假坐标），整段走实体链兜底。
            Vector3 ep = hoverEnt.pos;
            float er = ep.magnitude;
            if (er < 0.001f) { return false; }
            p1 = path.pointPos[i0];
            p2 = path.pointPos[i1];
            bool beginOk = (p1 - ep).sqrMagnitude < 0.25f;
            bool endOk = (p2 - ep).sqrMagnitude >= 0.25f &&
                         p2.magnitude > er * 0.8f && p2.magnitude < er * 1.2f;
            if (!beginOk || !endOk)
            {
                if (Time.unscaledTime >= _geomWarnAt)
                {
                    _geomWarnAt = Time.unscaledTime + 5f;
                    BlueprintOffsetPlugin.LogToolbox("[悬浮带] 路径结点与实体位置不符（起点偏差 " +
                        F4(Mathf.Sqrt((p1 - ep).sqrMagnitude)) + "m），已改用实体链锚定（beltId=" + beltId + "）");
                }
                p1 = ep;
                Vector3 end = FindEndFromChain(factory, belt, path, i1);
                if (end.sqrMagnitude > 0.0001f) { p2 = end; }
                else
                {
                    // 兜底：实体朝向 × 跨度（segLength × 当地格宽）估算终点
                    float seg = 200;
                    PlanetAuxData aux = factory.planet.aux;
                    if (aux != null && aux.mainGrid != null && aux.mainGrid.segment > 0) { seg = aux.mainGrid.segment; }
                    float cell = 2f * Mathf.PI * factory.planet.realRadius / (seg * 5f);
                    p2 = ep + (hoverEnt.rot * Vector3.forward).normalized * Mathf.Max(1f, belt.segLength * cell);
                }
            }

            beltRadius = (p1.magnitude + p2.magnitude) * 0.5f;
            mid = (p1 + p2) * 0.5f;

            // 有效地面（含地基平台）：离地锚定的 0 层基准（QueryModifiedHeight 为原版贴地口径）
            PlanetData planet = factory.planet;
            if (planet.data != null)
            {
                float th = planet.data.QueryModifiedHeight(mid);
                if (th > planet.realRadius * 0.8f && th < planet.realRadius * 1.2f) { groundRadius = th; }
            }
            return true;
        }

        /// <summary>
        /// 沿 path.belts 找“以下一结点号 i1 为起点的带子”，其实体位置即本带的终点结点。
        /// 找不到（线尾/数据异常）返回 zero。
        /// </summary>
        private static Vector3 FindEndFromChain(PlanetFactory factory, BeltComponent belt, CargoPath path, int i1)
        {
            try
            {
                if (path.belts == null) { return Vector3.zero; }
                for (int i = 0; i < path.belts.Count; i++)
                {
                    int bid = path.belts[i];
                    if (bid <= 0 || bid >= factory.cargoTraffic.beltPool.Length) { continue; }
                    BeltComponent b2 = factory.cargoTraffic.beltPool[bid];
                    if (b2.id == 0 || b2.entityId <= 0 || b2.entityId >= factory.entityPool.Length) { continue; }
                    if (b2.segPivotOffset + b2.segIndex == i1)
                    {
                        return factory.entityPool[b2.entityId].pos;
                    }
                }
            }
            catch
            {
                // 兜底失败由调用方继续处理
            }
            return Vector3.zero;
        }

        /// <summary>
        /// 在悬停传送带处生成一格同向悬浮传送带（XY 不变，只改 Z）。
        /// 高度口径 = 离地绝对：输入 = 目标 Z 层数，0 层 = 悬停带正下方的地基面/地面；
        /// targetRadius = 地基面半径 + 输入 × 1.333333（不加 0.2 实体基准，与「建造高度」显示同口径）；
        /// 地面数据不可用时退回「悬停带半径 + 输入」的半径加法。
        /// 型号 = 手持传送带等级（protoId 由调用方传入）；
        /// 免料：itemRequired 清零后立即完工，不检查也不消耗任何库存。
        /// 返回是否成功生成。
        /// </summary>
        private static bool Build(int hoverObjId, int protoId, float value)
        {
            PlanetFactory factory = GameMain.localPlanet != null ? GameMain.localPlanet.factory : null;
            Player player = GameMain.mainPlayer;
            if (factory == null || factory.cargoTraffic == null || player == null || factory.planet == null)
            {
                Tip(DSPBlueprintOffset.L10n.T("悬浮传送带生成失败：未在星球表面",
                    "Hover belt failed: not on a planet surface"));
                return false;
            }
            if (protoId <= 0)
            {
                Tip(DSPBlueprintOffset.L10n.T("悬浮传送带生成失败：未识别到手持传送带",
                    "Hover belt failed: held belt not recognised"));
                return false;
            }

            float beltRadius; Vector3 mid; float groundRadius; Vector3 p1; Vector3 p2;
            if (!GetHoverBeltGeometry(factory, hoverObjId, out beltRadius, out mid, out groundRadius, out p1, out p2))
            {
                return false;
            }

            // ★ 离地绝对口径：输入 = 目标 Z 层数，0 层 = 悬停带正下方的地基面/地面
            //   （QueryModifiedHeight 平面，含地基平台）。targetRadius = 地基面半径 + 输入 × 1.333333。
            //   刻意【不加 0.2 实体基准】：原版「建造高度」显示的层数 = (半径 − realRadius)/1.333333
            //   （不减 0.2），若公式里加 0.2 会让该显示恒偏 +0.15 层（实测 3.63 → 3.78 的根源）。
            //   生成后「建造高度」显示 = 输入，精确对齐。
            //   地面数据不可用时退回「悬停带半径 + 输入」的半径加法。
            bool groundOk = groundRadius > 0f;
            float targetRadius = groundOk
                ? groundRadius + value * BeltHeightInput.LayerMeters
                : beltRadius + value * BeltHeightInput.LayerMeters;

            // 仅保留退化保护：半径不允许小于星球名义半径的 20%（防止离谱输入导致坐标塌缩）。
            float minRadius = Mathf.Max(1f, factory.planet.realRadius * 0.2f);
            if (targetRadius < minRadius) { targetRadius = minRadius; }

            // 生成结果的实际高度（与「建造高度」显示同口径），完工提示按这个报，杜绝「报的和建的不一样」
            float resultAbove = groundOk ? LayersAbove(targetRadius, groundRadius) : float.NaN;
            float resultSea = LayersAbove(targetRadius, factory.planet.realRadius);

            Vector3 l1 = p1.normalized * targetRadius;
            Vector3 l2 = p2.normalized * targetRadius;

            // 朝向：沿走线方向、以径向为上（两端各自计算，贴合同款姿态）
            Vector3 up1 = l1.normalized;
            Vector3 up2 = l2.normalized;
            Vector3 fwd = l2 - l1;
            float fmag = fwd.magnitude;
            if (fmag < 0.0001f)
            {
                // 两端重合的极端情况：退回悬停传送带自身的旋转
                PrebuildData empty = default;
                empty.protoId = (short)protoId;
                empty.pos = l1;
                empty.pos2 = l2 + up1 * 0.001f;
                empty.rot = factory.entityPool[hoverObjId].rot;
                empty.rot2 = factory.entityPool[hoverObjId].rot;
                return Commit(factory, player, empty, protoId, value, resultAbove, resultSea);
            }
            fwd = (fwd - up1 * Vector3.Dot(fwd, up1)).normalized;

            PrebuildData pd = default;
            pd.protoId = (short)protoId;
            pd.pos = l1;
            pd.pos2 = l2;
            pd.rot = Quaternion.LookRotation(fwd, up1);
            pd.rot2 = Quaternion.LookRotation(fwd, up2);
            return Commit(factory, player, pd, protoId, value, resultAbove, resultSea);
        }

        /// <summary>
        /// 免料提交：加入预构建 → itemRequired 清零（不检查、不消耗背包/物流清单）→ 立即完工。
        /// 返回是否成功生成。
        /// </summary>
        private static bool Commit(PlanetFactory factory, Player player, PrebuildData pd, int protoId,
            float inputValue, float resultAbove, float resultSea)
        {
            if (player == null)
            {
                Tip(DSPBlueprintOffset.L10n.T("悬浮传送带生成失败：找不到玩家",
                    "Hover belt failed: player not found"));
                return false;
            }

            int preId = factory.AddPrebuildDataWithComponents(pd);
            if (preId <= 0)
            {
                Tip(DSPBlueprintOffset.L10n.T("悬浮传送带生成失败：无法创建预构建",
                    "Hover belt failed: cannot create prebuild"));
                return false;
            }

            // 免料：把建造需求清零，BuildFinally 不再涉及任何库存（不检查、不消耗、不退料）
            factory.prebuildPool[preId].itemRequired = 0;

            try
            {
                factory.BuildFinally(player, preId, false, false);   // 立即完工（不整平地形：悬浮带不改动地面）
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolbox("[悬浮带] BuildFinally 异常：" + ex.Message);
                Tip(DSPBlueprintOffset.L10n.T("悬浮传送带生成失败：", "Hover belt failed: ") + ex.Message);
                return false;
            }

            // 完工提示：报实际建成的离地层数（主口径，脚下地基面为 0 层，与「建造高度」显示同值）
            if (float.IsNaN(resultAbove))
            {
                Tip(string.Format(CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("悬浮传送带已生成：Z {0:0.####} 格",
                        "Hover belt built: Z {0:0.####} grid"), resultSea));
                BlueprintOffsetPlugin.LogToolbox("[悬浮带] 已生成：Z " + F4(resultSea) + " 格（地面数据不可用，输入=" +
                    F4(inputValue) + "，手持等级 protoId=" + protoId + "，免料）");
            }
            else
            {
                Tip(string.Format(CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("悬浮传送带已生成：离地 {0:0.####} 层（海平面 Z {1:0.####}）",
                        "Hover belt built: {0:0.####} layers above ground (sea-level Z {1:0.####})"), resultAbove, resultSea));
                BlueprintOffsetPlugin.LogToolbox("[悬浮带] 已生成：离地 " + F4(resultAbove) + " 层（海平面 Z " + F4(resultSea) +
                    "，输入=" + F4(inputValue) + "，手持等级 protoId=" + protoId + "，免料）");
            }
            return true;
        }

        private static void Tip(string msg)
        {
            try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
        }

        #region 悬浮传送带输入框 UGUI 渲染层（UI/Mode=UGUI 时启用；异常自动回退 IMGUI）

        // 架构见 docs\DSP-IMGUI-to-UGUI-经验.md + BpQuickOffsetUse 偏移窗口同款套路：
        // 逻辑（_inputText/TryParseValue/Build）一行不动，InputField.onValueChanged 直接写回
        // _inputText，onSubmit 走与「生成」按钮相同的 UguiTryBuild（仅窗口开着时）。
        private static RectTransform _ugRoot;          // 窗口根（264×232，canvas 中心锚点；开=SetOn）
        private static Text _ugInfoText;               // 悬停带高度参考 + 版本号（SetText 去抖）
        private static Text _ugInhandText;             // 手持等级行（SetText 去抖）
        private static Text _ugHelpText;               // 底部说明（HelpTextCached，按语言缓存）
        private static InputField _ugInput;            // 离地层输入框
        private static Rect _ugScreenRect;             // UGUI 根屏幕矩形（y 向上，ApplyInputBlock 用）
        private static readonly Vector3[] _ugCorners = new Vector3[4];
        private static bool _ugBuilt;
        private static bool _ugSyncPending;            // 只在开窗时把 _inputText 写进控件（防每帧覆盖用户输入）
        private static float _ugTextNextAt;            // 动态文本 0.5s 节流（性能）：SetText 有去抖但上游字符串
                                                       // （HoverInfoText/InhandText/拼接）每帧照建、照丢，
                                                       // 开窗期间是持续 GC 源；节流后每 0.5s 才建一次

        /// <summary>构建一次窗口层级（264×232；初始位置与 IMGUI 版一致：水平居中、42% 屏高；标题栏可拖动）。</summary>
        private static void EnsureUguiHoverBuild()
        {
            if (_ugBuilt) return;
            RectTransform canvas = UguiHost.EnsureCanvas();
            if (canvas == null) return;
            Font f = UguiHost.Font;
            Color bgCol = new Color(0.13f, 0.13f, 0.14f, 0.96f);
            Color btnCol = BlueprintOffsetPlugin.ApplyGreen;   // 主操作=绿（主窗口同款）；取消=红（下行）
            Sprite pill = UguiKit.SpriteFrom(UguiKit.GenRounded(32, 32, 8f, Color.white, Color.clear, 0f), new Vector4(8f, 8f, 8f, 8f));
            Color fg = new Color(0.85f, 0.9f, 0.95f, 1f);            // IMGUI 版 _labelWrap 的文字色

            // 根：264×232，屏幕定位（canvas 中心锚点；ScreenToCanvas 把 IMGUI 左上坐标翻成 y 向上）
            _ugRoot = UguiKit.NewRect(canvas, "HB_HoverWin", 0f, 0f, 264f, 232f);
            _ugRoot.anchorMin = new Vector2(0.5f, 0.5f);
            _ugRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _ugRoot.pivot = new Vector2(0.5f, 0.5f);
            _ugRoot.anchoredPosition = UguiHost.ScreenToCanvas(Screen.width * 0.5f - 132f, Screen.height * 0.42f);
            UguiHost.ApplyWindowScale(_ugRoot);   // 全局界面缩放（UI/界面缩放，默认 0.9）
            UguiKit.NewImage(_ugRoot, "bg", 0f, 0f, 264f, 232f, pill, bgCol, Image.Type.Sliced, true);

            // 标题栏（拖动手柄）+ 标题文字（与 IMGUI GUI.Window 标题一致）
            RectTransform title = UguiKit.NewRect(_ugRoot, "title", 0f, 0f, 264f, 26f);
            Image titleBg = title.gameObject.AddComponent<Image>();
            titleBg.color = new Color(0f, 0f, 0f, 0f);
            titleBg.raycastTarget = true;                 // 拖动手柄必须可点
            UguiKit.MakeDraggable(title, _ugRoot);
            UguiKit.NewText(title, "t", 8f, 0f, 248f, 26f, 15, Color.white, TextAnchor.MiddleLeft, true, f)
                .text = DSPBlueprintOffset.L10n.T("悬浮传送带", "Hover Belt");

            // 功能说明（静态，自动换行；对应 IMGUI 版 _labelWrap 说明）
            UguiKit.NewText(_ugRoot, "desc", 8f, 30f, 248f, 42f, 12, fg, TextAnchor.MiddleLeft, false, f, true)
                .text = DSPBlueprintOffset.L10n.T(
                    "在鼠标所指传送带正上/下方生成一格同向悬浮带（只改 Z，不动 XY）。",
                    "Creates one same-direction hover belt above/below the belt under your cursor (Z only, XY unchanged).");

            // 悬停带高度参考 + 版本号（每帧 SetText 去抖）
            _ugInfoText = UguiKit.NewText(_ugRoot, "info", 8f, 74f, 248f, 30f, 12, fg, TextAnchor.MiddleLeft, false, f, true);

            // 手持等级行（每帧 SetText 去抖）
            _ugInhandText = UguiKit.NewText(_ugRoot, "inhand", 8f, 106f, 248f, 18f, 12, fg, TextAnchor.MiddleLeft, false, f);

            // 离地(层)行：标签(70 宽) + 输入框（与 IMGUI 版 DrawWindow 的列位置对齐）
            UguiKit.NewText(_ugRoot, "zLb", 8f, 130f, 70f, 22f, 14, Color.white, TextAnchor.MiddleLeft, false, f)
                .text = DSPBlueprintOffset.L10n.T("离地(层)", "Layers");
            _ugInput = NewUguiInputField(_ugRoot, "zField", 80f, 130f, 176f, 22f, f);

            // 按钮行：生成 / 取消（26 高，与 IMGUI 版一致）
            UguiKit.NewPill(_ugRoot, "buildBtn", 8f, 158f, 120f, 26f,
                DSPBlueprintOffset.L10n.T("生成", "Build"), 14, pill, btnCol, f, UguiTryBuild);
            UguiKit.NewPill(_ugRoot, "cancelBtn", 136f, 158f, 120f, 26f,
                DSPBlueprintOffset.L10n.T("取消", "Cancel"), 14, pill, new Color(0.75f, 0.34f, 0.34f, 1f), f,
                () => { _windowOpen = false; });

            // 底部说明（HelpTextCached 按语言缓存）
            _ugHelpText = UguiKit.NewText(_ugRoot, "help", 8f, 190f, 248f, 40f, 11, fg, TextAnchor.MiddleLeft, false, f, true);

            _ugBuilt = true;
            _ugSyncPending = true;
        }

        /// <summary>InputField 工厂（照抄 BpQuickOffsetUse.NewInputFieldCore 风格）：背景即点击区，Text 永不 raycast；回车=生成。</summary>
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
            inp.onSubmit.AddListener(s => { if (_windowOpen) UguiTryBuild(); });   // 回车 = 生成（仅窗口开着时）
            UguiKit.AttachFocusGlow(inp);                 // 聚焦高亮（点击输入框明显变色）
            return inp;
        }

        /// <summary>解析当前输入并生成悬浮带（与 IMGUI 版「生成」按钮/回车逻辑逐行等价）。</summary>
        private static void UguiTryBuild()
        {
            // 空输入 = 0 层（同高复制）——开窗即聚焦、直接打数字的快捷流
            if (string.IsNullOrWhiteSpace(_inputText)) { _inputText = "0"; }
            float value;
            if (TryParseValue(_inputText, out value))
            {
                if (Build(_hoverObjId, _inhandProtoId, value)) { _windowOpen = false; }
            }
            else
            {
                Tip(DSPBlueprintOffset.L10n.T(
                    "高度格式无法识别：「" + (_inputText ?? "") + "」，请重新输入",
                    "Unrecognised height: \"" + (_inputText ?? "") + "\", please re-enter"));
            }
        }

        /// <summary>UGUI 每帧同步（接线点：BlueprintOffsetPlugin.Update → UguiHost.Tick 之后调用；Esc 关窗也在这里兜底）。</summary>
        internal static void UguiTickHoverBuild()
        {
            if (!UguiHost.UseUgui(UguiHost.FHoverBuild) || !_windowOpen)
            {
                UguiKit.SetOn(_ugRoot, false);
                return;
            }
            try
            {
                if (UguiHost.EnsureCanvas() == null) return;
                EnsureUguiHoverBuild();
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

                // ★ 红线整改（v3.3.7）：取消开窗自动聚焦。
                //   游戏每帧都会重算：EventSystem 选中对象带 InputField ⇒ VFInput.inputing=true
                //   ⇒ 官方 Ctrl+C/Ctrl+V（复制/粘贴建筑配置）停摆 —— 自动聚焦会让官方复制粘贴
                //   在窗口开着期间一直失效，即使用户根本没在打字。现在开窗不抢焦点，只有用户
                //   自己点进输入框才进入“打字态”（松开鼠标点到世界即恢复），符合官方输入语义。

                // 动态文本（SetText 去抖，只有变化才写；上游字符串构建 0.5s 节流——见字段注释）
                float nowUg = UnityEngine.Time.unscaledTime;
                if (nowUg >= _ugTextNextAt)
                {
                    _ugTextNextAt = nowUg + 0.5f;
                    UguiKit.SetText(_ugInfoText, HoverInfoText() + "   v" + VersionText);
                    UguiKit.SetText(_ugInhandText,
                        DSPBlueprintOffset.L10n.T("手持（生成此等级）：", "In hand (built tier): ") + InhandText());
                    UguiKit.SetText(_ugHelpText, HelpTextCached());
                }

                // ★ Esc 关闭（UGUI 模式 OnGUI 不跑，与 IMGUI 相同的关闭路径：不生成，只关窗）
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    _windowOpen = false;
                    BlueprintOffsetPlugin.LogToolbox("[悬浮带] 输入框已关闭（Esc）");
                }
            }
            catch (Exception ex)
            {
                // 全身兜底：销毁 UGUI 根 + 清空引用，落回 IMGUI（该功能被 UguiHost 标记回退，
                // OnGUIWindow 的 UseUgui 变 false，恢复画 IMGUI 窗口）
                UguiHost.FallBack(UguiHost.FHoverBuild, "悬浮传送带输入框", ex);
                if (_ugRoot != null) { UnityEngine.Object.Destroy(_ugRoot.gameObject); _ugRoot = null; }
                _ugBuilt = false;
                _ugInfoText = null;
                _ugInhandText = null;
                _ugHelpText = null;
                _ugInput = null;
            }
        }

        #endregion
    }
}
