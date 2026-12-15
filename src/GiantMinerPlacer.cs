using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 大矿机全球自动摆放（自独立模组 DSPGiantMinerPlacer 1.0.0 合并，原 Alt+T 改为 Ctrl+Shift+T）。
    ///
    /// 快捷键：自动为当前星球全部固体矿脉规划并摆放大型采矿机（Advanced Mining Machine）；
    ///         再次按 = 取消剩余摆放（已摆好的保留）。
    /// 算法参照 UXAssist「快速铺设采矿机」：网格枚举候选位姿 → 确定性贪心求解 →
    ///         游戏原生 BuildTool_Click.CheckBuildConditions 权威验证后落地。
    /// 若检测到独立版 DSPGiantMinerPlacer 仍在运行（GUID DSPGiantMinerPlacer），本功能自动休眠。
    /// </summary>
    internal static class GiantMinerPlacerFeature
    {
        private const string StandaloneGuid = "DSPGiantMinerPlacer";

        private static bool _sleep;
        internal static bool Asleep { get { return _sleep; } }
        // 4.4.9 全局后置电网协调用：是否有摆放/电网 job 在跑。
        internal static bool IsRunning { get { return _job != null; } }

        internal static ConfigEntry<string> ToggleHotkey;

        /// <summary>摆放落地的大矿机「开采速度」默认值（%，100~300；≤100 时不改，保持原生 100%）。</summary>
        internal static ConfigEntry<int> PlacedMiningSpeed;

        /// <summary>全球摆放完成后，是否为每台大矿机自动配套一座卫星配电站（GMP 2.1.0 合并）。</summary>
        internal static ConfigEntry<bool> AutoPowerStation;

        /// <summary>配电站之间间距超原生连结距离时自动补中继，使全星球电网合成一张（默认开）。</summary>
        internal static ConfigEntry<bool> GridRelay;

        /// <summary>筛选窗口上次勾选的矿脉类型（逗号分隔 EVeinType 序号；空串=默认全选）。关闭窗口/确认摆放时保存。</summary>
        internal static ConfigEntry<string> VeinFilterSelection;

        // 快捷键（主键 + 修饰键，HotkeyHub「快捷键修改」页可改）
        private static KeyCode _main = KeyCode.T;
        private static KeyCode[] _mods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };

        private static GiantMinerPlacementJob _job;
        private static System.Diagnostics.Stopwatch _tipSw;  // 进度气泡刷新计时（5s）
        private static System.Diagnostics.Stopwatch _beatSw; // 4.2.72 心跳日志计时（2s，独立于气泡）
        private static bool _logOnce;

        // 最近一次摆放的配电统计（覆盖共享诊断用；Finish 时写入）
        internal static int LastStationPlaced, LastStationFailed, LastRelayPlaced, LastRelayFailed, LastStationSkippedCovered;

        /// <summary>绑定 cfg（由 BlueprintOffsetPlugin.Awake 调用，config = DSPBlueprintOffset.cfg）。</summary>
        internal static void Init(ConfigFile cfg)
        {
            try
            {
                _sleep = Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey(StandaloneGuid);
            }
            catch (Exception) { _sleep = false; }

            ToggleHotkey = cfg.Bind("大矿机全球摆放/GiantMinerPlacer", "全球自动摆放快捷键", "LeftControl + LeftShift + T",
                "在星球上按该快捷键：弹出「矿脉类型筛选」窗口，勾选类型并确认后开始自动摆放大型采矿机；窗口内「取消」可停止剩余摆放。" +
                "格式：键名用 KeyCode 枚举名、+ 分隔，例如 LeftControl + LeftShift + T。" +
                "若安装了独立版 DSPGiantMinerPlacer，本功能自动休眠。");
            // 2.25.19 曾改默认 Shift+Alt+T；用户要求回退 Ctrl+Shift+T——把已写入 cfg 的 Shift+Alt+T 迁回
            if (ToggleHotkey.Value == "LeftShift + LeftAlt + T")
            {
                ToggleHotkey.Value = "LeftControl + LeftShift + T";
                try { BuildFeatures.SaveQuiet(); } catch (Exception) { }
            }

            PlacedMiningSpeed = cfg.Bind("大矿机全球摆放/GiantMinerPlacer", "摆放后开采速度(%)", 300,
                "本模组摆放的大矿机建成后，物流站设置里的「开采速度」默认值（游戏滑条范围 100%~300%）。" +
                "仅影响模组摆放的矿机，手动摆放/蓝图粘贴的不动；设为 100 则保持游戏原生 100%。");

            AutoPowerStation = cfg.Bind("大矿机全球摆放/GiantMinerPlacer", "大矿机旁自动摆放卫星配电站", true,
                "全球摆放完成后，为每台已落地的大矿机在旁约 6 格自动再摆一座卫星配电站（36 方位环形探测，" +
                "原生验证通过即落地、缺料自动转虚影；全部点位失败则跳过该台，不影响已摆矿机）。");

            GridRelay = cfg.Bind("大矿机全球摆放/GiantMinerPlacer", "矿机间电网中继", true,
                "配电站落地后按最小生成树检查间距：超过原生连结距离的相邻段自动补中继配电站" +
                "（缺料自动转虚影），配电站建成时游戏自动互相连结，全星球电网合并成一张。" +
                "中继会额外消耗卫星配电站；需要电源自行接入该电网。依赖「大矿机旁自动摆放卫星配电站」。");

            VeinFilterSelection = cfg.Bind("大矿机全球摆放/GiantMinerPlacer", "筛选窗口勾选的矿脉类型", "",
                "筛选窗口上次勾选的矿脉类型（EVeinType 序号，逗号分隔），关闭窗口或确认摆放时自动保存，" +
                "下次打开窗口自动恢复该勾选组合（列表里没有的类型忽略）。留空 = 每次默认全选。");
            BlueprintOffsetPlugin.LogToolbox("[筛选持久化] 启动读取: \"" + (VeinFilterSelection != null ? VeinFilterSelection.Value : "（绑定失败）") + "\"");

            ParseHotkeys();

            if (_sleep)
            {
                BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 检测到独立版 DSPGiantMinerPlacer 已安装，工具箱内置功能自动休眠（二者留一即可）。");
            }
        }

        /// <summary>解析快捷键文本 → 主键/修饰键（解析失败回退默认，保证功能可用）。</summary>
        internal static void ParseHotkeys()
        {
            KeyCode main; KeyCode[] mods;
            if (ToggleHotkey != null && DSPMiaoToolbox.HotkeyHub.TryParse(ToggleHotkey.Value, out main, out mods))
            {
                _main = main; _mods = mods ?? new KeyCode[0];
            }
            else
            {
                _main = KeyCode.T; _mods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };
            }
        }

        /// <summary>UI「快捷键修改」用：读快捷键原文。</summary>
        internal static string GetHotkeyText()
        {
            try { return ToggleHotkey != null ? ToggleHotkey.Value : "LeftControl + LeftShift + T"; }
            catch { return "LeftControl + LeftShift + T"; }
        }

        /// <summary>UI「快捷键修改」用：写快捷键并立即生效、写盘。成功返回规范化文本。</summary>
        internal static string TrySetHotkey(KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, modifiers);
                if (ToggleHotkey == null) { return null; }
                if (!string.Equals(ToggleHotkey.Value, text, StringComparison.Ordinal))
                {
                    ToggleHotkey.Value = text;
                    ParseHotkeys();
                    BuildFeatures.SaveQuiet();
                }
                return text;
            }
            catch { return null; }
        }

        /// <summary>每帧轮询快捷键（由 BlueprintOffsetPlugin.Update 调用；休眠时直接返回）。</summary>
        internal static void Tick()
        {
            if (_sleep) { return; }
            if (!_logOnce)
            {
                _logOnce = true;
                BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 监听已启动（按 " + GetHotkeyText() + " 弹出矿脉类型筛选窗口；确认后开始摆放，窗口内取消可停止剩余摆放）");
            }
            try
            {
                // 快捷键（默认 Shift+Alt+T，可在快捷键修改页改）→ 弹出矿脉类型筛选窗口；
                // 摆放必须经窗口确认（勾选类型）才开始，不再支持快捷键直接全量摆放。
                // 3.3.2 起顺序无关：主键/修饰键不分先后，凑齐当帧触发一次
                bool hit = false;
                try { hit = DSPMiaoToolbox.HotkeyHub.ComboPressed(_main, _mods); }
                catch (Exception) { }
                if (hit) { ToggleFilterWindow(); }
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 轮询异常：" + ex.Message);
            }
        }

        /// <summary>
        /// 每帧推进摆放任务（由 BlueprintOffsetPlugin.LateUpdate 调用；分帧预算 12ms/帧）。
        /// 会话守卫：切星球/回主菜单/读档（localPlanet 变化或游戏未运行）时丢弃并中止任务。
        /// </summary>
        internal static void LateTick()
        {
            if (_sleep) { return; }
            GiantMinerPlacementJob job = _job;
            if (job == null) { return; }
            try
            {
                if (!GameMain.isRunning || GameMain.data == null || GameMain.localPlanet != job.Planet)
                {
                    BlueprintOffsetPlugin.LogToolbox($"[布局中止] 会话守卫触发：isRunning={GameMain.isRunning} data={(GameMain.data == null ? "null" : "ok")} localPlanet={(GameMain.localPlanet == null ? "null" : GameMain.localPlanet.id.ToString())} job.Planet={job.Planet.id}");
                    _job = null;
                    job.Abort();
                    return;
                }
                Stopwatch sw = Stopwatch.StartNew();
                bool done;
                do { done = job.Advance(); } while (!done && sw.Elapsed.TotalMilliseconds < 12.0);
                if (done)
                {
                    _job = null;
                    ShowTip(job.Result);
                    BlueprintOffsetPlugin.LogToolbox("布局结束: " + job.Result);
                }
                // 4.2.72：气泡（5s）与心跳（2s）原来共用一个 _tipSw、各自 Restart —— 心跳每约 2 秒
                // 就把 elapsed 清零，5 秒阈值永远达不到，进度气泡从首次之后成为死分支（长簇
                // 布局十几秒画面不动，玩家以为卡死）。拆成两个独立计时器。
                else if (_tipSw == null || (_tipSw.Elapsed.TotalMilliseconds > 5000 && job.WorksetCount > 0))
                {
                    // 进度气泡每 5 秒刷新（UIRealtimeTip 6 秒消失，长簇期间不再显得“没反应”）
                    if (_tipSw == null) _tipSw = Stopwatch.StartNew(); else _tipSw.Restart();
                    int c = Math.Min(job.ClusterIdx + 1, job.WorksetCount);
                    ShowTip("[GM] " + DSPBlueprintOffset.L10n.T(
                        "规划中 " + c + "/" + job.WorksetCount + " 簇，已摆 " + job.PlacedCount + " 台…",
                        "Planning " + c + "/" + job.WorksetCount + " clusters, " + job.PlacedCount + " placed…"));
                }
                if (_beatSw == null || _beatSw.Elapsed.TotalMilliseconds > 2000)
                {
                    // 心跳日志（每 2 秒）：用于区分“任务在慢速推进”与“冻结在某一步”
                    if (_beatSw == null) _beatSw = Stopwatch.StartNew(); else _beatSw.Restart();
                    BlueprintOffsetPlugin.LogToolbox($"[心跳] 阶段={job.PhaseName} 簇={job.ClusterIdx + 1}/{job.WorksetCount} 已摆={job.PlacedCount} 簇耗时={job.ClusterElapsedMs}ms");
                    // 摆放会话期间每 2 秒统一一次速度：覆盖“本轮虚影在本会话内建成”的默认 300%
                    NormalizeMiningSpeeds(job.Planet);
                }
            }
            catch (Exception ex)
            {
                _job = null;
                job.Abort();
                BlueprintOffsetPlugin.LogToolbox("布局任务异常: " + ex.Message);
                ShowTip(DSPBlueprintOffset.L10n.T("大矿机布局发生异常，详见 BepInEx 日志",
                    "Giant miner placement hit an error — see the BepInEx log"));
            }
        }

        /// <summary>启动一次摆放任务（只能经 Alt+T 筛选窗口确认后进入；typeFilter=null = 全部类型）。</summary>
        private static void StartJob(HashSet<int> typeFilter)
        {
            if (!GameMain.isRunning) { return; }
            if (DSPGame.IsMenuDemo) { return; }
            Player player = GameMain.mainPlayer;
            PlanetData planet = GameMain.localPlanet;
            if (player == null || planet == null || planet.factory == null) { return; }
            if (player.controller == null || player.controller.actionBuild == null) { return; }
            // 油井识别：勾选油井 → 启动「14k双出口抽油 小塔」蓝图逐井盖章（独立 job，与大矿机并行推进）；
            // 油井不能用大矿机开采，从大矿机筛选集合里剔除；只选油井时到此为止。
            bool wantOil = typeFilter == null || typeFilter.Contains((int)EVeinType.Oil);
            if (wantOil) OilBlueprintPlacerFeature.Start();
            if (typeFilter != null)
            {
                typeFilter.Remove((int)EVeinType.Oil);
                if (typeFilter.Count == 0) return;
            }
            if (planet.type == EPlanetType.Gas)
            {
                ShowTip(DSPBlueprintOffset.L10n.T("气态行星没有可开采的矿脉",
                    "Gas giants have no mineable veins"));
                return;
            }
            ItemProto item = GiantMinerResolver.Find();
            if (item == null)
            {
                ShowTip(DSPBlueprintOffset.L10n.T("未找到大型采矿机（可能尚未解锁相关科技）",
                    "No Advanced Mining Machine found (technology may not be unlocked yet)"));
                return;
            }
            ItemProto station = null;
            if (AutoPowerStation != null && AutoPowerStation.Value)
            {
                station = FindStation();
                if (station == null)
                    BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 未找到卫星配电站（isPowerNode 建筑），本轮跳过自动配电");
            }
            NormalizeMiningSpeeds(planet); // 每次启动摆放前统一本星球已建成矿机到配置速度（默认 300%）——无条件执行，另配按钮按需修正
            bool gridRelay = station != null && GridRelay != null && GridRelay.Value; // 电网中继依赖配电站先行落地
            _job = new GiantMinerPlacementJob(player, planet, item, station, typeFilter, gridRelay);
            // 4.4.9 全局后置电网：本 job 只摆矿机，摆完收尾；电网由 GlobalPowerGrid 在全部摆放结束后统一算最少配电站。
            _job.DeferGrid = true;
            GlobalPowerGrid.Request();
            ShowTip("[GM] " + DSPBlueprintOffset.L10n.T(
                        "正在规划「" + planet.displayName + "」的大型采矿机布局…",
                        "Planning giant miner layout for \"" + planet.displayName + "\"…") +
                    (typeFilter != null ? DSPBlueprintOffset.L10n.T("（已按矿脉类型筛选）", " (vein types filtered)") : ""));
            BlueprintOffsetPlugin.LogToolbox("开始摆放: planet=" + planet.name + "(" + planet.id + ") item=" + item.ID + " " + item.name +
                               (station != null ? " + 配套卫星配电站 " + station.ID : ""));
        }

        /// <summary>4.4.9 全局后置电网：不摆矿机，只对全星球既有矿机+油井用电设备做「最少配电站覆盖+中继成网」。
        /// 由 GlobalPowerGrid 在全部摆放结束后调用；复用 GiantMinerPlacementJob 的 GridOnly 模式。</summary>
        internal static void StartGridOnly()
        {
            var player = GameMain.mainPlayer;
            var planet = GameMain.localPlanet;
            if (player == null || planet == null || planet.factory == null) return;
            if (_job != null) return; // 已有任务在跑，不叠加
            ItemProto item = GiantMinerResolver.Find();
            if (item == null) return;
            ItemProto station = FindStation();
            if (station == null) { BlueprintOffsetPlugin.LogToolbox("[全局电网] 未找到卫星配电站，跳过"); return; }
            _job = new GiantMinerPlacementJob(player, planet, item, station, null, true, gridOnly: true);
            BlueprintOffsetPlugin.LogToolbox("[全局电网] 启动：全星球矿机+油井 → 最少配电站 + 中继成网");
        }

        /// <summary>
        /// 运行时发现卫星配电站：电力节点建筑（prefabDesc.isPowerNode）里「覆盖半径」最大者。
        /// 卫星配电站（Satellite Substation）覆盖半径远大于无线输电塔，不硬编码物品 ID。
        /// 每轮摆放扫一次物品表（保证刚解锁的科技本轮即可用）。
        /// 必须排除发电机（isPowerGen）：风力涡轮机(2203)在原版就是电力节点，而 CheatEnabler
        /// 「风力涡轮机供电覆盖全球」会把风电 desc 的 powerCoverRadius 改成 500m（IL 实证
        /// WindTurbinesPowerGlobalCoverage.Enable → Select(2203)→powerCoverRadius=500），
        /// 不排除就会选中风电、摆出风电而不是卫星配电站。卫星配电站是纯节点（isPowerGen=false），
        /// 排除发电机可同时防住同类改 desc 覆盖半径的作弊补丁（太阳能/核电等）。
        /// </summary>
        internal static ItemProto FindStation()
        {
            ItemProto best = null;
            float bestR = 0f;
            ItemProto[] items = LDB.items.dataArray;
            for (int i = 0; i < items.Length; i++)
            {
                var it = items[i];
                if (it == null || it.prefabDesc == null) continue;
                var d = it.prefabDesc;
                if (!d.isPowerNode || d.isPowerGen || d.powerCoverRadius <= bestR) continue;
                best = it;
                bestR = d.powerCoverRadius;
            }
            if (best != null)
                BlueprintOffsetPlugin.LogToolbox("卫星配电站 = item " + best.ID + " " + best.name + " (coverRadius=" + bestR + ")");
            return best;
        }

        internal static void ShowTip(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                UIRealtimeTip.Popup(text, false, 0);
                UIRealtimeTip tip = UnityEngine.Object.FindObjectOfType<UIRealtimeTip>();
                if (tip != null) GmpCompat.SetTipLife(tip, 6f); // lifeTime 为 private：0.10.34+ 需反射
            }
            catch (Exception) { }
        }

        /// <summary>
        /// 存量速度修正：把当前星球全部已建成大矿机（isVeinCollector 站 + minerPool）的「开采速度」
        /// 统一到配置值（ClampMiningSpeedPct）。覆盖历史版本摆放、登记丢失（读档前旧版无持久化）的矿机。
        /// 注意：本星球手动摆放的矿机也会被统一（本功能语义=「星球上矿机一律 300%」）；cfg 设 100 则跳过。
        /// </summary>
        internal static void NormalizeMiningSpeeds(PlanetData planet)
        {
            try
            {
                int pct = ClampMiningSpeedPct();
                if (pct <= 100) return; // 100 = 原生默认，无需修正
                if (planet == null || planet.factory == null) return;
                PlanetTransport transport = planet.factory.transport;
                FactorySystem fs = planet.factory.factorySystem;
                if (transport == null || fs == null || fs.minerPool == null) return;
                int fixedCount = 0;
                for (int i = 1; i < transport.stationCursor; i++)
                {
                    StationComponent st = transport.stationPool[i];
                    if (st == null || !st.isVeinCollector || st.id != i) continue;
                    int mid = st.minerId;
                    if (mid <= 0 || mid >= fs.minerCursor) continue;
                    MinerComponent m = fs.minerPool[mid]; // struct：整拷改写回
                    if (m.id != mid) continue;
                    int target = pct * 100;
                    if (m.speed == target) continue;
                    m.speed = target;
                    fs.minerPool[mid] = m;
                    fixedCount++;
                }
                if (fixedCount > 0)
                {
                    BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 存量速度修正: 本星球 " + fixedCount + " 台大矿机开采速度统一为 " + pct + "%");
                    ShowTip(DSPBlueprintOffset.L10n.T(
                        "已将本星球 " + fixedCount + " 台大矿机的开采速度统一为 " + pct + "%",
                        "Mining speed of " + fixedCount + " giant miner(s) on this planet set to " + pct + "%"));
                }
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 存量速度修正异常: " + ex.Message);
            }
        }

        // ---------------- Alt+T 矿脉类型筛选窗口（BlueprintOffsetPlugin.OnGUI 里调用） ----------------

        private const int FilterWindowId = 0x4255;      // IMGUI 窗口 id（0x4250-0x4254 已占用，避开）
        private static bool _filterOpen;                // 窗口开关
        private static bool _filterWinPlaced;           // 首次定位
        private static bool _filterGuiBroken;           // 绘制异常熔断
        private static Rect _filterWinRect;
        private static Vector2 _filterScroll;
        private static GUIStyle _wrapButtonStyle; // 按钮文本自动换行样式（OnGUI 内懒创建）
        private static readonly List<int> _filterVeinTypes = new List<int>();   // 当前星球固体矿脉类型（EVeinType int）
        private static readonly List<string> _filterNames = new List<string>(); // 类型显示名（LDB 本地化）
        private static readonly List<bool> _filterSel = new List<bool>();       // 勾选状态（默认全开）
        private static int _filterPlanetId;             // 扫描时所在星球（切星球重扫）
        private static bool _needsRescan;               // 上一次扫描尝试失败（工厂未加载/异常）→ 重扫守卫保持为真，逐帧重试
        private static bool _scanFailLogged;            // 扫描失败日志一次性节流（成功扫描后复位）

        /// <summary>快捷键：开/关筛选窗口（任何星球都能打开；首次打开扫描当前星球矿脉类型，默认全选）。</summary>
        internal static void ToggleFilterWindow()
        {
            if (_sleep) return;
            if (_filterOpen) { SaveVeinSelection(); _filterOpen = false; return; } // 关窗前保存勾选偏好
            if (!GameMain.isRunning || GameMain.data == null) return;
            if (GameMain.localPlanet != null) ScanVeinTypes(GameMain.localPlanet); // 失败（工厂未加载）保留旧状态，重扫守卫自动重试
            else { _filterVeinTypes.Clear(); _filterNames.Clear(); _filterSel.Clear(); _filterPlanetId = 0; _needsRescan = false; }
            // 类型列表为空（气态行星/无矿数据）也照常开窗，窗口内会提示；真正拦截放在「确认开始摆放」处
            _filterOpen = true;
        }

        /// <summary>保存当前勾选组合到 cfg（关闭窗口/确认摆放时调用）。全部勾选时写空串 = 下次默认全选。</summary>
        private static void SaveVeinSelection()
        {
            try
            {
                if (VeinFilterSelection == null) return;
                var sb = new System.Text.StringBuilder();
                bool all = true;
                for (int i = 0; i < _filterVeinTypes.Count && i < _filterSel.Count; i++)
                {
                    if (!_filterSel[i]) all = false;
                    else
                    {
                        if (sb.Length > 0) sb.Append(',');
                        sb.Append(_filterVeinTypes[i]);
                    }
                }
                string s = all ? string.Empty : sb.ToString();
                if (VeinFilterSelection.Value != s)
                {
                    VeinFilterSelection.Value = s;
                    try { BuildFeatures.SaveQuiet(); } catch (Exception) { }
                    BlueprintOffsetPlugin.LogToolbox("[筛选持久化] 已保存勾选: \"" + s + "\"（all=" + all + "）");
                }
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolbox("[筛选持久化] 保存异常: " + ex.Message);
            }
        }

        /// <summary>扫描完成后恢复已保存的勾选偏好：非空串按保存值勾选（列表中没有的类型忽略）；空串保持默认全开。</summary>
        private static void ApplySavedSelection()
        {
            try
            {
                if (VeinFilterSelection == null || string.IsNullOrEmpty(VeinFilterSelection.Value)) return;
                var saved = new HashSet<int>();
                foreach (var part in VeinFilterSelection.Value.Split(','))
                {
                    int v;
                    if (int.TryParse(part.Trim(), out v)) saved.Add(v);
                }
                int restored = 0;
                for (int i = 0; i < _filterVeinTypes.Count && i < _filterSel.Count; i++)
                {
                    _filterSel[i] = saved.Contains(_filterVeinTypes[i]);
                    if (_filterSel[i]) restored++;
                }
                BlueprintOffsetPlugin.LogToolbox("[筛选持久化] 恢复勾选: cfg=\"" + VeinFilterSelection.Value + "\" → 本星球命中 " +
                    restored + "/" + _filterVeinTypes.Count + " 类");
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolbox("[筛选持久化] 恢复异常: " + ex.Message);
            }
        }

        /// <summary>
        /// 扫描星球上的固体矿脉类型（排除油脉与已掩埋矿点；同类型聚合）。
        /// 先校验后提交：工厂未加载（离开星球再返回的异步重建期）或异常时直接返回 false，
        /// 不清列表、不更新 _filterPlanetId——重扫守卫保持为真，数据就绪后下一帧自动重试。
        /// </summary>
        private static bool ScanVeinTypes(PlanetData planet)
        {
            if (planet == null || planet.factory == null)
            {
                _needsRescan = true;
                if (!_scanFailLogged)
                {
                    _scanFailLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 星球工厂尚未加载，矿脉类型扫描稍后自动重试");
                }
                return false;
            }
            try
            {
                var vp = planet.factory.veinPool;
                float visibleMin = planet.realRadius - 40f;
                var seen = new HashSet<int>();
                var counts = new Dictionary<int, int>();
                int oilCount = 0;
                for (int id = 1; id < vp.Length; id++)
                {
                    var v = vp[id];
                    if (v.id != id) continue;
                    if (v.type == EVeinType.Oil) { if (v.amount > 0) oilCount++; continue; } // 油井单列（抽油蓝图入口）
                    if (v.pos.magnitude < visibleMin) continue; // 已掩埋不列
                    int t = (int)v.type;
                    if (!counts.ContainsKey(t)) counts[t] = 0;
                    counts[t]++;
                }
                _filterVeinTypes.Clear(); _filterNames.Clear(); _filterSel.Clear();
                foreach (var kv in counts)
                {
                    int t = kv.Key;
                    _filterVeinTypes.Add(t);
                    VeinProto vp2 = LDB.veins.Select(t);
                    string name = vp2 != null ? vp2.name : ((EVeinType)t).ToString();
                    _filterNames.Add(name + " ×" + kv.Value);
                    _filterSel.Add(true); // 先默认全开，扫描完成后按保存的偏好覆盖（ApplySavedSelection）
                    seen.Add(t);
                }
                if (oilCount > 0)
                {
                    // 油井识别：勾选后走「14k双出口抽油 小塔」蓝图逐井盖章（OilBlueprintPlacerFeature），非大矿机
                    _filterVeinTypes.Add((int)EVeinType.Oil);
                    _filterNames.Add(DSPBlueprintOffset.L10n.T("油井（抽油蓝图）×" + oilCount, "Oil wells (oil blueprint) ×" + oilCount));
                    _filterSel.Add(true);
                }
                ApplySavedSelection(); // 恢复用户上次勾选组合（cfg「筛选窗口勾选的矿脉类型」）
                _filterPlanetId = planet.id;   // 扫描成功才提交星球 id（先校验后提交，防重扫守卫被污染）
                _needsRescan = false;
                _scanFailLogged = false;
                return true;
            }
            catch (Exception ex)
            {
                _needsRescan = true;
                BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 矿脉类型扫描异常: " + ex.Message);
                return false;
            }
        }

        /// <summary>筛选窗口绘制（IMGUI；在 BlueprintOffsetPlugin.OnGUI 中调用）。</summary>
        internal static void OnGUIWindow()
        {
            if (!_filterOpen || _filterGuiBroken) return;
            if (UguiHost.UseUgui(UguiHost.FMinerFilter)) return; // UGUI 模式：IMGUI 彻底不画，同步在 UguiTickFilter
            try
            {
                if (!_filterWinPlaced)
                {
                    // 固定尺寸 320×506：滚动区 280 + 全选行 + 300% 按钮 + 电网中继开关 + 按钮行 + 状态行
                    _filterWinRect = new Rect(Screen.width * 0.5f - 160f, Screen.height * 0.5f - 253f, 320f, 506f);
                    _filterWinPlaced = true;
                }
                _filterWinRect = GUI.Window(FilterWindowId, _filterWinRect, DrawFilterWindow,
                    DSPBlueprintOffset.L10n.T("大矿机摆放 · 矿脉类型筛选 (Ctrl+Shift+T)", "Giant Miner Placement · Vein Type Filter (Ctrl+Shift+T)"));
            }
            catch (Exception ex)
            {
                _filterGuiBroken = true;
                _filterOpen = false;
                BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 筛选窗口绘制异常已停用: " + ex.Message);
            }
        }

        private static void DrawFilterWindow(int id)
        {
            // 切星球自动重扫（窗口开着切星球）；上一次扫描失败（工厂未加载/异常）时逐帧重试直到成功
            if (GameMain.localPlanet != null && (GameMain.localPlanet.id != _filterPlanetId || _needsRescan))
                ScanVeinTypes(GameMain.localPlanet);

            GUILayout.Label(DSPBlueprintOffset.L10n.T(
                "勾选要摆放的矿脉类型（默认全选）：", "Select vein types to place on (all on by default):"));

            _filterScroll = GUILayout.BeginScrollView(_filterScroll, GUILayout.Height(280f)); // 列表滚动区（窗口 440 高 − 标题/标签/按钮 ≈ 280）
            if (_filterVeinTypes.Count == 0)
            {
                // 双态空文案：工厂异步加载期（离开星球再返回）= 稍后自动刷新；真无矿 = 无法摆放
                bool loading = GameMain.localPlanet != null && (GameMain.localPlanet.factory == null || _needsRescan);
                GUILayout.Label(DSPBlueprintOffset.L10n.T(
                    loading ? "（星球数据加载中，矿脉列表稍后自动刷新…）" : "（当前星球没有可开采的固体矿脉——气态行星或无矿数据，无法在此摆放）",
                    loading ? "(Planet data still loading — the vein list will refresh automatically…)" : "(No minable solid veins on this planet — gas giant or no vein data; placement unavailable here)"));
            }
            for (int i = 0; i < _filterVeinTypes.Count; i++)
            {
                bool sel = GUILayout.Toggle(_filterSel[i], _filterNames[i]);
                if (sel != _filterSel[i]) { _filterSel[i] = sel; SaveVeinSelection(); } // 勾选即存：任何关窗路径都不丢偏好
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("全选", "All")))
            {
                for (int i = 0; i < _filterSel.Count; i++) _filterSel[i] = true;
                SaveVeinSelection();
            }
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("全不选", "None")))
            {
                for (int i = 0; i < _filterSel.Count; i++) _filterSel[i] = false;
                SaveVeinSelection();
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // 「自动配置 300%」按钮（非开关，两行文本）：矿机摆放完成后按一次，立即把当前星球大矿机开采速度统一到 300%。
            if (_wrapButtonStyle == null)
            {
                _wrapButtonStyle = new GUIStyle(GUI.skin.button) { wordWrap = true };
            }
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T(
                    "自动配置当前行星大型采矿机\n的开采速率300%",
                    "Auto-set mining speed of all giant\nminers on this planet to 300%"),
                _wrapButtonStyle, GUILayout.Height(44f)))
            {
                if (GameMain.localPlanet != null) NormalizeMiningSpeeds(GameMain.localPlanet);
            }

            GUILayout.Space(4f);

            // 「矿机间电网中继」开关：直读 cfg（默认开），点一下即改即存；启动摆放时按当时值生效
            bool gridRelayOld = GridRelay != null && GridRelay.Value;
            bool gridRelayNew = GUILayout.Toggle(gridRelayOld, DSPBlueprintOffset.L10n.T(
                "矿机间电网中继（自动补中继配电站）",
                "Grid relay (auto relay stations)"));
            if (gridRelayNew != gridRelayOld)
            {
                if (GridRelay != null) GridRelay.Value = gridRelayNew;
                try { BuildFeatures.SaveQuiet(); } catch (Exception) { }
            }

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("确认开始摆放", "Confirm & Start"), GUILayout.Height(28f)))
            {
                // 工厂未加载（离开星球再返回的异步重建期）禁止启动：StartJob 虽有静默守卫，这里要给可见提示
                if (GameMain.localPlanet == null || GameMain.localPlanet.factory == null)
                {
                    ShowTip(DSPBlueprintOffset.L10n.T("星球数据尚未加载完成，请稍候再试",
                        "Planet data still loading — please wait"));
                }
                else
                {
                    var chosen = new HashSet<int>();
                    for (int i = 0; i < _filterVeinTypes.Count; i++)
                        if (_filterSel[i]) chosen.Add(_filterVeinTypes[i]);
                    if (chosen.Count == 0)
                    {
                        ShowTip(DSPBlueprintOffset.L10n.T("至少选择一种矿脉类型", "Select at least one vein type"));
                    }
                    else
                    {
                        SaveVeinSelection(); // 确认摆放：保存勾选偏好
                        _filterOpen = false;
                        StartJob(chosen);
                    }
                }
            }
            if (GUILayout.Button(DSPBlueprintOffset.L10n.T("取消", "Cancel"), GUILayout.Height(28f)))
            {
                if (_job != null)
                {
                    _job.Cancel();
                    ShowTip(DSPBlueprintOffset.L10n.T("大矿机布局已取消（再按一次重新开始摆放）",
                        "Giant miner layout cancelled (press again to restart)"));
                }
                if (OilBlueprintPlacerFeature.IsRunning) OilBlueprintPlacerFeature.Cancel();
                SaveVeinSelection(); // 取消关窗：同样保存当前勾选
                _filterOpen = false;
            }
            GUILayout.EndHorizontal();

            string imStatus = _job != null
                ? DSPBlueprintOffset.L10n.T("大矿机摆放中：已摆 " + _job.PlacedCount + " 台（点「取消」停止）",
                                            "Giant miners: " + _job.PlacedCount + " placed (Cancel to stop)")
                : string.Empty;
            if (OilBlueprintPlacerFeature.IsRunning)
            {
                if (imStatus.Length > 0) imStatus += "  |  ";
                imStatus += OilBlueprintPlacerFeature.StatusText;
            }
            if (imStatus.Length > 0) GUILayout.Label(imStatus);
        }

        #region 筛选窗口 UGUI 渲染层（UI/Mode=UGUI 时启用；异常自动回退 IMGUI）

        // 架构见 docs\DSP-IMGUI-to-UGUI-经验.md：逻辑（ToggleFilterWindow/ScanVeinTypes/_filterSel）不动，
        // 只把 DrawFilterWindow 的 IMGUI 渲染换成 UGUI 物体 + 每帧同步。
        private static RectTransform _ugRoot;            // 窗口根（canvas 中心锚点；开=SetOn）
        private static RectTransform _ugListContent;     // 滚动列表 content（RectMask2D 裁剪）
        private static readonly List<Toggle> _ugToggles = new List<Toggle>(8);      // 每矿脉类型一个
        private static Text _ugStatusLabel;              // 底部进行中状态行
        private static Text _ugEmptyLabel;               // 空态提示文本（重建时销毁，防残留）
        private static float _ugStatusNextAt;            // 状态行 0.25s 节流（性能）：进行中每帧拼接两段
                                                         // 字符串 + L10n 查表，SetText 又会丢弃；节流不影响观感
        private static int _ugListKey = -1;              // 列表重建 key（planetId*1000+类型数）
        private static bool _ugBuilt;

        /// <summary>构建一次窗口层级（320×480，标题栏可拖动）。布局坐标沿用 IMGUI 习惯（y 向下）。</summary>
        private static void EnsureUguiFilter()
        {
            if (_ugBuilt) return;
            RectTransform canvas = UguiHost.EnsureCanvas();
            if (canvas == null) return;
            Font f = UguiHost.Font;
            Color bgCol = new Color(0.13f, 0.13f, 0.14f, 0.96f);
            Color btnCol = new Color(0.4f, 0.4f, 0.45f, 1f);   // 中性灰=主窗口同款中性按钮
            Sprite pill = UguiKit.SpriteFrom(UguiKit.GenRounded(32, 32, 8f, Color.white, Color.clear, 0f), new Vector4(8f, 8f, 8f, 8f));

            // 根：320×506，屏幕居中（锚点中心，anchoredPosition 0,0）
            _ugRoot = UguiKit.NewRect(canvas, "GMP_FilterWin", 0f, 0f, 320f, 506f);
            _ugRoot.anchorMin = new Vector2(0.5f, 0.5f);
            _ugRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _ugRoot.pivot = new Vector2(0.5f, 0.5f);
            UguiHost.ApplyWindowScale(_ugRoot);   // 全局界面缩放（UI/界面缩放，默认 0.9）
            UguiKit.NewImage(_ugRoot, "bg", 0f, 0f, 320f, 506f, pill, bgCol, Image.Type.Sliced, true);

            // 标题栏（拖动手柄）+ 标题文字
            RectTransform title = UguiKit.NewRect(_ugRoot, "title", 0f, 0f, 320f, 28f);
            Image titleBg = title.gameObject.AddComponent<Image>();
            titleBg.color = new Color(0f, 0f, 0f, 0f);
            titleBg.raycastTarget = true;                 // 拖动手柄必须可点
            UguiKit.MakeDraggable(title, _ugRoot);
            UguiKit.NewText(title, "t", 8f, 0f, 304f, 28f, 15, Color.white, TextAnchor.MiddleLeft, true, f)
                .text = DSPBlueprintOffset.L10n.T("大矿机摆放 · 矿脉类型筛选 (Ctrl+Shift+T)", "Giant Miner Placement · Vein Type Filter (Ctrl+Shift+T)");

            // 说明标签
            UguiKit.NewText(_ugRoot, "hint", 8f, 32f, 304f, 22f, 14, new Color(0.9f, 0.9f, 0.9f), TextAnchor.MiddleLeft, false, f)
                .text = DSPBlueprintOffset.L10n.T("勾选要摆放的矿脉类型（默认全选）：", "Select vein types to place on (all on by default):");

            // 滚动列表（280 高，RectMask2D 裁剪）
            RectTransform viewport = UguiKit.NewRect(_ugRoot, "viewport", 8f, 56f, 304f, 280f);
            viewport.gameObject.AddComponent<RectMask2D>();
            Image vpBg = viewport.gameObject.AddComponent<Image>();
            vpBg.color = new Color(0f, 0f, 0f, 0.25f);
            vpBg.raycastTarget = false;
            _ugListContent = UguiKit.NewRect(viewport, "content", 0f, 0f, 304f, 280f);
            _ugListContent.anchorMin = new Vector2(0f, 1f);
            _ugListContent.anchorMax = new Vector2(1f, 1f);
            _ugListContent.pivot = new Vector2(0f, 1f);

            // 全选 / 全不选
            UguiKit.NewPill(_ugRoot, "allBtn", 8f, 344f, 148f, 26f,
                DSPBlueprintOffset.L10n.T("全选", "All"), 13, pill, btnCol, f, () =>
                { for (int i = 0; i < _filterSel.Count; i++) _filterSel[i] = true; SyncUguiToggleMarks(); SaveVeinSelection(); });
            UguiKit.NewPill(_ugRoot, "noneBtn", 164f, 344f, 148f, 26f,
                DSPBlueprintOffset.L10n.T("全不选", "None"), 13, pill, btnCol, f, () =>
                { for (int i = 0; i < _filterSel.Count; i++) _filterSel[i] = false; SyncUguiToggleMarks(); SaveVeinSelection(); });

            // 「自动配置 300%」按钮（两行文本，同 IMGUI 版 44 高）
            UguiKit.NewPill(_ugRoot, "speedBtn", 8f, 380f, 304f, 26f,
                DSPBlueprintOffset.L10n.T("自动配置开采速率 300%", "Auto-set mining speed to 300%"), 13, pill, btnCol, f, () =>
                { if (GameMain.localPlanet != null) NormalizeMiningSpeeds(GameMain.localPlanet); });   // 单行紧凑（主窗口规格）

            // 「矿机间电网中继」开关（cfg 读写，默认开；启动摆放时读取，IMGUI 侧同款语义）
            UguiKit.NewToggle(_ugRoot, "gridTg", 8f, 410f, 18f,
                DSPBlueprintOffset.L10n.T("矿机间电网中继（自动补中继配电站）", "Grid relay (auto relay stations)"),
                270, 14, Color.white, f, GridRelay != null && GridRelay.Value, v =>
                {
                    if (GridRelay != null) GridRelay.Value = v;
                    try { BuildFeatures.SaveQuiet(); } catch (Exception) { }
                });

            // 确认 / 取消
            UguiKit.NewPill(_ugRoot, "okBtn", 8f, 436f, 148f, 26f,
                DSPBlueprintOffset.L10n.T("确认开始摆放", "Confirm & Start"), 13, pill, BlueprintOffsetPlugin.ApplyGreen, f, OnUguiConfirm);   // 主操作=绿（主窗口规格）
            UguiKit.NewPill(_ugRoot, "cancelBtn", 164f, 436f, 148f, 26f,
                DSPBlueprintOffset.L10n.T("取消", "Cancel"), 13, pill, new Color(0.75f, 0.34f, 0.34f, 1f), f, OnUguiCancel); // 取消钮：红（主窗口规格）

            // 底部状态行（进行中提示）
            _ugStatusLabel = UguiKit.NewText(_ugRoot, "status", 8f, 466f, 304f, 18f, 13, new Color(1f, 0.85f, 0.4f), TextAnchor.MiddleLeft, false, f);

            _ugBuilt = true;
        }

        /// <summary>矿脉类型列表重建（key 变化才重建，文档第 9 节）。key 含 needsRescan 位：加载态文案与扫描结果文案 key 不同，避免残留。</summary>
        private static void RebuildUguiList()
        {
            int key = _filterPlanetId * 10000 + _filterVeinTypes.Count * 2 + (_needsRescan ? 1 : 0);
            if (key == _ugListKey && _ugToggles.Count == _filterVeinTypes.Count) return;
            _ugListKey = key;
            for (int i = 0; i < _ugToggles.Count; i++)
            {
                if (_ugToggles[i] != null) UnityEngine.Object.Destroy(_ugToggles[i].gameObject);
            }
            _ugToggles.Clear();
            if (_ugEmptyLabel != null) { UnityEngine.Object.Destroy(_ugEmptyLabel.gameObject); _ugEmptyLabel = null; } // 上一次空态提示残留清理
            Font f = UguiHost.Font;
            if (_filterVeinTypes.Count == 0)
            {
                bool loading = GameMain.localPlanet != null && (GameMain.localPlanet.factory == null || _needsRescan);
                Text empty = UguiKit.NewText(_ugListContent, "empty", 8f, 8f, 288f, 40f, 13, new Color(0.8f, 0.8f, 0.8f), TextAnchor.MiddleLeft, false, f, true);
                _ugEmptyLabel = empty;
                empty.text = DSPBlueprintOffset.L10n.T(
                    loading ? "（星球数据加载中，矿脉列表稍后自动刷新…）" : "（当前星球没有可开采的固体矿脉——气态行星或无矿数据，无法在此摆放）",
                    loading ? "(Planet data still loading — the vein list will refresh automatically…)" : "(No minable solid veins on this planet — gas giant or no vein data; placement unavailable here)");
                return;
            }
            for (int i = 0; i < _filterVeinTypes.Count; i++)
            {
                int idx = i; // 闭包捕获
                Toggle tg = UguiKit.NewToggle(_ugListContent, "vt" + i, 4f, 6f + i * 24f, 18f,
                    _filterNames[i], 260, 14, Color.white, f, _filterSel[i], v =>
                    {
                        if (idx < _filterSel.Count)
                        {
                            _filterSel[idx] = v;
                            SaveVeinSelection(); // 勾选即存（IMGUI 侧同款）
                        }
                    });
                _ugToggles.Add(tg);
            }
        }

        /// <summary>全选/全不选后同步所有勾选标记与底色（isOn 赋值触发 onValueChanged → 框色/√ 同步；值相同则本来就是对的）。</summary>
        private static void SyncUguiToggleMarks()
        {
            for (int i = 0; i < _ugToggles.Count && i < _filterSel.Count; i++)
            {
                if (_ugToggles[i] != null && _ugToggles[i].isOn != _filterSel[i]) _ugToggles[i].isOn = _filterSel[i];
            }
        }

        private static void OnUguiConfirm()
        {
            // 工厂未加载（离开星球再返回的异步重建期）禁止启动：给可见提示，不关窗
            if (GameMain.localPlanet == null || GameMain.localPlanet.factory == null)
            {
                ShowTip(DSPBlueprintOffset.L10n.T("星球数据尚未加载完成，请稍候再试",
                    "Planet data still loading — please wait"));
                return;
            }
            var chosen = new HashSet<int>();
            for (int i = 0; i < _filterVeinTypes.Count; i++)
                if (_filterSel[i]) chosen.Add(_filterVeinTypes[i]);
            if (chosen.Count == 0)
            {
                ShowTip(DSPBlueprintOffset.L10n.T("至少选择一种矿脉类型", "Select at least one vein type"));
                return;
            }
            SaveVeinSelection(); // 确认摆放：保存勾选偏好
            _filterOpen = false;
            StartJob(chosen);
        }

        private static void OnUguiCancel()
        {
            if (_job != null)
            {
                _job.Cancel();
                ShowTip(DSPBlueprintOffset.L10n.T("大矿机布局已取消", "Giant miner layout cancelled"));
            }
            if (OilBlueprintPlacerFeature.IsRunning) OilBlueprintPlacerFeature.Cancel();
            SaveVeinSelection(); // 取消关窗：同样保存当前勾选
            _filterOpen = false;
        }

        /// <summary>UGUI 每帧同步（BlueprintOffsetPlugin.Update → UguiHost.Tick 之后调用）。</summary>
        internal static void UguiTickFilter()
        {
            try
            {
                if (!UguiHost.UseUgui(UguiHost.FMinerFilter) || !_filterOpen)
                {
                    UguiKit.SetOn(_ugRoot, false);
                    return;
                }
                if (UguiHost.EnsureCanvas() == null) return;
                EnsureUguiFilter();
                if (_ugRoot == null) return;

                // 切星球自动重扫（与 IMGUI 版 DrawFilterWindow 开头一致）；扫描失败时逐帧重试直到成功
                if (GameMain.localPlanet != null && (GameMain.localPlanet.id != _filterPlanetId || _needsRescan))
                    ScanVeinTypes(GameMain.localPlanet);

                UguiKit.SetOn(_ugRoot, true);
                RebuildUguiList();
                // 状态行 0.25s 节流：字符串只在到期帧构建（_job == null 时 string.Empty 零分配）
                float nowSt = UnityEngine.Time.unscaledTime;
                if (nowSt >= _ugStatusNextAt)
                {
                    _ugStatusNextAt = nowSt + 0.25f;
                    string status = _job != null
                        ? DSPBlueprintOffset.L10n.T("大矿机摆放中：已摆 " + _job.PlacedCount + " 台（点「取消」停止）",
                                                    "Giant miners: " + _job.PlacedCount + " placed (Cancel to stop)")
                        : string.Empty;
                    if (OilBlueprintPlacerFeature.IsRunning)
                    {
                        if (status.Length > 0) status += "  |  ";
                        status += OilBlueprintPlacerFeature.StatusText;
                    }
                    UguiKit.SetText(_ugStatusLabel, status);
                }
            }
            catch (Exception ex)
            {
                UguiHost.FallBack(UguiHost.FMinerFilter, "大矿机筛选窗口", ex);
                if (_ugRoot != null) { UnityEngine.Object.Destroy(_ugRoot.gameObject); _ugRoot = null; }
                _ugBuilt = false;
                _ugToggles.Clear();
                _ugListKey = -1;
            }
        }

        #endregion

        internal static int ClampMiningSpeedPct()        {
            int pct = PlacedMiningSpeed != null ? PlacedMiningSpeed.Value : 300;
            if (pct < 100) pct = 100;
            if (pct > 300) pct = 300;
            return pct;
        }

        /// <summary>UI 开关：卫星配电站自动摆放是否启用（cfg 缺失视为开启）。</summary>
        internal static bool GetAutoPowerStation()
        {
            try { return AutoPowerStation == null || AutoPowerStation.Value; } catch { return true; }
        }

        /// <summary>UI 开关：写卫星配电站自动摆放状态并落盘。</summary>
        internal static void SetAutoPowerStation(bool value)
        {
            try
            {
                if (AutoPowerStation != null)
                {
                    AutoPowerStation.Value = value;
                    BuildFeatures.SaveQuiet();
                }
            }
            catch (Exception ex) { BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 写卫星配电站开关失败: " + ex.Message); }
        }
    }

    /// <summary>
    /// 运行时发现大型采矿机：遍历物品表，取唯一同时满足
    /// veinMiner（矿脉矿机）+ isVeinCollector（大矿机专属标记）+ minerType==Vein 的物品。
    /// 不硬编码物品 ID，游戏版本更新也不受影响。
    /// </summary>
    internal static class GiantMinerResolver
    {
        private static ItemProto _cached;

        internal static ItemProto Find()
        {
            if (_cached != null) return _cached;
            ItemProto[] items = LDB.items.dataArray;
            for (int i = 0; i < items.Length; i++)
            {
                ItemProto p = items[i];
                if (p == null || p.prefabDesc == null) continue;
                PrefabDesc d = p.prefabDesc;
                if (d.veinMiner && d.isVeinCollector && d.minerType == EMinerType.Vein)
                {
                    _cached = p;
                    BlueprintOffsetPlugin.LogToolbox("大型采矿机 = item " + p.ID + " " + p.name + " (modelIndex=" + d.modelIndex + ")");
                    return p;
                }
            }
            return null;
        }
    }
}
