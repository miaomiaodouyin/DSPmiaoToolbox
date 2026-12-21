// UXAssist 联机守卫（4.7.4）：修复 UXAssist BeltSignalPatch+BeltSignalsForBuyOut 在 OnFactoryFrameBegin
// postfix 里的空引用。实锤崩溃点 IL_008b = cargoTraffic.beltCursor（反编译 1.6.5 核对）：
// 联机客户端工厂分步同步/重建时 PlanetFactory 非空但 cargoTraffic 尚为 null，UXAssist 检查了 factory
// 却没检查 factory.cargoTraffic，对其记录的信号传送带做帧首处理时 NRE。
// 守卫策略：prefix 检测「任意非空工厂的 cargoTraffic 为 null」即跳过该 postfix 一帧（瞬时跳过，功能无损）；
// 单机正常游戏中所有工厂 cargoTraffic 均非空，守卫恒放行，零副作用；未装 UXAssist 不挂载。
using System;
using System.Reflection;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    public static class UXAssistBeltSignalGuard
    {
        private static bool _applied;

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;
            try
            {
                Type implType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    implType = asm.GetType("UXAssist.Patches.Factory.BeltSignalPatch+BeltSignalsForBuyOut", false);
                    if (implType != null) break;
                }
                if (implType == null) return; // 未装 UXAssist：不挂
                var method = AccessTools.Method(implType, "GameLogic_OnFactoryFrameBegin_Postfix");
                if (method == null) return;
                var prefix = typeof(UXAssistBeltSignalGuard).GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static);
                harmony.Patch(method, prefix: new HarmonyMethod(prefix));
                LogToolboxInfoMsg("UXAssistBeltSignalGuard 已挂载（信号传送带帧首空引用守卫）");
            }
            catch (Exception ex)
            {
                LogToolboxWarning("UXAssistBeltSignalGuard 挂载失败（不影响其它功能）: " + ex.Message);
            }
        }

        // 返回 false = 跳过 UXAssist 的 postfix。仅拦截「有工厂 cargoTraffic 未就绪」的帧。
        private static bool Prefix()
        {
            try
            {
                var factories = GameMain.data?.factories;
                if (factories == null) return true;
                foreach (var factory in factories)
                {
                    if (factory != null && factory.cargoTraffic == null)
                        return false; // 该帧工厂未就绪，跳过避免 NRE
                }
                return true;
            }
            catch
            {
                return true; // 守卫自身出错时放行
            }
        }

        private static void LogToolboxInfoMsg(string message) { BlueprintOffsetPlugin.LogToolbox(message); }
        private static void LogToolboxWarning(string message) { BlueprintOffsetPlugin.LogToolboxWarning(message); }
    }
}
