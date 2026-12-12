// TickSkillNreGuard — 原版 NullReferenceException 修复（原独立模组 DSPFixTickSkillNRE 0.1.1 并入工具箱）。
//
// 崩溃点：LocalGeneralProjectile.TickSkillLogic [IL_1992]，游戏 0.10.35.29xxx 原版 bug：
//   IL_1977: V_67 = skillSystem.DamageGroundObjectByLocalCaster(...)  // 返回 CombatStat&（托管引用），可为 null
//            （目标 id<=0 已死或 isInvincible 时返回 null）
//   IL_1994/19A6/19B8: ldloc V_67 ; ldflda CombatStat::lastImpact    // 不判空 → NRE → 整个游戏 tick 崩
// 修复：在每个使用点前插入 ldloc <结果局部> ; conv.u ; brfalse → ret
//   conv.u 把托管引用转成 native int，判空才是 ECMA 合法的；裸 brfalse 在 Mono 上对托管引用不可靠
//   （0.1.0 版因此补丁无效，仍在 IL_1992 崩，0.1.1 起加 conv.u 后验证通过）。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    [HarmonyPatch(typeof(LocalGeneralProjectile), nameof(LocalGeneralProjectile.TickSkillLogic))]
    internal static class Patch_TickSkillNreGuard
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var codes = new List<CodeInstruction>(instructions);

            // 1) 找 "callvirt CombatStat& SkillSystem::DamageGroundObjectByLocalCaster(...)"
            MethodInfo dmg = null;
            int callIdx = -1;
            for (int i = 0; i < codes.Count; i++)
            {
                var c = codes[i];
                if (c.opcode == OpCodes.Callvirt && c.operand is MethodInfo mi &&
                    mi.Name == "DamageGroundObjectByLocalCaster" && mi.DeclaringType?.Name == "SkillSystem")
                { dmg = mi; callIdx = i; break; }
            }
            if (dmg == null)
                throw new InvalidOperationException("TickSkillNreGuard: DamageGroundObjectByLocalCaster call not found — game version changed?");

            // 2) 下一条必须把结果存进局部变量（stloc / stloc.s N）
            int stIdx = callIdx + 1;
            if (!(codes[stIdx].opcode == OpCodes.Stloc || codes[stIdx].opcode == OpCodes.Stloc_S))
                throw new InvalidOperationException("TickSkillNreGuard: expected stloc after DamageGroundObjectByLocalCaster");
            var targetLocal = (LocalBuilder)codes[stIdx].operand;

            // 3) 找全部后续 "ldloc <targetLocal> ; ldflda CombatStat::lastImpact" 使用点（原版 3 处）
            var useIdxs = new List<int>();
            for (int i = stIdx + 1; i < codes.Count - 1; i++)
            {
                var a = codes[i]; var b = codes[i + 1];
                bool loadsLocal =
                    (a.opcode == OpCodes.Ldloc || a.opcode == OpCodes.Ldloc_S || a.opcode == OpCodes.Ldloc_0 ||
                     a.opcode == OpCodes.Ldloc_1 || a.opcode == OpCodes.Ldloc_2 || a.opcode == OpCodes.Ldloc_3) &&
                    a.operand is LocalBuilder lb && lb == targetLocal;
                bool lastImpact = b.opcode == OpCodes.Ldflda && b.operand is FieldInfo fi &&
                    fi.Name == "lastImpact" && fi.DeclaringType?.Name == "CombatStat";
                if (loadsLocal && lastImpact) useIdxs.Add(i);
            }
            if (useIdxs.Count == 0)
                throw new InvalidOperationException("TickSkillNreGuard: lastImpact use site not found");

            // 4) 退出目标：最后一个使用点之后的第一个 ret
            int retIdx = -1;
            for (int i = useIdxs[useIdxs.Count - 1]; i < codes.Count; i++)
                if (codes[i].opcode == OpCodes.Ret) { retIdx = i; break; }
            if (retIdx < 0)
                throw new InvalidOperationException("TickSkillNreGuard: exit ret not found");

            // 5) 逆序在每个使用点前插入 ldloc ; conv.u ; brfalse → ret
            // 关键 1（目标稳定性）：跳转目标必须先把 CodeInstruction 对象取出来固定住，不能在循环里写 codes[retIdx]。
            // 每插入一个守卫（3 条指令）都插在 retIdx 之前，retIdx 会前移 3 —— 循环里再读 codes[retIdx]
            // 拿到的是「当时的第 retIdx 条」，第 2 个守卫会跳到 op_Multiply 的参数链中段（InvalidProgramException），
            // 第 3 个会跳回自己的 ldloc（守卫形同失效，原版 NRE 照旧）。
            // 关键 2（HarmonyX Cecil 路径的分支操作数必须是 Label）：
            //   ILManipulator.Prepare 只在 transpiler 运行【前】把原方法分支的 CodeInstruction operand 转成 Label；
            //   transpiler 新插入的分支若 operand 还是 CodeInstruction，WriteTo 会直接 Emit(Brfalse, CodeInstruction)，
            //   EmitterExtensions 的动态分派器不认这个类型 → "The operand is none of the supported types!"
            //   （游戏内红字报错的根因）。正确做法：il.DefineLabel() 拿真 Label 挂到 ret 指令的 labels 上，
            //   WriteTo 会 MarkLabel 把它钉在 ret 之前。
            CodeInstruction retIns = codes[retIdx];
            var retLbl = il.DefineLabel();
            retIns.labels.Add(retLbl);
            for (int k = useIdxs.Count - 1; k >= 0; k--)
            {
                var guard = new List<CodeInstruction>
                {
                    new CodeInstruction(OpCodes.Ldloc, targetLocal),
                    new CodeInstruction(OpCodes.Conv_U),
                    new CodeInstruction(OpCodes.Brfalse, retLbl),
                };
                codes.InsertRange(useIdxs[k], guard);
            }

            BlueprintOffsetPlugin.LogToolbox(
                $"[原版崩溃修复] TickSkillLogic 判空补丁：call@{callIdx} uses=[{string.Join(",", useIdxs)}] ret@{retIdx} guarded={useIdxs.Count}");
            return codes;
        }
    }
}
