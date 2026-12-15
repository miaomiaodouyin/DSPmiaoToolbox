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
                int cdiTrans = 0, tskTrans = 0;
                if (cdi != null) { var p = Harmony.GetPatchInfo(cdi); if (p != null && p.Transpilers != null) cdiTrans = p.Transpilers.Count; }
                if (tsk != null) { var p = Harmony.GetPatchInfo(tsk); if (p != null && p.Transpilers != null) tskTrans = p.Transpilers.Count; }
                return "{\"cdiFound\":" + (cdi != null ? "true" : "false")
                     + ",\"cdiTranspilers\":" + cdiTrans
                     + ",\"tskTranspilers\":" + tskTrans + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }
    }
}