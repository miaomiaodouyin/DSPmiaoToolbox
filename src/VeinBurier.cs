using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 一键填埋 / 恢复行星矿脉（自独立模组 PlanetVeinBurier 1.0.1 合并，单机版）。
    ///
    /// 快捷键（默认 Ctrl+Shift+M，可在工具窗口「快捷键设置」页修改）：
    ///   第一次按 = 填埋当前行星全部矿脉（复用游戏沙盒「行星改造/掩埋矿脉」原生逻辑）；
    ///   第二次按 = 恢复矿脉（复用游戏原生「还原整星改造」，矿脉随之挖出）。
    /// 与沙盒一致：不消耗地基/土堆；矿脉被地表覆盖或重新挖出，资源储量不变。
    /// 每次操作都弹出游戏原版顶部提示气泡。
    ///
    /// 说明：独立版自带的 Nebula 联机广播在本合并版中未包含（按要求移除，
    /// 不依赖 NebulaAPI）。若检测到独立版 PlanetVeinBurier 仍在运行，本功能自动
    /// 休眠（不挂补丁、不响应快捷键），避免两份逻辑重复触发。
    /// </summary>
    internal static class VeinBurierFeature
    {
        internal static ConfigEntry<string> BuryHotkey;   // 一键填埋/恢复矿脉 快捷键
        internal static ConfigEntry<int> GroundType;      // 改造后地面类型（-1=自动保持当前外观）
        internal static ConfigEntry<int> GroundColor;     // 改造后地面颜色（-1=自动保持当前颜色）

        internal static KeyCode pbMain = KeyCode.M;
        internal static KeyCode[] pbMods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };

        private const string PbDefaultHotkey = "LeftControl + LeftShift + M";

        /// <summary>检测到独立版 PlanetVeinBurier 时为 true：本功能整体休眠。</summary>
        internal static bool StandalonePresent;

        /// <summary>当前快捷键的可读文本（气泡提示用）。</summary>
        internal static string HotkeyDisplay
        {
            get { return BuildFeatures.GetHotkeyText(4); }
        }

        /// <summary>配置绑定（由 BlueprintOffsetPlugin.Awake 调用）。</summary>
        internal static void Init(ConfigFile cfg)
        {
            BuryHotkey = cfg.Bind("填埋/Bury", "快捷键", PbDefaultHotkey,
                "一键填埋/恢复当前行星全部矿脉的快捷键。第一次按=填埋，第二次按=恢复。键名用 KeyCode 枚举名、+ 分隔、顺序随意，必须有且只有一个主键。示例：LeftControl + LeftShift + M");
            GroundType = cfg.Bind("填埋/Bury", "地面类型", -1,
                "填埋后的地面类型：-1=自动保持当前地面外观（推荐）；0=原生地面；其他值=沙盒改造界面的地面类型编号。");
            GroundColor = cfg.Bind("填埋/Bury", "地面颜色", -1,
                "填埋后的地面颜色：-1=自动保持当前地面颜色（推荐）；>=0 为沙盒改造界面的颜色编号。");

            // 独立版 PlanetVeinBurier 仍在运行时本功能整体休眠，避免快捷键与观察补丁重复触发
            try
            {
                StandalonePresent = BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("planetveinburier");
            }
            catch { StandalonePresent = false; }

            ParseHotkeys();
        }

        /// <summary>解析快捷键（非法时退回默认值）。</summary>
        internal static void ParseHotkeys()
        {
            KeyCode main;
            KeyCode[] mods;
            if (DSPMiaoToolbox.HotkeyHub.TryParse(BuryHotkey != null ? BuryHotkey.Value : null, out main, out mods))
            {
                pbMain = main;
                pbMods = mods ?? new KeyCode[0];
            }
            else
            {
                pbMain = KeyCode.M;
                pbMods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };
            }
        }

        /// <summary>挂载观察补丁（由 BlueprintOffsetPlugin.Awake 调用；独立版在跑时跳过）。</summary>
        internal static void Mount(Harmony harmony)
        {
            if (harmony == null) { return; }
            if (StandalonePresent)
            {
                BlueprintOffsetPlugin.LogToolbox("[BF] 检测到独立版 PlanetVeinBurier 正在运行，内置「一键填埋矿脉」功能自动休眠（不挂补丁、不响应快捷键）。");
                return;
            }
            try
            {
                // 2.23.25 修复：PatchAll(Type) 只处理该类型自身声明的标注（HarmonyX 2.5.5
                // 的 PatchClassProcessor 不递归嵌套类）。原先挂在外层壳类 ReformObserverPatches
                // 上是无异常的空操作——观察补丁从未生效，却照常打印"已挂载"。
                // 现在直接挂到真正带 [HarmonyPatch] 标注的嵌套类上。
                harmony.PatchAll(typeof(ReformObserverPatches.PlanetReformObserver));
                BlueprintOffsetPlugin.LogToolbox("[BF] 一键填埋矿脉已就绪（快捷键=" + GetHotkeyText() + "，复用沙盒原生整星改造/还原逻辑，观察补丁已挂载）。");
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolboxWarning("[BF] 一键填埋矿脉补丁挂载失败：" + ex.Message);
            }
        }

        /// <summary>快捷键文本（cfg 原文）。</summary>
        internal static string GetHotkeyText()
        {
            try { return BuryHotkey != null ? BuryHotkey.Value : PbDefaultHotkey; }
            catch { return PbDefaultHotkey; }
        }

        /// <summary>写快捷键并立即生效（UI 快捷键设置页调用）。成功返回规范化文本。</summary>
        internal static string TrySetHotkey(KeyCode main, KeyCode[] mods)
        {
            try
            {
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, mods);
                if (BuryHotkey == null) { return null; }
                if (!string.Equals(BuryHotkey.Value, text, StringComparison.Ordinal))
                {
                    BuryHotkey.Value = text;
                    ParseHotkeys();
                    BuildFeatures.SaveQuiet();
                }
                return text;
            }
            catch { return null; }
        }

        /// <summary>由 BuildFeatures.TickKeys 每帧调用：处理一键填埋/恢复快捷键。</summary>
        internal static void Tick()
        {
            if (StandalonePresent) { return; }
            if (GameMain.data == null) { return; }
            if (!BuildFeatures.KeyDownWithMods(pbMain, pbMods)) { return; }

            PlanetData planet = GameMain.localPlanet;
            if (planet == null || planet.factory == null)
            {
                Notify(DSPBlueprintOffset.L10n.T("需要降落到行星表面，才能填埋 / 恢复矿脉",
                    "Land on a planet to bury / restore its veins"));
                return;
            }
            VeinReformService.ToggleCurrentPlanet();
        }

        /// <summary>游戏原版顶部提示气泡（UIRealtimeTip.Popup）。</summary>
        internal static void Notify(string message)
        {
            BlueprintOffsetPlugin.LogToolbox("[提示] " + message);
            try { UIRealtimeTip.Popup(message, false, 0); } catch { }
        }
    }

    /// <summary>
    /// 记录每颗行星最近的整星改造状态（矿脉是否处于“已填埋”）。
    /// 只信任本会话内的记录：读取存档/新建游戏（GameMain.data 被替换）时自动清空。
    /// **未知状态一律按「未填埋」处理** —— 首次按键填埋（幂等、可重复执行），
    /// 绝不因“铺过地皮”等启发式误判而直接执行破坏性的整星还原。
    /// </summary>
    internal static class VeinReformTracker
    {
        /// <summary>planetId → 矿脉当前是否处于“已填埋”状态</summary>
        private static readonly Dictionary<int, bool> BuriedState = new Dictionary<int, bool>();
        /// <summary>当前 GameData 引用：读取存档/新建游戏后引用会变化，此时缓存失效</summary>
        private static GameData _lastGameData;

        private static void SyncSaveSwitch()
        {
            GameData data = null;
            try { data = GameMain.data; } catch { }
            if (!ReferenceEquals(_lastGameData, data))
            {
                BuriedState.Clear();
                _lastGameData = data;
            }
        }

        public static void SetBuried(int planetId, bool buried)
        {
            SyncSaveSwitch();
            BuriedState[planetId] = buried;
        }

        /// <summary>当前行星矿脉是否处于“已填埋”状态（仅信本会话记录；未知 = 未填埋）。</summary>
        public static bool IsBuried(PlanetFactory factory)
        {
            if (factory == null || factory.planet == null) { return false; }
            int planetId = factory.planet.id;

            SyncSaveSwitch();
            bool buried;
            if (BuriedState.TryGetValue(planetId, out buried)) { return buried; }

            // 没有“矿脉确已掩埋”的记录时一律按未填埋处理：
            // reformData 非零只说明玩家铺过地皮（普通地基工具写入），不代表矿脉已掩埋，
            // 绝不能据此跳过填埋直接走破坏性的 PlanetReformRevert。
            return false;
        }
    }

    /// <summary>
    /// 填埋 / 恢复核心逻辑。底层完全复用游戏沙盒模式的原生功能：
    ///   填埋矿脉 = PlanetFactory.PlanetReformAll(type, color, bury: true, keepVeges: false) —— 沙盒“改造整星·掩埋矿脉”
    ///   （0.10.35.29642 起新增第 4 参 keepVeges=保留植被；传 false 保持与旧版完全一致的行为）
    ///   恢复矿脉 = PlanetFactory.PlanetReformRevert()                      —— 沙盒“还原整星改造”
    /// 与沙盒一致：不消耗地基/土堆；矿脉被地表覆盖或重新挖出，资源储量不变。
    /// </summary>
    internal static class VeinReformService
    {
        /// <summary>快捷键入口：第一次按填埋，第二次按恢复</summary>
        public static void ToggleCurrentPlanet()
        {
            PlanetData planet = GameMain.localPlanet;
            PlanetFactory factory = planet != null ? planet.factory : null;
            if (factory == null) { return; }

            if (!VeinReformTracker.IsBuried(factory))
            {
                BuryVeins(planet, factory);
            }
            else
            {
                RestoreVeins(planet, factory);
            }
        }

        /// <summary>填埋当前行星全部矿脉</summary>
        public static void BuryVeins(PlanetData planet, PlanetFactory factory)
        {
            int type, color;
            ResolveStyle(factory, out type, out color);
            BlueprintOffsetPlugin.LogToolbox("[填埋] " + planet.displayName + " (id=" + planet.id + ") PlanetReformAll(type=" + type + ", color=" + color + ", bury=true)");

            factory.PlanetReformAll(type, color, true, false); // keepVeges=false：0.10.35.29642 新参，保持旧行为
            VeinReformTracker.SetBuried(planet.id, true);

            VeinBurierFeature.Notify(DSPBlueprintOffset.L10n.T(
                "已填埋「" + planet.displayName + "」的矿脉，再按 " + VeinBurierFeature.HotkeyDisplay + " 恢复矿脉",
                "Veins of \"" + planet.displayName + "\" buried — press " + VeinBurierFeature.HotkeyDisplay + " to restore"));
        }

        /// <summary>恢复当前行星全部矿脉</summary>
        public static void RestoreVeins(PlanetData planet, PlanetFactory factory)
        {
            BlueprintOffsetPlugin.LogToolbox("[恢复] " + planet.displayName + " (id=" + planet.id + ") PlanetReformRevert()");

            factory.PlanetReformRevert();
            VeinReformTracker.SetBuried(planet.id, false);

            VeinBurierFeature.Notify(DSPBlueprintOffset.L10n.T(
                "已恢复「" + planet.displayName + "」的矿脉，再按 " + VeinBurierFeature.HotkeyDisplay + " 填埋矿脉",
                "Veins of \"" + planet.displayName + "\" restored — press " + VeinBurierFeature.HotkeyDisplay + " to bury"));
        }

        /// <summary>
        /// 解析整星改造使用的地面类型/颜色。
        /// 配置为 -1（默认）时自动保持当前外观：取行星上占比最高的非零样式；
        /// 若行星基本未改造则使用 (0,0)（原生地面）。
        /// </summary>
        private static void ResolveStyle(PlanetFactory factory, out int outType, out int outColor)
        {
            int cfgType = VeinBurierFeature.GroundType != null ? VeinBurierFeature.GroundType.Value : -1;
            int cfgColor = VeinBurierFeature.GroundColor != null ? VeinBurierFeature.GroundColor.Value : -1;
            if (cfgType >= 0 && cfgColor >= 0) { outType = cfgType; outColor = cfgColor; return; }

            PlatformSystem ps = factory.platformSystem;
            if (ps == null || ps.reformData == null)
            {
                // 行星从未改造过 → 保持原生地面
                outType = cfgType >= 0 ? cfgType : 0;
                outColor = cfgColor >= 0 ? cfgColor : 0;
                return;
            }

            int total = ps.reformData.Length;
            if (total <= 0) { outType = 0; outColor = 0; return; }

            int nonzero = 0;
            Dictionary<int, int> styleCount = new Dictionary<int, int>();

            // 多线程统计：GetReformType/GetReformColor 是纯 byte[] 读（IL 验证 = reformData[i]>>5 / &31），
            // 各下标完全独立，按区间分块并行计数，块序合并；任何异常整体回退串行重扫（结果以串行为准）。
            bool parallelDone = false;
            if (total >= 65536 && Environment.ProcessorCount > 1)
            {
                try
                {
                    int workers = Math.Min(8, Environment.ProcessorCount);
                    int chunk = (total + workers - 1) / workers;
                    var partCounts = new Dictionary<int, int>[workers];
                    var partNonzero = new int[workers];
                    System.Threading.Tasks.Parallel.For(0, workers, w =>
                    {
                        var local = new Dictionary<int, int>();
                        int from = w * chunk;
                        int to = Math.Min(total, from + chunk);
                        int nz = 0;
                        for (int i = from; i < to; i++)
                        {
                            int type = ps.GetReformType(i);
                            int color = ps.GetReformColor(i);
                            if (type == 0 && color == 0) { continue; }
                            nz++;
                            int key = type * 1000 + color;
                            int c;
                            local.TryGetValue(key, out c);
                            local[key] = c + 1;
                        }
                        partNonzero[w] = nz;
                        partCounts[w] = local;
                    });

                    for (int w = 0; w < workers; w++)
                    {
                        nonzero += partNonzero[w];
                        if (partCounts[w] == null) { continue; }
                        foreach (KeyValuePair<int, int> kv in partCounts[w])
                        {
                            int c;
                            styleCount.TryGetValue(kv.Key, out c);
                            styleCount[kv.Key] = c + kv.Value;
                        }
                    }
                    parallelDone = true;
                }
                catch
                {
                    nonzero = 0;
                    styleCount.Clear();
                }
            }

            if (!parallelDone)
            {
                for (int i = 0; i < total; i++)
                {
                    int type = ps.GetReformType(i);
                    int color = ps.GetReformColor(i);
                    if (type == 0 && color == 0) { continue; }
                    nonzero++;
                    int key = type * 1000 + color;
                    int c;
                    styleCount.TryGetValue(key, out c);
                    styleCount[key] = c + 1;
                }
            }

            if (nonzero * 2 > total && styleCount.Count > 0)
            {
                int bestKey = 0, best = 0;
                foreach (KeyValuePair<int, int> kv in styleCount)
                {
                    if (kv.Value > best)
                    {
                        best = kv.Value;
                        bestKey = kv.Key;
                    }
                }
                outType = bestKey / 1000;
                outColor = bestKey % 1000;
                return;
            }

            // 行星以原生地面为主 → 保持原生
            outType = cfgType >= 0 ? cfgType : 0;
            outColor = cfgColor >= 0 ? cfgColor : 0;
        }
    }

    /// <summary>
    /// 观察本机发生的每一次“整星改造 / 还原改造”（快捷键触发或游戏沙盒原生触发），
    /// 同步矿脉填埋状态，保证快捷键切换方向判断始终正确。
    /// </summary>
    internal static class ReformObserverPatches
    {
        [HarmonyPatch(typeof(PlanetFactory))]
        internal static class PlanetReformObserver
        {
            [HarmonyPostfix]
            [HarmonyPatch(nameof(PlanetFactory.PlanetReformAll))]
            public static void PlanetReformAll_Postfix(PlanetFactory __instance, bool bury)
            {
                // 双向记录：沙盒“改造但不掩埋”(bury=false) 时矿脉是露出的，
                // 不记录会导致 tracker 状态过期、下次按键方向判反
                VeinReformTracker.SetBuried(__instance.planetId, bury);
            }

            [HarmonyPostfix]
            [HarmonyPatch(nameof(PlanetFactory.PlanetReformRevert))]
            public static void PlanetReformRevert_Postfix(PlanetFactory __instance)
            {
                VeinReformTracker.SetBuried(__instance.planetId, false);
            }
        }
    }
}
