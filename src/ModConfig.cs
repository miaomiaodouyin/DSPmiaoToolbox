using BepInEx.Configuration;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace TropicBeltSpacing
{
    /// <summary>
    /// 所有设置都写在 BepInEx/config/TropicBeltSpacing.cfg（cfg 格式）里，游戏内**没有 UI 面板** ——
    /// 游戏里只需要一个开关快捷键（默认 F9）；其它任何调整都改这个 cfg 文件。
    /// </summary>
    internal static class ModConfig
    {
        public const string ConfigVersion = "1.7.0";

        public static ConfigFile File;

        // ---- 通用 ----
        public static ConfigEntry<string> VersionMarker;
        public static ConfigEntry<KeyboardShortcut> ToggleHotKey;   // 唯一的游戏内快捷键（默认 F9）

        // ---- 间距 ----
        public static ConfigEntry<bool> EnableSpacing;
        public static ConfigEntry<float> EquatorBandCells;
        public static ConfigEntry<float> PolarBandCells;
        public static ConfigEntry<string> SpacingPerBand;
        public static ConfigEntry<string> BandLatitudes;
        public static ConfigEntry<float> MaxSegmentMeters;
        public static ConfigEntry<float> MinSegmentMeters;
        public static ConfigEntry<bool> LogSpacing;
        public static ConfigEntry<bool> UseVanillaGridPath;
        public static ConfigEntry<bool> BlueprintSafe;
        public static ConfigEntry<bool> SkipVertical;
        public static ConfigEntry<bool> SkipClimb;
        public static ConfigEntry<float> ClimbSkipLevels;
        public static ConfigEntry<bool> VerticalThin;
        public static ConfigEntry<float> VerticalThinMinCells;
        public static ConfigEntry<float> VerticalThinMaxCells;
        public static ConfigEntry<bool> ForceConnectTooClose;
        public static ConfigEntry<bool> ExtendReach;

        // ---- 自动拉平 ----
        public static ConfigEntry<bool> EnableFlatten;
        public static ConfigEntry<bool> ClearTilt;
        public static ConfigEntry<float> VerticalAngleTolerance;
        public static ConfigEntry<float> VerticalMinHeightCells;

        internal static void Init(ConfigFile cfg)
        {
            File = cfg;

            // 标记键是否已存在于 cfg 文件：必须在 Bind/Save 之前读原文检测（Bind 之后它就变成
            // 已绑定条目，TryGetEntry 之外无处可查；文件里没有这一行 = 旧版本配置，
            // 需要执行一次迁移 —— Bind 的默认值与当前版本相同，光看 Value 无法区分“没写过”和“已是当前版”）。
            bool hadVersionMarker = HasRawCfgValue(cfg, "General 通用", "ConfigVersion");

            ToggleHotKey = cfg.Bind(
                "General 通用", "ToggleHotKey", new KeyboardShortcut(KeyCode.F9),
                "开关本模组功能的快捷键（游戏内唯一的按键操作）。默认 F9。\n" +
                "BepInEx 写法是「最后按下的键写在前面，修饰键写在后面」，例如：\n" +
                "  F9                 = 直接按 F9（默认）\n" +
                "  Alpha4 + LeftAlt   = 按住 Alt 再按 4\n" +
                "两种顺序本模组都能识别。Hotkey to toggle this mod on/off (default F9).");
            VersionMarker = cfg.Bind(
                "General 通用", "ConfigVersion", ConfigVersion,
                "配置版本号，程序自动迁移用，不需要手动改。\nConfig version marker (used for automatic migration).");

            EnableSpacing = cfg.Bind(
                "Spacing 间距", "Enable", true,
                "按回归线分带自动调整传送带节点间距（关掉即完全恢复原版行为，含强制连接/远距离延伸等）。\n" +
                "Enable tropic-band based belt node spacing.");
            EquatorBandCells = cfg.Bind(
                "Spacing 间距", "EquatorBandCells", 1.8f,
                new ConfigDescription(
                    "赤道侧第一带（0°~28.8°）的节点间距，单位：格（当地格）。越往极点越小。\n" +
                    "Node spacing of the equator-side band, in LOCAL grid cells (this is the largest).",
                    new AcceptableValueRange<float>(0.4f, 10f)));
            PolarBandCells = cfg.Bind(
                "Spacing 间距", "PolarBandCells", 1.6f,
                new ConfigDescription(
                    "最靠极点的带（88.2°~90°）的节点间距，单位：格（当地格）。中间各带在此区间线性插值。\n" +
                    "Node spacing of the pole-side band, in LOCAL grid cells (this is the smallest).",
                    new AcceptableValueRange<float>(0.4f, 10f)));
            SpacingPerBand = cfg.Bind(
                "Spacing 间距", "SpacingPerBand", "",
                "可选的逐带间距表（逗号分隔，单位：格），例如 1.8,1.78,1.76,...；留空则用上面两个值线性插值。\n" +
                "Optional explicit per-band spacing list (equator band first); empty = lerp between the two above.");
            BandLatitudes = cfg.Bind(
                "Spacing 间距", "BandLatitudes",
                "0,28.8,46.8,55.8,64.8,70.2,75.6,79.2,82.8,84.6,86.4,88.2,90",
                "回归线纬度表（度，逗号分隔，南半球镜像使用）。这是游戏网格疏密变化的真实界线。\n" +
                "Tropic latitudes in degrees (the real DSP grid-density boundaries).");
            MaxSegmentMeters = cfg.Bind(
                "Spacing 间距", "MaxSegmentMeters", 2.302172f,
                new ConfigDescription(
                    "单节传送带长度上限（米）。原版判定 = sqrt(5.3) = 2.302172 m，超过就是 TooFar，蓝图无法在原版重建，\n" +
                    "因此本模组永远把实际间距钳制在这个值以内（不要改大）。当地格较大时高纬度可能因此达不到目标格数。\n" +
                    "Vanilla legal maximum of one belt segment = sqrt(5.3) m.",
                    new AcceptableValueRange<float>(0.8f, 2.302172f)));
            MinSegmentMeters = cfg.Bind(
                "Spacing 间距", "MinSegmentMeters", 0.4f,
                new ConfigDescription(
                    "单节传送带长度下限（米）。原版连接判定为 0.4 m（TooClose）。\n" +
                    "Vanilla minimum belt connection distance.",
                    new AcceptableValueRange<float>(0.05f, 2.3f)));
            LogSpacing = cfg.Bind(
                "Spacing 间距", "LogSpacing", false,
                "（默认关闭）在 BepInEx 日志里输出每次计算的带号/目标间距/实测均长（每秒最多一条）；\n" +
                "需要验证模组是否生效时再打开。\n" +
                "Log computed band/spacing (max 1 line per second) to verify the mod works.");
            UseVanillaGridPath = cfg.Bind(
                "Spacing 间距", "UseVanillaGridPath", true,
                "斜拉传送带时强制使用原版网格折线（先经后纬/先纬后经，R 键可切换），\n" +
                "并接管其它模组（例如 LongerBelts 的经纬线模式）的节点生成，避免它改变折弯与 R 键行为。\n" +
                "Force the vanilla grid polyline (so the bend and the R-key path variants stay vanilla), and take\n" +
                "over node generation from other mods such as LongerBelts' gridline mode.");

            BlueprintSafe = cfg.Bind(
                "Spacing 间距", "BlueprintSafe", false,
                "【默认关闭 = 自由间距（省料优先，蓝图也合法）】按回归线分带做 1.6~1.8 个当地格，\n" +
                "每节硬性 ≤ √5.3−3cm = 2.2722 m，蓝图里的 belt 位置以 float 的 localOffset 保存（不取整），\n" +
                "所以只要不超 2.302 m，蓝图就能保存并在原版重建。\n\n" +
                "开启 = 整数格模式（几乎不省料，只用于需要与原版逐格一致的特殊情况）。\n");
            SkipVertical = cfg.Bind(
                "Spacing 间距", "SkipVertical", false,
                "（默认关闭）竖直方向也交给本模组重排成严格 90° 的 L 形折线：竖的那一段是真的竖直；\n" +
                "若改成 true，竖直方向完全交给原版 —— 原版会把两端直接连成一条斜线（看着是歪的）。\n" +
                "When true, near-vertical runs are left to vanilla (vanilla draws one slanted line).");
            SkipClimb = cfg.Bind(
                "Spacing 间距", "SkipClimb", true,
                "有爬坡的路径整条交给原版。**只在 VerticalThin = false 时生效**\n" +
                "（或垂直抽稀构造失败时的兜底）—— 默认垂直抽稀开启时，斜坡带由它接管；\n" +
                "纯竖直（X/Y 相同只有 Z 不同）受 √5.3 限制保持原版每节 1 层。\n" +
                "背景：带面的 pitch/tilt 是游戏按**每一节各自爬升的高度**算出来的，\n" +
                "各节爬升量不一致时带面朝向就会不一致 —— 表现为“带面轮廓扭曲”。\n" +
                "Only used when VerticalThin = false.");
            ClimbSkipLevels = cfg.Bind(
                "Spacing 间距", "ClimbSkipLevels", 0.25f,
                new ConfigDescription(
                    "判定“有爬坡”的高度差阈值（单位：高度层，1 层 = 1.3333 m）。\n" +
                    "Height difference (in altitude levels) above which the run is left to vanilla.",
                    new AcceptableValueRange<float>(0f, 10f)));
            // 旧配置键迁移（1.4.x 的 VerticalEvenSpacing / VerticalMinCells / VerticalMaxCells）。
            // 注意：这三个键在当前版本不再 Bind，TryGetEntry 永远查不到，只能读 cfg 原文。
            bool legacyThin = true;
            float legacyMin = 1.5f, legacyMax = 1.45f;
            bool hasLegacyMax = false;
            try
            {
                string raw;
                if ((raw = ReadRawCfgValue(cfg, "Spacing 间距", "VerticalEvenSpacing")) != null)
                {
                    bool b;
                    float f;
                    if (bool.TryParse(raw, out b)) { legacyThin = b; }
                    else if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out f)) { legacyThin = f != 0f; }
                }
                float om, oM;
                if (TryGetRawCfgFloat(cfg, "Spacing 间距", "VerticalMinCells", out om)) { legacyMin = om; }
                if (TryGetRawCfgFloat(cfg, "Spacing 间距", "VerticalMaxCells", out oM)) { legacyMax = oM; hasLegacyMax = true; }
            }
            catch { }
            VerticalThin = cfg.Bind(
                "Spacing 间距", "VerticalThin", legacyThin,
                "垂直抽稀传送带（默认开启）：**斜坡带和垂直带都生效**。\n" +
                "<斜坡带>：沿原版路径按弧长均分抽稀（每节 1.5~1.8 格，等长等爬升、带面不扭曲）。\n" +
                "<纯竖直>（X/Y 相同只有 Z 不同）：利用游戏「≤1.5 格高度差直接连接」的机制 ——\n" +
                "在后置补丁把高度差均分成 ≤ VerticalThinMaxCells（默认 1.45）格的节，\n" +
                "X/Y 完全不变、只有 Z 变化，每一段都被游戏直接连接 → Z 轴抽稀生效。\n" +
                "Auto-thinning for climbing belts, BOTH slope and vertical (on by default).");
            VerticalThinMinCells = cfg.Bind(
                "Spacing 间距", "VerticalThinMinCells", legacyMin,
                new ConfigDescription(
                    "垂直抽稀（斜坡带）的每节最小长度（单位：当地格）。\n" +
                    "Min per-segment length (local cells) for vertical thinning.",
                    new AcceptableValueRange<float>(1f, 10f)));
            VerticalThinMaxCells = cfg.Bind(
                "Spacing 间距", "VerticalThinMaxCells",
                hasLegacyMax ? Mathf.Clamp(legacyMax, 0.5f, 1.49f) : 1.45f,
                new ConfigDescription(
                    "垂直抽稀（Z 轴）的每节最大高度（单位：格）。游戏本体对 ≤1.5 格的 Z 轴高度差\n" +
                    "会「直接连接」，所以默认 1.45（略低于阈值）—— 每节都不超过它，整条竖直带\n" +
                    "全部按直接连接搭建，实现 X/Y 不变、只变 Z 的抽稀。不要改到 1.5 及以上。\n" +
                    "Max per-segment height (cells) for Z-axis thinning; keep below the game's 1.5 direct-connect threshold.",
                    new AcceptableValueRange<float>(0.5f, 1.49f)));
            ForceConnectTooClose = cfg.Bind(
                "Spacing 间距", "ForceConnectTooClose", true,
                "强制连接（默认开启，随 F9 总开关关闭而同步失效）：两端传送带距离 <0.4 m 时，游戏会判「太近了」并拒绝连接；\n" +
                "开启后无视该限制，把两端的传送带强制接起来。其它错误（碰撞、占用等）仍正常拦截。\n" +
                "Force-connect belts even when the game rejects them as TooClose (<0.4 m).");
            ExtendReach = cfg.Bind(
                "Spacing 间距", "ExtendReach", true,
                "远距离延伸（默认开启，随 F9 总开关关闭而同步失效）：原版网格行走最多 256 点，1 格间距约 322m 就到顶，\n" +
                "更远的传送带拖不到、连不上。开启后从已行走路径末端沿大圆自动延伸\n" +
                "（间距 = 当前分带 1.6~1.8 格，绝不产生超过合法长度的节），最远可达约 580m ——\n" +
                "配合 ForceConnectTooClose，只要两端有传送带就能连上。\n" +
                "Extend the drag reach up to ~580 m (vanilla caps at ~322 m).");
            EnableFlatten = cfg.Bind(
                "Flatten 自动拉平", "Enable", false,
                "自动拉平（默认关闭）。原版竖直带本来就是平直的，本模组去改它的 tilt/朝向\n" +
                "反而会把竖直带弄成歪歪扭扭的，所以默认关闭；需要时可自行开启。\n" +
                "Auto flatten (OFF by default: vanilla vertical belts are already straight).");
            ClearTilt = cfg.Bind(
                "Flatten 自动拉平", "ClearTilt", true,
                "清除传送带倾角(tilt)，带面始终水平，不会翻转扭曲。\nClear belt tilt so the belt surface stays flat.");
            VerticalAngleTolerance = cfg.Bind(
                "Flatten 自动拉平", "VerticalAngleTolerance", 15.0f,
                new ConfigDescription(
                    "判定「竖直方向拉带」的两端水平偏角容差（度）。默认 15°，即两端水平偏一点也算竖直，\n" +
                    "会被拉成一条笔直的竖带（高度层不变、两端位置不变，所以连接不会被破坏）。\n" +
                    "Angle tolerance (degrees) to treat the run as vertical and straighten it.",
                    new AcceptableValueRange<float>(0f, 90f)));
            VerticalMinHeightCells = cfg.Bind(
                "Flatten 自动拉平", "VerticalMinHeightCells", 0.5f,
                new ConfigDescription(
                    "判定竖直连接所需的最小高度差（单位：高度层，1 层 = 1.3333 m）。\nMinimum height difference in altitude levels.",
                    new AcceptableValueRange<float>(0f, 10f)));

            Migrate(cfg, hadVersionMarker);
        }

        /// <summary>
        /// 1.0.4 之前默认是「赤道 1.6 格 → 极区 1.8 格」，方向反了；
        /// 现在改成「赤道 1.8 格 → 极区 1.6 格」。这里把老配置自动换算过来。
        /// </summary>
        // 4.2.72：方向校正的引入版本。只有来源于此版本之前的配置才需要翻转
        // （依据：本方法注释与 1.0.4 的历史说明——该次改动才把默认方向反过来）。
        private static readonly System.Version DirectionalFixIntroducedVersion = new System.Version(1, 0, 4);

        private static void Migrate(ConfigFile cfg, bool hadVersionMarker)
        {
            // 文件里没有标记行 = 旧版本配置（1.0.4 之前），必须执行一次迁移；
            // 只看 Value 无法区分“缺标记”和“已是当前版”（Bind 缺省值就是当前版本号）。
            if (hadVersionMarker && VersionMarker.Value == ConfigVersion) { return; }

            // 4.2.72：原实现只看「当前值是否恰为 1.6/1.8」而不校验来源版本，
            // 于是任何后续版本升级都会把用户自己设成 1.6/1.8 的值静默翻转。
            // 现在先判来源版本：仅当「来源缺失 / 解析失败 / 来源 < 1.0.4」时才做方向校正，
            // 否则视为用户本意直接跳到写标记。
            // 4.3.5：来源版本不能再从磁盘重读——BepInEx 的 Bind 在 SaveOnConfigSet（默认 true）
            // 下绑定新键会立即 Save()：上面 Bind VersionMarker 时已把当前版本号写进磁盘，
            // 这里重读永远得到当前版 → 真正的老配置（无标记、1.6/1.8 反向）永远不做方向校正。
            // 改用两个 Bind 之前就固定的事实来源：hadVersionMarker（Bind 前读盘原文）+
            // VersionMarker.Value（Bind 时从原文件采纳的旧标记值；缺标记时它是默认当前版，
            // 但那种情况 hadVersionMarker=false 已判定为老配置，不会走到解析分支）。
            bool needDirectionalFix = true;
            if (hadVersionMarker)
            {
                System.Version srcVersion;
                string rawSource = VersionMarker.Value;
                if (!string.IsNullOrEmpty(rawSource)
                    && System.Version.TryParse(rawSource.Trim(), out srcVersion)
                    && srcVersion.CompareTo(DirectionalFixIntroducedVersion) >= 0)
                {
                    needDirectionalFix = false;   // 已是校正后的版本，1.6/1.8 是用户自己设的
                }
            }

            bool oldPair = needDirectionalFix
                        && Mathf.Abs(EquatorBandCells.Value - 1.6f) < 0.001f
                        && Mathf.Abs(PolarBandCells.Value - 1.8f) < 0.001f;
            if (oldPair)
            {
                EquatorBandCells.Value = 1.8f;
                PolarBandCells.Value = 1.6f;
                Plugin.LogInfo("[TropicBeltSpacing] 已把间距方向校正为：赤道带 1.8 格 → 极区带 1.6 格" +
                               "（原配置 1.6/1.8 是反的）。");
            }
            VersionMarker.Value = ConfigVersion;
            cfg.Save();
        }

        /// <summary>
        /// 从 cfg 文件原文里读取某个键的原始值（含本版本不再 Bind 的“孤儿键”）。
        /// 这套 BepInEx 5.4.17 的 OrphanedEntries getter 是 private，公开 API
        /// （TryGetEntry）只能查到已 Bind 的条目，所以老键只能读原文。
        /// </summary>
        private static string ReadRawCfgValue(ConfigFile cfg, string section, string key)
        {
            try
            {
                string path = cfg.ConfigFilePath;
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) { return null; }
                string[] lines = System.IO.File.ReadAllLines(path);
                bool inSection = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length >= 2 && line.StartsWith("[") && line.EndsWith("]"))
                    {
                        inSection = line.Substring(1, line.Length - 2).Trim() == section;
                        continue;
                    }
                    if (!inSection || line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) { continue; }
                    int eq = line.IndexOf('=');
                    if (eq <= 0) { continue; }
                    if (line.Substring(0, eq).Trim() == key) { return line.Substring(eq + 1).Trim(); }
                }
            }
            catch { }
            return null;
        }

        private static bool HasRawCfgValue(ConfigFile cfg, string section, string key)
        {
            return ReadRawCfgValue(cfg, section, key) != null;
        }

        private static bool TryGetRawCfgFloat(ConfigFile cfg, string section, string key, out float value)
        {
            value = 0f;
            string raw = ReadRawCfgValue(cfg, section, key);
            if (raw == null) { return false; }
            float f;
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out f)) { value = f; return true; }
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out f)) { value = f; return true; }
            return false;
        }

        internal static void Save()
        {
            if (File != null)
            {
                File.Save();
            }
        }

        /// <summary>面板里改过值之后重新读一遍派生数据。</summary>
        internal static void ApplyChanges()
        {
            TropicBands.Reload(BandLatitudes.Value, SpacingPerBand.Value,
                EquatorBandCells.Value, PolarBandCells.Value);
            Save();
        }
    }
}
