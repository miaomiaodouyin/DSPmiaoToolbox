using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 建造秒完成（按背包判定）——功能逻辑参考 soarqin 的 CheatEnabler「建造秒完成」：
    ///   1. 每 N 个游戏 Tick（默认 6）分片扫描当前星球工厂的待建建筑（prebuildPool）；
    ///   2. 待建建筑缺材料（itemRequired &gt; 0）时，先尝试从玩家背包取料：
    ///      - 背包里有：取走并扣减需求，凑齐立刻 BuildFinally 完工（秒完成）；
    ///      - 背包没有：什么都不做，保持原版（白影等待）；
    ///      - 只有一部分：先记一部分进度，剩下的继续等；
    ///   3. 手动放置/粘贴蓝图时已付清材料的建筑（itemRequired == 0）创建后立即完工；
    ///   4. 读档/降落到星球时，把已付清材料的待建建筑一次性完工。
    /// 批量完工沿用原版沙盒 FastBuild 的合批做法（batchBuild + 地形平整 + 传送带渲染延迟刷新）。
    /// 开关快捷键默认 LeftAlt + B（cfg 与「快捷键修改」页可改）。
    /// </summary>
    internal static class InstantBuildFeature
    {
        internal static ConfigEntry<bool> EnableEntry;        // 启用建造秒完成
        internal static ConfigEntry<bool> FinishReadyEntry;   // 放置/粘贴后立即完成已付料建筑
        internal static ConfigEntry<int> IntervalEntry;       // 扫描间隔（Tick）
        internal static ConfigEntry<string> ToggleHotkeyEntry; // 开关快捷键

        internal static KeyCode ibMain = KeyCode.B;
        internal static KeyCode[] ibMods = new KeyCode[] { KeyCode.LeftAlt };
        private const string IbDefaultHotkey = "LeftAlt + B";

        private static bool _enable = false;
        private static bool _finishReady = true;
        private static long _intervalTicks = 6;

        private static long _tickCounter;
        private static int _diagCount;
        private static int _errCount;
        private static bool _hotkeyLogged;

        private static bool _batchBuilding;
        private static bool _anyBelt;
        private static readonly HashSet<int> AlterBeltRendererIds = new HashSet<int>();
        private static readonly HashSet<int> AlterPathRendererIds = new HashSet<int>();
        private static readonly HashSet<int> RefreshPathUVIds = new HashSet<int>();
        private static FieldInfo _fiBatchBufferNoRefresh;

        /// <summary>功能当前是否启用（补丁前缀频繁读取）。</summary>
        internal static bool Enabled { get { return _enable; } }

        // ---------------- 初始化 / 配置 / 快捷键 ----------------

        internal static void Init(ConfigFile cfg)
        {
            EnableEntry = cfg.Bind("建造秒完成/InstantBuild", "启用建造秒完成", false,
                "开启后：待建建筑只要背包里有对应建筑就立即完工；背包没有时保持原版逻辑（白影等待，可长按左键手动建造）。" +
                "游戏内按开关快捷键（默认 LeftAlt + B）切换，也可在工具窗口「快捷键修改」页开关。");
            ToggleHotkeyEntry = cfg.Bind("建造秒完成/InstantBuild", "开关快捷键", IbDefaultHotkey,
                "开关「建造秒完成」的快捷键。键名用 KeyCode 枚举名、+ 分隔、顺序随意，必须有且只有一个主键。示例：LeftAlt + B");
            FinishReadyEntry = cfg.Bind("建造秒完成/InstantBuild", "放置粘贴后立即完成已付料建筑", true,
                "手动放置或粘贴蓝图时，已经用手上材料付清的建筑（不需要再补料）立即完工，不再等无人机飞过来。");
            IntervalEntry = cfg.Bind("建造秒完成/InstantBuild", "扫描间隔（Tick）", 6,
                "每隔多少个游戏 Tick 扫描一次待建建筑（1~120，默认 6，越小响应越快、开销略增）。");

            EnableEntry.SettingChanged += OnSettingChanged;
            FinishReadyEntry.SettingChanged += OnSettingChanged;
            IntervalEntry.SettingChanged += OnSettingChanged;

            ApplySettings();
            ParseHotkey();
            try
            {
                _fiBatchBufferNoRefresh = AccessTools.Field(typeof(CargoTraffic), "_batch_buffer_no_refresh");
                if (_fiBatchBufferNoRefresh == null)
                {
                    BlueprintOffsetPlugin.LogToolbox("[秒建] 找不到 CargoTraffic._batch_buffer_no_refresh（游戏版本变动？），批量完工时传送带渲染刷新将逐条执行（只是略慢，不影响功能）。");
                }
            }
            catch { }
        }

        /// <summary>解析开关快捷键（非法时退回默认 LeftAlt + B）。</summary>
        internal static void ParseHotkey()
        {
            KeyCode main;
            KeyCode[] mods;
            if (DSPMiaoToolbox.HotkeyHub.TryParse(ToggleHotkeyEntry != null ? ToggleHotkeyEntry.Value : null, out main, out mods))
            {
                ibMain = main;
                ibMods = mods ?? new KeyCode[0];
            }
            else
            {
                ibMain = KeyCode.B;
                ibMods = new KeyCode[] { KeyCode.LeftAlt };
            }
        }

        /// <summary>UI「快捷键设置」用：读快捷键原文。</summary>
        internal static string GetToggleHotkeyText()
        {
            try { return ToggleHotkeyEntry != null ? ToggleHotkeyEntry.Value : IbDefaultHotkey; }
            catch { return IbDefaultHotkey; }
        }

        /// <summary>UI「快捷键设置」用：写快捷键并立即生效、写盘。成功返回规范化文本。</summary>
        internal static string TrySetToggleHotkey(KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                if (ToggleHotkeyEntry == null) { return null; }
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, modifiers);
                if (!string.Equals(ToggleHotkeyEntry.Value, text, StringComparison.Ordinal))
                {
                    ToggleHotkeyEntry.Value = text;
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

        private static void ApplySettings()
        {
            _enable = EnableEntry == null || EnableEntry.Value;
            _finishReady = FinishReadyEntry == null || FinishReadyEntry.Value;
            int interval = IntervalEntry != null ? IntervalEntry.Value : 6;
            if (interval < 1) interval = 1;
            if (interval > 120) interval = 120;
            _intervalTicks = interval;
        }

        private static void OnSettingChanged(object sender, EventArgs e)
        {
            ApplySettings();
            if (_enable && _finishReady)
            {
                // 开关打开的那一刻，把当前星球上已付清材料的待建建筑立即完工
                try
                {
                    Player player = GameMain.mainPlayer;
                    PlanetFactory f = player != null ? player.factory : null;
                    if (f != null) { FinishReadyPrebuilds(f); }
                }
                catch (Exception ex)
                {
                    if (++_errCount <= 5) { BlueprintOffsetPlugin.LogToolbox("[秒建] 应用设置时出错：" + ex.Message); }
                }
            }
        }

        /// <summary>由 BlueprintOffsetPlugin.Update 调用（BuildFeatures.TickKeys 之后）：开关快捷键。</summary>
        internal static void TickToggle()
        {
            try
            {
                if (!_hotkeyLogged)
                {
                    _hotkeyLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[秒建] 开关快捷键=" + GetToggleHotkeyText() +
                        "，启用=" + (_enable ? "开" : "关") + "，放置秒完成=" + (_finishReady ? "开" : "关"));
                }
                if (!VFInput.inputing && KeyDownWithMods(ibMain, ibMods))
                {
                    // 2.23.25：主菜单/加载中不响应（与 F9 路径同守卫）——防止误按翻转
                    // 开关、写盘并弹提示，下次进游戏带着意外开启的秒建。
                    try { if (GameMain.data == null) { return; } } catch { }
                    bool next = !(EnableEntry != null && EnableEntry.Value);
                    EnableEntry.Value = next;
                    BuildFeatures.SaveQuiet();
                    string msg = next
                        ? L10n.T("建造秒完成：已开启（按背包判定秒建成）", "Instant build: ON (auto-refill from inventory)")
                        : L10n.T("建造秒完成：已关闭", "Instant build: OFF");
                    try { UIRealtimeTip.Popup(msg, true, 0); } catch { }
                    BlueprintOffsetPlugin.LogToolbox("[秒建] " + msg);
                }
            }
            catch { }
        }

        /// <summary>UI「快捷键修改」页勾选回调。</summary>
        internal static void SetEnable(bool value)
        {
            try
            {
                if (EnableEntry != null && EnableEntry.Value != value)
                {
                    EnableEntry.Value = value;
                    BuildFeatures.SaveQuiet();
                }
            }
            catch { }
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

        // ==================== 核心：每 N Tick 分片扫描待建建筑 ====================

        /// <summary>GameLogic.FactoryConstructionSystemGameTick 前缀：分片扫描待建建筑，背包有料秒建成。</summary>
        internal static void GameTickPrefix()
        {
            try
            {
                _tickCounter++;
                if (!_enable) { return; }
                if (DSPGame.IsMenuDemo) { return; }

                GameData data = GameMain.data;
                if (data == null || !data.guideComplete) { return; }

                PlanetData planet = GameMain.localPlanet;
                if (planet == null || !planet.factoryLoaded) { return; }
                PlanetFactory factory = planet.factory;
                if (factory == null || factory.prebuildCount <= 0) { return; }

                Player player = GameMain.mainPlayer;
                if (player == null || player.package == null) { return; }

                if (_tickCounter % _intervalTicks != 0L) { return; }

                int cursor = factory.prebuildCursor - 1; // 待扫的 id 范围 [1, cursor]
                if (cursor <= 0) { return; }

                // 大工厂分片扫描（与 CheatEnabler 一致）：<256 全量 / <2048 分3片 / <16384 分10片 / 其余分20片
                int group = cursor < 256 ? 1 : (cursor < 2048 ? 3 : (cursor < 16384 ? 10 : 20));
                long pass = (_tickCounter / _intervalTicks) % group;
                int begin = 1 + (int)(cursor * pass / group);
                int end = 1 + (int)(cursor * (pass + 1) / group);

                StorageComponent package = player.package;
                try
                {
                    for (int i = begin; i < end; i++) { TryTakeAndBuild(factory, package, i); }
                    if (_batchBuilding)
                    {
                        // 这一拍已经秒成了至少一个建筑：把整个星球剩下的待建建筑也一并处理掉（合批）
                        for (int i = begin - 1; i > 0; i--) { TryTakeAndBuild(factory, package, i); }
                        for (int i = end; i <= cursor; i++) { TryTakeAndBuild(factory, package, i); }
                    }
                }
                finally
                {
                    if (_batchBuilding) { EndBatchBuilding(factory); }
                }
            }
            catch (Exception ex)
            {
                if (++_errCount <= 5) { BlueprintOffsetPlugin.LogToolbox("[秒建] 扫描待建建筑时出错：" + ex.Message); }
            }
        }

        /// <summary>对一个待建建筑尝试从背包取料；材料凑齐就立即完工。返回是否发生了秒建。</summary>
        private static bool TryTakeAndBuild(PlanetFactory factory, StorageComponent package, int index)
        {
            PrebuildData pd = factory.prebuildPool[index];
            if (pd.id != index || pd.isDestroyed || pd.itemRequired <= 0) { return false; }

            int protoId = pd.protoId;
            int count = pd.itemRequired;
            int inc = 0;
            package.TakeTailItems(ref protoId, ref count, out inc, false);
            if (count <= 0) { return false; } // 背包里没有这种建筑 → 什么都不动，保持原版逻辑

            // 从背包取走了 count 个，扣减该建筑的材料需求（与原版无人机送料同样的记账方式）
            factory.prebuildPool[index].itemRequired -= count;

            if (++_diagCount <= 30)
            {
                ItemProto proto = LDB.items.Select(protoId);
                string name = proto != null ? proto.name : protoId.ToString();
                BlueprintOffsetPlugin.LogToolbox(string.Format("[秒建] {0}：从背包取料 {1} 个{2}",
                    name, count,
                    factory.prebuildPool[index].itemRequired > 0
                        ? "，还差 " + factory.prebuildPool[index].itemRequired + " 个"
                        : "，材料已齐，立即完工"));
            }

            if (factory.prebuildPool[index].itemRequired > 0) { return false; } // 还没凑齐，下次再说
            InstantBuild(GameMain.mainPlayer, factory, index);
            return true;
        }

        // ==================== 核心：立即完工 ====================

        /// <summary>立即完工一个待建建筑（自动进入批量模式，渲染刷新延后到批结束）。</summary>
        private static void InstantBuild(Player player, PlanetFactory factory, int prebuildId)
        {
            if (!_batchBuilding) { StartBatchBuilding(factory); }
            if (!_anyBelt)
            {
                ItemProto proto = LDB.items.Select(factory.prebuildPool[prebuildId].protoId);
                _anyBelt = proto != null && proto.prefabDesc != null && proto.prefabDesc.isBelt;
            }
            factory.BuildFinally(player, prebuildId, false, true);
        }

        /// <summary>把星球上所有「材料已付清」的待建建筑（itemRequired == 0）立即完工。</summary>
        private static void FinishReadyPrebuilds(PlanetFactory factory)
        {
            if (factory == null || !_enable || !_finishReady) { return; }
            if (factory.prebuildCount <= 0) { return; }
            Player player = GameMain.mainPlayer;
            if (player == null) { return; }

            try
            {
                for (int i = factory.prebuildCursor - 1; i > 0; i--)
                {
                    PrebuildData pd = factory.prebuildPool[i];
                    if (pd.id != i || pd.isDestroyed || pd.itemRequired > 0) { continue; }
                    InstantBuild(player, factory, i);
                }
            }
            catch (Exception ex)
            {
                if (++_errCount <= 5) { BlueprintOffsetPlugin.LogToolbox("[秒建] 完工已付料建筑时出错：" + ex.Message); }
            }
            finally
            {
                if (_batchBuilding) { EndBatchBuilding(factory); }
            }
        }

        // ==================== 批量建造（合批渲染，参考原版 FastBuild） ====================

        private static bool _prevBatchBuild;        // 进入合批前的原版 batchBuild 值（嵌套合批时恢复用）
        private static bool _prevBufferNoRefresh;   // 进入合批前的 _batch_buffer_no_refresh 值

        private static void StartBatchBuilding(PlanetFactory factory)
        {
            // 记录进入前的原版合批状态：若本模组的批量完工嵌套在原版自己的合批区间内
            // （如粘贴沙盒批量构建），恢复旧值而不是写死 false，避免提前关闭原版的合批
            _prevBatchBuild = PlanetFactory.batchBuild;
            bool prevNoRefresh = false;
            if (factory.cargoTraffic != null && _fiBatchBufferNoRefresh != null)
            {
                object boxed = _fiBatchBufferNoRefresh.GetValue(factory.cargoTraffic);
                prevNoRefresh = boxed is bool b && b;
            }
            _prevBufferNoRefresh = prevNoRefresh;

            _batchBuilding = true;
            PlanetFactory.batchBuild = true;
            factory.BeginFlattenTerrain();
            if (factory.cargoTraffic != null && _fiBatchBufferNoRefresh != null)
            {
                _fiBatchBufferNoRefresh.SetValue(factory.cargoTraffic, true);
            }
        }

        private static void EndBatchBuilding(PlanetFactory factory)
        {
            _batchBuilding = false;
            PlanetFactory.batchBuild = _prevBatchBuild;   // 恢复进入前状态（嵌套合批安全）
            if (factory == null) { return; }

            if (factory.cargoTraffic != null && _fiBatchBufferNoRefresh != null)
            {
                _fiBatchBufferNoRefresh.SetValue(factory.cargoTraffic, _prevBufferNoRefresh);
            }
            factory.EndFlattenTerrain();

            CargoTraffic cargo = factory.cargoTraffic;
            if (cargo != null)
            {
                PlanetPhysics physics = factory.planet != null ? factory.planet.physics : null;
                EntityData[] entityPool = factory.entityPool;
                ColliderContainer[] colChunks = physics != null ? physics.colChunks : null;
                foreach (int beltId in AlterBeltRendererIds) { cargo.AlterBeltRenderer(beltId, entityPool, colChunks, false); }
                foreach (int pathId in AlterPathRendererIds) { cargo.AlterPathRenderer(pathId, false); }
                foreach (int pathId in RefreshPathUVIds) { cargo.RefreshPathUV(pathId); }
                AlterBeltRendererIds.Clear();
                AlterPathRendererIds.Clear();
                RefreshPathUVIds.Clear();
                if (_anyBelt)
                {
                    cargo.RefreshBeltBatchesBuffers();
                    cargo.RefreshPathBatchesBuffers();
                }
            }
            _anyBelt = false;

            PlanetData planet = factory.planet;
            if (planet != null)
            {
                if (planet.physics != null && planet.physics.raycastLogic != null)
                {
                    planet.physics.raycastLogic.NotifyBatchObjectRemove();
                }
                if (planet.audio != null)
                {
                    planet.audio.SetPlanetAudioDirty();
                }
            }
        }

        // ==================== CargoTraffic 渲染延迟（批量完工期间） ====================

        internal static bool CargoAlterBeltPrefix(int beltId)
        {
            if (!_batchBuilding) { return true; }
            AlterBeltRendererIds.Add(beltId);
            return false;
        }

        internal static bool CargoAlterPathPrefix(int pathId)
        {
            if (!_batchBuilding) { return true; }
            AlterPathRendererIds.Add(pathId);
            return false;
        }

        internal static bool CargoRefreshPathUVPrefix(int pathId)
        {
            if (!_batchBuilding) { return true; }
            RefreshPathUVIds.Add(pathId);
            return false;
        }

        internal static bool CargoRefreshBatchesPrefix()
        {
            return !_batchBuilding;
        }

        // ==================== 补丁处理方法（Harmony 类在文件底部） ====================

        /// <summary>五个建造工具 CreatePrebuilds 后置：放置/粘贴后立即完工已付料建筑。</summary>
        internal static void CreatePrebuildsPostfix(BuildTool __instance)
        {
            try
            {
                if (__instance == null || __instance.factory == null) { return; }
                if (!GameMain.isRunning || DSPGame.IsMenuDemo) { return; }
                FinishReadyPrebuilds(__instance.factory);
            }
            catch (Exception ex)
            {
                if (++_errCount <= 5) { BlueprintOffsetPlugin.LogToolbox("[秒建] 放置建筑后处理出错：" + ex.Message); }
            }
        }

        /// <summary>星球工厂载入后置：读档/降落后立即完工已付料建筑。</summary>
        internal static void NotifyFactoryLoadedPostfix(PlanetData __instance)
        {
            try
            {
                if (__instance == null || __instance.factory == null) { return; }
                if (!GameMain.isRunning || DSPGame.IsMenuDemo) { return; }
                FinishReadyPrebuilds(__instance.factory);
            }
            catch (Exception ex)
            {
                if (++_errCount <= 5) { BlueprintOffsetPlugin.LogToolbox("[秒建] 星球工厂载入后处理出错：" + ex.Message); }
            }
        }
    }

    /// <summary>GameLogic.FactoryConstructionSystemGameTick 前置：分片扫描待建建筑（核心逻辑见 InstantBuildFeature.GameTickPrefix）。</summary>
    [HarmonyPatch]
    internal static class Patch_InstantBuildGameTick
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            System.Reflection.MethodBase m = AccessTools.Method(typeof(GameLogic), "FactoryConstructionSystemGameTick");
            if (m != null) { yield return m; }
        }

        private static void Prefix() { InstantBuildFeature.GameTickPrefix(); }
    }

    /// <summary>五个建造工具 CreatePrebuilds 后置：放置/粘贴后立即完工已付料建筑。</summary>
    [HarmonyPatch]
    internal static class Patch_InstantBuildCreatePrebuilds
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            Type[] tools = new Type[]
            {
                typeof(BuildTool_Click), typeof(BuildTool_Path), typeof(BuildTool_Inserter),
                typeof(BuildTool_Addon), typeof(BuildTool_BlueprintPaste)
            };
            foreach (Type t in tools)
            {
                System.Reflection.MethodBase m = AccessTools.Method(t, "CreatePrebuilds");
                if (m != null) { yield return m; }
            }
        }

        private static void Postfix(BuildTool __instance) { InstantBuildFeature.CreatePrebuildsPostfix(__instance); }
    }

    /// <summary>星球工厂载入后置：读档/降落后立即完工已付料建筑。</summary>
    [HarmonyPatch]
    internal static class Patch_InstantBuildFactoryLoaded
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            System.Reflection.MethodBase m = AccessTools.Method(typeof(PlanetData), "NotifyFactoryLoaded");
            if (m != null) { yield return m; }
        }

        private static void Postfix(PlanetData __instance) { InstantBuildFeature.NotifyFactoryLoadedPostfix(__instance); }
    }

    /// <summary>批量完工期间：延迟传送带渲染器变更。</summary>
    [HarmonyPatch(typeof(CargoTraffic), "AlterBeltRenderer")]
    internal static class Patch_InstantBuildCargoAlterBelt
    {
        private static bool Prefix(int beltId) { return InstantBuildFeature.CargoAlterBeltPrefix(beltId); }
    }

    /// <summary>批量完工期间：延迟传送带路径渲染器变更。</summary>
    [HarmonyPatch(typeof(CargoTraffic), "AlterPathRenderer")]
    internal static class Patch_InstantBuildCargoAlterPath
    {
        private static bool Prefix(int pathId) { return InstantBuildFeature.CargoAlterPathPrefix(pathId); }
    }

    /// <summary>批量完工期间：延迟传送带 UV 刷新。</summary>
    [HarmonyPatch(typeof(CargoTraffic), "RefreshPathUV")]
    internal static class Patch_InstantBuildCargoRefreshUV
    {
        private static bool Prefix(int pathId) { return InstantBuildFeature.CargoRefreshPathUVPrefix(pathId); }
    }

    /// <summary>批量完工期间：延迟传送带批次缓冲刷新。</summary>
    [HarmonyPatch(typeof(CargoTraffic), "RefreshBeltBatchesBuffers")]
    internal static class Patch_InstantBuildCargoRefreshBatches
    {
        private static bool Prefix() { return InstantBuildFeature.CargoRefreshBatchesPrefix(); }
    }
}
