using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace BPTropicFree
{
    /// <summary>
    /// 蓝图回归线自由摆放 / BP Tropic Free（合并自独立模组 BPTropicFree 1.4.0）。
    ///
    /// 蓝图粘贴模式下（且仅蓝图粘贴模式）：
    ///   1) 无视星球回归线限制 —— 清除 BlueprintAreaCrossTropic(45) / BlueprintAreaNotEnoughSpace(46) /
    ///      BlueprintNotAlignTropicAnchor(47) / BlueprintWrongTropicRatio(48) 四类判定，
    ///      以及大网格(地基平台 gratBox)的区域越界条件，让蓝图在任何纬度、任何回归线两侧都能直接摆放；
    ///   2) 统一刚性摆放（默认）—— **锁死蓝图大小（不变形、不碰撞）**：
    ///      所有建筑 = 光标锚点 + 蓝图格数 × 格距；基准格 2π/(segment×5)（设计格 1.2566m），
    ///      东西向格距按锚点纬度做 1/cos 补偿（球面经线收敛）→ 蓝图物理尺寸在任意纬度恒定锁死；
    ///      cos 连续 → 跨回归线依旧零跳变。
    ///
    /// 合并版说明：
    ///   * 不再注册独立的 BepInPlugin（避免出现第五个插件条目），由 BlueprintOffsetPlugin
    ///     在 Awake 里调用 TropicFreeFeature.Init() 并挂载补丁、在 Update 里调用 TickKey()；
    ///   * 配置文件保持原模组位置 BepInEx/config/BPTropicFree.cfg，节名与键名与 1.4.0 完全一致，
    ///     老玩家的已有设置（快捷键、开关状态）自动保留；
    ///   * 开关快捷键默认 Alt+U（KeyboardShortcut，同原版），可在游戏内「妙妙蓝图工具箱 →
    ///     快捷键修改」页直接修改（HotkeyHub 统一入口），也可以改 cfg；
    ///   * 热键检测改用 UnityEngine.Input（与工具箱其它功能一致；独立版因个别环境的
    ///     TypeLoadException 问题改用了 Win32 API，合并程序集里 Input 引用已存在，无此问题）。
    /// </summary>
    internal static class TropicFreeFeature
    {
        // ---------------- 快捷键（解析缓存） ----------------
        private static KeyCode _mainKey = KeyCode.U;
        private static KeyCode[] _mods = new KeyCode[] { KeyCode.LeftAlt };
        private static bool _tickLogged;

        /// <summary>功能初始化：绑定配置 + 解析快捷键（由 BlueprintOffsetPlugin.Awake 调用）。</summary>
        internal static void Init()
        {
            ModConfig.Init();
            if (ModConfig.ToggleHotKey != null)
            {
                ModConfig.ToggleHotKey.SettingChanged += OnHotkeySettingChanged;
            }
            ReparseHotkey();
        }

        /// <summary>快捷键被修改（游戏内 UI / r2modman / cfg 手改）后重新解析，立即生效。</summary>
        private static void OnHotkeySettingChanged(object sender, EventArgs e)
        {
            ReparseHotkey();
        }

        /// <summary>从 KeyboardShortcut 配置项读取主键 + 修饰键缓存。</summary>
        private static void ReparseHotkey()
        {
            try
            {
                KeyboardShortcut k = ModConfig.ToggleHotKey != null
                    ? ModConfig.ToggleHotKey.Value
                    : new KeyboardShortcut(KeyCode.U, KeyCode.LeftAlt);
                if (k.MainKey != KeyCode.None)
                {
                    _mainKey = k.MainKey;
                }
                System.Collections.Generic.List<KeyCode> list = new System.Collections.Generic.List<KeyCode>(4);
                if (k.Modifiers != null)
                {
                    foreach (KeyCode m in k.Modifiers)
                    {
                        if (m == KeyCode.None) { continue; }
                        if (!list.Contains(m)) { list.Add(m); }
                        if (list.Count >= 4) { break; }
                    }
                }
                _mods = list.ToArray();
            }
            catch
            {
                _mainKey = KeyCode.U;
                _mods = new KeyCode[] { KeyCode.LeftAlt };
            }
        }

        /// <summary>开关快捷键文本（HotkeyHub「快捷键设置」读取），如 "U + LeftAlt"。</summary>
        internal static string GetToggleHotkeyText()
        {
            try { return ModConfig.ToggleHotKey != null ? ModConfig.ToggleHotKey.Value.ToString() : "U + LeftAlt"; }
            catch { return "U + LeftAlt"; }
        }

        /// <summary>
        /// 修改开关快捷键并写回 BPTropicFree.cfg（HotkeyHub「快捷键设置」写入）。
        /// 赋值触发 SettingChanged → ReparseHotkey() 立即生效。成功返回规范化文本，失败返回 null。
        /// </summary>
        internal static string TrySetToggleHotkey(KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                if (ModConfig.ToggleHotKey == null) { return null; }
                ModConfig.ToggleHotKey.Value = new KeyboardShortcut(main, modifiers ?? new KeyCode[0]);
                ModConfig.Save();
                return ModConfig.ToggleHotKey.Value.ToString();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>总开关当前状态（UI 开关读取）。</summary>
        internal static bool Enabled
        {
            get { return ModConfig.Enable != null && ModConfig.Enable.Value; }
        }

        /// <summary>「无视回归线限制」当前状态（UI 开关读取）。</summary>
        internal static bool IgnoreLimits
        {
            get { return ModConfig.IgnoreTropicLimits != null && ModConfig.IgnoreTropicLimits.Value; }
        }

        /// <summary>「锁死蓝图大小（统一刚性摆放）」当前状态（UI 开关读取）。</summary>
        internal static bool UniformGrid
        {
            get { return ModConfig.UniformRigidGrid != null && ModConfig.UniformRigidGrid.Value; }
        }

        /// <summary>UI「总开关」回调：写回 cfg 并气泡提示。</summary>
        internal static void SetEnable(bool value)
        {
            try
            {
                if (ModConfig.Enable == null || ModConfig.Enable.Value == value) { return; }
                ModConfig.Enable.Value = value;
                ModConfig.Save();
                PopupState();
                LogInfo("[BPTropicFree] UI 切换总开关 → " + (value ? "开" : "关"));
            }
            catch { }
        }

        /// <summary>UI「无视回归线限制」回调：写回 cfg 并气泡提示。</summary>
        internal static void SetIgnoreLimits(bool value)
        {
            try
            {
                if (ModConfig.IgnoreTropicLimits == null || ModConfig.IgnoreTropicLimits.Value == value) { return; }
                ModConfig.IgnoreTropicLimits.Value = value;
                ModConfig.Save();
                try
                {
                    UIRealtimeTip.Popup(DSPBlueprintOffset.L10n.T("无视回归线限制：" + (value ? "已开启" : "已关闭"),
                        "Ignore tropic limits: " + (value ? "ON" : "OFF")), true, 0);
                }
                catch { }
                LogInfo("[BPTropicFree] UI 切换无视回归线限制 → " + (value ? "开" : "关"));
            }
            catch { }
        }

        /// <summary>UI「锁死蓝图大小」回调：写回 cfg 并气泡提示。</summary>
        internal static void SetUniformGrid(bool value)
        {
            try
            {
                if (ModConfig.UniformRigidGrid == null || ModConfig.UniformRigidGrid.Value == value) { return; }
                ModConfig.UniformRigidGrid.Value = value;
                ModConfig.Save();
                try
                {
                    UIRealtimeTip.Popup(DSPBlueprintOffset.L10n.T("锁死蓝图大小：" + (value ? "已开启（统一刚性摆放）" : "已关闭"),
                        "Lock blueprint size: " + (value ? "ON (rigid placement)" : "OFF")), true, 0);
                }
                catch { }
                LogInfo("[BPTropicFree] UI 切换锁死蓝图大小 → " + (value ? "开" : "关"));
            }
            catch { }
        }

        /// <summary>总开关状态气泡（与独立版文案一致）。</summary>
        private static void PopupState()
        {
            string msg = Enabled
                ? DSPBlueprintOffset.L10n.T("蓝图回归线自由摆放：已开启（跨线自由移动 / 锁死蓝图大小）",
                    "Free placement across tropics: ON (free movement / locked blueprint size)")
                : DSPBlueprintOffset.L10n.T("蓝图回归线自由摆放：已关闭（原版行为）",
                    "Free placement across tropics: OFF (vanilla behaviour)");
            try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
        }

        /// <summary>
        /// 由 BlueprintOffsetPlugin.Update 调用（VFInput.inputing 早退之后）：
        /// 检测开关快捷键（默认 Alt+U），触发时切换总开关并写回 cfg。
        /// </summary>
        internal static void TickKey()
        {
            if (!_tickLogged)
            {
                _tickLogged = true;
                try
                {
                    LogInfo("[BPTropicFree] 快捷键监听已启动：" + GetToggleHotkeyText() +
                            "【" + (Enabled ? "开启" : "关闭") + "】；无视回归线=" + (IgnoreLimits ? "开" : "关") +
                            "；锁死蓝图大小=" + (UniformGrid ? "开" : "关"));
                }
                catch { }
            }

            try
            {
                if (ModConfig.Enable == null) { return; }
                if (!DSPBlueprintOffset.BuildFeatures.KeyDownWithMods(_mainKey, _mods)) { return; }

                bool next = !ModConfig.Enable.Value;
                ModConfig.Enable.Value = next;
                ModConfig.Save();
                PopupState();
                LogInfo("[BPTropicFree] " + (next
                    ? "蓝图回归线自由摆放：已开启（跨线自由移动 / 锁死蓝图大小）"
                    : "蓝图回归线自由摆放：已关闭（原版行为）"));
            }
            catch
            {
                // 快捷键处理不允许影响游戏
            }
        }

        internal static void LogInfo(string message)
        {
            try { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox(message); } catch { }
        }

        internal static void LogError(string message)
        {
            try { TropicBeltSpacing.Plugin.LogError(message); } catch { }
        }
    }

    /// <summary>
    /// 全部配置都在 BepInEx\config\BPTropicFree.cfg（与独立版 1.4.0 的节名/键名完全一致，
    /// 老配置自动沿用；SaveOnConfigSet=false，赋值后需显式 Save）。
    /// </summary>
    internal static class ModConfig
    {
        internal const string CfgFileName = "BPTropicFree.cfg";

        internal static ConfigFile File;

        /// <summary>总开关（Alt+U 切换的就是它）。</summary>
        internal static ConfigEntry<bool> Enable;

        /// <summary>配置版本（一次性迁移默认值用）。</summary>
        internal static ConfigEntry<int> CfgVersion;

        /// <summary>开关快捷键，默认 LeftAlt + U。</summary>
        internal static ConfigEntry<KeyboardShortcut> ToggleHotKey;

        /// <summary>无视回归线/大网格的摆放限制（清除 45~48 条件与 gratBox 区域条件、跳过 SnapTropic 吸附）。</summary>
        internal static ConfigEntry<bool> IgnoreTropicLimits;

        /// <summary>统一刚性摆放：锁死蓝图物理大小（东西向 cos 补偿），不变形、不碰撞。</summary>
        internal static ConfigEntry<bool> UniformRigidGrid;

        /// <summary>验证日志：发生“修正摆放”时输出统计（每秒最多一条）。</summary>
        internal static ConfigEntry<bool> LogApplied;

        internal static void Init()
        {
            string path;
            try { path = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, CfgFileName); }
            catch { path = CfgFileName; }

            File = new ConfigFile(path, true);
            try { File.SaveOnConfigSet = false; } catch { }   // Bind 时不立刻写盘，统一显式 Save

            Enable = File.Bind(
                "General 通用", "Enable", false,
                "总开关（游戏内按 Alt+U 切换的就是这个值）。false = 完全恢复原版摆放行为。2.5.2 起默认改为关闭，需要时游戏内按 Alt+U 或在「快捷键修改」页开启。");
            CfgVersion = File.Bind(
                "General 通用", "CfgVersion", 0,
                "内部迁移标记，不需要手动改。");
            ToggleHotKey = File.Bind(
                "General 通用", "ToggleHotKey",
                new KeyboardShortcut(KeyCode.U, KeyCode.LeftAlt),
                "开关本模组功能的快捷键（主键 + 修饰键）。默认 按住 Alt 再按 U。键名为 UnityEngine.KeyCode 枚举名。" +
                "也可在游戏内「妙妙蓝图工具箱 → 快捷键修改」页直接修改。");
            IgnoreTropicLimits = File.Bind(
                "Feature 功能", "IgnoreTropicLimits", true,
                "无视星球回归线：清除「区域跨越回归线(45)/空间不足(46)/未对齐回归线锚点(47)/回归线格数比错误(48)」" +
                "与大网格(地基平台)区域越界条件，并跳过 SnapTropic 回归线吸附（跨线自由移动），蓝图任意纬度可直接摆放。");
            UniformRigidGrid = File.Bind(
                "Feature 功能", "UniformRigidGrid", true,
                "统一刚性摆放（锁死蓝图大小）：所有建筑 = 光标锚点 + 蓝图格数 × 格距。基准格 2π/(segment×5)（设计格 1.2566m），" +
                "东西向格距按锚点纬度做 1/cos 补偿（球面经线收敛）→ 蓝图物理尺寸在任意纬度恒定锁死，不变形、不碰撞；" +
                "cos 连续 → 跨回归线依旧零跳变。分拣器槽位与极区(大网格平台)修正结果原样保留。");
            LogApplied = File.Bind(
                "Debug 调试", "LogApplied", false,
                "验证用日志：每次发生刚性重摆时输出建筑数量统计（每秒最多一条）。");

            if (CfgVersion.Value < 1)
            {
                // 2.5.2 起总开关默认改为关闭：老配置一次性迁移（之后手动开启的状态不会再被改动）
                Enable.Value = false;
                CfgVersion.Value = 1;
            }

            try { File.Save(); } catch { }
        }

        internal static void Save()
        {
            try { if (File != null) { File.Save(); } } catch { }
        }
    }

    /// <summary>
    /// 核心补丁（与独立版 BPTropicFree 1.4.0 的 TropicFreePatch 逐行一致，仅日志入口改为工具箱）：
    /// BlueprintUtils.RefreshBuildPreview 后置补丁。
    ///
    /// 原版粘贴数学（反编译核对）：
    ///   - 蓝图建筑的 localOffset_x/y 是「源纬度带小网格」的格数；粘贴时
    ///     经度方向乘以「目标区域所在纬度带」的格距 GetLongitudeRadPerGrid(区域角点纬度, segment)，
    ///     纬度方向乘以统一格距 GetLatitudeRadPerGrid(segment)。
    ///   - 多区域（跨回归线复制出的蓝图）按 tropicAnchor / anchorLocalOffsetX/Y 链接到各自纬度带，
    ///     区域间格数比不匹配、或大网格(地基平台 gratBox)放不下时给出 45~48 错误，拒绝摆放。
    ///
    /// 本补丁（仅当开关开启时）：
    ///   1) 清除 45~48（BlueprintAreaCrossTropic / BlueprintAreaNotEnoughSpace /
    ///      BlueprintNotAlignTropicAnchor / BlueprintWrongTropicRatio）以及 gratBox 区域条件数组；
    ///   2) 统一刚性摆放（UniformRigidGrid）—— **锁死蓝图大小（不变形、不碰撞）**：
    ///      所有建筑 = 光标锚点 + 蓝图格数 × 格距；基准格 = 2π/(segment×5)（设计格物理尺寸 1.2566m），
    ///      东西向格距按锚点纬度做 1/cos 补偿（球面经线收敛）→ 蓝图物理尺寸在任意纬度恒定锁死；
    ///      cos 是连续函数 → 跨回归线依旧零跳变（|cos| 钳制 ≥0.2 防极点发散）。
    ///   3) 自由移动（不跳回归线）：原版在 OperatingPrestage / DetermineDragDots 里调用
    ///      BlueprintUtils.SnapTropic —— 它会搜索锚点附近「格数比匹配的回归线行」，把锚点直接挪到那条
    ///      回归线上；光标跨越回归线时吸附目标突变 → 蓝图瞬移（跳线）。本模组前缀补丁直接跳过
    ///      SnapTropic，蓝图跟随光标连续自由移动；
    ///   4) 分拣器（按输入/输出槽位精修）与极区大网格区域（areaSegments==4 的朝向修复）的
    ///      原版精修结果原样保留，只做刚体重定向（最小弧旋转 + 等半径移动）。
    ///
    /// 锚点纬度带内粘贴时，SmallGrid 模式重摆结果与原版逐位一致（格距相同 → 零位移）。
    /// </summary>
    internal static class TropicFreePatch
    {
        private const float HalfPi = 1.5707964f;
        private const float HeightStep = 1.3333334f;   // 1 层高度 = 1.3333 m（原版常量）
        private const float HeightBase = 0.2f;
        private const float YawQuot = 89.9f;           // 原版旋转象限除数

        private static bool _errorOnce;
        private static float _lastLogAt = -99f;
        private static int _pendingLogCount;

        /// <summary>
        /// 自由移动：跳过原版 SnapTropic（把锚点吸附到「格数比匹配的回归线行」—— 光标跨线时吸附目标
        /// 突变导致蓝图瞬移跳线）。开启时返回 false 直接不执行原方法，蓝图跟随光标连续移动。
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(BlueprintUtils), "SnapTropic")]
        public static bool SnapTropic_Prefix()
        {
            if (ModConfig.Enable.Value && ModConfig.IgnoreTropicLimits.Value) { return false; }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(BlueprintUtils), "RefreshBuildPreview")]
        public static void RefreshBuildPreview_Postfix(
            PlanetData _planet,
            BlueprintData _blueprintData,
            BuildPreview[] _bpArray,
            Vector3[] _dots,
            int _dotsCursor,
            IntVector4[] _tropicGratBoxConditionInfo,
            float _yaw,
            int _segmentCnt)
        {
            try
            {
                Core(_planet, _blueprintData, _bpArray, _dots, _dotsCursor,
                     _tropicGratBoxConditionInfo, _yaw, _segmentCnt);
            }
            catch (Exception e)
            {
                if (_errorOnce) { return; }
                _errorOnce = true;
                TropicFreeFeature.LogError("[BPTropicFree] RefreshBuildPreview 后置补丁异常（本会话内不再重复报告）：" + e);
            }
        }

        private static void Core(
            PlanetData planet,
            BlueprintData bpData,
            BuildPreview[] bpArray,
            Vector3[] dots,
            int dotsCursor,
            IntVector4[] gratBoxConditions,
            float yaw,
            int segmentCnt)
        {
            if (ModConfig.Enable == null || !ModConfig.Enable.Value) { return; }
            if (planet == null || bpData == null || bpArray == null || dots == null || dotsCursor <= 0) { return; }

            BlueprintBuilding[] buildings = bpData.buildings;
            if (buildings == null || buildings.Length == 0) { return; }
            BlueprintArea[] areas = bpData.areas;
            int n = buildings.Length;
            int areaCnt = (areas != null) ? areas.Length : 1;
            int dotCount = (areaCnt > 1) ? 1 : dotsCursor;   // 与原版一致：多区域蓝图只支持单点粘贴

            bool fixTropic = ModConfig.IgnoreTropicLimits.Value;
            bool uniformGrid = ModConfig.UniformRigidGrid.Value;
            if (!fixTropic && !uniformGrid) { return; }

            // 旋转象限（与原版 RecalculateRotateStartAndEndRad / 头部公式完全一致）
            int q = Mathf.FloorToInt(yaw / YawQuot);
            float sx = (q == 1 || q == 2) ? -1f : 1f;
            float sy = (q == 2 || q == 3) ? -1f : 1f;
            // 锁死蓝图大小：基准格 = 2π/(segment×5)（蓝图设计格物理尺寸 = 1.2566m @ r200）；
            // 东西向按锚点纬度做 1/cos 补偿（球面经线收敛）→ 物理尺寸任意纬度恒定；
            // cos 是连续函数 → 跨回归线依旧零跳变；钳制 |cos|≥0.2 防极点发散（>78.5° 后不再补偿）。
            float cellRad = BlueprintUtils.GetLatitudeRadPerGrid(segmentCnt);
            const float MinCos = 0.2f;
            float radius0 = planet.realRadius;

            // 每个区域相对锚点的统一格数偏移（多区域蓝图）
            float[] oLng = null;
            float[] oLat = null;
            if (areaCnt > 1) { ResolveAreaOffsets(areas, bpData.primaryAreaIdx, out oLng, out oLat); }

            int changed = 0;

            for (int d = 0; d < dotCount; d++)
            {
                Vector3 dn = dots[d];
                dn.Normalize();
                float lng0 = 0f, lat0 = 0f;
                BlueprintUtils.GetLongitudeLatitudeRad(dn, ref lng0, ref lat0);
                lat0 = Mathf.Clamp(lat0, -HalfPi, HalfPi);
                // 锚点 = 光标点原样（不做任何网格吸附）→ 蓝图严格跟随光标，自由移动

                // 尺寸锁定：东西向格距 = 基准格 / cos(锚点纬度)（补偿球面经线收敛，连续无跳变）；
                // 南北向格距 = 基准格（天然恒定）→ 蓝图物理尺寸在任意纬度锁死不变
                float cosLat = Mathf.Clamp(Mathf.Cos(Mathf.Abs(lat0)), MinCos, 1f);
                float pitchLng = cellRad / cosLat;
                float pitchLat = cellRad;

                for (int i = 0; i < n; i++)
                {
                    int slot = d * n + i;
                    if (slot >= bpArray.Length) { break; }
                    BuildPreview p = bpArray[slot];
                    if (p == null || p.desc == null) { continue; }

                    // —— 1) 无视回归线限制：清除 45~48 ——
                    if (fixTropic)
                    {
                        int c = (int)p.condition;
                        if (c >= 45 && c <= 48) { p.condition = EBuildCondition.Ok; }
                    }

                    if (!uniformGrid) { continue; }

                    BlueprintBuilding b = buildings[i];
                    int aIdx = (b.areaIndex >= 0 && b.areaIndex < areaCnt) ? b.areaIndex : 0;
                    float addLng = (oLng != null && aIdx < oLng.Length) ? oLng[aIdx] : 0f;
                    float addLat = (oLat != null && aIdx < oLat.Length) ? oLat[aIdx] : 0f;

                    // 是否保留原版精修：分拣器（槽位对齐）与极区大网格区域（areaSegments==4 朝向修复）
                    bool keepRefined = p.desc.isInserter ||
                        (areas != null && aIdx < areas.Length && areas[aIdx] != null && areas[aIdx].areaSegments == 4);

                    Vector2 wh = BlueprintUtils.TransitionWidthAndHeight(yaw, b.localOffset_x, b.localOffset_y);
                    Vector2 wh2 = BlueprintUtils.TransitionWidthAndHeight(yaw, b.localOffset_x2, b.localOffset_y2);

                    if (keepRefined)
                    {
                        // 刚体重定向：方向换成尺寸锁定后的目标方向，半径(高度)与精修姿态原样保留
                        Vector3 dirR = DirFor(lng0, lat0, wh.x + addLng, wh.y + addLat, pitchLng, pitchLat, sx, sy);
                        Vector3 dirR2 = DirFor(lng0, lat0, wh2.x + addLng, wh2.y + addLat, pitchLng, pitchLat, sx, sy);
                        changed += RebasePreview(p, dirR, dirR2);
                    }
                    else
                    {
                        // 尺寸锁定刚性摆放：建筑 = 锚点 + 格数 × 格距（东西向 cos 补偿，物理尺寸恒定）
                        float lngR = lng0 + (wh.x + addLng) * pitchLng * sx;
                        float latR = Mathf.Clamp(lat0 + (wh.y + addLat) * pitchLat * sy, -HalfPi, HalfPi);
                        float lngR2 = lng0 + (wh2.x + addLng) * pitchLng * sx;
                        float latR2 = Mathf.Clamp(lat0 + (wh2.y + addLat) * pitchLat * sy, -HalfPi, HalfPi);
                        Vector3 dirR = BlueprintUtils.GetDir(lngR, latR);
                        Vector3 dirR2 = BlueprintUtils.GetDir(lngR2, latR2);

                        p.lpos = dirR * (radius0 + b.localOffset_z * HeightStep + HeightBase);
                        p.lpos2 = dirR2 * (radius0 + b.localOffset_z2 * HeightStep + HeightBase);
                        p.lrot = Maths.SphericalRotation(dirR, b.yaw - q * 90f);
                        p.lrot2 = Maths.SphericalRotation(dirR2, b.yaw2 - q * 90f);
                        p.tilt = b.tilt;
                        changed++;
                    }
                }
            }

            // —— 2) 清空大网格(地基平台)区域条件：isAreaValid / 越界判定直接通过 ——
            if (fixTropic && gratBoxConditions != null)
            {
                for (int k = 0; k < gratBoxConditions.Length; k++)
                {
                    gratBoxConditions[k] = default(IntVector4);
                }
            }

            if (ModConfig.LogApplied.Value && changed > 0)
            {
                _pendingLogCount += changed;
                float now = Time.realtimeSinceStartup;
                if (now - _lastLogAt >= 1f)
                {
                    _lastLogAt = now;
                    TropicFreeFeature.LogInfo("[BPTropicFree] 刚性重摆生效 / rigid re-place: " +
                        _pendingLogCount + " previews (size-locked rigid placement)");
                    _pendingLogCount = 0;
                }
            }
        }

        private static Vector3 DirFor(float lng0, float lat0, float cellX, float cellY,
                                      float lngPitch, float latPitch, float sx, float sy)
        {
            float lng = lng0 + cellX * lngPitch * sx;
            float lat = Mathf.Clamp(lat0 + cellY * latPitch * sy, -HalfPi, HalfPi);
            return BlueprintUtils.GetDir(lng, lat);
        }

        /// <summary>把已精修的预览位姿刚体重定向到目标方向：最小弧旋转 + 等半径移动。返回是否发生可见变化。</summary>
        private static int RebasePreview(BuildPreview p, Vector3 dirR, Vector3 dirR2)
        {
            int changed = 0;
            float m1 = p.lpos.magnitude;
            if (m1 > 1e-5f)
            {
                Vector3 v1 = p.lpos / m1;
                if ((v1 - dirR).sqrMagnitude > 1e-12f)
                {
                    Quaternion dq1 = Quaternion.FromToRotation(v1, dirR);
                    p.lpos = dirR * m1;
                    p.lrot = dq1 * p.lrot;
                    changed++;
                }
            }
            float m2 = p.lpos2.magnitude;
            if (m2 > 1e-5f)
            {
                Vector3 v2 = p.lpos2 / m2;
                if ((v2 - dirR2).sqrMagnitude > 1e-12f)
                {
                    Quaternion dq2 = Quaternion.FromToRotation(v2, dirR2);
                    p.lpos2 = dirR2 * m2;
                    p.lrot2 = dq2 * p.lrot2;
                    changed++;
                }
            }
            return changed;
        }

        // 解析缓冲（grow-only 复用）：拖动粘贴期间 RefreshBuildPreview 每帧调用，
        // 每次 new 数组会持续产生 GC 垃圾；改为复用静态缓冲，内容每次调用整体重填/清零
        private static float[] _areaLngBuf;
        private static float[] _areaLatBuf;
        private static bool[] _areaDoneBuf;

        /// <summary>
        /// 多区域蓝图：按 parentIndex 链解析每个区域相对锚点的格数偏移。
        /// 原版公式（统一格距化）：lng += tropicAnchor − anchorLocalOffsetX；lat += anchorLocalOffsetY。
        /// parentIndex 按 BlueprintArea.index 字段解析（先建 index→槽位映射）。
        /// </summary>
        private static void ResolveAreaOffsets(BlueprintArea[] areas, int primaryIdx, out float[] oLng, out float[] oLat)
        {
            int n = areas.Length;
            if (_areaLngBuf == null || _areaLngBuf.Length < n)
            {
                _areaLngBuf = new float[n];
                _areaLatBuf = new float[n];
                _areaDoneBuf = new bool[n];
            }
            oLng = _areaLngBuf;
            oLat = _areaLatBuf;
            bool[] done = _areaDoneBuf;
            System.Array.Clear(oLng, 0, n);
            System.Array.Clear(oLat, 0, n);
            System.Array.Clear(done, 0, n);
            if (primaryIdx < 0 || primaryIdx >= n) { primaryIdx = 0; }
            done[primaryIdx] = true;

            for (int round = 0; round <= n; round++)
            {
                bool any = false;
                for (int a = 0; a < n; a++)
                {
                    if (done[a]) { continue; }
                    BlueprintArea ar = areas[a];
                    if (ar == null) { done[a] = true; continue; }
                    int parSlot = SlotOfAreaIndex(areas, ar.parentIndex);
                    if (parSlot >= 0 && done[parSlot])
                    {
                        oLng[a] = oLng[parSlot] + ar.tropicAnchor - ar.anchorLocalOffsetX;
                        oLat[a] = oLat[parSlot] + ar.anchorLocalOffsetY;
                        done[a] = true;
                        any = true;
                    }
                    else if (parSlot < 0)
                    {
                        done[a] = true;   // 孤儿区域：当作锚点相对
                        any = true;
                    }
                }
                if (!any) { break; }
            }
        }

        /// <summary>按 BlueprintArea.index 字段查数组槽位；找不到返回 -1。</summary>
        private static int SlotOfAreaIndex(BlueprintArea[] areas, int index)
        {
            if (index < 0) { return -1; }
            for (int s = 0; s < areas.Length; s++)
            {
                if (areas[s] != null && areas[s].index == index) { return s; }
            }
            return -1;
        }
    }
}
