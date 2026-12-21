using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 自动圈养黑雾（原独立模组 AutoFogPen 1.1.6 合并进工具箱）。
    ///
    /// 快捷键（默认 LeftControl + LeftShift + Y，即 Ctrl+Shift+Y；独立版原为 Ctrl+Shift+K）
    /// 以机甲当前站位为锚点一键摆放黑雾圈养阵（4.1.1 起布局固化自用户蓝图「混带白糖3000草稿」，
    /// 4.1.2 起刚性盖章：无视网格吸附与占用校验，任意纬度逐点恒等于蓝图）：
    ///   ① 全息信标塔(2401) ×1 @机甲脚下（精确坐标，不吸附）——建成后自动配置数字标记：
    ///      可见性=本地星系、信息常显=常显标题、黑雾投放信标=开启（吸引黑雾攻击）、投影高 12.5m/半径 1.5m。
    ///   ② 电力感应塔(2201) ×25：环上馈电 20 根（相邻激光塔中点）+ 信标正南馈电链 5 根（信标供电到南环）。
    ///   ③ 高频激光塔(3002) ×40 台按蓝图原样分布在 46.5 格环上（含各自朝向 yaw，径向朝内）。
    /// 摆放 = 纯切平面刚性盖章（4.1.4，忽略行星坐标）：把蓝图当刚性平面图案钉在机甲脚下，
    /// 切向偏移 (x,y)=(dx,dy)·cellM 米按 t=R·tan(D/R) 弧长保距放大后径向投影回球面
    /// —— 完全不经过经纬度/网格。用户多轮实测结论：任何经纬度映射在极区都变形
    /// （平滑 1/cos 与平台格数不符；游戏 segmentTable 阶梯格距把环东西向拉成蛋形）。
    /// 任意纬度布局与蓝图逐点几何相同：46.5 格环 = 58.5m 标准正圆，与坐标零关联。
    /// 全部建筑经 BuildFinally 直建（绕过 CanBuild/网格校验）；查重阈值 0.35m 仅防同点重复触发。
    /// 放置规则与原版一致：有料实建（扣 1 个建筑），缺料自动留白色虚影（itemRequired>0 等待补货）；
    /// 白色虚影着色必须在 AddPrebuildModel 之前定 itemRequired（IL 实证）。
    /// 实体 id 不用 cursorBefore 推算（AddEntityData 优先走回收池），按点位+proto 精确回查。
    /// 防连发：组合键凑齐当帧只触发一次，任一键松开后重新凑齐才再次触发（HotkeyHub.ComboPressed 边沿语义）。
    /// 错误熔断：连续 5 次失败自动停用本次会话，避免刷屏。
    ///
    /// 若检测到独立版 AutoFogPen（GUID miaomiaodouyin.AutoFogPen）仍在运行，本功能自动休眠。
    /// 注：独立版 cfg 的「激光塔间距/激光塔上限/免材料」三项在 1.1.6 代码中已不再参与任何逻辑，合并版不再保留。
    /// </summary>
    internal static class AutoFogPenFeature
    {
        private const string Section = "自动圈养黑雾/AutoFogPen";
        private const string GuidStandalone = "miaomiaodouyin.AutoFogPen";
        internal const string DefHotkey = "LeftControl + LeftShift + Y";

        internal static ConfigEntry<bool> Enable;         // 总开关（关闭后不响应快捷键）
        internal static ConfigEntry<bool> CfgBeacon;      // 信标塔
        internal static ConfigEntry<bool> CfgPylon;       // 感应塔（含供电网）
        internal static ConfigEntry<bool> CfgLasers;      // 激光塔环

        internal static ConfigEntry<string> Hotkey;       // 圈养快捷键（字符串，UI 可改）
        internal static ConfigEntry<int> CfgCollectMode;  // 收集模式（弹窗最后执行的一次）：0=无收集 1=配送器全物品 2=小塔全物品 3=小塔只收黑雾6材料

        internal static KeyCode fpMain = KeyCode.Y;
        internal static KeyCode[] fpMods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };

        private static bool _on;                   // 运行时开关（与 cfg 同步）
        private static bool _sleep;                // 检测到独立版时休眠
        private static bool _sleepLogged;
        private static bool _disabled;             // 错误熔断：连续失败 5 次后本次会话停用
        private static int _consecutiveErrors;

        /// <summary>独立版在运行时为 true（本功能自动休眠）。</summary>
        internal static bool Asleep
        {
            get { return _sleep; }
        }

        /// <summary>由 BlueprintOffsetPlugin.Awake 调用（cfg 节「自动圈养黑雾/AutoFogPen」）。</summary>
        internal static void Init(ConfigFile cfg)
        {
            try
            {
                _sleep = BepInEx.Bootstrap.Chainloader.PluginInfos != null &&
                         BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(GuidStandalone);
            }
            catch { _sleep = false; }

            Enable = cfg.Bind(Section, "总开关", true,
                "自动圈养黑雾总开关。关闭后不响应快捷键，也不显示在快捷键页的开关行（可在工具箱开关页重新打开）。");
            CfgBeacon = cfg.Bind(Section, "信标塔/SignalTower", true,
                "生成全息信标塔（圆心，建成后自动配置黑雾投放标记）/Build the signal tower at the center");
            CfgPylon = cfg.Bind(Section, "感应塔/PowerPylon", true,
                "生成电力感应塔供电网（蓝图布局：环上馈电 20 根 + 信标正南馈电链 5 根）/Build the power pylon network (blueprint layout: 20 ring + 5 south feeder pylons)");
            CfgLasers = cfg.Bind(Section, "激光塔/LaserTurrets", true,
                "生成高频激光塔环（蓝图布局 40 台，46.5 格环）/Build the laser turret ring (blueprint layout, 40 turrets on a 46.5-cell ring)");
            Hotkey = cfg.Bind(Section, "圈养快捷键", DefHotkey,
                "一键摆放黑雾圈养阵。格式：键名用 KeyCode 枚举名、+ 分隔、顺序随意，例如 LeftControl + LeftShift + Y。");
            CfgCollectMode = cfg.Bind(Section, "收集模式/CollectMode", 0,
                "记录弹窗最后执行的收集模式：0=无收集 1=配送器全物品收集 2=小塔全物品收集 3=小塔只收集黑雾6材料/Last chosen collection mode: 0=none 1=distributor-all 2=tower-all 3=tower-fog-materials-only");

            _on = Enable != null && Enable.Value;
            if (Enable != null) { Enable.SettingChanged += OnEnableChanged; }
            ParseHotkeys();

            if (!_sleep)
            {
                BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 已合并加载（原独立模组 AutoFogPen 1.1.6，4.1.1 起为蓝图固化布局）：按 " +
                    GetHotkeyText() + " 在机甲脚下一键摆放圈养阵（用户蓝图内嵌：全息信标塔×1 + 感应塔×25 + 高频激光塔×40 @ 46.5 格环，" +
                    "任意纬度格位恒定，有料实建、缺料留白色虚影，信标自动配置黑雾投放标记）。");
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
                fpMain = main; fpMods = mods ?? new KeyCode[0];
            }
            else
            {
                fpMain = KeyCode.Y; fpMods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };
            }
        }

        /// <summary>UI「快捷键修改」用：读快捷键原文。</summary>
        internal static string GetHotkeyText()
        {
            try { return Hotkey != null ? Hotkey.Value : DefHotkey; }
            catch { return DefHotkey; }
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
            // 4.2.72：休眠态必须对外显示“关”。之前 _sleep 时仍返回 _on（cfg 里 Enable 可能是 true），
            // 开关行长期显示“已开启”而 Tick 第一行就 return —— 半开半关，用户点了毫无响应也无解释。
            if (_sleep) { return false; }
            return _on;
        }

        internal static void SetEnable(bool v)
        {
            if (_sleep && v)
            {
                // 独立版接管期间不允许把工具箱的开关写成“开”（否则卸载独立版后会莫名自行启用）
                Notify(L10n.T("检测到独立版 AutoFogPen，内置自动农场已休眠（关闭其一即可）",
                              "Standalone AutoFogPen detected; built-in farm stays asleep"));
                return;
            }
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
            if (v) { _consecutiveErrors = 0; _disabled = false; }   // 重新开启时解除熔断
        }

        /// <summary>每帧：组合键触发圈养阵建造（由 BlueprintOffsetPlugin.Update 调用）。</summary>
        internal static void Tick()
        {
            if (_sleep)
            {
                if (!_sleepLogged)
                {
                    _sleepLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 检测到独立版 AutoFogPen 已安装，工具箱内置功能自动休眠（二者留一即可）。");
                }
                return;
            }
            if (_disabled || !_on) { return; }

            // 4.2.57 转正期后台修复：虚影补货转正期间每 300 帧（约 5s）一轮，对端转正后
            // 回填爪侧物化（官方 SetInserter*Target）。虚影清空且连续两轮零修复自动解除；
            // 玩家离开该星球也解除（切回并重摆会重新武装）。纯 for 循环零分配，非热路径。
            if (AutoFogPenRanchBuilder._repairFactoryPlanetId != 0 && UnityEngine.Time.frameCount - AutoFogPenRanchBuilder._repairFrameGate >= 300)
            {
                AutoFogPenRanchBuilder._repairFrameGate = UnityEngine.Time.frameCount;
                try
                {
                    PlanetData pd = GameMain.localPlanet;
                    if (pd == null || pd.id != AutoFogPenRanchBuilder._repairFactoryPlanetId || pd.factory == null)
                    {
                        AutoFogPenRanchBuilder._repairFactoryPlanetId = 0;
                    }
                    else
                    {
                        int fixedNow = AutoFogPenRanchBuilder.RepairGhostClaws(pd.factory);
                        if (fixedNow > 0)
                        {
                            AutoFogPenRanchBuilder._repairRoundsNoFix = 0;
                            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 转正期爪修复（后台 5s 轮）：" + fixedNow + " 处。");
                        }
                        else
                        {
                            AutoFogPenRanchBuilder._repairRoundsNoFix++;
                            bool ghostsLeft = pd.factory.prebuildCursor > 1;
                            if (!ghostsLeft && AutoFogPenRanchBuilder._repairRoundsNoFix >= 2) AutoFogPenRanchBuilder._repairFactoryPlanetId = 0;
                        }
                    }
                }
                catch
                {
                    AutoFogPenRanchBuilder._repairFactoryPlanetId = 0;
                }
            }

            // 4.2.60 储物链修复轮：玩家把储物箱摆上战场分析基站（3009）而链未建立时
            // （虚影转正时序问题），每 300 帧补一次（WriteObjectConn+SetStorageNext 官方口径）。
            // 4.2.63：同轮加跑配送器↔箱绑定补跑（ConnectToDispenser 官方口径）。
            // 4.2.68 性能收敛：动态档位（300 快档 / 1800 节能档）。
            // 4.2.70 用户验收通过：收敛（6 轮零修复）且无虚影 → 修复轮彻底关闭（int.MaxValue，
            // 零常驻扫描零心跳）；场景签名变化（新建/拆除/虚影补货）自动重开 5s 快档再收敛。
            // 签名检测移到帧门之外，保证"已关闭"状态下场景变化仍能触发重开。
            try
            {
                PlanetData pdSt = GameMain.localPlanet;
                if (pdSt != null && pdSt.factory != null)
                {
                    PlanetFactory pfSt = pdSt.factory;
                    // 4.2.72：先把门状态绑到「当前星球」上——换星球/读档一律复位，
                    // 否则新星球会继承上一颗星球的门时间戳与 int.MaxValue 关闭态（功能静默不跑）。
                    AutoFogPenRanchBuilder.ResetRepairGatesForPlanet(pdSt.id);

                    int sigNow = pfSt.entityCursor * 1000003 + pfSt.prebuildCursor;
                    if (sigNow != AutoFogPenRanchBuilder._storageSigLast)
                    {
                        bool wasClosed = AutoFogPenRanchBuilder._storageGateInterval == int.MaxValue;
                        AutoFogPenRanchBuilder._storageSigLast = sigNow;
                        AutoFogPenRanchBuilder._storageRoundsIdle = 0;
                        if (AutoFogPenRanchBuilder._storageGateInterval > 300)
                        {
                            AutoFogPenRanchBuilder._storageGateInterval = 300;
                            BlueprintOffsetPlugin.LogToolbox(wasClosed
                                ? "[自动圈养黑雾] 场景变化，后台修复轮自动重开（5s 快档）。"
                                : "[自动圈养黑雾] 场景变化，修复轮回到 5s 快档。");
                        }
                    }
                    if (UnityEngine.Time.frameCount - AutoFogPenRanchBuilder._storageFrameGate >= AutoFogPenRanchBuilder._storageGateInterval)
                    {
                        AutoFogPenRanchBuilder._storageFrameGate = UnityEngine.Time.frameCount;
                        int linked = AutoFogPenRanchBuilder.RepairStorageChains(pfSt);
                        if (linked > 0)
                            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 基站→储物箱链修复（后台轮）：" + linked + " 处。");
                        int rebound = AutoFogPenRanchBuilder.RepairDispenserBindings(pfSt); // 4.2.68：明细日志在方法内打（分支埋点）
                        // 4.2.70 收敛关闭：连续 6 轮零修复且虚影已清零 → 彻底关闭后台修复轮
                        // （int.MaxValue，帧门永不再过，零常驻扫描）；仍有虚影（建造未完）只降到 30s 节能档。
                        if (linked == 0 && rebound == 0)
                        {
                            AutoFogPenRanchBuilder._storageRoundsIdle++;
                            if (AutoFogPenRanchBuilder._storageRoundsIdle == 6)
                            {
                                if (pfSt.prebuildCursor <= 1 && AutoFogPenRanchBuilder._storageGateInterval != int.MaxValue)
                                {
                                    AutoFogPenRanchBuilder._storageGateInterval = int.MaxValue;
                                    BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 链路已稳定且无虚影，后台修复轮已关闭（场景变化会自动重开）。");
                                }
                                else if (AutoFogPenRanchBuilder._storageGateInterval < 1800)
                                {
                                    AutoFogPenRanchBuilder._storageGateInterval = 1800;
                                    BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 链路已稳定，修复轮降为 30s 节能档。");
                                }
                            }
                        }
                        else
                        {
                            AutoFogPenRanchBuilder._storageRoundsIdle = 0;
                        }
                        // 4.2.66 心跳：修复轮活跃期间每 ~30s 打一行状态；已关闭（int.MaxValue）后不再打。
                        if (AutoFogPenRanchBuilder._storageGateInterval != int.MaxValue
                            && UnityEngine.Time.frameCount - AutoFogPenRanchBuilder._dispHbFrame >= 1800)
                        {
                            AutoFogPenRanchBuilder._dispHbFrame = UnityEngine.Time.frameCount;
                            AutoFogPenRanchBuilder.DumpDispenserStatus(pfSt);
                        }
                    }
                }
            }
            catch (Exception exSt)
            {
                // 4.2.72：这轮曾用空 catch 吞掉——异常时帧门已写、整轮静默丢失且不留痕迹，
                // 玩家侧表现为“后台修复轮假装收敛”。现在计数 + 限频 Error 日志，超限停轮（场景变化会重开）。
                if (AutoFogPenRanchBuilder._storageRecoveries < 3)
                {
                    AutoFogPenRanchBuilder._storageRecoveries++;
                    BlueprintOffsetPlugin.LogToolboxError("[自动圈养黑雾] 后台修复轮异常（" + AutoFogPenRanchBuilder._storageRecoveries + "/3）：" + exSt.GetType().Name + " " + exSt.Message);
                    AutoFogPenRanchBuilder._storageSigLast = -1;      // 下一帧重新采签名，别让坏状态把门卡死
                    AutoFogPenRanchBuilder._storageFrameGate = UnityEngine.Time.frameCount;
                }
                else if (AutoFogPenRanchBuilder._storageGateInterval != int.MaxValue)
                {
                    AutoFogPenRanchBuilder._storageGateInterval = int.MaxValue;
                    BlueprintOffsetPlugin.LogToolboxError("[自动圈养黑雾] 后台修复轮连续异常 3 次，已停轮（新建/拆除会让场景签名变化并自动重开）。");
                }
            }

            try
            {
                // 正在文本框打字时不响应；组合键凑齐当帧只触发一次（整体松开重臂，防按住连发）
                if (VFInput.inputing) { return; }
                if (!DSPMiaoToolbox.HotkeyHub.ComboPressed(fpMain, fpMods)) { return; }

                // 4.2.53：快捷键改为打开主窗口「自动农场」页签（独立小窗已废弃）
                OpenFarmPage();
            }
            catch (Exception ex)
            {
                _consecutiveErrors++;
                // 4.2.72：自动停用是致命状态，必须不受 cfg「写日志」闸门影响（Error 通道）
                BlueprintOffsetPlugin.LogToolboxError("[自动圈养黑雾] Tick 异常（" + _consecutiveErrors + "/5）：" + ex.GetType().Name + " " + ex.Message);
                if (_consecutiveErrors >= 5)
                {
                    _disabled = true;
                    BlueprintOffsetPlugin.LogToolboxError("[自动圈养黑雾] 连续异常 5 次，本次会话自动停用（重新打开开关可解除）。");
                }
            }
        }

        /// <summary>4.2.53：主窗口「自动农场」页签入口——打开主窗口并切到第 4 页（快捷键 Shift+Ctrl+Y 与主窗口按钮等效）。</summary>
        internal static void OpenFarmPage()
        {
            if (_sleep)
            {
                Notify(L10n.T("检测到独立版 AutoFogPen，内置自动农场已休眠", "Standalone AutoFogPen detected; built-in farm is asleep"));
                return;
            }
            var inst = BlueprintOffsetPlugin.Instance;
            if (inst != null)
            {
                inst._showWindow = true;
                inst._uiTab = 3;   // 第 4 页：自动农场
            }
        }

        /// <summary>4.2.52 遗留入口（保持兼容）：等价于 OpenFarmPage。</summary>
        internal static void OpenCollectUi()
        {
            OpenFarmPage();
        }

        /// <summary>游戏原版顶部提示气泡（UIRealtimeTip.Popup）。</summary>
        private static void Notify(string message)
        {
            try { UIRealtimeTip.Popup(message, false, 0); } catch { }
        }

        // —— 收集模式选择弹窗（4.2.0：快捷键 Shift+Ctrl+Y 开关）——
        private const int CollectWindowId = 0x4256;      // IMGUI 窗口 id（0x4250-0x4255 已占用，避开）
        internal const int ModeNone = 0;                 // 无收集：只摆防御环
        internal const int ModePlsAll = 1;               // 配送器全物品收集
        internal const int ModeTowerAll = 2;             // 小塔全物品收集
        internal const int ModeTowerFog6 = 3;            // 小塔只收集黑雾6材料
        // 4.2.72：此处原有 _collectUiOpen / _collectWinPlaced / _collectGuiBroken / _collectWinRect /
        // CollectWinSize 五个字段。独立收集小窗在 4.2.53 并入主窗口第 4 页后，它们只剩「被赋值、
        // 永不被读」的死状态（CS0414/CS0169）。删除以免后人误以为还存在一条独立的窗口状态机。

        /// <summary>4.2.53 已废弃：收集模式独立小窗（IMGUI 路径）——功能并入主窗口第 4 页「自动农场」。保留空壳防外部调用点 NRE。</summary>
        internal static void OnGUIWindow()
        {
            // 4.2.53 起独立小窗已并入主窗口第 4 页；此空壳仅防旧外部调用点 NRE。
        }
        private static void DrawCollectWindow(int id) { }   // 已废弃（4.2.53 并入主窗口农场页）

        #region UGUI 收集模式窗口（4.2.53 已废弃 → 并入主窗口第 4 页「自动农场」）

        private static RectTransform _collectUgRoot;   // 4.2.51 及以前的独立小窗残留（仅用于清理）

        /// <summary>4.2.53 已废弃：独立小窗不再构建/显示。保留调用点空壳：若旧窗口仍在（热重载残留）则销毁。</summary>
        internal static void UguiTickCollect()
        {
            try
            {
                if (_collectUgRoot != null)
                {
                    UnityEngine.Object.Destroy(_collectUgRoot.gameObject);
                    _collectUgRoot = null;
                }
            }
            catch { }
        }

        // —— 农场页缩略图（4.2.53b，用户 m10707：三/四号缩略图不对 → 改按真实烘焙蓝图逐点渲染）——
        // 数据源：FarmThumbData.cs（离线解码 BakedFullRing/BakedSmallTowerRing/BakedFog6Ring 的
        // 全部建筑坐标，相对锚点格数）+ BakedRanchLayout（防御环 66 座：信标+40 激光塔+25 感应塔）。
        // 每张缩略图 = 该模式摆放后在地面上的真实俯视图：防御环（红）+ 收集建筑（模式色 3009、
        // 灰带、橙爪、紫配送器）；模式 0 只有防御环。
        private static Texture2D[] _farmThumbs;

        /// <summary>取第 mode 种收集模式的真实俯视缩略图（构建一次缓存；IMGUI 直接 DrawTexture）。</summary>
        internal static Texture2D FarmThumbTex(int mode)
        {
            if (_farmThumbs == null) _farmThumbs = new Texture2D[4];
            if (mode < 0 || mode > 3) mode = 0;
            if (_farmThumbs[mode] != null) return _farmThumbs[mode];
            const int W = 228, H = 94;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            Color bg = new Color32(24, 30, 46, 255);
            Color grid = new Color32(40, 50, 72, 255);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    tex.SetPixel(x, y, (x % 12 == 0 || y % 12 == 0) ? grid : bg);

            // 收集模式点位（模式 0 无收集建筑）
            short[] pts = mode == ModePlsAll ? FarmThumbData.FullRing
                : mode == ModeTowerAll ? FarmThumbData.SmallTower
                : mode == ModeTowerFog6 ? FarmThumbData.Fog6 : null;

            // 统一缩放：防御环半径 46.5 与收集点集（最大 ~67 格）一起等比缩入画布
            float maxAbs = 46.6f;
            if (pts != null)
                for (int i = 0; i < pts.Length; i += 3)
                {
                    float ax = Mathf.Abs(pts[i]), ay = Mathf.Abs(pts[i + 1]);
                    if (ax > maxAbs) maxAbs = ax;
                    if (ay > maxAbs) maxAbs = ay;
                }
            float scale = Mathf.Min((W - 12) * 0.5f / maxAbs, (H - 12) * 0.5f / maxAbs);
            int cx = W / 2, cy = H / 2;

            // 3009 收集塔 = 模式主题色（②青蓝 ③绿 ④橙）
            Color recCol = mode == ModePlsAll ? new Color32(64, 150, 205, 255)
                : mode == ModeTowerAll ? new Color32(60, 200, 110, 255)
                : new Color32(220, 145, 60, 255);

            // 防御环（全部模式都摆）：40 激光塔(3002 红) + 25 感应塔(2201 暗红) + 信标(白)
            foreach (var s in AutoFogPenRanchBuilder.RanchLayoutPoints())
            {
                int px = cx + (int)Mathf.Round(s.dx * scale);
                int py = cy + (int)Mathf.Round(s.dy * scale);
                if (s.id == AutoFogPenRanchBuilder.ItemBeacon) FillRect(tex, px - 2, py - 2, 5, 5, new Color32(255, 255, 255, 255));
                else if (s.id == AutoFogPenRanchBuilder.ItemLaser) FillRect(tex, px - 1, py - 1, 3, 3, new Color32(225, 95, 95, 255));
                else FillRect(tex, px - 1, py - 1, 2, 2, new Color32(170, 70, 70, 255));   // 2201 感应塔
            }

            // 收集建筑：按 itemId 分色逐点画（真实蓝图布局）
            if (pts != null)
            {
                for (int i = 0; i < pts.Length; i += 3)
                {
                    int it = pts[i + 2];
                    int px = cx + (int)Mathf.Round(pts[i] * scale);
                    int py = cy + (int)Mathf.Round(pts[i + 1] * scale);
                    if (it == 3009) FillRect(tex, px - 2, py - 2, 4, 4, recCol);            // 收集塔（模式色）
                    else if (it == 2001 || it == 2002) FillRect(tex, px - 1, py - 1, 1, 1, new Color32(155, 165, 180, 255));  // 传送带
                    else if (it == 2013) FillRect(tex, px - 1, py - 1, 1, 1, new Color32(200, 150, 70, 255));                 // 分拣器/爪
                    else if (it == 2201) FillRect(tex, px - 1, py - 1, 2, 2, new Color32(175, 75, 75, 255));                  // 感应塔
                    else FillRect(tex, px - 1, py - 1, 2, 2, new Color32(150, 110, 190, 255));                                // 配送器/分流器
                }
            }

            tex.Apply();
            _farmThumbs[mode] = tex;
            return tex;
        }

        /// <summary>4.2.72 释放农场缩略图缓存：Texture2D 是 Unity 原生对象，不受 GC 管理，static 数组缓存会随模组重载泄漏显存。</summary>
        internal static void DestroyFarmThumbs()
        {
            Texture2D[] arr = _farmThumbs;
            if (arr == null) return;
            // 4.2.72：逐个判空后 Destroy（已销毁/未生成的槽位跳过）；只在插件 OnDestroy 或主线程调用（Destroy 需主线程）
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] != null)
                {
                    UnityEngine.Object.Destroy(arr[i]);
                    arr[i] = null;
                }
            }
            // 4.2.72：置 null 而不是保留空数组——下次 FarmThumbTex 若被调用会按需重建，不会引用已销毁对象
            _farmThumbs = null;
        }

        private static void FillRect(Texture2D tex, int x, int y, int w, int h, Color c)
        {
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    int px = x + i, py = y + j;
                    if (px >= 0 && px < tex.width && py >= 0 && py < tex.height) tex.SetPixel(px, py, c);
                }
        }

        #endregion

        /// <summary>按收集模式执行摆放：防御环始终摆放，收集建筑按模式由烘焙布局追加（4.2.0；4.2.53 起由主窗口农场页调用）。</summary>
        internal static void ExecuteCollectMode(int mode)
        {
            GameData game = GameMain.data;
            if (game == null || game.localPlanet == null)
            {
                Notify(L10n.T("自动圈养黑雾：请先降落到行星表面", "Dark-fog ranch: land on a planet first"));
                return;
            }
            try
            {
                // 4.2.12：BuildAll 全程 try/catch + 完整堆栈（旧版 IndexOutOfRange 只记 Message 无法定位）
                if (AutoFogPenRanchBuilder.BuildAll(game, mode))
                {
                    _consecutiveErrors = 0;
                    if (CfgCollectMode != null)
                    {
                        CfgCollectMode.Value = mode;
                        // 4.2.72：cfg 为 SaveOnConfigSet=false，仅赋内存不落盘（重启后收集模式回退到 0）→ 此处显式写盘；
                        // 失败只告警不打断摆放（建筑已建成，不能让保存异常冒泡影响后续流程）
                        try { CfgCollectMode.ConfigFile.Save(); }
                        catch (Exception exCm) { BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 保存收集模式配置失败：" + exCm.Message); }
                    }
                }
                else
                {
                    _consecutiveErrors++;
                    if (_consecutiveErrors >= 5)
                    {
                        _disabled = true;
                        BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 连续失败 5 次，本次会话自动停用（可在开关页关闭后再开启以重置）。");
                    }
                }
            }
            catch (Exception ex)
            {
                _consecutiveErrors++;
                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] BuildAll 异常（" + _consecutiveErrors + "/5）：\n" + ex);
                if (_consecutiveErrors >= 5)
                {
                    _disabled = true;
                    BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 连续异常 5 次，本次会话自动停用。");
                }
            }
        }
    }

    /// <summary>
    /// 圈养阵建造器（AutoFogPen 1.1.6 移植，4.1.1 起布局固化自用户蓝图）：
    /// 全息信标(2401)×1@机甲脚下（=蓝图锚点）+ 高频激光塔(3002)×40（46.5 格环）
    /// + 电力感应塔(2201)×25（环上馈电 20 根 + 信标正南馈电链 5 根）。
    /// 点位/朝向 = 蓝图「混带白糖3000草稿/新蓝图 001.txt」原样内嵌（BakedRanchLayout），
    /// 任意纬度按格映射摆放，不再现场计算环几何。
    /// </summary>
    internal static class AutoFogPenRanchBuilder
    {
        internal const int ItemBeacon = 2401;
        internal const int ItemPylon = 2201;
        internal const int ItemLaser = 3002;

        // 蓝图固化布局：dx/dy = 相对信标的东向/北向格数，yaw = 朝向角（度，0°=北，顺时针）。
        // 来源：C:\Users\zhugu\Documents\Dyson Sphere Program\Blueprint\混带白糖3000草稿\新蓝图 001.txt
        //（信标位于蓝图 (46,46)，全布局 94×93 格，66 建筑=40×3002 + 25×2201 + 1×2401）。
        internal struct BpSpot
        {
            public short id; public float dx, dy, yaw;
            public BpSpot(short id, float dx, float dy, float yaw) { this.id = id; this.dx = dx; this.dy = dy; this.yaw = yaw; }
        }

        /// <summary>防御环 66 座点位（信标+40 激光塔+25 感应塔），供 FarmThumbTex 画俯视图。4.2.53b。</summary>
        internal static System.Collections.Generic.IEnumerable<BpSpot> RanchLayoutPoints() { return BakedRanchLayout; }

        private static readonly BpSpot[] BakedRanchLayout = new BpSpot[]
        {
            new BpSpot(ItemBeacon, 0f, 0f, 0f),
            // —— 40 × 高频激光塔（46.5 格环，自正北顺时针每 ≈9° 一台，朝向沿径向朝内）——
            new BpSpot(ItemLaser, 0.379f, 46.593f, 180f),
            new BpSpot(ItemLaser, 7.968f, 46.021f, 189.36f),
            new BpSpot(ItemLaser, -7.21f, 46.021f, 170.64f),
            new BpSpot(ItemLaser, 15.324f, 44.317f, 198.64f),
            new BpSpot(ItemLaser, -14.566f, 44.317f, 161.36f),
            new BpSpot(ItemLaser, 22.229f, 41.525f, 207.78f),
            new BpSpot(ItemLaser, -21.471f, 41.525f, 152.22f),
            new BpSpot(ItemLaser, 28.497f, 37.712f, 216.75f),
            new BpSpot(ItemLaser, -27.739f, 37.712f, 143.25f),
            new BpSpot(ItemLaser, 33.978f, 32.974f, 225.56f),
            new BpSpot(ItemLaser, -33.22f, 32.974f, 134.44f),
            new BpSpot(ItemLaser, 38.564f, 27.425f, 234.28f),
            new BpSpot(ItemLaser, -37.806f, 27.425f, 125.72f),
            new BpSpot(ItemLaser, 42.181f, 21.204f, 242.94f),
            new BpSpot(ItemLaser, -41.423f, 21.204f, 117.06f),
            new BpSpot(ItemLaser, 44.786f, 14.462f, 251.6f),
            new BpSpot(ItemLaser, -44.029f, 14.462f, 108.4f),
            new BpSpot(ItemLaser, 46.356f, 7.367f, 260.29f),
            new BpSpot(ItemLaser, -45.598f, 7.367f, 99.71f),
            new BpSpot(ItemLaser, 46.879f, 0.093f, 269.01f),
            new BpSpot(ItemLaser, -46.121f, 0.093f, 90.99f),
            new BpSpot(ItemLaser, 46.353f, -7.181f, 277.76f),
            new BpSpot(ItemLaser, -45.595f, -7.181f, 82.24f),
            new BpSpot(ItemLaser, 44.781f, -14.276f, 286.53f),
            new BpSpot(ItemLaser, -44.024f, -14.276f, 73.47f),
            new BpSpot(ItemLaser, 42.175f, -21.018f, 295.31f),
            new BpSpot(ItemLaser, -41.417f, -21.018f, 64.69f),
            new BpSpot(ItemLaser, 38.556f, -27.239f, 304.14f),
            new BpSpot(ItemLaser, -37.798f, -27.239f, 55.86f),
            new BpSpot(ItemLaser, 33.97f, -32.787f, 313.05f),
            new BpSpot(ItemLaser, -33.212f, -32.787f, 46.95f),
            new BpSpot(ItemLaser, 28.489f, -37.526f, 322.1f),
            new BpSpot(ItemLaser, -27.731f, -37.526f, 37.9f),
            new BpSpot(ItemLaser, 22.222f, -41.339f, 331.32f),
            new BpSpot(ItemLaser, -21.464f, -41.339f, 28.68f),
            new BpSpot(ItemLaser, 15.319f, -44.131f, 340.74f),
            new BpSpot(ItemLaser, -14.561f, -44.131f, 19.26f),
            new BpSpot(ItemLaser, 7.965f, -45.834f, 350.32f),
            new BpSpot(ItemLaser, -7.208f, -45.834f, 9.68f),
            new BpSpot(ItemLaser, 0.379f, -46.407f, 0f),
            // —— 25 × 电力感应塔（环上馈电 20 根 = 相邻激光塔中点；正南馈电链 5 根 = 信标供电到南环）——
            new BpSpot(ItemPylon, 4.188f, 46.45f, 0f),
            new BpSpot(ItemPylon, -10.932f, 45.308f, 0f),
            new BpSpot(ItemPylon, 18.845f, 43.053f, 0f),
            new BpSpot(ItemPylon, -24.695f, 39.741f, 359.99f),
            new BpSpot(ItemPylon, 31.343f, 35.452f, 0.01f),
            new BpSpot(ItemPylon, -35.63f, 30.292f, 359.99f),
            new BpSpot(ItemPylon, 40.497f, 24.389f, 0.01f),
            new BpSpot(ItemPylon, -42.854f, 17.888f, 359.99f),
            new BpSpot(ItemPylon, 45.701f, 10.948f, 0.01f),
            new BpSpot(ItemPylon, -45.991f, 3.741f, 359.99f),
            new BpSpot(ItemPylon, 46.747f, -3.555f, 0.01f),
            new BpSpot(ItemPylon, -44.94f, -10.762f, 359.99f),
            new BpSpot(ItemPylon, 43.606f, -17.702f, 0.01f),
            new BpSpot(ItemPylon, -39.732f, -24.203f, 359.99f),
            new BpSpot(ItemPylon, 36.38f, -30.106f, 0.01f),
            new BpSpot(ItemPylon, -30.577f, -35.266f, 359.99f),
            new BpSpot(ItemPylon, 25.445f, -39.555f, 0.01f),
            new BpSpot(ItemPylon, -18.082f, -42.867f, 0f),
            new BpSpot(ItemPylon, 11.685f, -45.122f, 0f),
            new BpSpot(ItemPylon, -3.429f, -46.264f, 0f),
            new BpSpot(ItemPylon, 0.379f, -2.91f, 0f),
            new BpSpot(ItemPylon, 0.379f, -9.918f, 0f),
            new BpSpot(ItemPylon, 0.379f, -19.929f, 0f),
            new BpSpot(ItemPylon, 0.379f, -29.94f, 0f),
            new BpSpot(ItemPylon, 0.379f, -39.951f, 0f),
        };

        // 成功返回 true；真正的建造失败返回 false（调用方计熔断）。
        // 「场景尚未就绪」的纯 null 门控同样返回 true（不算错误，不计熔断——与原版抛异常路径不同，这里只是无事可做）。
        /// <summary>按收集模式摆放：防御环（信标+激光塔环+感应塔）始终摆放；collectMode 见 AutoFogPenFeature.Mode*。</summary>
        internal static bool BuildAll(GameData game, int collectMode)
        {
            Player player = GameMain.mainPlayer;
            PlanetFactory factory = player != null ? player.factory : null;
            PlanetData planet = game != null ? game.localPlanet : null;
            if (factory == null || planet == null || planet.data == null || factory.planet == null || factory.planet.aux.mainGrid == null) return true;
            Vector3 mecha = player.position;
            if (mecha == Vector3.zero || mecha.sqrMagnitude < 1f) return true;

            // 4.2.26 圈养中心锚定修复（用户实测 m02090：收集环跑到激光塔外圈之外/其它地方）：
            // 根因 = 收集环以"按下快捷键时机甲脚下"为圆心，而用户实际站在旧基地以外位置按键
            // → 整套圈养（含新建防御环）落在按键处，与既有激光塔环脱节。
            // 修复：400m 弦距内找最近信标(2401)——找到即视为已有圈养基地：中心迁到信标脚下、
            // 本轮跳过防御环重建（防在旁边再盖一套），收集环以信标为圆心摆外圈。
            Vector3 anchorC = mecha;
            bool skipDefense = false;
            {
                // 4.2.35：此处与 PlaceCollectors 同款 planet-aware 封顶——用户实测 R=200 行星上
            // 固定 400m 弦距 ≈ 全星球，任何位置的既有信标都会触发 skipDefense，导致弹窗选项①
            //（无收集，只摆防御环）永远无事可做（m06529"选项1没有了"）。封顶后：常规行星 400m；
            // 小行星 5% 弧长（R=200 → 10m，机甲脚下），远处按键 → 选项①正常在脚下摆防御环。
            int bestId = 0; float bestCos = -1f; float chord = Mathf.Min(400f, planet.realRadius * 0.05f);
                float cosThr = Mathf.Cos(chord / planet.realRadius);
                for (int id = 1; id < factory.entityCursor; id++)
                {
                    EntityData e = factory.entityPool[id];
                    if (e.protoId != ItemBeacon) continue;
                    float c = Vector3.Dot(e.pos.normalized, mecha.normalized);
                    if (c >= cosThr && c > bestCos) { bestCos = c; bestId = id; }
                }
                if (bestId > 0)
                {
                    anchorC = factory.entityPool[bestId].pos;
                    skipDefense = true;
                    BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 检测到既有信标 @" + anchorC.ToString("F1") + "，本轮以信标为圆心，跳过防御环重建。");
                }
            }
            mecha = anchorC;
            bool skipDefenseFlag = skipDefense;

            Vector3 up = mecha.normalized;
            float radius = planet.realRadius;
            if (radius <= 0f) return false;

            // 圈养基准平面 = 信标脚下（玩家脚下）地表高度。所有点位绝不低于该平面：
            // 环上/接力点落在洼地、水塘时不再跟随沉到地下层（实测 -2 层问题），统一回到 0 层平面；
            // 遇到比信标更高的高地则贴高地，防止整台设备埋进山体。
            float minH = planet.data.QueryModifiedHeight(up);

            // 地表切向坐标系（北/东）
            Vector3 axisRef = Mathf.Abs(up.y) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 east = Vector3.Cross(axisRef, up).normalized;
            Vector3 north = Vector3.Cross(up, east).normalized;

            // —— 格距（IL 实证 PlanetGrid.SnapTo / CalcLocalGridSize）——
            // 南北向格距 pNs = |pos|·2π/(segment·5)（全纬度恒定，≈1.2588 m @ R200）＝蓝图格物理尺寸。
            int seg = (int)(planet.radius / 4f + 0.1f) * 4;
            if (seg <= 0) seg = 200;
            float pNs = mecha.magnitude * 2f * Mathf.PI / (seg * 5f);
            if (float.IsNaN(pNs) || float.IsInfinity(pNs) || pNs <= 0.1f || pNs > 10f) pNs = 1.257f;

            // —— 蓝图固化布局摆放（4.1.1 固化 → 4.1.4 纯切平面刚性盖章，忽略行星坐标）——
            // 用户多轮验证结论：任何经纬度映射在极区都会变形——平滑 1/cos 与平台格数不符（m21095），
            // 游戏 segmentTable 阶梯格距则把环东西向拉成蛋形（m21141「我要的是忽略坐标」）。
            // 最终方案：完全不用经纬度。把蓝图当成刚性平面图案钉在机甲脚下：
            //   切平面偏移 (x,y) = (dx,dy)·pNs 米（全纬度恒定），
            //   为保持弧长精确等于蓝图（46.5 格环 → 弧半径 46.5·pNs ≈58.5m），切向距离按 t=R·tan(D/R) 放大后
            //   径向投影回球面：dir = normalize(up·R + east·x·k + north·y·k)，k = t/D。
            // 任意纬度布局与蓝图逐点几何相同（标准正圆，与坐标/网格零关联）。
            var dirs = new List<Vector3>();
            var protos = new List<int>();
            var yaws = new List<float>();
            var dxs = new List<float>();
            var dys = new List<float>();
            float bigR = mecha.magnitude;
            foreach (BpSpot s in BakedRanchLayout)
            {
                if (s.id == ItemBeacon && !AutoFogPenFeature.CfgBeacon.Value) continue;
                if (s.id == ItemPylon && !AutoFogPenFeature.CfgPylon.Value) continue;
                if (s.id == ItemLaser && !AutoFogPenFeature.CfgLasers.Value) continue;
                float x = s.dx * pNs, y = s.dy * pNs;
                float d = Mathf.Sqrt(x * x + y * y);
                Vector3 dir;
                if (d < 1e-4f) dir = up;
                else
                {
                    float t = bigR * Mathf.Tan(d / bigR); // 切平面→球面弧长保距放大
                    float k = t / d;
                    dir = (up * bigR + east * (x * k) + north * (y * k)).normalized;
                }
                dirs.Add(dir);
                protos.Add(s.id);
                yaws.Add(s.yaw);
                dxs.Add(s.dx);
                dys.Add(s.dy);
            }

            // 查重：只与【既有实体】比对（快照），不与本次计划内点位互查——蓝图布局点位按构造互不重叠
            // （4.2.26：skipDefense 时整段防御环摆放跳过，直接进入收集环，圆心已迁到既有信标脚下）
            // 4.2.26：existing/计数提到 skipDefense 分支外（收集环与收尾日志都要用）
            var existing = CollectEntityDirs(factory);
            int beaconEntityId = 0;
            int built = 0, ghosted = 0, failed = 0;
            // 4.2.32 双环根因修复（用户实测"按 1 次生成两个"）：BakedFullRing 整环蓝图自带
            // 完整防御段（40 激光塔 3002 + 25 感应塔 2201 + 1 信标 2401，共 66 座），阶段1 再摆
            // 一套 BakedRanchLayout = 两圈不同半径的防御塔叠加。修复：mode 1/2/3（整环收集）
            // 跳过阶段1，只摆整环；mode 0（纯防御）保留阶段1。
            if (!skipDefenseFlag) // 4.2.37：模块环不自带防御段（整环蓝图模式已弃用），阶段1防御环对全部收集模式恢复摆放
            {
            //（相邻最小间距 ≈4.6 m）。4.1.2 起阈值收紧到 0.35 m（纯防同点重复触发/双击连发）：
            // 蓝图任何格位都不会因旁边有无关建筑而被跳过 —— 用户指定刚性盖章，无视网格与占用校验。
            var buildIdx = new List<int>();
            for (int i = 0; i < dirs.Count; i++)
            {
                if (IsOccupied(existing, dirs[i], 0.35f, radius)) continue;
                buildIdx.Add(i);
            }
            if (buildIdx.Count == 0)
            {
                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 点位已全部占用，未新建。");
                NotifyTip(L10n.T("自动圈养黑雾：点位已全部占用，未新建", "Dark-fog ranch: all spots occupied, nothing built"));
                return true;
            }

            PlanetFactory.batchBuild = true;
            try
            {
                foreach (int i in buildIdx)
                {
                    int itemId = protos[i];
                    int gs = GridSizeOf(itemId);
                    Vector3 dir = dirs[i];
                    // 4.1.9 朝向 = 切平面精确构造（离线仿真 verify-ranch-f.ps1 全纬度 PASS）：
                    //   theta = Atan2(dx,dy)（塔方位）；delta = yaw − (theta+180)（蓝图非径向残余角，标准径向阵恒 0）；
                    //   toC = 塔→环心切向（环心=机甲锚点法线 up）；f = toC 绕站立轴转 delta（Cross(toC,dir)=顺时针+90）；
                    //   rot = LookRotation(f, dir)：forward=f 精确、站立轴=塔自身法线 dir（直立与朝心均为构造级保证）。
                    //   信标/塔位近环心时 toC 退化 → 兜底朝锚点北投影。此方案无小量近似，任意纬度逐点一致。
                    Vector3 upL = dir.normalized;
                    Vector3 toC = up - upL * Vector3.Dot(up, upL);
                    if (toC.sqrMagnitude < 1e-6f)
                    {
                        Vector3 nn = Vector3.Cross(upL, east);
                        toC = nn - upL * Vector3.Dot(nn, upL);
                    }
                    toC.Normalize();
                    float theta = Mathf.Atan2(dxs[i], dys[i]) * Mathf.Rad2Deg;
                    float delta = (yaws[i] - (theta + 180f)) * Mathf.Deg2Rad;
                    Vector3 f = toC * Mathf.Cos(delta) + Vector3.Cross(toC, upL) * Mathf.Sin(delta);
                    Quaternion rot = Quaternion.LookRotation(f, upL);

                    int entityId = Place(factory, player, planet, itemId, dir, rot, gs, minH);
                    if (entityId == 0)
                    {
                        // 4.2.72：单点失败不许连坐——原来这里 return false 会让剩余点位全不摆、
                        // 连 808 行的收集环整段跳过（玩家看到“某个塔没建，整个收集环消失”）。
                        // 改为计数继续，最后按失败数决定返回值（有失败但成功>0 仍算成功，只写日志）。
                        failed++;
                        BlueprintOffsetPlugin.LogToolboxError("[自动圈养黑雾] 单点放置失败 itemId=" + itemId + "（继续摆其余点位）");
                        continue;
                    }
                    if (entityId > 0)
                    {
                        built++;
                        if (itemId == ItemBeacon) beaconEntityId = entityId;
                    }
                    else ghosted++; // -1 = 虚影（背包缺料，等待建造补货）
                }
            }
            finally
            {
                PlanetFactory.batchBuild = false;
            }

            // 信标塔 Marker 设置——仅信标已实际建成时；虚影状态实体未生成，等建成后再按一次快捷键补配置即可
            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 阶段1 防御环完成：实建 " + built + "，虚影 " + ghosted + "，失败 " + failed + "。");
            // 4.2.72：Marker 只是可视化标记（黑雾投放点显示/投影高度），配置失败不该阻断收集环摆放；
            // 原来这里 return false 会让 808 行 PlaceCollectors 整段跳过 → 收集环一个虚影都不摆。
            if (AutoFogPenFeature.CfgBeacon.Value && beaconEntityId > 0 && !ConfigureMarker(factory, beaconEntityId))
            {
                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] MarkerComponent 配置失败（不影响摆放，建成后再按一次快捷键可补配置）");
            }
            } // 4.2.26 skipDefense 结束

            // 收集建筑追加段（4.2.0）：按收集模式由烘焙蓝图布局追加（配送器/小塔 + 筛选设置）
            if (!PlaceCollectors(factory, player, planet, collectMode, minH, existing))
            {
                // 4.2.72：收集环失败不再让整个调用“全盘回滚”到 false 之外什么都不说——
                // 记 Error 便于排查，同时保留既有返回值语义（false = 有失败）
                BlueprintOffsetPlugin.LogToolboxError("[自动圈养黑雾] 收集环摆放失败（收集模式 " + collectMode + "）。");
                return false;
            }

            // 4.2.32：整环模式跳过了阶段1，信标由整环蓝图自带——建成后在此补配置黑雾投放
            // Marker（原来只有阶段1 建的信标会被配置）。圆心 400m 内找最近信标。
            if (collectMode != AutoFogPenFeature.ModeNone && AutoFogPenFeature.CfgBeacon.Value)
            {
                int bcId = 0; float bcCos = -1f;
                // 4.2.35：与 BuildAll/PlaceCollectors 同款封顶，防止小行星上配置到全星球外的远信标
                float bcThr = Mathf.Cos(Mathf.Min(400f, planet.realRadius * 0.05f) / planet.realRadius);
                for (int id = 1; id < factory.entityCursor; id++)
                {
                    EntityData e = factory.entityPool[id];
                    if (e.protoId != ItemBeacon) continue;
                    float cc = Vector3.Dot(e.pos.normalized, mecha.normalized);
                    if (cc >= bcThr && cc > bcCos) { bcCos = cc; bcId = id; }
                }
                if (bcId > 0 && !ConfigureMarker(factory, bcId))
                    BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 整环信标 Marker 配置失败（不影响摆放）。");
            }

            string tip = L10n.T(
                "自动圈养黑雾：实建 " + built + "，虚影 " + ghosted + "（缺料白影待补货）",
                "Dark-fog ranch: " + built + " built, " + ghosted + " ghosted (awaiting materials)");
            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 完成（collectMode=" + collectMode +
                (collectMode == AutoFogPenFeature.ModeNone
                    ? "，独立防御环：40 激光塔 + 25 感应塔 + 1 信标"
                    : "，模块环模式：16 无带模块 + 阶段1防御环") +
                "）；阶段1 实建 " + built + "，虚影 " + ghosted + "，失败 " + failed + "（背包缺料）。");
            NotifyTip(tip);
            // 4.2.72：全部点位都失败（既没实建也没虚影）→ 这轮确实什么也没做成，
            // 必须返回 false，否则上层会把配置写进 cfg 并清零熔断计数，玩家以为建好了。
            if (built == 0 && ghosted == 0 && failed > 0)
            {
                BlueprintOffsetPlugin.LogToolboxError("[自动圈养黑雾] 本轮全部点位放置失败（" + failed + " 个），未建成任何建筑。");
                return false;
            }
            return true;
        }

        /// <summary>
        /// 收集建筑追加段：collectMode 见 AutoFogPenFeature.Mode*。
        /// mode 0 = 无收集（只摆防御环）；mode 1/3 = 4.2.38 整环 BakedFullRing（配送器收集 1/4 无带模块）；
        /// mode 2 = 4.2.40 整环 BakedSmallTowerRing（小塔收集 1X..8X 带模块，3009 滤波清单烘焙在图内）。
        /// 4.2.30 断带根因：8 张"配送器收集"模块图带边界断口，设计前提是相邻拼接；外圈 16 模块
        /// 弦距 ~30m 断口无法衔接 → 断带是布局与蓝图设计不匹配（严格审计实锤 bp1/bp4 断头）。
        /// 修复：改摆用户的整环一体蓝图（458 建筑，内部带网连续），构造性零断带；锚=蓝图自带
        /// 信标(2401)@(58,58) 对准圆心（既有信标或机甲脚下），整体刚性平移无旋转（m22810 处方）。
        /// 高度一律走游戏粘贴权威公式：真实半径 + 层数×1.3333 + 0.2，无视地形。
        /// 爪直连：摆完后对爪做几何最近邻连接（pick 端 = 带流向侧），已建成实体（含上轮虚影转正）一并补连。
        /// </summary>
        private static bool PlaceCollectors(PlanetFactory factory, Player player, PlanetData planet,
            int collectMode, float minH, List<Ent> existing)
        {
            if (collectMode == AutoFogPenFeature.ModeNone)
            {
                return true; // 无收集：只摆防御环
            }

            // 4.2.26 圈养中心锚定：与 BuildAll 同款信标搜索——400m 内有信标(2401)则以信标脚下
            // 为圆心摆收集环（修复用户 m02090 "收集环跑到其它地方"：此前一律以机甲脚下为圆心）。
            Vector3 mecha = player.position;
            {
                // 4.2.34：搜索半径 planet-aware 封顶——用户实测行星 realRadius=200（400m 弦长≈全星球，
            // 任意残留信标都会劫持圆心，即 m05959 "农场不在机甲脚下"诱因之一）。取 min(400, R*0.05)：
            // 常规行星仍 400m；小行星收窄到 5% 弧长（R=200 → 10m，机甲脚下方圆）。
            float beaconSearchArc = Mathf.Min(400f, planet.realRadius * 0.05f);
            float cosThr = Mathf.Cos(beaconSearchArc / planet.realRadius);
                int bestId = 0; float bestCos = -1f;
                for (int id = 1; id < factory.entityCursor; id++)
                {
                    EntityData e = factory.entityPool[id];
                    if (e.protoId != ItemBeacon) continue;
                    float c = Vector3.Dot(e.pos.normalized, mecha.normalized);
                    if (c >= cosThr && c > bestCos) { bestCos = c; bestId = id; }
                }
                if (bestId > 0)
                {
                    mecha = factory.entityPool[bestId].pos;
                    BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 收集环圆心=既有信标 @" + mecha.ToString("F1"));
                }
            }
            Vector3 up = mecha.normalized;
            float radius = planet.realRadius;
            int seg = (int)(planet.radius / 4f + 0.1f) * 4;
            if (seg <= 0) seg = 200;
            float pNs = mecha.magnitude * 2f * Mathf.PI / (seg * 5f);
            if (float.IsNaN(pNs) || float.IsInfinity(pNs) || pNs <= 0.1f || pNs > 10f) pNs = 1.257f;
            Vector3 axisRef = Mathf.Abs(up.y) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 east = Vector3.Cross(axisRef, up).normalized;
            Vector3 north = Vector3.Cross(up, east).normalized;
            float bigR = mecha.magnitude;

            // 全工厂占用表（含收集区与防御环的实体+虚影）：重按快捷键不会重复摆放
            var occupied = CollectEntityDirs(factory);
            var spots = new List<BcSpotLive>();
            int built = 0, ghosted = 0, skipped = 0, failed = 0;
            int danglingClawsTotal = 0;
            PlanetFactory.batchBuild = true;
            // 4.2.21 BlueprintTweaks 兼容（用户实测 4.2.20 全 16 模块 NRE，LogOutput.log:172：
            // NullReferenceException at BlueprintUtils.DMD<RefreshBuildPreview> IL_0D0D）：
            // BlueprintTweaks(kremnev8) 对 BlueprintUtils.RefreshBuildPreview 挂了 Harmony 转译器
            // （BlueprintUtilsPatch2.RefreshPreviews + Step1-5，镜像功能），其 CodeMatcher 按固定
            // 偏移 MatchForward/Advance/RemoveInstruction 重写爪→带分支；游戏版本 0.10.35 与其
            // 适配版本 0.10.33 有偏移差 → 重写后的爪→带(2002)分支对 portPoses 无守卫裸引用 →
            // 爪→带连接存在即 NRE（8 张蓝图每张都有带爪 → 16 模块全炸）。4.2.16 全消毒（引用
            // 全置空）不炸但丢链接＝用户最初"带断/爪缺"根因。桌面仿真无 BT → ALL PASS，游戏炸
            // ＝环境差实证。方案：调用前把第三方转译器临时卸下（Harmony.Unpatch Transpiler，
            // 保存 MethodInfo），Refresh 全部走原版 IL（离线仿真已逐项 ALL CHECKS PASSED），
            // finally 恢复原转译器——同一帧内同步执行，玩家不可能并发粘贴，卸载窗口零暴露。
            System.Reflection.MethodInfo refreshMi = typeof(BlueprintUtils).GetMethod("RefreshBuildPreview");
            SuspendForeignTranspilers(refreshMi, "[自动圈养黑雾]");
            try
            {
                for (int k = 0; k < 1; k++) // 4.2.38 整环大蓝图模式；4.2.40 mode2(小塔全收)换 BakedSmallTowerRing
                {
                    BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 整环大蓝图摆放开始。");
                    try
                    {
                    // 4.2.40：③ 小塔全物品收集 → 用户 2026-12-10「小塔收集 1X..8X」整环
                    //（16 模块带网+每模块 3009 滤波清单离线合成，滤波prm原样烘焙）；
                    // ④ 小塔只收集黑雾6材料 → 4.2.50 BakedFog6Ring（用户 1s.txt ×4 @90° R=60）；
                    // 其余模式沿用 4.2.38「配送器收集 1/4」无带整环。
                    bool smallTower = collectMode == AutoFogPenFeature.ModeTowerAll;
                    bool fog6 = collectMode == AutoFogPenFeature.ModeTowerFog6;
                    string bpStr = fog6 ? BakedFog6Ring.BpString
                        : smallTower ? BakedSmallTowerRing.BpString : BakedFullRing.BpString;
                    BlueprintData bp = ImportBlueprint(bpStr);
                    if (bp == null || bp.buildings == null || bp.buildings.Length == 0)
                    {
                        BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 整环蓝图导入失败，放弃");
                        failed++;
                        continue;
                    }

                    // 4.2.34 整环锚定根因修复（离线仿真器 sim-fullring 实证标定，4 档纬度 0/30/60/85
                    // 全 PASS：信标落点误差 ≤0.12°≈1/3 格）：
                    // 官方粘贴语义——dot 即蓝图(0,0)角点落点；蓝图 +lx 方向对应【西】(-lon)、+ly 对应
                    //【北】(+lat)；整张蓝图经向比例取 GetLongitudeRadPerGrid(锚纬,seg)（游戏逐粘贴点
                    // 纬度分档，非均匀 1/cos）。旧 4.2.30 的 DirOf(-ax,-ay) 把 +lx 当【东】算 → 信标
                    // 被推到圆心以东 2*58=116 格（≈145m），且未用官方 lon 比例 —— 即 m05959
                    // "农场不在机甲脚下 + 变形严重"的真因。
                    float ax = fog6 ? BakedFog6Ring.AnchorX : smallTower ? BakedSmallTowerRing.AnchorX : BakedFullRing.AnchorX; // 4.2.50：三环锚同为烘焙信标=环心
                    float ay = fog6 ? BakedFog6Ring.AnchorY : smallTower ? BakedSmallTowerRing.AnchorY : BakedFullRing.AnchorY;
                    // 4.2.30 官方粘贴管线：内部每座建筑的坐标/朝向全部交给游戏官方函数
                    // BlueprintUtils.InitBuildPreviewByBPData + RefreshBuildPreview 计算（与原版蓝贴逐位
                    // 一致）。贴图 yaw 传 0（朝向原样保持，无旋转方案）。
                    // 4.2.36 AE：dot 位置与 4.2.34 相同（圆心Lat-ay·latPerGrid、圆心Lon+ax·lonStep 预吸附，
                    // 吸附后偏移由 AE 吸收），但先按【网格圆距】重投影每座建筑的两个端点——
                    // 官方均匀映射在大圆距上不等距（偏离采集纬度带的星球上拉成椭圆，用户实测实锤：
                    // 离线仿真旧版外环 aspect 1.31→1.35 随纬度漂移；AE 后 5 档纬度误差统计逐位一致，
                    // 信标 0.000m 落圆心）。AE 返回吸附后 dot 供 RefreshBuildPreview 的 dots 入参。
                    float latPerGrid = 6.283185f / (5f * seg);
                    Vector3 cDir = mecha.normalized;
                    float latC = Mathf.Asin(Mathf.Clamp(cDir.y, -1f, 1f));
                    float lonC = Mathf.Atan2(cDir.x, cDir.z);
                    // 4.2.59 刚性摆放（用户 m12504 指示："不跟随星球网格，这样摆放的时候不会变形"）：
                    // rigidP/rigidS 记录每座建筑（含爪臂端点）按蓝图意图弧长映射的精确球面方向；
                    // RefreshBuildPreview 仍照常跑（借它的爪对齐/连接推导/条件），但摆放前把
                    // 每座建筑的 lpos/lpos2/lrot/lrot2 刚性拉回 rigid 值（见 Refresh 后覆盖循环）。
                    Vector3[] rigidP = new Vector3[bp.buildings.Length];
                    Vector3[] rigidS = new Vector3[bp.buildings.Length];
                    Vector3 anchorPos = AEWarpBlueprint(planet, bp, latC, lonC, ax, ay, seg, rigidP, rigidS);
                    Vector3[] dotsArr = new Vector3[] { anchorPos };

                    BuildPreview[] previews = null;
                    BlueprintUtils.InitBuildPreviewByBPData(bp, ref previews, 1);
                    if (previews == null || previews.Length < bp.buildings.Length)
                    {
                        BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 模块 " + (k + 1) + " 官方骨架生成失败");
                        failed++;
                        continue;
                    }
                    byte[] reformPreviewData = null;
                    // 4.2.16 全量消毒（IL 审计 game-bputils.il.txt 行 7575/7589/7770/7784/8037/8046/8061/
                    // 8070/8078/8188/8197/8212/8221/8229/8335/8417/8517/8599）：RefreshBuildPreview 的
                    // 爪槽位对齐与极点对齐分支在 input/output 引用上无守卫地读 desc、desc.slotPoses.Length、
                    // desc.portPoses[..]，任一为 null 即 NullReferenceException（4.2.14 在 IL_0CDC 炸）。
                    // 4.2.20 修正误杀（离线仿真 clawlink_sim：70 爪中 40 个爪→带连接被旧条件误杀）：
                    // 游戏唯一的"无守卫"裸读是 input.desc.slotPoses（IL_0CD7），portPoses 的全部读取
                    // 都在 isBelt/isInserter/IsPolePoint 守卫之内（IL_0CF6/0DB3/12F2/130D/1323）——
                    // 传送带(2002)的 portPoses 就是 null 而游戏从不读它。旧条件多查了 portPoses==null，
                    // 把所有"爪→带"连接置空 → 爪被当悬空爪跳过（爪缺失）、带端点悬空（带断裂）。
                    // 新条件与游戏裸读精确对齐：只在 desc==null 或 slotPoses==null 时置空引用。
                    // 消毒后凡引用仍在，Refresh 按官方爪对齐分支（含爪→带专项分支）对齐爪位姿；
                    // preview 自身 desc/item 缺失则放弃整模块（更深处必炸）。
                    int sanitized = 0;
                    int badProto = 0;
                    int danglingClaws = 0;
                    for (int i = 0; i < previews.Length; i++)
                    {
                        BuildPreview pv0 = previews[i];
                        if (pv0 == null) continue;
                        if (pv0.item == null || pv0.desc == null)
                        {
                            badProto = pv0.item?.ID ?? -1;
                            break;
                        }
                        if (pv0.input != null && (pv0.input.desc == null ||
                            pv0.input.desc.slotPoses == null))
                        // 4.2.20：不再查 portPoses（带=2002 的 portPoses 恒为 null 但游戏带守卫不读；
                        // 旧条件误杀爪→带连接 → 爪缺失/带断裂，见上方 4.2.20 注释与 clawlink_sim）。
                        {
                            if (sanitized == 0)
                                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 模块 " + (k + 1) + " 建筑#" + i +
                                    "(proto " + pv0.item.ID + ") input(proto " + (pv0.input.item?.ID ?? -1) +
                                    ") 槽位数据缺失，引用置空");
                            pv0.input = null; pv0.inputFromSlot = 0; sanitized++;
                        }
                        if (pv0.output != null && (pv0.output.desc == null ||
                            pv0.output.desc.slotPoses == null))
                        // 4.2.20：output 同上，不再查 portPoses。
                        {
                            if (sanitized == 0)
                                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 模块 " + (k + 1) + " 建筑#" + i +
                                    "(proto " + pv0.item.ID + ") output(proto " + (pv0.output.item?.ID ?? -1) +
                                    ") 槽位数据缺失，引用置空");
                            pv0.output = null; pv0.outputToSlot = 0; sanitized++;
                        }
                        // 4.2.17 真凶修复（game-buildpreview.il.txt SetParameters IL_0014-0016：count<=0 直接
                        // ret，pv.parameters 保持 null）。RefreshBuildPreview 对"一端悬空"的爪子（IL_0E5A-0E60
                        // output==null 分支、IL_1114-111A input==null 分支）无守卫读 pv.parameters[0]——蓝图里
                        // parameters 为空数组的爪子 → null[0] → NRE（4.2.14/4.2.16 DMD IL_0D0D 同一条指令）。
                        // 兜底：所有 preview 保证 parameters 非 null（0 号参数=0 → 悬空端零延伸，Refresh 安全）。
                        if (pv0.parameters == null)
                            pv0.SetParameters(1, new int[] { 0 });
                        // 4.2.18 负槽位清零（桌面仿真 40/40 PASS 前抓到的最后一个坑）：Refresh IL_0CD2 的
                        // 守卫是 slotPoses.Length > slot——只查上界，负数恒过 → IL_0D18 slotPoses[-1]
                        // IndexOutOfRange。Import 出的爪子 slot 可为 -1（矿物爪 inputToSlot=-1 实测）。
                        if (pv0.inputFromSlot < 0) pv0.inputFromSlot = 0;
                        if (pv0.inputToSlot < 0) pv0.inputToSlot = 0;
                        if (pv0.outputFromSlot < 0) pv0.outputFromSlot = 0;
                        if (pv0.outputToSlot < 0) pv0.outputToSlot = 0;
                    }
                    if (badProto != 0)
                    {
                        BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 模块 " + (k + 1) + " 含无法解析的原型 " + badProto + "，放弃该模块");
                        failed++;
                        continue;
                    }
                    // 4.2.31：删除 4.2.22 的 470 行 preview 逐条转储（每次摆放都刷屏，且根因已定位）。
                    // 4.2.72：删除 4.2.30 的「整环二分诊断」死代码块（85 行，if(false) 包裹）。
                    // 4.2.25 根因修复：原版 IL_0BE4 逐建筑无条件读取第 7 参数 IntVector4[]（游戏侧
                    // _tropicGratBoxConditionInfo），传 null 必 NRE——4.2.21 起游戏内"任何子集都炸"
                    // 的真因。手动粘贴从不传 null（DeterminePreviewsPrestage IL_01E6–01FD 传
                    // bpGratBoxConditionArr，全零=无条件），故用户手贴永远成功。
                    // 尺寸口径=buildings.length×dotsCursor（IL_0019–0032，areas<=1 分支）。
                    IntVector4[] gratCond = new IntVector4[bp.buildings.Length];
                    BlueprintUtils.RefreshBuildPreview(planet, bp, previews, ref reformPreviewData,
                        false, dotsArr, 1, gratCond, 0f, false, seg);

                    // 4.2.59 刚性覆盖循环（不跟随星球网格）：RefreshBuildPreview 已把每座建筑重投影
                    // 到目标星球网格（网格量化=用户实测的变形根因：格距随纬度/星球 seg 变化 →
                    // 环上 22.5° 相位处的建筑被拉离蓝图意图位置 → 接缝带错位、爪臂够不着 →
                    // 断带 + 爪 510）。这里把每座建筑的 lpos/lpos2 用 rigidP/rigidS（测地等距
                    // 精确点）覆盖，姿态 lrot/lrot2 用 FromToRotation(网格方向→刚性方向) 刚性
                    // 校正，保持蓝图 authored yaw 不变。对端一致性：所有建筑都做同一刚性映射，
                    // 爪臂端点=对端建筑刚性位置（蓝图 authored 几何），连接照常写入。
                    int rigidApplied = 0;
                    for (int i = 0; i < previews.Length && i < rigidP.Length; i++)
                    {
                        BuildPreview pvR = previews[i];
                        if (pvR == null || pvR.item == null) continue;
                        Vector3 tR = rigidP[i];
                        if (tR.sqrMagnitude < 1e-10f) continue;
                        Vector3 lposN = pvR.lpos;
                        float magP = lposN.magnitude;
                        if (magP < 1e-6f) continue;
                        Vector3 gridDir = lposN / magP;
                        Vector3 rigidDir = tR.normalized;
                        if ((gridDir - rigidDir).sqrMagnitude < 1e-8f) continue;
                        Quaternion qFix = Quaternion.FromToRotation(gridDir, rigidDir);
                        pvR.lpos = rigidDir * magP;
                        pvR.lrot = qFix * pvR.lrot;
                        Vector3 lpos2N = pvR.lpos2;
                        float mag2 = lpos2N.magnitude;
                        if (mag2 > 1e-6f)
                        {
                            Vector3 t2R = rigidS[i];
                            if (t2R.sqrMagnitude > 1e-10f)
                            {
                                Vector3 rigid2 = t2R.normalized;
                                Vector3 grid2 = lpos2N / mag2;
                                Quaternion qFix2 = Quaternion.FromToRotation(grid2, rigid2);
                                pvR.lpos2 = rigid2 * mag2;
                                pvR.lrot2 = qFix2 * pvR.lrot2;
                            }
                        }
                        rigidApplied++;
                    }
                    if (rigidApplied > 0)
                        BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 模块 " + (k + 1) + " 刚性(离格)摆放覆盖：" + rigidApplied + " 座。");

                    // 4.2.27 断带修复：preview 序号 → 实体 id 映射（含重合跳过时的既有实体定位结果），
                    // 供建造后 objectConn 写入使用（原版粘贴管线 BuildFinally 后有专门的连接写入循环）
                    int[] entByIdx = new int[previews.Length];
                    for (int i = 0; i < bp.buildings.Length; i++)
                    {
                        BlueprintBuilding b = bp.buildings[i];
                        BuildPreview pv = previews[i];
                        if (pv == null || pv.item == null) continue;

                        BcSpotLive s = new BcSpotLive();                        s.proto = b.itemId;
                        s.filterId = b.filterId;
                        s.yawRad = b.yaw * Mathf.Deg2Rad;
                        s.dx = b.localOffset_x - ax; // 模块本地坐标（爪直连最近邻用）
                        s.dy = b.localOffset_y - ay;
                        s.dir = pv.lpos.normalized;

                        bool isClaw = b.itemId == 2013;
                        if (isClaw)
                        {
                            // 4.2.17 悬空爪跳过：目标在蓝图外（input/output 为 null）的爪子，即便 Refresh
                            // 因 parameters 兜底不再崩，摆出来也是断臂（lpos2==lpos 零延伸），且原版本就
                            // 不应连到蓝图外的目标——跳过并计数，不进占位表。
                            if (pv.input == null || pv.output == null)
                            {
                                skipped++;
                                danglingClaws++;
                                continue;
                            }
                            s.dx2 = b.localOffset_x2 - ax;
                            s.dy2 = b.localOffset_y2 - ay;
                            s.dir2 = pv.lpos2.normalized;
                        }

                        if (IsOccupied(occupied, s.dir, 0.35f, radius))
                        {
                            skipped++;
                            s.entityId = LocateEntity(factory, b.itemId, s.dir, radius);
                            entByIdx[i] = s.entityId;
                            // 4.2.48 接缝断爪修复：重合跳过的建筑（上一模块伸过来的接缝带/塔）此前
                            // 不回写 pv.objId 且 condition 保持非 Ok → 邻居爪的 output 指向它时
                            // ConnTargetOk 拒写、objectConn 落空 → SetInserterInsertTarget 无从
                            // 触发（fresh 301 实测：每模块恰 1 只爪 insT=0，16 模块 14 复现，
                            // 破爪 pos2 距爪仅 ~1.7m=紧邻接缝带）。原版整环单蓝图无重合，模块化
                            // 粘贴独有。回写已建实体 id + condition=Ok，让连接写入/爪物化/
                            // 带接线补跑三个循环都把它当"已建成对端"处理（幂等，只补连接不重建）。
                            if (s.entityId > 0)
                            {
                                pv.objId = s.entityId;
                                pv.condition = EBuildCondition.Ok;
                            }
                            spots.Add(s);
                            continue;
                        }

                        // 官方位姿原样直建：lpos=方向×(z×1.333333+0.2+realRadius)、lrot=官方 SphericalRotation/Euler
                        int entityId = PlaceBc(factory, player, planet, b.itemId, b.modelIndex, pv.lpos, pv.lpos2, pv.lrot, pv.lrot2,
                            b.filterId, b.tilt, s.dir, b.inputOffset, b.outputOffset, b.recipeId, b.parameters, b.content);
                        if (entityId == 0)
                        {
                            // 4.2.20：单建筑放置失败不再放弃整轮（旧代码 return false 会连坐剩余
                            // 全部模块——"有时建筑没出现"的另一来源）。跳过该建筑继续摆。
                            BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 收集建筑放置失败 itemId=" + b.itemId + " 模块 " + (k + 1));
                            failed++;
                            continue;
                        }
                        s.entityId = entityId;
                        entByIdx[i] = entityId;
                        pv.objId = entityId; // 4.2.27+4.2.55：实建=实体 id；虚影=-preId（官方粘贴 IL_05C4/0916 同口径，负 objId 连接写入走 prebuildConnPool）
                        s.builtThisRound = entityId > 0;
                        if (entityId > 0) built++; else ghosted++;
                        spots.Add(s);
                    }

                    // 4.2.27 断带根因修复：镜像原版 BuildTool_BlueprintPaste 建造后的连接写入循环
                    // （game-bp-paste.il.txt IL_0628–0790）：逐 preview 写 objectConn——
                    //   output 端：WriteObjectConn(objId, outputFromSlot, true,  对端id, outputToSlot)
                    //   input  端：WriteObjectConn(objId, inputToSlot,   false, 对端id, inputFromSlot)
                    // 条件口径与原版一致：对端 preview.condition ∈ {Ok(0), 2} 且对端已建成（objId>0）。
                    // 此前完全漏写 → 每条传送带都是孤立 belt 节点（OnBeltBuilt 时 objectConn 为空），
                    // 游戏内表现=带全部断裂不组网、爪图案错乱。手动粘贴正常正是走了这段原版代码。
                    int connOut = 0, connIn = 0;
                    for (int i = 0; i < previews.Length; i++)
                    {
                        BuildPreview pv = previews[i];
                        // 4.2.55：objId==0 才跳过（虚影=-preId 负数必须写入，官方 IL_0663 同款
                        // brfalse 判零——负 objId 走 WriteObjectConn 的 prebuildConnPool 分支）。
                        if (pv == null || pv.item == null || pv.objId == 0) continue;
                        // 4.2.48 断爪根因（实锤，SIGNAL-510 插入侧）：ClearObjectConn(objId, slot)
                        // 会连带清除对端反向引用（game-pf-full.il.txt IL 8383-8400）。爪先写
                        // output 连接（在目标带上留下 slot=outputToSlot 的反向引用），随后
                        // 目标带自身的 input/output 连接写入时 ClearObjectConn(belt, 同槽)
                        // 把该反向引用连同爪侧 slot0 一起清掉 → insertTarget 无从物化。
                        // 官方 WriteObjectConn 在 otherSlot==-1 时自动扫描对端 [4..11] 反向
                        // 槽区挑空闲位（beltconn-il.txt IL 0002-0086，OnBeltBuilt 即用 -1），
                        // 与对端自身 [0..3] 主连接区永不冲突。爪的 output 连接对端槽传 -1；
                        // input 侧保持蓝图原值（接收站反向区会被 8 爪+入带引用挤满，
                        // -1 溢出时 WriteObjectConn 直接早退不写连接，见 beltconn-il.txt IL_0091）。
                        bool isClawWrite = pv.item.ID == 2013;
                        if (pv.output != null && ConnTargetOk(pv.output))
                        {
                            factory.WriteObjectConn(pv.objId, pv.outputFromSlot, true, pv.output.objId, isClawWrite ? -1 : pv.outputToSlot);
                            connOut++;
                        }
                        if (pv.input != null && ConnTargetOk(pv.input))
                        {
                            factory.WriteObjectConn(pv.objId, pv.inputToSlot, false, pv.input.objId, pv.inputFromSlot);
                            connIn++;
                        }
                        // 4.2.55：虚影（objId<0）转正前的显示刷新，官方粘贴收尾同款
                        //（game-bp-paste.il.txt IL_09A2-09DD：objId<0 且 condition∈{0,2} →
                        // PostRefreshPrebuildDisplay(-objId, false)）。
                        if (pv.objId < 0 && (pv.condition == EBuildCondition.Ok || pv.condition == (EBuildCondition)2))
                            factory.PostRefreshPrebuildDisplay(-pv.objId, false);
                    }
                    if (connOut + connIn > 0)
                        BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 模块 " + (k + 1) + " 连接写入：output " + connOut + "，input " + connIn);

                    // 4.2.33 断带根因修复（第二层，实锤）：带↔带的物理接线只在实体创建那一刻发生——
                    // CreateEntityLogicComponents（AddEntityDataWithVec 内部，game-createentitylogic.il.txt
                    // IL_009D–02A1）对 isBelt 建筑 ReadObjectConn 读 0..3 四槽 → 邻居 entity→beltId →
                    // cargoTraffic.AlterBeltConnections(beltId, outputId, input0..2, false)。
                    // 本管线"先 PlaceBc/BuildFinally 建实体、后 WriteObjectConn 写连接"：创建瞬间
                    // ReadObjectConn 全空 → AlterBeltConnections 从未触发 → 每条带都是孤立的 belt
                    // 节点（蓝图数据与 objectConn 层都正确，但 CargoTraffic 层没有组网）→ 游戏内断带。
                    // 修复：连接写完后，对每个带实体把同一段接线逻辑补跑一次（空槽前移链与
                    // entity→belt 换算逐行对照 IL_00BB–02A1；ReadObjectConn 本侧 objId>0 读
                    // entityConnPool，正是上面连接循环刚写的数据）。
                    int rewiredBelts = 0;
                    CargoTraffic traffic = factory.cargoTraffic;
                    if (traffic != null && traffic.beltPool != null)
                    {
                        for (int i = 0; i < previews.Length; i++)
                        {
                            BuildPreview pv = previews[i];
                            if (pv == null || pv.item == null || pv.objId <= 0) continue;
                            if (pv.desc == null || !pv.desc.isBelt) continue;
                            if (pv.objId >= factory.entityPool.Length) continue;
                            EntityData e = factory.entityPool[pv.objId];
                            if (e.beltId <= 0 || e.beltId >= traffic.beltPool.Length) continue;

                            int n0 = 0, n1 = 0, n2 = 0, n3 = 0, os = 0;
                            bool bOut;
                            factory.ReadObjectConn(pv.objId, 0, out bOut, out n0, out os);
                            factory.ReadObjectConn(pv.objId, 1, out bOut, out n1, out os);
                            factory.ReadObjectConn(pv.objId, 2, out bOut, out n2, out os);
                            factory.ReadObjectConn(pv.objId, 3, out bOut, out n3, out os);
                            if (n0 < 0) n0 = n1;   // IL_011D–013B 空槽前移链
                            if (n1 < 0) n1 = n2;
                            if (n2 < 0) n2 = n3;
                            if (n3 < 0) n3 = 0;
                            int outputBelt = (n0 > 0 && n0 < factory.entityPool.Length) ? factory.entityPool[n0].beltId : 0;
                            int in0 = (n1 > 0 && n1 < factory.entityPool.Length) ? factory.entityPool[n1].beltId : 0;
                            int in1 = (n2 > 0 && n2 < factory.entityPool.Length) ? factory.entityPool[n2].beltId : 0;
                            int in2 = (n3 > 0 && n3 < factory.entityPool.Length) ? factory.entityPool[n3].beltId : 0;
                            if (outputBelt < 0) outputBelt = 0;
                            if (in0 < 0) in0 = 0;
                            if (in1 < 0) in1 = 0;
                            if (in2 < 0) in2 = 0;
                            traffic.AlterBeltConnections(e.beltId, outputBelt, in0, in1, in2, false);
                            rewiredBelts++;
                        }
                        if (rewiredBelts > 0)
                            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 模块 " + (k + 1) + " 带接线补跑：" + rewiredBelts + " 条 AlterBeltConnections 完成。");
                    }

                    // 4.2.49 小塔进料根因修复（实锤，exam-cmp.json 对比取证）：官方管线在
                    // 实体创建那一刻（AddEntityDataWithVec 尾部 game-createentitylogic.il.txt
                    // IL_17D7–183C）对每个新实体扫 0..15 槽 objectConn 并调
                    // ApplyEntityOutput/ApplyEntityInput；其中 ApplyPickTarget 的 station 分支
                    // （game-pf-full.il.txt IL_0061–00B0）把带 id 写进
                    // StationComponent.slots[slot].beltId（dir=Input=2, counter=0）。
                    // 本管线"先建实体后写连接"，创建瞬间连接全空 → 2103 小塔 slots.beltId
                    // 恒 0 → 带上的材料永远进不了物流塔（实测：模组环 slots beltId=0，
                    // 手摆同蓝图 beltId 正确如 492/486/480/474）。修复：连接写完后对每条
                    // 已建带扫 0..3 槽，对端是物流站时按官方口径写 slot：beltId=带 id、
                    // dir（带 output→站 = Input(2)，带 input←站 = Output(1)）、counter=0；
                    // storageIdx 不动——它已由 ApplyBldgParams 站参数正确写入（如 4/0/2/1
                    // 四路滤波分箱），照抄官方 ApplyPickTarget 的置 0 反而会破坏分箱。
                    int boundStationSlots = 0;
                    if (factory.transport != null && factory.transport.stationPool != null)
                    {
                        for (int i = 0; i < previews.Length; i++)
                        {
                            BuildPreview pv = previews[i];
                            if (pv == null || pv.item == null || pv.objId <= 0) continue;
                            if (pv.objId >= factory.entityPool.Length) continue;
                            EntityData e = factory.entityPool[pv.objId];
                            if (e.beltId <= 0) continue; // 只处理带实体
                            for (int slot = 0; slot < 4; slot++)
                            {
                                bool sbOut; int sOther, sOtherSlot;
                                factory.ReadObjectConn(pv.objId, slot, out sbOut, out sOther, out sOtherSlot);
                                if (sOther <= 0 || sOther >= factory.entityPool.Length) continue;
                                EntityData sOe = factory.entityPool[sOther];
                                if (sOe.stationId <= 0 || sOe.stationId >= factory.transport.stationPool.Length) continue;
                                StationComponent sSt = factory.transport.stationPool[sOe.stationId];
                                if (sSt == null || sSt.slots == null) continue;
                                if (sOtherSlot < 0 || sOtherSlot >= sSt.slots.Length) continue;
                                if (sSt.slots[sOtherSlot].beltId == e.beltId) continue; // 幂等：已绑定跳过
                                sSt.slots[sOtherSlot].beltId = e.beltId;
                                sSt.slots[sOtherSlot].dir = (IODir)(sbOut ? 2 : 1);
                                sSt.slots[sOtherSlot].counter = 0;
                                boundStationSlots++;
                            }
                        }
                        if (boundStationSlots > 0)
                            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 模块 " + (k + 1) + " 小塔槽位绑带：" + boundStationSlots + " 个（材料进塔根因修复）。");
                    }

                    // 4.2.45 SIGNAL-510 三轮（爪→带抓取侧）：实测 4.2.44 后 直连箱子/出带 正常，
                    // 仅 爪从带抓取 仍 510。官方对"带建好后补连爪"有专门入口：
                    // PlanetFactory.OnBeltBuilt(beltEntityId)（beltconn-il.txt IL_0580）——
                    // hash 扫 6m 内爪 → 搜最近路径点 → 写 pickOffset(=最近点-段基) → 贴爪
                    // pos/alt → GPU AlterModel → WriteObjectConn+SetInserterPickTarget。
                    // 偏移=0 的通用物化给不出正确抓取点，此处对每条摆好的带补跑官方入口。
                    int beltsBuilt2 = 0;
                    FactorySystem fsys = factory.factorySystem;
                    if (fsys != null && fsys.inserterPool != null)
                    {
                        for (int i = 0; i < previews.Length; i++)
                        {
                            BuildPreview pv = previews[i];
                            if (pv == null || pv.item == null || pv.objId <= 0) continue;
                            int beltItemId = pv.item.ID;
                            if (beltItemId < 2001 || beltItemId > 2003) continue;
                            try
                            {
                                factory.OnBeltBuilt(pv.objId);
                                beltsBuilt2++;
                            }
                            catch (Exception)
                            {
                                // 单条失败不连坐，走下面的通用物化兜底
                            }
                        }
                        if (beltsBuilt2 > 0)
                            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 模块 " + (k + 1) + " OnBeltBuilt 补跑：" + beltsBuilt2 + " 条带（爪→带抓取侧官方修复）。");
                    }

                    // 4.2.44 SIGNAL-510 二轮修复：4.2.41 调的 InserterComponent.SetPickTarget/
                    // SetInsertTarget 只设 pickTarget/typedId（game-inserter.il.txt IL_2922/3031）；
                    // 官方所有路径（OnBeltBuilt IL_0932、OnInserterBuilt、粘贴连接修复）一律走
                    // FactorySystem::SetInserterPickTarget/InsertTarget（game-factorysystem-full.il.txt
                    // IL_4898/5121）——它额外写 InserterPose.t1（目标类型标志：非带=1）、
                    // pickOffset（带目标时钳到路径内）、GPU 模型刷新。缺 t1 → 爪姿态无法计算 →
                    // 持续 SIGNAL-510。此处改调官方入口，槽位语义不变：slot0=插入侧，slot1=抓取侧。
                    // 4.2.45：OnBeltBuilt 补跑后，此处只兜底处理建筑目标（beltId<=0）的爪。
                    int clawTargets = 0;
                    if (fsys != null && fsys.inserterPool != null)
                    {
                        for (int i = 0; i < previews.Length; i++)
                        {
                            BuildPreview pv = previews[i];
                            if (pv == null || pv.item == null || pv.objId <= 0) continue;
                            if (pv.objId >= factory.entityPool.Length) continue;
                            EntityData e = factory.entityPool[pv.objId];
                            if (e.inserterId <= 0) continue;
                            if (e.inserterId >= fsys.inserterPool.Length) continue;
                            InserterComponent ic = fsys.inserterPool[e.inserterId];
                            if (ic.id != e.inserterId || ic.entityId != pv.objId) continue;

                            bool bOut; int other, oslot;
                            // 4.2.48：爪的 output 连接不固定在 slot0——WriteObjectConn 按
                            // outputFromSlot 落位（可落 slot 0/2/3），取证（DumpClawConns，
                            // 303 星 eid 73 等 14 断爪）显示插入侧连接在 slot2/3 而 slot0 空，
                            // 只扫 0/1 漏物化 → 持续 SIGNAL-510 断爪。改为 4 槽全扫，按
                            // bOut 语义物化插入/抓取两侧（仅在对应侧==0 时调用，幂等）。
                            for (int slot = 0; slot < 4; slot++)
                            {
                                factory.ReadObjectConn(pv.objId, slot, out bOut, out other, out oslot);
                                if (other <= 0 || other >= factory.entityPool.Length) continue;
                                if (bOut && ic.insertTarget == 0)
                                {
                                    fsys.SetInserterInsertTarget(e.inserterId, other, 0);
                                    clawTargets++;
                                }
                                else if (!bOut && ic.pickTarget == 0)
                                {
                                    fsys.SetInserterPickTarget(e.inserterId, other, 0);
                                    clawTargets++;
                                }
                            }
                        }
                        if (clawTargets > 0)
                            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 模块 " + (k + 1) + " 爪目标物化(官方SetInserter*Target)：" + clawTargets + " 个（SIGNAL-510 修复）。");
                    }

                    danglingClawsTotal += danglingClaws;
                    }
                    catch (Exception ex)
                    {
                        // 4.2.15 每模块隔离：一个模块异常不再连坐其余 15 个（原版 5 连炸全放弃）
                        BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 模块 " + (k + 1) + " 异常跳过：\n" + ex);
                        failed++;
                    }
                }
            }
            finally
            {
                PlanetFactory.batchBuild = false;
                RestoreSuspendedTranspilers(refreshMi, "[自动圈养黑雾]");
            }

            // 4.2.20：只要有建成/虚影成果就继续爪直连并返回成功；全无成果才算失败。
            if (built == 0 && ghosted == 0)
            {
                // 4.2.72：先分清「全点位重合（环已存在）」和「真的失败」——原来只看 built/ghosted，
                // 蓝图导入/官方骨架生成失败（failed>0）也走这里，结果打出“模块环已存在”并按成功
                // 返回 true，上层随即把 CfgCollectMode 写进 cfg、清零熔断，玩家以为建好了（场上 0 建筑）。
                if (failed > 0)
                {
                    BlueprintOffsetPlugin.LogToolboxError("[自动圈养黑雾] 模块环未建成：全部点位都失败/被跳过（failed=" + failed + "）。");
                    return false;
                }
                // 4.2.31：整环已存在（全部点位重合）不是错误——记日志并返回成功，
                // 否则连续按 5 次会误触熔断把功能停用（用户实测复现）。
                // 4.2.47：环已存在≠无事可做——旧版本摆下的爪可能仍有单侧 510（objectConn
                // 已写但 insertTarget/pickTarget 从未物化）。这里对全厂爪跑官方
                // OnInserterBuilt 修复（幂等：重读连接→距离校验→SetInserter*Target）。
                int repaired = RepairClawTargets(factory);
                BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 模块环已存在，全部点位重合跳过，本轮爪修复 " + repaired + " 个。");
                int repairedSlots0 = RepairStationSlots(factory);
                if (repairedSlots0 > 0)
                    BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 小塔槽位补绑（存量旧环）：" + repairedSlots0 + " 个（材料进塔修复）。");
                return true;
            }
            int repaired2 = RepairClawTargets(factory);
            if (repaired2 > 0)
                BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 爪连接复物化（OnInserterBuilt 官方入口）：" + repaired2 + " 个。");

            // 4.2.49b 全厂存量小塔槽位修复：旧版本管线摆下的 2103 槽位 beltId=0（objectConn
            // 数据完好但从未物化）。对全厂每条带扫 0..3 槽 objectConn，对端是物流站就按官方
            // ApplyPickTarget/ApplyInsertTarget 的 station 分支同口径补绑（幂等，已绑定跳过）。
            // 用户对旧环重跑一次本功能即可原地修复，无需拆除重摆。
            int repairedSlots = RepairStationSlots(factory);
            if (repairedSlots > 0)
                BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 小塔槽位补绑（含存量旧环）：" + repairedSlots + " 个（材料进塔修复）。");

            // 4.2.63 配送器↔箱绑定补跑：PlaceBc 先建后写连接，CreateEntityLogicComponents
            // 建实体瞬间 slot13/slot0 为空 → ConnectToDispenser 断绑且无人再补。摆完立即
            // 重放一轮（后台 300 帧轮还会再补转正时序漏网的）。
            int reboundD = RepairDispenserBindings(factory);
            if (reboundD > 0)
                BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 配送器↔箱绑定补跑：" + reboundD + " 处（基站→箱→配送器全链）。");

            // 4.2.31 实锤修复：蓝图连接已按原版粘贴口径写入（4.2.27 连接循环），绝不能再跑
            // 几何最近邻爪直连——它会覆盖爪的授权取放目标（爪臂乱指、物流断）。爪直连只适用于
            // 无连接数据的自摆布局；4.2.37 无带模块的爪链经索引重定位保留授权连接，同样跳过。
            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 蓝图连接已写入，跳过爪直连（模块环模式）。");

            // 4.2.56/4.2.57 爪侧几何兜底 + 转正期后台修复：见 RepairGhostClaws 注释。
            int geoFixed = RepairGhostClaws(factory);
            if (geoFixed > 0)
                BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 爪侧几何兜底物化（就近站/带，20m）：" + geoFixed + " 处（虚影重映射失效根因修复）。");

            // 4.2.57：缺料虚影在场时武装转正期后台修复——无人机逐个补货转正期间，爪的对端
            // （带/站）可能晚于爪本体转正，HandleObjectConnChangeWhenBuild 不会回填爪侧
            // 物化（实测 examfarm4 DumpBrokenClaws：insT=0 持续存在），Tick 里 5s 一次补修，
            // 虚影清空且连续两轮无修复后自动解除。
            if (ghosted > 0 && factory != null && factory.planet != null)
            {
                _repairFactoryPlanetId = factory.planet.id;
                _repairRoundsNoFix = 0;
            }

            BlueprintOffsetPlugin.LogToolbox("[自动圈养黑雾] 收集模块环完成：实建 " + built + "，虚影 " + ghosted + "，重合跳过 " + skipped + "，爪直连 0（蓝图连接为准），悬空爪跳过 " + danglingClawsTotal + "，放置失败 " + failed + "。");
            NotifyTip(L10n.T(
                "自动圈养黑雾：收集模块实建 " + built + "，虚影 " + ghosted + "（缺料白影待补货）",
                "Dark-fog ranch modules: " + built + " built, " + ghosted + " ghosted"));
            return true;
        }

        /// <summary>4.2.57 后台修复状态：planetId &gt; 0 时 Tick 每 300 帧对当前星球工厂跑一轮
        /// RepairGhostClaws；虚影清空且连续两轮零修复自动解除（防常驻扫描）。</summary>
        internal static int _repairFactoryPlanetId = 0;
        internal static int _repairRoundsNoFix = 0;
        internal static int _repairFrameGate = 0;

        /// <summary>4.2.56 爪侧几何兜底：实测（examdiag DumpArea + examfarm4 DumpBrokenClaws）
        /// 爪 pickTarget/insertTarget==0 持续存在——蓝图连接对端是虚影 preId（负数），一次性
        /// 物化轮按 `other <= 0 continue` 跳过；对端转正时 HandleObjectConnChangeWhenBuild 不
        /// 回填爪侧物化（insT=0 实测持续），prebuild 槽位还可能被回收复用（重映射到跨模块
        /// 100m+ 无关实体）→ 持续 SIGNAL-510（用户实测爪 510 根因）。对全厂 2013 爪做几何
        /// 兜底：pickTarget==0 → 就近 3009 物流站（20m 内，模块内唯一站）；insertTarget==0 →
        /// 就近 2001–2003 传送带（20m 内）。走官方 SetInserter*Target（写 t1/pickOffset/姿态）。
        /// 幂等：只处理 pick/insert 为 0 的爪，绝不覆盖已授权目标（4.2.31 红线）。</summary>
        internal static int RepairGhostClaws(PlanetFactory factory)
        {
            int geoFixed = 0;
            try
            {
                FactorySystem fsGeo = factory.factorySystem;
                if (fsGeo != null && fsGeo.inserterPool != null)
                {
                    // 4.2.72：循环上界取 min(游标, 池长)——建造期游标可能领先于池扩容，裸取 inserterCursor 会越界。
                    int icMax = Mathf.Min(fsGeo.inserterCursor, fsGeo.inserterPool.Length);
                    for (int icIdx = 1; icIdx < icMax; icIdx++)
                    {
                        InserterComponent icGeo = fsGeo.inserterPool[icIdx];
                        if (icGeo.id != icIdx) continue;
                        int entId = icGeo.entityId;
                        if (entId <= 0 || entId >= factory.entityPool.Length) continue;
                        EntityData edGeo = factory.entityPool[entId];
                        if (edGeo.id != entId || edGeo.inserterId != icIdx || edGeo.protoId != 2013) continue;
                        bool needPick = icGeo.pickTarget == 0;
                        bool needInsert = icGeo.insertTarget == 0;
                        // 4.2.58 孤儿爪纠偏：插入端为 0（双端曾丢失）且拾取端被旧兜底指到了 3009 站
                        // —— 配送器全收集环里没有"站→站"爪，拾取端按 2101 采矿机重指。
                        if (needInsert && !needPick && icGeo.pickTarget > 0 && icGeo.pickTarget < factory.entityPool.Length)
                        {
                            EntityData pt = factory.entityPool[icGeo.pickTarget];
                            if (pt.id == icGeo.pickTarget && pt.protoId == 3009) needPick = true;
                        }
                        if (!needPick && !needInsert) continue;
                        UnityEngine.Vector3 cpos = edGeo.pos;
                        // 4.2.58 配送器全收集环的爪语义（蓝图实证 claw_gap_newA.py）：
                        // 100 只 pick=2101 采矿机 → insert=3009 配送站；28 只接 2002 带。
                        // 旧兜底 pick=最近站 / insert=只认带 → 4 只双端丢失的爪被指错方向永远修不上。
                        // 4.2.72 兜底半径收到文档声明的 20 m（sqrMagnitude 400）：原来是 1600f = 40 m，
                        // 而整环 16 模块的相邻 3009 站中心距只有 ~29.5 m，40 m 会把断端爪直接接到
                        // 隔壁模块的站/带上 → 货物跨模块串流，比留 0 更难排查（也违背“绝不覆盖已授权目标”）。
                        int bestPick = 0; float bestPickD = 400f; // 20m^2
                        int bestPickBelt = 0; float bestPickBeltD = 400f;
                        int bestInsert = 0; float bestInsertD = 400f;
                        int bestInsertBelt = 0; float bestInsertBeltD = 400f;
                        int bestStationPick = 0; float bestStationPickD = 400f;
                        for (int ent2 = 1; ent2 < factory.entityCursor; ent2++)
                        {
                            EntityData ed2 = factory.entityPool[ent2];
                            if (ed2.id != ent2) continue;
                            int p2 = ed2.protoId;
                            bool isStation = p2 == 3009;
                            bool isBelt = p2 == 2001 || p2 == 2002 || p2 == 2003;
                            bool isMiner = p2 == 2101;
                            if (!isStation && !isBelt && !isMiner) continue;
                            float d2 = (ed2.pos - cpos).sqrMagnitude;
                            if (needPick && isMiner && d2 < bestPickD) { bestPickD = d2; bestPick = ent2; }
                            if (needPick && isBelt && d2 < bestPickBeltD) { bestPickBeltD = d2; bestPickBelt = ent2; }
                            if (needPick && isStation && d2 < bestStationPickD) { bestStationPickD = d2; bestStationPick = ent2; }
                            if (needInsert && isStation && d2 < bestInsertD) { bestInsertD = d2; bestInsert = ent2; }
                            if (needInsert && isBelt && d2 < bestInsertBeltD) { bestInsertBeltD = d2; bestInsertBelt = ent2; }
                        }
                        // pick 端优先级：2101 采矿机 > 2002 带 > 3009 站（配送器环爪 96% 从采矿机抓）
                        int pickChoice = bestPick != 0 ? bestPick : (bestPickBelt != 0 ? bestPickBelt : bestStationPick);
                        if (needPick && pickChoice > 0)
                        {
                            fsGeo.SetInserterPickTarget(icIdx, pickChoice, 0);
                            geoFixed++;
                        }
                        // insert 端优先级：3009 配送站 > 2002 带
                        int insChoice = bestInsert != 0 ? bestInsert : bestInsertBelt;
                        if (needInsert && insChoice > 0)
                        {
                            fsGeo.SetInserterInsertTarget(icIdx, insChoice, 0);
                            geoFixed++;
                        }
                    }
                }
            }
            catch (Exception exGeo)
            {
                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 爪侧几何兜底异常（不连坐）：\n" + exGeo.Message);
            }
            return geoFixed;
        }

        /// <summary>4.2.60 储物链修复轮状态（Tick 每 300 帧一查，独立于爪修复轮）。</summary>
        internal static int _storageFrameGate = 0;

        /// <summary>4.2.72：后台修复轮连续异常次数（异常不再被空 catch 吞掉，超限自动停轮并写 Error 日志）。</summary>
        internal static int _storageRecoveries = 0;

        /// <summary>4.2.70 用户验收后关闭：连续 6 轮零修复且无虚影 → int.MaxValue（彻底关闭，帧门永不再过）；
        /// 实体/虚影数量任一变化（新建/拆除/虚影补货）→ 自动重开 300 快档；建造未完（仍有虚影）只降到 1800 节能档。
        /// 签名=entityCursor*1000003+prebuildCursor，检测在帧门之外，关闭状态也能触发重开。</summary>
        internal static int _storageGateInterval = 300;
        internal static int _storageRoundsIdle = 0;
        internal static int _storageSigLast = -1;

        /// <summary>4.2.72 星球维度：后台修复轮的静态门状态必须绑定“当前是哪颗星球的工厂”。
        /// 之前只有 int 游标签名、没有星球标识，换星球/读档后：
        /// ① 新工厂游标恰好等于旧签名 → 认为“没场景变化”，而 _storageGateInterval 仍是上个存档收敛后的
        ///    int.MaxValue → 本存档内后台修复彻底不跑；② 上一颗星球的门时间戳会拖住新星球的首轮修复。
        /// 这里统一记星球 id，星球一变就把整套门状态复位。</summary>
        internal static int _storagePlanetId = -1;

        /// <summary>4.2.72：星球切换/读档 → 复位后台修复轮的全部门状态（签名、帧门、档位、心跳、配送器节流表）。</summary>
        internal static void ResetRepairGatesForPlanet(int planetId)
        {
            if (_storagePlanetId == planetId) { return; }
            _storagePlanetId = planetId;
            _storageFrameGate = 0;
            _storageGateInterval = 300;
            _storageRoundsIdle = 0;
            _storageSigLast = -1;
            _dispHbFrame = 0;
            _storageRecoveries = 0;
            _lastDispTrafficRefresh.Clear();   // 实体 id 会跨星球/销毁被复用，旧时间戳会把新配送器节流到 30s~10min
            _lastDispNoPairRetry.Clear();
        }

        /// <summary>4.2.60 战场分析基站→储物箱链修复（用户实测：基站上的大型储物箱无法从基站传入）。
        /// 官方机制（dump IL 实证）：玩家把储物箱摆到基站上时 BuildTool 吸附产生 objectConn
        /// slot15(源→箱)/slot14(反向)（PlanetFactory::WriteObjectConn 双向写入），随后
        /// PlanetFactory::ApplyInsertTarget → FactoryStorage::SetStorageNext(srcStorageId,dstStorageId)
        /// → ArrangeStorageConns(entityId) 沿 slot14/15 链物化 StorageComponent.previous/next/
        /// bottom/top + FindConnRefs；基站收货 AutoPickTrash 沿 StorageComponent.next 链逐箱塞。
        /// 模组环场景下基站/箱先后为虚影、转正时机交错，BuildFinally 时 ApplyInsertTarget 读到
        /// 的对端还没有 storageId → 链永远不建（与 4.2.27 断带/4.2.49 小塔槽位同根因）。
        /// 修复：对全厂孤儿箱（2101/2102/2106，next/previous 全 0）找脚下基站（3009 且
        /// battleBaseId&gt;0，同格吸附范围），按官方口径 WriteObjectConn(tail,15,true,box,14) +
        /// SetStorageNext(tailStorageId,boxStorageId) 重建链（幂等，已链箱跳过）。
        /// conn 方向（arrange-storage-conns.il.txt 实证）：上游.slot15(output,isOutput=true) →
        /// 下游.slot14(input)；WriteObjectConn 双向写入镜像。多箱叠加时接到链尾（沿 next 走到
        /// tail 再挂），保持官方链形。
        /// 4.2.62：旧版两处硬错（diag 实测 storProto={"2101":480,"2102":64,"3009":64} 佐证）：
        /// ①120/1121 是氕/重氢（物品！储物建筑是 2101 小箱/2102 大箱/2106 储液罐）；
        /// ②基站是 3009（battleBaseId&gt;0），2107 配送器 battleBase 恒 0。另 slot14/15 写反了
        /// （14 是输入侧、15 是输出侧）。三错叠加导致全厂 0 匹配、链从未建立。</summary>
        internal static int RepairStorageChains(PlanetFactory factory)
        {
            int linked = 0;
            try
            {
                FactoryStorage fs = factory.factoryStorage;
                if (fs == null || fs.storagePool == null) return 0;
                EntityData[] ents = factory.entityPool;
                if (ents == null) return 0;
                for (int e = 1; e < factory.entityCursor; e++)
                {
                    EntityData box = ents[e];
                    if (box.id != e) continue;
                    int proto = box.protoId;
                    if (proto != 2101 && proto != 2102 && proto != 2106) continue; // 只认储物容器（小箱/大箱/储液罐）
                    if (box.storageId <= 0) continue;
                    StorageComponent boxSc = fs.storagePool[box.storageId];
                    if (boxSc == null || boxSc.id != box.storageId) continue;
                    if (boxSc.next != 0 || boxSc.previous != 0) continue; // 已链接（或官方已排布）
                    // 找脚下基站：同位置吸附（基站 5x5 格，箱在其上表面）——横向 <6m、
                    // 沿行星法线方向抬高 1~12m。法线 = normalize(base.pos) 用箱自身位置近似。
                    UnityEngine.Vector3 boxPos = box.pos;
                    UnityEngine.Vector3 up = boxPos.normalized;
                    int baseEnt = 0;
                    for (int b = 1; b < factory.entityCursor; b++)
                    {
                        EntityData be = ents[b];
                        if (be.id != b || be.protoId != 3009) continue;    // 3009 战场分析基站（battleBaseId>0）
                        if (be.battleBaseId <= 0 || be.storageId <= 0) continue;
                        UnityEngine.Vector3 r = boxPos - be.pos;
                        float vert = UnityEngine.Vector3.Dot(r, up);
                        if (vert < 0.5f || vert > 12f) continue;          // 必须在基站上方
                        UnityEngine.Vector3 horiz = r - up * vert;
                        if (horiz.sqrMagnitude > 36f) continue;           // 6m 横向容差
                        baseEnt = b;
                        break;
                    }
                    if (baseEnt == 0) continue;
                    // 找基站储物链的链尾（官方允许 base→box1→box2 串接）：沿 next（storageId）走（防环，最多 8 跳）
                    int tailEnt = baseEnt;
                    for (int hop = 0; hop < 8; hop++)
                    {
                        EntityData te = ents[tailEnt];
                        if (te.id != tailEnt || te.storageId <= 0) break;
                        StorageComponent tsc = fs.storagePool[te.storageId];
                        if (tsc == null || tsc.next == 0) break;
                        StorageComponent nsc = fs.storagePool[tsc.next];
                        if (nsc == null || nsc.id != tsc.next) break;
                        int nextEnt = nsc.entityId;
                        if (nextEnt <= 0 || nextEnt >= factory.entityCursor) break;
                        tailEnt = nextEnt;
                    }
                    if (tailEnt == e) continue;                            // 防御：不得自连
                    EntityData tailEd = ents[tailEnt];
                    if (tailEd.storageId <= 0 || box.storageId <= 0) continue;
                    // 官方口径：双向 objectConn（上游.slot15 输出侧 → 箱.slot14 输入侧）+ 物化
                    factory.WriteObjectConn(tailEnt, 15, true, e, 14);
                    fs.SetStorageNext(tailEd.storageId, box.storageId);
                    linked++;
                }
            }
            catch (Exception exSt)
            {
                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 储物链修复异常（不连坐）：\n" + exSt.Message);
            }
            return linked;
        }

        /// 4.2.65：配送器 id → 上次补放 RefreshDispenserTraffic 的帧号（防风暴）。
        private static readonly System.Collections.Generic.Dictionary<int, int> _lastDispTrafficRefresh
            = new System.Collections.Generic.Dictionary<int, int>();

        /// 4.2.68：配送器 id → 上次"配对为 0 重试"的帧号。真实断绑修复仍走 1800 帧门；
        /// 纯 pairCount==0（全星球无 Demand 对端，机制性空转）的重试拉长到 36000 帧（~10min）——
        /// 玩家日后补摆 Demand 时官方自身会触发全池重匹配，本重试只是兜底。
        private static readonly System.Collections.Generic.Dictionary<int, int> _lastDispNoPairRetry
            = new System.Collections.Generic.Dictionary<int, int>();

        /// 4.2.66：配送器心跳日志的帧号门（每 ~1800 帧 = 30s 一行，无条件打）。
        /// 4.2.67 修正：初值 int.MinValue 会在 frameCount - MinValue 时整型溢出为负，
        /// 门永远不开（用户实测无心跳行）→ 改 0（会话开始 ~30s 内必打第一行）。
        internal static int _dispHbFrame = 0;

        /// <summary>4.2.66 配送器状态心跳（无条件打印，把"静默"变成可诊断）：
        /// 总数 / 已绑定 / 绑定健康(取货快照) / 零配对 / 配对Σ / 模式统计 / 箱内物品Σ。
        /// 4.2.67 增强：健康判据分项计数（哪一项不满足直接可读），并打印首个
        /// 不健康配送器的完整现场（id/box storageId/dc.storageId/storage null/
        /// 快照 null/pairCount/mode/slot13 指向），一次心跳定位断点。</summary>
        internal static void DumpDispenserStatus(PlanetFactory factory)
        {
            try
            {
                if (factory == null || factory.transport == null || factory.transport.dispenserPool == null) return;
                PlanetTransport pt = factory.transport;
                int dispTotal = 0, bound = 0, healthy = 0, zeroPairs = 0, pairsSum = 0, modeAll = 0;
                int badSid = 0, badStore = 0, badSnap = 0;
                long goodsSum = 0; int goodsBoxes = 0;
                string firstBad = null;
                DispenserComponent[] dp = pt.dispenserPool;
                EntityData[] ents = factory.entityPool;
                for (int d = 1; d < pt.dispenserCursor; d++)
                {
                    DispenserComponent dc = dp[d];
                    if (dc == null || dc.id != d) continue;
                    dispTotal++;
                    if (dc.storageId > 0) bound++;
                    bool ok = true;
                    if (dc.storageId <= 0) { badSid++; ok = false; }
                    if (dc.storage == null || dc.storage.id != dc.storageId) { badStore++; ok = false; }
                    if (dc.pickStorageSearchStart == null) { badSnap++; ok = false; }
                    if (ok) healthy++;
                    if (dc.pairCount <= 0) { zeroPairs++; continue; }
                    pairsSum += dc.pairCount;
                    if ((int)dc.storageMode == 1) modeAll++;
                    try
                    {
                        if (dc.storage != null && dc.storage.grids != null)
                        {
                            long boxSum = 0;
                            var grids = dc.storage.grids;
                            for (int g = 0; g < grids.Length; g++)
                            {
                                if (grids[g].itemId > 0 && grids[g].count > 0) boxSum += grids[g].count;
                            }
                            if (boxSum > 0) { goodsSum += boxSum; goodsBoxes++; }
                        }
                    }
                    catch { }
                }
                // 首个不健康配送器的完整现场（4.2.67）
                if (firstBad == null)
                {
                    for (int e = 1; e < factory.entityCursor && firstBad == null; e++)
                    {
                        EntityData ed = ents[e];
                        if (ed.id != e || ed.dispenserId <= 0 || ed.protoId != 2107) continue;
                        DispenserComponent dcf = (ed.dispenserId < pt.dispenserCursor) ? pt.dispenserPool[ed.dispenserId] : null;
                        if (dcf == null || dcf.id != ed.dispenserId) continue;
                        if (dcf.storageId > 0 && dcf.storage != null && dcf.storage.id == dcf.storageId && dcf.pickStorageSearchStart != null) continue;
                        bool oOut; int o = 0, os = 0;
                        factory.ReadObjectConn(e, 0, out oOut, out o, out os);
                        firstBad = string.Format(
                            "eid={0} did={1} dc.storageId={2} storage={3} 快照={4} pairCount={5} mode={6} slot0→eid{7} 对端storageId={8}",
                            e, ed.dispenserId, dcf.storageId, dcf.storage == null ? "null" : (dcf.storage.id == dcf.storageId ? "ok" : "id错"),
                            dcf.pickStorageSearchStart == null ? "null" : "ok", dcf.pairCount, (int)dcf.storageMode, o,
                            (o > 0 && o < factory.entityCursor && ents[o].id == o) ? ents[o].storageId.ToString() : "-");
                    }
                }
                BlueprintOffsetPlugin.LogToolbox(string.Format(
                    "[自动圈养黑雾] 4.2.67 心跳：配送器 {0} 台 · 已绑箱 {1} · 健康 {2}（缺storageId {3}／storage断 {4}／快照null {5}） · 零配对 {6} · 配对Σ {7}（全收 {8}） · 箱货Σ {9}（{10} 箱有货）{11}",
                    dispTotal, bound, healthy, badSid, badStore, badSnap, zeroPairs, pairsSum, modeAll, goodsSum, goodsBoxes,
                    firstBad == null ? "" : "\n  首个不健康：" + firstBad));
            }
            catch (Exception exS)
            {
                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 心跳异常：" + exS.Message);
            }
        }

        /// <summary>4.2.63 配送器↔储物箱绑定补跑（用户 m12573 实测：农场配送器全物品收集模式下，
        /// 分析基站上的大型储物箱无法从基站传入——基站→箱链 4.2.62 已修，配送器侧仍断）。
        /// 官方机制（dump IL 实证，game-pf-full.il.txt:2786/3816）：配送器(2107)与储物箱
        /// (2101/2102/2106)成对吸附产生 objectConn **箱.slot13 ↔ 配送器.slot0**；
        /// PlanetFactory::CreateEntityLogicComponents 在建实体瞬间读该连接调
        /// PlanetTransport::ConnectToDispenser(dispenserId, storageId) 物化
        /// dispenserPool[did].storageId/.storage。模组环场景"先建后写连接"：建箱/建配送器
        /// 瞬间 slot13/slot0 连接尚未写入（或对端还没 storageId）→ ConnectToDispenser
        /// 兜底 0，此后无人再补（与断带/爪510/储物链同根因）。
        /// 修复（两口径幂等重放，每 300 帧一轮）：
        /// ①箱侧：storageId&gt;0 的实体若 slot13 连接指向配送器且 dc.storageId≠本箱 sid
        ///   → ConnectToDispenser(对端did, 本sid)；若 slot13 无连接但脚下（同格吸附范围）
        ///   有配送器 → 先 WriteObjectConn 补连接再重放；
        /// ②配送器侧：dispenserId&gt;0 的实体若 dc.storageId&lt;=0 且 slot0 连接指向箱
        ///   → ConnectToDispenser(本did, 对端sid)。
        /// 官方 Import（game-pt-full.il.txt:727）同函数幂等重放佐证安全性。
        /// 4.2.64（用户 m13553 实测"绑定了但显示物品0，箱子满也不动"）：根因深挖
        /// （dispensercomponent-full.il.txt）：配送器取货/入库不走 dc.storage 而走
        /// **search-start 引用快照**——PickFromStoragePrecalc 首行
        /// `if (pickStorageSearchStart == null) return 0`；ConnectToDispenser 尾部
        /// ResetSearchStart→ResetPickSearchStart 把 pickStorageSearchStart 钉死为
        /// **当时的** storage.bottomStorage 引用。模组场景绑定常发生在储物链
        /// （RepairStorageChains→ArrangeStorageConns 物化 bottomStorage）之前：
        /// 绑定成功（storageId/storage 字段对）但 bottomStorage 尚 null →
        /// pickStorageSearchStart=null → 配送器永远显示/取到 0。此后链物化，无人重放
        /// → 卡死。修复：健康判据加 pick/insert search-start 快照校验，链物化后下一轮
        /// （300 帧）自动重放 ConnectToDispenser 重钉快照（幂等，官方 Import 同口径）。
        /// 4.2.65（用户 m13630/m13721"还是不同步、配送器不工作"按 IL 直接修）：
        /// 官方 BuildingParameters::ApplyPrebuildParametersToEntity（IL_104A-10E4）与
        /// PasteToFactoryObject（bp-params-paste.il.txt L1707-1771）在参数应用后都会调
        /// PlanetTransport::RefreshDispenserTraffic(id)——**配送器的配对(pairs)与快递
        /// 机舰队(couriers)只在该函数里建立**（ClearPairs→player 对→storage 互配→
        /// OnRematchPairs 重建 courier→事件广播）。模组场景里 ApplyPrebuildParameters
        /// 的 RefreshDispenserTraffic 常在 dc.storage 绑定物化之前就跑（或绑定后断再修）
        /// → pairCount=0 → InternalTick 主逻辑整段跳过 → 配送器不工作、窗口 0 物品。
        /// 修复：本轮每修好一个配送器绑定，就补放一次官方 RefreshDispenserTraffic(did)
        /// （幂等重匹配，官方粘贴/参数应用同口径），让 pairs/couriers 在健康绑定之后
        /// 重建。为避免每轮风暴：健康(判据过)但 pairCount==0 且 storageMode==1 的
        /// 配送器也补放一次（幂等，建满后下一轮自然不再触发）。</summary>
        internal static int RepairDispenserBindings(PlanetFactory factory)
        {
            int fixedNow = 0;
            int fixedA = 0, fixedB = 0, fixedC = 0; // 4.2.68：①a已连重放/①b补slot13/②配送器侧 分支埋点
            int trafficRefreshed = 0;
            // 4.2.65：待补放 RefreshDispenserTraffic 的配送器 id（去重）。
            var refreshIds = new System.Collections.Generic.HashSet<int>();
            try
            {
                EntityData[] ents = factory.entityPool;
                if (ents == null) return 0;
                PlanetTransport pt = factory.transport;
                if (pt == null || pt.dispenserPool == null) return 0;
                int dispMax = pt.dispenserCursor;
                // 4.2.64 健康判据：字段绑定对 + 取货/入库 search-start 快照非空。
                // 任一不满足 → 重放 ConnectToDispenser（幂等，同时重钉快照）。
                // 注意：链未物化时重放后快照仍 null（bottomStorage 尚无）→ 判据保持
                // false，下一轮链物化后自然补上，不会提前放弃。
                for (int e = 1; e < factory.entityCursor; e++)
                {
                    EntityData ed = ents[e];
                    if (ed.id != e) continue;
                    // ---- ① 箱侧：slot13 指向配送器（官方 CreateEntityLogicComponents 口径） ----
                    if (ed.storageId > 0 && (ed.protoId == 2101 || ed.protoId == 2102 || ed.protoId == 2106))
                    {
                        bool otherOut;
                        int other = 0, oslot = 0;
                        factory.ReadObjectConn(e, 13, out otherOut, out other, out oslot);
                        if (other > 0 && other < factory.entityCursor && ents[other].id == other)
                        {
                            int did = ents[other].dispenserId;
                            if (did > 0 && did < dispMax)
                            {
                                DispenserComponent dc = pt.dispenserPool[did];
                                if (dc != null && dc.id == did
                                    && (dc.storageId != ed.storageId || dc.storage == null
                                        || dc.storage.id != ed.storageId
                                        || dc.pickStorageSearchStart == null))
                                {
                                    pt.ConnectToDispenser(did, ed.storageId);
                                    refreshIds.Add(did);
                                    // 4.2.68：重放后复检——快照仍 null 的（链式箱/底箱不在本 dc 的取货
                                    // 路径上，官方 ConnectToDispenser 本就不写快照）不算修复，否则
                                    // 收敛计数永远清零，节能档永远进不去（实测 36 处/轮不收敛根因）。
                                    DispenserComponent dcA = pt.dispenserPool[did];
                                    if (dcA != null && dcA.id == did && dcA.storageId == ed.storageId
                                        && dcA.storage != null && dcA.storage.id == ed.storageId
                                        && dcA.pickStorageSearchStart != null)
                                    {
                                        fixedA++;
                                    }
                                }
                            }
                        }
                        else
                        {
                            // slot13 空连接：找脚下配送器（2107，横向 &lt;6m、法线方向 0.5~12m）补连接。
                            // 4.2.68：只认"真正空闲"的配送器——dc 已绑到别的箱（storageId 异于本箱）
                            // 或其 slot0 已指向别的实体 → 跳过继续找（不抢、不劫持、不空转）。
                            // 实测 36 处/轮不收敛全来自 ①-b 抓到邻站/邻箱的配送器：连接被官方
                            // 每轮清掉再重写，白烧 CPU 还可能错绑。基站链上的箱本就不该配配送器。
                            UnityEngine.Vector3 pos = ed.pos;
                            for (int d = 1; d < factory.entityCursor; d++)
                            {
                                EntityData de = ents[d];
                                if (de.id != d || de.protoId != 2107 || de.dispenserId <= 0) continue;
                                UnityEngine.Vector3 r = pos - de.pos;
                                if (r.sqrMagnitude > 100f) continue;              // 10m 吸附容差（贴装在箱任意侧）
                                int did2 = de.dispenserId;
                                if (did2 >= dispMax) continue;
                                DispenserComponent dc2 = pt.dispenserPool[did2];
                                if (dc2 == null || dc2.id != did2) continue;
                                if (dc2.storageId > 0 && dc2.storageId != ed.storageId) continue; // 已绑别的箱：不抢
                                bool otherOutD; int otherD = 0, oslotD = 0;
                                factory.ReadObjectConn(d, 0, out otherOutD, out otherD, out oslotD);
                                if (otherD > 0 && otherD != e) continue;           // slot0 指向别的实体：不抢
                                factory.WriteObjectConn(e, 13, false, d, 0);
                                if (dc2.storageId != ed.storageId || dc2.storage == null
                                    || dc2.storage.id != ed.storageId
                                    || dc2.pickStorageSearchStart == null)
                                {
                                    pt.ConnectToDispenser(did2, ed.storageId);
                                    refreshIds.Add(did2);
                                }
                                fixedB++; // ①-b：slot13 空连接被补上（真实写入）
                                break;
                            }
                        }
                        continue;
                    }
                    // ---- ② 配送器侧：slot0 指向箱且 dc.storageId 断绑 ----
                    if (ed.dispenserId > 0 && ed.protoId == 2107)
                    {
                        // 4.2.72：同方法 ① 分支校验了 dispMax，这里漏了——存档回滚/池重排后
                        // entityPool 残留的 dispenserId 可能超过池长，裸索引会抛 IndexOutOfRange，
                        // 被外层 catch 吞掉后整轮 A/B/C 修复全部中止。
                        if (ed.dispenserId >= pt.dispenserPool.Length) continue;
                        DispenserComponent dcS = pt.dispenserPool[ed.dispenserId];
                        if (dcS == null || dcS.id != ed.dispenserId) continue;
                        bool otherOut2;
                        int other2 = 0, oslot2 = 0;
                        factory.ReadObjectConn(e, 0, out otherOut2, out other2, out oslot2);
                        if (other2 > 0 && other2 < factory.entityCursor && ents[other2].id == other2
                            && ents[other2].storageId > 0)
                        {
                            int sid2 = ents[other2].storageId;
                            if (dcS.storageId != sid2 || dcS.storage == null || dcS.storage.id != sid2
                                || dcS.pickStorageSearchStart == null)
                            {
                                pt.ConnectToDispenser(ed.dispenserId, sid2);
                                refreshIds.Add(ed.dispenserId);
                                // 4.2.68：重放后复检才算修复（同 ①，防收敛计数被空转清零）。
                                DispenserComponent dcC = pt.dispenserPool[ed.dispenserId];
                                if (dcC != null && dcC.id == ed.dispenserId && dcC.storageId == sid2
                                    && dcC.storage != null && dcC.storage.id == sid2
                                    && dcC.pickStorageSearchStart != null)
                                {
                                    fixedC++;
                                }
                            }
                        }
                        // 4.2.65：绑定健康但配对从未建立（ApplyPrebuildParameters 的
                        // RefreshDispenserTraffic 跑早了/没跑）→ 补放官方重匹配。
                        // 4.2.68：pairCount==0 多为"全星球无 Demand 对端"（黑雾材料等），
                        // 每 5s 全池重匹配是纯空转 → 拉长到 ~10min 一次兜底即可；
                        // 玩家日后补摆 Demand 时官方自身会重匹配，无需本侧高频盯守。
                        if (dcS.pairCount == 0 && (int)dcS.storageMode == 1)
                        {
                            int lastNoPair;
                            if (!_lastDispNoPairRetry.TryGetValue(e, out lastNoPair)
                                || Time.frameCount - lastNoPair >= 36000)
                            {
                                _lastDispNoPairRetry[e] = Time.frameCount;
                                refreshIds.Add(ed.dispenserId);
                            }
                        }
                    }
                }
                // 4.2.65：统一补放官方 RefreshDispenserTraffic（幂等；官方粘贴/
                // 参数应用尾部同款调用），重建 pairs/couriers。防风暴：同一台
                // 至少间隔 1800 帧（~30s）才再补放（pairs 一直为 0 的边缘配置
                // 不会每 5s 全池重匹配）。
                foreach (int didR in refreshIds)
                {
                    if (didR > 0 && didR < pt.dispenserCursor && pt.dispenserPool[didR] != null
                        && pt.dispenserPool[didR].id == didR)
                    {
                        int last;
                        if (_lastDispTrafficRefresh.TryGetValue(didR, out last)
                            && Time.frameCount - last < 1800)
                        {
                            continue;
                        }
                        _lastDispTrafficRefresh[didR] = Time.frameCount;
                        pt.RefreshDispenserTraffic(didR);
                        trafficRefreshed++;
                    }
                }
            }
            catch (Exception exD)
            {
                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 配送器绑定修复异常（不连坐）：\n" + exD.Message);
            }
            // 4.2.68：分支埋点——定位不收敛的空转来源（①a=已连重放 / ①b=补slot13 / ②=配送器侧）。
            fixedNow = fixedA + fixedB + fixedC;
            if (fixedNow > 0 || trafficRefreshed > 0)
            {
                BlueprintOffsetPlugin.LogToolboxWarning(string.Format(
                    "[自动圈养黑雾] 配送器↔箱绑定修复（后台轮）：{0} 处（①a重放 {1}／①b补槽 {2}／②配送器侧 {3}）。",
                    fixedNow, fixedA, fixedB, fixedC));
            }
            return fixedNow;
        }

        /// <summary>4.2.27 连接目标有效性：原版粘贴口径（game-bp-paste.il.txt IL_063F/06B0/0744/0755）——
        /// 对端 preview.condition==Ok(0) 或 ==2 才写连接，且对端必须已建成（objId&gt;0）。</summary>
        private static bool ConnTargetOk(BuildPreview target)
        {
            // 4.2.55：官方口径（game-bp-paste.il.txt IL_06B0/IL_0744）——目标 objId 判"非零"
            // 而非"大于零"：虚影目标 objId=-preId（负）同样写连接（WriteObjectConn 负 id 走
            // prebuildConnPool），玩家补货转正时 HandleObjectConnChangeWhenBuild 自动重映射。
            // 旧版 <=0 剔除虚影目标 → 实建/虚影混摆时链路在虚影处截断（断带/爪 510 根因之一）。
            if (target == null || target.objId == 0) return false;
            int cond = (int)target.condition;
            return cond == 0 || cond == 2;
        }

        /// <summary>4.2.24 挂起的第三方补丁（owner → 类型+MethodInfo 列表），Restore 后置 null。</summary>
        private static List<KeyValuePair<string, List<KeyValuePair<HarmonyLib.HarmonyPatchType, System.Reflection.MethodInfo>>>> _suspendedPatches;

        /// <summary>
        /// 4.2.24：临时卸下目标方法上非本模组的**全部类型** Harmony 补丁（Prefix/Postfix/
        /// Transpiler/Finalizer 全收）。4.2.21 只卸 Transpiler 是错的：HarmonyX 把打了
        /// Prefix/Postfix 的方法重编译为 DMD（IL 整体重排），残留 Postfix/Finalizer 一则自身
        /// 可能 NRE（我们的 41 座建筑子集实测 n=1 就炸、原版 IL 无可达故障点），二则使堆栈
        /// IL 偏移对不上原版（0D0E 不在指令边界、4.2.21→22 卸转译器后漂移 0D0D→0D0E 全吻合）。
        /// owner 含 DSPBlueprintOffset 的自家补丁（TropicFree 后缀）不动。日志打印卸载前后
        /// 补丁清单以便验证。
        /// </summary>
        private static void SuspendForeignTranspilers(System.Reflection.MethodInfo target, string tag)
        {
            _suspendedPatches = null;
            if (target == null) return;
            // 4.2.72：本次真正卸掉成功的 owner 列表（异常时用它精确回滚）
            var done = new List<KeyValuePair<string, List<KeyValuePair<HarmonyLib.HarmonyPatchType, System.Reflection.MethodInfo>>>>();
            try
            {
                HarmonyLib.Patches info = HarmonyLib.Harmony.GetPatchInfo(target);
                if (info == null) return;
                var suspend = new List<KeyValuePair<string, List<KeyValuePair<HarmonyLib.HarmonyPatchType, System.Reflection.MethodInfo>>>>();
                var names = new List<string>();
                var byOwner = new System.Collections.Generic.Dictionary<string, List<KeyValuePair<HarmonyLib.HarmonyPatchType, System.Reflection.MethodInfo>>>();
                var groups = new[]
                {
                    new KeyValuePair<HarmonyLib.HarmonyPatchType, System.Collections.Generic.IEnumerable<HarmonyLib.Patch>>(HarmonyLib.HarmonyPatchType.Prefix, info.Prefixes),
                    new KeyValuePair<HarmonyLib.HarmonyPatchType, System.Collections.Generic.IEnumerable<HarmonyLib.Patch>>(HarmonyLib.HarmonyPatchType.Postfix, info.Postfixes),
                    new KeyValuePair<HarmonyLib.HarmonyPatchType, System.Collections.Generic.IEnumerable<HarmonyLib.Patch>>(HarmonyLib.HarmonyPatchType.Transpiler, info.Transpilers),
                    new KeyValuePair<HarmonyLib.HarmonyPatchType, System.Collections.Generic.IEnumerable<HarmonyLib.Patch>>(HarmonyLib.HarmonyPatchType.Finalizer, info.Finalizers),
                };
                foreach (var grp in groups)
                {
                    if (grp.Value == null) continue;
                    foreach (HarmonyLib.Patch p in grp.Value)
                    {
                        string owner = p.owner ?? "";
                        if (owner.IndexOf("DSPBlueprintOffset", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (!byOwner.TryGetValue(owner, out var list))
                        {
                            list = new List<KeyValuePair<HarmonyLib.HarmonyPatchType, System.Reflection.MethodInfo>>();
                            byOwner[owner] = list;
                            suspend.Add(new KeyValuePair<string, List<KeyValuePair<HarmonyLib.HarmonyPatchType, System.Reflection.MethodInfo>>>(owner, list));
                        }
                        if (p.PatchMethod != null) list.Add(new KeyValuePair<HarmonyLib.HarmonyPatchType, System.Reflection.MethodInfo>(grp.Key, p.PatchMethod));
                        names.Add(grp.Key + ":" + owner + "#" + (p.PatchMethod != null ? p.PatchMethod.Name : "?"));
                    }
                }
                if (suspend.Count == 0)
                {
                    BlueprintOffsetPlugin.LogToolbox(tag + " RefreshBuildPreview 上无第三方补丁（前" +
                        (info.Prefixes?.Count ?? 0) + "/" + (info.Postfixes?.Count ?? 0) + "/" + (info.Transpilers?.Count ?? 0) + "/" + (info.Finalizers?.Count ?? 0) + "）");
                    return;
                }
                foreach (var kv in suspend)
                {
                    var h = new HarmonyLib.Harmony(kv.Key);
                    try
                    {
                        foreach (var pt in kv.Value)
                            h.Unpatch(target, pt.Key, kv.Key);
                        done.Add(kv);            // 4.2.72：卸一个记一个（原来最后才赋登记表，
                                                 // 中途抛异常会让“已卸掉的补丁”失去登记、永不恢复）
                    }
                    catch (Exception exOne)
                    {
                        BlueprintOffsetPlugin.LogToolboxError(tag + " 挂起第三方补丁 " + kv.Key + " 失败，回滚已卸部分：" + exOne.Message);
                        RestorePatchList(target, done, tag);   // 回滚：把已经真卸掉的立刻装回去
                        _suspendedPatches = null;
                        return;
                    }
                }
                _suspendedPatches = suspend;
                HarmonyLib.Patches after = HarmonyLib.Harmony.GetPatchInfo(target);
                BlueprintOffsetPlugin.LogToolbox(tag + " 已挂起第三方 RefreshBuildPreview 补丁（"
                    + string.Join(", ", names.ToArray()) + "）；卸后残留 前" +
                    (after?.Prefixes?.Count ?? 0) + "/" + (after?.Postfixes?.Count ?? 0) + "/" + (after?.Transpilers?.Count ?? 0) + "/" + (after?.Finalizers?.Count ?? 0) + "。");
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolboxWarning(tag + " 挂起第三方补丁失败（继续按现状执行）：" + ex.Message);
                _suspendedPatches = null;
            }
        }

        /// <summary>4.2.24：把 SuspendForeignTranspilers 挂起的全部第三方补丁按原 owner 原样恢复。</summary>
        private static void RestoreSuspendedTranspilers(System.Reflection.MethodInfo target, string tag)
        {
            var restore = _suspendedPatches;
            _suspendedPatches = null;
            if (restore == null || target == null) return;
            RestorePatchList(target, restore, tag);
        }

        /// <summary>4.2.72：按登记表把第三方补丁装回（恢复与“卸失败后的回滚”共用同一实现）。</summary>
        private static void RestorePatchList(System.Reflection.MethodInfo target,
            List<KeyValuePair<string, List<KeyValuePair<HarmonyLib.HarmonyPatchType, System.Reflection.MethodInfo>>>> restore, string tag)
        {
            if (restore == null || target == null) return;
            foreach (var kv in restore)
            {
                try
                {
                    var h = new HarmonyLib.Harmony(kv.Key);
                    foreach (var pt in kv.Value)
                    {
                        switch (pt.Key)
                        {
                            case HarmonyLib.HarmonyPatchType.Prefix: h.Patch(target, prefix: new HarmonyLib.HarmonyMethod(pt.Value)); break;
                            case HarmonyLib.HarmonyPatchType.Postfix: h.Patch(target, postfix: new HarmonyLib.HarmonyMethod(pt.Value)); break;
                            case HarmonyLib.HarmonyPatchType.Transpiler: h.Patch(target, transpiler: new HarmonyLib.HarmonyMethod(pt.Value)); break;
                            case HarmonyLib.HarmonyPatchType.Finalizer: h.Patch(target, finalizer: new HarmonyLib.HarmonyMethod(pt.Value)); break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    BlueprintOffsetPlugin.LogToolboxWarning(tag + " 恢复第三方补丁 " + kv.Key + " 失败：" + ex.Message);
                }
            }
        }

        /// <summary>4.2.37 BuildModuleRingBlueprint（运行时合并 16 模块）已在 4.2.38 移除：
        /// 游戏内实测爪姿态错乱（离线爪链正确但官方 RefreshBuildPreview 对运行时拼装蓝图的
        /// 爪几何重排不稳定）。改为离线合成整环大蓝图 BakedFullRing（compose_fullring.py：
        /// 16 模块×22.5°@R=60，刚性平移+索引重编号，中心信标(66,66)），运行时单次官方粘贴，
        /// 与 4.2.30-4.2.36 整环模式同轨。</summary>

        /// <summary>运行时解析嵌入的模块蓝图字符串（gzip → BinaryReader → 游戏 BlueprintData.Import）。
        /// 4.2.8 修复：BlueprintTweaks 的 BlueprintData_Patch_2.Import 后缀补丁会读 BaseStream.Position/Length，
        /// GZipStream 不可 seek → NotSupportedException。先解压进 MemoryStream（可 seek）再 Import 即绕开。</summary>
        private static BlueprintData ImportBlueprint(string payload)
        {
            try
            {
                byte[] raw = Convert.FromBase64String(payload);
                byte[] plain;
                using (var ms = new System.IO.MemoryStream(raw))
                using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Decompress))
                using (var outMs = new System.IO.MemoryStream())
                {
                    gz.CopyTo(outMs);
                    plain = outMs.ToArray();
                }
                using (var br = new System.IO.BinaryReader(new System.IO.MemoryStream(plain)))
                {
                    var bp = new BlueprintData();
                    bp.Import(br);
                    return bp;
                }
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] 蓝图导入异常: " + ex.Message);
                return null;
            }
        }

        /// <summary>按物品与方向定位既有实体（含上轮虚影转正的）；找不到返回 0。</summary>
        private static int LocateEntity(PlanetFactory factory, int itemId, Vector3 dir, float planetRadius)
        {
            float cosThr = Mathf.Cos(0.5f / planetRadius);
            for (int id = 1; id < factory.entityCursor; id++)
            {
                EntityData e = factory.entityPool[id];
                if (e.protoId == itemId && Vector3.Dot(e.pos.normalized, dir) >= cosThr) return id;
            }
            return 0;
        }

        /// <summary>摆放中的点位记录（含旋转后的切平面坐标与实体 id），供爪直连使用。</summary>
        private struct BcSpotLive
        {
            public int proto;
            public int filterId;
            public float dx, dy;      // 相对信标的切平面偏移，格
            public float dx2, dy2;
            public float yawRad;      // 带流向（0=北），已含模块旋转
            public Vector3 dir;
            public Vector3 dir2;
            public int entityId;      // >0 已建成 / -1 虚影 / 0 未定位
            public bool builtThisRound;
        }

        /// 4.2.34：官方经向比例（CompilerControlled 私有静态，反射调用；离线仿真实证与
        /// GetSnappedPoint/RefreshBuildPreview 内部同源同值）。返回 2π/(5*GetLongitudeSegmentCount(lat,seg))。
        private static System.Reflection.MethodInfo _lonRadPerGridMI;
        private static float GetLongitudeRadPerGridGame(float latitudeRad, int segmentCnt)
        {
            if (_lonRadPerGridMI == null)
            {
                _lonRadPerGridMI = typeof(BlueprintUtils).GetMethod("GetLongitudeRadPerGrid",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                    null, new Type[] { typeof(float), typeof(int) }, null);
            }
            if (_lonRadPerGridMI == null) return 6.283185f / (5f * segmentCnt); // 兜底：赤道档
            return (float)_lonRadPerGridMI.Invoke(null, new object[] { latitudeRad, segmentCnt });
        }

        /// 4.2.36：Vector3 重载版（RefreshBuildPreview 内部用的就是这个重载——以吸附后 dot 的
        /// 单位向量取其纬度分档，离线仿真 sim-warp 已实证同值）。返回同上。
        private static System.Reflection.MethodInfo _lonRadPerGridV3MI;
        private static float GetLongitudeRadPerGridGameV3(Vector3 dirUnit, int segmentCnt)
        {
            if (_lonRadPerGridV3MI == null)
            {
                _lonRadPerGridV3MI = typeof(BlueprintUtils).GetMethod("GetLongitudeRadPerGrid",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                    null, new Type[] { typeof(Vector3), typeof(int) }, null);
            }
            if (_lonRadPerGridV3MI == null) return GetLongitudeRadPerGridGame(Mathf.Asin(Mathf.Clamp(dirUnit.y, -1f, 1f)), segmentCnt);
            return (float)_lonRadPerGridV3MI.Invoke(null, new object[] { dirUnit, segmentCnt });
        }

        /// 4.2.36 方位角等距投影（AE）重投影（离线仿真 sim-warp 5 纬度全 PASS 实证）：
        /// 官方粘贴把网格→球面按 dot 吸附点的【均匀】映射展开（lon=dotLon-x·lonStep, lat=dotLat+y·latPerGrid），
        /// 均匀映射在大圆距上不等距 → 大农场在偏离采集纬度带的星球上被拉成椭圆（用户实测实锤）。
        /// AE：对每座建筑的两个端点，直接按【网格圆距】计算球面目标点——
        ///   v = (-dx)·E + dy·N（米，mpg=latPerGrid·R；+lx→西、+ly→北），ρ=|v|/R，
        ///   target = cosρ·C + sinρ·v̂（C=圆心单位向量，E/N=C 处东/北轴），
        /// 再逆官方映射写回蓝图偏移：y'=(φt-dotLat)/latPerGrid，x'=(dotLon-λt)/lonStep。
        /// 结果与纬度无关：5 档纬度(0/30/60/85/-20.5)误差统计逐位一致（mean -0.09%），信标 0.000m 落圆心。
        /// dotLat/dotLon/lonStep 一律取自【吸附后】dot（与 RefreshBuildPreview 同源）。
        private static Vector3 AEWarpBlueprint(PlanetData planet, BlueprintData bp, float latC, float lonC, float ax, float ay, int seg,
            Vector3[] rigidP, Vector3[] rigidS)
        {
            float latPerGrid = 6.283185f / (5f * seg);
            if (bp.areas == null || bp.areas.Length != 1)
            {
                BlueprintOffsetPlugin.LogToolboxWarning("[自动圈养黑雾] AE 重投影仅支持单区域蓝图（当前 " +
                    (bp.areas?.Length ?? 0) + "），跳过重投影（保持原样）");
                // 退回 4.2.34 旧行为：dot 预吸附位置不吸附直接返回（保守降级）
                float latDot = latC - ay * latPerGrid;
                float lonDot = lonC + ax * GetLongitudeRadPerGridGame(latDot, seg);
                return new Vector3(
                    Mathf.Cos(latDot) * Mathf.Sin(lonDot),
                    Mathf.Sin(latDot),
                    Mathf.Cos(latDot) * Mathf.Cos(lonDot));
            }
            float R = planet.realRadius;
            float mpg = latPerGrid * R;
            // dot 预吸附位置（圆心 - ay·latPerGrid 北、- ax·lonStep 东；吸附偏移 ≤半格由 AE 吸收）
            float latDot0 = latC - ay * latPerGrid;
            float lonDot0 = lonC + ax * GetLongitudeRadPerGridGame(latDot0, seg);
            Vector3 aDir = new Vector3(
                Mathf.Cos(latDot0) * Mathf.Sin(lonDot0),
                Mathf.Sin(latDot0),
                Mathf.Cos(latDot0) * Mathf.Cos(lonDot0));
            Vector3 anchorPos = BlueprintUtils.GetSnappedPoint(aDir, seg); // 官方网格吸附（单位向量入参，4.2.25）
            Vector3 anchorN = anchorPos.normalized;
            float dotLat = Mathf.Asin(Mathf.Clamp(anchorN.y, -1f, 1f));
            float dotLon = Mathf.Atan2(anchorN.x, anchorN.z);
            float lonStep = GetLongitudeRadPerGridGameV3(anchorN, seg);
            // 圆心 C 与其东/北轴（axisRef 模式同 sim：|y|≥0.9 换 x 轴参考）
            Vector3 C = new Vector3(
                Mathf.Cos(latC) * Mathf.Sin(lonC),
                Mathf.Sin(latC),
                Mathf.Cos(latC) * Mathf.Cos(lonC)).normalized;
            Vector3 axisRefC = Mathf.Abs(C.y) >= 0.9f ? new Vector3(1f, 0f, 0f) : new Vector3(0f, 1f, 0f);
            Vector3 E = Vector3.Cross(axisRefC, C).normalized;
            Vector3 N = Vector3.Cross(C, E).normalized;
            BlueprintBuilding[] blds = bp.buildings;
            for (int i = 0; i < blds.Length; i++)
            {
                BlueprintBuilding b = blds[i];
                if (b == null) continue;
                AEWarpPoint(b, ax, ay, C, E, N, mpg, R, dotLat, dotLon, latPerGrid, lonStep, true, i, rigidP, rigidS);
                AEWarpPoint(b, ax, ay, C, E, N, mpg, R, dotLat, dotLon, latPerGrid, lonStep, false, i, rigidP, rigidS);
            }
            return anchorPos;
        }

        private static void AEWarpPoint(BlueprintBuilding b, float ax, float ay, Vector3 C, Vector3 E, Vector3 N,
            float mpg, float R, float dotLat, float dotLon, float latPerGrid, float lonStep, bool primary, int idx, Vector3[] rigidP, Vector3[] rigidS)
        {
            float xv = primary ? b.localOffset_x : b.localOffset_x2;
            float yv = primary ? b.localOffset_y : b.localOffset_y2;
            float dx = xv - ax, dy = yv - ay;
            // 切平面意图向量（米）：+lx→西(-E)，+ly→北(N)
            float ve = -dx * mpg, vn = dy * mpg;
            Vector3 t;
            float rhoM = Mathf.Sqrt(ve * ve + vn * vn);
            if (rhoM < 1e-4f)
            {
                t = C;
            }
            else
            {
                float rho = rhoM / R;
                float inv = 1f / rhoM;
                Vector3 vh = (E * (ve * inv) + N * (vn * inv)).normalized;
                t = (C * Mathf.Cos(rho) + vh * Mathf.Sin(rho)).normalized;
            }
            // 4.2.59 刚性（不跟随星球网格）摆放：t 是蓝图意图弧长的精确球面点（测地等距映射，
            // 环闭合成环、模组内间距与蓝图一致）。RefreshBuildPreview 会把它重投影进目标网格
            // （网格量化=用户实测变形根因），摆放前把每座建筑拉回 t（含爪臂端点 t2）。
            if (primary) { if (rigidP != null) rigidP[idx] = t; }
            else { if (rigidS != null) rigidS[idx] = t; }
            float phiT = Mathf.Asin(Mathf.Clamp(t.y, -1f, 1f));
            float lamT = Mathf.Atan2(t.x, t.z);
            float newY = (phiT - dotLat) / latPerGrid;
            float newX = (dotLon - lamT) / lonStep;
            if (primary) { b.localOffset_x = newX; b.localOffset_y = newY; }
            else { b.localOffset_x2 = newX; b.localOffset_y2 = newY; }
        }

        private static Vector3 DirOf(Vector3 up, Vector3 east, Vector3 north, float bigR, float pNs, float dx, float dy)
        {
            float x = dx * pNs, y = dy * pNs;
            float d = Mathf.Sqrt(x * x + y * y);
            if (d < 1e-4f) return up;
            float t = bigR * Mathf.Tan(d / bigR); // 切平面→球面弧长保距放大（同 BuildAll）
            float k = t / d;
            return (up * bigR + east * (x * k) + north * (y * k)).normalized;
        }

        /// 4.2.10 高度公式改为游戏粘贴权威公式（BlueprintUtils.RefreshBuildPreview IL_0B5C–0B7A 实证）：
        /// lpos = dir × (localOffset_z × 1.333333 + 0.2 + realRadius) —— 绝对高度，无视地形；
        /// 粘贴路径 BuildFinally(player, -objId, false, false) 亦不平整地形（calls-buildfinally.txt）。
        /// 旧版 z=0 用 QueryModifiedHeight 逐建筑贴地形 → 起伏地形上相邻建筑高度互不相同，
        /// 连接节点错位 → 断带/隐形；且缺 +0.2 实体基准全体下沉 0.2 m。任意 z 一律纯绝对高度。
        private static Vector3 PosOf(PlanetData planet, Vector3 dir, float z)
        {
            return dir * (planet.realRadius + z * 1.3333334f + 0.2f);
        }

        // PrebuildData 直建（爪/绝对高度/筛选版 Place）：返回实体 id（>0）/ -1 虚影 / 0 失败
        private static int PlaceBc(PlanetFactory factory, Player player, PlanetData planet, int itemId, int modelIndex,
            Vector3 pos, Vector3 pos2, Quaternion rot, Quaternion rot2, int filterId, float tilt, Vector3 dir,
            int inputOffset = 0, int outputOffset = 0, int recipeId = 0, int[] bpParams = null, string content = null)
        {
            var pd = default(PrebuildData);
            pd.protoId = (short)itemId;
            pd.modelIndex = (short)modelIndex;
            pd.pos = pos; pd.pos2 = pos2;
            pd.rot = rot; pd.rot2 = rot2;
            pd.filterId = filterId;
            pd.tilt = tilt; // 原版粘贴（RefreshBuildPreview IL_0BC0）把 BlueprintBuilding.tilt 写入 prebuild
            // 4.2.11 粘贴管线逐字段镜像（game-createprebuilds.il.txt IL_01C7–02A9 实证，此前缺失 5 字段）：
            pd.pickOffset = (short)inputOffset;    // IL_023F ← preview.inputOffset ← b.inputOffset（分拣器臂偏移）
            pd.insertOffset = (short)outputOffset; // IL_024D ← preview.outputOffset
            pd.recipeId = recipeId;                // IL_025A ← preview.recipeId
            if (bpParams != null && bpParams.Length > 0)
            {
                pd.InitParametersArray(bpParams.Length); // IL_0274（SetParameters(len, arr) → paramCount=len）
                for (int i = 0; i < bpParams.Length && i < pd.parameters.Length; i++)
                    pd.parameters[i] = bpParams[i];      // IL_027E–0295 逐项拷贝
            }
            pd.content = content;                  // IL_02A9

            // 原版着色规则：itemRequired>0 → 白色缺料虚影（必须在 AddPrebuildModel 之前定值）。
            // 4.2.69：有料=0（蓝影，无人机就近取料），缺料=1（白影等物流）。不再代扣料。
            bool hasItem = player.package.GetItemCount(itemId) >= 1;
            pd.itemRequired = hasItem ? 0 : 1;

            int preId = factory.AddPrebuildDataWithComponents(pd);
            if (preId <= 0) return 0;

            // 4.2.69 纯官方管线（用户 m14430 指示："把官方流程全部弄进去"）：
            // 不再有料即 BuildFinally 直建——那条"先建实体后写连接"的捷径正是断带/爪510/
            // 槽位/绑定/配对全链补偿代码的存在理由。现在一律走虚影：连接循环用 -preId
            // 写进 prebuildConnPool，玩家有料(itemRequired=0)建造无人机就近取料转正，
            // 缺料走物流补货——转正瞬间官方 HandleObjectConnChangeWhenBuild 重映射连接、
            // CreateEntityLogicComponents 物化带/爪/站槽、ApplyPrebuildParametersToEntity
            // 应用参数、尾部 RefreshDispenserTraffic 建配对，全部发生在官方时刻，
            // 与手动粘贴蓝图完全同路径（4.2.55 虚影链路实测 556/556 转正零失败）。
            // 建筑不再秒出现：由建造无人机按官方节奏逐台转正（与官方粘贴行为一致）。
            return -preId;
        }

        /// <summary>4.2.49b 小塔槽位复物化（修复存档内旧环 2103 slots.beltId=0 → 材料无法
        /// 进物流塔）：官方绑定发生在实体创建瞬间（AddEntityDataWithVec 尾部循环扫
        /// 0..3 槽 objectConn 调 ApplyEntityOutput/Input → ApplyPickTarget/ApplyInsertTarget
        /// 的 station 分支写 slots[]），本管线"先建实体后写连接"导致绑定从未发生——
        /// 但 objectConn 数据在存档完好。这里对全厂每条带扫 0..3 槽 objectConn，对端
        /// 是物流站（entityPool[other].stationId>0）就按同口径补写
        /// stationPool[stationId].slots[oslot]（beltId=带实体 beltId、dir=Input(2)/Output(1)、
        /// counter=0，storageIdx 保留站参数已写的值不置 0——ApplyBldgParams 已物化）。
        /// 幂等：beltId 已等于目标值则跳过。</summary>
        private static int RepairStationSlots(PlanetFactory factory)
        {
            if (factory == null || factory.transport == null || factory.entityPool == null) return 0;
            StationComponent[] spool = factory.transport.stationPool;
            if (spool == null || spool.Length == 0) return 0;
            int repaired = 0;
            // 第一遍：objectConn 在存档完好的，直接补写 slots（同官方 Apply*Target station 分支口径）。
            for (int eid = 1; eid < factory.entityCursor && eid < factory.entityPool.Length; eid++)
            {
                EntityData e = factory.entityPool[eid];
                if (e.beltId <= 0) continue;
                bool bOut; int other, oslot;
                for (int slot = 0; slot < 4; slot++)
                {
                    factory.ReadObjectConn(eid, slot, out bOut, out other, out oslot);
                    if (other <= 0 || other >= factory.entityPool.Length) continue;
                    EntityData oe = factory.entityPool[other];
                    if (oe.stationId <= 0 || oe.stationId >= spool.Length) continue;
                    StationComponent sc = spool[oe.stationId];
                    if (sc == null || sc.slots == null || oslot < 0 || oslot >= sc.slots.Length) continue;
                    // 4.2.72：SlotData 是值类型（游戏 IL 里是 ldelema SlotData），拷到局部变量再改字段
                    // 只改副本、数组纹丝不动——原来就是这样：repaired++ 恒增、日志说“补绑了 N 个”，
                    // 材料依旧进不了塔。必须直接写数组元素（同文件 1348 行 sSt.slots[i].beltId 的写法）。
                    if (sc.slots[oslot].beltId == e.beltId) continue;
                    sc.slots[oslot].beltId = e.beltId;
                    sc.slots[oslot].dir = bOut ? (IODir)2 : (IODir)1; // 带 bOut=输出→站槽 Input(2)；反向→Output(1)
                    sc.slots[oslot].counter = 0;
                    repaired++;
                }
            }
            // 第二遍：更旧的管线连 objectConn 都没写（消毒阶段站预览连接被清）。收集这些
            // 未绑站（dir 已激活但 beltId=0 的槽存在），对其 12m 邻域每条已建带重跑官方
            // OnBeltBuilt——其内部哈希扫描会反向发现带↔站并写入连接 + 物化 slots
            // （beltconn-il.txt 同一入口，4.2.48 爪修复已实证有效）。
            List<int> unbStations = new List<int>();
            for (int eid = 1; eid < factory.entityCursor && eid < factory.entityPool.Length; eid++)
            {
                EntityData e = factory.entityPool[eid];
                if (e.stationId <= 0 || e.stationId >= spool.Length) continue;
                StationComponent sc = spool[e.stationId];
                if (sc == null || sc.slots == null) continue;
                bool hasUnbound = false;
                for (int i = 0; i < sc.slots.Length; i++)
                    if (sc.slots[i].dir != 0 && sc.slots[i].beltId == 0) { hasUnbound = true; break; }
                if (hasUnbound) unbStations.Add(eid);
            }
            int unboundBefore = unbStations.Count == 0 ? 0 : CountUnboundSlots(factory, spool);
            // 4.2.72：这条 12m 邻域重扫每 5s 会跑一遍（O(未绑站 × 全厂带)），原来异常被空 catch
            // 静默丢弃且无退避——存在长期绑不上的槽时，每 5s 对每条邻域带抛一次异常、日志里查不到人。
            // 现在限频记 Error（每次调用最多一条，不刷屏），并统计成功/失败数。
            int obErrLogged = 0;
            foreach (int stEid in unbStations)
            {
                Vector3 cp = factory.entityPool[stEid].pos;
                for (int beid = 1; beid < factory.entityCursor && beid < factory.entityPool.Length; beid++)
                {
                    EntityData be = factory.entityPool[beid];
                    if (be.beltId <= 0) continue;
                    if ((be.pos - cp).sqrMagnitude > 12f * 12f) continue;
                    try { factory.OnBeltBuilt(beid); }
                    catch (Exception exOb)
                    {
                        if (obErrLogged < 1)
                        {
                            obErrLogged++;
                            BlueprintOffsetPlugin.LogToolboxError("[自动圈养黑雾] 小塔槽位重扫 OnBeltBuilt 异常（站实体 " + stEid + "、带实体 " + beid + "）：" + exOb.GetType().Name + " " + exOb.Message);
                        }
                    }
                }
            }
            int unboundAfter = CountUnboundSlots(factory, spool);
            return repaired + (unboundBefore - unboundAfter);
        }

        private static int CountUnboundSlots(PlanetFactory factory, StationComponent[] spool)
        {
            int n = 0;
            for (int eid = 1; eid < factory.entityCursor && eid < factory.entityPool.Length; eid++)
            {
                EntityData e = factory.entityPool[eid];
                if (e.stationId <= 0 || e.stationId >= spool.Length) continue;
                StationComponent sc = spool[e.stationId];
                if (sc == null || sc.slots == null) continue;
                for (int i = 0; i < sc.slots.Length; i++)
                    if (sc.slots[i].dir != 0 && sc.slots[i].beltId == 0) n++;
            }
            return n;
        }

        /// <summary>4.2.47 爪连接复物化（修复存档内旧断爪的 SIGNAL-510 单侧缺失）：
        /// 对全厂分拣器扫描 insertTarget/pickTarget 任一侧为 0 且 objectConn 有数据的爪，
        /// 直接重调官方 FactorySystem.SetInserterInsertTarget/PickTarget（带目标时内部
        /// 钳到路径段、写 InserterPose.t1、刷 GPU 模型——正是 4.2.44 论证过的官方物化入口；
        /// ApplyInsertTarget 的 IL 全文即此调用）。注意不能用 PlanetFactory.OnInserterBuilt——
        /// 读其 IL（game-oninserterbuilt.il.txt）它是"位移校验+取消无效连接"的清理器，
        /// 从不设置真实目标，对断臂爪会把 objectConn 清掉（首版踩坑，已验证无效且破坏数据）。</summary>
        private static int RepairClawTargets(PlanetFactory factory)
        {
            if (factory == null || factory.factorySystem == null || factory.entityPool == null) return 0;
            FactorySystem fs = factory.factorySystem;
            InserterComponent[] pool = fs.inserterPool;
            if (pool == null) return 0;
            int repaired = 0;
            for (int eid = 1; eid < factory.entityCursor && eid < factory.entityPool.Length; eid++)
            {
                EntityData e = factory.entityPool[eid];
                if (e.inserterId <= 0 || e.inserterId >= pool.Length) continue;
                InserterComponent ic = pool[e.inserterId];
                if (ic.id != e.inserterId || ic.entityId != eid) continue;
                if (ic.insertTarget != 0 && ic.pickTarget != 0) continue;
                bool bOut; int other, oslot;
                // 4.2.48：output 连接可落 slot 0/2/3（WriteObjectConn outputFromSlot 决定），
                // 只扫 0/1 漏插入侧（同上方物化循环修复，见 DumpClawConns 取证）。4 槽全扫。
                for (int slot = 0; slot < 4; slot++)
                {
                    factory.ReadObjectConn(eid, slot, out bOut, out other, out oslot);
                    if (other <= 0 || other >= factory.entityPool.Length) continue;
                    if (ic.insertTarget == 0 && bOut)
                    {
                        fs.SetInserterInsertTarget(e.inserterId, other, 0);
                        if (pool[e.inserterId].insertTarget != 0) repaired++;
                    }
                    else if (ic.pickTarget == 0 && !bOut)
                    {
                        fs.SetInserterPickTarget(e.inserterId, other, 0);
                        if (pool[e.inserterId].pickTarget != 0) repaired++;
                    }
                    ic = pool[e.inserterId];
                }
                // objectConn 为空（旧版摆放时对端未建成、连接从未写入）→ 从带侧补：
                // 对断臂爪周边 7.5m 内每条已建带重跑官方 OnBeltBuilt(beltEid)——其内部
                // 6m 哈希扫描会反向发现本爪并写入连接+SetInserterInsert/PickTarget
                // （beltconn-il.txt IL_0580–1521，插入侧分支 IL_1516），无需 objectConn。
                ic = pool[e.inserterId];
                if (ic.insertTarget == 0 || ic.pickTarget == 0)
                {
                    Vector3 cp = e.pos;
                    for (int beid = 1; beid < factory.entityCursor && beid < factory.entityPool.Length; beid++)
                    {
                        EntityData be = factory.entityPool[beid];
                        if (be.beltId <= 0) continue;
                        if ((be.pos - cp).sqrMagnitude > 7.5f * 7.5f) continue;
                        try { factory.OnBeltBuilt(beid); } catch (Exception) { }
                    }
                    if (pool[e.inserterId].insertTarget != 0) repaired++; // 只按断侧真正修复计数
                }
            }
            return repaired;
        }

        /// <summary>爪直连（模块环版）：每爪 pos 端/pos2 端各找最近非爪点位（实体已建成），
        /// pick 端 = 对带(2002)流向侧的一端（带把货送向该端=供货端），平手默认 pos 端；offset=0 交运行时校正。</summary>
        private static int LinkClawsLive(PlanetFactory factory, List<BcSpotLive> spots)
        {
            var fs = factory.factorySystem;
            int linked = 0;
            int n = spots.Count;
            for (int i = 0; i < n; i++)
            {
                if (spots[i].proto != 2013) continue;
                int eid = spots[i].entityId;
                if (eid <= 0) continue;
                int inserterId = factory.entityPool[eid].inserterId;
                if (inserterId <= 0) continue;

                int j1 = -1, j2 = -1;
                float best1 = float.MaxValue, best2 = float.MaxValue;
                for (int j = 0; j < n; j++)
                {
                    if (j == i || spots[j].proto == 2013) continue;
                    if (spots[j].entityId <= 0) continue;
                    float ddx1 = spots[i].dx - spots[j].dx, ddy1 = spots[i].dy - spots[j].dy;
                    float dd1 = Mathf.Sqrt(ddx1 * ddx1 + ddy1 * ddy1);
                    if (dd1 < best1) { best1 = dd1; j1 = j; }
                    float ddx2 = spots[i].dx2 - spots[j].dx, ddy2 = spots[i].dy2 - spots[j].dy;
                    float dd2 = Mathf.Sqrt(ddx2 * ddx2 + ddy2 * ddy2);
                    if (dd2 < best2) { best2 = dd2; j2 = j; }
                }
                if (j1 < 0 || j2 < 0 || j1 == j2) continue;

                float s1 = PickScore(spots[j1].proto, spots[j1].yawRad, spots[j1].dx, spots[j1].dy, spots[i].dx, spots[i].dy);
                float s2 = PickScore(spots[j2].proto, spots[j2].yawRad, spots[j2].dx, spots[j2].dy, spots[i].dx2, spots[i].dy2);
                int pickJ = s2 > s1 ? j2 : j1;
                int insJ = pickJ == j1 ? j2 : j1;
                fs.SetInserterPickTarget(inserterId, spots[pickJ].entityId, 0);
                fs.SetInserterInsertTarget(inserterId, spots[insJ].entityId, 0);
                linked++;
            }
            return linked;
        }

        /// <summary>爪端对目标点位的供货属性：2=带且流向该端（端在带前进方向）1=带背向 0=非带。</summary>
        private static float PickScore(int proto, float yawRad, float tx, float ty, float ex, float ey)
        {
            if (proto != 2002) return 0f;
            float fx = Mathf.Sin(yawRad); // 带流向单位向量（切平面，0=北=+dy）
            float fy = Mathf.Cos(yawRad);
            float vxe = ex - tx, vye = ey - ty;
            float len = Mathf.Sqrt(vxe * vxe + vye * vye);
            if (len < 1e-4f) return 0f;
            float dot = (vxe * fx + vye * fy) / len;
            return dot > 0.3f ? 2f : 1f;
        }

        private static int GridSizeOf(int itemId)
        {
            var desc = LDB.items.Select(itemId).prefabDesc;
            return Mathf.Max(1, Mathf.RoundToInt(Mathf.Max(desc.selectSize.x, desc.selectSize.z)));
        }

        private struct Ent { public Vector3 dir; public int protoId; }

        private static List<Ent> CollectEntityDirs(PlanetFactory factory)
        {
            var list = new List<Ent>();
            for (int id = 1; id < factory.entityCursor; id++)
            {
                EntityData e = factory.entityPool[id];
                if (e.protoId == 0) continue;
                list.Add(new Ent { dir = e.pos.normalized, protoId = e.protoId });
            }
            // 缺料白色虚影在 prebuildPool（不在 entityPool）——不查的话，虚影还没建成时再按一次
            // 快捷键，同点位会再放一套，叠成两三层（用户实测）。
            for (int id = 1; id < factory.prebuildCursor; id++)
            {
                PrebuildData p = factory.prebuildPool[id];
                if (p.protoId == 0) continue;
                list.Add(new Ent { dir = p.pos.normalized, protoId = p.protoId });
            }
            return list;
        }

        // 角距换算地面距离：2*asin(dot/2)*R ≈ chord；占用阈值 toleranceGrids 米
        private static bool IsOccupied(List<Ent> list, Vector3 dir, float toleranceGrids, float planetRadius)
        {
            float cosThr = Mathf.Cos(toleranceGrids / planetRadius);
            for (int i = 0; i < list.Count; i++)
                if (Vector3.Dot(list[i].dir, dir) >= cosThr) return true;
            return false;
        }

        // 原版规则放置：背包扣 1 个建筑；无货则留虚影（prebuild itemRequired>0，由游戏内建造流程补货完成）。
        // 返回：实体 id（已建成，>0）/ -1（虚影）/ 0（失败）
        // 4.1.2 刚性盖章：所有建筑（含信标）一律精确坐标，不吸附网格——BuildFinally 直建路径本就
        // 绕过 CanBuild/网格校验，任意纬度布局与蓝图逐点一致（IL 实证 PlanetGrid.SnapTo 调用已移除）。
        private static int Place(PlanetFactory factory, Player player, PlanetData planet, int itemId, Vector3 dir, Quaternion rot, int gridSize, float minH)
        {
            Vector3 snap = dir;
            // 高度：贴当地地表，但绝不低于信标基准平面 minH（洼地/水塘处不再沉到地下层）；
            // 高于 minH 的高地照常贴地，防止埋进山体
            float h = planet.data.QueryModifiedHeight(snap.normalized);
            if (h < minH) h = minH;
            Vector3 pos = snap.normalized * h;
            var desc = LDB.items.Select(itemId).prefabDesc;

            var pd = default(PrebuildData);
            pd.protoId = (short)itemId;
            pd.modelIndex = (short)desc.modelIndex;
            pd.pos = pos; pd.pos2 = pos;
            pd.rot = rot; pd.rot2 = rot;

            // 原版着色规则（IL 实证 GPUInstancingManager.AddPrebuildModel）：
            // itemRequired>0 → 1<<24 → 白色缺料虚影；==0 → 绿色待建造。必须在 AddPrebuildModel 之前定值！
            bool hasItem = player.package.GetItemCount(itemId) >= 1;
            pd.itemRequired = hasItem ? 0 : 1;

            int preId = factory.AddPrebuildDataWithComponents(pd);
            if (preId <= 0) return 0;

            if (hasItem)
            {
                factory.BuildFinally(player, preId, false, true); // 防御环：保留地坪平整（贴地形放置，用户已验收）
                // 实体 id 不可用 cursorBefore 推断（AddEntityData 优先走回收池，PlanetFactory.cs:492-505）；
                // 按点位+proto 精确定位新实体（放置前查重已确保该点位无同 proto 实体）
                float cosThr = Mathf.Cos(0.5f / planet.realRadius);
                for (int id = 1; id < factory.entityCursor; id++)
                {
                    EntityData e = factory.entityPool[id];
                    if (e.protoId == itemId && Vector3.Dot(e.pos.normalized, dir) >= cosThr) return id;
                }
                return 0;
            }
            // 背包无货：itemRequired 已在创建前置 1 → 原版白色缺料虚影（等待建造补货）
            return -1;
        }

        private static bool ConfigureMarker(PlanetFactory factory, int beaconEntityId)
        {
            int markerId = factory.entityPool[beaconEntityId].markerId;
            if (markerId <= 0) return false;
            var marker = factory.digitalSystem.markers[markerId];
            if (marker == null) return false;
            marker.visibility = EMarkerVisibility.LocalStar;   // 可见性=本地星系
            marker.detailLevel = EMarkerDetailLevel.Header;    // 信息常显=常显标题
            marker.SetDFAttractionFlags(true, false);          // 黑雾投放信标=开启
            // SetHeight 内部用 marker.id 索引传入的数组（IL_0039），必须传整个 entityPool——
            // 4.2.3 传长度 1 的临时数组导致 IndexOutOfRange（marker.id 全局索引 >> 1）
            marker.SetHeight(factory.entityPool, 12.5f); // 投影高度=12.5m（默认）
            marker.SetRadius(1.5f);                            // 投影半径=1.5m（默认）
            return true;
        }

        /// <summary>游戏原版顶部提示气泡（UIRealtimeTip.Popup）。</summary>
        private static void NotifyTip(string message)
        {
            try { UIRealtimeTip.Popup(message, false, 0); } catch { }
        }
    }
}
