using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TropicBeltSpacing
{
    // 补丁分成多个类，便于在 Plugin.Awake 里逐个 patch 并逐个报告结果
    // （某个补丁目标签名变了也不会连带其它补丁一起失效）。

    /// <summary>
    /// 1) PlanetGrid.SnapLineNonAlloc 前置补丁 —— 决定传送带节点间距（按回归线分带放大）。
    /// 用 Prefix 而不是 Transpiler，好处是不依赖 IL 指令匹配，游戏小版本更新后不容易失效；
    /// 内部通过 _insideVanilla 标志再调用一次原版方法拿到"细节点"，然后抽稀。
    /// </summary>
    internal static class PatchGridSnap
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlanetGrid), "SnapLineNonAlloc")]
        private static bool Prefix(
            PlanetGrid __instance, Vector3 begin, Vector3 end, int path,
            Vector3[] snaps, ref int swerveIndex, ref int __result)
        {
            return BeltSpacingCore.Prefix(__instance, begin, end, path, snaps, ref swerveIndex, ref __result);
        }
    }

    /// <summary>
    /// 2) PlanetAuxData.SnapLineNonAlloc 后置补丁 —— 兜底：别的 mod（例如 LongerBelts）接管了
    /// 节点生成时，对已生成的节点表再做一次"变稀"，让分带间距依然生效（只删点、不插点）。
    /// </summary>
    internal static class PatchAuxThin
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(PlanetAuxData), "SnapLineNonAlloc")]
        private static void Postfix(
            PlanetAuxData __instance, Vector3 begin, Vector3 end, int path, bool geodesic,
            bool begin_flat, Vector3[] snaps, bool forceVertical, ref float maxGridSlope,
            bool useOldPath, ref int __result)
        {
            BeltSpacingCore.Postfix(__instance, begin, end, path, geodesic, begin_flat, snaps,
                forceVertical, ref maxGridSlope, useOldPath, ref __result);
        }
    }

    /// <summary>
    /// 2.23.16 新增：aux 入口保持高度拉平（修复「Shift 保持高度 + 90° 拐弯带 X 段间隔失效」）。
    /// 背景：保持高度时，间距前置只在 PlanetGrid 层把 end 拉平，但游戏随后调用的
    /// PlanetAuxData.SnapLineNonAlloc 收到的仍是【原始 begin/end】（带高差）。其内部按
    /// 「每节点爬升层数 = 爬升/(节点数-2-起点)」分支：该值落在 [1,2) 时命中原版的
    /// 「楼梯倍增」逻辑——用 Slerp 成对插点把节点密度翻倍且分布不均；落在 ≥2 时更是
    /// 直接把已排好的路径折叠重排。两种都会破坏间距前置排好的均匀节点 —— 表现为
    /// 某一段 pole 密排、另一段长距离无 pole（红框"间隔失效"）。本前缀在 aux 入口把
    /// end 拉平到 begin 半径，使 aux 的爬升=0、半径坡道水平，楼梯分支不再触发；
    /// 间距前置排好的均匀节点原样通过。
    /// </summary>
    [HarmonyPatch(typeof(PlanetAuxData), "SnapLineNonAlloc")]
    internal static class PatchAuxKeepHeight
    {
        [HarmonyPrefix]
        private static void Prefix(Vector3 begin, ref Vector3 end)
        {
            try
            {
                if (!DSPBlueprintOffset.Patch_BeltKeepHeight.KeepHeightActive) { return; }
                float r0 = begin.magnitude;
                float r1 = end.magnitude;
                if (Mathf.Abs(r1 - r0) > 0.01f && r0 > 0.001f)
                {
                    end = end.normalized * r0;
                }
            }
            catch (System.Exception)
            {
            }
        }
    }

    /// <summary>3) BuildTool_Path.DeterminePreviews 后置补丁 —— 自动拉平 / 竖直带拉直。</summary>
    internal static class PatchFlatten
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(BuildTool_Path), "DeterminePreviews")]
        private static void Postfix(BuildTool_Path __instance)
        {
            Flatten.Apply(__instance);
        }
    }

    /// <summary>
    /// 4) 强制连接（无视「太近了」）：两端传送带距离 &lt; 0.4 m 时，游戏把节点判为
    /// TooClose(13) 并拒绝连接。开启 Spacing/ForceConnectTooClose 后，本后置补丁在
    /// 原版检查完成后，把**仅剩的 TooClose 判定**改回 Ok —— 强制把两端的传送带接起来。
    /// 其它任何错误（碰撞、占用、遮挡等）不受影响，仍会正常拦截。
    /// </summary>
    [HarmonyPatch(typeof(BuildTool_Path), "CheckBuildConditions")]
    internal static class PatchForceConnect
    {
        private static void Postfix(BuildTool_Path __instance, ref bool __result)
        {
            // 强制连接是传送带间距功能的一部分：F9 关闭间距时同步失效，
            // 与“关闭 = 完全恢复原版行为”的承诺保持一致（独立开关见 cfg 的 ForceConnectTooClose）
            if (!ModConfig.EnableSpacing.Value) { return; }
            if (!ModConfig.ForceConnectTooClose.Value) { return; }
            List<BuildPreview> bps = __instance.buildPreviews;
            if (bps == null || bps.Count == 0) { return; }

            bool changed = false;
            int fixedCount = 0;
            bool allOk = true;
            for (int i = 0; i < bps.Count; i++)
            {
                BuildPreview p = bps[i];
                if (p == null) { continue; }
                if (p.condition == EBuildCondition.TooClose)
                {
                    p.condition = EBuildCondition.Ok;   // 无视「太近了」，强制允许连接
                    changed = true;
                    fixedCount++;
                }
                else if (p.condition != EBuildCondition.Ok)
                {
                    allOk = false;                       // 还有其它错误 → 不能强行放行
                }
            }
            if (changed && allOk)
            {
                if (!__result) { __result = true; }
                if (BeltSpacingCore.RareLogDue())
                {
                    BeltSpacingCore.LogRare("[TropicBeltSpacing] 强制连接：已清除 " + fixedCount +
                            " 个「太近了」判定（TooClose→Ok），连接放行");
                }
            }
        }
    }
}
