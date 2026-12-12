using System;
using System.Collections.Generic;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 自动研究队列（重制版 DSPAutoResearchQueue 1.0.0 合并进工具箱，取代旧 AutoTechQueueFeature）。
    ///
    /// 每 N 秒（默认 3 秒）检查一次研究队列，队列占用不足「上限 − 1」格（留 1 格手动）时自动补队。
    /// 排队引擎（严格官方标准版）：
    ///   ① 只排官方"蓝色可研究"科技：门槛与 GameHistoryData.CanEnqueueTechIgnoreFull 一致
    ///      （全部前置 TechUnlocked 或已在队列/在研；PreTechsMax 分支走 queued-1+curLevel>=maxLevel）。
    ///   ② 材料链条复刻官方 UITechNode.CollectMaterialTech：
    ///      materialUnlockRules 特例映射 → ItemProto.preTech（物品未解锁）→ ItemProto.maincraft 材料递归。
    ///   ③ 排队目标永远是链条最前端"当前即可研究"的科技；官方 CanEnqueueTech 终检通过才入队。
    ///   ④ 严格档位等待：全部未研究科技（含已排队/在研）的最低层=前沿层，前沿层没全部研究
    ///      完成之前绝不排队更高层的科技（例：蓝糖科技全部研究完才排含红糖的科技）；
    ///      链条下探目标同样受糖层屏障约束——防止把高层的科技提前插队。
    /// 优先级（AutoResearchPolicy）：
    ///   1) 开局生产科技优先（无需矩阵）：电磁学1001 → 电磁矩阵1002 → 制造台Mk.I 1201 →
    ///      自动化冶金1401 → 基础物流系统1601 → 机甲核心1 2101 → 批量建造1 2701
    ///   2) 分层：材料科技(0) → 蓝(1) → 红(2) → 黄(3) → 紫(4) → 绿(5) → 白(6)，先排完低层；
    ///      严格档位等待：低层没全部研究完成前，高层科技一律不排队
    ///   3) 层内用户指定优先表（TierPriority，百位=层）：
    ///      红：机甲核心2(2102) → 批量建造3(2703) → X射线裂解(1103)
    ///      黄：钛合金1414 → 星际物流1605 → 集装物流1607 → 机甲核心3 2103 → 批量建造4 2704 →
    ///          高强度材料1132 → 微型核聚变1416 → 星际电力运输1512 → 气态行星开采1606 →
    ///          高强度轻质结构1521 → 运输船引擎1~3(3401-03) → 机舱扩容1~4(3501-04) →
    ///          集装分拣器改良1~5(3311-15) → 机舱容量3~5(2303-05)
    ///      紫：机甲核心4(2104) → 驱动引擎4(2904) → 批量建造5(2705) → 运输船引擎4(3404)
    ///      绿：光子聚束采矿1304 → 集装分拣器改良6 3316 → 宇宙探索4 4104；应力系统1523 强制绿层最后；
    ///      应力系统 1 级入队即自动补排到满级（队列连排，等级上限跟随游戏当前版本，不固定 6 级），
    ///      独占队列直至满级完成，期间不再排队其它科技
    ///   6) 防空转兜底：常规候选全部卡死（前沿被黑雾/非官方科技堵住等）时，自动分析还能升级的
    ///      多级/无限科技按同一排序补进空位（只走官方 CanEnqueueTech 准入，不参与糖层屏障）
    ///   4) 全局优先科技组（前置约束仍然最高）：运输船引擎(3401-06) > 机舱扩容(3501-10) >
    ///      机甲核心(2102-06) > 批量建造(2702-06)
    ///   5) 同层先按消耗矩阵种类数少→多，再按矩阵消耗总量低→高；解锁新配方的优先于纯加成；层内顺序表；最后按 ID
    /// 排除：任务自动完成科技（ID 1）；消耗黑雾矩阵（物品 5201）的科技。
    /// 注意 1001电磁学/1002电磁矩阵 是真实可研究科技，作为链条前置/材料解锁科技照常排队。
    ///
    /// 快捷键（默认 H + LeftShift + LeftControl，即 Ctrl+Shift+H）切换总开关（默认关），
    /// 切换时弹原版实时提示；开关也可以在工具箱「快捷键和功能开关」页直接点。
    ///
    /// 若检测到独立版仍在运行（GUID com.miaomiaodouyin.DSPAutoResearchQueue，
    /// 或旧版 miaomiaodouyin.DSPAutoTechQueue），本功能自动休眠，避免双份补队列互相打架。
    /// </summary>
    internal static class AutoResearchQueueFeature
    {
        internal static ConfigEntry<bool> Enable;          // 自动补队列总开关
        internal static ConfigEntry<string> Hotkey;        // 开关快捷键（字符串，UI 可改）
        internal static ConfigEntry<float> CheckInterval;  // 检查间隔（秒）

        internal static KeyCode arqMain = KeyCode.H;
        internal static KeyCode[] arqMods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };

        private static bool _on;                   // 运行时开关（与 cfg 同步）
        private static float _timer;
        private static bool _sleep;                // 检测到独立版时休眠
        private static bool _sleepLogged;
        private static bool _errLogged;

        private static readonly AutoResearchEngine Engine = new AutoResearchEngine();

        private const string GuidNew = "com.miaomiaodouyin.DSPAutoResearchQueue";
        private const string GuidLegacy = "miaomiaodouyin.DSPAutoTechQueue"; // 旧版（已废弃）也防打架

        /// <summary>独立版在运行时为 true（本功能自动休眠）。</summary>
        internal static bool Asleep
        {
            get { return _sleep; }
        }

        /// <summary>由 BlueprintOffsetPlugin.Awake 调用（cfg 节「自动研究队列/AutoResearchQueue」）。</summary>
        internal static void Init(ConfigFile cfg)
        {
            _sleep = Chainloader.PluginInfos != null &&
                     (Chainloader.PluginInfos.ContainsKey(GuidNew) || Chainloader.PluginInfos.ContainsKey(GuidLegacy));

            Enable = cfg.Bind("自动研究队列/AutoResearchQueue", "自动补队列", false,
                "每 3 秒自动把科技加入研究队列，最多占 7 槽（留 1 格手动）。前置优先、材料链自动回退、开局生产科技优先、蓝-红-黄-紫-绿-白分层排队、糖层屏障（低层没研究或在队列里接管前不排高层，已排队/在研不算堵门）、层内按矩阵种类数与消耗量排序、黑雾科技与非官方科技排除、旧版遗留科技（分拣器货物叠加3301-3306）排除、戴森球应力系统1523 绿糖最后：1 级入队即自动补排到满级（等级上限跟随游戏当前版本，不固定 6 级），独占队列直至满级完成才排其它科技；常规候选全部卡住时，自动把还能升级的多级/无限科技补进空位，不空转。默认关闭，可用 Ctrl+Shift+H 或工具箱开关行打开。");
            Hotkey = cfg.Bind("自动研究队列/AutoResearchQueue", "开关快捷键", "H + LeftShift + LeftControl",
                "切换「自动补队列」开/关。格式：键名用 KeyCode 枚举名、+ 分隔，顺序随意，例如 H + LeftShift + LeftControl。");
            CheckInterval = cfg.Bind("自动研究队列/AutoResearchQueue", "检查间隔（秒）", 3f,
                "自动补队列的检查间隔，最小 1 秒。");
            if (CheckInterval.Value < 1f) { CheckInterval.Value = 1f; }
            _on = Enable.Value;
            Enable.SettingChanged += OnEnableChanged;
            ParseHotkeys();

            if (!_sleep)
            {
                BlueprintOffsetPlugin.LogToolbox("[自动研究队列] 已合并加载（重制版引擎）：每 " +
                    CheckInterval.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) +
                    " 秒自动补队列至 7 槽（留 1 格）：官方前置语义 + 官方材料链建议 + 开局生产科技优先 + 材料-蓝-红-黄-紫-绿-白分层 + 糖层屏障（低层没接管完才不排高层：已排队/在研视为接管） + 层内种类数/消耗量排序 + 层内优先表 + 黑雾科技排除，快捷键 " +
                    Hotkey.Value + " 切换开关。");
            }
        }

        private static void OnEnableChanged(object sender, EventArgs e)
        {
            _on = Enable != null && Enable.Value;
        }

        /// <summary>解析快捷键文本 → 主键/修饰键（解析失败回退默认，保证功能可用）。</summary>
        internal static void ParseHotkeys()
        {
            KeyCode main; KeyCode[] mods;
            if (Hotkey != null && DSPMiaoToolbox.HotkeyHub.TryParse(Hotkey.Value, out main, out mods))
            {
                arqMain = main; arqMods = mods ?? new KeyCode[0];
            }
            else
            {
                arqMain = KeyCode.H; arqMods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };
            }
        }

        /// <summary>UI「快捷键修改」用：读快捷键原文。</summary>
        internal static string GetHotkeyText()
        {
            try { return Hotkey != null ? Hotkey.Value : "H + LeftShift + LeftControl"; }
            catch { return "H + LeftShift + LeftControl"; }
        }

        /// <summary>UI「快捷键修改」用：写快捷键并立即生效、写盘。成功返回规范化文本。</summary>
        internal static string TrySetHotkey(KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, modifiers);
                if (Hotkey == null) { return null; }
                if (!string.Equals(Hotkey.Value, text, StringComparison.Ordinal))
                {
                    Hotkey.Value = text;
                    ParseHotkeys();
                    BuildFeatures.SaveQuiet();
                }
                return text;
            }
            catch { return null; }
        }

        /// <summary>功能开关（工具箱开关行 / cfg 共用）。</summary>
        internal static bool GetEnable()
        {
            return _on;
        }

        internal static void SetEnable(bool v)
        {
            _on = v;
            try
            {
                if (Enable != null)
                {
                    Enable.Value = v;
                    BuildFeatures.SaveQuiet();
                }
            }
            catch { }
            if (v) { _timer = 0f; }   // 重新开启立即检查一轮
        }

        /// <summary>每帧：开关快捷键 + 定时补队列（由 BlueprintOffsetPlugin.Update 调用）。</summary>
        internal static void Tick()
        {
            if (_sleep)
            {
                if (!_sleepLogged)
                {
                    _sleepLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[自动研究队列] 检测到独立版 DSPAutoResearchQueue/DSPAutoTechQueue 已安装，工具箱内置功能自动休眠（二者留一即可）。");
                }
                return;
            }

            try
            {
                // 快捷键切换开关（组合键顺序无关；正在文本框打字时不响应）
                if (!VFInput.inputing && DSPMiaoToolbox.HotkeyHub.ComboPressed(arqMain, arqMods))
                {
                    SetEnable(!_on);
                    string tip = L10n.T("自动研究队列：" + (_on ? "开" : "关"),
                        "Auto research queue: " + (_on ? "ON" : "OFF"));
                    BlueprintOffsetPlugin.LogToolbox("[自动研究队列] " + tip);
                    ShowTip(tip);
                }

                // 持续自动补队列：每 CheckInterval 秒检查一次，不足（上限-1）格就按优先级补
                if (!_on) return;
                _timer += Time.unscaledDeltaTime;
                if (_timer >= IntervalSeconds())
                {
                    _timer = 0f;
                    Engine.Tick();
                }
            }
            catch (Exception ex)
            {
                if (!_errLogged)
                {
                    _errLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[自动研究队列] Tick 异常（只报一次，功能本次会话停用以免刷屏）: " + ex);
                }
            }
        }

        private static float IntervalSeconds()
        {
            float v = CheckInterval != null ? CheckInterval.Value : 3f;
            if (v < 1f) { v = 1f; }
            return v;
        }

        private static void ShowTip(string msg)
        {
            try
            {
                UIGeneralTips tips = UnityEngine.Object.FindObjectOfType<UIGeneralTips>();
                if (tips != null) { tips.InvokeRealtimeTipAhead(msg); }
            }
            catch { }
        }

        /// <summary>
        /// 一键重排（工具箱按钮）：清空当前研究队列后立即按重制版引擎规则重新填满
        /// （引擎一轮 Tick 会连补多格直到 7 槽或无候选）。返回入队项数；未进入存档返回 -1。
        /// </summary>
        internal static int ResortAll()
        {
            try
            {
                if (GameMain.data == null || GameMain.data.history == null) { return -1; }
                GameHistoryData h = GameMain.data.history;
                // DequeueTech() 无参：弹出队尾科技，循环清空（防死循环加 16 次上限）
                int guard = 0;
                while (h.techQueueLength > 0 && guard++ < 16)
                {
                    h.DequeueTech();
                }
                h.VerifyTechQueue();
                h.VerifyCurrentTech();
                int before = h.techQueueLength;
                Engine.Tick(false); // 手动重排不受应力独占闸门限制，始终能重建队列
                return h.techQueueLength - before;
            }
            catch (Exception)
            {
                return -1;
            }
        }
    }

    /// <summary>优先级策略（移植自重制版 TechPolicy）：全部科技 ID 均按游戏 resources.assets 实测数据核验。</summary>
    internal static class AutoResearchPolicy
    {
        // 排除名单：仅任务自动完成的科技（引擎永不主动把它设为目标，
        // 但 1001电磁学 / 1002电磁矩阵 是真实可研究科技，作为链条前置/材料解锁科技照常排队）
        public static readonly HashSet<int> TaskTechs = new HashSet<int> { 1 };

        // —— 官方科技白名单（v3.4.2 新增：屏蔽非官方科技）——
        // 严格核实来源：游戏本体 resources.assets 的 TechProto 表图标路径 Icons/Tech/NNNN
        // （共 313 个图标 ID；v3.4.5 剔除 3301~3306 分拣器货物叠加——旧版遗留科技，proto 内联名"分拣器货物叠加"，
        //   官方 0.10.34 更新日志仍按旧存档兼容保留，UITechTree._OnUpdate/Do1KeyUnlock 也显式排除 3301~3309；
        //   UXAssist「在升级面板上恢复分拣器货物堆叠的升级」会把它们 IsObsolete=false 显示出来——不排队。
        //   v3.4.6 网络核实（dsp-wiki Technologies/Upgrades 两页比对）后补回 6001~6006 强化结构 1~6：
        //   该号段虽与六种物品矩阵同号，但分属科技/物品两个编号空间，Icons/Tech/6001~6006 实测存在）。
        // 白名单之外的科技（模组新增科技 / 无图标的隐藏任务科技 / 旧版遗留科技）一律不进自动研究队列，
        // 也不参与糖层屏障与链条下探，避免模组科技霸占队列或卡住前沿层。
        public static readonly HashSet<int> OfficialTechIds = new HashSet<int>
        {
            1001, 1002, 1101, 1102, 1103, 1104, 1105, 1111, 1112, 1113,
            1114, 1120, 1121, 1122, 1123, 1124, 1125, 1126, 1131, 1132,
            1133, 1134, 1141, 1142, 1143, 1144, 1145, 1151, 1152, 1153,
            1201, 1202, 1203, 1302, 1303, 1304, 1305, 1311, 1312, 1401,
            1402, 1403, 1411, 1412, 1413, 1414, 1415, 1416, 1417, 1501,
            1502, 1503, 1504, 1505, 1506, 1507, 1508, 1509, 1511, 1512,
            1513, 1521, 1522, 1523, 1601, 1602, 1603, 1604, 1605, 1606,
            1607, 1608, 1701, 1702, 1703, 1704, 1705, 1711, 1712, 1801,
            1802, 1803, 1804, 1805, 1806, 1807, 1808, 1809, 1810, 1811,
            1812, 1813, 1814, 1815, 1816, 1817, 1818, 1819, 1820, 1821,
            1822, 1823, 1824, 1826, 1901, 1902, 1903, 1904, 2101, 2102,
            2103, 2104, 2105, 2106, 2201, 2202, 2203, 2204, 2205, 2206,
            2207, 2208, 2301, 2302, 2303, 2304, 2305, 2306, 2307, 2401,
            2402, 2403, 2404, 2405, 2406, 2407, 2501, 2502, 2503, 2504,
            2505, 2506, 2601, 2602, 2603, 2604, 2605, 2606, 2701, 2702,
            2703, 2704, 2705, 2706, 2801, 2802, 2803, 2804, 2805, 2806,
            2807, 2901, 2902, 2903, 2904, 2906, 2951, 2952, 2953, 2954,
            2955, 2956, 3101, 3102, 3103, 3104, 3105, 3106, 3201, 3202,
            3203, 3204, 3205, 3206, 3207, 3208,
            // 3301~3306 = 旧版遗留科技「分拣器货物叠加」（v3.4.5 移除，见上方注释；UXAssist 恢复升级时可见，不排队）
            3311, 3312, 3313, 3314, 3315, 3316, 3401, 3402,
            3403, 3404, 3405, 3406, 3407, 3501, 3502, 3503, 3504, 3505,
            3506, 3507, 3508, 3509, 3510, 3601, 3602, 3603, 3604, 3605,
            3606, 3701, 3702, 3703, 3704, 3705, 3706, 3801, 3802, 3803,
            3901, 3902, 3903, 3904, 4001, 4002, 4003, 4004, 4005, 4101,
            4102, 4103, 4104, 4201, 4202, 4203, 4204, 4205, 4206, 5001,
            5002, 5003, 5004, 5005, 5006, 5101, 5102, 5103, 5104, 5105,
            5106, 5201, 5202, 5203, 5204, 5205, 5206, 5301, 5302, 5303,
            5304, 5305, 5401, 5402, 5403, 5404, 5405, 5601, 5602, 5603,
            5604, 5605, 5701, 5702, 5703, 5704, 5705, 5801, 5802, 5803,
            5804, 5805, 5806, 5807, 5901, 5902, 5903, 5904, 5905, 5906,
            5907,
            // 6001~6006 = 强化结构 1~6（6006 可无限研究；与物品矩阵同号但属科技编号空间，v3.4.6 补回）
            6001, 6002, 6003, 6004, 6005, 6006,
        };

        /// <summary>是否官方科技（白名单内）。模组新增科技 / 隐藏任务科技返回 false。</summary>
        public static bool IsOfficialTech(int tid)
        {
            return OfficialTechIds.Contains(tid);
        }

        // 黑雾物品 ID：Items 含此物品的科技不入队（1509, 1901~1904）
        public const int DarkFogItem = 5201;

        // 全局优先科技组（前置约束仍然最高）：运输船引擎 > 机舱扩容 > 机甲核心 > 批量建造
        public static int GroupRank(int tid)
        {
            if (tid >= 3401 && tid <= 3406) return 0; // 运输船引擎
            if (tid >= 3501 && tid <= 3510) return 1; // 运输机机舱扩容
            if (tid >= 2102 && tid <= 2106) return 2; // 机甲核心 2~6 级
            if (tid >= 2702 && tid <= 2706) return 3; // 批量建造 2~6 级
            return 4;
        }

        // 开局生产科技：无需蓝糖即可研究，最优先。
        // 0=电磁学(1001) → 1=电磁矩阵(1002) → 2=制造台Mk.I(1201) → 3=自动化冶金/熔炉(1401)
        // → 4=基础物流系统/传送带分拣器(1601) → 5=机甲核心Lv1(2101，耗铁块+铜块)
        // → 6=批量建造Lv1/蓝图1(2701，仅耗电路板)
        // 其余科技 50（需要蓝糖的按旧规则排在其后）
        public static int EarlyRank(TechProto t)
        {
            if (t == null || t.Items == null) return 50;
            for (int i = 0; i < t.Items.Length; i++)
                if (t.Items[i] >= 6001 && t.Items[i] <= 6006) return 50; // 消耗矩阵的靠后
            switch (t.ID)
            {
                case 1001: return 0;
                case 1002: return 1;
                case 1201: return 2;
                case 1401: return 3;
                case 1601: return 4;
                case 2101: return 5;
                case 2701: return 6;
            }
            return 50;
        }

        // 层内优先表（用户指定，ID 均经运行时 dump 核实；百位=层）：
        // 红(200)：2102机甲核心2 → 2703批量建造3 → 1103 X射线裂解
        // 黄(300)：1414钛合金 → 1605星际物流 → 1607集装物流 → 2103机甲核心3 → 2704批量建造4
        //          → 1132高强度材料 → 1416微型核聚变 → 1512星际电力运输 → 1606气态行星开采
        //          → 1521高强度轻质结构 → 3401-3403运输船引擎 → 3501-3504运输机舱扩容
        //          → 3311-3315集装分拣器改良 → 2303-2305机舱容量3~5
        // 紫(400)：2104机甲核心4 → 2904驱动引擎4 → 2705批量建造5 → 3404运输船引擎4
        // 绿(500)：1304光子聚束采矿 → 3316集装分拣器改良6 → 4104宇宙探索4
        private static readonly Dictionary<int, int> TierPriority = new Dictionary<int, int>
        {
            { 2102, 200 }, { 2703, 201 }, { 1103, 202 },
            { 1414, 300 }, { 1605, 301 }, { 1607, 302 }, { 2103, 303 }, { 2704, 304 },
            { 1132, 305 }, { 1416, 306 }, { 1512, 307 }, { 1606, 308 }, { 1521, 309 },
            { 3401, 310 }, { 3402, 311 }, { 3403, 312 },
            { 3501, 313 }, { 3502, 314 }, { 3503, 315 }, { 3504, 316 },
            { 3311, 317 }, { 3312, 318 }, { 3313, 319 }, { 3314, 320 }, { 3315, 321 },
            { 2303, 322 }, { 2304, 323 }, { 2305, 324 },
            { 2104, 400 }, { 2904, 401 }, { 2705, 402 }, { 3404, 403 },
            { 1304, 500 }, { 3316, 501 }, { 4104, 502 },
        };

        /// <summary>层内优先序（百位=层，未列出的科技排在该层优先表之后）。</summary>
        public static int TierPriorityRank(int tid)
        {
            int r;
            return TierPriority.TryGetValue(tid, out r) ? r : int.MaxValue;
        }

        /// <summary>Items 中出现的矩阵种类数（6001~6006 去重计数），层内按此从少到多排序。</summary>
        public static int MatrixKindCount(int[] items)
        {
            if (items == null) return 0;
            int mask = 0;
            for (int i = 0; i < items.Length; i++)
            {
                int d = items[i];
                if (d >= 6001 && d <= 6006) mask |= 1 << (d - 6001);
            }
            int c = 0;
            while (mask != 0) { mask &= mask - 1; c++; }
            return c;
        }

        // 糖层：0=材料, 1=蓝(6001), 2=红(6002), 3=黄(6003), 4=紫(6004), 5=绿(6005), 6=白(6006)
        public static int Tier(int[] items)
        {
            int tier = 0;
            for (int i = 0; i < items.Length; i++)
            {
                int it = items[i];
                if (it >= 6001 && it <= 6006 && it - 6000 > tier) tier = it - 6000;
            }
            return tier;
        }

        // 层内顺序（现作为同消耗量内的次级排序）
        public static int TierRank(int tid, int tier)
        {
            if (tier == 1) // 蓝：宇宙探索 1~2 级提前
            {
                if (tid == 4101 || tid == 4102) return 9;
                return 10;
            }
            if (tier == 2) // 红：机甲核心2级 → 批量建造3级 → X射线裂解 → 其它
            {
                if (tid == 2102) return 0;
                if (tid == 2703) return 1;
                if (tid == 1103) return 2;
                return 10;
            }
            if (tier == 3) // 黄：钛合金 → 星际物流运输站 → 运输船引擎1~3 → 机舱扩容1~4
                           //     → 集装分拣器改良1~5级(3311~3315) → 宇宙探索3级(4103) → 其它
            {
                if (tid == 1414) return 0;
                if (tid == 1605) return 1;
                if (tid >= 3401 && tid <= 3403) return 2 + (tid - 3401);
                if (tid >= 3501 && tid <= 3504) return 5 + (tid - 3501);
                if (tid >= 3311 && tid <= 3315) return 9;
                if (tid == 4103) return 9;
                return 10;
            }
            if (tier == 5) // 绿：光子聚束采矿(1304,解锁大型采矿机) → 集装分拣器改良6级(3316)
                           //     → 宇宙探索4级(4104) → 其它 → 戴森球应力系统(1523) 最后
            {
                if (tid == 1304) return 0;
                if (tid == 3316) return 1;
                if (tid == 4104) return 2;
                if (tid == 1523) return 1000;
                return 10;
            }
            return 10;
        }

        // 矩阵消费量：全部 ItemPoints 之和（越低越先排）
        public static long Consumption(TechProto t)
        {
            if (t == null || t.ItemPoints == null) return 0;
            long s = 0;
            for (int i = 0; i < t.ItemPoints.Length; i++) s += t.ItemPoints[i];
            return s;
        }

        // 是否解锁新配方（材料生产科技，优先于纯加成科技）
        public static bool UnlocksRecipes(TechProto t)
        {
            return t != null && t.UnlockRecipes != null && t.UnlockRecipes.Length > 0;
        }

        public static bool IsDarkFogTech(TechProto t)
        {
            for (int i = 0; i < t.Items.Length; i++)
                if (t.Items[i] == DarkFogItem) return true;
            return false;
        }
    }

    /// <summary>
    /// 排队引擎（移植自重制版 AutoQueueEngine，严格官方标准版）：
    /// ① 只排官方"蓝色可研究"科技：门槛与 GameHistoryData.CanEnqueueTechIgnoreFull 一致
    ///    （全部前置 TechUnlocked 或已在队列/在研；PreTechsMax 分支走 queued-1+curLevel&gt;=maxLevel）。
    /// ② 材料链条复刻官方 UITechNode.CollectMaterialTech：
    ///    materialUnlockRules 特例映射 → ItemProto.preTech（物品未解锁）→ ItemProto.maincraft 材料递归。
    /// ③ 排队目标永远是链条最前端"当前即可研究"的科技；由 AutoResearchQueueFeature 定时驱动。
    /// ④ 严格档位等待：前沿层=全部未研究科技（含已排队/在研）的最低层；前沿层没全部研究
    ///    完成之前只排前沿层科技，绝不越层（链条下探目标同样受约束，防止跨层插队）。
    /// </summary>
    internal class AutoResearchEngine
    {
        private readonly List<TechProto> _buf = new List<TechProto>(256);
        private readonly IComparer<TechProto> _cmp = new PolicyComparer();
        private string _lastStatus = "";
        private string _lastTickLog = "";
        private readonly HashSet<int> _checkedItems = new HashSet<int>();

        // 官方 UITechNode.materialUnlockRules（.cctor 实测值）：物品ID -> 建议科技ID数组，-1 表示无建议
        private static readonly Dictionary<int, int[]> MaterialUnlockRules = new Dictionary<int, int[]>
        {
            { 1000, new[] { 1120 } },
            { 1003, new[] { 1402, 2902 } },
            { 1004, new[] { 2902, 1413 } },
            { 1007, new[] { 1102 } },
            { 1011, new[] { -1 } },
            { 1012, new[] { -1 } },
            { 1013, new[] { -1 } },
            { 1014, new[] { -1 } },
            { 1015, new[] { -1 } },
            { 1016, new[] { -1 } },
            { 1114, new[] { 1102 } },
            { 1121, new[] { 1134, 1142, 1606 } },
            { 1208, new[] { 1506 } },
            { 2207, new[] { 1511 } },
        };

        public void Tick(bool respectStressHold = true)
        {
            if (GameMain.data == null || GameMain.data.history == null) return;
            GameHistoryData h = GameMain.data.history;
            if (LDB.techs == null || LDB.techs.dataArray == null) return;

            // 戴森球应力系统（1523，多级科技）特殊队列：一旦研究到该科技，
            // 先把剩余等级连研完成（等级上限跟随游戏当前版本，不固定 6 级），期间不再排队其它科技（其它科技原地等待，不移动）。
            // 一键重排（ResortAll）不受此闸门限制——手动重排应始终能重建队列。
            if (respectStressHold && StressHold(h)) return;

            int maxFill = h.MaxTechQueueCount() - 1; // 8 槽留 1 空位
            int before = h.techQueueLength;
            while (h.techQueueLength < maxFill)
            {
                if (!TryEnqueueOne(h) && !TryEnqueueUpgradeFill(h)) break; // 常规路径卡死 → 升级补位兜底
            }
            int added = h.techQueueLength - before;
            string status = "tick: queueLen=" + h.techQueueLength + "/" + h.MaxTechQueueCount() +
                            " currentTech=" + h.currentTech + " added=" + added + " lastStatus=" + _lastStatus;
            if (status != _lastTickLog)
            {
                _lastTickLog = status;
                BlueprintOffsetPlugin.LogToolbox("[自动研究队列] " + status);
            }
            _lastStatus = "";
        }

        /// <summary>
        /// 戴森球应力系统（1523）独占闸门：该科技成为当前研究（或队首等待开始）且未满级时返回 true。
        /// 关卡切换瞬间 currentTech 可能短暂为 0，用队首 techQueue[0] 兜底，防止空隙里插入别的科技。
        /// </summary>
        private static bool StressHold(GameHistoryData h)
        {
            TechProto stress = LDB.techs.Select(1523);
            if (stress == null || h.TechUnlocked(1523)) return false; // 没该科技或已满级完成
            if (h.currentTech == 1523) return true;                    // 正在研究应力系统
            if (h.techQueueLength > 0 && h.techQueue[0] == 1523) return true; // 队首=应力（覆盖换级瞬间）
            return false;
        }

        /// <summary>应力系统还差几级没有被队列/在研覆盖。
        /// 官方语义：curLevel = 下一个要研究的等级（1-based），不是已完成级数；
        /// 队列第 i 条的等级 = curLevel + i，故剩余等级 = MaxLevel - curLevel + 1，
        /// 再减去已在队列的条数（在研条目本身就在队列里，TechQueuedCount 已计入，无需另减）。
        /// 满级完成（unlocked）时返回 0。</summary>
        private static int StressLevelsNeeded(GameHistoryData h)
        {
            TechProto stress = LDB.techs.Select(1523);
            if (stress == null || h.TechUnlocked(1523)) return 0;
            TechState s = h.TechState(1523);
            int need = stress.MaxLevel - s.curLevel + 1 - h.TechQueuedCount(1523);
            return need > 0 ? need : 0;
        }

        /// <summary>应力系统 1 级入队后立即把剩余等级按顺序补进队列（排满容量为止；剩余由独占闸门兜底）。</summary>
        private static void TopUpStressLevels(GameHistoryData h)
        {
            int maxFill = h.MaxTechQueueCount() - 1; // 与常规补队一致留 1 格
            while (h.techQueueLength < maxFill && h.CanEnqueueTech(1523) && StressLevelsNeeded(h) > 0)
            {
                h.EnqueueTech(1523);
                BlueprintOffsetPlugin.LogToolbox("[自动研究队列] enqueue=1523 (应力系统下一级) OK");
            }
        }

        /// <summary>
        /// 防空转兜底：常规候选全部卡死（前沿被黑雾/非官方科技堵住、糖层屏障拦住唯一候选等）时，
        /// 自动分析哪些科技还能升级（多级科技未满级、无限科技 maxLevel=0），按同一排序补进空位。
        /// 不做链条下探（能升级的科技前置必然已满足）、不参与糖层屏障（防空转优先于分层），
        /// 最终准入完全交给官方 CanEnqueueTech（队列容量/等级上限/PreTechsMax 计数一并校验，
        /// 无限科技同时只能排 1 条、多级科技 curLevel+queued ≤ maxLevel 均由官方把关）。
        /// 每次只补 1 条即返回 true，外层 while 继续补下一条直至排满或无候选。
        /// </summary>
        private bool TryEnqueueUpgradeFill(GameHistoryData h)
        {
            _buf.Clear();
            TechProto[] all = LDB.techs.dataArray;
            for (int i = 0; i < all.Length; i++)
            {
                TechProto t = all[i];
                if (t.ID == 1523) continue; // 应力系统走独占连排流程，不参与兜底
                if (AutoResearchPolicy.TaskTechs.Contains(t.ID)) continue;
                if (AutoResearchPolicy.IsDarkFogTech(t)) continue;
                if (!AutoResearchPolicy.IsOfficialTech(t.ID)) continue;
                if (h.TechUnlocked(t.ID)) continue; // 全部等级已完成（unlocked 仅在满级时为 true）
                // 注意：curLevel==maxLevel 且 !unlocked = 「只差最后一级」（官方语义 curLevel 是下一个要研的等级），
                // 必须放行；能否入队完全交给下方官方 CanEnqueueTech（curLevel+queued ≤ maxLevel）把关。
                _buf.Add(t);
            }
            if (_buf.Count == 0) return false;
            _buf.Sort(_cmp);
            for (int i = 0; i < _buf.Count; i++)
            {
                TechProto t = _buf[i];
                if (!h.CanEnqueueTech(t.ID)) continue; // 官方准入（等级上限/队列上限/前置计数）
                h.EnqueueTech(t.ID);
                bool ok = h.TechQueuedCount(t.ID) > 0 || h.currentTech == t.ID;
                TechState after = h.TechState(t.ID);
                string lv = after.maxLevel > 0
                    ? "Lv" + (after.curLevel + h.TechQueuedCount(t.ID) - 1) + "/" + after.maxLevel // 刚入队这条的等级=curLevel+queued-1
                    : "无限";
                string msg = "enqueue=" + t.ID + " (升级补位 " + lv + ")" + (ok ? " OK" : " FAIL");
                BlueprintOffsetPlugin.LogToolbox("[自动研究队列] " + msg);
                _lastStatus += " " + msg;
                return ok; // 只补 1 条；入队失败也返回，防止 while 死循环
            }
            _lastStatus += " upgradeFill=null(" + _buf.Count + ")";
            return false;
        }

        private bool TryEnqueueOne(GameHistoryData h)
        {
            _buf.Clear();
            TechProto[] all = LDB.techs.dataArray;
            int done = 0, queued = 0;
            int lowestOpen = int.MaxValue; // 最低未完成层（含已排队未完成的）
            for (int i = 0; i < all.Length; i++)
            {
                TechProto t = all[i];
                if (AutoResearchPolicy.TaskTechs.Contains(t.ID)) continue;
                if (AutoResearchPolicy.IsDarkFogTech(t)) continue;
                // 官方白名单：模组新增科技不进候选，也不参与前沿层计算（防止模组科技卡住糖层屏障）
                if (!AutoResearchPolicy.IsOfficialTech(t.ID)) continue;
                if (h.TechUnlocked(t.ID)) { done++; continue; }
                // 已排队/在研 = 低层「有人接管」，不参与糖层屏障（v3.4.7 修复：
                // 此前在研的低层科技会把屏障按在自己层上，把高层候选全部拦掉，
                // 队列饿死不动；现在屏障只看「没有任何科技在处理」的层）
                bool covered = t.ID == 1523
                    ? StressLevelsNeeded(h) <= 0
                    : (h.TechQueuedCount(t.ID) > 0 || h.currentTech == t.ID);
                if (covered) { queued++; continue; }
                int tier = AutoResearchPolicy.Tier(t.Items);
                if (tier < lowestOpen) lowestOpen = tier;
                _buf.Add(t);
            }
            _lastStatus = "cand=" + _buf.Count + " done=" + done + " queued=" + queued +
                          " tierGate=" + (lowestOpen == int.MaxValue ? "-" : lowestOpen.ToString());
            if (_buf.Count == 0) { _lastStatus += " frontier=null"; return false; }

            // 糖层屏障：最低「未覆盖」层（没有任何科技在研究/排队里的层）没排上候选前，不排更高层；
            // 已排队/在研的科技视为有人接管，不再堵住屏障（v3.4.7：修复队列被在研低层科技饿死）；
            // 链条下探追到的科技同样受此约束（如链条把高层的1132提前），防止跨层插队。
            if (lowestOpen < int.MaxValue)
                _buf.RemoveAll(t => AutoResearchPolicy.Tier(t.Items) > lowestOpen);

            _buf.Sort(_cmp);
            // 逐个候选扫描：先满足链条最前端（前置/材料倒推），全部卡死才看下一个候选
            for (int i = 0; i < _buf.Count && i < 96; i++)
            {
                string path;
                TechProto pick = PickReady(h, _buf[i], out path);
                if (pick == null) continue;
                // 屏障同样约束链条追到的科技（如链条把高层的1132提前），防止跨层插队
                if (AutoResearchPolicy.Tier(pick.Items) > lowestOpen) continue;
                // 官方终检：必须通过 CanEnqueueTech 才真正入队，否则视为该候选失败（不再重试同一条链）
                if (!h.CanEnqueueTech(pick.ID))
                {
                    BlueprintOffsetPlugin.LogToolbox("[自动研究队列] reject=" + pick.ID + "(" + path + ") reason=" + DescribeBlock(h, pick));
                    continue;
                }
                h.EnqueueTech(pick.ID);
                if (pick.ID == 1523) TopUpStressLevels(h); // 应力系统：1 级入队即自动补排到满级
                bool ok = h.TechQueuedCount(pick.ID) > 0 || h.currentTech == pick.ID;
                string msg = "enqueue=" + pick.ID +
                             (pick.ID != _buf[i].ID ? " (for " + _buf[i].ID + " chain=" + path + ")" : " chain=self") +
                             (ok ? " OK" : " FAIL");
                BlueprintOffsetPlugin.LogToolbox("[自动研究队列] " + msg);
                _lastStatus += " " + msg;
                if (!ok) return false; // 入队失败：终止本轮，防止 while 死循环
                return true;
            }
            _lastStatus += " frontier=null";
            // v3.4.7 诊断：把卡住屏障的候选亮出来（ID:层），以后一眼看出谁堵门
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < _buf.Count && i < 10; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(_buf[i].ID).Append(':').Append(AutoResearchPolicy.Tier(_buf[i].Items));
            }
            BlueprintOffsetPlugin.LogToolbox("[自动研究队列] 本轮无科技可入队 gate=" + (lowestOpen == int.MaxValue ? "-" : lowestOpen.ToString()) + " 候选=" + _buf.Count + " 前10=" + sb);
            return false;
        }

        // 前置门槛（官方语义，与 CanEnqueueTechIgnoreFull 一致）：已研究 或 已在队列/在研 即满足
        private TechProto BestUnmetPre(GameHistoryData h, TechProto t)
        {
            TechProto best = null;
            AppendUnmetPre(h, t, t.PreTechs, ref best);
            AppendUnmetPre(h, t, t.PreTechsImplicit, ref best);
            return best;
        }

        private void AppendUnmetPre(GameHistoryData h, TechProto t, int[] pres, ref TechProto best)
        {
            if (pres == null) return;
            for (int i = 0; i < pres.Length; i++)
            {
                int pid = pres[i];
                // 任务科技（1001 手动研究等）不跳过：它们是真实前置，未完成时官方会拒绝下游科技，
                // 必须追到它们并排队（入队即成为当前研究，等待手动投放材料）
                if (h.TechUnlocked(pid)) continue;
                if (h.TechQueuedCount(pid) > 0 || h.currentTech == pid) continue;
                TechProto p = LDB.techs.Select(pid);
                if (p == null || AutoResearchPolicy.IsDarkFogTech(p)) continue;
                if (!AutoResearchPolicy.IsOfficialTech(p.ID)) continue; // 非官方前置不追（模组前置留给模组自己处理）
                if (best == null || _cmp.Compare(p, best) < 0) best = p;
            }
        }

        // 统一链条下探：前置未满足→追前置；前置满足但研究材料生产科技未就绪→按官方材料链追。
        // 返回链条最前端当前即可研究的科技。（迭代由 for 上限 32 步兜底，无递归）
        private TechProto PickReady(GameHistoryData h, TechProto start, out string path)
        {
            path = "" + start.ID;
            TechProto cur = start;
            for (int step = 0; step < 32; step++)
            {
                // ① 前置门（官方蓝色标准）
                TechProto pre = BestUnmetPre(h, cur);
                if (pre != null)
                {
                    path += "→pre:" + pre.ID;
                    cur = pre;
                    continue;
                }
                // ② 材料门（官方 UITechNode 建议链）
                int sug = 0;
                if (cur.Items != null)
                {
                    _checkedItems.Clear();
                    for (int i = 0; i < cur.Items.Length && sug == 0; i++)
                        sug = MaterialSuggestion(h, cur.Items[i], _checkedItems, 0);
                }
                if (sug != 0)
                {
                    TechProto sp = LDB.techs.Select(sug);
                    bool usable = sp != null && !AutoResearchPolicy.TaskTechs.Contains(sug) && !AutoResearchPolicy.IsDarkFogTech(sp)
                                  && AutoResearchPolicy.IsOfficialTech(sug); // 非官方科技不做材料链下探
                    if (usable && !h.TechUnlocked(sug) && h.TechQueuedCount(sug) <= 0 && h.currentTech != sug)
                    {
                        path += "→mat:" + sug;
                        cur = sp;
                        continue;
                    }
                }
                // ③ 前置与材料全部就绪：官方蓝色可研究
                return cur;
            }
            return null;
        }

        // 复刻官方 UITechNode.CollectMappedMaterialTech + CollectMaterialTech：
        // 返回该物品链条上需要先解锁的科技ID（0=无需）
        private int MaterialSuggestion(GameHistoryData h, int itemId, HashSet<int> checkedItems, int depth)
        {
            if (depth > 16) return 0;
            if (!checkedItems.Add(itemId)) return 0; // 已检查过，去重

            // 特例映射优先（官方 CollectMappedMaterialTech）：任一映射科技已解锁→无需；否则取第一个（-1=无）
            int[] rules;
            if (MaterialUnlockRules.TryGetValue(itemId, out rules))
            {
                for (int i = 0; i < rules.Length; i++)
                    if (rules[i] > 0 && h.TechUnlocked(rules[i])) return 0;
                return rules[0] > 0 ? rules[0] : 0;
            }

            ItemProto item = LDB.items != null ? LDB.items.Select(itemId) : null;
            if (item == null) return 0;
            // 物品本身未解锁 → 官方取 item.preTech；为空则反查哪个科技的 UnlockRecipes 解锁了该物品主配方
            if (!h.ItemUnlocked(itemId))
            {
                TechProto p = item.preTech;
                if (p == null && item.maincraft != null)
                    p = FindRecipeUnlockTech(item.maincraft.ID);
                if (p == null) return 0;
                if (AutoResearchPolicy.IsDarkFogTech(p)) return 0;
                if (!AutoResearchPolicy.IsOfficialTech(p.ID)) return 0; // 非官方科技不做材料链建议
                return p.ID;
            }
            if (item.isRaw) return 0;
            if (item.maincraft == null || item.maincraft.Items == null) return 0;
            // 沿主配方材料递归（官方 CollectMaterialTechs）
            for (int i = 0; i < item.maincraft.Items.Length; i++)
            {
                int r = MaterialSuggestion(h, item.maincraft.Items[i], checkedItems, depth + 1);
                if (r != 0) return r;
            }
            return 0;
        }

        // 反查：哪个科技的 UnlockRecipes 含此配方（缓存）
        private Dictionary<int, int> _recipeUnlocker;
        private TechProto FindRecipeUnlockTech(int recipeId)
        {
            if (_recipeUnlocker == null)
            {
                _recipeUnlocker = new Dictionary<int, int>();
                if (LDB.techs != null && LDB.techs.dataArray != null)
                    foreach (TechProto t in LDB.techs.dataArray)
                    {
                        if (t == null || t.UnlockRecipes == null) continue;
                        if (!AutoResearchPolicy.IsOfficialTech(t.ID)) continue; // 仅官方科技参与配方反查
                        for (int j = 0; j < t.UnlockRecipes.Length; j++)
                            if (!_recipeUnlocker.ContainsKey(t.UnlockRecipes[j]))
                                _recipeUnlocker[t.UnlockRecipes[j]] = t.ID;
                    }
            }
            int tid;
            TechProto tp = _recipeUnlocker.TryGetValue(recipeId, out tid) ? LDB.techs.Select(tid) : null;
            return tp;
        }

        // 诊断：官方 CanEnqueueTech 拒绝的具体原因
        private string DescribeBlock(GameHistoryData h, TechProto t)
        {
            TechState s = h.TechState(t.ID);
            string r = "state: unlocked=" + s.unlocked + " lv" + s.curLevel + "/" + s.maxLevel +
                       " q" + h.TechQueuedCount(t.ID) + " queueFull=" + (h.techQueueLength >= h.MaxTechQueueCount());
            if (t.PreTechs != null)
                for (int i = 0; i < t.PreTechs.Length; i++)
                {
                    int pid = t.PreTechs[i];
                    TechState ps = h.TechState(pid);
                    r += " | pre" + pid + " unlocked=" + h.TechUnlocked(pid) + " lv" + ps.curLevel + "/" + ps.maxLevel +
                         " inQ=" + h.TechInQueue(pid) + " maxBranch=" + t.PreTechsMax;
                }
            return r;
        }

        private class PolicyComparer : IComparer<TechProto>
        {
            public int Compare(TechProto x, TechProto y)
            {
                int ex = AutoResearchPolicy.EarlyRank(x), ey = AutoResearchPolicy.EarlyRank(y);
                if (ex != ey) return ex - ey; // 开局生产科技优先（不需蓝糖）
                int tx = AutoResearchPolicy.Tier(x.Items), ty = AutoResearchPolicy.Tier(y.Items);
                if (tx != ty) return tx - ty; // 先排完低层（蓝→红→黄→紫→绿→白）
                int px = AutoResearchPolicy.TierPriorityRank(x.ID), py = AutoResearchPolicy.TierPriorityRank(y.ID);
                if (px != py) return px - py; // 层内用户指定优先（红:机甲核心2/蓝图3/X射线; 黄:钛合金/星际物流/引擎/舱扩容; 绿:光子采矿/集装分拣6/宇宙探索4）
                // 戴森球应力系统(1523,绿糖) 强制排在绿糖层最后
                if (tx == 5 && x.ID == 1523 && y.ID != 1523) return 1;
                if (tx == 5 && y.ID == 1523 && x.ID != 1523) return -1;
                // 层内按消耗矩阵种类数从少到多（需求糖低的先研究）
                int sx = AutoResearchPolicy.MatrixKindCount(x.Items), sy = AutoResearchPolicy.MatrixKindCount(y.Items);
                if (sx != sy) return sx - sy;
                int g = AutoResearchPolicy.GroupRank(x.ID) - AutoResearchPolicy.GroupRank(y.ID);
                if (g != 0) return g;
                int c = AutoResearchPolicy.Consumption(x).CompareTo(AutoResearchPolicy.Consumption(y)); // 同层矩阵消费量低→高
                if (c != 0) return c;
                int r = AutoResearchPolicy.UnlocksRecipes(y).CompareTo(AutoResearchPolicy.UnlocksRecipes(x)); // 解锁配方的优先
                if (r != 0) return r;
                int tr = AutoResearchPolicy.TierRank(x.ID, tx) - AutoResearchPolicy.TierRank(y.ID, ty);
                if (tr != 0) return tr;
                return x.ID - y.ID;
            }
        }
    }
}
