// CombatGuardTestHook — 仿真验证钩子：确认地面战斗空引用护盾已挂载（不依赖日志闸门）。
// 仅反射/查询，不改游戏状态。命令通道 invoke 调用。
using System;
using System.Reflection;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    public static class CombatGuardTestHook
    {
        // 返回 CalculateDamageIncoming / TickSkillLogic 上的补丁统计，确认护盾 transpiler 已应用。
        public static string CdiGuardInfo()
        {
            try
            {
                MethodInfo cdi = typeof(SkillSystem).GetMethod("CalculateDamageIncoming",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                MethodInfo tsk = typeof(LocalGeneralProjectile).GetMethod("TickSkillLogic",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                MethodInfo rbd = typeof(EnemyUnitComponent).GetMethod("RunBehavior_Defense_Ground",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                int cdiTrans = 0, tskTrans = 0, rbdTrans = 0;
                if (cdi != null) { var p = Harmony.GetPatchInfo(cdi); if (p != null && p.Transpilers != null) cdiTrans = p.Transpilers.Count; }
                if (tsk != null) { var p = Harmony.GetPatchInfo(tsk); if (p != null && p.Transpilers != null) tskTrans = p.Transpilers.Count; }
                if (rbd != null) { var p = Harmony.GetPatchInfo(rbd); if (p != null && p.Transpilers != null) rbdTrans = p.Transpilers.Count; }
                return "{\"cdiFound\":" + (cdi != null ? "true" : "false")
                     + ",\"cdiTranspilers\":" + cdiTrans
                     + ",\"tskTranspilers\":" + tskTrans
                     + ",\"rbdFound\":" + (rbd != null ? "true" : "false")
                     + ",\"rbdTranspilers\":" + rbdTrans + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }

        // 强制 JIT RunBehavior_Defense_Ground，验证越界守卫 transpiler 产出的 IL 合法（无 InvalidProgramException）。
        // 补丁在 Awake 挂载、该方法尚未 JIT，PrepareMethod 触发带补丁的 JIT，整段方法体（含尾部 trampoline）都被校验。
        public static string RbdGuardVerify()
        {
            try
            {
                MethodInfo rbd = typeof(EnemyUnitComponent).GetMethod("RunBehavior_Defense_Ground",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (rbd == null) return "{\"rbdFound\":false}";
                int trans = 0; var p = Harmony.GetPatchInfo(rbd); if (p != null && p.Transpilers != null) trans = p.Transpilers.Count;
                System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(rbd.MethodHandle);
                return "{\"rbdFound\":true,\"rbdTranspilers\":" + trans + ",\"jitOk\":true}";
            }
            catch (Exception e) { return "{\"jitOk\":false,\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }
    }
}