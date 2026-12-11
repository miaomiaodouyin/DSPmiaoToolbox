using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 宇宙讯息功能（0.10.35.29642 官方「宇宙讯息」系统辅助）。
    ///
    /// 原版机制（IL 考据，Assembly-CSharp 0.10.35.29642）：
    ///   - DoodadManager.messages（DoodadData[]）：银河系生成时按种子确定性创建的宇宙讯息。
    ///     每种讯息恰好一个实例：下标 i 的项 cosmicMsgProtoId == i（1..maxProtoId，0 号为 null），
    ///     uPosition 随公转缓慢更新（DoodadData 是引用类型，messages 与 doodadObjPool 共享实例）。
    ///   - DoodadManager.doodadObjPool：全部 doodad 对象的紧凑池（0 号 null，之后依次为
    ///     有效讯息 → 黑雾通信器 → 表面装饰），每项 DoodadData.objId = 池下标。
    ///   - 星图渲染（DoodadStarmapRenderer.Update）分两批：未找到 → undiscoveredArr（「?」未知标记），
    ///     已找到（3520000+cosmicMsgProtoId）→ discoveredArr（原版「宇宙讯息」标记）。
    ///
    /// 三个子功能（全部默认开、仅 cfg/开关行可调、无快捷键）：
    /// 1.「讯息全部标记为已找到」：调用原版 RegisterDoodadObjFounded（只记旗标/记录装饰原型/
    ///    按原版偏好自动钉选，不发任何物品），星图上的未知「?」全部变成原版「宇宙讯息」标记；
    ///    装饰仍靠近后按原版「获取物品」领取。
    /// 2.「领取冷却立即完成」：每帧把未到期的 DoodadData.decorationReadyTick 归零，
    ///    靠近讯息后不用等约 1 小时冷却即可领取特殊装饰（long.MaxValue=已领取状态不受影响）。
    /// 3.「星图常亮显示已找到讯息」：后置补丁只把已找到的讯息强制常亮（原版「宇宙讯息」标记），
    ///    未找到的不强显。
    /// </summary>
    internal static class CosmicMsgGuideFeature
    {
        internal static ConfigEntry<bool> ClearCooldown;   // 讯息领取冷却立即完成
        internal static ConfigEntry<bool> StarmapAlwaysShow; // 星图常亮显示已找到讯息
        internal static ConfigEntry<bool> MarkAllFound;    // 讯息全部标记为已找到

        private static bool _errLogged;
        private static System.Reflection.MethodInfo _regFounded;
        /// <summary>RegisterDoodadObjFounded 反射失败标志（一旦失败本局永久停用，避免每帧重查+刷日志）。</summary>
        private static bool _regFoundedFailed;

        /// <summary>由 BlueprintOffsetPlugin.Awake 调用（cfg 节「宇宙讯息引导/CosmicMessageGuide」）。</summary>
        internal static void Init(ConfigFile cfg)
        {
            ClearCooldown = cfg.Bind("宇宙讯息引导/CosmicMessageGuide", "领取冷却立即完成", true,
                "开启后，宇宙讯息与表面装饰品的领取冷却立即结束（原版机制：冷却存在 DoodadData.decorationReadyTick，靠近后要等约 1 小时才能领取装饰；本功能每帧把还没到期的冷却时间归零，讯息 messages[] 与装饰 doodads[] 两个数组都处理）。领取完成后的状态不受影响。默认开启，可在工具箱开关行关闭。");
            StarmapAlwaysShow = cfg.Bind("宇宙讯息引导/CosmicMessageGuide", "星图常亮显示已找到讯息", true,
                "开启后，已找到（靠近领过装饰）的宇宙讯息在星图里按原版「宇宙讯息」标记常亮显示，不受距离/星图显示模式门控；未找到的保持原版行为（显示「?」或隐藏，不会被强制刷出）。默认开启，工具箱开关页「一键领取全部讯息装饰」按钮左侧的开关或 cfg 可调，无快捷键。");
            MarkAllFound = cfg.Bind("宇宙讯息引导/CosmicMessageGuide", "讯息全部标记为已找到", true,
                "开启后，把全部宇宙讯息按原版「找到」流程标记为已找到（调用原版 RegisterDoodadObjFounded：记已探测/已找到旗标、记录装饰原型、按原版偏好自动钉选；不发放任何物品，装饰仍需靠近后按原版「获取物品」领取）。星图上的未知「?」会全部变成原版「宇宙讯息」标记。默认开启，仅 cfg 可调。");

            BlueprintOffsetPlugin.LogToolbox("[宇宙讯息] 已加载：全部讯息按原版流程标记为已找到（默认开）、领取冷却立即完成（默认开）、已找到的讯息星图常亮（默认开，开关页一键领取按钮左侧可切换）。一键领取/星图常亮均无快捷键。");
        }

        /// <summary>
        /// 星图常亮（仅对「已找到」的宇宙讯息生效）：
        /// 原版机制（IL 考据，DoodadStarmapRenderer.Update）：星图标记分两批渲染——
        /// 未找到的进 undiscoveredArr（显示为「?」未知标记），已找到（IsDoodadObjFounded，
        /// 3520000+cosmicMsgProtoId 旗标，靠近领过装饰）的进 discoveredArr（原版「宇宙讯息」标记）。
        /// 本后置只把已找到的讯息强制常亮（不受距离/星图显示模式门控）；未找到的保持原版行为。
        /// </summary>
        [HarmonyPatch(typeof(DoodadManager), "IsDoodadObjVisibleInStarmap")]
        internal static class Patch_StarmapAlwaysShow
        {
            [HarmonyPostfix]
            internal static void Postfix(DoodadManager __instance, DoodadData doodad, ref bool __result)
            {
                if (__result || StarmapAlwaysShow == null || !StarmapAlwaysShow.Value) { return; }
                try
                {
                    if (doodad != null && doodad.cosmicMsgProtoId > 0 &&
                        GameMain.data != null && GameMain.data.guideComplete &&
                        __instance.IsDoodadObjFounded(doodad))
                    {
                        __result = true;   // 已找到的「宇宙讯息」常亮
                    }
                }
                catch { }
            }
        }

        /// <summary>每帧：冷却清零 + 全部标记已找到（由 BlueprintOffsetPlugin.Update 调用）。</summary>
        internal static void Tick()
        {
            try
            {
                ClearDecorationCooldowns();
                MarkAllMessagesFound();
            }
            catch (Exception ex)
            {
                if (!_errLogged)
                {
                    _errLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[宇宙讯息] Tick 异常（只报一次，功能本次会话停用以免刷屏）: " + ex);
                }
            }
        }

        /// <summary>讯息领取冷却开关（工具箱开关行 / cfg 共用）。</summary>
        internal static bool GetClearCooldown()
        {
            return ClearCooldown != null && ClearCooldown.Value;
        }

        internal static void SetClearCooldown(bool v)
        {
            try
            {
                if (ClearCooldown != null && ClearCooldown.Value != v)
                {
                    ClearCooldown.Value = v;
                }
                BuildFeatures.SaveQuiet();
            }
            catch { }
        }

        /// <summary>星图常亮开关（工具箱开关行——一键领取按钮左侧 / cfg 共用）。</summary>
        internal static bool GetStarmapAlways()
        {
            return StarmapAlwaysShow != null && StarmapAlwaysShow.Value;
        }

        internal static void SetStarmapAlways(bool v)
        {
            try
            {
                if (StarmapAlwaysShow != null && StarmapAlwaysShow.Value != v)
                {
                    StarmapAlwaysShow.Value = v;
                }
                BuildFeatures.SaveQuiet();
            }
            catch { }
        }

        /// <summary>
        /// 一键领取全部宇宙讯息装饰（工具箱开关页按钮调用）。
        /// 原版机制（IL 考据，2026-12-07 版复核）：DoodadManager.TryCollectDecoration(DoodadData doodad, bool ignoreDistance)
        /// 是 public 方法——guideComplete + HasDecorationConfig + 冷却≤0（ignoreDistance=true 时不再要求
        /// 靠近）→ 逐个 DecorationVegeIds/DecorationCounts 调 player.vegetableCollection.AddVegeToPlayer
        /// 发放装饰 → 记录冷却（本功能每帧清零，所以全部领取成功，且可再次点击重复领取）。
        /// 讯息与表面装饰分属两个数组：messages[]（type1，cosmicMsgProtoId>0）与
        /// doodads[]（type3，doodadId>0，doodadObjPool 由两者拼接；2026-12-07 更新新增的装饰原型
        /// 全在 doodads[]）——两个数组都要遍历。dfCommunicator（type2，protoId==5）不领。
        /// 返回成功领取的条数。
        /// </summary>
        internal static int CollectAllDecorations()
        {
            GameScenarioLogic scenario = GameMain.gameScenario;
            if (scenario == null || scenario.doodadManager == null) { return -1; }
            DoodadManager dm = scenario.doodadManager;
            int n = 0;
            DoodadData[] msgs = dm.messages; // 宇宙讯息（type 1）
            if (msgs != null)
            {
                for (int i = 1; i < msgs.Length; i++)
                {
                    DoodadData m = msgs[i];
                    if (m == null || m.cosmicMsgProtoId <= 0 || m.objId <= 0) { continue; }
                    try
                    {
                        if (dm.TryCollectDecoration(m, true)) { n++; }   // ignoreDistance=true：全银河一键领取
                    }
                    catch { }
                }
            }
            DoodadData[] dds = dm.doodads; // 表面装饰（type 3）：12/7 更新的新装饰原型都在这里
            if (dds != null)
            {
                for (int i = 1; i < dds.Length; i++)
                {
                    DoodadData d = dds[i];
                    if (d == null || d.protoId <= 0 || d.doodadId <= 0 || d.objId <= 0) { continue; }
                    try
                    {
                        if (dm.TryCollectDecoration(d, true)) { n++; }
                    }
                    catch { }
                }
            }
            return n;
        }

        /// <summary>
        /// 把宇宙讯息装饰的领取冷却立即清零。
        /// 原版机制（IL 考据）：冷却存在 DoodadData.decorationReadyTick（long 游戏刻）；
        /// DoodadManager.GetDecorationCooldownRemainingTicks = decorationReadyTick - gameTick（clamp 0），
        /// CanCollectDecoration/TryCollectDecoration 要求剩余 ≤ 0 才能领取；long.MaxValue 表示
        /// 「已领取完成」的永久状态，不能动。DoodadData 是引用类型，直接改字段即可生效。
        /// </summary>
        private static void ClearDecorationCooldowns()
        {
            if (ClearCooldown == null || !ClearCooldown.Value) { return; }
            GameScenarioLogic scenario = GameMain.gameScenario;
            if (scenario == null || scenario.doodadManager == null) { return; }
            long now = GameMain.gameTick;
            ClearDecorationCooldowns(scenario.doodadManager.messages, now);
            ClearDecorationCooldowns(scenario.doodadManager.doodads, now); // 表面装饰（type 3）同样有冷却
        }

        private static void ClearDecorationCooldowns(DoodadData[] arr, long now)
        {
            if (arr == null) { return; }
            for (int i = 1; i < arr.Length; i++)
            {
                DoodadData m = arr[i];
                if (m == null) { continue; }
                long t = m.decorationReadyTick;
                if (t != long.MaxValue && t > now) { m.decorationReadyTick = now; }  // 立即可领
            }
        }

        /// <summary>
        /// 把全部宇宙讯息按原版「找到」流程标记为已找到（安全：不发物品）。
        /// 原版机制（IL 考据）：DoodadManager.RegisterDoodadObjFounded(DoodadData)（private）只做——
        /// 类型1(讯息)：RegFeatureKey(3500000+cosmicMsgProtoId 已探测) + RegFeatureKey(3520000+… 已找到)；
        /// 类型3(表面装饰)：3510000/3530000+doodadId；然后 SetDoodadSavedProtoId(doodad, protoId)
        /// （让环境改造/星图记住装饰原型）；若 starmapDoodadDisplayMode==1 且 autoPinFoundedDoodad
        /// 且未钉选 → SetDoodadObjPin(doodad, 1)（尊重原版偏好）。装饰奖励由面板「获取物品」
        /// （TryCollectDecoration，走冷却）单独发放，不受本标记影响。
        /// 效果：星图上未找到讯息的未知「?」全部变成原版「宇宙讯息」标记。
        /// 全部标记完后每帧只剩几次 IsDoodadObjFounded 旗标查询，开销可忽略。
        /// </summary>
        private static void MarkAllMessagesFound()
        {
            if (MarkAllFound == null || !MarkAllFound.Value) { return; }
            GameScenarioLogic scenario = GameMain.gameScenario;
            if (scenario == null || scenario.doodadManager == null) { return; }
            DoodadManager dm = scenario.doodadManager;
            DoodadData[] msgs = dm.messages;
            if (msgs == null || msgs.Length <= 1) { return; }
            if (_regFounded == null)
            {
                if (_regFoundedFailed) { return; }   // 反射已确认失败：永久停用，不再每帧重查/重报
                _regFounded = AccessTools.Method(typeof(DoodadManager), "RegisterDoodadObjFounded");
                if (_regFounded == null)
                {
                    _regFoundedFailed = true;
                    BlueprintOffsetPlugin.LogToolbox("[宇宙讯息] 未找到原版 RegisterDoodadObjFounded（游戏版本变动?），「全部标记为已找到」已停用（本局不再重试）。");
                    return;
                }
            }
            for (int i = 1; i < msgs.Length; i++)
            {
                DoodadData m = msgs[i];
                if (m == null || m.cosmicMsgProtoId <= 0 || m.objId <= 0) { continue; }
                if (dm.IsDoodadObjFounded(m)) { continue; }   // 已找到的跳过（含长按领取过的）
                try { _regFounded.Invoke(dm, new object[] { m }); } catch { }
            }
        }
    }
}
