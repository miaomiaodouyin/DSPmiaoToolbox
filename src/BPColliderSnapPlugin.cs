using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace DSPBPColliderSnap
{
    /// <summary>
    /// 戴森球计划：蓝图拖拽按建筑真实碰撞盒对齐（忽略地面网格）。
    ///
    /// 功能（蓝图粘贴工具的“按住左键拖拽连续铺设”模式）：
    ///   1. 拷贝间紧贴：拖拽出的多份蓝图，份与份之间的间距不再按地面网格格数计算，
    ///      而是按“整组蓝图所有建筑真实建造碰撞体的最小包围盒”的实测尺寸紧贴排布（间距可配置，默认 0）；
    ///   2. 磁吸对齐：拖拽起点/落点靠近已建成建筑时，蓝图整体平移，使自身碰撞盒
    ///      与该建筑的碰撞盒边缘贴合（间距同上），并把整排拷贝一起带走；
    ///   3. 单击直接摆放单份蓝图时保持原版网格吸附（保证传送带/分拣器能接上原有设施）。
    ///
    /// 数据来源（全部在运行时从游戏真实数据读取，无任何硬编码建筑尺寸）：
    ///   - PrefabDesc.colliders : ColliderData[]（游戏从 colliderPrefab 的 UnityEngine.Collider 读入）
    ///   - ColliderData.isForBuild（idType 第 29~30 位 == 1）= 参与建造判定的碰撞体
    ///   - 盒体：pos ± |R(q)|×ext；胶囊：|ext|+radius；球体：radius（展开公式与
    ///     ColliderData.InitFromCollider 的 IL 完全一致，见 README 附录）
    ///   - 位置摆放公式与 BlueprintUtils.RefreshBuildPreview 的 IL 一致（见 README 附录）
    /// </summary>
    [BepInPlugin(GUID, NAME, VERSION)]
    public class BPColliderSnapPlugin : BaseUnityPlugin
    {
        public const string GUID = "dsp.bpcollidersnap";
        public const string NAME = "DSPBPColliderSnap";
        public const string VERSION = "2.2.0";

        internal static ManualLogSource Log;
        internal static BPColliderSnapPlugin Instance;

        private Harmony _harmony;

        // ---------------- 配置 ----------------
        private ConfigFile _cfg;
        private ConfigEntry<bool> _enableSnap;      // 总开关（拷贝紧贴 + 磁吸）
        private ConfigEntry<bool> _magnetEnable;    // 磁吸已有建筑开关
        private ConfigEntry<float> _gap;            // 紧贴间距（米）
        private ConfigEntry<float> _snapRedundancy; // 磁吸贴合冗余（米，吸收浮点误差）
        private ConfigEntry<float> _snapRedundancyLat; // 南北向（Y 轴）贴合冗余（米）
        private ConfigEntry<float> _magnetRadius;   // 磁吸触发半径（米）
        private ConfigEntry<float> _lateralAlign;   // 横向强制对齐阈值（米，0=自动=磁吸半径）
        private ConfigEntry<int> _dragLimit;        // 拖拽份数上限（原版 15，可放宽到 255）
        private ConfigEntry<float> _hiLatSlack;     // 高纬度足迹放宽（米）
        private ConfigEntry<string> _relaxItemIds;  // 享受放宽的建筑物品ID列表
        private ConfigEntry<bool> _debugDump;       // 调试：输出碰撞盒核实数据
        private ConfigEntry<string> _hotkey;        // 运行时开关快捷键
        private ConfigEntry<int> _cfgVersion;       // 配置版本（内部，用于一次性迁移默认值）
        private string _cfgPath = "";

        private KeyCode _mainKey = KeyCode.J;
        private KeyCode[] _modifierKeys = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };
        private string _hotkeyText = "LeftControl + LeftShift + J";

        // 调试输出：每个蓝图只输出一次
        private BlueprintData _dumpedBp;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            try
            {
                _cfg = CreatePluginConfig(out _cfgPath);
                _cfg.SaveOnConfigSet = false;

                _enableSnap = _cfg.Bind("对齐/Align", "启用碰撞盒对齐", false,
                    "v2.1.9 起默认关闭：进游戏后按快捷键【Ctrl+Shift+N】开启（游戏内会弹出“已开启/已关闭”提示）。" +
                    "开启后拖拽铺设蓝图时，拷贝间距按建筑真实碰撞盒排布（忽略地面网格格数），并磁吸最近建筑。false = 完全恢复原版行为。");
                _magnetEnable = _cfg.Bind("对齐/Align", "磁吸已有建筑", true,
                    "拖拽蓝图时，落点靠近已建成建筑会自动贴合其碰撞盒边缘（整组拷贝一起平移）。");
                _gap = _cfg.Bind("对齐/Align", "紧贴间距(米)", 0f,
                    "拷贝之间、以及磁吸贴合时的留缝，单位米。0 = 完全紧贴（碰撞盒边缘对碰撞盒边缘）。");
                _snapRedundancy = _cfg.Bind("对齐/Align", "吸附冗余(米)", 0.0025f,
                    "磁吸与拷贝步距在“经纬度区间恰好相接”之外额外留的安全余量。v2.1.3 起默认 0.0025 m（2.5 mm）：" +
                    "0 间距实测在部分坡地/浮点场景仍会临界判红；2.5 mm 肉眼不可见。想完全零容错可设 0。");
                _snapRedundancyLat = _cfg.Bind("对齐/Align", "南北吸附冗余(米)", 0.01f,
                    "南北向（Y 轴：上下拖拽 / 纵向贴合）额外留的冗余。v2.2.0 起默认 0.01 m（1 cm）：" +
                    "纵向贴合时相邻结构的纬度位置会随经度格宽取档轻微跳动，1 cm 更稳；东西向仍用“吸附冗余(米)”。");
                _magnetRadius = _cfg.Bind("对齐/Align", "磁吸半径(米)", 7f,
                    "落点与已有建筑碰撞盒边缘的距离小于该值时触发贴合（跨小空隙也能吸过去）。0 = 关闭磁吸。");
                _lateralAlign = _cfg.Bind("对齐/Align", "横向对齐阈值(米)", 0f,
                    "贴合时若横向错位小于该值则强制对齐到同一条线。0 = 自动取磁吸半径。");
                _dragLimit = _cfg.Bind("对齐/Align", "拖拽份数上限", 99,
                    "拖拽铺设的最大拷贝份数（默认 99）。原版上限 15（dotsSnapped 数组容量），本模组放宽到最多 255；" +
                    "受游戏蓝图建筑总量上限（默认 15000）约束，份数×蓝图建筑数超限后游戏会拒绝粘贴。范围自动收敛到 15~255。");
                _hiLatSlack = _cfg.Bind("对齐/Align", "高纬度放宽(米)", 0f,
                    "v2.1.2 起已无实际作用（保留兼容）：碰撞足迹按游戏本体摆放公式逐栋精确重建，" +
                    "曲率外扩与分拣器 pitch/tilt 旋转已自动计入，拷贝间距与磁吸都按经纬度区间恰好相接（0 间距）计算。");
                _relaxItemIds = _cfg.Bind("对齐/Align", "放宽建筑ID列表", "2310,2318,2309,2317",
                    "享受高纬度放宽的建筑物品ID（逗号分隔）。2310 = 微型粒子对撞机，" +
                    "2309 = 化工厂，2317 = 量子化工厂（化工厂模型的两个ID）。列表为空 = 不放宽任何建筑。");
                _debugDump = _cfg.Bind("调试/Debug", "输出碰撞盒核实数据", false,
                    "v2.1.9 起默认关闭。开启后，拖拽时会在日志输出实摆验证（游戏实际摆放 vs 模组预测的逐楼偏差）、" +
                    "极限拷贝步距与磁吸决策，供核对问题；平时关闭以免日志刷屏。");
                _hotkey = _cfg.Bind("快捷键/Hotkey", "快捷键", "LeftControl + LeftShift + J",
                    "运行时开启/关闭本模组对齐功能的快捷键（开关时游戏内会弹出提示）。格式与原版键名一致，例如 LeftControl + LeftShift + J、None + F8。" +
                    "v3.3.7 起默认改为 LeftControl + LeftShift + J：原 N 键与工具箱「蓝图拖拽最小间隔」默认键冲突（两功能同时触发）。");
                _cfgVersion = _cfg.Bind("内部/Internal", "配置版本", 0,
                    "内部使用：记录配置默认值迁移版本，请勿手动修改。");
                SaveQuiet();

                ParseHotkey();
                // 旧版本默认值迁移：**只在配置版本 < 2 时执行一次**（v2.2.1 起用 cfgVersion 门控）。
                // 之前这些迁移每次启动都会跑 —— 像 snapRedundancy=0 这种文档明示的合法用户值
                // 会被强制改回 0.0025 且永存不进去；门控后用户设的值不再被覆盖。
                if (_cfgVersion.Value < 2)
                {
                    if (_hotkey.Value == "LeftAlt + B" || _hotkey.Value == "LeftControl + LeftShift + M")
                    {
                        _hotkey.Value = "LeftControl + LeftShift + N";
                    }
                    if (Mathf.Abs(_magnetRadius.Value - 3f) < 1e-4f || Mathf.Abs(_magnetRadius.Value - 5f) < 1e-4f)
                    {
                        _magnetRadius.Value = 7f; // 1.7.3 起默认磁吸半径 3/5m → 7m（探测距离加多一点）
                    }
                    if (Mathf.Abs(_snapRedundancy.Value - 0.05f) < 1e-4f
                        || Mathf.Abs(_snapRedundancy.Value - 0.005f) < 1e-4f
                        || Mathf.Abs(_snapRedundancy.Value) < 1e-6f)
                    {
                        _snapRedundancy.Value = 0.0025f; // v2.1.3：留 2.5 mm 余量（旧默认 0.05/0.005/0 自动迁移）
                    }
                    if (Mathf.Abs(_hiLatSlack.Value - 0.75f) < 1e-4f || Mathf.Abs(_hiLatSlack.Value - 0.25f) < 1e-4f
                        || Mathf.Abs(_hiLatSlack.Value - 0.45f) < 1e-4f)
                    {
                        _hiLatSlack.Value = 0f; // v2.1.0：精确足迹已覆盖曲率/旋转偏差，旧默认放宽量全部清零
                    }
                    if (_relaxItemIds.Value == "2310,2318,2309")
                    {
                        _relaxItemIds.Value = "2310,2318,2309,2317"; // 1.7.1 起加入量子化工厂 2317
                    }
                    if (Mathf.Abs(_snapRedundancyLat.Value - 0.005f) < 1e-4f)
                    {
                        _snapRedundancyLat.Value = 0.01f; // v2.2.0：南北向冗余默认 0.005 → 0.01（旧默认自动迁移）
                    }
                    if (_cfgVersion.Value < 1)
                    {
                        // v2.1.9 一次性迁移：模组默认关闭（进游戏按 Ctrl+Shift+N 开启），调试日志默认关闭。
                        _enableSnap.Value = false;
                        _debugDump.Value = false;
                    }
                    _cfgVersion.Value = 2;
                }
                // v3.3.7 红线整改（配置版本 3）：默认键 N → J。
                // 「LeftControl + LeftShift + N」与工具箱「蓝图拖拽最小间隔」默认键完全相同，
                // 按 N 会同时触发两个功能（拖拽间隔 + 贴靠开关弹提示），必须让位。
                if (_cfgVersion.Value < 3)
                {
                    if (_hotkey.Value == "LeftControl + LeftShift + N")
                    {
                        _hotkey.Value = "LeftControl + LeftShift + J";
                    }
                    _cfgVersion.Value = 3;
                }
                ParseHotkey(); // 迁移可能改了快捷键，重新解析一次
                RefreshRelaxIds(); // 解析“放宽建筑ID列表”
                SaveQuiet();
                _hotkey.SettingChanged += (s, e) => ParseHotkey();
                _relaxItemIds.SettingChanged += (s, e) => RefreshRelaxIds();

                _harmony = new Harmony(GUID);
                MethodInfo target = AccessTools.Method(typeof(BuildTool_BlueprintPaste), "DetermineDragDots");
                if (target != null)
                {
                    _harmony.Patch(target, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(BPColliderSnapPlugin), nameof(DetermineDragDots_Postfix))));
                    DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("已挂载补丁：BuildTool_BlueprintPaste.DetermineDragDots（拖拽落点重排）。");
                }
                else
                {
                    Log.LogError("找不到 BuildTool_BlueprintPaste.DetermineDragDots，本模组无法工作（游戏版本不匹配？）。");
                }
                MethodInfo target2 = AccessTools.Method(typeof(BuildTool_BlueprintPaste), "DeterminePreviewsPrestage");
                if (target2 != null)
                {
                    _harmony.Patch(target2, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(BPColliderSnapPlugin), nameof(DeterminePreviewsPrestage_Postfix))));
                    DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("已挂载补丁：BuildTool_BlueprintPaste.DeterminePreviewsPrestage（实摆位置验证）。");
                }
            }
            catch (Exception ex)
            {
                Log.LogError("初始化失败：" + ex);
            }

            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox(string.Format(CultureInfo.InvariantCulture,
                "{0} v{1} 已加载（默认关闭，进游戏按 {2} 开启）。快捷键：{2}；配置文件：{3}",
                NAME, VERSION, _hotkeyText, _cfgPath));
        }

        private void OnDestroy()
        {
            try { if (_harmony != null) _harmony.UnpatchSelf(); } catch { }
            Instance = null;
        }

        private void Update()
        {
            try
            {
                // 配置镜像（4.3.4）：与 DSPMiaoToolbox 主插件同一套机制，r2modman 更新后能恢复
                DSPMiaoToolbox.CfgMigrator.TickBackup(_cfgPath, NAME + ".cfg");
                if (VFInput.inputing) return;
                // 3.3.2 起顺序无关：主键/修饰键不分先后，凑齐当帧触发一次
                if (DSPMiaoToolbox.HotkeyHub.ComboPressed(_mainKey, _modifierKeys))
                {
                    _enableSnap.Value = !_enableSnap.Value;
                    SaveQuiet();
                    // 提示带版本号：方便确认游戏里实际运行的是哪个版本
                    string msg = DSPBlueprintOffset.L10n.T(
                        "蓝图碰撞盒对齐 v" + VERSION + " 已" + (_enableSnap.Value ? "开启" : "关闭"),
                        "BP collider snap v" + VERSION + " turned " + (_enableSnap.Value ? "ON" : "OFF"));
                    Tip(msg);
                    DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox(msg);
                }
            }
            catch
            {
                // 快捷键处理不允许影响游戏
            }
        }

        // ---------------- 配置文件（放在插件目录，r2modman 可编辑） ----------------

        private ConfigFile CreatePluginConfig(out string path)
        {
            string dir = null;
            try
            {
                if (Info != null && !string.IsNullOrEmpty(Info.Location))
                    dir = Path.GetDirectoryName(Info.Location);
            }
            catch { }

            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                dir = Path.Combine(Paths.PluginPath, NAME);

            string trimmed = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(Path.GetFileName(trimmed), "plugins", StringComparison.OrdinalIgnoreCase))
                dir = Path.Combine(trimmed, NAME);

            try { Directory.CreateDirectory(dir); } catch { }

            path = Path.Combine(dir, NAME + ".cfg");
            DSPMiaoToolbox.CfgMigrator.RestorePluginCfg(path, NAME + ".cfg"); // 合并版：从旧模组目录 / 镜像备份迁移玩家已有设置（尽力而为）
            try
            {
                ConfigFile snapCfg = new ConfigFile(path, true);
                // 4.3.4：立刻镜像一份到 BepInEx/config/<NAME>.cfg.bak（r2modman 更新会清空插件目录）
                DSPMiaoToolbox.CfgMigrator.BackupPluginCfg(path, NAME + ".cfg");
                return snapCfg;
            }
            catch (Exception ex)
            {
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolboxWarning("插件目录无法写入配置（" + ex.Message + "），改用 BepInEx/config。");
                path = Path.Combine(Paths.ConfigPath, GUID + ".cfg");
                return new ConfigFile(path, true);
            }
        }

        private void SaveQuiet()
        {
            try
            {
                if (_cfg != null) _cfg.Save();
                DSPMiaoToolbox.CfgMigrator.BackupPluginCfg(_cfgPath, NAME + ".cfg");   // 4.3.4 镜像备份
            }
            catch { }
        }

        private static bool IsModifierKey(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.LeftControl:
                case KeyCode.RightControl:
                case KeyCode.LeftShift:
                case KeyCode.RightShift:
                case KeyCode.LeftAlt:
                case KeyCode.RightAlt:
                case KeyCode.LeftCommand:
                case KeyCode.RightCommand:
                case KeyCode.LeftWindows:
                case KeyCode.RightWindows:
                    return true;
                default:
                    return false;
            }
        }

        private void ParseHotkey()
        {
            // 3.3.3：先走 HotkeyHub.TryParse——与快捷键修改页同一套容错（数字 1~9/0=AlphaN、
            // ALT/CTRL/SHIFT/ESC 等简写、顺序随意）。修复：修改页写「N + LeftControl + LeftShift」
            // 这类含数字/简写的文本时，老解析器丢键导致组合退化。
            string raw0 = _hotkey != null ? _hotkey.Value : null;
            if (!string.IsNullOrEmpty(raw0))
            {
                KeyCode hubMain;
                KeyCode[] hubMods;
                if (DSPMiaoToolbox.HotkeyHub.TryParse(raw0, out hubMain, out hubMods))
                {
                    _mainKey = hubMain;
                    _modifierKeys = hubMods ?? new KeyCode[0];
                    List<string> hubNames = new List<string>();
                    hubNames.Add(_mainKey.ToString());
                    for (int i = 0; i < _modifierKeys.Length; i++) hubNames.Add(_modifierKeys[i].ToString());
                    hubNames.Sort();
                    _hotkeyText = string.Join(" + ", hubNames.ToArray());
                    return;
                }
            }

            List<KeyCode> modifiers = new List<KeyCode>();
            KeyCode main = KeyCode.None;
            string raw = _hotkey != null ? _hotkey.Value : null;
            if (!string.IsNullOrEmpty(raw))
            {
                string[] parts = raw.Split('+');
                for (int i = 0; i < parts.Length; i++)
                {
                    string token = parts[i].Trim();
                    if (token.Length == 0 || string.Equals(token, "None", StringComparison.OrdinalIgnoreCase)) continue;
                    KeyCode code;
                    if (!Enum.TryParse<KeyCode>(token, true, out code)) continue;
                    if (IsModifierKey(code)) { if (!modifiers.Contains(code)) modifiers.Add(code); }
                    else if (main == KeyCode.None) main = code;
                }
            }
            if (main == KeyCode.None && modifiers.Count > 0)
            {
                main = modifiers[modifiers.Count - 1];
                modifiers.RemoveAt(modifiers.Count - 1);
            }
            if (main == KeyCode.None) { main = KeyCode.J; modifiers.Clear(); modifiers.Add(KeyCode.LeftControl); modifiers.Add(KeyCode.LeftShift); }

            _mainKey = main;
            _modifierKeys = modifiers.ToArray();
            List<string> names = new List<string>();
            names.Add(_mainKey.ToString());
            for (int i = 0; i < _modifierKeys.Length; i++) names.Add(_modifierKeys[i].ToString());
            names.Sort();
            _hotkeyText = string.Join(" + ", names.ToArray());
        }

        // ---------------- 合并版（DSPMiaoToolbox）：快捷键统一设置入口 ----------------

        /// <summary>当前开关快捷键文本（合并版「快捷键设置」UI 读取用，即 cfg 原文）。</summary>
        internal string GetHotkeyText()
        {
            try { return _hotkey != null ? _hotkey.Value : "LeftControl + LeftShift + J"; }
            catch { return "LeftControl + LeftShift + J"; }
        }

        /// <summary>
        /// 修改开关快捷键并写回 DSPBPColliderSnap.cfg。字符串条目（SaveOnConfigSet=false），
        /// 赋值触发 SettingChanged → ParseHotkey() 立即生效，再显式 Save 落盘。
        /// 成功返回规范化文本，失败返回 null。
        /// </summary>
        internal string TrySetHotkey(KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                if (_hotkey == null) { return null; }
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, modifiers);
                if (string.Equals(_hotkey.Value, text, StringComparison.Ordinal))
                {
                    return _hotkeyText;   // 与现值相同：无需改动
                }
                _hotkey.Value = text;
                SaveQuiet();
                return text;
            }
            catch
            {
                return null;
            }
        }

        // ==================== 核心：拖拽落点重排（Harmony 后置补丁） ====================

        // ---------------- 合并版（DSPMiaoToolbox）：UI 开关联动 ----------------

        /// <summary>「启用碰撞盒对齐」当前值（合并版「快捷键设置」UI 读取用）。</summary>
        internal bool GetEnableSnap()
        {
            try { return _enableSnap != null && _enableSnap.Value; }
            catch { return false; }
        }

        /// <summary>
        /// 写「启用碰撞盒对齐」并落盘（与按快捷键开关等效：弹游戏内提示、写日志）。
        /// </summary>
        internal void SetEnableSnap(bool value)
        {
            try
            {
                if (_enableSnap == null || _enableSnap.Value == value) { return; }
                _enableSnap.Value = value;
                SaveQuiet();
                string msg = DSPBlueprintOffset.L10n.T(
                    "蓝图碰撞盒对齐 v" + VERSION + " 已" + (value ? "开启" : "关闭"),
                    "BP collider snap v" + VERSION + " turned " + (value ? "ON" : "OFF"));
                Tip(msg);
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox(msg);
            }
            catch { }
        }

        /// <summary>「拖拽份数上限」当前值（UI 读取用，自动收敛 15~255）。</summary>
        internal int GetDragLimit()
        {
            try { return _dragLimit != null ? Mathf.Clamp(_dragLimit.Value, 15, 255) : 255; }
            catch { return 255; }
        }

        /// <summary>
        /// 写「拖拽份数上限」（自动收敛 15~255）并落盘。
        /// 成功返回规范化后的值；配置未加载时返回 -1。
        /// </summary>
        internal int TrySetDragLimit(int value)
        {
            try
            {
                if (_dragLimit == null) { return -1; }
                int v = Mathf.Clamp(value, 15, 255);
                if (_dragLimit.Value != v)
                {
                    _dragLimit.Value = v;
                    SaveQuiet();
                }
                return v;
            }
            catch { return -1; }
        }

        // ==================== 核心：拖拽落点重排（Harmony 后置补丁） ====================

        private static readonly List<ColliderData> ReuseColliderList = new List<ColliderData>(32);
        private const float MaxLayoutLatitudeRad = 1.4835f;   // 与游戏本体一致的极区保护角（约 85°）
        private const float TwoPi = 6.283185307179586f;
        private const float PiF = 3.14159265358979f;
        private static float _lastPlacementLog;               // 实摆验证日志节流
        private static int _lastMagnetAxis = -1;              // 磁吸迟滞：上帧选中的轴（0=东 1=北）
        private static float _lastMagnetLog;                  // 磁吸日志节流

        /// <summary>
        /// 高纬度放宽只对“放宽建筑ID列表”内的建筑生效（默认：微型粒子对撞机 2310/2318、化工厂 2309）：
        /// 这些碰撞盒又高又厚，球面高纬度处的曲率外扩远大于普通建筑（对撞机实测 +0.72m），
        /// 其它建筑保持零贴合。
        /// </summary>
        private static readonly HashSet<short> RelaxIds = new HashSet<short>();

        /// <summary>从 cfg 解析“放宽建筑ID列表”。</summary>
        private static void RefreshRelaxIds()
        {
            RelaxIds.Clear();
            BPColliderSnapPlugin self = Instance;
            if (self == null || self._relaxItemIds == null || string.IsNullOrEmpty(self._relaxItemIds.Value)) return;
            foreach (string tok in self._relaxItemIds.Value.Split(','))
            {
                short v;
                if (short.TryParse(tok.Trim(), out v) && v > 0) RelaxIds.Add(v);
            }
        }

        /// <summary>该建筑是否享受高纬度放宽。</summary>
        private static bool IsRelaxItem(short itemId)
        {
            return itemId > 0 && RelaxIds.Contains(itemId);
        }

        /// <summary>与游戏 BlueprintUtils._round2int 相同语义的取整（正数 +0.5 截断，负数 −0.5 截断）。</summary>
        private static float Round2Int(float d)
        {
            return d > 0f ? (int)(d + 0.5f) : (int)(d - 0.5f);
        }

        /// <summary>磁吸日志节流（调试开启时每 0.5 秒最多一条，避免刷屏）。</summary>
        private static bool MagnetLogDue()
        {
            BPColliderSnapPlugin self = Instance;
            if (self == null || !self._debugDump.Value) return false;
            if (Time.unscaledTime < _lastMagnetLog + 0.5f) return false;
            _lastMagnetLog = Time.unscaledTime;
            return true;
        }

        /// <summary>
        /// BuildTool_BlueprintPaste.DetermineDragDots 的后置补丁。
        /// 游戏刚把 dotsSnapped[] 按地面网格算完，这里按碰撞盒尺寸重排：
        ///   1. 计算整组蓝图的真实碰撞盒包围矩形（锚点切平面，米）；
        ///   2. 磁吸：锚点附近有已建成建筑时整体平移贴合其碰撞盒；
        ///   3. 重排：按包围矩形实测尺寸（+可配间距）沿拖拽方向铺设拷贝落点。
        /// </summary>
        internal static void DetermineDragDots_Postfix(BuildTool_BlueprintPaste __instance)
        {
            try
            {
                RealignmentCore(__instance);
            }
            catch (Exception ex)
            {
                if (Log != null) DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolboxWarning("拖拽落点对齐失败（已退回原版行为）：" + ex.Message);
            }
        }

        private static void RealignmentCore(BuildTool_BlueprintPaste tool)
        {
            BPColliderSnapPlugin self = Instance;
            if (self == null || tool == null) return;
            if (!self._enableSnap.Value) return;

            BlueprintData bp = tool.blueprint;
            if (bp == null || bp.buildings == null || bp.buildings.Length == 0) return;

            PlanetData planet = tool.planet;
            if (planet == null || !planet.factoryLoaded) return;
            PlanetFactory factory = planet.factory;
            if (factory == null || factory.entityPool == null) return;

            Vector3[] dots = tool.dotsSnapped;
            if (dots == null || dots.Length == 0 || tool.dotsCursor <= 0) return;
            if (tool.dotsCursor > dots.Length) tool.dotsCursor = dots.Length;

            // ---- 0. 复制份数上限 15 → 255（1.4.0）：原版 15 就是 dotsSnapped 数组容量（_OnInit IL_0001），
            //        格框数组（容量 64）随之扩容；bpPool/动画池游戏会自动增长，无需处理。
            int copyLimit = Mathf.Clamp(self._dragLimit.Value, 15, 255);
            if (dots.Length < copyLimit)
            {
                Vector3[] bigger = new Vector3[copyLimit];
                Array.Copy(dots, bigger, dots.Length);
                tool.dotsSnapped = bigger;
                dots = bigger;
            }
            if (tool.bpGratBoxArr == null || tool.bpGratBoxArr.Length < copyLimit)
            {
                tool.bpGratBoxArr = new BPGratBox[copyLimit];
                tool.gratBoxCursor = 0; // 随后 GenerateBlueprintGratBoxes 会重新计算
            }
            if (tool.bpGratBoxConditionArr == null || tool.bpGratBoxConditionArr.Length < copyLimit)
            {
                tool.bpGratBoxConditionArr = new IntVector4[copyLimit];
            }

            Vector3 anchor = dots[0];
            if (anchor.sqrMagnitude < 1e-8f) return;

            float radius = planet.realRadius;
            if (radius <= 1f) return;

            // ---- 锚点切平面坐标系（所有换算公式均取自游戏本体函数，见 README 附录）----
            Vector3 an = anchor.normalized;
            float lat0 = BlueprintUtils.GetLatitudeRad(an);
            float lng0 = BlueprintUtils.GetLongitudeRad(an);
            float cosLat0 = Mathf.Cos(lat0);
            float sinLat0 = Mathf.Sin(lat0);
            float cosLng0 = Mathf.Cos(lng0);
            float sinLng0 = Mathf.Sin(lng0);

            // east = ∂GetDir/∂lng 归一化；north = ∂GetDir/∂lat（由 GetDir 公式求导核实）
            Vector3 east = new Vector3(cosLng0, 0f, sinLng0);
            Vector3 north = new Vector3(-sinLat0 * sinLng0, cosLat0, sinLat0 * cosLng0);

            int seg = tool.segment;
            float latRadPerGrid = BlueprintUtils.GetLatitudeRadPerGrid(seg);

            int yawQ = Mathf.FloorToInt(tool.yaw / 89.9f);
            yawQ = ((yawQ % 4) + 4) % 4;
            bool lngNeg = (yawQ == 1 || yawQ == 2);
            bool latNeg = (yawQ == 2 || yawQ == 3);

            // 蓝图主区域宽高按 yaw 换轴（与 RecalculateRotateStartAndEndRad 一致）
            BlueprintArea primaryArea = (bp.areas != null && bp.areas.Length > 0)
                ? bp.areas[Mathf.Clamp(bp.primaryAreaIdx, 0, bp.areas.Length - 1)]
                : null;
            if (primaryArea == null) return;
            // 跨区蓝图（多区域）：游戏只铺 1 份，且各区域宽高不同、足迹口径无法统一 →
            // 完全退回原版行为，避免用主区域数据错算足迹后磁吸拉偏。
            if (bp.areas.Length > 1) return;
            Vector2 awh = BlueprintUtils.TransitionWidthAndHeight(tool.yaw, primaryArea.width, primaryArea.height);

            // ---- 1. 整组蓝图的精确碰撞足迹（v2.1.0）----
            // 不再用“模型尺寸 ext×2 + 平面偏移”的猜测口径，而是按游戏本体 RefreshBuildPreview 的 IL
            // 逐栋重建摆放姿态：lpos = GetDir(lng_i,lat_i)×(R+0.2+localOffset_z×1.3333)，
            // lrot = Maths.SphericalRotation(dir, yaw−象限×90)（分拣器再 ×Euler(pitch,yaw,tilt)），
            // 再把每栋“建造碰撞体”包围盒的 8 个角点投影到锚点切平面。
            // 依据（用户 v2.0.1 实摆验证日志，见 README 附录 3.6）：旧平面口径逐楼偏差最大约 0.12 m
            // （对撞机北缘 0.11~0.12 m 在三个取样纬度都存在；分拣器 pitch 旋转在 45° 再差 0.12 m），
            // 按模型尺寸排布拷贝必然逐份重叠——这就是“全部纬度判红”的根因。
            float slack = Mathf.Max(0f, self._hiLatSlack.Value);
            float latDeg = Mathf.Abs(lat0) * Mathf.Rad2Deg;
            float clearance = slack * Mathf.Clamp((latDeg - 15f) / 20f, 0f, 1f);
            // 游戏取格宽用的纬度：RefreshBuildPreview IL_09DC 取的是落点(dot)纬度本身
            float lngStep = BlueprintUtils.GetLongitudeRadPerGrid(lat0, seg);

            Footprint fp;
            float lngSpanRad, latSpanRad;
            if (!BuildExactFootprint(tool, bp, factory, anchor, east, north,
                                     lat0, lng0, radius, latRadPerGrid, lngStep, yawQ, awh,
                                     lngNeg, latNeg, clearance,
                                     out fp, out lngSpanRad, out latSpanRad))
                return; // 拿不到任何碰撞体数据 → 保守起见完全退回原版

            if (self._debugDump.Value && !ReferenceEquals(self._dumpedBp, bp))
            {
                self._dumpedBp = bp;
                DumpBlueprintColliders(bp, factory, fp, lngSpanRad, latSpanRad, radius, lat0, seg);
            }

            // 拖拽方向（磁吸轴优先级 + 后续排布用）：与原版 DetermineDragDots 相同的水平/垂直判定
            float shell = anchor.magnitude;
            Vector3 anchorDir = anchor.normalized;
            float latA = BlueprintUtils.GetLatitudeRad(anchorDir);
            float lngA = BlueprintUtils.GetLongitudeRad(anchorDir);

            // 拖拽终点与方向：用游戏自己的 RecalculateCursorPos 处理光标点（与原版 DetermineDragDots
            // 内部对 begin/end 的算法一致，包含锚点类型修正），方向不明时退回原始光标方向
            Vector3 endAdj = BlueprintUtils.RecalculateCursorPos(
                tool.castGroundPosSnapped, tool.yaw, bp, tool.anchorType, seg);
            Vector3 dragVec = endAdj - anchorDir * shell;
            if (dragVec.sqrMagnitude < 1e-8f) dragVec = tool.castGroundPosSnapped - anchor;
            if (dragVec.sqrMagnitude < 1e-8f) return;

            float lngEnd = BlueprintUtils.GetLongitudeRad(endAdj.normalized);
            float latEnd = BlueprintUtils.GetLatitudeRad(endAdj.normalized);
            float dLng = Mathf.Repeat((lngEnd - lngA) + PiF, TwoPi) - PiF;
            float dLat = latEnd - latA;

            // 原版同款横向/纵向判定：|Δlng|·min(cosA,cosC)·1.2 ≥ |Δlat| → 横向单行，否则纵向单列
            float minCos = Mathf.Min(Mathf.Max(Mathf.Abs(cosLat0), 1e-4f), Mathf.Max(Mathf.Abs(Mathf.Cos(latEnd)), 1e-4f));
            bool horizontal = Mathf.Abs(dLng) * minCos * 1.2f >= Mathf.Abs(dLat);
            int preferAxis = horizontal ? 0 : 1; // 0=东西(经度) 1=南北(纬度)

            // ---- 2. 磁吸已有建筑（开局摆放和拖拽过程中都生效；沿拖拽方向优先对齐）----
            if (self._magnetEnable.Value && self._magnetRadius.Value > 0f)
            {
                TryMagnetSnap(factory, anchor, lat0, lng0, radius,
                              lngSpanRad, latSpanRad, preferAxis, ref anchor);
            }
            dots[0] = anchor; // 磁吸可能平移了锚点，无论是否重排都要写回

            // ---- 3. 按真实碰撞足迹重排拷贝落点（仅拖出多份时；单击摆放保持原版）----
            if (tool.dotsCursor <= 1) return; // 还没拖出第二份：保持原版落点

            float gap = Mathf.Max(0f, self._gap.Value);
            float redundancy = Mathf.Max(0f, self._snapRedundancy.Value);
            float redundancyN = Mathf.Max(Mathf.Max(0f, self._snapRedundancy.Value), Mathf.Max(0f, self._snapRedundancyLat.Value));
            // 极限间距（v2.1.2）：不再用“整组最大最小经纬度”，而是逐楼两两约束取最小不重叠间距
            // （见 ChainStrideLng/Lat）。整组跨度在“最东/最西的楼不在同一纬度带”时会多留一段缝；
            // 逐楼约束求出的间距保证 0 间距——至少有一对楼的碰撞体边缘恰好相接。
            float chainLngRad = ChainStrideLng();
            float chainLatRad = ChainStrideLat();
            float strideE = gap + redundancy + chainLngRad * radius * Mathf.Max(Mathf.Abs(cosLat0), 1e-4f);
            float strideN = gap + redundancyN + chainLatRad * radius;
            if (strideE < 0.05f && strideN < 0.05f) return; // 空包围盒保护

            // 磁吸可能平移了锚点：落点布局用平移后的锚点
            shell = anchor.magnitude;
            anchorDir = anchor.normalized;
            latA = BlueprintUtils.GetLatitudeRad(anchorDir);
            lngA = BlueprintUtils.GetLongitudeRad(anchorDir);

            int cap = dots.Length;
            int maxCount = Mathf.Min(cap, copyLimit); // 1.4.0：拖拽份数上限（默认 255，原版 15）

            dots[0] = anchorDir * shell;
            int count = 1;

            if (horizontal)
            {
                float cosRow = Mathf.Max(Mathf.Abs(Mathf.Cos(latA)), 1e-4f);
                if (cosRow <= 1e-4f) return; // 极点行无法按经度铺开，退回原版
                float dLngStep = strideE / (radius * cosRow);
                if (dLngStep < 1e-6f) return;
                int dir = dLng >= 0f ? 1 : -1;
                float span = Mathf.Abs(dLng) + 1e-4f; // 与原版相同的容差：拖过一整个步距才多铺一份
                for (int i = 1; i < maxCount; i++)
                {
                    float off = i * dLngStep;
                    if (off > span) break;
                    float lng = lngA + dir * off;
                    dots[count++] = BlueprintUtils.GetDir(lng, latA) * shell;
                }
            }
            else
            {
                // 南北向：步距 = 整组碰撞体的真实纬度角跨度 × R。相邻拷贝的每一栋楼的纬度都恰好平移
                // 该角度，纬度区间不相交 ⇒ 碰撞体不可能重叠（不再需要旧版的“格宽差漂移补偿”——
                // 那是旧步距按最北建筑尺寸 3.82 m 远小于真实纬度跨度 8.1 m 时的补丁）。
                float dLatStep = strideN / radius;
                if (dLatStep < 1e-6f) return;
                int dir = dLat >= 0f ? 1 : -1;
                float latNext = latA;
                float traveled = 0f;
                float maxTravel = Mathf.Abs(dLat) + 1e-4f;
                for (int i = 1; i < maxCount; i++)
                {
                    latNext += dir * dLatStep;
                    traveled += dLatStep;
                    if (traveled > maxTravel) break;
                    if (Mathf.Abs(latNext) > MaxLayoutLatitudeRad) break; // 极区保护（与游戏本体一致）
                    dots[count++] = BlueprintUtils.GetDir(lngA, latNext) * shell;
                }
            }

            tool.dotsCursor = count;
        }

        // ==================== 蓝图碰撞盒精确足迹（v2.1.0） ====================

        /// <summary>
        /// 单栋建筑按【游戏本体实际摆放姿态】的碰撞足迹（相对锚点切平面，米）与经/纬度区间（相对锚点，弧度）。
        ///
        /// 位置与姿态逐项对照 BlueprintUtils.RefreshBuildPreview 的 IL（bp-utils-aux.il.txt
        /// IL_09DC~IL_0BB7）：
        ///   off           = TransitionWidthAndHeight(yaw, localOffset_x, localOffset_y)（yaw 换轴）
        ///   dLngCells     = lngNeg ? −(宽−1+off.x) : off.x
        ///   dLatCells     = latNeg ? −(高−1+off.y) : off.y   （off.y 按原始正负，不取绝对值）
        ///   lat_i = lat0 + dLatCells×每格纬度；lng_i = lng0 + dLngCells×每格经度（取档纬度=落点纬度）
        ///   lpos  = GetDir(lng_i, lat_i) × (realRadius + 0.2 + localOffset_z×1.3333)
        ///   lrot  = Maths.SphericalRotation(dir, yaw − 象限×90)
        ///           （分拣器再 × Quaternion.Euler(pitch, yaw − 象限×90, tilt)）
        /// 然后取该楼每个“建造碰撞体”（isForBuild）包围盒的 8 个角点：w = lpos + lrot×(c.pos ± half)，
        /// 投影到锚点切平面的东/北两轴，并同时记录经纬度（拷贝链/磁吸的非重叠判据）。
        /// 注：v2.1.1 及更早把负的 off.y 镜像到北侧（1.5.1 的过拟合）；v2.1.2 用 v2.1.1 实摆日志纠正：
        ///     里氏 1.38 m 的纬向偏差正好等于 2×|off.y|×格宽，游戏按原始正负摆放。
        /// </summary>
        private static bool ExactBuildingRect(
            BuildTool_BlueprintPaste tool, PlanetFactory factory, BlueprintBuilding b,
            Vector3 anchor, Vector3 east, Vector3 north,
            float lat0, float lng0, float radius, float latRadPerGrid, float lngStep,
            int yawQ, Vector2 awh, bool lngNeg, bool latNeg,
            out Footprint rect, out float lngMin, out float lngMax, out float latMin, out float latMax)
        {
            rect = default(Footprint);
            rect.minE = float.MaxValue; rect.minN = float.MaxValue;
            rect.maxE = float.MinValue; rect.maxN = float.MinValue;
            lngMin = float.MaxValue; lngMax = float.MinValue;
            latMin = float.MaxValue; latMax = float.MinValue;
            if (b == null) return false;

            PrefabDesc desc = GetPrefabDesc(b.modelIndex, factory);
            if (desc == null) return false;
            CollectForBuildColliders(desc);
            if (ReuseColliderList.Count == 0) return false;

            Vector2 off = BlueprintUtils.TransitionWidthAndHeight(tool.yaw, b.localOffset_x, b.localOffset_y);
            // v2.1.2 实摆实证：off.y 按原始正负使用（负偏移摆在南侧），不做镜像
            float dLngCells = lngNeg ? -(awh.x - 1f + off.x) : off.x;
            float dLatCells = latNeg ? -(awh.y - 1f + off.y) : off.y;

            float latI = lat0 + dLatCells * latRadPerGrid;
            float lngI = lng0 + dLngCells * lngStep;
            Vector3 dir = BlueprintUtils.GetDir(lngI, latI);
            Vector3 lpos = dir * (radius + 0.2f + b.localOffset_z * 1.333333f);
            float rotYaw = b.yaw - yawQ * 90f;
            Quaternion lrot = desc.isInserter
                ? Maths.SphericalRotation(dir, 0f) * Quaternion.Euler(b.pitch, rotYaw, b.tilt)
                : Maths.SphericalRotation(dir, rotYaw);

            for (int k = 0; k < ReuseColliderList.Count; k++)
            {
                ColliderData c = ReuseColliderList[k];
                Vector3 half = ColliderHalf(c);
                for (int cx = -1; cx <= 1; cx += 2)
                    for (int cy = -1; cy <= 1; cy += 2)
                        for (int cz = -1; cz <= 1; cz += 2)
                        {
                            Vector3 local = c.pos + new Vector3(cx * half.x, cy * half.y, cz * half.z);
                            Vector3 w = lpos + lrot * local;
                            Vector3 d3 = w - anchor;
                            float eE = Vector3.Dot(d3, east);
                            float eN = Vector3.Dot(d3, north);
                            if (eE < rect.minE) rect.minE = eE;
                            if (eE > rect.maxE) rect.maxE = eE;
                            if (eN < rect.minN) rect.minN = eN;
                            if (eN > rect.maxN) rect.maxN = eN;

                            float dl = Mathf.Repeat(Mathf.Atan2(w.x, -w.z) - lng0 + PiF, TwoPi) - PiF;
                            float la = Mathf.Asin(Mathf.Clamp(w.y / w.magnitude, -1f, 1f)) - lat0;
                            if (dl < lngMin) lngMin = dl;
                            if (dl > lngMax) lngMax = dl;
                            if (la < latMin) latMin = la;
                            if (la > latMax) latMax = la;
                        }
            }
            return true;
        }

        /// <summary>单栋楼的经/纬度区间（相对锚点，弧度）——拷贝链与磁吸的非重叠约束用。</summary>
        internal struct BpRect
        {
            public float lngMin, lngMax, latMin, latMax;
        }

        /// <summary>当前蓝图每栋楼的经纬度区间（BuildExactFootprint 填充）。</summary>
        private static readonly List<BpRect> BpRects = new List<BpRect>(64);

        /// <summary>锚点附近已建建筑的经纬度区间（磁吸候选 + 无碰撞校验用）。</summary>
        private struct EntityIntervalInfo
        {
            public int poolIndex;
            public float lngMin, lngMax, latMin, latMax;
        }
        private static readonly List<EntityIntervalInfo> NearbyEntities = new List<EntityIntervalInfo>(64);

        /// <summary>
        /// 磁吸候选池下标缓存（性能）：拖拽热路径每帧一次的全量 entityPool 扫描改为命中缓存即跳过。
        /// 依据：拖拽期间无法建造，世界池（工厂 + entityCursor）不变，只有锚点小步移动；
        /// 锚点累计位移超过「max(2m, 外拒半径×25%)」、entityCursor 变化、切换工厂或外拒半径
        /// 增大超 1m 时才重扫（阈值远小于 outerReject 里的 snapRadius+planetRadius*0.02+2 富余，
        /// 不会漏掉边缘新进入的候选）。缓存只存粗筛通过的池下标——经纬区间相对锚点
        /// (lng0,lat0)，锚点动区间就变，因此区间永远每帧现算（见 TryMagnetSnap）。
        /// </summary>
        private static readonly List<int> MagnetCandIndices = new List<int>(64);
        private static Vector3 _magnetCacheAnchor;
        private static int _magnetCacheCursor = -1;
        private static PlanetFactory _magnetCacheFactory;
        private static float _magnetCacheReject;

        /// <summary>
        /// 整组蓝图的精确碰撞足迹 + 每栋楼的经纬度区间。
        /// fp = 切平面投影足迹（粗筛/日志用）；lngSpanRad/latSpanRad = 整组经纬度跨度（日志用）；
        /// BpRects = 逐楼经纬度区间（相对锚点，弧度）——拷贝链的“极限间距”与磁吸 0 间距都从这里算。
        /// </summary>
        private static bool BuildExactFootprint(
            BuildTool_BlueprintPaste tool, BlueprintData bp, PlanetFactory factory,
            Vector3 anchor, Vector3 east, Vector3 north,
            float lat0, float lng0, float radius, float latRadPerGrid, float lngStep,
            int yawQ, Vector2 awh, bool lngNeg, bool latNeg, float clearance,
            out Footprint fp, out float lngSpanRad, out float latSpanRad)
        {
            fp = default(Footprint);
            fp.minE = float.MaxValue; fp.minN = float.MaxValue;
            fp.maxE = float.MinValue; fp.maxN = float.MinValue;
            lngSpanRad = 0f; latSpanRad = 0f;
            float minLng = float.MaxValue, maxLng = float.MinValue;
            float minLat = float.MaxValue, maxLat = float.MinValue;
            float m = Mathf.Max(0f, clearance);
            bool any = false;
            BpRects.Clear();

            BlueprintBuilding[] buildings = bp != null ? bp.buildings : null;
            if (buildings == null) return false;
            for (int i = 0; i < buildings.Length; i++)
            {
                BlueprintBuilding b = buildings[i];
                Footprint r;
                float lmin, lmax, tmin, tmax;
                if (!ExactBuildingRect(tool, factory, b, anchor, east, north,
                                       lat0, lng0, radius, latRadPerGrid, lngStep, yawQ, awh,
                                       lngNeg, latNeg,
                                       out r, out lmin, out lmax, out tmin, out tmax)) continue;
                if (m > 0f && IsRelaxItem(b.itemId))
                {
                    r.minE -= m; r.maxE += m;
                    r.minN -= m; r.maxN += m;
                }
                if (r.minE < fp.minE) fp.minE = r.minE;
                if (r.maxE > fp.maxE) fp.maxE = r.maxE;
                if (r.minN < fp.minN) fp.minN = r.minN;
                if (r.maxN > fp.maxN) fp.maxN = r.maxN;
                if (lmin < minLng) minLng = lmin;
                if (lmax > maxLng) maxLng = lmax;
                if (tmin < minLat) minLat = tmin;
                if (tmax > maxLat) maxLat = tmax;

                BpRect pr;
                pr.lngMin = lmin; pr.lngMax = lmax;
                pr.latMin = tmin; pr.latMax = tmax;
                BpRects.Add(pr);
                any = true;
            }

            if (!any || fp.maxE < fp.minE || fp.maxN < fp.minN) return false;
            lngSpanRad = maxLng - minLng;
            latSpanRad = maxLat - minLat;
            return lngSpanRad > 0f && latSpanRad > 0f;
        }

        /// <summary>
        /// 东西向拷贝“极限间距”（不重叠且边缘恰好相接，弧度）：对任意两栋楼 i（本份）与 j（下一份，
        /// 整体向东平移 Δlng），只要两者的纬度区间有交集，就必须 Δlng ≥ lngMax_i − lngMin_j，
        /// 取所有约束的最大值即得最小允许间距；此时至少有一对楼恰好相接（0 间距）。
        /// 直接用整组“经度跨度”会偏大（最东/最西的楼不在同一纬度带上时中间会留缝）。
        /// </summary>
        private static float ChainStrideLng()
        {
            int n = BpRects.Count;
            if (n == 0) return 0f;
            if (n > 160) // 超大蓝图退化为整组跨度（避免 O(n²) 卡顿）
            {
                float lo = float.MaxValue, hi = float.MinValue;
                for (int i = 0; i < n; i++)
                {
                    if (BpRects[i].lngMin < lo) lo = BpRects[i].lngMin;
                    if (BpRects[i].lngMax > hi) hi = BpRects[i].lngMax;
                }
                return hi - lo;
            }
            float best = 0f;
            for (int i = 0; i < n; i++)
            {
                BpRect a = BpRects[i];
                for (int j = 0; j < n; j++)
                {
                    BpRect b = BpRects[j];
                    if (a.latMax <= b.latMin || a.latMin >= b.latMax) continue; // 纬度区间无交集，不可能相撞
                    float need = a.lngMax - b.lngMin;
                    if (need > best) best = need;
                }
            }
            return best;
        }

        /// <summary>南北向拷贝“极限间距”（弧度）：对称地取 max(latMax_i − latMin_j)，仅当经度区间有交集。</summary>
        private static float ChainStrideLat()
        {
            int n = BpRects.Count;
            if (n == 0) return 0f;
            if (n > 160)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                for (int i = 0; i < n; i++)
                {
                    if (BpRects[i].latMin < lo) lo = BpRects[i].latMin;
                    if (BpRects[i].latMax > hi) hi = BpRects[i].latMax;
                }
                return hi - lo;
            }
            float best = 0f;
            for (int i = 0; i < n; i++)
            {
                BpRect a = BpRects[i];
                for (int j = 0; j < n; j++)
                {
                    BpRect b = BpRects[j];
                    if (a.lngMax <= b.lngMin || a.lngMin >= b.lngMax) continue;
                    float need = a.latMax - b.latMin;
                    if (need > best) best = need;
                }
            }
            return best;
        }

        // ==================== 磁吸已有建筑 ====================

        /// <summary>
        /// 磁吸已有建筑（v2.1.4）：全部在“经纬度地面网格”口径下计算。
        /// 幽灵与目标各自取碰撞体角点的经度/纬度区间；沿某轴平移后让区间恰好相接（默认 0 间距），
        /// 不再用切平面投影边缘——高盒体的切平面投影会多留 0.05~0.12 m 的缝，达不到“极限”。
        /// 轴优先级按拖拽方向：横向拖拽优先东西向对齐（并顺势横向居中），纵向拖拽优先南北向，
        /// 避免“拖 X 轴却被南北向吸走”导致没对齐隔壁同类建筑。
        /// </summary>
        private static void TryMagnetSnap(
            PlanetFactory factory,
            Vector3 anchor,
            float lat0, float lng0, float planetRadius,
            float lngSpanRad, float latSpanRad,
            int preferAxis, ref Vector3 snappedAnchor)
        {
            BPColliderSnapPlugin self = Instance;
            float snapRadius = Mathf.Max(0f, self._magnetRadius.Value);
            if (snapRadius <= 0f) return;
            float lateral = self._lateralAlign.Value > 0f ? self._lateralAlign.Value : snapRadius;
            float gapCfg = Mathf.Max(0f, self._gap.Value);
            float gapMetersLng = gapCfg + Mathf.Max(0f, self._snapRedundancy.Value);
            float gapMetersLat = gapCfg + Mathf.Max(Mathf.Max(0f, self._snapRedundancy.Value),
                                                    Mathf.Max(0f, self._snapRedundancyLat.Value));
            float cosLat = Mathf.Max(Mathf.Abs(Mathf.Cos(lat0)), 1e-4f);
            float metersPerLng = planetRadius * cosLat;
            float gapLng = gapMetersLng / Mathf.Max(metersPerLng, 1e-4f);
            float gapLat = gapMetersLat / Mathf.Max(planetRadius, 1e-4f);

            float outerReject = Mathf.Max(lngSpanRad * metersPerLng, latSpanRad * planetRadius)
                                + snapRadius + planetRadius * 0.02f + 2f;

            int m = BpRects.Count;
            if (m == 0) return;

            // 先收集锚点附近所有已建建筑的经纬度区间（候选 + 无碰撞校验两用）。
            // 性能优化：全量扫描只在缓存失效时执行（见 MagnetCandIndices 注释），
            // 命中时跳过 O(全星球实体) 的粗筛，仅对少量缓存候选重算经纬区间。
            EntityData[] pool = factory.entityPool;
            int n = factory.entityCursor;
            if (pool == null || n > pool.Length) n = pool != null ? pool.Length : 0;
            float rejectSqr = outerReject * outerReject;
            float rescanThr = outerReject * 0.25f;
            if (rescanThr < 2f) rescanThr = 2f;
            bool cacheValid = ReferenceEquals(_magnetCacheFactory, factory)
                              && _magnetCacheCursor == n
                              && outerReject <= _magnetCacheReject + 1f;
            if (cacheValid)
            {
                Vector3 da = anchor - _magnetCacheAnchor;
                if (da.sqrMagnitude > rescanThr * rescanThr) cacheValid = false;
            }
            if (!cacheValid)
            {
                MagnetCandIndices.Clear();
                for (int i = 1; i < n; i++)
                {
                    EntityData e = pool[i];
                    if (e.id == 0 || e.modelIndex <= 0) continue;
                    Vector3 d3 = e.pos - anchor;
                    if (d3.sqrMagnitude > rejectSqr) continue; // 粗筛
                    MagnetCandIndices.Add(i);
                }
                _magnetCacheAnchor = anchor;
                _magnetCacheCursor = n;
                _magnetCacheFactory = factory;
                _magnetCacheReject = outerReject;
            }

            NearbyEntities.Clear();
            for (int ci = 0; ci < MagnetCandIndices.Count; ci++)
            {
                int pi = MagnetCandIndices[ci];
                if (pi >= n) continue; // 防御：池收缩（cursor 变化本应已触发重扫，这里兜底）
                EntityData e = pool[pi];
                if (e.id == 0 || e.modelIndex <= 0) continue;
                PrefabDesc desc = GetPrefabDesc(e.modelIndex, factory);
                if (desc == null) continue;
                EntityIntervalInfo info;
                info.poolIndex = pi;
                info.lngMin = 0f; info.lngMax = 0f; info.latMin = 0f; info.latMax = 0f;
                if (!EntityInterval(e, desc, lng0, lat0,
                                    ref info.lngMin, ref info.lngMax, ref info.latMin, ref info.latMax))
                    continue;
                NearbyEntities.Add(info);
            }
            if (NearbyEntities.Count == 0)
            {
                _lastMagnetAxis = -1;
                if (MagnetLogDue())
                    DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[磁吸] 本帧无候选（附近实体 0 个满足重叠/半径条件）");
                return;
            }

            float gLngMin = float.MaxValue, gLngMax = float.MinValue;
            float gLatMin = float.MaxValue, gLatMax = float.MinValue;
            for (int k = 0; k < m; k++)
            {
                BpRect r = BpRects[k];
                if (r.lngMin < gLngMin) gLngMin = r.lngMin;
                if (r.lngMax > gLngMax) gLngMax = r.lngMax;
                if (r.latMin < gLatMin) gLatMin = r.latMin;
                if (r.latMax > gLatMax) gLatMax = r.latMax;
            }

            // 候选评分（单一最优）
            float bestScore = float.MaxValue;
            float bestDLng = 0f, bestDLat = 0f;
            int bestAxis = -1;
            bool found = false;

            // 另一轴“最近一栋楼中心对齐”位移 + 无碰撞校验：下沉为私有静态方法（见文件尾部），
            // 避免局部函数捕获局部变量生成闭包类在拖拽热路径（每帧一次）上产生堆分配。

            for (int ti = 0; ti < NearbyEntities.Count; ti++)
            {
                EntityIntervalInfo tgt = NearbyEntities[ti];
                float tLngMin = tgt.lngMin, tLngMax = tgt.lngMax;
                float tLatMin = tgt.latMin, tLatMax = tgt.latMax;

                // ---- 两轴“贴边”位移（各取位移较小的一侧）----
                float minLngMin = float.MaxValue, maxLngMax = float.MinValue;
                bool anyLatOverlap = false;
                for (int k = 0; k < m; k++)
                {
                    BpRect r = BpRects[k];
                    if (r.latMax <= tLatMin || r.latMin >= tLatMax) continue;
                    anyLatOverlap = true;
                    if (r.lngMin < minLngMin) minLngMin = r.lngMin;
                    if (r.lngMax > maxLngMax) maxLngMax = r.lngMax;
                }
                if (!anyLatOverlap) { minLngMin = gLngMin; maxLngMax = gLngMax; }
                bool lngOverlap = minLngMin < tLngMax && maxLngMax > tLngMin;

                float minLatMin = float.MaxValue, maxLatMax = float.MinValue;
                bool anyLngOverlap = false;
                for (int k = 0; k < m; k++)
                {
                    BpRect r = BpRects[k];
                    if (r.lngMax <= tLngMin || r.lngMin >= tLngMax) continue;
                    anyLngOverlap = true;
                    if (r.latMin < minLatMin) minLatMin = r.latMin;
                    if (r.latMax > maxLatMax) maxLatMax = r.latMax;
                }
                if (!anyLngOverlap) { minLatMin = gLatMin; maxLatMax = gLatMax; }
                bool latOverlap = minLatMin < tLatMax && maxLatMax > tLatMin;

                // 幽灵完全罩住目标：视为有意覆盖，不吸
                if (gLngMin <= tLngMin && gLngMax >= tLngMax && gLatMin <= tLatMin && gLatMax >= tLatMax)
                    continue;

                // 2.23.25 修复：幽灵在【单轴】上完整罩住目标（大蓝图路过孤立小建筑、
                // 另一轴轻微重叠时很常见）时，该轴的重叠子集必然"包含"目标——下方
                // || latOverlap / || lngOverlap 的放行会绕过磁吸半径上限，位移等于
                // 幽灵伸出目标的距离（可远超半径），整组蓝图被瞬移到目标另一侧、
                // 脱离光标。单轴被罩住 → 该轴不参与贴边（另一轴照常）。
                bool latContains = gLatMin <= tLatMin && gLatMax >= tLatMax;
                bool lngContains = gLngMin <= tLngMin && gLngMax >= tLngMax;

                float dLngEdge = 0f, bestLngMag = float.MaxValue;
                bool hasLngShift = false;
                {
                    float dEast = tLngMax + gapLng - minLngMin;  // 幽灵 min 缘贴目标 max 缘
                    float dWest = tLngMin - gapLng - maxLngMax;  // 幽灵 max 缘贴目标 min 缘
                    float magE = Mathf.Abs(dEast) * metersPerLng;
                    float magW = Mathf.Abs(dWest) * metersPerLng;
                    if ((magE <= snapRadius || (lngOverlap && !lngContains)) && magE < bestLngMag) { bestLngMag = magE; dLngEdge = dEast; hasLngShift = true; }
                    if ((magW <= snapRadius || (lngOverlap && !lngContains)) && magW < bestLngMag) { bestLngMag = magW; dLngEdge = dWest; hasLngShift = true; }
                }
                float dLatEdge = 0f, bestLatMag = float.MaxValue;
                bool hasLatShift = false;
                {
                    float dNorth = tLatMax + gapLat - minLatMin; // 幽灵 min 缘贴目标 max 缘
                    float dSouth = tLatMin - gapLat - maxLatMax; // 幽灵 max 缘贴目标 min 缘
                    float magN = Mathf.Abs(dNorth) * planetRadius;
                    float magS = Mathf.Abs(dSouth) * planetRadius;
                    if ((magN <= snapRadius || (latOverlap && !latContains)) && magN < bestLatMag) { bestLatMag = magN; dLatEdge = dNorth; hasLatShift = true; }
                    if ((magS <= snapRadius || (latOverlap && !latContains)) && magS < bestLatMag) { bestLatMag = magS; dLatEdge = dSouth; hasLatShift = true; }
                }
                if (!hasLngShift && !hasLatShift) continue;

                // 主轴：几何上只有一轴分离时用该轴（在目标东/西→东西向，在目标南/北→南北向）；
                // 两轴都分离或都重叠时用拖拽方向。另一轴用“最近一栋楼中心对齐”顺势排齐。
                int primary;
                bool lngOutside = !lngOverlap;
                bool latOutside = !latOverlap;
                if (hasLngShift && !hasLatShift) primary = 0;
                else if (hasLatShift && !hasLngShift) primary = 1;
                else if (lngOutside && !latOutside) primary = 0;
                else if (latOutside && !lngOutside) primary = 1;
                else primary = preferAxis;

                float dLng, dLat;
                if (primary == 0)
                {
                    dLng = dLngEdge;
                    dLat = CenterShiftLatImpl(m, tLatMin, tLatMax, planetRadius, lateral);
                }
                else
                {
                    dLat = dLatEdge;
                    dLng = CenterShiftLngImpl(m, tLngMin, tLngMax, metersPerLng, lateral);
                }

                if (CollidesOtherImpl(m, tgt.poolIndex, dLng, dLat)) continue;
                float score = Mathf.Abs(dLng) * metersPerLng + Mathf.Abs(dLat) * planetRadius;
                if (_lastMagnetAxis == primary) score *= 0.85f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestDLng = dLng;
                    bestDLat = dLat;
                    bestAxis = primary;
                    found = true;
                }
            }

            // 选全局最优候选（贴边位移 + 另一轴排齐，取总位移最小者）
            if (!found)
            {
                _lastMagnetAxis = -1;
                if (MagnetLogDue())
                    DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[磁吸] 本帧无候选（附近实体 0 个满足重叠/半径条件）");
                return;
            }
            _lastMagnetAxis = bestAxis;

            if (MagnetLogDue())
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox(string.Format(CultureInfo.InvariantCulture,
                    "[磁吸] 平移 东 {0:F3} m / 北 {1:F3} m（贴边轴={2}，经/纬度区间对齐）",
                    bestDLng * metersPerLng, bestDLat * planetRadius, bestAxis == 0 ? "东西" : "南北"));

            // 直接按经纬度设落点：经度平移对经度区间是精确平移，纬度平移对纬度区间是精确平移
            Vector3 shifted = BlueprintUtils.GetDir(lng0 + bestDLng, lat0 + bestDLat) * snappedAnchor.magnitude;
            snappedAnchor = shifted;
        }

        // ---- 磁吸辅助计算（原 TryMagnetSnap 局部函数下沉为静态方法，消除每帧闭包分配）----

        /// <summary>另一轴（纬度）“最近一栋楼中心对齐”位移：对齐幅度 ≤ lateral 米才生效，否则 0。</summary>
        private static float CenterShiftLatImpl(int count, float tmin, float tmax, float planetRadius, float lateral)
        {
            float tc = (tmin + tmax) * 0.5f;
            float c0 = 0f, bd = float.MaxValue;
            for (int k = 0; k < count; k++)
            {
                float c = (BpRects[k].latMin + BpRects[k].latMax) * 0.5f;
                float dd = Mathf.Abs(c - tc);
                if (dd < bd) { bd = dd; c0 = c; }
            }
            float ds = tc - c0;
            return Mathf.Abs(ds) * planetRadius <= lateral ? ds : 0f;
        }

        /// <summary>另一轴（经度）“最近一栋楼中心对齐”位移：对齐幅度 ≤ lateral 米才生效，否则 0。</summary>
        private static float CenterShiftLngImpl(int count, float tmin, float tmax, float metersPerLng, float lateral)
        {
            float tc = (tmin + tmax) * 0.5f;
            float c0 = 0f, bd = float.MaxValue;
            for (int k = 0; k < count; k++)
            {
                float c = (BpRects[k].lngMin + BpRects[k].lngMax) * 0.5f;
                float dd = Mathf.Abs(c - tc);
                if (dd < bd) { bd = dd; c0 = c; }
            }
            float ds = tc - c0;
            return Mathf.Abs(ds) * metersPerLng <= lateral ? ds : 0f;
        }

        /// <summary>
        /// 无碰撞校验：按候选位移整体平移后，幽灵的每栋楼不得与“其它”已建建筑在经纬度区间上重叠
        /// （v2.1.5：旧版只对单个目标对齐，可能把幽灵贴到 A 的同时压进 B —— 就是“磁吸判定错误、多了很多”）。
        /// 超大蓝图（count×候选数 > 30000）跳过校验，避免卡顿。
        /// </summary>
        private static bool CollidesOtherImpl(int count, int targetPoolIndex, float dLng, float dLat)
        {
            if ((long)count * NearbyEntities.Count > 30000L) return false;
            for (int bi = 0; bi < count; bi++)
            {
                BpRect r = BpRects[bi];
                float gl0 = r.lngMin + dLng, gl1 = r.lngMax + dLng;
                float gt0 = r.latMin + dLat, gt1 = r.latMax + dLat;
                for (int qi = 0; qi < NearbyEntities.Count; qi++)
                {
                    if (NearbyEntities[qi].poolIndex == targetPoolIndex) continue;
                    EntityIntervalInfo q = NearbyEntities[qi];
                    if (gt1 <= q.latMin || gt0 >= q.latMax) continue;
                    if (gl1 <= q.lngMin || gl0 >= q.lngMax) continue;
                    return true;
                }
            }
            return false;
        }

        /// <summary>已建建筑的经/纬度区间（相对锚点锚点的 lng0/lat0，弧度）。</summary>
        private static bool EntityInterval(
            EntityData e, PrefabDesc desc, float lng0, float lat0,
            ref float tLngMin, ref float tLngMax, ref float tLatMin, ref float tLatMax)
        {
            CollectForBuildColliders(desc);
            if (ReuseColliderList.Count == 0) return false;
            tLngMin = float.MaxValue; tLngMax = float.MinValue;
            tLatMin = float.MaxValue; tLatMax = float.MinValue;
            for (int k = 0; k < ReuseColliderList.Count; k++)
            {
                ColliderData c = ReuseColliderList[k];
                Vector3 half = ColliderHalf(c);
                for (int cx = -1; cx <= 1; cx += 2)
                    for (int cy = -1; cy <= 1; cy += 2)
                        for (int cz = -1; cz <= 1; cz += 2)
                        {
                            Vector3 local = c.pos + new Vector3(cx * half.x, cy * half.y, cz * half.z);
                            Vector3 w = e.pos + e.rot * local;
                            float dl = Mathf.Repeat(Mathf.Atan2(w.x, -w.z) - lng0 + PiF, TwoPi) - PiF;
                            float la = Mathf.Asin(Mathf.Clamp(w.y / w.magnitude, -1f, 1f)) - lat0;
                            if (dl < tLngMin) tLngMin = dl;
                            if (dl > tLngMax) tLngMax = dl;
                            if (la < tLatMin) tLatMin = la;
                            if (la > tLatMax) tLatMax = la;
                        }
            }
            return tLngMin <= tLngMax && tLatMin <= tLatMax;
        }

        // ==================== 反馈 ====================

        /// <summary>游戏内实时提示（与游戏本体 UIRealtimeTip 相同的弹出方式）。</summary>
        private static void Tip(string text)
        {
            try { UIRealtimeTip.Popup(text, true, 0); } catch { }
        }

        // ==================== 碰撞体数据（与游戏本体 IL 完全一致的展开） ====================

        /// <summary>
        /// 取一个建筑的真实“建造碰撞体”列表。
        /// 口径（全部来自 PrefabDesc.ReadPrefab 的 IL，见 README 附录）：
        ///   1. colliders[] 中 isForBuild（usage==1）的碰撞体——这是游戏判定的“参与建造”集合；
        ///      （注意：游戏自己的 buildColliders 数组会把第 3 个起的盒体丢弃、并把最后一个缩成 0.1³，
        ///        所以这里直接从 colliders 原始筛选，才是完整、未被篡改的碰撞数据）
        ///   2. 兜底：buildCollider（hasBuildCollider 时）→ colliders 全部。
        /// </summary>
        private static void CollectForBuildColliders(PrefabDesc desc)
        {
            ReuseColliderList.Clear();
            if (desc.colliders != null)
            {
                for (int i = 0; i < desc.colliders.Length; i++)
                {
                    ColliderData c = desc.colliders[i];
                    if (c.isForBuild) ReuseColliderList.Add(c);
                }
                if (ReuseColliderList.Count > 0) return;
            }
            if (desc.hasBuildCollider) ReuseColliderList.Add(desc.buildCollider);
            if (ReuseColliderList.Count == 0 && desc.colliders != null)
            {
                for (int i = 0; i < desc.colliders.Length; i++) ReuseColliderList.Add(desc.colliders[i]);
            }
        }

        /// <summary>
        /// 单个碰撞体的模型局部半尺寸（米）。展开公式与 ColliderData.InitFromCollider 的 IL 一致：
        ///   盒体(3)：|R(q)| × ext；胶囊(2)：|ext| + radius；球体(1)：radius。
        /// </summary>
        private static Vector3 ColliderHalf(ColliderData c)
        {
            int shape = (int)c.shape; // idType 第 24~25 位：1=球 2=胶囊 3=盒（get_shape 的 IL）
            if (shape == 3)
            {
                Quaternion q = c.q;
                float x2 = q.x + q.x, y2 = q.y + q.y, z2 = q.z + q.z;
                float m00 = 1f - q.y * y2 - q.z * z2, m01 = q.x * y2 - q.w * z2, m02 = q.x * z2 + q.w * y2;
                float m10 = q.x * y2 + q.w * z2, m11 = 1f - q.x * x2 - q.z * z2, m12 = q.y * z2 - q.w * x2;
                float m20 = q.x * z2 - q.w * y2, m21 = q.y * z2 + q.w * x2, m22 = 1f - q.x * x2 - q.y * y2;
                return new Vector3(
                    Mathf.Abs(m00) * c.ext.x + Mathf.Abs(m01) * c.ext.y + Mathf.Abs(m02) * c.ext.z,
                    Mathf.Abs(m10) * c.ext.x + Mathf.Abs(m11) * c.ext.y + Mathf.Abs(m12) * c.ext.z,
                    Mathf.Abs(m20) * c.ext.x + Mathf.Abs(m21) * c.ext.y + Mathf.Abs(m22) * c.ext.z);
            }
            if (shape == 2)
            {
                return new Vector3(
                    Mathf.Abs(c.ext.x) + c.radius,
                    Mathf.Abs(c.ext.y) + c.radius,
                    Mathf.Abs(c.ext.z) + c.radius);
            }
            return new Vector3(c.radius, c.radius, c.radius);
        }

        /// <summary>单个碰撞体在模型空间的包围盒：pos ± ColliderHalf。</summary>
        private static void ColliderModelAABB(ColliderData c, out Vector3 mn, out Vector3 mx)
        {
            Vector3 half = ColliderHalf(c);
            mn = c.pos - half;
            mx = c.pos + half;
        }

        private static PrefabDesc GetPrefabDesc(short modelIndex, PlanetFactory factory)
        {
            if (modelIndex <= 0) return null;
            // PrefabDescByModelIndex 是 PlanetFactory 的公开静态总表（按 modelIndex 索引，IL 核实）
            PrefabDesc[] table = PlanetFactory.PrefabDescByModelIndex;
            if (table != null && (int)modelIndex < table.Length)
            {
                PrefabDesc d = table[modelIndex];
                if (d != null) return d;
            }
            ModelProto proto = LDB.models.Select(modelIndex);
            return proto != null ? proto.prefabDesc : null;
        }

        // ==================== 调试输出（核实用） ====================

        private static void DumpBlueprintColliders(
            BlueprintData bp, PlanetFactory factory, Footprint fp,
            float lngSpanRad, float latSpanRad, float radius, float lat0, int seg)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("========== 蓝图碰撞盒核实数据（来源：PrefabDesc.colliders 运行时实测） ==========");
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "星球半径 R={0:F2} m；锚点纬度={1:F2}°；1 格北向={2:F3} m；1 格东向(锚点)={3:F3} m{4}",
                    radius, lat0 * Mathf.Rad2Deg, BlueprintUtils.GetLatitudeRadPerGrid(seg) * radius,
                    BlueprintUtils.GetLongitudeRadPerGrid(lat0, seg) * radius * Mathf.Max(Mathf.Abs(Mathf.Cos(lat0)), 1e-4f),
                    Environment.NewLine);

                BlueprintBuilding[] buildings = bp.buildings;
                for (int i = 0; i < buildings.Length; i++)
                {
                    BlueprintBuilding b = buildings[i];
                    if (b == null) continue;
                    PrefabDesc desc = GetPrefabDesc(b.modelIndex, factory);
                    if (desc == null) continue;

                    CollectForBuildColliders(desc);
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "建筑#{0} modelIndex={1} itemId={2} 建造碰撞体数={3}{4}",
                        i, b.modelIndex, b.itemId, ReuseColliderList.Count, Environment.NewLine);

                    for (int k = 0; k < ReuseColliderList.Count; k++)
                    {
                        ColliderData c = ReuseColliderList[k];
                        Vector3 mn, mx;
                        ColliderModelAABB(c, out mn, out mx);
                        sb.AppendFormat(CultureInfo.InvariantCulture,
                            "  [{0}] shape={1} pos=({2:F3},{3:F3},{4:F3}) ext=({5:F3},{6:F3},{7:F3}) radius={8:F3}" +
                            " q=({9:F3},{10:F3},{11:F3},{12:F3}) → 包围盒 min=({13:F3},{14:F3},{15:F3}) max=({16:F3},{17:F3},{18:F3}){19}",
                            k, (int)c.shape, c.pos.x, c.pos.y, c.pos.z, c.ext.x, c.ext.y, c.ext.z, c.radius,
                            c.q.x, c.q.y, c.q.z, c.q.w,
                            mn.x, mn.y, mn.z, mx.x, mx.y, mx.z, Environment.NewLine);
                    }
                }

                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "整组蓝图精确碰撞足迹（相对锚点，米）：东 [{0:F3}, {1:F3}]  北 [{2:F3}, {3:F3}]；" +
                    "尺寸 东 {4:F3} × 北 {5:F3}{6}",
                    fp.minE, fp.maxE, fp.minN, fp.maxN,
                    fp.maxE - fp.minE, fp.maxN - fp.minN, Environment.NewLine);
                float chainLng = ChainStrideLng();
                float chainLat = ChainStrideLat();
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "整组经/纬度跨度：经度 {0:F5} rad（{1:F4} m）/ 纬度 {2:F5} rad（{3:F4} m）{4}",
                    lngSpanRad, lngSpanRad * radius * Mathf.Max(Mathf.Abs(Mathf.Cos(lat0)), 1e-4f),
                    latSpanRad, latSpanRad * radius, Environment.NewLine);
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "极限拷贝步距（逐楼两两约束，0 间距、不含配置间距）：东西向 {0:F4} m / 南北向 {1:F4} m{2}",
                    chainLng * radius * Mathf.Max(Mathf.Abs(Mathf.Cos(lat0)), 1e-4f),
                    chainLat * radius, Environment.NewLine);
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox(sb.ToString());
            }
            catch (Exception ex)
            {
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolboxWarning("输出碰撞盒核实数据失败：" + ex.Message);
            }
        }

        internal struct Footprint
        {
            public float minE, maxE, minN, maxN;
        }

        // ==================== 实摆验证（游戏实际摆放 vs 我的预测） ====================

        /// <summary>
        /// DeterminePreviewsPrestage 的后置补丁：此时游戏已按它的公式把每个预览摆好（BuildPreview.lpos/lrot）。
        /// 开启“输出碰撞盒核实数据”后，把实际摆放的碰撞盒投影到锚点切平面，与 v2.1.0 精确几何预测逐楼对比。
        /// 预测与 RealignmentCore 用同一个 ExactBuildingRect（游戏本体摆放公式重建），因此偏差应接近 0；
        /// 同时输出“按真实碰撞体角跨度”的拷贝步距，供核对是否还会逐份重叠判红。
        /// </summary>
        internal static void DeterminePreviewsPrestage_Postfix(BuildTool_BlueprintPaste __instance)
        {
            try
            {
                BPColliderSnapPlugin self = Instance;
                if (self == null || !self._debugDump.Value) return;
                if (Time.unscaledTime < _lastPlacementLog + 1.5f) return;
                _lastPlacementLog = Time.unscaledTime;

                BuildTool_BlueprintPaste tool = __instance;
                BlueprintData bp = tool.blueprint;
                if (bp == null || bp.buildings == null || bp.buildings.Length == 0) return;
                if (tool.bpPool == null) return;
                Vector3[] dots = tool.dotsSnapped;
                if (dots == null || dots.Length == 0 || tool.dotsCursor <= 0 || dots[0].sqrMagnitude < 1e-8f) return;
                PlanetData planet = tool.planet;
                if (planet == null || !planet.factoryLoaded) return;
                PlanetFactory factory = planet.factory;
                if (factory == null) return;

                Vector3 anchor = dots[0];
                Vector3 an = anchor.normalized;
                float lat0 = BlueprintUtils.GetLatitudeRad(an);
                float lng0 = BlueprintUtils.GetLongitudeRad(an);
                float sl = Mathf.Sin(lat0), cl = Mathf.Cos(lat0), sL = Mathf.Sin(lng0), cL = Mathf.Cos(lng0);
                Vector3 east = new Vector3(cL, 0f, sL);
                Vector3 north = new Vector3(-sl * sL, cl, sl * cL);
                int seg = tool.segment;
                float latRadPerGrid = BlueprintUtils.GetLatitudeRadPerGrid(seg);
                float lngStep = BlueprintUtils.GetLongitudeRadPerGrid(lat0, seg);

                int yawQ = Mathf.FloorToInt(tool.yaw / 89.9f);
                yawQ = ((yawQ % 4) + 4) % 4;
                bool lngNeg = (yawQ == 1 || yawQ == 2);
                bool latNeg = (yawQ == 2 || yawQ == 3);
                BlueprintArea primary = (bp.areas != null && bp.areas.Length > 0)
                    ? bp.areas[Mathf.Clamp(bp.primaryAreaIdx, 0, bp.areas.Length - 1)]
                    : null;
                if (primary == null) return;
                if (bp.areas.Length > 1) return; // 跨区蓝图不做重排/预测（与 RealignmentCore 一致）
                Vector2 awh = BlueprintUtils.TransitionWidthAndHeight(tool.yaw, primary.width, primary.height);

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("========== 实摆验证 v2.2.0：精确几何预测 vs 游戏实际摆放（第1份拷贝，锚点切平面米） ==========");
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "yaw={0:F0}(象限{1}) 纬度={2:F2}° 每格北向={3:F3}m 每格经度={4:F6}rad{5}",
                    tool.yaw, yawQ, lat0 * Mathf.Rad2Deg, latRadPerGrid * planet.realRadius, lngStep, Environment.NewLine);

                int n = Mathf.Min(tool.bpCursor, bp.buildings.Length);
                if (n > 20) n = 20;
                float aMinE = float.MaxValue, aMaxE = float.MinValue, aMinN = float.MaxValue, aMaxN = float.MinValue;
                float pMinE = float.MaxValue, pMaxE = float.MinValue, pMinN = float.MaxValue, pMaxN = float.MinValue;
                float realRadius = planet.realRadius;
                BpRects.Clear();

                for (int i = 0; i < n; i++)
                {
                    BuildPreview p = tool.bpPool[i];
                    BlueprintBuilding b = bp.buildings[i];
                    if (p == null || p.desc == null || b == null) continue;
                    PrefabDesc desc = p.desc;

                    // ---- 游戏实际摆放：lpos + lrot × 碰撞体包围盒角点，投影到东/北 ----
                    CollectForBuildColliders(desc);
                    float gMinE = float.MaxValue, gMaxE = float.MinValue, gMinN = float.MaxValue, gMaxN = float.MinValue;
                    for (int k = 0; k < ReuseColliderList.Count; k++)
                    {
                        Vector3 mn, mx;
                        ColliderModelAABB(ReuseColliderList[k], out mn, out mx);
                        for (int cx = 0; cx < 2; cx++)
                            for (int cy = 0; cy < 2; cy++)
                                for (int cz = 0; cz < 2; cz++)
                                {
                                    Vector3 local = new Vector3(cx == 0 ? mn.x : mx.x, cy == 0 ? mn.y : mx.y, cz == 0 ? mn.z : mx.z);
                                    Vector3 w = p.lpos + p.lrot * local;
                                    Vector3 d3 = w - anchor;
                                    float eE = Vector3.Dot(d3, east);
                                    float eN = Vector3.Dot(d3, north);
                                    if (eE < gMinE) gMinE = eE;
                                    if (eE > gMaxE) gMaxE = eE;
                                    if (eN < gMinN) gMinN = eN;
                                    if (eN > gMaxN) gMaxN = eN;
                                }
                    }

                    // ---- v2.1.0 预测：与 RealignmentCore 同一套“游戏摆放公式 + 碰撞盒角点”重建 ----
                    Footprint q;
                    float qlMin, qlMax, qtMin, qtMax;
                    if (!ExactBuildingRect(tool, factory, b, anchor, east, north,
                                           lat0, lng0, realRadius, latRadPerGrid, lngStep,
                                           yawQ, awh, lngNeg, latNeg,
                                           out q, out qlMin, out qlMax, out qtMin, out qtMax)) continue;
                    BpRect pr;
                    pr.lngMin = qlMin; pr.lngMax = qlMax;
                    pr.latMin = qtMin; pr.latMax = qtMax;
                    BpRects.Add(pr);

                    if (gMinE < aMinE) aMinE = gMinE;
                    if (gMaxE > aMaxE) aMaxE = gMaxE;
                    if (gMinN < aMinN) aMinN = gMinN;
                    if (gMaxN > aMaxN) aMaxN = gMaxN;
                    if (q.minE < pMinE) pMinE = q.minE;
                    if (q.maxE > pMaxE) pMaxE = q.maxE;
                    if (q.minN < pMinN) pMinN = q.minN;
                    if (q.maxN > pMaxN) pMaxN = q.maxN;

                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "楼{0} idx={1} 实际 E[{2:F3},{3:F3}] N[{4:F3},{5:F3}]  预测 E[{6:F3},{7:F3}] N[{8:F3},{9:F3}]" +
                        "  偏差 dE=({10:F3},{11:F3}) dN=({12:F3},{13:F3}){14}",
                        i, b.modelIndex, gMinE, gMaxE, gMinN, gMaxN, q.minE, q.maxE, q.minN, q.maxN,
                        gMinE - q.minE, gMaxE - q.maxE, gMinN - q.minN, gMaxN - q.maxN, Environment.NewLine);
                }

                float chainStrideE = ChainStrideLng() * realRadius * Mathf.Max(Mathf.Abs(Mathf.Cos(lat0)), 1e-4f);
                float chainStrideN = ChainStrideLat() * realRadius;
                float gapLog = Mathf.Max(0f, self._gap.Value);
                float redLog = Mathf.Max(0f, self._snapRedundancy.Value);
                float redLogN = Mathf.Max(Mathf.Max(0f, self._snapRedundancy.Value),
                                          Mathf.Max(0f, self._snapRedundancyLat.Value));
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "整组：实际 E[{0:F3},{1:F3}] N[{2:F3},{3:F3}]  预测 E[{4:F3},{5:F3}] N[{6:F3},{7:F3}]{8}",
                    aMinE, aMaxE, aMinN, aMaxN, pMinE, pMaxE, pMinN, pMaxN, Environment.NewLine);
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "极限拷贝步距（逐楼两两约束，0 间距）：东西向 {0:F4} m / 南北向 {1:F4} m；" +
                    "加间距 {2:F3} + 冗余(东西 {3:F4} / 南北 {4:F4}) 后实际步距 东西 {5:F4} / 南北 {6:F4} m{7}",
                    chainStrideE, chainStrideN, gapLog, redLog, redLogN,
                    chainStrideE + gapLog + redLog, chainStrideN + gapLog + redLogN, Environment.NewLine);
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox(sb.ToString());
            }
            catch (Exception ex)
            {
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolboxWarning("实摆验证输出失败：" + ex.Message);
            }
        }
    }
}
