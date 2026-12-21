using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 合并版新增功能（妙妙工具箱）：
    ///   1. 建筑无碰撞摆放 —— 摆放建筑时忽略碰撞体积（清掉 Collide/Occupied/Covered 条件位）。
    ///      气泡提示：无碰撞【开】 / 无碰撞【关】。
    ///      快捷键默认 Alt+W，cfg 与「妙妙蓝图工具箱」UI 均可修改。
    ///   2. 隐藏建筑模型显示 —— 快捷键循环三个模式：隐藏建筑 → 隐藏爪子 → 显示全部；
    ///      隐藏时传送带、矿脉、植被等照常显示，「隐藏爪子」档连爪子（分拣器）一起隐藏；
    ///      气泡提示以「隐藏建筑 隐藏爪子 显示全部」三标签显示并【】标出当前档。
    ///      快捷键默认 Alt+A，cfg 与 UI 均可修改。
    ///
    /// 实现说明：
    ///   - 无碰撞：对 5 个建造工具（Click/Inserter/Path/BlueprintPaste/Addon）的
    ///     CheckBuildConditions 做后置补丁，把每个预览 condition 里的碰撞位清零；
    ///     清位后若全部条件为 Ok 则放行结果。
    ///   - 隐藏建筑：对 ObjectRenderer.Render 做前置补丁。GPU 实例化渲染按“模型原型”
    ///     分批（objectRenderers[]），每个批带 objectDesc(PrefabDesc) 与 objectTypes；
    ///     只跳过「类型=Entity 且非传送带、非爪子」的批次。无需记录任何状态，
    ///     换星球 / 工厂重建都自动保持一致，关闭后立即全部恢复显示。
    /// </summary>
    internal static class BuildFeatures
    {
        // ---------------- 配置（放在 DSPBlueprintOffset.cfg，UI 可改快捷键） ----------------
        internal static ConfigEntry<bool> NoCollideEnable;    // 无碰撞摆放 总开关（游戏内 Alt+W 切换并写回；含机甲无碰撞）
        internal static ConfigEntry<string> NoCollideHotkey;  // 无碰撞摆放 快捷键
        internal static ConfigEntry<bool> HideEnable;         // 隐藏建筑 总开关（游戏内 Alt+A 切换并写回）
        internal static ConfigEntry<string> HideHotkey;       // 隐藏建筑 快捷键
        internal static ConfigEntry<bool> HideAlsoInserter;   // 隐藏建筑时是否同时隐藏爪子（默认否）
        internal static ConfigEntry<bool> BeltKeepHeightEnable; // 拉传送带时按住 Shift 保持当前高度（默认开）
        internal static ConfigEntry<bool> CompassEnable;      // 星球缩略图指北针（默认开）
        internal static ConfigEntry<string> CompassHotkey;    // 星球缩略图指北针 快捷键
        internal static ConfigEntry<int> CompassCfgVersion;   // 指北针配置迁移标记
        internal static ConfigEntry<bool> CompassFlip;        // 指北针方向翻转（若指向反了可手动切换）
        internal static ConfigEntry<bool> CompassDebug;       // 指北针调试显示（叠加 P/+Y/-Y 标记与坐标）
        internal static ConfigEntry<bool> PowerDisplayEnable; // 星球电力实时显示（小地图左下角 发电/耗电，默认开）
        internal static ConfigEntry<string> PowerDisplayHotkey; // 星球电力/统计信息显示 快捷键（独立于指北针）
        internal static ConfigEntry<int> PowerTimeLevel;      // 收藏夹行统计时间档：0=1分钟 1=10分钟 2=1小时 3=10小时 4=100小时 5=总计
        internal static ConfigEntry<bool> ToolboxButtonEnable; // 星球卡片右下角「妙」字圆按钮（点击开关工具箱，默认开）
        internal static ConfigEntry<string> HoverBuildHotkey;  // 悬浮传送带 快捷键
        internal static ConfigEntry<bool> BuilderModeEnable;  // 建造师模式（免费建造，默认关）
        internal static ConfigEntry<bool> BeltCutEnable;      // 传送带切割（悬停按 Alt+X 断开，默认开）
        internal static ConfigEntry<string> BeltCutHotkey;    // 传送带切割 快捷键
        internal static ConfigEntry<int> BeltCutCfgVersion;   // 切割配置迁移标记

        internal static KeyCode ncMain = KeyCode.W;
        internal static KeyCode[] ncMods = new KeyCode[] { KeyCode.LeftAlt };
        internal static KeyCode hbMain = KeyCode.A;
        internal static KeyCode[] hbMods = new KeyCode[] { KeyCode.LeftAlt };
        internal static KeyCode cpMain = KeyCode.N;
        internal static KeyCode[] cpMods = new KeyCode[] { KeyCode.LeftAlt };
        internal static KeyCode pdMain = KeyCode.M;
        internal static KeyCode[] pdMods = new KeyCode[] { KeyCode.LeftAlt };
        internal static KeyCode bcMain = KeyCode.X;
        internal static KeyCode[] bcMods = new KeyCode[] { KeyCode.LeftAlt };
        internal static KeyCode hbbMain = KeyCode.V;
        internal static KeyCode[] hbbMods = new KeyCode[] { KeyCode.LeftAlt };

        private const string NcDefaultHotkey = "LeftAlt + W";
        private const string HbDefaultHotkey = "LeftAlt + A";
        private const string CpDefaultHotkey = "LeftAlt + N";
        private const string PdDefaultHotkey = "LeftAlt + M";
        private const string BcDefaultHotkey = "LeftAlt + X";
        private const string HbbDefaultHotkey = "LeftAlt + V";

        /// <summary>热键切换时抑制 SettingChanged 的气泡，避免同一开关弹两次。</summary>
        private static bool _suppressTip;
        /// <summary>首次 TickKeys 的自诊断日志（确认监听已启动与解析出的快捷键）。</summary>
        private static bool _tickLogged;

        // 注意：EBuildCondition 是顺序枚举（Ok=0, NotEnoughItem=2, Collide=34, Occupied=35,
        // Covered=36, OutOfReach=37 ...），游戏对 condition 是单值赋值 —— 不能用位掩码方式
        // 批量清除碰撞条件（34|35|36=39 会误伤其它条件），必须按值相等比较（见 NoCollide 后置）。

        internal static void Init(ConfigFile cfg)
        {
            NoCollideEnable = cfg.Bind("无碰撞/NoCollide", "启用无碰撞摆放", false,
                "开启后摆放建筑时忽略碰撞体积（可以重叠放置），机甲行走时同样无视建筑碰撞（可穿过建筑）。游戏内按快捷键切换（默认 Alt+W），切换后自动写回本 cfg。");
            NoCollideHotkey = cfg.Bind("无碰撞/NoCollide", "快捷键", NcDefaultHotkey,
                "切换无碰撞摆放的快捷键。键名用 KeyCode 枚举名、+ 分隔、顺序随意，必须有且只有一个主键。示例：LeftAlt + W");
            HideEnable = cfg.Bind("隐藏建筑/HideBuildings", "启用隐藏建筑", false,
                "隐藏所有建筑模型显示（只隐藏建筑；传送带、矿脉、植被照常显示）。游戏内按快捷键循环切换三个模式：隐藏建筑 → 隐藏爪子 → 显示全部（默认 Alt+A），切换后自动写回本 cfg。");
            HideHotkey = cfg.Bind("隐藏建筑/HideBuildings", "快捷键", HbDefaultHotkey,
                "循环切换 隐藏建筑/隐藏爪子/显示全部 三个模式的快捷键。格式同上。示例：LeftAlt + A");
            HideAlsoInserter = cfg.Bind("隐藏建筑/HideBuildings", "同时隐藏爪子", false,
                "配合「启用隐藏建筑」使用：开启后隐藏建筑时连爪子/分拣器一起隐藏（对应快捷键循环的第二档「隐藏爪子」）。游戏内也可在工具窗口「快捷键修改」页勾选。");
            BeltKeepHeightEnable = cfg.Bind("传送带/Belt", "拉带时按Shift保持高度", true,
                "拉传送带时按住 Shift 键不松：整条传送带保持在起点的高度（水平拉，不随地形起伏）；松开 Shift 恢复原版贴地行为。可在工具窗口「快捷键修改」页开关。");
            CompassEnable = cfg.Bind("指北针/Compass", "启用指北针", true,
                "开启后在左下角星球缩略图上显示紫色 N 指北针（箭头+N 字，随视角实时旋转，标记星球北极方向）。游戏内按快捷键切换（默认 Alt+N），切换后自动写回本 cfg。");
            CompassHotkey = cfg.Bind("指北针/Compass", "快捷键", CpDefaultHotkey,
                "切换星球指北针的快捷键（独立于统计信息显示）。格式同上。示例：LeftAlt + N");
            PowerDisplayHotkey = cfg.Bind("电力显示/PowerDisplay", "快捷键", PdDefaultHotkey,
                "切换星球电力/统计信息显示（发电性能/实时耗电数字/收藏夹筛选行）的快捷键（独立于指北针）。格式同上。示例：LeftAlt + M");
            CompassCfgVersion = cfg.Bind("指北针/Compass", "配置版本", 0,
                "内部迁移标记，不需要手动改。");
            CompassFlip = cfg.Bind("指北针/Compass", "方向翻转", false,
                "若指北针指向南极了，勾选本项即可反转 180°（cfg 修改后立即生效）。");
            CompassDebug = cfg.Bind("指北针/Compass", "调试显示", false,
                "在小地图上叠加调试标记：P=玩家投影点（应与白色玩家点重合）、+Y/-Y=行星本地系两极投影。用于校准指北针方向。");
            PowerDisplayEnable = cfg.Bind("电力显示/PowerDisplay", "启用电力显示", true,
                "开启后在左下角小地图（星球卡片）的左下角显示当前星球的实时电力数据：发电性能（青色，同统计面板）/ 实时耗电（橙色，电网当下实际送达的耗电）。默认快捷键（Alt+M）与指北针同开同关，也可在工具窗口「快捷键修改」页单独开关。");
            PowerTimeLevel = cfg.Bind("电力显示/PowerDisplay", "统计时间档", 0,
                "收藏夹行的统计时间档：0=1分钟，1=10分钟，2=1小时，3=10小时，4=100小时，5=总计。显示中的时间选项卡可即时切换并写回本 cfg。（统计范围已改为与游戏统计面板的选项动态同步，不再走本 cfg）");
            ToolboxButtonEnable = cfg.Bind("工具箱按钮/ToolboxButton", "启用工具箱按钮", true,
                "在星球卡片右侧边缘（季节倒计时文字旁）显示一个圆形「妙」字按钮（风格同卡片圆形图标），点击即可开关工具箱窗口（与 Alt+5 等效）。");
            HoverBuildHotkey = cfg.Bind("悬浮传送带/HoverBuild", "快捷键", HbbDefaultHotkey,
                "手持传送带悬停另一格传送带时触发：弹出窗口输入 Z 偏移（格，可正负），在悬停带上生成一格手持同等级的悬浮传送带，完全免料。格式同上。示例：LeftAlt + V");
            BeltCutEnable = cfg.Bind("切割/BeltCut", "启用传送带切割", true,
                "开启后将鼠标悬停在传送带上按快捷键，即可断开该传送带与前后两段的连接（物品在此堆积，前后两截独立运转）。游戏内按快捷键触发（默认 Alt+X），可在工具窗口「快捷键修改」页修改快捷键或开关。");
            BeltCutHotkey = cfg.Bind("切割/BeltCut", "快捷键", BcDefaultHotkey,
                "切割悬停传送带的快捷键。格式同上。示例：LeftAlt + X");
            BeltCutCfgVersion = cfg.Bind("切割/BeltCut", "配置版本", 0,
                "内部迁移标记，不需要手动改。");
            if (BeltCutCfgVersion.Value < 1)
            {
                // 1.7.0 旧默认是关闭：一次性迁移为「默认开启」
                BeltCutEnable.Value = true;
                BeltCutCfgVersion.Value = 1;
            }
            BuilderModeEnable = cfg.Bind("建造/Build", "建造师模式", false,
                "开启后建造免费：开启期间背包数量判定接管为 888（物品不足检查全部放行，背包为空也能建造），实际不消耗、不改动背包物品；底部建造栏数量恒显示 888。关闭后恢复原版背包判定。游戏内可在工具窗口「快捷键修改」页开关。");
            if (CompassCfgVersion.Value < 1)
            {
                // 1.4.0 旧默认是关闭：一次性迁移为「默认开启」（之后用户手动关闭不会再被改动）
                CompassEnable.Value = true;
                CompassCfgVersion.Value = 1;
            }
            if (CompassCfgVersion.Value < 2)
            {
                // 2.19.6 起默认快捷键从 LeftAlt + N 改为 LeftAlt + M（2.19.11 又拆分回独立键位，见 v3）：
                // 仅当 cfg 仍是旧默认值（用户未自定义过）时才自动迁移，避免覆盖用户自定义键位
                if (CompassHotkey != null && string.Equals(CompassHotkey.Value, "LeftAlt + N", StringComparison.OrdinalIgnoreCase))
                {
                    CompassHotkey.Value = "LeftAlt + M";
                }
                CompassCfgVersion.Value = 2;
            }
            if (CompassCfgVersion.Value < 3)
            {
                // 2.19.11 起指北针与统计信息显示拆分为两个独立快捷键：
                //   指北针回到默认 LeftAlt + N；统计信息显示改用新条目
                //   「电力显示/PowerDisplay.快捷键」（默认 LeftAlt + M，独立开关）。
                // 仅当当前值正是 v2 迁移产物/旧默认（用户未自定义）时才回改，不覆盖自定义键位。
                if (CompassHotkey != null && (string.Equals(CompassHotkey.Value, "LeftAlt + M", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(CompassHotkey.Value, "LeftAlt + N", StringComparison.OrdinalIgnoreCase)))
                {
                    CompassHotkey.Value = CpDefaultHotkey;         // LeftAlt + N
                }
                CompassCfgVersion.Value = 3;
            }
            VeinBurierFeature.Init(cfg);
            InserterAdvance.Init(cfg);
            InstantBuildFeature.Init(cfg);

            // 开关气泡提示：在 cfg 编辑器（r2modman 等）里改动也会立刻弹气泡；
            // 热键切换路径用 _suppressTip 抑制，由 TickKeys 自己弹带更详细文案的气泡
            NoCollideEnable.SettingChanged += OnEnableSettingChanged;
            HideEnable.SettingChanged += OnEnableSettingChanged;
            BuilderModeEnable.SettingChanged += OnEnableSettingChanged;

            ParseHotkeys();
        }

        /// <summary>分拣器伸入当前是否开启（UI 开关读取）。</summary>
        internal static bool InserterAdvanceOn
        {
            get { return InserterAdvance.Enable != null && InserterAdvance.Enable.Value; }
        }

        /// <summary>UI「分拣器伸入」开关回调：写回 cfg 并气泡提示。</summary>
        internal static void SetInserterAdvance(bool value)
        {
            try
            {
                if (InserterAdvance.Enable == null || InserterAdvance.Enable.Value == value) { return; }
                InserterAdvance.Enable.Value = value;
                SaveQuiet();
                string msg = value
                    ? L10n.T(
                        "分拣器伸入：已开启（连建筑时按住 " + (InserterAdvance.Hotkey != null ? InserterAdvance.Hotkey.Value : "LeftCtrl") + " 生效）",
                        "Sorter advance: ON (hold " + (InserterAdvance.Hotkey != null ? InserterAdvance.Hotkey.Value : "LeftCtrl") + " while connecting)")
                    : L10n.T("分拣器伸入：已关闭", "Sorter advance: OFF");
                try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
            }
            catch { }
        }

        /// <summary>两个「启用」开关被外部改动（cfg 编辑器）时弹出气泡提示。</summary>
        private static void OnEnableSettingChanged(object sender, EventArgs e)
        {
            if (_suppressTip) { return; }
            try
            {
                ConfigEntry<bool> ce = sender as ConfigEntry<bool>;
                if (ce == null) { return; }
                string msg;
                if (ce == NoCollideEnable)
                {
                    // 横幅方案：cfg 编辑器里改动同样由常驻横幅呈现
                    FeatureBanner.RefreshNow();
                    return;
                }
                else if (ce == BuilderModeEnable)
                {
                    msg = BuilderModeTipText();
                }
                else
                {
                    // 隐藏建筑（含 HideAlsoInserter 等其它 bool 开关走这）：刷新横幅
                    FeatureBanner.RefreshNow();
                    return;
                }
                try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
            }
            catch
            {
                // 气泡提示失败不影响功能
            }
        }

        /// <summary>隐藏建筑三个模式的标签（气泡提示按此顺序排列，【】标出当前模式）。</summary>
        internal static string[] HideModeLabels
        {
            get
            {
                return L10n.IsChinese
                    ? new[] { "隐藏建筑", "隐藏爪子", "显示全部" }
                    : new[] { "Hide buildings", "Hide sorters", "Show all" };
            }
        }

        /// <summary>无碰撞摆放的气泡文案：开 →「无碰撞【开】」，关 →「无碰撞【关】」。</summary>
        private static string NoCollideTipText()
        {
            bool on = NoCollideEnable != null && NoCollideEnable.Value;
            return L10n.IsChinese
                ? (on ? "无碰撞【开】" : "无碰撞【关】")
                : (on ? "No collision [ON]" : "No collision [OFF]");
        }

        /// <summary>建造师模式的气泡文案：开 →「建造师模式【开启】」，关 →「建造师模式【关闭】」。</summary>
        private static string BuilderModeTipText()
        {
            bool on = BuilderModeEnable != null && BuilderModeEnable.Value;
            return L10n.IsChinese
                ? (on ? "建造师模式【开启】" : "建造师模式【关闭】")
                : (on ? "Builder mode [ON]" : "Builder mode [OFF]");
        }

        /// <summary>隐藏建筑当前模式：0=隐藏建筑，1=隐藏爪子（建筑+爪子都隐藏），2=显示全部（由两个 cfg 布尔值推导）。</summary>
        internal static int HideModeIndex()
        {
            if (HideEnable == null || !HideEnable.Value) { return 2; }
            return (HideAlsoInserter != null && HideAlsoInserter.Value) ? 1 : 0;
        }

        /// <summary>隐藏建筑模式的气泡文案：只显示当前档（【】内为当前模式名），不显示其它内容。
        /// 快捷键每按一次循环：隐藏建筑 → 隐藏爪子 → 显示全部 → 隐藏建筑。</summary>
        private static string HideTipText()
        {
            int m = HideModeIndex();
            if (m < 0 || m >= HideModeLabels.Length) { m = 0; }
            string label = HideModeLabels[m];
            return L10n.IsChinese ? "【" + label + "】" : "[" + label + "]";
        }

        /// <summary>解析两个快捷键（严格校验，非法时退回默认值并打警告——cfg 手编错误不再静默）。</summary>
        internal static void ParseHotkeys()
        {
            KeyCode main;
            KeyCode[] mods;
            if (DSPMiaoToolbox.HotkeyHub.TryParse(NoCollideHotkey != null ? NoCollideHotkey.Value : null, out main, out mods))
            {
                ncMain = main; ncMods = mods ?? new KeyCode[0];
            }
            else
            {
                WarnBadHotkey("无碰撞摆放", NoCollideHotkey != null ? NoCollideHotkey.Value : null, KeyCode.W, KeyCode.LeftAlt);
                ncMain = KeyCode.W; ncMods = new KeyCode[] { KeyCode.LeftAlt };
            }

            if (DSPMiaoToolbox.HotkeyHub.TryParse(HideHotkey != null ? HideHotkey.Value : null, out main, out mods))
            {
                hbMain = main; hbMods = mods ?? new KeyCode[0];
            }
            else
            {
                WarnBadHotkey("隐藏建筑", HideHotkey != null ? HideHotkey.Value : null, KeyCode.A, KeyCode.LeftAlt);
                hbMain = KeyCode.A; hbMods = new KeyCode[] { KeyCode.LeftAlt };
            }

            if (DSPMiaoToolbox.HotkeyHub.TryParse(CompassHotkey != null ? CompassHotkey.Value : null, out main, out mods))
            {
                cpMain = main; cpMods = mods ?? new KeyCode[0];
            }
            else
            {
                WarnBadHotkey("星球指北针", CompassHotkey != null ? CompassHotkey.Value : null, KeyCode.N, KeyCode.LeftAlt);
                cpMain = KeyCode.N; cpMods = new KeyCode[] { KeyCode.LeftAlt };
            }

            if (DSPMiaoToolbox.HotkeyHub.TryParse(PowerDisplayHotkey != null ? PowerDisplayHotkey.Value : null, out main, out mods))
            {
                pdMain = main; pdMods = mods ?? new KeyCode[0];
            }
            else
            {
                WarnBadHotkey("统计信息显示", PowerDisplayHotkey != null ? PowerDisplayHotkey.Value : null, KeyCode.M, KeyCode.LeftAlt);
                pdMain = KeyCode.M; pdMods = new KeyCode[] { KeyCode.LeftAlt };
            }

            if (DSPMiaoToolbox.HotkeyHub.TryParse(BeltCutHotkey != null ? BeltCutHotkey.Value : null, out main, out mods))
            {
                bcMain = main; bcMods = mods ?? new KeyCode[0];
            }
            else
            {
                WarnBadHotkey("传送带切割", BeltCutHotkey != null ? BeltCutHotkey.Value : null, KeyCode.X, KeyCode.LeftAlt);
                bcMain = KeyCode.X; bcMods = new KeyCode[] { KeyCode.LeftAlt };
            }

            if (DSPMiaoToolbox.HotkeyHub.TryParse(HoverBuildHotkey != null ? HoverBuildHotkey.Value : null, out main, out mods))
            {
                hbbMain = main; hbbMods = mods ?? new KeyCode[0];
            }
            else
            {
                WarnBadHotkey("悬浮传送带", HoverBuildHotkey != null ? HoverBuildHotkey.Value : null, KeyCode.V, KeyCode.LeftAlt);
                hbbMain = KeyCode.V; hbbMods = new KeyCode[] { KeyCode.LeftAlt };
            }
        }

        /// <summary>快捷键 cfg 解析失败警告（原文 + 回退默认键，一次一眼可见）。</summary>
        private static void WarnBadHotkey(string name, string raw, KeyCode defMain, KeyCode defMod)
        {
            try
            {
                UnityEngine.Debug.LogWarning("[DSPMiaoToolbox] 快捷键配置解析失败：" + name + " 原文=\"" + (raw ?? "") + "\"（合法格式如 \"LeftAlt + W\"），已回退默认 " + defMain + " + " + defMod);
            }
            catch { }
        }

        /// <summary>由 BlueprintOffsetPlugin.Update 调用（VFInput.inputing 早退之后）：处理三个切换键。</summary>
        internal static void TickKeys()
        {
            if (!_tickLogged)
            {
                _tickLogged = true;
                try
                {
                    BlueprintOffsetPlugin.LogToolbox(
                        "BuildFeatures 快捷键监听已启动：无碰撞摆放=" + GetHotkeyText(0) +
                        "【" + (NoCollideEnable != null && NoCollideEnable.Value ? "开" : "关") + "】；隐藏建筑模型=" +
                        GetHotkeyText(1) + "【" + (HideEnable != null && HideEnable.Value ? "开" : "关") +
                        "】；星球指北针=" + GetHotkeyText(2) +
                        "【" + (CompassEnable != null && CompassEnable.Value ? "开" : "关") + "】");
                }
                catch { }
            }

            try
            {
                // 2.23.25：主菜单/加载中不处理快捷键（与 F9 路径同守卫）——防止误按
                // 翻转无碰撞/隐藏建筑等开关并写盘，下次进游戏带着意外开启的状态。
                // 横幅在主菜单/加载中也要刷新（回主菜单时及时隐藏）——只读 cfg，无需 GameMain.data
                FeatureBanner.Tick();   // 功能状态常驻横幅（无碰撞=白 / 隐藏建筑=黄，替代一次性气泡）
                try { if (GameMain.data == null) { return; } } catch { }

                UpdateMechaCollision();
                UpdateBuilderFeatures();

                if (NoCollideEnable != null && KeyDownWithMods(ncMain, ncMods))
                {
                    bool next = !NoCollideEnable.Value;
                    _suppressTip = true;
                    try { NoCollideEnable.Value = next; } finally { _suppressTip = false; }
                    SaveQuiet();
                    // 横幅方案：状态变化由常驻横幅即时呈现，不再弹一次性气泡
                    FeatureBanner.RefreshNow();
                    BlueprintOffsetPlugin.LogToolbox("[BF] 无碰撞摆放切换为 " + (next ? "开" : "关"));
                }

                if (HideEnable != null && KeyDownWithMods(hbMain, hbMods))
                {
                    // 三态循环：隐藏建筑 → 隐藏爪子 → 显示全部 → 隐藏建筑
                    // （模式仍存回原来的两个 cfg 布尔值：启用隐藏建筑 / 同时隐藏爪子，旧配置完全兼容）
                    // 档位映射：0=隐藏建筑(启用=true,爪子=false) 1=隐藏爪子(启用=true,爪子=true) 2=显示全部(启用=false)
                    int next = (HideModeIndex() + 1) % HideModeLabels.Length;
                    _suppressTip = true;
                    try
                    {
                        // 修复 1.7.17 及之前版本：误写成 next != 0，导致第一档「隐藏建筑」被写成关闭，
                        // 开关永远停在「显示全部」档、模型永不隐藏。
                        HideEnable.Value = next != 2;
                        // 第二档「隐藏爪子」= 建筑与爪子一起隐藏 → 同时隐藏爪子 = (next == 1)
                        if (HideAlsoInserter != null) { HideAlsoInserter.Value = next == 1; }
                    }
                    finally { _suppressTip = false; }
                    SaveQuiet();
                    // 横幅方案：档位变化由常驻横幅即时呈现，不再弹一次性气泡
                    FeatureBanner.RefreshNow();
                    BlueprintOffsetPlugin.LogToolbox("[BF] 隐藏建筑模型切换为 " + HideModeLabels[next]);
                }

                if (CompassEnable != null && KeyDownWithMods(cpMain, cpMods))
                {
                    // 指北针独立快捷键（统计信息显示用另一个独立快捷键，见下）
                    bool next = !CompassEnable.Value;
                    _suppressTip = true;
                    try { CompassEnable.Value = next; } finally { _suppressTip = false; }
                    SaveQuiet();
                    string msg = next
                        ? L10n.T("星球指北针：已开启", "Planet compass: ON")
                        : L10n.T("星球指北针：已关闭", "Planet compass: OFF");
                    try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
                    BlueprintOffsetPlugin.LogToolbox("[BF] 指北针切换为 " + (next ? "开" : "关"));
                }

                if (PowerDisplayEnable != null && KeyDownWithMods(pdMain, pdMods))
                {
                    // 星球电力/统计信息显示独立快捷键（发电/耗电数字 + 收藏夹筛选行）
                    bool next = !PowerDisplayEnable.Value;
                    _suppressTip = true;
                    try { PowerDisplayEnable.Value = next; } finally { _suppressTip = false; }
                    SaveQuiet();
                    string msg = next
                        ? L10n.T("统计信息：开", "Stats overlay: ON")
                        : L10n.T("统计信息：关", "Stats overlay: OFF");
                    try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
                    BlueprintOffsetPlugin.LogToolbox("[BF] 统计信息显示切换为 " + (next ? "开" : "关"));
                }

                if (BeltCutEnable != null && BeltCutEnable.Value && KeyDownWithMods(bcMain, bcMods))
                {
                    TryCutHoveredBelt();
                }

                // 一键填埋/恢复矿脉（原独立模组 PlanetVeinBurier 合并版，Ctrl+Shift+M）
                VeinBurierFeature.Tick();
            }
            catch
            {
                // 快捷键处理不允许影响游戏
            }
        }

        // ---------------- 建造师模式 / 立即建造完成（原版沙盒机制驱动） ----------------

        /// <summary>建筑师模式下底部建造栏（UIBuildMenu）数量恒显示的文本。</summary>
        internal const string BuilderBarCountText = "888";

        /// <summary>建筑师模式“接管背包”期间，背包数量查询视为的数量（888）。</summary>
        internal const int BuilderTakeOverCount = 888;

        /// <summary>建造师模式当前是否开启（补丁前置里频繁使用）。</summary>
        internal static bool BuilderModeOn
        {
            get { return BuilderModeEnable != null && BuilderModeEnable.Value; }
        }

        private static bool _tmpRefInit;
        private static AccessTools.FieldRef<BuildTool, StorageComponent> _tmpPackageRef;

        /// <summary>BuildTool.tmpPackage 是私有字段，用 Harmony 的 FieldRef 快速读写（懒初始化）。</summary>
        private static AccessTools.FieldRef<BuildTool, StorageComponent> TmpPackageRef
        {
            get
            {
                if (!_tmpRefInit)
                {
                    _tmpRefInit = true;
                    try { _tmpPackageRef = AccessTools.FieldRefAccess<BuildTool, StorageComponent>("tmpPackage"); }
                    catch { _tmpPackageRef = null; }
                }
                return _tmpPackageRef;
            }
        }

        /// <summary>
        /// 判定一个 StorageComponent 是否可以按“玩家背包”处理（建造师模式免扣范围）。
        /// ① 玩家背包本体 player.package；② 活动建造工具的 BuildTool.tmpPackage ——
        /// 游戏每帧从真实背包复制出来的快照（IL 逆向确认：五个建造工具的
        /// CheckBuildConditions 材料检查、地皮沙子统计都读它），不把它算进来，
        /// 背包为空时摆放预览会被打上“物品不足”红字。
        /// 其它容器（仓库/物流站等）不在此列，避免凭空复制物品。
        /// </summary>
        internal static bool IsPlayerPackage(StorageComponent storage)
        {
            try
            {
                if (storage == null) { return false; }
                if (GameMain.data == null || GameMain.data.mainPlayer == null) { return false; }
                Player p = GameMain.data.mainPlayer;
                if ((object)p.package == (object)storage) { return true; }
                try
                {
                    PlayerController c = p.controller;
                    if (c != null && c.actionBuild != null)
                    {
                        BuildTool tool = c.actionBuild.activeTool;
                        if (tool != null)
                        {
                            var refGet = TmpPackageRef;
                            if (refGet != null && (object)refGet(tool) == (object)storage) { return true; }
                        }
                    }
                }
                catch { }
                return false;
            }
            catch { return false; }
        }

        /// <summary>
        /// 由 TickKeys 每帧调用：
        ///  - 一键填埋矿脉兼容补丁的延迟挂载（与本开关无关，装载完成即止）。
        ///  - 建造师模式：免费建造全部由 Harmony 补丁实现（见 Patch_BuilderMode* 系列），
        ///    不读写 preferences。
        /// </summary>
        private static void UpdateBuilderFeatures()
        {
            try
            {
                // 一键填埋矿脉兼容补丁的延迟挂载（与本开关无关，装载完成即止）
                TryMountDeliveryCompat();

                bool bm = BuilderModeEnable != null && BuilderModeEnable.Value;

                if (!bm) { return; }
                // 建造师模式无需每帧维护：所有补丁按开关即时生效（BuilderModeOn 即时读取配置值）
            }
            catch
            {
                // 不允许影响游戏
            }
        }

        // ---------------- DeliverySlotsTweaks 兼容（延迟挂载） ----------------
        // BepInEx 的插件装载顺序不保证：实测本 mod 的 Awake 先于 DeliverySlotsTweaks 执行，
        // 那时 TypeByName("DeliverySlotsTweaks.DeliveryPackagePatch") 必然找不到（1.7.14 之前的日志可证）。
        // 因此改为每 2 秒扫描一次已加载程序集，等它装载后再挂载接管补丁（挂载一次即止，各补丁内部按开关放行）。
        private static bool _dstMounted;
        private static float _dstNextTryAt;
        private static float _dstFirstTryAt = -1f;   // 首次探测时间（-1 = 未开始；超 10 分钟放弃重试）

        /// <summary>由 BlueprintOffsetPlugin.Awake 注入的 Harmony 实例（供延迟挂载用）。</summary>
        internal static Harmony DstCompatHarmony;

        private static void TryMountDeliveryCompat()
        {
            if (_dstMounted) { return; }
            if (DstCompatHarmony == null) { return; }
            if (Time.unscaledTime < _dstNextTryAt) { return; }
            // 未安装 DeliverySlotsTweaks 时不再无限重试（每 2 秒一次的 GetAssemblies 遍历有分配开销）：
            // 模组程序集在启动时即全部加载，10 分钟内没探测到即可放弃
            if (_dstFirstTryAt < 0f) { _dstFirstTryAt = Time.unscaledTime; }
            else if (Time.unscaledTime - _dstFirstTryAt > 600f) { _dstMounted = true; return; }
            _dstNextTryAt = Time.unscaledTime + 2f;
            try
            {
                Type dstType = null;
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        // asm.GetType 不抛异常、只精确匹配全名，比 AccessTools.TypeByName（全量扫描）便宜得多
                        Type t = asm.GetType("DeliverySlotsTweaks.DeliveryPackagePatch", false);
                        if (t != null) { dstType = t; break; }
                    }
                    catch { }
                }
                if (dstType == null) { return; }

                int patched = 0;
                MethodInfo gic = AccessTools.Method(dstType, "GetItemCount", new Type[] { typeof(StorageComponent), typeof(int) });
                if (gic != null)
                {
                    DstCompatHarmony.Patch(gic, prefix: new HarmonyMethod(typeof(Patch_BuilderModeDstGic), nameof(Patch_BuilderModeDstGic.Prefix)));
                    patched++;
                }
                MethodInfo take = AccessTools.Method(dstType, "TakeItem", new Type[] { typeof(StorageComponent), typeof(int), typeof(int), typeof(int).MakeByRefType() });
                if (take != null)
                {
                    DstCompatHarmony.Patch(take, prefix: new HarmonyMethod(typeof(Patch_BuilderModeDstTakeItem), nameof(Patch_BuilderModeDstTakeItem.Prefix)));
                    patched++;
                }
                MethodInfo tail = AccessTools.Method(dstType, "TakeTailItems", new Type[] { typeof(StorageComponent), typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(bool) });
                if (tail != null)
                {
                    DstCompatHarmony.Patch(tail, prefix: new HarmonyMethod(typeof(Patch_BuilderModeDstTakeTailItems), nameof(Patch_BuilderModeDstTakeTailItems.Prefix)));
                    patched++;
                }
                _dstMounted = true;
                BlueprintOffsetPlugin.LogToolbox("[BF] 检测到 DeliverySlotsTweaks，建造师模式已接管其 GetItemCount/TakeItem/TakeTailItems 静态替换（" + patched + " 个）——点击建造栏不再误报物品不足。");
            }
            catch (Exception ex)
            {
                _dstMounted = true;   // 真实异常不再重试，避免刷日志
                BlueprintOffsetPlugin.LogToolboxWarning("[BF] DeliverySlotsTweaks 兼容补丁挂载失败（不影响其它功能）：" + ex.Message);
            }
        }

        private static bool _mechaApplied;      // 当前是否已设置机甲忽略建筑碰撞
        private static float _mechaRetryAt;     // 玩家对象未就绪时的重试时间
        private static readonly List<int> MechaAppliedLayers = new List<int>();

        /// <summary>
        /// 机甲是 Unity Rigidbody（PlayerController.rigid），行走阻挡来自身旁建筑的
        /// 实心物理碰撞体。ColliderPool.TakeCollider 的 IL 规则（已逆向确认）：
        ///   usage=Physics(0) → 实心体（isTrigger=false），按 objType 分层：
        ///     Entity 建筑 → 层 12；Vegetable → 10；Vein → 11；Prebuild → 1；
        ///     Enemy/Craft/None → 12；默认 → 0
        ///   usage=Build(1) → isTrigger=true、层 17（摆放重叠检测，不阻挡移动）
        /// 2.20.4 起参考 CheatEnabler 的 NoCollision 实现，在层忽略之外增加：
        ///   ColliderPool.instance.gameObject.SetActive(false) —— 整体关闭建筑碰撞体宿主对象
        ///   （地形碰撞体不在 ColliderPool 内，行走/跳跃/落地不受影响，不会掉出星球）。
        ///   这样层 0 杂散碰撞体（物流塔内部起跳时顶住机甲的“隐形碰撞体”）也被一并关闭。
        /// 换星球时 ColliderPool 会重建，这里周期性检查池对象状态并重新应用。
        /// </summary>
        private static void UpdateMechaCollision()
        {
            try
            {
                bool want = NoCollideEnable != null && NoCollideEnable.Value;
                if (_mechaApplied == want)
                {
                    // 状态未变也要持续跟随 ColliderPool（换星球时池对象会重建为激活状态）
                    ApplyColliderPoolState(want);
                    return;
                }
                if (Time.unscaledTime < _mechaRetryAt) { return; }
                _mechaRetryAt = Time.unscaledTime + 0.5f;

                if (GameMain.data == null || GameMain.data.mainPlayer == null) { return; }
                Player p = GameMain.data.mainPlayer;
                if (p.controller == null || p.controller.rigid == null) { return; }

                if (want)
                {
                    // 开启：采集玩家所有碰撞体所在层的快照（主体与子碰撞体可能不同层）。
                    // 关闭时按这份快照恢复——若开启期间层集合变化（子碰撞体后续激活等），
                    // 按当时记录的层逐一恢复才不会漏掉某些 playerLayer↔12 对。
                    MechaAppliedLayers.Clear();
                    Collider[] cols = p.controller.GetComponentsInChildren<Collider>(true);
                    for (int i = 0; i < cols.Length; i++)
                    {
                        int l = cols[i].gameObject.layer;
                        if (!MechaAppliedLayers.Contains(l)) { MechaAppliedLayers.Add(l); }
                    }
                    if (MechaAppliedLayers.Count == 0)
                    {
                        int l0 = p.controller.rigid.gameObject.layer;
                        if (!MechaAppliedLayers.Contains(l0)) { MechaAppliedLayers.Add(l0); }
                    }
                }
                // 关闭：直接沿用开启时记录的层快照恢复（不重新采集）

                const int EntitySolidLayer = 12;   // 实心建筑碰撞体所在层（TakeCollider IL 逆向）
                for (int i = 0; i < MechaAppliedLayers.Count; i++)
                {
                    Physics.IgnoreLayerCollision(MechaAppliedLayers[i], EntitySolidLayer, want);
                }
                _mechaApplied = want;
                ApplyColliderPoolState(want);
                BlueprintOffsetPlugin.LogToolbox("[BF] 机甲无碰撞=" + (want ? "开" : "关") +
                    "（玩家碰撞体层=[" + string.Join(",", MechaAppliedLayers) + "] ↔ 建筑实心层=12；ColliderPool 宿主=" + (want ? "关" : "开") + "）");
            }
            catch
            {
                // 失败不影响摆放无碰撞功能本身
            }
        }

        /// <summary>
        /// CheatEnabler 同款：无碰撞开启时关闭 ColliderPool 宿主 GameObject
        /// （其子物体挂载全部建筑/植被/矿脉碰撞体；地形碰撞体不在其中），
        /// 关闭无碰撞时恢复。换星球时池对象会重建，由 UpdateMechaCollision 周期检查重新应用。
        /// </summary>
        private static void ApplyColliderPoolState(bool want)
        {
            try
            {
                ColliderPool pool = ColliderPool.instance;
                if (pool == null || pool.gameObject == null) { return; }
                if (pool.gameObject.activeSelf == want)
                {
                    // 无碰撞开（want=true）→ 池应关闭；无碰撞关（want=false）→ 池应开启
                    pool.gameObject.SetActive(!want);
                }
            }
            catch
            {
                // 不影响其它功能
            }
        }

        /// <summary>UI「同时隐藏爪子」复选框回调：写回 cfg 并气泡提示。</summary>
        internal static void SetHideAlsoInserter(bool value)
        {
            try
            {
                if (HideAlsoInserter == null) { return; }
                if (HideAlsoInserter.Value == value) { return; }
                _suppressTip = true;
                try { HideAlsoInserter.Value = value; } finally { _suppressTip = false; }
                SaveQuiet();
                string msg = HideTipText();
                try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
            }
            catch { }
        }

        /// <summary>UI「拉传送带时按住 Shift 保持高度」复选框回调：写回 cfg 并气泡提示。</summary>
        internal static void SetBeltKeepHeight(bool value)
        {
            try
            {
                if (BeltKeepHeightEnable == null || BeltKeepHeightEnable.Value == value) { return; }
                BeltKeepHeightEnable.Value = value;
                SaveQuiet();
                string msg = value
                    ? L10n.T("保持传送带高度：已开启（拉带时按住 Shift）", "Belt keep-height: ON (hold Shift while dragging belts)")
                    : L10n.T("保持传送带高度：已关闭", "Belt keep-height: OFF");
                try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
            }
            catch { }
        }

        /// <summary>UI「星球指北针」开关回调：写回 cfg 并气泡提示（与 Alt+N 等效）。</summary>
        internal static void SetCompassEnable(bool value)
        {
            try
            {
                if (CompassEnable == null || CompassEnable.Value == value) { return; }
                _suppressTip = true;
                try { CompassEnable.Value = value; } finally { _suppressTip = false; }
                SaveQuiet();
                string msg = value ? L10n.T("星球指北针：已开启", "Planet compass: ON") : L10n.T("星球指北针：已关闭", "Planet compass: OFF");
                try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
            }
            catch { }
        }

        /// <summary>UI「星球电力显示」开关回调：写回 cfg 并气泡提示。</summary>
        internal static void SetPowerDisplay(bool value)
        {
            try
            {
                if (PowerDisplayEnable == null || PowerDisplayEnable.Value == value) { return; }
                _suppressTip = true;
                try { PowerDisplayEnable.Value = value; } finally { _suppressTip = false; }
                SaveQuiet();
                string msg = value
                    ? L10n.T("星球电力显示：已开启", "Stats overlay: ON")
                    : L10n.T("星球电力显示：已关闭", "Stats overlay: OFF");
                try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
            }
            catch { }
        }

        /// <summary>UI「传送带切割」开关回调：写回 cfg 并气泡提示。</summary>
        internal static void SetBeltCutEnable(bool value)
        {
            try
            {
                if (BeltCutEnable == null || BeltCutEnable.Value == value) { return; }
                BeltCutEnable.Value = value;
                SaveQuiet();
                string msg = value
                    ? L10n.T("传送带切割：已开启", "Belt cutter: ON")
                    : L10n.T("传送带切割：已关闭", "Belt cutter: OFF");
                try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
            }
            catch { }
        }

        /// <summary>UI「建造师模式」开关回调：写回 cfg 并气泡提示。</summary>
        internal static void SetBuilderMode(bool value)
        {
            try
            {
                if (BuilderModeEnable == null || BuilderModeEnable.Value == value) { return; }
                BuilderModeEnable.Value = value;
                SaveQuiet();
                string msg = BuilderModeTipText();
                try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
            }
            catch { }
        }

        internal static bool KeyDownWithMods(KeyCode main, KeyCode[] mods)
        {
            // 3.3.2 起顺序无关：主键/修饰键不分先后，凑齐当帧触发一次（HotkeyHub 统一状态机，
            // ComboTick 每帧刷新，打字门控期间也不会漏采样）
            return DSPMiaoToolbox.HotkeyHub.ComboPressed(main, mods);
        }

        /// <summary>保存回调（BlueprintOffsetPlugin.SaveQuiet）。供本文件各子功能写盘。</summary>
        internal static void SaveQuiet()
        {
            try
            {
                // 由 BlueprintOffsetPlugin 注入的保存回调（cfg 为 SaveOnConfigSet=false）
                if (SaveRequested != null) { SaveRequested(); }
            }
            catch { }
        }

        /// <summary>保存回调（BlueprintOffsetPlugin.SaveQuiet）。</summary>
        internal static Action SaveRequested;

        /// <summary>UI「快捷键设置」用：读某功能快捷键原文（which: 0=无碰撞, 1=隐藏建筑, 2=指北针, 3=传送带切割, 6=统计信息显示）。</summary>
        internal static string GetHotkeyText(int which)
        {
            try
            {
                if (which == 0) { return NoCollideHotkey != null ? NoCollideHotkey.Value : NcDefaultHotkey; }
                if (which == 1) { return HideHotkey != null ? HideHotkey.Value : HbDefaultHotkey; }
                if (which == 2) { return CompassHotkey != null ? CompassHotkey.Value : CpDefaultHotkey; }
                if (which == 4) { return VeinBurierFeature.GetHotkeyText(); }
                if (which == 5) { return HoverBuildHotkey != null ? HoverBuildHotkey.Value : HbbDefaultHotkey; }
                if (which == 6) { return PowerDisplayHotkey != null ? PowerDisplayHotkey.Value : PdDefaultHotkey; }
                return BeltCutHotkey != null ? BeltCutHotkey.Value : BcDefaultHotkey;
            }
            catch
            {
                return which == 0 ? NcDefaultHotkey : (which == 1 ? HbDefaultHotkey : (which == 2 ? CpDefaultHotkey : (which == 6 ? PdDefaultHotkey : (which == 4 ? VeinBurierFeature.GetHotkeyText() : (which == 5 ? HbbDefaultHotkey : BcDefaultHotkey)))));
            }
        }

        /// <summary>UI「快捷键设置」用：写某功能快捷键并立即生效、写盘。成功返回规范化文本。</summary>
        internal static string TrySetHotkey(int which, KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, modifiers);
                if (which == 4) { return VeinBurierFeature.TrySetHotkey(main, modifiers); }
                ConfigEntry<string> entry;
                if (which == 0) { entry = NoCollideHotkey; }
                else if (which == 1) { entry = HideHotkey; }
                else if (which == 2) { entry = CompassHotkey; }
                else if (which == 5) { entry = HoverBuildHotkey; }
                else if (which == 6) { entry = PowerDisplayHotkey; }
                else { entry = BeltCutHotkey; }
                if (entry == null) { return null; }
                if (!string.Equals(entry.Value, text, StringComparison.Ordinal))
                {
                    entry.Value = text;
                    ParseHotkeys();
                    SaveQuiet();
                }
                return text;
            }
            catch { return null; }
        }

        // ---------------- 星球缩略图指北针（左下角星球卡片上的紫色 N + 箭头） ----------------

        /// <summary>指北针紫色（箭头与 N 字统一用这一个颜色）。</summary>
        internal static readonly Color CompassColor = new Color(0.7f, 0.35f, 1f, 1f);

        private static UIPlanetGlobe _globe;                    // 左下角星球卡片（缓存）
        private static GUIStyle _compassLabelStyle;             // N 字样式（紫色、加粗、居中）
        private static Vector3[] _compassCorners;               // RawImage 角点缓存（避免 OnGUI 每帧分配）
        private static Texture2D _arrowTex;                     // 紫色小箭头纹理（懒创建）
        private static float _compassFindAt = -99f;             // 找不到卡片时的重查时间

        /// <summary>紫色小箭头纹理（24×24，尖头朝 +X；绘制时按需旋转）。懒创建一次。</summary>
        private static Texture2D ArrowTexture()
        {
            if (_arrowTex != null) { return _arrowTex; }
            try
            {
                Texture2D tex = new Texture2D(24, 24, TextureFormat.RGBA32, false);
                tex.hideFlags = HideFlags.HideAndDontSave;
                for (int y = 0; y < 24; y++)
                {
                    for (int x = 0; x < 24; x++)
                    {
                        float t = (x - 4f) / 19f;
                        float halfH = (1f - t) * 9f;
                        bool inside = x >= 4f && Mathf.Abs(y - 11.5f) <= halfH;
                        tex.SetPixel(x, y, inside ? CompassColor : Color.clear);
                    }
                }
                tex.Apply();
                _arrowTex = tex;
            }
            catch { _arrowTex = null; }
            return _arrowTex;
        }

        // ---------------- 星球电力实时显示（小地图左下角：发电性能 / 实时耗电，范围可选） ----------------
        //
        // 数字上方有范围选项卡：当前星球 / 当前星系 / 全星区（选择写回 cfg，跨会话保留）。
        //   发电性能 = ProductionStatistics.totalGenCapacity（青色，与统计面板「电力实时数据」同源；
        //              范围过滤同统计窗口：星球=astroId / 星系=starId×100 / 全星区=0）
        //   实时耗电 = 范围内各电网 PowerNetwork.energyServed 求和（橙色；本帧实际送达电量，
        //              ×60 = 每秒功率。注意这不是统计面板的“耗电需求”（理论需电）：供电不足
        //              或设备间歇工作时，实时耗电会真实小于需电，反映的是【当下真正在耗】的电。
        //              实时值只存在于已加载工厂，未加载星球不计入星系/全星区汇总）
        // 刷新频率 0.5 秒一次（只是显示，开销可忽略）。星球无工厂时显示为 0 W。

        /// <summary>发电性能数字颜色（青 #97FFFF，取自游戏统计面板同款配色）。</summary>
        internal static readonly Color PowerGenColor = new Color(0.59f, 1f, 1f, 1f);
        /// <summary>耗电数字颜色（橙 #FFE096，取自游戏统计面板同款配色）。</summary>
        internal static readonly Color PowerConColor = new Color(1f, 0.88f, 0.59f, 1f);

        private static GUIStyle _powerLabelStyle;      // 电力数字样式（加粗、左对齐；OnGUI 里懒创建）
        private static GUIStyle _powerDdStyle;         // 范围下拉收起态样式（底色完全透明，白字+阴影；OnGUI 里懒创建）
        private static GUIStyle _powerDdItemStyle;     // 范围下拉弹出项样式（深色底，选中染绿；OnGUI 里懒创建）
        private static Texture2D _darkTex;             // 弹出项深色 1×1 纹理（懒创建）
        private static bool _powerScopeOpen;           // 范围下拉弹层是否展开
        private static bool _powerTimeOpen;            // 统计时间下拉弹层是否展开
        private static string _powerGenText;           // 发电性能文本（缓存，0.5 秒刷新）
        private static string _powerConText;           // 实时耗电文本（缓存，0.5 秒刷新）
        private static float _powerRefreshAt = -99f;   // 下次刷新统计值的时间
        private static string _scopeDdText = "统计范围  ▼";   // 范围下拉框文本（缓存，0.5 秒/切换时重建，避免 OnGUI 每次调用都拼串）
        private static string _timeDdText = "1 分钟  ▼";      // 时间下拉框文本（同上）
        private static string _genLineText = "发电 0 W";      // 发电行文本（同上）
        private static string _conLineText = "耗电 0 W";      // 耗电行文本（同上）
        private static int _favTextVersion;            // 收藏夹文本版本号（每次刷新 +1）
        // 拖动条状态（IMGUI 版；UGUI 版字段在 UGUI region）
        private static Vector2 _powerDragOffsetIm;     // 整组统计拖动偏移（IMGUI y 向下）
        private static bool _powerDraggingIm;
        private static Vector2 _powerDragGrabIm;
        private static int _favWidthsVersion = -1;     // 已计算测宽对应的文本版本（避免每帧重复 CalcSize）

        // ---------------- 收藏夹筛选行（耗电数字下方：物品/敌人图标 + 生产/消耗/击杀数值，最多 6 列 × 5 行） ----------------
        // 内容与统计面板「生产」页 + 「击杀」页收藏夹完全同步：
        //   物品命中 = ProductionStatistics.favoriteIds[itemId] 与面板收藏筛选 favoriteMask 有公共位
        //              （面板未勾选任何收藏筛选时，显示全部已收藏物品，即收藏夹的完整内容）；
        //   击杀命中 = KillStatistics.favoriteIds[modelId] 与面板击杀筛选 killFavoriteMask 有公共位
        //              （面板未勾选击杀筛选时，显示全部已收藏敌人；当前窗口无击杀的不显示）；
        //   生产/消耗数值 = 范围内各工厂 ProductStat.total[timeLevel+1] / [timeLevel+8]
        //              ÷ {1,10,60,600,6000}[timeLevel] → 每分钟数值，与面板同行显示数字同源同值；
        //              时间档=5（总计）时改读 total[6] / total[13]（全程累计计数，不再除以分钟数）；
        //   击杀数值 = 范围内各统计组 KillStat.total[timeLevel+1] ÷ 同款除数（总计=total[6] 全程累计）；
        //   统计范围选项与统计面板范围下拉框（astroBox）动态同步（统计全星区/当前星球/各行星系/各星球…），
        //      在悬浮框里选中会反向切到面板同一选项（astroFilter 同值，两处永远一致）；
        //   统计时间档跟随范围下拉框旁的时间下拉框（1分钟/10分钟/1小时/10小时/100小时/总计）；
        //   数字不带 /min 后缀，生产与消耗之间间隔约两格；
        //   单列显示：最多 15 行，各行首字左对齐（应需求“筛选物品显示只保留一列，最多显示 15 种”）；
        //   物品（生产+消耗降序）优先，击杀（击杀数降序）填入剩余格位，合计最多 15。
        /// <summary>生产速率数字颜色（蓝 #59D9FF）。</summary>
        internal static readonly Color FavProdColor = new Color(0.35f, 0.85f, 1f, 1f);
        /// <summary>消耗速率数字颜色（橙 #FFB840）。</summary>
        internal static readonly Color FavConsColor = new Color(1f, 0.72f, 0.25f, 1f);
        /// <summary>击杀数值数字颜色（青 #59E6E6，与统计面板击杀数字同系）。</summary>
        internal static readonly Color FavKillColor = new Color(0.35f, 0.9f, 0.9f, 1f);

        private static readonly double[] FavLevelDivisors = { 1d, 10d, 60d, 600d, 6000d };   // 面板时间档 → 每分钟除数
        /// <summary>统计信息悬浮显示的 UI 缩放（应需求字体翻倍：字号与行高/图标/间距同比放大）。</summary>
        internal const float StatsUiScale = 2f;
        private const int FavRowsPerColumn = 15;       // 每列最多行数（单列显示，最多 15 行）
        private const int FavMaxColumns = 1;           // 最多列数（应需求只保留一列）
        private const int FavMaxItems = 15;            // 最多显示物品数（单列 × 15 行）
        private const float FavLineH = 19f * StatsUiScale;   // 行高（与电力行一致）
        private const float FavIconSize = 16f * StatsUiScale;   // 物品图标边长（行内垂直居中）
        private const float FavNumGap = 16f * StatsUiScale;     // 生产/消耗两数字的间隔（约两格）
        private const float FavColGap = 14f * StatsUiScale;     // 两列之间的横向间距

        private static List<int> _favItemIds = new List<int>(FavMaxItems + 4);      // 命中物品 id（0.5 秒刷新）
        private static List<Sprite> _favIcons = new List<Sprite>(FavMaxItems + 4);  // 物品图标（同信号标注 \代码; 的图标源）
        private static List<string> _favNames = new List<string>(FavMaxItems + 4);  // 物品名称（备用，不直接显示）
        private static List<string> _favProdTexts = new List<string>(FavMaxItems + 4);   // 生产速率文本
        private static List<string> _favConsTexts = new List<string>(FavMaxItems + 4);   // 消耗速率文本
        private static List<bool> _favKills = new List<bool>(FavMaxItems + 4);      // 该行是否为击杀统计行（击杀行只有单个数值）
        private static List<int> _favScanIds = new List<int>(64);       // （扫描暂存）命中筛选的全部物品 id
        private static List<ItemProto> _favScanProtos = new List<ItemProto>(64);        // （扫描暂存）对应原型
        private static List<double> _favScanProd = new List<double>(64);                // （扫描暂存）生产数值（每分钟或总计）
        private static List<double> _favScanCons = new List<double>(64);                // （扫描暂存）消耗数值（每分钟或总计）
        private static List<int> _favScopeIdx = new List<int>(64);      // （扫描暂存）范围内工厂下标
        private static List<FactoryProductionStat> _favValidStats = new List<FactoryProductionStat>(64);    // （扫描暂存）通过空/越界校验的工厂统计（先收集后求和，免每个物品×工厂对重查 4 分支）
        private static List<int> _favOrd = new List<int>(64);           // （扫描暂存）排序用下标

        private static readonly List<AstroKillStat> _killGroups = new List<AstroKillStat>(16);  // （扫描暂存）击杀统计组
        private static readonly List<int> _killScanIds = new List<int>(64);     // （扫描暂存）命中筛选的敌人 modelId
        private static readonly List<ModelProto> _killScanProtos = new List<ModelProto>(64);    // （扫描暂存）敌人原型（图标）
        private static readonly List<double> _killScanRate = new List<double>(64);              // （扫描暂存）击杀数值
        private static readonly List<int> _killOrd = new List<int>(64);         // （扫描暂存）击杀排序用下标

        private static readonly float[] _favProdWArr = new float[FavMaxItems];  // 每行生产数值实测宽
        private static readonly float[] _favConsWArr = new float[FavMaxItems];  // 每行消耗数值实测宽
        private static readonly float[] _favRowWArr = new float[FavMaxItems];   // 每行总宽
        private static readonly float[] _favColXArr = new float[FavMaxColumns]; // 每列起点 x

        /// <summary>统计范围选项（动态同步自统计面板 astroBox：名称列表）。</summary>
        private static readonly List<string> _astroNames = new List<string>(16);
        /// <summary>统计范围选项（动态同步自统计面板 astroBox：astroFilter 数值列表，与 _astroNames 一一对应）。</summary>
        private static readonly List<int> _astroValues = new List<int>(16);
        /// <summary>当前生效的统计范围（面板 astroFilter；太空下「当前星球」按统计全星区兜底）。</summary>
        private static int _astroEff = -1;
        /// <summary>当前生效范围在 _astroNames/_astroValues 中的下标（-1 = 未命中）。</summary>
        private static int _astroSelIdx = -1;
        /// <summary>（扫描暂存）当前范围对应的工厂下标（发电/耗电共用）。</summary>
        private static readonly List<int> _astroScopeIdx = new List<int>(64);

        /// <summary>统计时间档数量（与统计面板时间框一致）。</summary>
        private const int FavTimeLevelCount = 6;

        /// <summary>统计时间档选项文案（0=1分钟 … 4=100小时，5=总计；按游戏语言返回中/英文）。</summary>
        private static string TimeName(int i)
        {
            switch (i)
            {
                case 0: return L10n.T("1 分钟", "1 min");
                case 1: return L10n.T("10 分钟", "10 min");
                case 2: return L10n.T("1 小时", "1 h");
                case 3: return L10n.T("10 小时", "10 h");
                case 4: return L10n.T("100 小时", "100 h");
                default: return L10n.T("总计", "Total");
            }
        }

        /// <summary>统计范围兜底选项文案（面板 astroBox 未就绪时使用；按游戏语言返回中/英文）。</summary>
        private static string FallbackScopeName(int kind)
        {
            switch (kind)
            {
                case 0: return L10n.T("统计全星区", "All galaxy");
                case 1: return L10n.T("当前星球", "Local planet");
                default: return L10n.T("当前星系", "Local system");
            }
        }

        /// <summary>IMGUI 测宽用（避免每帧分配 GUIContent）。</summary>
        private static readonly GUIContent _guiContent = new GUIContent();

        /// <summary>统计窗口的范围下拉框字段缓存（UIStatisticsWindow.astroBox 为非公共字段，反射访问）。</summary>
        private static System.Reflection.FieldInfo _fiPanelAstroBox;

        /// <summary>取统计面板的范围下拉框（astroBox），不可用返回 null。</summary>
        private static UIComboBox GetPanelAstroBox(UIStatisticsWindow win)
        {
            if (win == null) { return null; }
            try
            {
                if (_fiPanelAstroBox == null) { _fiPanelAstroBox = HarmonyLib.AccessTools.Field(typeof(UIStatisticsWindow), "astroBox"); }
                return _fiPanelAstroBox != null ? _fiPanelAstroBox.GetValue(win) as UIComboBox : null;
            }
            catch { return null; }
        }

        /// <summary>星球电力实时显示：由 BlueprintOffsetPlugin.OnGUI 每帧调用（小地图左下角两行数字）。</summary>
        internal static void OnGUIPowerDisplay()
        {
            // UGUI 模式：渲染交给 UguiTickPower（本方法仅剩 IMGUI 回退路径）
            if (UguiHost.UseUgui(UguiHost.FPowerDisplay)) { return; }
            try
            {
                if (PowerDisplayEnable == null || !PowerDisplayEnable.Value) { return; }
                PlanetData planet = GameMain.localPlanet;          // 离开星球（太空/星系视图）时为 null，不中断显示
                if (GameMain.data == null || GameMain.data.statistics == null || GameMain.data.statistics.production == null) { return; }

                // 找/复用星球卡片（与指北针共用 _globe 缓存与重查节流；指北针关了也能独立显示）
                if (_globe == null)
                {
                    if (Time.unscaledTime < _compassFindAt) { return; }
                    _compassFindAt = Time.unscaledTime + 1f;
                    _globe = UnityEngine.Object.FindObjectOfType<UIPlanetGlobe>();
                    if (_globe == null) { return; }
                }
                RawImage minimap = _globe.minimap;
                if (minimap == null || !minimap.enabled || !minimap.gameObject.activeInHierarchy)
                {
                    // 太空/星系视图：星球表面图被禁用，卡片此时显示的是 spaceMinimap（星系小图）
                    minimap = _globe.spaceMinimap;
                }
                if (minimap == null || !minimap.enabled || !minimap.gameObject.activeInHierarchy) { return; }

                // 统计窗口引用（范围选项与 astroFilter 与面板双向同步）
                UIRoot rootUi = UIRoot.instance;
                UIStatisticsWindow statWin = (rootUi != null && rootUi.uiGame != null) ? rootUi.uiGame.statWindow : null;

                // 统计时间档（0=1分钟 … 4=100小时，5=总计），越界回退 1 分钟
                int timeLevel = PowerTimeLevel != null ? PowerTimeLevel.Value : 0;
                if (timeLevel < 0 || timeLevel > 5) { timeLevel = 0; }

                // 0.5 秒刷新一次：
                //   发电性能 = 统计面板 totalGenCapacity（与「电力实时数据」面板同源；
                //              范围过滤同统计窗口：星球=astroId / 星系=starId×100 / 全星区=0）
                //   实时耗电 = 范围内各电网本帧【实际送达】电量 energyServed 求和 × 60
                //              （与游戏电网悬停面板的实时算法一致：每帧值 × 60 = 每秒功率；
                //               供电不足时自动小于“需电”，真实反映当下耗电。
                //               注意：实时值只存在于已加载的工厂，未加载星球不计入）
                RefreshPowerStats(planet, statWin, timeLevel);   // 每 0.5 秒采集统计数据（IMGUI 与 UGUI 两条渲染路径共用，节流在方法内部）

                    // 小地图（RawImage）的屏幕矩形
                    RectTransform rt = minimap.rectTransform;
                    if (_compassCorners == null) { _compassCorners = new Vector3[4]; }
                    Vector3[] corners = _compassCorners;
                    rt.GetWorldCorners(corners);
                    Camera uiCam = minimap.canvas != null ? minimap.canvas.worldCamera : null;
                    for (int i = 0; i < 4; i++)
                    {
                        corners[i] = RectTransformUtility.WorldToScreenPoint(uiCam, corners[i]);
                    }
                    float rx0 = Mathf.Min(Mathf.Min(corners[0].x, corners[1].x), Mathf.Min(corners[2].x, corners[3].x));
                    float rx1 = Mathf.Max(Mathf.Max(corners[0].x, corners[1].x), Mathf.Max(corners[2].x, corners[3].x));
                    float ry0 = Mathf.Min(Mathf.Min(corners[0].y, corners[1].y), Mathf.Min(corners[2].y, corners[3].y));
                    float ry1 = Mathf.Max(Mathf.Max(corners[0].y, corners[1].y), Mathf.Max(corners[2].y, corners[3].y));
                    if (rx1 - rx0 < 60f || Screen.height - ry0 < 60f) { return; }

                    if (_powerLabelStyle == null)
                    {
                        _powerLabelStyle = new GUIStyle();
                        _powerLabelStyle.fontSize = (int)(14 * StatsUiScale);
                        _powerLabelStyle.fontStyle = FontStyle.Bold;
                        _powerLabelStyle.alignment = TextAnchor.MiddleLeft;
                    }
                    if (_powerDdStyle == null)
                    {
                        // 收起态：底色完全透明，只显示「当前范围 ▼」文字（白字 + 下方手绘阴影）
                        _powerDdStyle = new GUIStyle(GUI.skin.button);
                        _powerDdStyle.normal.background = null;
                        _powerDdStyle.hover.background = null;
                        _powerDdStyle.active.background = null;
                        _powerDdStyle.focused.background = null;
                        _powerDdStyle.fontSize = (int)(14 * StatsUiScale);
                        _powerDdStyle.fontStyle = FontStyle.Bold;
                        _powerDdStyle.alignment = TextAnchor.MiddleLeft;
                        _powerDdStyle.padding = new RectOffset(0, 0, 0, 0);   // 左内边距清零：与发电/耗电行左对齐
                        _powerDdStyle.margin = new RectOffset(0, 0, 0, 0);
                        _powerDdStyle.normal.textColor = Color.white;
                        _powerDdStyle.hover.textColor = new Color(0.55f, 1f, 0.65f, 1f);   // 悬停变绿提示可点
                        _powerDdStyle.active.textColor = Color.white;
                        _powerDdStyle.focused.textColor = Color.white;
                    }
                    if (_powerDdItemStyle == null)
                    {
                        // 弹出项：深色底保证可读（选中项染绿），与游戏下拉菜单风格一致
                        _powerDdItemStyle = new GUIStyle(GUI.skin.button);
                        _powerDdItemStyle.normal.background = DarkPanelTex();
                        _powerDdItemStyle.hover.background = DarkPanelTex();
                        _powerDdItemStyle.active.background = DarkPanelTex();
                        _powerDdItemStyle.focused.background = DarkPanelTex();
                        _powerDdItemStyle.fontSize = (int)(13 * StatsUiScale);
                        _powerDdItemStyle.fontStyle = FontStyle.Bold;
                        _powerDdItemStyle.alignment = TextAnchor.MiddleLeft;
                        _powerDdItemStyle.padding = new RectOffset(0, 0, 0, 0);   // 弹出项同样清零：与收起态文字左对齐
                        _powerDdItemStyle.margin = new RectOffset(0, 0, 0, 0);
                        _powerDdItemStyle.normal.textColor = Color.white;
                        _powerDdItemStyle.hover.textColor = new Color(0.85f, 1f, 0.9f, 1f);
                        _powerDdItemStyle.active.textColor = Color.white;
                        _powerDdItemStyle.focused.textColor = Color.white;
                    }

                    // 卡片顶边左上角上方：时间下拉（最上排）+ 范围下拉 + 发电/实时耗电两行 + 收藏夹筛选行
                    //（应需求：时间筛选选项卡放在「当前星球」的正上方，两行竖排）
                    // 整组悬浮在卡片顶边上方，再额外上移 10 个行高（应需求“显示内容整体往上移动两格”）
                    float left = rx0 + 8f;
                    float cardTop = Screen.height - ry1;           // 卡片顶边（IMGUI y 轴向下）
                    const float LiftRows = 16f;                    // 额外上移量（单位：行高；应需求整体再抬高 6 行：10 → 16）
                    float groupBottom = cardTop - 4f * StatsUiScale - LiftRows * 19f * StatsUiScale;   // 组底边 = 卡片顶边上方（4px + 16 行）
                    float lineH = 19f * StatsUiScale;
                    float ddH = 20f * StatsUiScale;
                    float ddWScope = 148f * StatsUiScale;          // 范围下拉宽度
                    float ddWTime = 118f * StatsUiScale;           // 时间下拉宽度
                    float totalH = ddH * 2f + lineH * 2f;          // 时间行 + 范围行 + 发电/耗电两行
                    float minY = totalH;                           // 不超出屏幕顶边
                    if (groupBottom < minY) { groupBottom = minY; }
                    // 应用拖动偏移（整组移动：时间/范围/发电/耗电/收藏夹行一起），并夹在屏幕内
                    {
                        int favRows0 = Mathf.Min(_favItemIds.Count, FavMaxItems);
                        float maxBottom = Screen.height - 2f * StatsUiScale - favRows0 * FavLineH;
                        float offX = Mathf.Clamp(_powerDragOffsetIm.x, 4f - left, Screen.width - 60f - left);
                        float offY = Mathf.Clamp(_powerDragOffsetIm.y, totalH - groupBottom, maxBottom - groupBottom);
                        left += offX;
                        groupBottom += offY;
                        if (groupBottom < minY) { groupBottom = minY; }
                    }
                    float timeY = groupBottom - totalH;            // 时间下拉：最上排
                    Rect timeRect = new Rect(left, timeY, ddWTime, ddH);                    // 时间下拉：当前星球正上方
                    Rect ddRect = new Rect(left, timeY + ddH, ddWScope, ddH);               // 范围下拉：时间行正下方
                    Rect scopePopup = new Rect(ddRect.x, ddRect.yMax + 2f * StatsUiScale, ddWScope, ddH * Mathf.Max(1, _astroNames.Count) + 4f * StatsUiScale);
                    // 时间弹层向上展开（应需求：在顶部一排时不再向下盖住范围/发电/耗电）
                    float timePopupH = ddH * FavTimeLevelCount + 5f * StatsUiScale;
                    Rect timePopup = new Rect(timeRect.x, timeRect.y - timePopupH, ddWTime, timePopupH);

                    Color oldDdBg = GUI.backgroundColor;
                    GUI.backgroundColor = Color.white;
                    // 收起态底色完全透明：先画一层黑色阴影（非交互 Label），再叠透明按钮
                    //（文本用缓存串，避免 OnGUI 每次调用都重新拼串分配）
                    string ddText = _scopeDdText;
                    string timeText = _timeDdText;
                    Color ddTc = _powerDdStyle.normal.textColor;
                    _powerDdStyle.normal.textColor = new Color(0f, 0f, 0f, 0.85f);
                    GUI.Label(new Rect(ddRect.x + 1f * StatsUiScale, ddRect.y + 1f * StatsUiScale, ddWScope, ddH), ddText, _powerDdStyle);
                    GUI.Label(new Rect(timeRect.x + 1f * StatsUiScale, timeRect.y + 1f * StatsUiScale, ddWTime, ddH), timeText, _powerDdStyle);
                    _powerDdStyle.normal.textColor = ddTc;
                    if (GUI.Button(ddRect, ddText, _powerDdStyle))
                    {
                        _powerScopeOpen = !_powerScopeOpen;
                        _powerTimeOpen = false;
                    }
                    if (GUI.Button(timeRect, timeText, _powerDdStyle))
                    {
                        _powerTimeOpen = !_powerTimeOpen;
                        _powerScopeOpen = false;
                    }

                    // 拖动条：时间行上方灰色半透明条，与下方文字同宽，按住拖动整组统计（含收藏夹行）
                    {
                        float barH = 14f * StatsUiScale;
                        float favRowW = FavIconSize + 4f * StatsUiScale + 96f * StatsUiScale + FavNumGap;   // UGUI 固定列宽 48×2 的等效宽
                        float contentW = Mathf.Max(200f * StatsUiScale, favRowW);
                        Rect barRect = new Rect(left, timeRect.y - barH - 2f * StatsUiScale, contentW, barH);
                        Event evB = Event.current;
                        if (barRect.Contains(evB.mousePosition))
                        {
                            if (evB.type == EventType.MouseDown && evB.button == 0)
                            {
                                _powerDraggingIm = true;
                                _powerDragGrabIm = evB.mousePosition - _powerDragOffsetIm;
                                evB.Use();
                            }
                        }
                        if (_powerDraggingIm && evB.type == EventType.MouseDrag)
                        {
                            _powerDragOffsetIm = evB.mousePosition - _powerDragGrabIm;
                            evB.Use();
                        }
                        if (_powerDraggingIm && evB.type == EventType.MouseUp && evB.button == 0)
                        {
                            _powerDraggingIm = false;
                            evB.Use();
                        }
                        Color oldC = GUI.color;
                        GUI.color = _powerDraggingIm ? new Color(0.75f, 0.85f, 1f, 0.6f) : new Color(0.55f, 0.55f, 0.55f, 0.45f);
                        GUI.DrawTexture(barRect, Texture2D.whiteTexture, ScaleMode.StretchToFill);
                        GUI.color = oldC;
                    }

                    Rect genRect = new Rect(left, groupBottom - lineH * 2f, 200f * StatsUiScale, lineH);
                    Rect conRect = new Rect(left, groupBottom - lineH, 200f * StatsUiScale, lineH);
                    DrawPowerLine(genRect, _genLineText, PowerGenColor);
                    DrawPowerLine(conRect, _conLineText, PowerConColor);

                    // 耗电数字下方：收藏夹筛选行（物品图标 + 生产数值 + 消耗数值；击杀统计行 = 敌人图标 + 击杀数值）
                    // 单列显示（应需求）：最多 15 行，各行首字同一左缘对齐，逐行向下排。
                    // 物品按生产+消耗降序、击杀按击杀数降序；击杀行只有单个数值（青色）。
                    // 数字不带 /min 后缀，生产与消耗之间间隔约两格（按实际文本测量，紧凑排列）。
                    // 图标与游戏信号标注的「\图标代码;」同源：物品取 ItemProto.iconSprite、敌人取 ModelProto.iconSprite。
                    int favRows = Mathf.Min(_favItemIds.Count, FavMaxItems);
                    Color favOldColor = GUI.color;
                    // 测宽只在收藏夹文本变化后重算一次（文本 0.5 秒才变一次；OnGUI 每帧多次调用，
                    // 每次都 CalcSize 最多 30 行 ×2 次是明显的无谓开销），其余帧直接复用缓存宽度。
                    if (_favWidthsVersion != _favTextVersion && _powerLabelStyle != null)
                    {
                        for (int r = 0; r < favRows; r++)
                        {
                            Sprite favSprite = _favIcons[r];
                            _guiContent.text = _favProdTexts[r];
                            float pw = Mathf.Max(24f * StatsUiScale, _powerLabelStyle.CalcSize(_guiContent).x);
                            float cw = 0f;
                            if (!_favKills[r])
                            {
                                _guiContent.text = _favConsTexts[r];
                                cw = Mathf.Max(24f * StatsUiScale, _powerLabelStyle.CalcSize(_guiContent).x);
                            }
                            _favProdWArr[r] = pw;
                            _favConsWArr[r] = cw;
                            _favRowWArr[r] = FavIconSize + 4f * StatsUiScale + pw + (_favKills[r] ? 0f : FavNumGap + cw);
                        }
                        _favWidthsVersion = _favTextVersion;
                    }
                    _favColXArr[0] = left;
                    for (int c = 1; c < FavMaxColumns; c++)
                    {
                        int s = (c - 1) * FavRowsPerColumn;
                        int e = Mathf.Min(s + FavRowsPerColumn, favRows);
                        float prevW = 0f;
                        for (int r = s; r < e; r++) { if (_favRowWArr[r] > prevW) { prevW = _favRowWArr[r]; } }
                        _favColXArr[c] = _favColXArr[c - 1] + prevW + FavColGap;
                    }
                    for (int r = 0; r < favRows; r++)
                    {
                        int favC = r / FavRowsPerColumn;
                        int favRow = r % FavRowsPerColumn;
                        float favX = _favColXArr[favC];
                        float favY = groupBottom + 2f * StatsUiScale + favRow * FavLineH;   // 各列同一水平线齐平
                        Sprite favSprite = _favIcons[r];
                        if (favSprite != null)
                        {
                            GUI.color = Color.white;
                            Rect favSr = favSprite.rect;
                            Rect favUv = new Rect(favSr.x / favSprite.texture.width, favSr.y / favSprite.texture.height,
                                                  favSr.width / favSprite.texture.width, favSr.height / favSprite.texture.height);
                            GUI.DrawTextureWithTexCoords(new Rect(favX, favY + 1.5f * StatsUiScale, FavIconSize, FavIconSize), favSprite.texture, favUv, true);
                        }
                        float favNumX = favX + FavIconSize + 4f * StatsUiScale;
                        DrawPowerLine(new Rect(favNumX, favY, _favProdWArr[r] + 2f * StatsUiScale, FavLineH), _favProdTexts[r], _favKills[r] ? FavKillColor : FavProdColor);
                        if (!_favKills[r])
                        {
                            DrawPowerLine(new Rect(favNumX + _favProdWArr[r] + FavNumGap, favY, _favConsWArr[r] + 2f * StatsUiScale, FavLineH), _favConsTexts[r], FavConsColor);
                        }
                    }
                    GUI.color = favOldColor;

                // 展开的选项（深色底、画在数字之后 = 覆盖其上）：选中项绿色高亮，点外部自动收起
                if (_powerScopeOpen || _powerTimeOpen)
                {
                    Event ev = Event.current;
                    if (ev != null && ev.type == EventType.MouseDown
                        && !ddRect.Contains(ev.mousePosition) && !scopePopup.Contains(ev.mousePosition)
                        && !timeRect.Contains(ev.mousePosition) && !timePopup.Contains(ev.mousePosition))
                    {
                        _powerScopeOpen = false;               // 点击弹层以外区域关闭
                        _powerTimeOpen = false;
                    }
                }
                if (_powerScopeOpen)
                {
                    for (int i = 0; i < _astroNames.Count; i++)
                    {
                        Rect item = new Rect(ddRect.x, ddRect.yMax + 2f * StatsUiScale + i * ddH, ddWScope, ddH);
                        bool sel = i == _astroSelIdx;
                        GUI.backgroundColor = sel ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.2f, 0.23f, 0.28f, 0.96f);
                        if (GUI.Button(item, _astroNames[i], _powerDdItemStyle))
                        {
                            if (!sel)
                            {
                                // 选中 → 同步面板 astroBox 的选中项，并【显式】写入 astroFilter：
                                // 面板的 AstroBoxToValue 只在统计页签打开时每帧轮询，面板关闭时
                                // 只改 itemIndex 不会有人接手（astroFilter 永远不变 → 显示卡死在旧范围），
                                // 所以这里必须自己写 astroFilter 并让面板重算列表。
                                try
                                {
                                    if (statWin != null)
                                    {
                                        UIComboBox clickBox = GetPanelAstroBox(statWin);
                                        int bi = (clickBox != null && clickBox.ItemsData != null)
                                            ? clickBox.ItemsData.IndexOf(_astroValues[i]) : -1;
                                        if (clickBox != null && bi >= 0)
                                        {
                                            clickBox.itemIndex = bi;               // 面板下拉框选中项同步
                                        }
                                        if (statWin.astroFilter != _astroValues[i])
                                        {
                                            statWin.astroFilter = _astroValues[i]; // 真正生效的统计范围
                                            statWin.RefreshAll();                  // 面板列表按新范围重算
                                        }
                                    }
                                }
                                catch { }
                                _powerRefreshAt = -99f;        // 立即按新范围刷新
                            }
                            _powerScopeOpen = false;
                        }
                    }
                }
                if (_powerTimeOpen)
                {
                    // 向上倒序展开：总计在最上，1 分钟紧邻按钮（槽位 = 5 - i，从弹层顶部往下排）
                    for (int i = 0; i < FavTimeLevelCount; i++)
                    {
                        float slot = FavTimeLevelCount - 1 - i;
                        Rect item = new Rect(timeRect.x, timePopup.y + 2f * StatsUiScale + slot * ddH, ddWTime, ddH);
                        bool sel = i == timeLevel;
                        GUI.backgroundColor = sel ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.2f, 0.23f, 0.28f, 0.96f);
                        if (GUI.Button(item, TimeName(i), _powerDdItemStyle))
                        {
                            if (!sel)
                            {
                                if (PowerTimeLevel != null) { PowerTimeLevel.Value = i; SaveQuiet(); }
                                _powerRefreshAt = -99f;        // 立即按新时间档刷新
                            }
                            _powerTimeOpen = false;
                        }
                    }
                }
                GUI.backgroundColor = oldDdBg;
            }
            catch
            {
                // 电力显示绘制失败不影响游戏
            }
        }

        /// <summary>
        /// 电力/收藏夹统计数据的 0.5 秒刷新（发电性能 / 实时耗电 / 统计范围同步 / 收藏夹行）。
        /// 纯数据采集，不含任何渲染；IMGUI（OnGUIPowerDisplay）与 UGUI（UguiTickPower）两条渲染路径共用。
        /// 节流时间戳 _powerRefreshAt 由弹层选中回调置 -99 可立即强制刷新。
        /// </summary>
        private static void RefreshPowerStats(PlanetData planet, UIStatisticsWindow statWin, int timeLevel)
        {
            try
            {
                if (Time.unscaledTime >= _powerRefreshAt)
                {
                    _powerRefreshAt = Time.unscaledTime + 0.5f;

                    // ---- 统计范围：与统计面板范围下拉框（astroBox，非公共字段经反射访问）动态同步 ----
                    // 选项名与数值原样取自面板（astroFilter 语义：统计全星区=-1 / 当前星球=0 /
                    // 各行星系=星Id×100 / 各星球=astroId）
                    _astroNames.Clear();
                    _astroValues.Clear();
                    UIComboBox panelAstroBox = GetPanelAstroBox(statWin);
                    if (panelAstroBox != null && panelAstroBox.Items != null && panelAstroBox.ItemsData != null)
                    {
                        int optN = Mathf.Min(panelAstroBox.Items.Count, panelAstroBox.ItemsData.Count);
                        for (int i = 0; i < optN; i++)
                        {
                            _astroNames.Add(panelAstroBox.Items[i]);
                            _astroValues.Add(panelAstroBox.ItemsData[i]);
                        }
                    }
                    if (_astroNames.Count == 0)
                    {
                        // 统计窗口尚未初始化时的兜底选项（与面板同语义）
                        _astroNames.Add(FallbackScopeName(0)); _astroValues.Add(-1);
                        _astroNames.Add(FallbackScopeName(1)); _astroValues.Add(0);
                        if (GameMain.data.localStar != null) { _astroNames.Add(FallbackScopeName(2)); _astroValues.Add(GameMain.data.localStar.astroId); }
                    }

                    // 面板当前 astroFilter；太空下「当前星球」自动按统计全星区口径兜底
                    int astroFilter = statWin != null ? statWin.astroFilter : -1;
                    if (astroFilter == 0 && planet == null) { astroFilter = -1; }
                    _astroEff = astroFilter;
                    _astroSelIdx = _astroValues.IndexOf(astroFilter);

                    // 发电性能：RefreshPowerGenerationCapacites 的过滤值与 astroFilter 同一命名空间
                    //（0 = 全部工厂；星球/行星系传对应 astroId）
                    long genCapacity = 0;
                    ProductionStatistics production = GameMain.data.statistics.production;
                    int genFilter = astroFilter == -1 ? 0 : (astroFilter == 0 ? (planet != null ? planet.astroId : 0) : astroFilter);
                    if (production != null)
                    {
                        production.RefreshPowerGenerationCapacites(genFilter);
                        genCapacity = production.totalGenCapacity;
                    }

                    // 实时耗电 = 范围内各电网本帧【实际送达】电量求和 × 60（未加载星球不计入）
                    long servedPerFrame = 0;
                    BuildAstroFactoryList(planet, astroFilter, _astroScopeIdx);
                    PlanetFactory[] allFactories = GameMain.data.factories;
                    for (int i = 0; i < _astroScopeIdx.Count; i++)
                    {
                        int fi = _astroScopeIdx[i];
                        if (fi < 0 || fi >= allFactories.Length) { continue; }
                        PlanetFactory f = allFactories[fi];
                        if (f == null) { continue; }
                        servedPerFrame += SumNetworkServed(f.powerSystem);
                    }

                    _powerGenText = FormatPowerW(genCapacity);
                    _powerConText = FormatPowerW(servedPerFrame * 60);
                    // 缓存显示拼接文本（拼串改为 0.5 秒一次，IMGUI/UGUI 共用同一份缓存）
                    _scopeDdText = (_astroSelIdx >= 0 && _astroSelIdx < _astroNames.Count ? _astroNames[_astroSelIdx] : L10n.T("统计范围", "Scope")) + "  ▼";
                    _timeDdText = TimeName(timeLevel) + "  ▼";
                    _genLineText = L10n.T("发电", "Gen") + " " + _powerGenText;
                    _conLineText = L10n.T("耗电", "Load") + " " + _powerConText;
                    _favTextVersion++;                                     // 收藏夹文本已更新 → 触发测宽重算
                    RefreshFavoriteRows(planet, astroFilter, timeLevel);   // 收藏夹筛选行（与面板范围/时间档同口径）
                }
            }
            catch
            {
                // 统计数据采集失败不影响游戏（与原 OnGUI 外层 catch 行为一致）
            }
        }

        /// <summary>
        /// 采集统计面板「收藏夹筛选」命中的物品与其生产/消耗数值（随电力数字每 0.5 秒调用一次）。
        /// 口径与统计面板「生产」页一致：
        ///   筛选命中 = favoriteIds[itemId] &amp; 面板 favoriteMask 有公共位（面板 FavoriteMatch 同款）；
        ///              面板未勾选收藏筛选（favoriteMask=0）时显示全部已收藏物品（favoriteIds[itemId]≠0）；
        ///   每分钟数值 = Σ 范围内工厂 ProductStat.total[timeLevel+1]（生产）/ [timeLevel+8]（消耗）
        ///              ÷ {1,10,60,600,6000}[timeLevel]，与面板列表同行数字同源同值。
        ///              （total 布局：total[0]=近 600 tick 生产窗，total[1..5]=生产各时间档，
        ///                total[7]=近 600 tick 消耗窗，total[8..12]=消耗各时间档；面板
        ///                DetermineProductEntryList 读 total[timeLevel+1] 与 total[(timeLevel+1)+7]。）
        ///              时间档=5（总计）时读 total[6] / total[13]（全程累计计数，不除以分钟数，
        ///              与面板 LEVEL_TOTAL 显示口径一致）。
        ///   统计范围 astroFilter 与面板下拉框同步：-1=统计全星区 0=当前星球 星Id×100=行星系 其它=指定星球；
        ///   命中物品超过 15 个时按（生产+消耗）降序取前 15（单列 15 行，各行首字左对齐）。
        /// </summary>
        private static void RefreshFavoriteRows(PlanetData planet, int astroFilter, int timeLevel)
        {
            _favTextVersion++;   // 无论结果如何，文本都可能变化 → 下一次绘制重算测宽
            // 行类型标志必须与其它收藏列表同生命周期清空：_favKills 只在尾部 Add(false/true)，
            // 漏清会让第 2 轮起行类型永远停在首轮结果（击杀行按物品行画、物品行按击杀行画），
            // 且该 List 每 0.5 秒追加一次、永不缩短（静默内存增长）。
            _favKills.Clear();
            _favItemIds.Clear(); _favIcons.Clear(); _favNames.Clear(); _favProdTexts.Clear(); _favConsTexts.Clear();
            _favScanIds.Clear(); _favScanProtos.Clear(); _favScanProd.Clear(); _favScanCons.Clear();
            _favScopeIdx.Clear(); _favOrd.Clear();
            try
            {
                GameData gd = GameMain.data;
                ProductionStatistics prod = (gd != null && gd.statistics != null) ? gd.statistics.production : null;
                if (prod == null || prod.favoriteIds == null) { return; }
                UIRoot root = UIRoot.instance;
                UIStatisticsWindow win = (root != null && root.uiGame != null) ? root.uiGame.statWindow : null;

                int mask = win != null ? win.favoriteMask : 0;          // 面板当前收藏筛选（位掩码：1/2/4/8/16/32）

                // 时间档 0..4：生产 total[timeLevel+1]、消耗 total[timeLevel+8]，÷ 档位分钟数 = 每分钟；
                // 时间档 5（总计）：生产 total[6]、消耗 total[13]（全程累计计数），原样显示
                double div;
                int pIdx, cIdx;
                if (timeLevel == 5)
                {
                    pIdx = 6;
                    cIdx = 13;
                    div = 1d;
                }
                else
                {
                    pIdx = timeLevel + 1;
                    cIdx = timeLevel + 8;
                    div = FavLevelDivisors[timeLevel];
                }

                // ---- 统计范围：跟随面板 astroFilter（-1=统计全星区 0=当前星球 星Id×100=行星系 其它=指定星球）----
                BuildAstroFactoryList(planet, astroFilter, _favScopeIdx);

                // ---- 收集筛选命中的物品（id 升序 = 面板默认排序） ----
                bool filterActive = mask != 0;
                int idMax = prod.favoriteIds.Length;
                for (int id = 1; id < idMax; id++)
                {
                    int fav = prod.favoriteIds[id];
                    if (filterActive ? (fav & mask) == 0 : fav == 0) { continue; }
                    ItemProto ip = LDB.items.Select(id);
                    if (ip == null) { continue; }
                    _favScanIds.Add(id);
                    _favScanProtos.Add(ip);
                }
                if (_favScanIds.Count == 0) { return; }

                // ---- 汇总范围内各工厂的历史统计（与面板同源） ----
                // 注意：FactoryProductionStat.productPool 是「紧凑槽位池」，槽位号≠物品 id
                //（面板 DetermineProductEntryList 按槽位遍历再读 ProductStat.itemId）。
                // 必须经 productIndices[itemId] → 槽位 定位，直接 productPool[itemId] 几乎恒为空（表现为全 0）。
                //（pIdx / cIdx / div 已按时间档在上面算好：0..4=各时间档每分钟口径，5=总计全程累计。）
                FactoryProductionStat[] statPool = prod.factoryStatPool;
                // 性能：先把通过校验的工厂统计收集成列表（此前每个 物品×工厂 对都重查
                // fs null / productIndices null / productPool null / 越界 4 个分支），
                // 内层求和只剩 slot 定位，命中物品×范围工厂大时分支开销显著下降。
                _favValidStats.Clear();
                if (statPool != null)
                {
                    for (int s = 0; s < _favScopeIdx.Count; s++)
                    {
                        int fi = _favScopeIdx[s];
                        if (fi < 0 || fi >= statPool.Length) { continue; }
                        FactoryProductionStat fs = statPool[fi];
                        if (fs == null || fs.productIndices == null || fs.productPool == null) { continue; }
                        _favValidStats.Add(fs);
                    }
                }
                for (int k = 0; k < _favScanIds.Count; k++)
                {
                    int id = _favScanIds[k];
                    double p = 0d, c = 0d;
                    for (int s = 0; s < _favValidStats.Count; s++)
                    {
                        FactoryProductionStat fs = _favValidStats[s];
                        if (id >= fs.productIndices.Length) { continue; }
                        int slot = fs.productIndices[id];           // 物品 id → 槽位号
                        if (slot <= 0 || slot >= fs.productPool.Length) { continue; }
                        ProductStat st = fs.productPool[slot];
                        if (st == null || st.itemId != id || st.total == null) { continue; }
                        if (pIdx < st.total.Length) { p += st.total[pIdx]; }
                        if (cIdx < st.total.Length) { c += st.total[cIdx]; }
                    }
                    _favScanProd.Add(p / div);                          // ÷ 档位分钟数 → 每分钟
                    _favScanCons.Add(c / div);
                }

                // ---- 按（生产+消耗）降序取前 N 行物品（命中过多时优先显示活跃物品） ----
                for (int k = 0; k < _favScanIds.Count; k++) { _favOrd.Add(k); }
                _favOrd.Sort(delegate (int a, int b)
                {
                    double sa = _favScanProd[a] + _favScanCons[a];
                    double sb = _favScanProd[b] + _favScanCons[b];
                    return sb.CompareTo(sa);
                });
                int itemTake = Mathf.Min(_favOrd.Count, FavMaxItems);
                for (int k = 0; k < itemTake; k++)
                {
                    int i = _favOrd[k];
                    ItemProto ip = _favScanProtos[i];
                    _favItemIds.Add(_favScanIds[i]);
                    _favIcons.Add(ip.iconSprite);
                    _favNames.Add(ip.name);
                    _favProdTexts.Add(_favScanProd[i].ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
                    _favConsTexts.Add(_favScanCons[i].ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
                    _favKills.Add(false);
                }

                // ---- 击杀统计（面板击杀页收藏夹，填入物品行之后的剩余格位） ----
                CollectKillRows(planet, astroFilter, timeLevel, win != null ? win.killFavoriteMask : 0, FavMaxItems - _favItemIds.Count);
            }
            catch
            {
                // 收藏行采集失败不影响电力显示（列表保持为空即可）
            }
        }

        /// <summary>
        /// 采集统计面板「击杀页收藏夹」命中的敌人与其击杀数值（口径与统计面板「击杀」页一致）：
        ///   命中 = KillStatistics.favoriteIds[modelId] &amp; 面板 killFavoriteMask 有公共位；
        ///          面板未勾选击杀筛选时显示全部已收藏敌人；
        ///   击杀数值 = Σ 范围内各统计组 KillStat.total[timeLevel+1] ÷ {1,10,60,600,6000}[timeLevel]
        ///          （时间档=5 总计时读 total[6] 全程累计，不除以分钟数），与面板击杀页同源同值；
        ///   统计组与面板 AddAstroStatGroup 分组一致：统计全星区=各星球+各行星系；
        ///   当前窗口无击杀的敌人不显示（面板 FilterEntries 同款过滤）。
        /// </summary>
        private static void CollectKillRows(PlanetData planet, int astroFilter, int timeLevel, int killMask, int maxRows)
        {
            if (maxRows <= 0) { return; }
            _killGroups.Clear(); _killScanIds.Clear(); _killScanProtos.Clear(); _killScanRate.Clear(); _killOrd.Clear();
            try
            {
                GameData gd = GameMain.data;
                KillStatistics ks = (gd != null && gd.statistics != null) ? gd.statistics.kill : null;
                if (ks == null || ks.favoriteIds == null) { return; }

                bool kFilterActive = killMask != 0;
                BuildAstroKillGroups(planet, astroFilter, _killGroups);

                int pIdxK = timeLevel == 5 ? 6 : timeLevel + 1;
                double div = timeLevel == 5 ? 1d : FavLevelDivisors[timeLevel];

                int idMax = ks.favoriteIds.Length;
                for (int id = 1; id < idMax; id++)
                {
                    int fav = ks.favoriteIds[id];
                    if (kFilterActive ? (fav & killMask) == 0 : fav == 0) { continue; }
                    ModelProto mp = LDB.models.Select(id);
                    if (mp == null || mp.HpMax <= 1) { continue; }
                    double ksum = 0d;
                    for (int g = 0; g < _killGroups.Count; g++)
                    {
                        KillStat[] pool = _killGroups[g].killStatPool;
                        if (pool == null || id >= pool.Length) { continue; }
                        KillStat st = pool[id];
                        if (st == null || st.total == null) { continue; }
                        if (pIdxK < st.total.Length) { ksum += st.total[pIdxK]; }
                    }
                    if (ksum <= 0) { continue; }                       // 面板 FilterEntries 同款：窗口内无击杀不显示
                    _killScanIds.Add(id);
                    _killScanProtos.Add(mp);
                    _killScanRate.Add(ksum / div);
                }
                if (_killScanIds.Count == 0) { return; }
                for (int k = 0; k < _killScanIds.Count; k++) { _killOrd.Add(k); }
                _killOrd.Sort(delegate (int a, int b) { return _killScanRate[b].CompareTo(_killScanRate[a]); });
                int take = Mathf.Min(_killOrd.Count, maxRows);
                for (int k = 0; k < take; k++)
                {
                    int i = _killOrd[k];
                    ModelProto mp = _killScanProtos[i];
                    _favItemIds.Add(_killScanIds[i]);
                    _favIcons.Add(mp.iconSprite);
                    _favNames.Add(mp.name);
                    _favProdTexts.Add(_killScanRate[i].ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
                    _favConsTexts.Add(string.Empty);
                    _favKills.Add(true);
                }
            }
            catch
            {
                // 击杀行采集失败不影响其它显示
            }
        }

        /// <summary>
        /// 按面板 astroFilter 枚举击杀统计组（AstroKillStat，与面板 AddAstroStatGroup 分组一致）：
        ///   -1 = 统计全星区：各星球工厂 + 各行星系（太空击杀）；
        ///   0 = 当前星球；星Id×100 = 该行星系各星球 + 行星系本体；其它 = 指定星球。
        /// </summary>
        private static void BuildAstroKillGroups(PlanetData planet, int astroFilter, List<AstroKillStat> outGroups)
        {
            outGroups.Clear();
            GameData gd = GameMain.data;
            KillStatistics ks = (gd != null && gd.statistics != null) ? gd.statistics.kill : null;
            if (ks == null) { return; }
            if (astroFilter == -1)
            {
                if (gd.factories != null)
                {
                    int n = Mathf.Min(gd.factoryCount, gd.factories.Length);
                    for (int i = 0; i < n; i++)
                    {
                        PlanetFactory f = gd.factories[i];
                        if (f != null && f.planet != null) { AddKillGroup(ks, f.planet.astroId, outGroups); }
                    }
                }
                if (gd.galaxy != null && gd.galaxy.stars != null)
                {
                    for (int i = 0; i < gd.galaxy.stars.Length; i++)
                    {
                        StarData st = gd.galaxy.stars[i];
                        if (st != null) { AddKillGroup(ks, st.astroId, outGroups); }
                    }
                }
                AddKillGroup(ks, 0, outGroups);                        // 机甲击杀（面板统计全星区含此项）
            }
            else if (astroFilter == 0)
            {
                if (planet != null) { AddKillGroup(ks, planet.astroId, outGroups); }
            }
            else if (astroFilter % 100 == 0)
            {
                StarData star = (gd.galaxy != null) ? gd.galaxy.StarById(astroFilter / 100) : null;
                if (star != null && star.planets != null)
                {
                    for (int i = 0; i < star.planets.Length; i++)
                    {
                        PlanetData pd = star.planets[i];
                        if (pd != null) { AddKillGroup(ks, pd.astroId, outGroups); }
                    }
                }
                AddKillGroup(ks, star != null ? star.astroId : astroFilter, outGroups);
            }
            else
            {
                PlanetData pd = (gd.galaxy != null) ? gd.galaxy.PlanetById(astroFilter) : null;
                if (pd != null) { AddKillGroup(ks, pd.astroId, outGroups); }
            }
        }

        /// <summary>astroId → AstroKillStat（与面板 AddAstroStatGroup 完全一致）：星Id×100=行星系太空击杀（starKillStatPool[star.id]），其它=星球工厂击杀（factoryKillStatPool[factory.index]）；astroId 0/负值按面板语义自然跳过。</summary>
        private static void AddKillGroup(KillStatistics ks, int astroId, List<AstroKillStat> outGroups)
        {
            if (ks == null) { return; }
            if (astroId % 100 == 0)
            {
                // 行星系（该星系太空中的击杀）：面板 AddAstroStatGroup(0) 因 StarById(0)=null 而跳过，此处同样自然为空
                StarData star = (GameMain.data != null && GameMain.data.galaxy != null) ? GameMain.data.galaxy.StarById(astroId / 100) : null;
                if (star != null && ks.starKillStatPool != null && star.id >= 0 && star.id < ks.starKillStatPool.Length)
                {
                    AstroKillStat a = ks.starKillStatPool[star.id];
                    if (a != null && !outGroups.Contains(a)) { outGroups.Add(a); }
                }
                return;
            }
            // 星球：factoryKillStatPool[factory.index]（需该星球有工厂）
            PlanetData pd = (GameMain.data != null && GameMain.data.galaxy != null) ? GameMain.data.galaxy.PlanetById(astroId) : null;
            PlanetFactory f = pd != null ? pd.factory : null;
            if (f != null && ks.factoryKillStatPool != null && f.index >= 0 && f.index < ks.factoryKillStatPool.Length)
            {
                AstroKillStat a = ks.factoryKillStatPool[f.index];
                if (a != null && !outGroups.Contains(a)) { outGroups.Add(a); }
            }
        }

        /// <summary>深色面板 1×1 纹理（范围下拉框底色，类似统计窗口的深色选择条）。</summary>
        private static Texture2D DarkPanelTex()
        {
            if (_darkTex != null) { return _darkTex; }
            try
            {
                Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                tex.hideFlags = HideFlags.HideAndDontSave;
                tex.SetPixel(0, 0, new Color(0.1f, 0.11f, 0.13f, 0.93f));
                tex.Apply();
                _darkTex = tex;
            }
            catch { _darkTex = null; }
            return _darkTex;
        }

        /// <summary>汇总一个电力系统（工厂）里所有电网本帧实际送达的电量（瓦特·帧；无工厂返回 0）。</summary>
        private static long SumNetworkServed(PowerSystem ps)
        {
            if (ps == null || ps.netPool == null) { return 0; }
            long served = 0;
            int n = ps.netCursor;
            if (n > ps.netPool.Length) { n = ps.netPool.Length; }
            for (int i = 1; i < n; i++)
            {
                PowerNetwork net = ps.netPool[i];
                if (net == null || net.id == 0) { continue; }
                served += net.energyServed;
            }
            return served;
        }

        /// <summary>
        /// 按面板 astroFilter 枚举范围内工厂下标（与统计窗口 DetermineProductEntryList 的分组一致）：
        ///   -1 = 统计全星区（全部工厂）；0 = 当前星球；星Id×100 = 整个行星系；其它 = 指定星球。
        /// </summary>
        private static void BuildAstroFactoryList(PlanetData planet, int astroFilter, List<int> outIdx)
        {
            outIdx.Clear();
            GameData gd = GameMain.data;
            if (gd == null || gd.factories == null) { return; }
            if (astroFilter == -1)
            {
                int n = Mathf.Min(gd.factoryCount, gd.factories.Length);
                for (int i = 0; i < n; i++)
                {
                    if (gd.factories[i] != null) { outIdx.Add(i); }
                }
            }
            else if (astroFilter == 0)
            {
                if (planet != null && planet.factory != null) { outIdx.Add(planet.factoryIndex); }
            }
            else if (astroFilter % 100 == 0)
            {
                StarData star = (gd.galaxy != null) ? gd.galaxy.StarById(astroFilter / 100) : null;
                if (star != null && star.planets != null)
                {
                    for (int i = 0; i < star.planets.Length; i++)
                    {
                        PlanetData pd = star.planets[i];
                        if (pd != null && pd.factory != null) { outIdx.Add(pd.factoryIndex); }
                    }
                }
            }
            else
            {
                PlanetData pd = (gd.galaxy != null) ? gd.galaxy.PlanetById(astroFilter) : null;
                if (pd != null && pd.factory != null) { outIdx.Add(pd.factoryIndex); }
            }
        }

        /// <summary>画一行电力数字：先画黑色阴影再画本色（叠在小地图图像上仍清晰）。</summary>
        private static void DrawPowerLine(Rect rect, string text, Color color)
        {
            GUIStyleState st = _powerLabelStyle.normal;
            Color oldText = st.textColor;
            Color oldColor = GUI.color;
            GUI.color = Color.white;
            st.textColor = new Color(0f, 0f, 0f, 0.85f);
            GUI.Label(new Rect(rect.x + 1f * StatsUiScale, rect.y + 1f * StatsUiScale, rect.width, rect.height), text, _powerLabelStyle);
            st.textColor = color;
            GUI.Label(rect, text, _powerLabelStyle);
            st.textColor = oldText;
            GUI.color = oldColor;
        }

        /// <summary>
        /// 按游戏「电力实时数据」面板同款规则把功率（单位：瓦特）格式化为 3 位有效数字
        /// （例：3430000000 → “3.43 GW”，34300000 → “34.3 MW”，300000 → “300 KW”）。
        /// 与游戏 StringBuilderUtility.WriteKMGPower 一致：截断而非四舍五入。
        /// </summary>
        private static string FormatPowerW(long watt)
        {
            if (watt < 0) watt = 0;
            if (watt < 10000) return watt + " W";
            long div; string unit;
            if (watt < 1000000L) { div = 1000L; unit = "KW"; }
            else if (watt < 1000000000L) { div = 1000000L; unit = "MW"; }
            else if (watt < 1000000000000L) { div = 1000000000L; unit = "GW"; }
            else if (watt < 1000000000000000L) { div = 1000000000000L; unit = "TW"; }
            else { div = 1000000000000000L; unit = "PW"; }
            double v = watt / (double)div;                 // 归一后落在 [1, 1000)
            if (v >= 100d) return (int)v + " " + unit;
            if (v >= 10d)
            {
                int a = (int)v, b = (int)(v * 10) % 10;
                return a + "." + b + " " + unit;
            }
            int x = (int)v, yz = (int)(v * 100) % 100;
            return x + "." + yz.ToString("D2") + " " + unit;
        }

        // ---------------- 工具箱快捷按钮（原生 UGUI：克隆星球卡片自带圆形按钮，参照 UXAssist 的做法） ----------------
        //
        // 思路与 UXAssist 在卡片上加按钮完全同源（反编译 soarqin-UXAssist 核实）：
        //   1. 克隆游戏卡片自带按钮 UIPlanetGlobe.button2 到同一父节点 —— 圆形底、悬停变色、点击音效全部原生；
        //   2. 缩放 0.6（UXAssist 同款：button2 原始尺寸偏大，缩后与卡片圆形图标一致）；
        //   3. 位置：卡片右侧边缘、纵向对齐季节倒计时文字（geoInfoText），圆心略压出右边缘；
        //   4. 隐藏克隆件里的旧图标（button-2/icon），改放一个游戏字体的 Text「妙」（字号按缩放补偿）；
        //   5. 清掉克隆件的 Unity Button.onClick（防止触发原按钮逻辑），改挂游戏 UIButton.onClick（原生点击管线）
        //      并填 UIButton.tips（原生悬停提示框）→ 点击打开工具箱窗口（与 Alt+5 等效）。

        private static GameObject _tbUGUIButton;       // 克隆出来的原生按钮实例（切场景销毁后自动重建）
        private static float _tbUGUICheckAt = -99f;    // 创建/状态检查节流

        /// <summary>确保星球卡片上的「妙」按钮存在且状态正确（由插件 Update 节流调用）。</summary>
        internal static void TickToolboxButton()
        {
            if (Time.unscaledTime < _tbUGUICheckAt) { return; }
            _tbUGUICheckAt = Time.unscaledTime + 1f;
            try
            {
                bool enabled = ToolboxButtonEnable == null || ToolboxButtonEnable.Value;
                if (!enabled)
                {
                    if (_tbUGUIButton != null) { _tbUGUIButton.SetActive(false); }
                    return;
                }
                if (_tbUGUIButton != null)
                {
                    if (!_tbUGUIButton.activeSelf) { _tbUGUIButton.SetActive(true); }
                    return;
                }
                CreateToolboxUGUIButton();
            }
            catch
            {
                _tbUGUIButton = null;   // 出错一秒后重试
            }
        }

        /// <summary>克隆游戏原生按钮并改造成「妙」字工具箱按钮。</summary>
        private static void CreateToolboxUGUIButton()
        {
            UIRoot root = UIRoot.instance;
            if (root == null || root.uiGame == null || root.uiGame.planetGlobe == null) { return; }
            UIPlanetGlobe globe = root.uiGame.planetGlobe;
            UnityEngine.UI.Button source = globe.button2;
            if (source == null || source.transform == null) { return; }
            Transform parent = source.transform.parent;
            if (parent == null) { return; }

            UnityEngine.UI.Button clone = UnityEngine.Object.Instantiate(source, parent);
            GameObject go = clone.gameObject;
            go.name = "miao-toolbox-button";
            // 全部配置成功后才登记 _tbUGUIButton；中途任何 return/异常都销毁半成品克隆，
            // 防止残留「未去监听/无文字/位置不对」且永远得不到修复的按钮（Tick 的非空短路会跳过它）
            try
            {
            RectTransform rt = (RectTransform)go.transform;

            // ---- 大小：缩到与卡片圆形图标列一致（UXAssist 同款 0.6 倍；button2 原始尺寸偏大）----
            rt.localScale = new Vector3(0.6f, 0.6f, 0.6f);
            float visW = rt.rect.width * 0.6f;                          // 缩放后的有效直径

            // ---- 位置：卡片右侧边缘、纵向对齐季节倒计时文字（geoInfoText）----
            //      圆心略微压出右边缘（红框位置：速度表图标下方、经纬度文字右侧）
            float targetScreenX, targetScreenY;
            {
                RectTransform cardRt = globe.transform as RectTransform;
                if (cardRt == null) { UnityEngine.Object.Destroy(go); return; }
                Vector3[] cardCorners = new Vector3[4];
                cardRt.GetWorldCorners(cardCorners);
                Canvas cardCanvas = cardRt.GetComponentInParent<Canvas>();
                Camera cardCam = (cardCanvas != null) ? cardCanvas.worldCamera : null;
                for (int i = 0; i < 4; i++)
                {
                    cardCorners[i] = RectTransformUtility.WorldToScreenPoint(cardCam, cardCorners[i]);
                }
                float crx0 = Mathf.Min(Mathf.Min(cardCorners[0].x, cardCorners[1].x), Mathf.Min(cardCorners[2].x, cardCorners[3].x));
                float crx1 = Mathf.Max(Mathf.Max(cardCorners[0].x, cardCorners[1].x), Mathf.Max(cardCorners[2].x, cardCorners[3].x));
                float cry0 = Mathf.Min(Mathf.Min(cardCorners[0].y, cardCorners[1].y), Mathf.Min(cardCorners[2].y, cardCorners[3].y));
                float cry1 = Mathf.Max(Mathf.Max(cardCorners[0].y, cardCorners[1].y), Mathf.Max(cardCorners[2].y, cardCorners[3].y));
                targetScreenX = crx1 - visW * 0.15f;
                targetScreenY = cry1 - (cry1 - cry0) * 0.8f;            // 默认：卡片高度约 80% 处
                try
                {
                    // 能拿到季节倒计时文字时，纵向对齐它的中心（自适应行数变化）
                    if (globe.geoInfoText != null)
                    {
                        RectTransform geoRt = globe.geoInfoText.transform as RectTransform;
                        if (geoRt != null)
                        {
                            Vector3[] gc = new Vector3[4];
                            geoRt.GetWorldCorners(gc);
                            float gSum = 0f;
                            for (int i = 0; i < 4; i++)
                            {
                                Vector3 sp = RectTransformUtility.WorldToScreenPoint(cardCam, gc[i]);
                                gSum += sp.y;
                            }
                            targetScreenY = gSum / 4f;
                        }
                    }
                }
                catch { }
            }

            // ---- 屏幕目标点 → 按钮父节点本地坐标（考虑锚点/轴心/缩放，精确落位）----
            RectTransform parentRt = parent as RectTransform;
            if (parentRt == null) { UnityEngine.Object.Destroy(go); return; }
            Canvas parentCanvas = parentRt.GetComponentInParent<Canvas>();
            Camera parentCam = (parentCanvas != null) ? parentCanvas.worldCamera : null;
            Vector2 local;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    parentRt, new Vector2(targetScreenX, targetScreenY), parentCam, out local))
            {
                UnityEngine.Object.Destroy(go);
                return;
            }
            Rect parentRect = parentRt.rect;
            Vector2 anchorRef = new Vector2(
                Mathf.LerpUnclamped(parentRect.x, parentRect.xMax, Mathf.Lerp(rt.anchorMin.x, rt.anchorMax.x, rt.pivot.x)),
                Mathf.LerpUnclamped(parentRect.y, parentRect.yMax, Mathf.Lerp(rt.anchorMin.y, rt.anchorMax.y, rt.pivot.y)));
            rt.anchoredPosition = local - anchorRef;

            // ---- 隐藏克隆件里的旧图标，改放游戏字体的「妙」字 ----
            Transform iconT = go.transform.Find("button-2/icon");
            if (iconT == null) { iconT = go.transform.Find("icon"); }
            if (iconT != null) { iconT.gameObject.SetActive(false); }
            GameObject textGo = new GameObject("miao-text", typeof(RectTransform), typeof(UnityEngine.UI.Text));
            textGo.transform.SetParent(go.transform, false);
            UnityEngine.UI.Text text = textGo.GetComponent<UnityEngine.UI.Text>();
            text.text = "妙";
            if (globe.geoInfoText != null) { text.font = globe.geoInfoText.font; }   // 用游戏同款字体
            text.fontSize = 24;   // 妙字在 0.6 缩放基础上再缩小 0.6 倍（40 → 24），视觉约 14px
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = new Color(0.92f, 0.95f, 0.97f, 1f);
            text.raycastTarget = false;
            RectTransform trt = (RectTransform)textGo.transform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = Vector2.zero;
            trt.offsetMax = Vector2.zero;

            // ---- 事件：清掉 Unity Button 的序列化监听（防止触发原按钮逻辑）----
            //      点击统一走游戏原生 UIButton.onClick（原生点击管线/音效/悬停变色）
            clone.onClick.RemoveAllListeners();

            // ---- 游戏原生 UIButton：挂打开工具箱回调 + 原生悬停提示框 ----
            UIButton uibtn = go.GetComponent<UIButton>();
            if (uibtn != null)
            {
                uibtn.onClick += OnToolboxUGUIButtonClick;
                uibtn.tips.tipTitle = L10n.T("妙妙蓝图工具箱", "Miao Blueprint Toolbox");
                uibtn.tips.tipText = L10n.T("点击打开 / 关闭工具箱窗口（与 Alt+5 等效）",
                    "Click to open / close the toolbox window (same as Alt+5)");
                uibtn.tips.corner = 9;
                uibtn.tips.offset = new Vector2(-20f, -20f);
            }

            go.SetActive(true);
            }
            catch
            {
                // 配置中途异常：销毁半成品克隆（不登记 _tbUGUIButton），下一秒重试，不无限堆积
                UnityEngine.Object.Destroy(go);
                return;
            }
            _tbUGUIButton = go;   // 全部配置成功，登记后 Tick 的非空短路才会生效
        }

        /// <summary>游戏 UIButton.onClick 回调（Action&lt;int&gt;）：开关工具箱窗口。</summary>
        private static void OnToolboxUGUIButtonClick(int index)
        {
            BlueprintOffsetPlugin.ToggleToolboxWindow();
        }

        private static PlayerControlGizmo _pcGizmo;                  // 玩家控制 Gizmo（缓存）
        private static System.Reflection.FieldInfo _fiMOTType;       // mouseOverTargetType（私有）
        private static System.Reflection.FieldInfo _fiMOTId;         // mouseOverTargetId（私有）
        private static float _gizmoFindAt = -99f;
        private static GameData _pcGizmoData;                        // gizmo 所属会话（GameData 引用变化 = 读档/新游戏，缓存作废）

        private static void Tip(string msg)
        {
            try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
        }

        /// <summary>
        /// 切割鼠标悬停的传送带：只断开它与【下游】传送带的连接（传送带本身保留，不掉落物品）。
        /// 静默执行：不弹任何气泡提醒（含未悬停/无下游连接等提示都不弹），仅写日志。
        ///
        /// 实现（全部走游戏自带公开 API，与游戏拆除相邻传送带 / 反转传送带方向的处理同源）：
        ///   1. CargoTraffic.AlterBeltConnections(beltId, 0, 三路输入, bridgeChanged:false)
        ///      —— 游戏自己的连接变更原语：本带 outputId 置 0、下游输入列表移除本带、
        ///      CargoPath 拆分/截断/重建、线上货物自动重排，下游带的路径几何同步刷新。
        ///      （bridgeChanged=false 才会真的修改连接；游戏内部的网格刷新只在
        ///        bridgeChanged=true 分支里做，所以第 2 步要手动补齐。）
        ///   2. 手动刷新两侧传送带网格：AlterBeltRenderer（按新连接重选模型变体，
        ///      断开端显示为未连接的平口）+ AlterPathRenderer + RefreshPathUV +
        ///      标记行星碰撞体脏 → 模型上能直接看出已经断开。
        ///   3. 清掉两实体间残留的实体级连接记录（entityConnPool），与手动拆除一致；
        ///      没有记录时自动跳过。
        /// </summary>
        private static void TryCutHoveredBelt()
        {
            try
            {
                if (GameMain.localPlanet == null || GameMain.localPlanet.factory == null)
                {
                    return;
                }
                PlanetFactory factory = GameMain.localPlanet.factory;
                CargoTraffic traffic = factory.cargoTraffic;
                if (traffic == null || traffic.beltPool == null)
                {
                    return;
                }

                // 2.23.25 修复：gizmo 缓存必须随 GameData 切换失效——PlayerControlGizmo 是
                // 普通 C# 类（非 Unity 对象），读档后旧实例不会"变 null"，其
                // mouseOverTargetType/Id 冻结在上一次会话：轻则切割无反应，重则把新世界里
                // 恰好同编号的传送带当悬停带切断。GameData 引用变了就丢弃全部缓存。
                GameData dataNow = GameMain.data;
                if (!ReferenceEquals(_pcGizmoData, dataNow))
                {
                    _pcGizmo = null;
                    _fiMOTType = null;
                    _fiMOTId = null;
                    _gizmoFindAt = 0f;
                    _pcGizmoData = dataNow;
                }

                if (_pcGizmo == null)
                {
                    if (Time.unscaledTime < _gizmoFindAt) { return; }
                    _gizmoFindAt = Time.unscaledTime + 1f;
                    Player mp0 = (GameMain.data != null) ? GameMain.data.mainPlayer : null;
                    if (mp0 == null) { return; }
                    _pcGizmo = mp0.gizmo;
                    if (_pcGizmo == null) { return; }
                    const BindingFlags BF = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                    _fiMOTType = typeof(PlayerControlGizmo).GetField("mouseOverTargetType", BF);
                    _fiMOTId = typeof(PlayerControlGizmo).GetField("mouseOverTargetId", BF);
                }
                if (_fiMOTType == null || _fiMOTId == null) { return; }

                object tarTypeObj = _fiMOTType.GetValue(_pcGizmo);
                if ((tarTypeObj as EObjectType?) != EObjectType.Entity)
                {
                    return;
                }
                int entityId = (int)_fiMOTId.GetValue(_pcGizmo);
                if (entityId <= 0 || entityId >= factory.entityPool.Length)
                {
                    return;
                }
                int beltId = factory.entityPool[entityId].beltId;
                if (beltId <= 0 || beltId >= traffic.beltPool.Length ||
                    traffic.beltPool[beltId].id != beltId)
                {
                    return;
                }

                BeltComponent belt = traffic.beltPool[beltId];
                int outputBeltId = belt.outputId;
                if (outputBeltId <= 0 || outputBeltId >= traffic.beltPool.Length ||
                    traffic.beltPool[outputBeltId].id != outputBeltId)
                {
                    return;
                }
                int outputEntityId = traffic.beltPool[outputBeltId].entityId;

                // 1) 逻辑断开：本带输出置 0，保留三路输入；下游由游戏递归处理
                //    （下游输入列表移除本带 + 下游 CargoPath 重建 + 货物重排）。
                traffic.AlterBeltConnections(beltId, 0,
                    belt.backInputId, belt.leftInputId, belt.rightInputId, false);

                // 2) 模型刷新：等价于游戏 AlterBeltConnections 内部 bridgeChanged=true 分支的
                //    刷新序列（对被切带与下游带各做一次）。
                EntityData[] entityPool = factory.entityPool;
                PlanetPhysics physics = GameMain.localPlanet.physics;
                var colChunks = physics != null ? physics.colChunks : null;
                if (traffic.beltPool[beltId].id == beltId)
                {
                    traffic.AlterBeltRenderer(beltId, entityPool, colChunks, false);
                    traffic.AlterPathRenderer(traffic.beltPool[beltId].segPathId, false);
                    traffic.RefreshPathUV(traffic.beltPool[beltId].segPathId);
                }
                if (traffic.beltPool[outputBeltId].id == outputBeltId)
                {
                    traffic.AlterBeltRenderer(outputBeltId, entityPool, colChunks, false);
                    traffic.AlterPathRenderer(traffic.beltPool[outputBeltId].segPathId, false);
                    traffic.RefreshPathUV(traffic.beltPool[outputBeltId].segPathId);
                }
                if (physics != null) { physics.isPlanetPhysicsColliderDirty = true; }

                // 3) 实体级连接记录同步清除（与手动拆除行为一致；无记录则跳过）
                try { ClearEntityConnBetween(factory, entityId, outputEntityId); } catch { }

                BlueprintOffsetPlugin.LogToolbox("[BF] 传送带切割：传送带 " + beltId +
                    " 与下游 " + outputBeltId + " 的连接已断开");
            }
            catch
            {
                // 切割失败不影响游戏
            }
        }

        /// <summary>清除 A、B 两实体之间的实体级连接记录（entityConnPool 双向查找并清除）。</summary>
        private static void ClearEntityConnBetween(PlanetFactory factory, int entityIdA, int entityIdB)
        {
            if (factory == null || factory.entityPool == null || entityIdA <= 0 || entityIdB <= 0) { return; }
            if (entityIdA >= factory.entityPool.Length || entityIdB >= factory.entityPool.Length) { return; }
            if (factory.entityPool[entityIdA].id <= 0 || factory.entityPool[entityIdB].id <= 0) { return; }
            for (int side = 0; side < 2; side++)
            {
                int self = side == 0 ? entityIdA : entityIdB;
                int other = side == 0 ? entityIdB : entityIdA;
                for (int slot = 0; slot < 16; slot++)
                {
                    bool isOutput;
                    int otherId, otherSlot;
                    factory.ReadObjectConn(self, slot, out isOutput, out otherId, out otherSlot);
                    if (otherId == other)
                    {
                        factory.ClearObjectConn(self, slot);
                    }
                }
            }
        }

        /// <summary>
        /// 星球缩略图指北针（由 BlueprintOffsetPlugin.OnGUI 每帧调用，独立于工具窗口）。
        /// 原理：左下角星球卡片（UIPlanetGlobe）的小地图 = UIMinimap3DControl 用独立相机
        /// 渲到 RenderTexture 再由 RawImage 显示，且整个 RT 场景（cam/playerDot/globe body）
        /// 都使用【行星本地坐标系】（+Y = 北极，纬度 = asin(y)）。
        /// 因此全部计算都在该本地坐标系内完成并手工透视投影，北极点即 (0,+R,0)。
        /// </summary>
        internal static void OnGUICompass()
        {
            // UGUI 模式：渲染交给 UguiTickCompass（本方法仅剩 IMGUI 回退路径；
            // CompassDebug 调试叠加层也随之只在 IMGUI 路径绘制，回退后自动恢复）
            if (UguiHost.UseUgui(UguiHost.FCompass)) { return; }
            try
            {
                if (CompassEnable == null || !CompassEnable.Value) { return; }
                if (GameMain.localPlanet == null) { return; }          // 只在星球表面显示

                if (_globe == null)
                {
                    if (Time.unscaledTime < _compassFindAt) { return; }
                    _compassFindAt = Time.unscaledTime + 1f;
                    _globe = UnityEngine.Object.FindObjectOfType<UIPlanetGlobe>();
                    if (_globe == null) { return; }
                }

                RawImage minimap = _globe.minimap;
                UIMinimap3DControl mc = _globe.minimapControl;
                if (minimap == null || !minimap.enabled || mc == null || mc.cam == null || mc.globeBodyRenderer == null) { return; }
                if (!minimap.gameObject.activeInHierarchy) { return; }

                // ===== RT 场景 = UIMinimap3DControl 的【本地坐标系】 =====
                // cam/playerDot/globe body 的 local 值就是场景坐标；游戏的 DetermineCamera/
                // DeterminePlayer 也全部用 local 值渲染。绝不用 WorldToScreenPoint——
                // UI Canvas 的世界缩放会污染它（旧版指北针反向的根因）。
                Transform camT = mc.cam.transform;
                Vector3 camLocal = camT.localPosition;
                Quaternion camLocalRot = camT.localRotation;
                Vector3 bodyLocal = mc.globeBodyRenderer.transform.localPosition;

                Player mp = (GameMain.data != null && GameMain.data.mainPlayer != null) ? GameMain.data.mainPlayer : null;
                if (mp == null) { return; }

                // 玩家点：DeterminePlayer 原式 playerDot.localPosition = position * scaleRatio
                Vector3 playerLocal = mp.position * (float)mc.scaleRatio;
                float radiusLocal = playerLocal.magnitude;      // ≈ 小行星半径（0.5）+ 玩家海拔
                if (radiusLocal < 0.01f) { radiusLocal = 0.5f; }

                // 北极方向：行星本地系 +Y（GetLatitudeRad IL：纬度 = asin(y)，+90° = 北极）
                Vector3 axisLocal = Vector3.up;
                if (CompassFlip != null && CompassFlip.Value) { axisLocal = -axisLocal; }

                // 近/远半球：北极在可见半球 → 画在真实投影点；在背面 → 投到球盘边缘
                Vector3 camDir = (camLocal - bodyLocal).normalized;
                bool nearSide = Vector3.Dot(axisLocal, camDir) > 0f;
                Vector3 drawDir;
                if (nearSide)
                {
                    drawDir = axisLocal;
                }
                else
                {
                    Vector3 viewDir = -camDir;
                    Vector3 onPlane = axisLocal - viewDir * Vector3.Dot(axisLocal, viewDir);
                    if (onPlane.sqrMagnitude < 1e-6f) { return; }
                    drawDir = onPlane.normalized;
                }

                // 本地系手动透视投影：极点/玩家 → RT uv（0~1，v=0 在 RT 底部）
                Vector3 poleLocal = bodyLocal + drawDir * radiusLocal;
                Vector2 poleUv;
                ProjectMinimapLocal(poleLocal, camLocal, camLocalRot, mc.cam.fieldOfView, mc.cam.aspect, out poleUv);
                Vector2 playerUv;
                ProjectMinimapLocal(playerLocal, camLocal, camLocalRot, mc.cam.fieldOfView, mc.cam.aspect, out playerUv);

                // RawImage 屏幕矩形（复用静态数组，避免 OnGUI 每帧分配）
                RectTransform rt = minimap.rectTransform;
                if (_compassCorners == null) { _compassCorners = new Vector3[4]; }
                Vector3[] corners = _compassCorners;
                rt.GetWorldCorners(corners);
                Camera uiCam = minimap.canvas != null ? minimap.canvas.worldCamera : null;
                for (int i = 0; i < 4; i++)
                {
                    corners[i] = RectTransformUtility.WorldToScreenPoint(uiCam, corners[i]);
                }
                float rx0 = Mathf.Min(Mathf.Min(corners[0].x, corners[1].x), Mathf.Min(corners[2].x, corners[3].x));
                float rx1 = Mathf.Max(Mathf.Max(corners[0].x, corners[1].x), Mathf.Max(corners[2].x, corners[3].x));
                float ry0 = Mathf.Min(Mathf.Min(corners[0].y, corners[1].y), Mathf.Min(corners[2].y, corners[3].y));
                float ry1 = Mathf.Max(Mathf.Max(corners[0].y, corners[1].y), Mathf.Max(corners[2].y, corners[3].y));
                float rw = rx1 - rx0, rh = ry1 - ry0;
                if (rw < 8f || rh < 8f) { return; }

                Vector2 cGui = new Vector2((rx0 + rx1) * 0.5f, Screen.height - (ry0 + ry1) * 0.5f);
                Vector2 nGui = new Vector2(rx0 + poleUv.x * rw, Screen.height - (ry0 + poleUv.y * rh));

                if (_compassLabelStyle == null)
                {
                    _compassLabelStyle = new GUIStyle();
                    _compassLabelStyle.fontSize = 16;
                    _compassLabelStyle.fontStyle = FontStyle.Bold;
                    _compassLabelStyle.alignment = TextAnchor.MiddleCenter;
                    _compassLabelStyle.normal.textColor = CompassColor;
                }

                // 箭头：从球心指向 N 方向，尖头贴近 N
                Vector2 dirOut = (nGui - cGui);
                if (dirOut.sqrMagnitude < 1f) { dirOut = Vector2.right; }
                dirOut.Normalize();
                Vector2 arrowPos = nGui - dirOut * 12f;
                Texture2D arrow = ArrowTexture();
                Color oldColor = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, 1f);
                if (arrow != null)
                {
                    Matrix4x4 old = GUI.matrix;
                    float ang = Mathf.Atan2(dirOut.y, dirOut.x) * Mathf.Rad2Deg;
                    GUI.matrix = Matrix4x4.TRS(arrowPos, Quaternion.Euler(0f, 0f, ang), Vector3.one)
                               * Matrix4x4.TRS(new Vector3(-12f, -12f, 0f), Quaternion.identity, Vector3.one);
                    GUI.DrawTexture(new Rect(0f, 0f, 24f, 24f), arrow, ScaleMode.StretchToFill);
                    GUI.matrix = old;
                }

                // N 字
                Color oldText = _compassLabelStyle.normal.textColor;
                _compassLabelStyle.normal.textColor = CompassColor;
                GUI.Label(new Rect(nGui.x + 2f, nGui.y - 9f, 26f, 22f), "N", _compassLabelStyle);
                _compassLabelStyle.normal.textColor = oldText;
                GUI.color = oldColor;

                // ---------------- 调试叠加：本地投影校验点 + 坐标文本 ----------------
                if (CompassDebug != null && CompassDebug.Value)
                {
                    // P = 玩家本地点投影（应与白色玩家点重合 → 投影链路正确）
                    Vector2 pGui = new Vector2(rx0 + playerUv.x * rw, Screen.height - (ry0 + playerUv.y * rh));
                    Color oc = GUI.color;
                    GUI.color = Color.white;
                    GUI.Label(new Rect(pGui.x - 8f, pGui.y - 9f, 20f, 20f), "P");
                    GUI.color = oc;

                    // +Y / -Y 两极投影（确定哪端是视觉北极）
                    Vector2 yUv, mUv;
                    ProjectMinimapLocal(bodyLocal + new Vector3(0f, 1f, 0f) * radiusLocal, camLocal, camLocalRot, mc.cam.fieldOfView, mc.cam.aspect, out yUv);
                    ProjectMinimapLocal(bodyLocal + new Vector3(0f, -1f, 0f) * radiusLocal, camLocal, camLocalRot, mc.cam.fieldOfView, mc.cam.aspect, out mUv);
                    Color oc2 = GUI.color;
                    GUI.color = new Color(0.3f, 1f, 0.3f);
                    GUI.Label(new Rect(rx0 + yUv.x * rw - 10f, Screen.height - (ry0 + yUv.y * rh) - 9f, 40f, 20f), "+Y");
                    GUI.color = new Color(1f, 0.6f, 0.2f);
                    GUI.Label(new Rect(rx0 + mUv.x * rw - 10f, Screen.height - (ry0 + mUv.y * rh) - 9f, 40f, 20f), "-Y");
                    GUI.color = oc2;

                    // 坐标文本
                    string dbg = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "P.pos={0}  P.local={1}  cam.local={2}  R={3:F3}  flip={4}",
                        mp.position.ToString("F2"), playerLocal.ToString("F3"),
                        camLocal.ToString("F2"), radiusLocal,
                        CompassFlip != null && CompassFlip.Value);
                    GUI.Label(new Rect(20f, 150f, 1000f, 40f), dbg);
                }
            }
            catch
            {
                // 指北针绘制失败不影响游戏
            }
        }

        /// <summary>
        /// 在 UIMinimap3DControl 的本地坐标系内做透视投影。
        /// 返回 RT 的 uv（0~1，v=0 为 RT 底部）；inside=false 表示投到视锥外（uv 为收敛后的边缘值）。
        /// </summary>
        private static void ProjectMinimapLocal(Vector3 pLocal, Vector3 camLocal, Quaternion camLocalRot, float fovDeg, float aspect, out Vector2 uv)
        {
            Vector3 rel = pLocal - camLocal;
            Vector3 fwd = camLocalRot * Vector3.forward;
            Vector3 upv = camLocalRot * Vector3.up;
            Vector3 rgt = Vector3.Cross(upv, fwd);
            if (rgt.sqrMagnitude > 1e-10f) { rgt.Normalize(); }
            float z = Vector3.Dot(rel, fwd);
            float x = Vector3.Dot(rel, rgt);
            float y = Vector3.Dot(rel, upv);
            float tanH = Mathf.Tan(Mathf.Clamp(fovDeg, 1f, 170f) * 0.5f * Mathf.Deg2Rad);
            if (z <= 0.001f) { uv = new Vector2(z < 0f ? 0.5f : (x >= 0f ? 1f : 0f), 0.5f); return; }
            uv.x = Mathf.Clamp01((x / z) / (tanH * Mathf.Max(0.05f, aspect)) * 0.5f + 0.5f);
            uv.y = Mathf.Clamp01((y / z) / tanH * 0.5f + 0.5f);
        }

        #region UGUI 渲染层：指北针（UguiHost.FCompass，BlueprintOffsetPlugin.Update 驱动）

        private static RectTransform _ugCompassRoot;        // 指北针根（共享 Canvas 下的全屏容器；隐藏用 SetOn(false)，不 Destroy）
        private static Image _ugCompassArrow;               // 紫色箭头（pivot 0.5,0.5，每帧写 rotation z）
        private static Text _ugCompassN;                    // “N” 字
        private static Sprite _ugCompassArrowSprite;        // ArrowTexture() 转 Sprite（懒创建缓存）
        private static Vector2 _ugCompassArrowPos = new Vector2(float.MinValue, float.MinValue);   // 去抖缓存：箭头位置
        private static float _ugCompassAng = float.MinValue;                                       // 去抖缓存：旋转角
        private static Vector2 _ugCompassNPos = new Vector2(float.MinValue, float.MinValue);       // 去抖缓存：N 字位置

        /// <summary>隐藏指北针 UGUI 物体，并失效去抖缓存（下次显示强制重写）。</summary>
        private static void UguiCompassHide()
        {
            UguiKit.SetOn(_ugCompassRoot, false);
            _ugCompassArrowPos = new Vector2(float.MinValue, float.MinValue);
            _ugCompassAng = float.MinValue;
            _ugCompassNPos = new Vector2(float.MinValue, float.MinValue);
        }

        /// <summary>回退时销毁指北针自己的物体（Canvas 是共享的，绝不能 Destroy 整个 Canvas）。</summary>
        private static void DestroyUguiCompass()
        {
            if (_ugCompassRoot != null) { UnityEngine.Object.Destroy(_ugCompassRoot.gameObject); }
            _ugCompassRoot = null;
            _ugCompassArrow = null;
            _ugCompassN = null;
            _ugCompassArrowSprite = null;
            UguiCompassHide();
        }

        private static void EnsureUguiCompass(RectTransform canvas)
        {
            if (_ugCompassRoot != null) { return; }
            _ugCompassRoot = UguiKit.FullRect(canvas, "ugui_compass");
            // 箭头：锚点/枢轴都是中心 → anchoredPosition 直接用 UguiHost.ScreenToCanvas（y 翻转，缩放恒 1 像素 1:1）
            GameObject arrowGo = new GameObject("ugui_compass_arrow", typeof(RectTransform));
            RectTransform art = (RectTransform)arrowGo.transform;
            art.SetParent(_ugCompassRoot, false);
            art.anchorMin = new Vector2(0.5f, 0.5f);
            art.anchorMax = new Vector2(0.5f, 0.5f);
            art.pivot = new Vector2(0.5f, 0.5f);
            art.sizeDelta = new Vector2(24f, 24f);
            if (_ugCompassArrowSprite == null && ArrowTexture() != null)
            {
                _ugCompassArrowSprite = UguiKit.SpriteFrom(ArrowTexture(), Vector4.zero);
            }
            Image img = arrowGo.AddComponent<Image>();
            img.sprite = _ugCompassArrowSprite;
            img.raycastTarget = false;                    // 纯显示，永不参与点击
            _ugCompassArrow = img;
            // N 字：样式对齐 IMGUI 版 _compassLabelStyle（16 号加粗居中、紫色）
            _ugCompassN = UguiKit.NewText(_ugCompassRoot, "ugui_compass_n", 0f, 0f, 26f, 22f,
                16, CompassColor, TextAnchor.MiddleCenter, true, UguiHost.Font);
        }

        /// <summary>
        /// 指北针 UGUI 每帧同步：globe 查找 / RT 本地坐标投影 / uv 计算与 OnGUICompass 完全一致
        /// （投影数学绝不能改——旧版指北针反向 bug 的根因就是有人动了坐标系）。
        /// 渲染换成共享 Canvas 下的常驻箭头 Image + “N” Text，每帧去抖同步。
        /// CompassDebug 调试叠加层保留在 IMGUI 路径（OnGUICompass）原样实现：功能回退后自动恢复，UGUI 不重复实现。
        /// </summary>
        internal static void UguiTickCompass()
        {
            try
            {
                // IMGUI 模式（UI/Mode=IMGUI 或本功能已回退）：隐藏 UGUI 物体，交还 OnGUICompass，不创建任何物体
                if (!UguiHost.UseUgui(UguiHost.FCompass)) { UguiCompassHide(); return; }

                // ---- 数据段：照抄 OnGUICompass，仅把“不显示”的早退改为隐藏 UGUI 物体后返回 ----
                if (CompassEnable == null || !CompassEnable.Value) { UguiCompassHide(); return; }
                if (GameMain.localPlanet == null) { UguiCompassHide(); return; }      // 只在星球表面显示
                if (_globe == null)
                {
                    if (Time.unscaledTime < _compassFindAt) { UguiCompassHide(); return; }
                    _compassFindAt = Time.unscaledTime + 1f;
                    _globe = UnityEngine.Object.FindObjectOfType<UIPlanetGlobe>();
                    if (_globe == null) { UguiCompassHide(); return; }
                }
                RawImage minimap = _globe.minimap;
                UIMinimap3DControl mc = _globe.minimapControl;
                if (minimap == null || !minimap.enabled || mc == null || mc.cam == null || mc.globeBodyRenderer == null) { UguiCompassHide(); return; }
                if (!minimap.gameObject.activeInHierarchy) { UguiCompassHide(); return; }

                // ===== RT 场景 = UIMinimap3DControl 的【本地坐标系】 =====（与 OnGUICompass 逐行一致）
                Transform camT = mc.cam.transform;
                Vector3 camLocal = camT.localPosition;
                Quaternion camLocalRot = camT.localRotation;
                Vector3 bodyLocal = mc.globeBodyRenderer.transform.localPosition;
                Player mp = (GameMain.data != null && GameMain.data.mainPlayer != null) ? GameMain.data.mainPlayer : null;
                if (mp == null) { UguiCompassHide(); return; }

                Vector3 playerLocal = mp.position * (float)mc.scaleRatio;
                float radiusLocal = playerLocal.magnitude;
                if (radiusLocal < 0.01f) { radiusLocal = 0.5f; }

                Vector3 axisLocal = Vector3.up;
                if (CompassFlip != null && CompassFlip.Value) { axisLocal = -axisLocal; }

                Vector3 camDir = (camLocal - bodyLocal).normalized;
                bool nearSide = Vector3.Dot(axisLocal, camDir) > 0f;
                Vector3 drawDir;
                if (nearSide)
                {
                    drawDir = axisLocal;
                }
                else
                {
                    Vector3 viewDir = -camDir;
                    Vector3 onPlane = axisLocal - viewDir * Vector3.Dot(axisLocal, viewDir);
                    if (onPlane.sqrMagnitude < 1e-6f) { UguiCompassHide(); return; }
                    drawDir = onPlane.normalized;
                }

                Vector3 poleLocal = bodyLocal + drawDir * radiusLocal;
                Vector2 poleUv;
                ProjectMinimapLocal(poleLocal, camLocal, camLocalRot, mc.cam.fieldOfView, mc.cam.aspect, out poleUv);
                Vector2 playerUv;
                ProjectMinimapLocal(playerLocal, camLocal, camLocalRot, mc.cam.fieldOfView, mc.cam.aspect, out playerUv);

                RectTransform rt = minimap.rectTransform;
                if (_compassCorners == null) { _compassCorners = new Vector3[4]; }
                Vector3[] corners = _compassCorners;
                rt.GetWorldCorners(corners);
                Camera uiCam = minimap.canvas != null ? minimap.canvas.worldCamera : null;
                for (int i = 0; i < 4; i++)
                {
                    corners[i] = RectTransformUtility.WorldToScreenPoint(uiCam, corners[i]);
                }
                float rx0 = Mathf.Min(Mathf.Min(corners[0].x, corners[1].x), Mathf.Min(corners[2].x, corners[3].x));
                float rx1 = Mathf.Max(Mathf.Max(corners[0].x, corners[1].x), Mathf.Max(corners[2].x, corners[3].x));
                float ry0 = Mathf.Min(Mathf.Min(corners[0].y, corners[1].y), Mathf.Min(corners[2].y, corners[3].y));
                float ry1 = Mathf.Max(Mathf.Max(corners[0].y, corners[1].y), Mathf.Max(corners[2].y, corners[3].y));
                float rw = rx1 - rx0, rh = ry1 - ry0;
                if (rw < 8f || rh < 8f) { UguiCompassHide(); return; }

                Vector2 cGui = new Vector2((rx0 + rx1) * 0.5f, Screen.height - (ry0 + ry1) * 0.5f);
                Vector2 nGui = new Vector2(rx0 + poleUv.x * rw, Screen.height - (ry0 + poleUv.y * rh));

                // ---- 渲染：共享 Canvas 下的常驻物体 + 去抖同步 ----
                RectTransform canvas = UguiHost.EnsureCanvas();
                if (canvas == null) { UguiCompassHide(); return; }   // Canvas 未就绪：本帧不画（不回退，下帧重试）
                EnsureUguiCompass(canvas);

                // 箭头：从球心指向 N 方向，尖头贴近 N（与 IMGUI 版同款几何）
                Vector2 dirOut = (nGui - cGui);
                if (dirOut.sqrMagnitude < 1f) { dirOut = Vector2.right; }
                dirOut.Normalize();
                Vector2 arrowPos = nGui - dirOut * 12f;
                float ang = Mathf.Atan2(dirOut.y, dirOut.x) * Mathf.Rad2Deg;

                UguiKit.SetOn(_ugCompassRoot, true);
                Vector2 aCanvas = UguiHost.ScreenToCanvas(arrowPos.x, arrowPos.y);
                if (aCanvas != _ugCompassArrowPos)
                {
                    _ugCompassArrow.rectTransform.anchoredPosition = aCanvas;
                    _ugCompassArrowPos = aCanvas;
                }
                float uAng = -ang;   // IMGUI y 向下 / UGUI y 向上 → 旋转角取负（否则箭头镜像反转）
                if (_ugCompassAng == float.MinValue || Mathf.Abs(Mathf.DeltaAngle(uAng, _ugCompassAng)) > 0.05f)
                {
                    _ugCompassArrow.rectTransform.localRotation = Quaternion.Euler(0f, 0f, uAng);
                    _ugCompassAng = uAng;
                }
                // N 字：IMGUI 版画在 Rect(nGui.x+2, nGui.y-9, 26, 22)；左上锚点子物体直接沿用 IMGUI 坐标
                if (_ugCompassNPos.x != nGui.x + 2f || _ugCompassNPos.y != nGui.y - 9f)
                {
                    UguiKit.SetPos(_ugCompassN.rectTransform, nGui.x + 2f, nGui.y - 9f);
                    _ugCompassNPos = new Vector2(nGui.x + 2f, nGui.y - 9f);
                }
                UguiKit.SetText(_ugCompassN, "N");
                UguiKit.SetColor(_ugCompassN, CompassColor);
                bool arrowOn = _ugCompassArrowSprite != null && ArrowTexture() != null;
                UguiKit.SetOn(_ugCompassArrow, arrowOn);
            }
            catch (Exception ex)
            {
                UguiHost.FallBack(UguiHost.FCompass, "指北针", ex);
                DestroyUguiCompass();   // 只销毁指北针自己的物体（Canvas 共享）
            }
        }

        #endregion

        #region UGUI 渲染层：统计覆盖层（UguiHost.FPowerDisplay，BlueprintOffsetPlugin.Update 驱动）

        /// <summary>UGUI 数字列固定宽（IMGUI 版用 CalcSize 实测；UGUI 用固定宽度简化，数字不会超宽）。</summary>
        private const float UgFavNumW = 48f * StatsUiScale;

        private static RectTransform _ugPowerRoot;       // 统计覆盖层根（共享 Canvas 下的全屏容器）
        private static Image _ugPowerBg;                 // 深色底面板（半透明黑，纯显示不挡点击）
        private static Text _ugGenShadow, _ugGenText;    // 发电行（黑阴影 + 本体，复刻 IMGUI DrawPowerLine）
        private static Text _ugConShadow, _ugConText;    // 耗电行
        private static Text _ugScopeBtnShadow, _ugScopeBtnText;   // 范围下拉按钮文字
        private static Text _ugTimeBtnShadow, _ugTimeBtnText;     // 时间下拉按钮文字
        private static Button _ugScopeBtn, _ugTimeBtn;            // 下拉按钮本体（点击区每帧随文字移动）
        private static RectTransform _ugFavRoot;         // 收藏夹行容器
        private static RectTransform _ugDragBar;         // 拖动条（时间行上方灰色半透明条，点击可拖动整组统计）
        private static Image _ugDragBarImg;
        private static Text _ugDragBarTxt;               // 条上白色提示文字"长按移动"
        private static Vector2 _powerDragOffset;         // 整组统计的拖动偏移（屏幕像素，y 向上；含收藏夹行整体移动）
        private static bool _powerDragging;              // 正在拖动（UGUI，Input 轮询）
        private static Vector2 _powerDragGrab;           // 按下时鼠标相对偏移的抓取点
        private static float _powerContentW;             // 实测内容宽度（发电/耗电/收藏夹行 preferredWidth 最大值，帧间沿用）
        private static RectTransform _ugScopePopup;      // 范围弹层（根内后创建 → 画在主内容上层）
        private static RectTransform _ugTimePopup;       // 时间弹层（向上展开）
        private static int _ugScopeKey = int.MinValue;   // 弹层列表重建 key（经验文档第 9 节：key 判断重建）
        private static int _ugTimeKey = int.MinValue;
        private static int _ugFavKey = int.MinValue;

        /// <summary>收藏夹单行的 UGUI 物体（图标 Image + 生产/消耗数字的黑阴影与本体）。</summary>
        private sealed class UgFavRow
        {
            public Image Icon;
            public Text ProdShadow, ProdText, ConsShadow, ConsText;
        }

        private static readonly List<UgFavRow> _ugFavRows = new List<UgFavRow>(FavMaxItems);

        private static void UguiPowerHide()
        {
            _powerDragging = false;               // 隐藏时终止拖动，避免下次显示时鼠标状态残留
            UguiKit.SetOn(_ugPowerRoot, false);   // 子物体（含弹层）随之全部隐藏
        }

        /// <summary>回退时销毁统计覆盖层自己的物体（Canvas 共享，绝不能 Destroy 整个 Canvas）。</summary>
        private static void DestroyUguiPower()
        {
            if (_ugPowerRoot != null) { UnityEngine.Object.Destroy(_ugPowerRoot.gameObject); }
            _ugPowerRoot = null;
            _ugPowerBg = null;
            _ugGenShadow = _ugGenText = null;
            _ugConShadow = _ugConText = null;
            _ugScopeBtnShadow = _ugScopeBtnText = null;
            _ugTimeBtnShadow = _ugTimeBtnText = null;
            _ugFavRoot = null;
            _ugDragBar = null;
            _ugDragBarImg = null;
            _ugDragBarTxt = null;
            _powerDragging = false;
            _ugScopePopup = null;
            _ugTimePopup = null;
            _ugScopeKey = int.MinValue;
            _ugTimeKey = int.MinValue;
            _ugFavKey = int.MinValue;
            _ugFavRows.Clear();
        }

        /// <summary>去抖写 RectTransform 的位置与尺寸（IMGUI 坐标习惯，y 向下；左上锚点子物体）。</summary>
        private static void UgSetRect(RectTransform rt, float x, float y, float w, float h)
        {
            if (rt == null) { return; }
            Vector2 p = new Vector2(x, -y);
            if (rt.anchoredPosition != p) { rt.anchoredPosition = p; }
            Vector2 s = new Vector2(w, h);
            if (rt.sizeDelta != s) { rt.sizeDelta = s; }
        }

        /// <summary>验收钩子（examdrag）：拖动条几何现场 + 拖动状态（JSON 一行）。</summary>
        internal static string PowerBarDebugInfo()
        {
            try
            {
                if (_ugDragBar == null) { return "{\"command\":\"power-bar\",\"status\":\"no-bar\"}"; }
                Vector2 mp = Input.mousePosition;
                Vector2 mpDown = new Vector2(mp.x, Screen.height - mp.y);
                return "{\"command\":\"power-bar\",\"status\":\"ok\""
                    + ",\"enabled\":" + (PowerDisplayEnable != null && PowerDisplayEnable.Value ? "true" : "false")
                    + ",\"dragging\":" + (_powerDragging ? "true" : "false")
                    + ",\"offset\":[" + _powerDragOffset.x.ToString("0.0") + "," + _powerDragOffset.y.ToString("0.0") + "]"
                    + ",\"contentW\":" + _powerContentW.ToString("0.0")
                    + ",\"barPos\":[" + _ugDragBar.anchoredPosition.x.ToString("0.0") + "," + (-_ugDragBar.anchoredPosition.y).ToString("0.0") + "]"
                    + ",\"barSize\":[" + _ugDragBar.sizeDelta.x.ToString("0.0") + "," + _ugDragBar.sizeDelta.y.ToString("0.0") + "]"
                    + ",\"mouseYUp\":[" + mp.x.ToString("0.0") + "," + mp.y.ToString("0.0") + "]"
                    + ",\"mouseYDown\":[" + mpDown.x.ToString("0.0") + "," + mpDown.y.ToString("0.0") + "]"
                    + ",\"screen\":[" + Screen.width + "," + Screen.height + "]}";
            }
            catch (System.Exception ex)
            {
                return "{\"command\":\"power-bar\",\"status\":\"exception\",\"message\":\"" + ex.Message.Replace('"', '\'') + "\"}";
            }
        }

        /// <summary>建一行“黑阴影 + 本色”双层文本（复刻 IMGUI DrawPowerLine 的描边效果；均不参与点击）。</summary>
        private static void UgPowerTextPair(RectTransform parent, string name, float w, float h, int size,
                                            out Text shadow, out Text main)
        {
            // raycastTarget 必须 false：纯显示文本若可命中会把点击吃掉，盖在下拉按钮上导致按钮失灵
            shadow = UguiKit.NewText(parent, name + "_shadow", 0f, 0f, w, h, size,
                new Color(0f, 0f, 0f, 0.85f), TextAnchor.MiddleLeft, false, UguiHost.Font);
            main = UguiKit.NewText(parent, name, 0f, 0f, w, h, size,
                Color.white, TextAnchor.MiddleLeft, false, UguiHost.Font);
        }

        /// <summary>同步一对阴影/本体文本的位置（阴影右下偏移 1×StatsUiScale 像素，与 IMGUI 版一致）。</summary>
        private static void UgPowerPairPos(Text shadow, Text main, float x, float y)
        {
            UguiKit.SetPos(shadow != null ? shadow.rectTransform : null, x + 1f * StatsUiScale, y + 1f * StatsUiScale);
            UguiKit.SetPos(main != null ? main.rectTransform : null, x, y);
        }

        /// <summary>透明底点击区按钮（底图透明但 raycastTarget=true，文字另挂；transition=None 自管颜色）。</summary>
        private static Button UgPowerButton(RectTransform parent, string name, float x, float y, float w, float h)
        {
            RectTransform rt = UguiKit.NewRect(parent, name, x, y, w, h);
            Image bg = rt.gameObject.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0f);    // 收起态底色透明（与 IMGUI 版一致：只显示文字）
            bg.raycastTarget = true;                 // 背景必须可点
            Button b = rt.gameObject.AddComponent<Button>();
            b.targetGraphic = bg;
            b.transition = Selectable.Transition.None;
            UguiKit.AttachBounce(b);                       // 按压回弹（统一交互反馈）
            return b;
        }

        /// <summary>弹层里的一个选项按钮（深色底、选中染绿；与 IMGUI 弹出项同配色）。</summary>
        private static Button UgDdItem(RectTransform parent, string name, float x, float y, float w, float h,
                                       string label, bool sel, Action onClick)
        {
            RectTransform rt = UguiKit.NewRect(parent, name, x, y, w, h);
            Image bg = rt.gameObject.AddComponent<Image>();
            bg.color = sel ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.2f, 0.23f, 0.28f, 0.96f);
            bg.raycastTarget = true;
            Button b = rt.gameObject.AddComponent<Button>();
            b.targetGraphic = bg;
            b.transition = Selectable.Transition.None;
            Text t = UguiKit.NewText(rt, "label", 2f * StatsUiScale, 0f, w - 4f * StatsUiScale, h,
                (int)(13 * StatsUiScale), Color.white, TextAnchor.MiddleLeft, true, UguiHost.Font);
            t.text = label ?? string.Empty;
            b.onClick.AddListener(delegate { onClick(); });
            UguiKit.AttachBounce(b);                       // 按压回弹（统一交互反馈）
            return b;
        }

        /// <summary>销毁某容器下的全部子物体（弹层列表重建用）。</summary>
        private static void UgClearChildren(RectTransform rt)
        {
            if (rt == null) { return; }
            for (int i = rt.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.Destroy(rt.GetChild(i).gameObject);
            }
        }

        private static void EnsureUguiPower(RectTransform canvas)
        {
            if (_ugPowerRoot != null) { return; }
            _ugPowerRoot = UguiKit.FullRect(canvas, "ugui_power");
            int numSize = (int)(14 * StatsUiScale);

            // 背景面板：全透明（用户要求透明背景；仍保留 bg 物体做尺寸同步占位）
            RectTransform bgRt = UguiKit.NewRect(_ugPowerRoot, "bg", 0f, 0f, 100f, 100f);
            _ugPowerBg = bgRt.gameObject.AddComponent<Image>();
            _ugPowerBg.color = new Color(0f, 0f, 0f, 0f);
            _ugPowerBg.raycastTarget = false;        // 纯显示：点面板空白处照常点游戏（与 IMGUI 行为一致）

            // 范围/时间两个下拉：透明底按钮 + 阴影文字（副作用与 IMGUI 版完全相同：切换弹层互斥）
            Button scopeBtn = UgPowerButton(_ugPowerRoot, "scopeBtn", 0f, 0f, 148f * StatsUiScale, 20f * StatsUiScale);
            _ugScopeBtn = scopeBtn;
            UgPowerTextPair(_ugPowerRoot, "scopeTxt", 148f * StatsUiScale, 20f * StatsUiScale, numSize,
                out _ugScopeBtnShadow, out _ugScopeBtnText);
            scopeBtn.onClick.AddListener(delegate
            {
                _powerScopeOpen = !_powerScopeOpen;
                _powerTimeOpen = false;
            });
            Button timeBtn = UgPowerButton(_ugPowerRoot, "timeBtn", 0f, 0f, 118f * StatsUiScale, 20f * StatsUiScale);
            _ugTimeBtn = timeBtn;
            UgPowerTextPair(_ugPowerRoot, "timeTxt", 118f * StatsUiScale, 20f * StatsUiScale, numSize,
                out _ugTimeBtnShadow, out _ugTimeBtnText);
            timeBtn.onClick.AddListener(delegate
            {
                _powerTimeOpen = !_powerTimeOpen;
                _powerScopeOpen = false;
            });

            // 发电/耗电两行
            UgPowerTextPair(_ugPowerRoot, "gen", 200f * StatsUiScale, 19f * StatsUiScale, numSize,
                out _ugGenShadow, out _ugGenText);
            UgPowerTextPair(_ugPowerRoot, "con", 200f * StatsUiScale, 19f * StatsUiScale, numSize,
                out _ugConShadow, out _ugConText);

            // 收藏夹行容器（行内容按 key 重建）
            _ugFavRoot = UguiKit.NewRect(_ugPowerRoot, "fav", 0f, 0f, 0f, 0f);

            // 拖动条：时间行上方的灰色半透明横条，按住可拖动整组统计（含收藏夹筛选行）
            _ugDragBar = UguiKit.NewRect(_ugPowerRoot, "dragBar", 0f, 0f, 100f, 10f);
            _ugDragBarImg = _ugDragBar.gameObject.AddComponent<Image>();
            _ugDragBarImg.color = new Color(0.55f, 0.55f, 0.55f, 0.45f);
            _ugDragBarImg.raycastTarget = true;      // 挡住穿透：拖动条上按下不点游戏
            _ugDragBarTxt = UguiKit.NewText(_ugPowerRoot, "dragBarTxt", 0f, 0f, 100f, 10f, (int)(10f * StatsUiScale),
                Color.white, TextAnchor.MiddleLeft, false, UguiHost.Font);   // 提示文字，纯显示不挡点击
            UguiKit.SetText(_ugDragBarTxt, "长按移动");

            // 弹层：在主内容之后创建（同为 root 子物体，后创建 = 画在上层）；不需要全屏 blocker
            _ugScopePopup = UguiKit.NewRect(_ugPowerRoot, "scopePopup", 0f, 0f, 100f, 10f);
            _ugTimePopup = UguiKit.NewRect(_ugPowerRoot, "timePopup", 0f, 0f, 100f, 10f);
            UguiKit.SetOn(_ugScopePopup, false);
            UguiKit.SetOn(_ugTimePopup, false);
        }

        /// <summary>
        /// 统计覆盖层 UGUI 每帧同步：数据采集复用 RefreshPowerStats / RefreshFavoriteRows（0.5 秒节流在内部）；
        /// 布局算法（left/cardTop/groupBottom 等）与 OnGUIPowerDisplay 完全一致；渲染全部换成共享 Canvas 常驻物体。
        /// </summary>
        internal static void UguiTickPower()
        {
            try
            {
                // IMGUI 模式：隐藏 UGUI 物体，交还 OnGUIPowerDisplay，不创建任何物体
                if (!UguiHost.UseUgui(UguiHost.FPowerDisplay)) { UguiPowerHide(); return; }
                if (PowerDisplayEnable == null || !PowerDisplayEnable.Value) { UguiPowerHide(); return; }
                PlanetData planet = GameMain.localPlanet;          // 离开星球（太空/星系视图）时为 null，不中断显示
                if (GameMain.data == null || GameMain.data.statistics == null || GameMain.data.statistics.production == null) { UguiPowerHide(); return; }

                // 找/复用星球卡片（与指北针共用 _globe 缓存与重查节流）
                if (_globe == null)
                {
                    if (Time.unscaledTime < _compassFindAt) { UguiPowerHide(); return; }
                    _compassFindAt = Time.unscaledTime + 1f;
                    _globe = UnityEngine.Object.FindObjectOfType<UIPlanetGlobe>();
                    if (_globe == null) { UguiPowerHide(); return; }
                }
                RawImage minimap = _globe.minimap;
                if (minimap == null || !minimap.enabled || !minimap.gameObject.activeInHierarchy)
                {
                    minimap = _globe.spaceMinimap;                 // 太空/星系视图 fallback（与 IMGUI 版一致）
                }
                if (minimap == null || !minimap.enabled || !minimap.gameObject.activeInHierarchy) { UguiPowerHide(); return; }

                UIRoot rootUi = UIRoot.instance;
                UIStatisticsWindow statWin = (rootUi != null && rootUi.uiGame != null) ? rootUi.uiGame.statWindow : null;
                int timeLevel = PowerTimeLevel != null ? PowerTimeLevel.Value : 0;
                if (timeLevel < 0 || timeLevel > 5) { timeLevel = 0; }

                // 数据采集复用（0.5 秒一次：发电/耗电/范围同步/收藏夹 RefreshFavoriteRows）
                RefreshPowerStats(planet, statWin, timeLevel);

                // ---- 布局：与 OnGUIPowerDisplay 的 left/cardTop/groupBottom 算法完全一致 ----
                RectTransform rt = minimap.rectTransform;
                if (_compassCorners == null) { _compassCorners = new Vector3[4]; }
                Vector3[] corners = _compassCorners;
                rt.GetWorldCorners(corners);
                Camera uiCam = minimap.canvas != null ? minimap.canvas.worldCamera : null;
                for (int i = 0; i < 4; i++)
                {
                    corners[i] = RectTransformUtility.WorldToScreenPoint(uiCam, corners[i]);
                }
                float rx0 = Mathf.Min(Mathf.Min(corners[0].x, corners[1].x), Mathf.Min(corners[2].x, corners[3].x));
                float rx1 = Mathf.Max(Mathf.Max(corners[0].x, corners[1].x), Mathf.Max(corners[2].x, corners[3].x));
                float ry0 = Mathf.Min(Mathf.Min(corners[0].y, corners[1].y), Mathf.Min(corners[2].y, corners[3].y));
                float ry1 = Mathf.Max(Mathf.Max(corners[0].y, corners[1].y), Mathf.Max(corners[2].y, corners[3].y));
                if (rx1 - rx0 < 60f || Screen.height - ry0 < 60f) { UguiPowerHide(); return; }

                float leftBase = rx0 + 8f;
                // 位置改为屏幕左上固定区（用户指定：移到手动研究面板下方、约屏幕高度 24%~38% 处），
                // 不再跟随统计卡片；顶部留出手动研究 UI 的高度。
                float baseBottom = Screen.height * 0.38f;          // 块底部 = 屏幕高度 38% 处
                float lineH = 19f * StatsUiScale;
                float ddH = 20f * StatsUiScale;
                float ddWScope = 148f * StatsUiScale;
                float ddWTime = 118f * StatsUiScale;
                float totalH = ddH * 2f + lineH * 2f;
                int favRows0 = Mathf.Min(_favItemIds.Count, FavMaxItems);
                // 应用拖动偏移（整组移动：时间/范围/发电/耗电/收藏夹行一起），并夹在屏幕内
                float maxGroupBottom = Screen.height - 2f * StatsUiScale - favRows0 * FavLineH;
                float offX = Mathf.Clamp(_powerDragOffset.x, 4f - leftBase, Screen.width - 60f - leftBase);
                float offY = Mathf.Clamp(_powerDragOffset.y, totalH - baseBottom, maxGroupBottom - baseBottom);
                float left = leftBase + offX;
                float groupBottom = Mathf.Max(baseBottom + offY, totalH);
                if (groupBottom < totalH) { groupBottom = totalH; }
                float timeY = groupBottom - totalH;
                int favRows = favRows0;
                float favBottom = groupBottom + 2f * StatsUiScale + favRows * FavLineH;
                float barH = 14f * StatsUiScale;               // 拖动条高度（深色底面板需要罩住它）

                RectTransform canvas = UguiHost.EnsureCanvas();
                if (canvas == null) { UguiPowerHide(); return; }   // Canvas 未就绪：本帧不画（不回退，下帧重试）
                EnsureUguiPower(canvas);
                UguiKit.SetOn(_ugPowerRoot, true);

                // 深色底面板：罩住 拖动条 → 收藏夹末行（宽度用实测内容宽，与拖动条一致）
                UgSetRect(_ugPowerBg.rectTransform, left - 4f * StatsUiScale, timeY - barH - 4f * StatsUiScale,
                          _powerContentW + 8f * StatsUiScale, favBottom - timeY + barH + 6f * StatsUiScale);

                // 拖动条：时间行上方，与下方文字同宽（发电/耗电/收藏夹行实测宽取最大），按住拖动整组统计
                // 宽度用 Text.preferredWidth 实测（与 IMGUI CalcSize 同效），不再用固定 200*scale 导致的半宽
                {
                    float genW = _ugGenText != null ? _ugGenText.preferredWidth : 0f;
                    float conW = _ugConText != null ? _ugConText.preferredWidth : 0f;
                    float favW = 0f;
                    for (int i = 0; i < _ugFavRows.Count; i++)
                    {
                        UgFavRow r = _ugFavRows[i];
                        if (r == null || r.ProdText == null) { continue; }
                        float rowW = FavIconSize + 4f * StatsUiScale + UgFavNumW
                                     + (r.ConsText != null && r.ConsText.gameObject.activeSelf
                                        ? FavNumGap + r.ConsText.preferredWidth
                                        : Mathf.Max(r.ProdText.preferredWidth, UgFavNumW));
                        if (rowW > favW) { favW = rowW; }
                    }
                    float contentW = Mathf.Max(Mathf.Max(genW, conW), favW) + 2f * StatsUiScale;
                    if (contentW < 120f * StatsUiScale) { contentW = 120f * StatsUiScale; }
                    _powerContentW = contentW;
                }
                Rect barRect = new Rect(left, timeY - barH - 2f * StatsUiScale, _powerContentW, barH);
                {
                    // 关键：Input.mousePosition 是 y 向上（左下原点），而 barRect/布局是 UgSetRect 的 y 向下
                    // （左上原点）坐标系——必须翻转 y 再做命中/拖动，否则 Contains 永远不成立、拖不动（4.2.72 实测 bug）
                    Vector2 mp = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                    if (Input.GetMouseButtonDown(0) && barRect.Contains(mp))
                    {
                        _powerDragging = true;
                        _powerDragGrab = mp - _powerDragOffset;
                    }
                    else if (_powerDragging && Input.GetMouseButtonUp(0))
                    {
                        _powerDragging = false;
                    }
                    if (_powerDragging && Input.GetMouseButton(0))
                    {
                        _powerDragOffset = mp - _powerDragGrab;
                    }
                    if (_ugDragBarImg != null)
                    {
                        _ugDragBarImg.color = _powerDragging
                            ? new Color(0.75f, 0.85f, 1f, 0.6f)
                            : new Color(0.55f, 0.55f, 0.55f, 0.45f);   // 拖动中高亮反馈
                    }
                }
                UgSetRect(_ugDragBar, barRect.x, barRect.y, barRect.width, barRect.height);
                if (_ugDragBarTxt != null)
                {
                    // 白色提示文字画在条上（左对齐、留 6*scale 缩进，比条窄避免溢出）
                    UgSetRect(_ugDragBarTxt.rectTransform, barRect.x + 6f * StatsUiScale, barRect.y,
                              barRect.width - 10f * StatsUiScale, barRect.height);
                }

                // 时间下拉（最上排，当前星球正上方）+ 范围下拉（时间行正下方）
                // 注意：不能挪 root（拉伸锚定的全屏容器，发电/耗电/收藏夹行都按 root 内绝对坐标定位），
                // 每行各自用 UgPowerPairPos/UgSetRect 定位即可。
                UgPowerPairPos(_ugTimeBtnShadow, _ugTimeBtnText, left + 1f * StatsUiScale, timeY + 1f * StatsUiScale);
                UguiKit.SetText(_ugTimeBtnShadow, _timeDdText);
                UguiKit.SetText(_ugTimeBtnText, _timeDdText);
                if (_ugTimeBtn != null) UgSetRect(_ugTimeBtn.transform as RectTransform, left, timeY, ddWTime, ddH);
                UgPowerPairPos(_ugScopeBtnShadow, _ugScopeBtnText, left + 1f * StatsUiScale, timeY + ddH + 1f * StatsUiScale);
                UguiKit.SetText(_ugScopeBtnShadow, _scopeDdText);
                UguiKit.SetText(_ugScopeBtnText, _scopeDdText);
                if (_ugScopeBtn != null) UgSetRect(_ugScopeBtn.transform as RectTransform, left, timeY + ddH, ddWScope, ddH);

                // 发电/耗电两行（颜色同 IMGUI 版 PowerGenColor/PowerConColor，阴影恒黑）
                UgPowerPairPos(_ugGenShadow, _ugGenText, left, groupBottom - lineH * 2f);
                UguiKit.SetText(_ugGenShadow, _genLineText);
                UguiKit.SetText(_ugGenText, _genLineText);
                UguiKit.SetColor(_ugGenText, PowerGenColor);
                UgPowerPairPos(_ugConShadow, _ugConText, left, groupBottom - lineH);
                UguiKit.SetText(_ugConShadow, _conLineText);
                UguiKit.SetText(_ugConText, _conLineText);
                UguiKit.SetColor(_ugConText, PowerConColor);

                // 点击外部收起弹层：无全屏 blocker（点外面就点游戏），但鼠标按下且不在自己 UI 上时收起，
                // 近似 IMGUI 版“点弹层以外区域关闭”的行为
                if ((_powerScopeOpen || _powerTimeOpen) && Input.GetMouseButtonDown(0))
                {
                    UnityEngine.EventSystems.EventSystem es = UnityEngine.EventSystems.EventSystem.current;
                    if (es == null || !es.IsPointerOverGameObject())
                    {
                        _powerScopeOpen = false;
                        _powerTimeOpen = false;
                    }
                }
                SyncScopePopup(left, timeY + ddH * 2f + 2f * StatsUiScale, ddWScope, ddH);
                SyncTimePopup(left, timeY, ddWTime, ddH);
                SyncFavRows(left, groupBottom, favRows);
            }
            catch (Exception ex)
            {
                UguiHost.FallBack(UguiHost.FPowerDisplay, "统计覆盖层", ex);
                DestroyUguiPower();   // 只销毁统计覆盖层自己的物体（Canvas 共享）
            }
        }

        /// <summary>范围弹层同步：位置/尺寸每帧去抖写；选项列表按 key（数量+选中项+取值哈希）判断重建。</summary>
        private static void SyncScopePopup(float x, float y, float w, float ddH)
        {
            UguiKit.SetOn(_ugScopePopup, _powerScopeOpen);
            if (!_powerScopeOpen) { return; }
            float h = ddH * Mathf.Max(1, _astroNames.Count) + 4f * StatsUiScale;
            UgSetRect(_ugScopePopup, x, y, w, h);
            int key = _astroNames.Count * 7919 + _astroSelIdx + 7;
            for (int i = 0; i < _astroNames.Count; i++)
            {
                key = unchecked(key * 31 + _astroValues[i] + _astroNames[i].GetHashCode());
            }
            if (key != _ugScopeKey)
            {
                _ugScopeKey = key;
                UgClearChildren(_ugScopePopup);
                for (int i = 0; i < _astroNames.Count; i++)
                {
                    int idx = i;   // 闭包捕获用局部副本
                    bool sel = i == _astroSelIdx;
                    UgDdItem(_ugScopePopup, "item" + i, 0f, 2f * StatsUiScale + i * ddH, w, ddH,
                        _astroNames[i], sel, delegate { UgScopePicked(idx); });
                }
            }
        }

        /// <summary>范围弹层选中：副作用与 IMGUI 版完全相同（写回面板 astroBox/astroFilter + RefreshAll + 立即刷新）。</summary>
        private static void UgScopePicked(int i)
        {
            if (i < 0 || i >= _astroValues.Count) { _powerScopeOpen = false; return; }
            if (i != _astroSelIdx)
            {
                try
                {
                    UIRoot rootUi = UIRoot.instance;
                    UIStatisticsWindow statWin = (rootUi != null && rootUi.uiGame != null) ? rootUi.uiGame.statWindow : null;
                    if (statWin != null)
                    {
                        UIComboBox clickBox = GetPanelAstroBox(statWin);
                        int bi = (clickBox != null && clickBox.ItemsData != null)
                            ? clickBox.ItemsData.IndexOf(_astroValues[i]) : -1;
                        if (clickBox != null && bi >= 0)
                        {
                            clickBox.itemIndex = bi;               // 面板下拉框选中项同步
                        }
                        if (statWin.astroFilter != _astroValues[i])
                        {
                            statWin.astroFilter = _astroValues[i]; // 真正生效的统计范围
                            statWin.RefreshAll();                  // 面板列表按新范围重算
                        }
                    }
                }
                catch { }
                _powerRefreshAt = -99f;        // 立即按新范围刷新
            }
            _powerScopeOpen = false;
        }

        /// <summary>时间弹层同步：向上展开（总计在最上、1 分钟紧邻按钮），列表按 key 判断重建。</summary>
        private static void SyncTimePopup(float x, float timeY, float w, float ddH)
        {
            UguiKit.SetOn(_ugTimePopup, _powerTimeOpen);
            if (!_powerTimeOpen) { return; }
            float popupH = ddH * FavTimeLevelCount + 5f * StatsUiScale;
            UgSetRect(_ugTimePopup, x, timeY - popupH, w, popupH);
            int timeLevel = PowerTimeLevel != null ? PowerTimeLevel.Value : 0;
            if (timeLevel < 0 || timeLevel > 5) { timeLevel = 0; }
            int key = timeLevel + 11;
            if (key != _ugTimeKey)
            {
                _ugTimeKey = key;
                UgClearChildren(_ugTimePopup);
                for (int i = 0; i < FavTimeLevelCount; i++)
                {
                    int idx = i;
                    float slot = FavTimeLevelCount - 1 - i;    // 槽位倒序：总计在最上
                    UgDdItem(_ugTimePopup, "item" + i, 0f, 2f * StatsUiScale + slot * ddH, w, ddH,
                        TimeName(i), i == timeLevel, delegate { UgTimePicked(idx); });
                }
            }
        }

        /// <summary>时间弹层选中：副作用与 IMGUI 版完全相同（写回 PowerTimeLevel cfg + 立即刷新）。</summary>
        private static void UgTimePicked(int i)
        {
            int cur = PowerTimeLevel != null ? PowerTimeLevel.Value : 0;
            if (i != cur)
            {
                if (PowerTimeLevel != null) { PowerTimeLevel.Value = i; SaveQuiet(); }
                _powerRefreshAt = -99f;        // 立即按新时间档刷新
            }
            _powerTimeOpen = false;
        }

        /// <summary>
        /// 收藏夹行同步：行集合按 key（行数 + 物品 id + 是否击杀行）判断重建；
        /// 图标用 RawImage（texture = favSprite.texture、uvRect = favUv，与 IMGUI DrawTextureWithTexCoords 同源），
        /// 数字文本每帧 SetText/SetColor 去抖同步（文本 0.5 秒才变一次，实际写入极少）。
        /// </summary>
        private static void SyncFavRows(float left, float groupBottom, int favRows)
        {
            int key = favRows + 3;
            for (int r = 0; r < favRows; r++)
            {
                key = unchecked(key * 31 + _favItemIds[r] * 2 + (_favKills[r] ? 1 : 0));
            }
            if (key != _ugFavKey)
            {
                _ugFavKey = key;
                UgClearChildren(_ugFavRoot);
                _ugFavRows.Clear();
                int numSize = (int)(14 * StatsUiScale);
                for (int r = 0; r < favRows; r++)
                {
                    UgFavRow row = new UgFavRow();
                    RectTransform irt = UguiKit.NewRect(_ugFavRoot, "icon" + r, 0f, 0f, FavIconSize, FavIconSize);
                    Image icon = irt.gameObject.AddComponent<Image>();
                    icon.raycastTarget = false;            // 纯显示图标，永不参与点击
                    icon.preserveAspect = true;
                    row.Icon = icon;
                    UgPowerTextPair(_ugFavRoot, "favp" + r, UgFavNumW, FavLineH, numSize,
                        out row.ProdShadow, out row.ProdText);
                    UgPowerTextPair(_ugFavRoot, "favc" + r, UgFavNumW, FavLineH, numSize,
                        out row.ConsShadow, out row.ConsText);
                    _ugFavRows.Add(row);
                }
            }

            for (int r = 0; r < favRows; r++)
            {
                UgFavRow row = _ugFavRows[r];
                float favY = groupBottom + 2f * StatsUiScale + r * FavLineH;
                Sprite favSprite = _favIcons[r];
                if (favSprite != null)
                {
                    UguiKit.SetOn(row.Icon, true);
                    if (row.Icon.sprite != favSprite) { row.Icon.sprite = favSprite; }   // Image 直接用 Sprite（uv 由 sprite 自带，无需手算 uvRect）
                    UgSetRect(row.Icon.transform as RectTransform, left, favY, FavIconSize, FavIconSize);   // 图标必须每帧定位（旧版漏了 → 停在角落不可见）
                }
                else
                {
                    UguiKit.SetOn(row.Icon, false);
                }
                float numX = left + FavIconSize + 4f * StatsUiScale;
                UgPowerPairPos(row.ProdShadow, row.ProdText, numX, favY);
                UguiKit.SetText(row.ProdShadow, _favProdTexts[r]);
                UguiKit.SetText(row.ProdText, _favProdTexts[r]);
                UguiKit.SetColor(row.ProdText, _favKills[r] ? FavKillColor : FavProdColor);
                bool hasCons = !_favKills[r];
                UguiKit.SetOn(row.ConsShadow, hasCons);    // 击杀行只有单个数值：消耗一对整体隐藏
                UguiKit.SetOn(row.ConsText, hasCons);
                if (hasCons)
                {
                    UgPowerPairPos(row.ConsShadow, row.ConsText, numX + UgFavNumW + FavNumGap, favY);
                    UguiKit.SetText(row.ConsShadow, _favConsTexts[r]);
                    UguiKit.SetText(row.ConsText, _favConsTexts[r]);
                    UguiKit.SetColor(row.ConsText, FavConsColor);
                }
            }
        }

        #endregion
    }

    /// <summary>
    /// 建造师模式：前置跳过 Player.UseHandItems(int useCnt, out int useInc)。
    /// 手上物品不扣、useInc 置 0、按请求数返回"已全部消耗"。
    /// （v1.7.13 旧实现误把 __1 当作剩余数量——实际 __1 是 out useInc，入口恒为 0，
    /// 导致调用方以为"一件都没扣到手"而继续走真实背包扣料。v1.7.14 修正为 __result = __0。）
    /// </summary>
    [HarmonyPatch(typeof(Player), "UseHandItems")]
    internal static class Patch_BuilderMode
    {
        private static bool Prefix(ref int __result, int __0, ref int __1)
        {
            if (!BuildFeatures.BuilderModeOn) { return true; }
            __1 = 0;          // 增益副本(useInc)置 0
            __result = __0;   // 按调用方的请求数返回"已全部消耗"
            return false;
        }
    }

    /// <summary>
    /// 建造师模式：底部建造栏（UIBuildMenu 的 childNumTexts，即 F1~F10 快捷建筑栏的数字）
    /// 后置覆盖为 888。只改 UI 显示，**完全不改动背包物品**；配合 UseHandItems 免扣补丁，
    /// 即使背包里没有物品也能正常放置建造（放置不消耗任何东西）。
    /// </summary>
    [HarmonyPatch(typeof(UIBuildMenu), "_OnUpdate")]
    internal static class Patch_BuilderModeBuildBarCount
    {
        private static void Postfix(UIBuildMenu __instance)
        {
            try
            {
                if (BuildFeatures.BuilderModeEnable == null || !BuildFeatures.BuilderModeEnable.Value) { return; }
                Text[] numTexts = __instance.childNumTexts;
                if (numTexts == null) { return; }
                for (int i = 0; i < numTexts.Length; i++)
                {
                    Text t = numTexts[i];
                    if (t != null) { t.text = BuildFeatures.BuilderBarCountText; }
                }
            }
            catch
            {
                // 不允许影响建造栏 UI
            }
        }
    }

    /// <summary>
    /// 建造师模式“接管背包”：开启期间，玩家背包 StorageComponent.GetItemCount(int) 查询一律返回 888
    /// （不再读真实背包）。原版所有“物品不足”判定（建造栏选中、摆放红字条件、
    /// CreatePrebuilds 扣料检查、自动补充等）全部放行，背包物品全程不读不改。
    /// 只接管玩家背包：仓库/物流站等其它容器的数量查询照常，避免影响物流逻辑。
    /// 注意：若安装了 DeliverySlotsTweaks，其转译补丁会把 UI 里的 GetItemCount 调用点
    /// 重定向到它自己的静态方法（见 Patch_BuilderModeDstGic），那部分由专属补丁接管。
    /// 关闭建造师模式 → 完全恢复原版背包判定。
    /// </summary>
    [HarmonyPatch(typeof(StorageComponent), "GetItemCount", new Type[] { typeof(int) })]
    internal static class Patch_BuilderModeItemCount
    {
        private static bool Prefix(StorageComponent __instance, ref int __result)
        {
            if (!BuildFeatures.BuilderModeOn) { return true; }
            if (!BuildFeatures.IsPlayerPackage(__instance)) { return true; }
            __result = BuildFeatures.BuilderTakeOverCount;
            return false;
        }
    }

    /// <summary>
    /// 建造师模式：StorageComponent.GetItemCount(int itemId, out int inc) 重载
    /// （部分 UI/系统走这个重载查背包数量）。语义与上面的 (int) 重载一致。
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_BuilderModeItemCountInc
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase m = AccessTools.Method(typeof(StorageComponent), "GetItemCount", new Type[]
            {
                typeof(int), typeof(int).MakeByRefType()
            });
            if (m != null) { yield return m; }
        }

        private static bool Prefix(StorageComponent __instance, ref int __1, ref int __result)
        {
            if (!BuildFeatures.BuilderModeOn) { return true; }
            if (!BuildFeatures.IsPlayerPackage(__instance)) { return true; }
            __1 = 0;   // inc 置 0
            __result = BuildFeatures.BuilderTakeOverCount;
            return false;
        }
    }

    /// <summary>
    /// 建造师模式：PlayerPackageUtility.GetPackageItemCount(int)（原版“背包+配送槽”合并数量查询，
    /// CheatEnabler 的建筑师模式同样接管了它）。只接管本人机甲的 utility。
    /// </summary>
    [HarmonyPatch(typeof(PlayerPackageUtility), "GetPackageItemCount")]
    internal static class Patch_BuilderModePpuItemCount
    {
        private static bool Prefix(PlayerPackageUtility __instance, ref int __result)
        {
            if (!BuildFeatures.BuilderModeOn) { return true; }
            try
            {
                if (GameMain.data == null || GameMain.data.mainPlayer == null) { return true; }
                if ((object)__instance.player != (object)GameMain.data.mainPlayer) { return true; }
            }
            catch { return true; }
            __result = BuildFeatures.BuilderTakeOverCount;
            return false;
        }
    }

    /// <summary>
    /// 建造师模式：点击建造栏选中建筑后，实际“拿材料”走的是
    /// StorageComponent.TakeTailItems(ref itemId, ref count, out inc, bool useBan)
    /// （BuildTool_Click.CreatePrebuilds / DoUpgradeObject / TakeItemFromPlayer / 自动补充等）。
    /// 语义：count 入参=请求数量，出参=实际拿到数量（拿不够就小于请求 → 调用方判“物品不足”）。
    /// 开启建造师模式且目标容器是玩家背包时跳过原方法：count 保持请求值（视为全部拿够）、
    /// inc 置 0、背包格子一个都不动 —— 背包物品完全不被改动。
    /// 只对玩家背包生效：仓库/物流站等其它容器照常工作，避免凭空复制物品。
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_BuilderModeTakeTailItems
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase m = AccessTools.Method(typeof(StorageComponent), "TakeTailItems", new Type[]
            {
                typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(bool)
            });
            if (m != null) { yield return m; }
        }

        private static bool Prefix(StorageComponent __instance, ref int __2)
        {
            if (!BuildFeatures.BuilderModeOn) { return true; }
            if (!BuildFeatures.IsPlayerPackage(__instance)) { return true; }
            __2 = 0;   // inc(__2) 置 0：跳过原方法 → 不扣任何物品
            return false;
            // 语义：count(__1) 不动 = 请求多少“拿到”多少；inc(__2)=0 表示无增量。
            // 注意目标签名是 TakeTailItems(ref itemId, ref count, out inc, bool useBan)，
            // __N 索引不含 this：__0=itemId, __1=count, __2=inc, __3=useBan(bool) ——
            // 旧版本把 __3 当 inc 写 0 是错的（那会把 useBan 置 false 而不是清 inc）。
        }
    }

    /// <summary>
    /// 建造师模式：StorageComponent.TakeItem(int itemId, int count, out int inc) -> int
    /// （炮塔弹药填充等扣料口）。语义：返回实际拿到数量。
    /// 开启建造师模式且目标容器是玩家背包时跳过原方法：返回请求数、inc 置 0、不改动背包。
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_BuilderModeTakeItem
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase m = AccessTools.Method(typeof(StorageComponent), "TakeItem", new Type[]
            {
                typeof(int), typeof(int), typeof(int).MakeByRefType()
            });
            if (m != null) { yield return m; }
        }

        private static bool Prefix(StorageComponent __instance, int __1, ref int __2, ref int __result)
        {
            if (!BuildFeatures.BuilderModeOn) { return true; }
            if (!BuildFeatures.IsPlayerPackage(__instance)) { return true; }
            __2 = 0;          // inc 置 0
            __result = __1;   // 视为全部拿够
            return false;
        }
    }

    /// <summary>
    /// 建造师模式：摆放预览“物品不足”红字清除。
    /// 五个建造工具的 CheckBuildConditions 里，材料检查读的是 BuildTool.tmpPackage ——
    /// 游戏每帧从真实背包复制出来的快照 StorageComponent（IL 已逆向确认，
    /// CheatEnabler 的建筑师模式也是盯着这个字段做的）。该实例与 player.package 引用不同，
    /// 上面的“只对玩家背包生效”的数量接管对它不生效 → 背包为空时预览被标上
    /// EBuildCondition.NotEnoughItem(=2)，悬停报红字“物品不足”且无法摆放。
    /// 这里在后置里把 NotEnoughItem 位清掉：建造师模式开启期间预览永远不因材料变红，
    /// 实际扣料由免拿补丁兜底（背包不动）。其余失败条件照常保留。
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_BuilderModeNoItemCheck
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(BuildTool_Click), "CheckBuildConditions");
            yield return AccessTools.Method(typeof(BuildTool_Inserter), "CheckBuildConditions");
            yield return AccessTools.Method(typeof(BuildTool_Path), "CheckBuildConditions");
            yield return AccessTools.Method(typeof(BuildTool_BlueprintPaste), "CheckBuildConditions");
            yield return AccessTools.Method(typeof(BuildTool_Addon), "CheckBuildConditions");
        }

        private static void Postfix(BuildTool __instance, ref bool __result)
        {
            try
            {
                if (!BuildFeatures.BuilderModeOn) { return; }
                List<BuildPreview> bps = __instance.buildPreviews;
                if (bps == null || bps.Count == 0) { return; }
                bool anyFail = false;
                for (int i = 0; i < bps.Count; i++)
                {
                    BuildPreview bp = bps[i];
                    if (bp == null) { continue; }
                    // EBuildCondition 是顺序枚举（不能位运算）：Collide=34、Occupied=35 都含
                    // NotEnoughItem=2 的 bit2，位掩码清位会把它们改写成 32/33（条件值被破坏）。
                    // 这里按值精确比较：只清「恰好等于 NotEnoughItem」的条件位。
                    EBuildCondition c = bp.condition;
                    if (c == EBuildCondition.NotEnoughItem)
                    {
                        bp.condition = EBuildCondition.Ok;
                    }
                    else if (c != EBuildCondition.Ok)
                    {
                        anyFail = true;
                    }
                }
                // 若清掉材料位后已无任何失败条件，放行摆放结果
                if (!__result && !anyFail) { __result = true; }
            }
            catch
            {
                // 不允许影响建造流程
            }
        }
    }

    // ---------------- DeliverySlotsTweaks（送货槽/配送背包，starfi5h）兼容 ----------------
    // 该 mod 的 DeliveryPackagePatch.UIBuildMenu_Transpiler / CheckBuildConditions_Transpiler
    // 会把建造相关方法里“按名字匹配”的 GetItemCount / TakeItem / TakeTailItems 调用点
    // 整体改写为它自己的静态方法（DeliveryPackagePatch.GetItemCount 等，读真实背包+配送背包），
    // 导致本 mod 对 StorageComponent 原方法的接管在该 mod 环境下失效
    // （典型症状：建造师模式开启后点击建造栏仍提示“物品不足，双击打开合成器”）。
    // 以下三个前缀在运行时探测到 DeliverySlotsTweaks 时由 BlueprintOffsetPlugin 手动挂载到
    // 对应静态方法上，语义与上面原版补丁一致（888 / 全拿 / 不改背包）。

    /// <summary>接管 DeliverySlotsTweaks.DeliveryPackagePatch.GetItemCount(StorageComponent,int)。</summary>
    internal static class Patch_BuilderModeDstGic
    {
        public static bool Prefix(StorageComponent __0, ref int __result)
        {
            if (!BuildFeatures.BuilderModeOn) { return true; }
            if (!BuildFeatures.IsPlayerPackage(__0)) { return true; }
            __result = BuildFeatures.BuilderTakeOverCount;
            return false;
        }
    }

    /// <summary>接管 DeliverySlotsTweaks.DeliveryPackagePatch.TakeItem(StorageComponent,int,int,out int)。</summary>
    internal static class Patch_BuilderModeDstTakeItem
    {
        public static bool Prefix(StorageComponent __0, int __2, ref int __3, ref int __result)
        {
            if (!BuildFeatures.BuilderModeOn) { return true; }
            if (!BuildFeatures.IsPlayerPackage(__0)) { return true; }
            __3 = 0;          // inc 置 0
            __result = __2;   // 视为全部拿够
            return false;
        }
    }

    /// <summary>接管 DeliverySlotsTweaks.DeliveryPackagePatch.TakeTailItems(StorageComponent,ref,ref,ref,bool)。</summary>
    internal static class Patch_BuilderModeDstTakeTailItems
    {
        public static bool Prefix(StorageComponent __0, ref int __2, ref int __3)
        {
            if (!BuildFeatures.BuilderModeOn) { return true; }
            if (!BuildFeatures.IsPlayerPackage(__0)) { return true; }
            __3 = 0;   // inc 置 0；count(ref __2) 保持请求值 → 调用方视为“全部拿够”
            return false;
        }
    }

    /// <summary>
    /// 无碰撞摆放：后置补丁清掉每个预览的碰撞类失败条件（Collide/Occupied/Covered）。
    /// 五个建造工具各自重写了 CheckBuildConditions（非虚方法），用 TargetMethods 一次挂齐。
    /// 2.20.1 变更：
    ///   1) 保留 TowerTooClose(8)=「物流运输站相隔太近」的拦截 —— 即使开启无碰撞，物流站间距过近
    ///      依然由原版判定失败（此前蓝图粘贴短路方案会把它一并放行）；
    ///   2) 蓝图粘贴工具（BuildTool_BlueprintPaste）额外放行 ExceededMaximum(41)=原版 256 建筑
    ///      上限，维持 15000 大蓝图粘贴支持；蓝图粘贴不再前置短路原版判定，原版逻辑完整执行。
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_BuildFeatureNoCollide
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(BuildTool_Click), "CheckBuildConditions");
            yield return AccessTools.Method(typeof(BuildTool_Inserter), "CheckBuildConditions");
            yield return AccessTools.Method(typeof(BuildTool_Path), "CheckBuildConditions");
            yield return AccessTools.Method(typeof(BuildTool_BlueprintPaste), "CheckBuildConditions");
            yield return AccessTools.Method(typeof(BuildTool_Addon), "CheckBuildConditions");
        }

        private static void Postfix(BuildTool __instance, ref bool __result)
        {
            try
            {
                if (!BuildFeatures.NoCollideEnable.Value) { return; }
                List<BuildPreview> bps = __instance.buildPreviews;
                if (bps == null || bps.Count == 0) { return; }

                // 蓝图粘贴工具有一个额外的放行项：ExceededMaximum(41)。
                // 原版 CheckBuildConditions 会在蓝图建筑数超过 256 时置该条件并失败，
                // 无碰撞功能明确支持 15000 大蓝图粘贴（拖拽复制上限同步解锁），因此粘贴时
                // 该条件一并清除；其余工具不触发 41，语义不变。
                bool isPasteTool = __instance is BuildTool_BlueprintPaste;

                bool anyFail = false;
                bool collisionCleared = false;
                for (int i = 0; i < bps.Count; i++)
                {
                    BuildPreview bp = bps[i];
                    if (bp == null) { continue; }
                    EBuildCondition c = bp.condition;
                    // 碰撞类条件是顺序枚举（Collide=34 / Occupied=35 / Covered=36），
                    // 只能按值相等比较清除 —— 绝不能做位掩码运算：
                    // (34|35|36)=39 会把二进制位落在 {1,2,4,32} 的其它条件
                    // （NotEnoughItem=2、TooShort=4、PowerTooClose=5、OutOfReach=37 等）一并清成 Ok。
                    //
                    // ★ TowerTooClose(8) =「物流运输站相隔太近」：按需求保留拦截 ——
                    //   即便开启无碰撞，物流站间距过近依然由原版判定失败（不清除、计入 anyFail）。
                    if (c == EBuildCondition.Collide || c == EBuildCondition.Occupied || c == EBuildCondition.Covered
                        || (isPasteTool && c == EBuildCondition.ExceededMaximum))
                    {
                        bp.condition = EBuildCondition.Ok;
                        collisionCleared = true;
                    }
                    else if (c != EBuildCondition.Ok)
                    {
                        anyFail = true;
                    }
                }

                // 只有「唯一失败原因就是碰撞」时才放行，其它错误（材料不足/距离/电力等）照常拦截
                if (!__result && !anyFail) { __result = true; }

                // ★ 2.20.1 保留「物流运输站相隔太近」：原版 CheckBuildConditions 在碰撞失败分支
                //   会提前 return，物流站距离判定走不到 —— 无碰撞清掉碰撞位后，这里按原版口径
                //   （BuildTool_Click.CheckBuildConditions IL 同款常量与逻辑）手动补检一遍：
                //   物流站类预览与「已建成物流站 / 未完工物流预构建」的最近距离必须 ≥ 原版阈值。
                //   命中时把光标红字从原版碰撞提前退出留下的「与其他物体碰撞」覆盖为正确文案。
                EBuildCondition stationCond = EBuildCondition.Ok;
                if (collisionCleared)
                {
                    CheckStationTooClose(__instance, bps, ref __result, ref anyFail, out stationCond);
                }

                if (stationCond != EBuildCondition.Ok)
                {
                    // 物流站距离失败：光标红字显示正确的「物流运输站相隔太近」文案
                    PlayerAction_Build ab = __instance.actionBuild;
                    BuildModel model = ab != null ? ab.model : null;
                    if (model != null)
                    {
                        model.cursorState = -1;
                        model.cursorText = stationCond == EBuildCondition.MK2MinerTooClose
                            ? L10n.T("距离大型采矿机太近", "Too close to MK2 miner")
                            : L10n.T("物流运输站相隔太近", "Logistics stations are too close");
                    }
                }
                else if (collisionCleared && !anyFail)
                {
                    PlayerAction_Build ab = __instance.actionBuild;
                    BuildModel model = ab != null ? ab.model : null;
                    if (model != null)
                    {
                        model.cursorState = 0;
                        model.cursorText = "";
                    }
                }
            }
            catch
            {
                // 不允许影响建造流程
            }
        }
        /// <summary>
        /// 保留「物流运输站相隔太近」检查（无碰撞摆放专用，2.20.1 新增）：
        /// 原版 CheckBuildConditions 在碰撞失败分支会提前 return，物流站距离判定走不到；
        /// 无碰撞清掉碰撞位后按原版口径手动补检一遍。常量与逻辑取自
        /// BuildTool_Click.CheckBuildConditions 的 IL（sqrMagnitude 阈值）：
        ///   普通物流站 vs 普通物流站 225（15 m）；
        ///   任一方为星际站 / 收集站时改用 14297（≈119.6 m）；
        ///   双方均为矿脉采集器时阈值 0（任意距离都算过近，原版同款）。
        /// 条件值：物流站 → TowerTooClose(8)；收集器 → MK2MinerTooClose(11)。
        /// </summary>
        private static void CheckStationTooClose(BuildTool __instance, List<BuildPreview> bps, ref bool __result, ref bool anyFail, out EBuildCondition hitCondition)
        {
            hitCondition = EBuildCondition.Ok;
            PlanetFactory factory = __instance.factory;
            if (factory == null || factory.transport == null || factory.transport.stationPool == null) { return; }
            StationComponent[] stPool = factory.transport.stationPool;
            int stCursor = factory.transport.stationCursor;
            EntityData[] entityPool = factory.entityPool;
            PrebuildData[] prebuildPool = factory.prebuildPool;
            int pbCursor = factory.prebuildCursor;

            for (int i = 0; i < bps.Count; i++)
            {
                BuildPreview bp = bps[i];
                if (bp == null || bp.condition != EBuildCondition.Ok) { continue; }   // 已有其它失败不再叠加
                PrefabDesc desc = bp.desc;
                if (desc == null || !desc.isStation) { continue; }                    // 只检查物流站类建筑

                bool pvVein = desc.isVeinCollector;
                bool pvStellar = desc.isStellarStation;
                // 阈值常量按原版口径就地内联（普通 225 = 15 m；星际/收集站 14297 ≈ 119.6 m；
                // 双方均为矿脉采集器 → 0 = 任意距离都算过近）。类型过滤已保证「矿机 vs 普通站」不会出现，
                // 因此旧的 625（25 m）分支永远不会命中，已删除以免误导。
                Vector3 pos = bp.lpos;
                bool tooClose = false;

                // 1) 与已建成物流站（transport.stationPool，有效槽位 id == 下标）
                if (stPool != null)
                {
                    int n = Mathf.Min(stCursor, stPool.Length);
                    for (int s = 1; s < n; s++)
                    {
                        StationComponent st = stPool[s];
                        if (st == null || st.id != s) { continue; }
                        if (st.isVeinCollector != pvVein) { continue; }               // 类型不匹配：原版跳过
                        bool stStellar = st.isStellar;
                        // 4.2.72：StationComponent 没有 isCollectStation（只有 PrefabDesc 有），
                        // 直接读会 CS1061 编不过。按实体 protoId 反查该站的 PrefabDesc 取收集站标记。
                        if (entityPool != null && st.entityId > 0 && st.entityId < entityPool.Length)
                        {
                            EntityData edSt = entityPool[st.entityId];
                            ItemProto ipSt = LDB.items.Select(edSt.protoId);
                            bool stCollect = ipSt != null && ipSt.prefabDesc != null && ipSt.prefabDesc.isCollectStation;
                            // vsCollect 必须看双方：已建成的星际收集站也要让阈值放大到 14297
                            float vsCollectHere = (desc.isCollectStation || stCollect) ? 14297f : 841f;
                            // 双方均为矿脉采集器 → 阈值 0（任意距离都算过近，原版同款）；
                            // 0 必须单独短路，写成 sqrMagnitude < 0 永远不成立
                            float minSqr = pvVein ? 0f : ((stStellar || pvStellar) ? vsCollectHere : 225f);
                            // EntityData 是结构体（非引用类型），有效槽位直接取值比较
                            if (minSqr <= 0f || (edSt.pos - pos).sqrMagnitude < minSqr) { tooClose = true; break; }
                        }
                    }
                }

                // 2) 与未完工的物流站预构建（prebuildPool；双收集器阈值 0 = 任意距离都算过近）
                if (!tooClose && prebuildPool != null)
                {
                    int pn = Mathf.Min(pbCursor, prebuildPool.Length);
                    for (int s = 1; s < pn; s++)
                    {
                        PrebuildData pd = prebuildPool[s];
                        if (pd.protoId == 0) { continue; }
                        ItemProto ip = LDB.items.Select(pd.protoId);
                        if (ip == null || ip.prefabDesc == null || !ip.prefabDesc.isStation) { continue; }
                        if (ip.prefabDesc.isVeinCollector != pvVein) { continue; }
                        bool pdStellar = ip.prefabDesc.isStellarStation;
                        // 3583 行已强制 pdVein == pvVein，故「pvVein && pdStellar」这种写法恒假（矿机不可能是星际站）；
                        // 正确口径：双方都是矿脉采集器 → 0（任意距离过近），0 单独短路。
                        float pdVsCollect = (ip.prefabDesc.isCollectStation || desc.isCollectStation) ? 14297f : 841f;
                        float minSqr = pvVein ? 0f : ((pdStellar || pvStellar) ? pdVsCollect : 225f);
                        if (minSqr <= 0f || (pd.pos - pos).sqrMagnitude < minSqr) { tooClose = true; break; }
                    }
                }

                if (tooClose)
                {
                    bp.condition = pvVein ? EBuildCondition.MK2MinerTooClose : EBuildCondition.TowerTooClose;
                    hitCondition = bp.condition;   // 供外层覆盖光标红字文案
                    anyFail = true;
                    __result = false;
                }
            }
        }
    }

    // （2.20.0 起蓝图摆放不再使用“前置短路跳过原版判定”的做法：
    //   原前置会把所有预览条件强制置 Ok，连游戏的【物流运输站相隔太近】(TowerTooClose) 一起放行，
    //   与“物流站相隔太近也无效”的反馈冲突。现在与其它四个工具统一走后置清碰撞位的方案：
    //   原版判定完整执行（含物流站距离检查），后置只清除碰撞类失败，
    //   另外对蓝图粘贴工具额外放行 ExceededMaximum(41)（原版 256 建筑上限），保留 15000 大蓝图支持。）

    /// <summary>
    /// 无碰撞：修正机甲跳跃/坠落卡顿（2.20.1）。
    /// PlayerMove_Walk.AlwaysUpdate 里的 Physics.CheckSphere/SphereCast 使用显式 layerMask
    /// 检测建筑「接地」，Physics.IgnoreLayerCollision 管不到显式 mask 查询 —— 建筑碰撞体
    /// 仍会被当成地面，起跳时接地判定被打断造成卡顿。
    /// 修复：垂直速度非零（跳跃上升 / 下落穿过建筑）时强制 isGrounded=false，
    /// 让机甲流畅越过建筑；站在真实地面（垂直速度≈0）时判定保持原样。
    /// </summary>
    [HarmonyPatch(typeof(PlayerMove_Walk), "AlwaysUpdate")]
    internal static class Patch_NoCollideWalkGrounding
    {
        private static void Postfix(PlayerMove_Walk __instance)
        {
            try
            {
                if (!BuildFeatures.NoCollideEnable.Value) { return; }
                if (__instance.controller == null) { return; }
                float vs = __instance.controller.vertSpeed;
                if (vs > 0.05f || vs < -0.05f) { __instance.isGrounded = false; }   // 垂直移动中：非接地
            }
            catch
            {
                // 不允许影响玩家移动
            }
        }
    }

    /// <summary>
    /// 保持传送带高度：拉传送带时按住 Shift 不松，整条传送带保持在起点高度（水平拉，
    /// 不随地形起伏）；松开 Shift 恢复原版行为。实现：后置补丁 BuildTool_Path.DeterminePreviews。
    /// </summary>
    [HarmonyPatch(typeof(BuildTool_Path), "DeterminePreviews")]
    internal static class Patch_BeltKeepHeight
    {
        /// <summary>
        /// 供间距前置（BeltSpacingCore.Prefix）查询：Shift 保持高度当前是否激活。
        /// 保持高度在有高度差的拖带场景下会让间距前置的 SkipClimb 判定把整条路径
        /// 交给原版（1 格间距），必须先拉平两端再生成间距才能保持最长间隔。
        ///
        /// ★ 2.23.11 修复：不再在查询方直接读 Input——游戏存在**非主线程**的
        ///   SnapLineNonAlloc 调用（诊断日志证实：主线程调用拉平生效的同时，穿插的
        ///   调用按“爬升6层”走了垂直抽稀）。Unity Input 在工作线程会抛异常，被
        ///   catch 吞掉后误判为“Shift 未按住” → 不拉平 → 间距按爬升计算（错误）。
        ///   现改为：本补丁（主线程 DeterminePreviews 后置）每帧采样一次 Shift 并存入
        ///   ShiftHeldLastFrame，查询方读标志即可（任何线程都安全，同帧内值一致）。
        /// </summary>
        internal static bool ShiftHeldLastFrame;

        internal static bool KeepHeightActive
        {
            get
            {
                if (BuildFeatures.BeltKeepHeightEnable == null || !BuildFeatures.BeltKeepHeightEnable.Value) { return false; }
                return ShiftHeldLastFrame;
            }
        }

        /// <summary>Win32 物理键盘状态读取：Unity Input 在窗口失焦/后台时会返回 false（2.23.14
        /// 实测：按住 Shift 拉带过程中切窗口/输入法打断一次，采样翻转为 false，该次拉带不再拉平，
        /// 被垂直抽稀按爬升接管 → 表现为“保持高度间隔失效”）。改用 GetAsyncKeyState 读物理键态，
        /// 与本模组 F9 热键同一方案，不受 Unity 焦点与线程影响。</summary>
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;

        private static bool ShiftPhysicallyHeld()
        {
            return (GetAsyncKeyState(VK_LSHIFT) & 0x8000) != 0
                || (GetAsyncKeyState(VK_RSHIFT) & 0x8000) != 0;
        }

        private static float _flipLogAt = -99f;

        private static void Postfix(BuildTool __instance)
        {
            try
            {
                // 主线程采样 Shift 状态（每帧更新，供间距前置/定高联动跨线程查询）。
                // 2.23.15：改用 Win32 物理键态采样（原 Unity Input 在失焦/后台返回 false，
                // 导致拉带中途保持高度静默失效）。
                bool shiftNow = ShiftPhysicallyHeld();
                if (shiftNow != ShiftHeldLastFrame && Time.unscaledTime - _flipLogAt >= 3f)
                {
                    _flipLogAt = Time.unscaledTime;
                    try
                    {
                        BlueprintOffsetPlugin.LogToolbox("[保持高度] Shift 状态翻转: " + ShiftHeldLastFrame + " → " + shiftNow);
                    }
                    catch { }
                }
                ShiftHeldLastFrame = shiftNow;

                if (BuildFeatures.BeltKeepHeightEnable == null || !BuildFeatures.BeltKeepHeightEnable.Value) { return; }
                if (!shiftNow) { return; }

                List<BuildPreview> bps = __instance.buildPreviews;
                if (bps == null || bps.Count == 0) { return; }
                BuildPreview first = bps[0];
                if (first == null) { return; }

                // 目标海拔：起点节点的径向模长（行星半径 + 当前高度）
                float target = first.lpos.magnitude;
                if (target < 1f) { return; }

                for (int i = 0; i < bps.Count; i++)
                {
                    BuildPreview bp = bps[i];
                    if (bp == null) { continue; }
                    float m1 = bp.lpos.magnitude;
                    if (m1 > 0.001f) { bp.lpos = bp.lpos * (target / m1); }
                    float m2 = bp.lpos2.magnitude;
                    if (m2 > 0.001f) { bp.lpos2 = bp.lpos2 * (target / m2); }
                }
            }
            catch
            {
                // 不允许影响建造流程
            }
        }
    }
    /// <summary>
    /// 隐藏建筑/爪子时同步“不可选定”（参考 UXAssist DoNotRenderEntities 的实现）：
    /// 游戏的鼠标拾取在 RaycastLogic.GameTick 里做 CPU 射线（与渲染无关，仅跳过绘制
    /// 无法阻止选中），命中实体后会读 entityPool[i].modelIndex。
    /// 本转译器在该读取点注入 IsVisibleEntity 检查：被隐藏的建筑/爪子视为“射线未命中”
    /// （直接跳到原生未命中分支），于是无法悬停、选中、打开或拆除，防止误点隐形建筑；
    /// 传送带（beltId>0）永远可见可选；「隐藏爪子」档未开启时爪子（inserterId>0）照常可选。
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_HideBuildingsUnpickable
    {
        private static bool _matchLogged;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase m = AccessTools.Method(typeof(RaycastLogic), "GameTick");
            if (m != null) { yield return m; }
        }

        /// <summary>可见性判定：传送带永远可见；「隐藏爪子」未开启时爪子可见；其它建筑隐藏。</summary>
        private static bool IsVisibleEntity(ref EntityData entity)
        {
            if (BuildFeatures.HideEnable == null || !BuildFeatures.HideEnable.Value) { return true; }
            if (entity.beltId > 0) { return true; }
            bool hideAlso = BuildFeatures.HideAlsoInserter != null && BuildFeatures.HideAlsoInserter.Value;
            if (!hideAlso && entity.inserterId > 0) { return true; }
            return false;
        }

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> RaycastLogic_GameTick_Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            CodeMatcher matcher = new CodeMatcher(instructions, generator);

            // 1) 定位 call Phys::RayCastOBB，取其后一条指令（brfalse）的跳转标签 = “未命中”分支
            matcher.MatchForward(false, new CodeMatch[] { new CodeMatch(OpCodes.Call, AccessTools.Method(typeof(Phys), "RayCastOBB")) });
            if (matcher.IsInvalid)
            {
                if (!_matchLogged)
                {
                    _matchLogged = true;
                    BlueprintOffsetPlugin.LogToolboxWarning("[BF] 隐藏建筑：RaycastLogic.GameTick 中未找到 RayCastOBB 调用，隐藏对象不可选定功能未生效。");
                }
                return matcher.InstructionEnumeration();
            }
            Label failLabel = (Label)matcher.InstructionAt(1).operand;

            // 2) 定位命中实体的读取点：ldfld PlanetFactory::entityPool → ldloc → ldelema EntityData → ldfld modelIndex
            //    注意 MatchForward 第一参数用 false（游标停在匹配开头），再 Advance(3) 落在
            //    ldfld modelIndex 上 —— 此时栈顶正是 ldelema 产生的 EntityData&；
            //    若用 true（游标在匹配末尾）会多走 3 条指令，注入点栈布局全错 → Invalid IL。
            matcher.MatchForward(false, new CodeMatch[]
            {
                new CodeMatch(i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo &&
                    ((FieldInfo)i.operand).Name == "entityPool" && ((FieldInfo)i.operand).DeclaringType.Name == "PlanetFactory"),
                new CodeMatch(i => i.opcode == OpCodes.Ldloc_S || i.opcode == OpCodes.Ldloc),
                new CodeMatch(i => i.opcode == OpCodes.Ldelema && i.operand is Type &&
                    ((Type)i.operand).Name == "EntityData"),
                new CodeMatch(i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo &&
                    ((FieldInfo)i.operand).Name == "modelIndex" && ((FieldInfo)i.operand).DeclaringType.Name == "EntityData"),
            });
            if (matcher.IsInvalid)
            {
                if (!_matchLogged)
                {
                    _matchLogged = true;
                    BlueprintOffsetPlugin.LogToolboxWarning("[BF] 隐藏建筑：RaycastLogic.GameTick 中未找到 entityPool[i].modelIndex 读取点，隐藏对象不可选定功能未生效。");
                }
                return matcher.InstructionEnumeration();
            }

            // 3) 注入：dup; call IsVisibleEntity; brtrue 跳过; pop; br 未命中分支
            matcher.Advance(3);
            Label skip = generator.DefineLabel();
            CodeInstruction[] inject = new CodeInstruction[]
            {
                new CodeInstruction(OpCodes.Dup),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Patch_HideBuildingsUnpickable), "IsVisibleEntity")),
                new CodeInstruction(OpCodes.Brtrue, skip),
                new CodeInstruction(OpCodes.Pop),
                new CodeInstruction(OpCodes.Br, failLabel),
            };
            inject[0].MoveLabelsFrom(matcher.Instruction);
            matcher.InsertAndAdvance(inject);
            matcher.Labels.Add(skip);

            if (!_matchLogged)
            {
                _matchLogged = true;
                BlueprintOffsetPlugin.LogToolbox("[BF] 隐藏建筑：拾取射线已注入可见性过滤（隐藏的建筑/爪子不可选定，传送带照常）。");
            }
            return matcher.InstructionEnumeration();
        }
    }

    /// <summary>
    /// 隐藏建筑模型：前置跳过「类型=Entity 且非传送带、非爪子（可选）」的实例批渲染。
    /// 注意 ObjectRenderer.Render 是虚方法，DynamicRenderer / InserterRenderer / LabRenderer /
    /// VegeRenderer 都重写了它（爪子、实验室恰好走子类），必须全部挂载才能真正隐藏。
    /// 蓝图虚影（isPreview）、矿脉/植被/敌人（非 Entity 类型）一律照常渲染。
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_BuildFeatureHideBuildings
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ObjectRenderer), "Render");
            yield return AccessTools.Method(typeof(InserterRenderer), "Render");
            yield return AccessTools.Method(typeof(LabRenderer), "Render");
            yield return AccessTools.Method(typeof(DynamicRenderer), "Render");
            yield return AccessTools.Method(typeof(VegeRenderer), "Render");
        }

        private static bool Prefix(ObjectRenderer __instance)
        {
            try
            {
                if (!BuildFeatures.HideEnable.Value) { return true; }
                if (__instance.isPreview) { return true; }              // 蓝图虚影照常显示

                GPUInstancingManager m = __instance.manager;
                if (m == null) { return true; }
                EObjectType[] ots = m.objectTypes;
                int mid = __instance.modelId;
                if (ots == null || mid < 0 || mid >= ots.Length) { return true; }
                if (ots[mid] != EObjectType.Entity) { return true; }    // 矿脉/植被/敌人等照常

                PrefabDesc desc = __instance.objectDesc;
                if (desc != null && desc.isBelt) { return true; }   // 传送带永远照常显示
                if (desc != null && desc.isInserter)
                {
                    // 爪子默认照常显示；勾选「同时隐藏爪子」时一起隐藏
                    return !(BuildFeatures.HideAlsoInserter != null && BuildFeatures.HideAlsoInserter.Value);
                }

                return false;   // 跳过该建筑模型批的绘制
            }
            catch
            {
                return true;    // 任何异常都按“正常渲染”处理，绝不影响游戏画面
            }
        }
    }

    /// <summary>
    /// 修复联机（Nebula）下的空引用崩溃（游戏版本 0.10.3x 实报）：
    ///   VegeRenderer.AddInst 在 IL_001E 处访问 manager.activeFactory.vegePool 时，
    ///   若 GPUInstancingManager.activeFactory 为 null（目标星球的渲染管理器尚未绑定工厂）
    ///   就会抛 NullReferenceException。常见触发路径：主机收到其他玩家的
    ///   PlanetVeinBurier「埋矿还原」远端包 → VeinReformService.ApplyRemote →
    ///   PlanetFactory.PlanetReformRevert → GPUInstancingManager.AddModel →
    ///   VegeRenderer.AddInst，而当时该星球（或任何星球）的渲染器未激活。
    /// 防护：渲染管理器未绑定工厂时跳过本次渲染实例添加。
    /// vegePool 数据本身已由 PlanetReformRevert 还原，星球渲染器就绪后会照常
    /// 从池重建植被显示，因此跳过无任何副作用（仅少一次即时渲染实例注册）。
    /// </summary>
    [HarmonyPatch(typeof(VegeRenderer), "AddInst")]
    internal static class Patch_VegeRendererAddInstGuard
    {
        private static bool Prefix(VegeRenderer __instance, ref int __result)
        {
            try
            {
                GPUInstancingManager m = __instance.manager;
                if (m == null || m.activeFactory == null)
                {
                    __result = 0;
                    return false;   // 渲染管理器未就绪 → 跳过，避免 NRE
                }
            }
            catch
            {
                // 防护逻辑自身异常时按原逻辑执行
            }
            return true;
        }
    }
}

