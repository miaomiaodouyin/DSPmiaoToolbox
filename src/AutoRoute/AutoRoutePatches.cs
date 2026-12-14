// 自动航路的两条 Harmony 补丁（合并自 DSPAutoRoute.RoutePatches）：
//   1. GalacticTransport.GameTick 后缀 —— 在逻辑线程驱动一次配发（AutoRouteLogic.OnGameTick）。
//   2. StationComponent.DetermineFramingDispatchTime 前缀 —— 按倍率拉长派船轮询间隔
//      （1 = 原生，一次调用都不接管，零开销；>1 才改写返回值）。
using System.Reflection;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    internal static class AutoRoutePatches
    {
        /// <summary>派船轮询倍率（1 = 原生）。由 AutoRouteFeature 写入，前缀里每次读取。</summary>
        internal static int DispatchMult = 1;

        internal static void GameTickPostfix(long time)
        {
            AutoRouteLogic.OnGameTick(time);
        }

        internal static bool FramingDispatchPrefix(long time, int priorityIndex, ref bool __result)
        {
            int mult = DispatchMult;
            if (mult <= 1) return true;   // 原生路径，完全不接管
            int baseInterval = priorityIndex == 1 ? 10 : ((priorityIndex == 2 || priorityIndex == 3) ? 30 : 60);
            __result = (time % (baseInterval * mult) == 0);
            return false;
        }

        /// <summary>由 BlueprintOffsetPlugin.Awake 调用（_harmony 已建）。返回是否两条都挂上。</summary>
        internal static bool Attach(HarmonyLib.Harmony harmony)
        {
            if (harmony == null) return false;
            bool ok = false;
            try
            {
                MethodInfo mTick = AccessTools.Method(typeof(GalacticTransport), "GameTick");
                MethodInfo mPrefix = AccessTools.Method(typeof(AutoRoutePatches), "GameTickPostfix");
                if (mTick != null && mPrefix != null)
                {
                    harmony.Patch(mTick, postfix: new HarmonyMethod(mPrefix));
                    ok = true;
                }
                else AutoRouteFeature.Log("未找到 GalacticTransport.GameTick，自动配发不会自动轮询（手动按钮仍可用）");
            }
            catch (System.Exception ex) { AutoRouteFeature.Log("GameTick 补丁失败：" + ex.Message); }

            try
            {
                MethodInfo mDisp = AccessTools.Method(typeof(StationComponent), "DetermineFramingDispatchTime");
                MethodInfo mPre = AccessTools.Method(typeof(AutoRoutePatches), "FramingDispatchPrefix");
                if (mDisp != null && mPre != null)
                {
                    harmony.Patch(mDisp, prefix: new HarmonyMethod(mPre));
                }
                else AutoRouteFeature.Log("未找到 StationComponent.DetermineFramingDispatchTime，轮询倍率不生效");
            }
            catch (System.Exception ex) { AutoRouteFeature.Log("DetermineFramingDispatchTime 补丁失败：" + ex.Message); }

            return ok;
        }
    }
}