using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TropicBeltSpacing
{
    /// <summary>
    /// 与其它会改传送带路径的模组做兼容（默认开启，可用 cfg 的 Spacing/UseVanillaGridPath 关掉）。
    ///
    /// 需求：斜拉传送带时要按**原版逻辑的折弯**走线（先经后纬 / 先纬后经两种，R 键切换）。
    /// 但只要装了 LongerBelts 并且开着它的「更改经纬线模式默认跨度」，它就会用自己的
    /// Slerp 节点生成器取代原版网格折线 —— 结果就是折弯变了、R 键也没反应。
    /// 这里把这些函数接管回 PlanetGrid.SnapLineNonAlloc：也就是原版网格折线 + 本模组的间距重采样。
    /// </summary>
    internal static class Compat
    {
        public static string Status = "路径生成：原版网格折弯（R 键可切换）";

        public static void Install(Harmony harmony)
        {
            if (!ModConfig.UseVanillaGridPath.Value)
            {
                Status = "路径生成：未接管其它模组（UseVanillaGridPath = false）";
                return;
            }

            Type type = null;
            try { type = AccessTools.TypeByName("LongerBelts"); }
            catch { type = null; }

            if (type == null)
            {
                Status = "路径生成：原版网格折弯（R 键可切换）";
                return;
            }

            int patched = 0;

            MethodInfo snap = AccessTools.Method(type, "LongerSnapLineNonAlloc");
            if (snap != null)
            {
                try
                {
                    harmony.Patch(snap, new HarmonyMethod(AccessTools.Method(typeof(Compat), "LongerBelts_Snap_Prefix")));
                    patched++;
                }
                catch (Exception e)
                {
                    Plugin.LogError("接管 LongerBelts.LongerSnapLineNonAlloc 失败: " + e.Message);
                }
            }

            MethodInfo geodesic = AccessTools.Method(type, "LongerGeodesic");
            if (geodesic != null)
            {
                try
                {
                    harmony.Patch(geodesic, new HarmonyMethod(AccessTools.Method(typeof(Compat), "LongerBelts_Geodesic_Prefix")));
                    patched++;
                }
                catch (Exception e)
                {
                    Plugin.LogError("接管 LongerBelts.LongerGeodesic 失败: " + e.Message);
                }
            }

            if (patched > 0)
            {
                Status = "路径生成：已接管 LongerBelts（" + patched + " 个函数），改为原版网格折弯 + R 键切换";
                Plugin.LogInfo("[TropicBeltSpacing] " + Status);
            }
            else
            {
                Status = "路径生成：检测到 LongerBelts，但没找到可接管的函数（版本不同？）";
                Plugin.LogInfo("[TropicBeltSpacing] " + Status);
            }
        }

        /// <summary>LongerBelts.LongerSnapLineNonAlloc 的前置：改走原版网格折线（会进入本模组的前置补丁）。</summary>
        public static bool LongerBelts_Snap_Prefix(PlanetGrid planetGrid, Vector3 begin, Vector3 end, int path,
            Vector3[] snaps, ref int swerveIndex, ref int __result)
        {
            // 接管开关每次实时读取（之前只在 Awake 读一次，改 cfg 必须重启才生效）
            if (!ModConfig.UseVanillaGridPath.Value) { return true; }
            if (planetGrid == null || snaps == null) { return true; }
            try
            {
                __result = planetGrid.SnapLineNonAlloc(begin, end, path, snaps, out swerveIndex);
                return false;
            }
            catch (Exception e)
            {
                Plugin.LogError("LongerBelts_Snap_Prefix: " + e.Message);
                return true;
            }
        }

        /// <summary>LongerBelts.LongerGeodesic 的前置：path==2 也交回原版网格折线。</summary>
        public static bool LongerBelts_Geodesic_Prefix(Vector3 begin, Vector3 end, ref int counts, Vector3[] snaps)
        {
            try
            {
                if (!ModConfig.UseVanillaGridPath.Value) { return true; }
                PlanetGrid grid = null;
                PlanetData planet = GameMain.localPlanet;
                if (planet != null && planet.aux != null) { grid = planet.aux.activeGrid; }
                if (grid == null || snaps == null) { return true; }

                int swerve;
                counts = grid.SnapLineNonAlloc(begin, end, 0, snaps, out swerve);
                return false;   // 调用方会直接使用 counts/snaps
            }
            catch (Exception e)
            {
                Plugin.LogError("LongerBelts_Geodesic_Prefix: " + e.Message);
                return true;
            }
        }
    }
}
