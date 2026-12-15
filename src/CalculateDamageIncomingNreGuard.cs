// CalculateDamageIncomingNreGuard — 原版 NullReferenceException 修复（地面战斗等离子攻击路径）。
//
// 崩溃点：SkillSystem.CalculateDamageIncoming [IL_00FA]，游戏 0.10.35.29659 原版 bug：
//   目标 type==4(Enemy) 且非巢穴星球时：
//   IL_00e0..00f8: baseComp = factory.enemySystem.bases[enemyData.owner]   // ObjectPool.get_Item，可返回 null
//   IL_00fa: ldloc baseComp ; ldfld DFGBaseComponent::id                    // 不判空 → NRE → 整个 CombatGround tick 崩
//   （IL_010d 处其实有 baseComp 判空，但判空在 id 解引用【之后】，救不了 IL_00fa）
// 触发：敌人单位仍引用一个已被摧毁/同步移除的地面基地(owner>0)，bases[owner]==null。
//   联机(Nebula)基地拆除与敌人 tick 的时序窗口最易暴露。调用方 RunBehavior_Engage_AttackPlasma_Ground。
// 修复：在 IL_00fa 的 id 解引用前插入 ldloc baseComp ; brfalse → 既有判空块(IL_010d)。
//   baseComp 为 null 时跳到 IL_010d（ldloc baseComp; brfalse → IL_0137 返回原伤害），跳过 evolve 减伤，等价原版意图。
//   baseComp 是 class 引用（非托管引用），brfalse 直接判空即可，无需 conv.u。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    [HarmonyPatch(typeof(SkillSystem), nameof(SkillSystem.CalculateDamageIncoming))]
    internal static class Patch_CalculateDamageIncomingNreGuard
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var codes = new List<CodeInstruction>(instructions);

            // 1) 找 "callvirt ObjectPool`1<DFGBaseComponent>::get_Item(int32)"
            int callIdx = -1;
            for (int i = 0; i < codes.Count; i++)
            {
                var c = codes[i];
                if (c.opcode == OpCodes.Callvirt && c.operand is MethodInfo mi &&
                    mi.Name == "get_Item" && mi.DeclaringType != null &&
                    mi.DeclaringType.Name.StartsWith("ObjectPool") &&
                    mi.DeclaringType.IsGenericType &&
                    mi.DeclaringType.GetGenericArguments().Length == 1 &&
                    mi.DeclaringType.GetGenericArguments()[0].Name == "DFGBaseComponent")
                { callIdx = i; break; }
            }
            if (callIdx < 0)
                throw new InvalidOperationException("CalculateDamageIncomingNreGuard: bases.get_Item call not found — game version changed?");

            // 2) 结果存进局部（stloc / stloc.s）
            int stIdx = callIdx + 1;
            if (!(codes[stIdx].opcode == OpCodes.Stloc || codes[stIdx].opcode == OpCodes.Stloc_S))
                throw new InvalidOperationException("CalculateDamageIncomingNreGuard: expected stloc after get_Item");
            var baseLocal = (LocalBuilder)codes[stIdx].operand;

            // 3) 崩溃使用点：第一个 "ldloc baseLocal ; ldfld DFGBaseComponent::id"
            int useIdx = -1;
            for (int i = stIdx + 1; i < codes.Count - 1; i++)
            {
                var a = codes[i]; var b = codes[i + 1];
                bool loads = IsLdloc(a, baseLocal);
                bool idFld = b.opcode == OpCodes.Ldfld && b.operand is FieldInfo fi &&
                             fi.Name == "id" && fi.DeclaringType?.Name == "DFGBaseComponent";
                if (loads && idFld) { useIdx = i; break; }
            }
            if (useIdx < 0)
                throw new InvalidOperationException("CalculateDamageIncomingNreGuard: baseComp.id use site not found");

            // 4) 既有判空块："ldloc baseLocal ; brfalse(.s)"（IL_010d），作为守卫跳转目标
            int nullIdx = -1;
            for (int i = useIdx + 1; i < codes.Count - 1; i++)
            {
                var a = codes[i]; var b = codes[i + 1];
                if (IsLdloc(a, baseLocal) && (b.opcode == OpCodes.Brfalse || b.opcode == OpCodes.Brfalse_S))
                { nullIdx = i; break; }
            }
            if (nullIdx < 0)
                throw new InvalidOperationException("CalculateDamageIncomingNreGuard: existing null-check block not found");

            // 5) 在 id 解引用前插入 ldloc baseLocal ; brfalse → 既有判空块。
            //    HarmonyX Cecil 路径分支操作数必须是 Label（同 TickSkillNreGuard 的关键 2）。
            CodeInstruction nullIns = codes[nullIdx];
            var nullLbl = il.DefineLabel();
            nullIns.labels.Add(nullLbl);
            codes.InsertRange(useIdx, new List<CodeInstruction>
            {
                new CodeInstruction(OpCodes.Ldloc, baseLocal),
                new CodeInstruction(OpCodes.Brfalse, nullLbl),
            });

            BlueprintOffsetPlugin.LogToolbox(
                $"[原版崩溃修复] CalculateDamageIncoming 判空补丁：get_Item@{callIdx} idUse@{useIdx} nullCheck@{nullIdx} guarded=1");
            return codes;
        }

        private static bool IsLdloc(CodeInstruction c, LocalBuilder lb)
        {
            if (c.opcode == OpCodes.Ldloc || c.opcode == OpCodes.Ldloc_S)
                return c.operand is LocalBuilder o && o == lb;
            // ldloc.0..3 无 operand，按 LocalBuilder.LocalIndex 匹配
            int idx = -1;
            if (c.opcode == OpCodes.Ldloc_0) idx = 0;
            else if (c.opcode == OpCodes.Ldloc_1) idx = 1;
            else if (c.opcode == OpCodes.Ldloc_2) idx = 2;
            else if (c.opcode == OpCodes.Ldloc_3) idx = 3;
            return idx >= 0 && lb.LocalIndex == idx;
        }
    }
}