// RunBehaviorDefenseGroundBoundsGuard — 联机(Nebula)地面敌人战斗数组越界兜底。
//
// 崩溃点：EnemyUnitComponent.RunBehavior_Defense_Ground [IL_020A 附近]，IndexOutOfRangeException：
//   按 ESkillType 分支读取弹丸池：skillSystem.<fighterPlasmas/...>.buffer[loc12]
//   IL_020a: ldarg.2 ; ldfld SkillSystem::fighterPlasmas ; ldfld DataPoolRenderer`1::buffer ; ldloc.s 12 ; ldelem
//   loc12（弹丸索引）来自敌人数据；联机第一帧敌人/弹丸池尚未同步到位时索引越界 → 整个并行敌人 tick 崩。
//   归因仅 NebulaPatcher（EnemyDFGroundSystem_Transpiler 改写 _enemy_ground_unit_parallel）；原版单机不触发。
// 修复：在每处「ldfld buffer ; ldloc idx ; ldelem/ldelema」前插入无符号越界检查：
//   dup ; ldlen ; conv.i4 ; ldloc idx ; ble.un → 尾部 trampoline(pop; ret)
//   栈在 ldfld buffer 后为 [buffer]；检查后仍留 [buffer]，合法则原样 ldelem，越界(含负索引)则弹掉 buffer 直接 ret，
//   等价「这帧跳过该敌人的防御行为」，不崩。本方法 switch 分支里 5 处 ldelem 弹丸池读（索引均 loc12）全部守卫；
//   另 5 处 ldelema 在 Monitor 锁定的 try 块内（不同路径、非本崩溃），从 try 内 br 非法且漏锁，故不碰。
// 自动跳过：这是纯越界守卫——索引合法时检查恒不触发、零行为改动。Nebula 修好同步后索引不再越界，本补丁自然失效（ inert），
//   无需手动移除；若未来游戏/Nebula 改写使匹配模式消失，则找不到访问点、原样返回不抛错（graceful skip）。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    [HarmonyPatch(typeof(EnemyUnitComponent), nameof(EnemyUnitComponent.RunBehavior_Defense_Ground))]
    internal static class Patch_RunBehaviorDefenseGroundBoundsGuard
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var codes = new List<CodeInstruction>(instructions);

            // 1) 收集所有「ldfld DataPoolRenderer`1::buffer ; ldloc idx ; ldelem」访问点（仅按值读 ldelem）。
            //    插入点 = 索引加载指令(ldloc)的位置；此时栈顶为 [buffer]。
            //    安全约束：只守卫 try/catch/finally 之外的点。ldelema（取地址）那 5 处都在 Monitor.Enter 锁定的 try 块内，
            //    从 try 内 br 出去是非法 IL（须 leave）且会漏释放锁——故排除 ldelema、并用异常块深度过滤。
            //     reported 崩溃 IL_020A 正是 switch 分支里的 ldelem（fighterPlasmas），在 try 之外，覆盖到。
            var sites = new List<KeyValuePair<int, CodeInstruction>>();
            int exDepth = 0;
            for (int i = 0; i < codes.Count - 2; i++)
            {
                var c = codes[i];
                if (c.blocks != null)
                    foreach (var b in c.blocks)
                    {
                        if (b.blockType == ExceptionBlockType.BeginExceptionBlock) exDepth++;
                        else if (b.blockType == ExceptionBlockType.EndExceptionBlock) exDepth--;
                    }
                if (exDepth != 0) continue;               // try/catch/finally 内的点不守卫

                if (c.opcode != OpCodes.Ldfld || !(c.operand is FieldInfo fi) ||
                    fi.Name != "buffer" || fi.DeclaringType == null ||
                    !fi.DeclaringType.Name.StartsWith("DataPoolRenderer"))
                    continue;

                var idxLoad = codes[i + 1];
                if (!IsLdloc(idxLoad)) continue;          // 索引必须是局部加载，便于复刻
                if (codes[i + 2].opcode != OpCodes.Ldelem) continue;   // 仅 ldelem，排除锁内 ldelema

                sites.Add(new KeyValuePair<int, CodeInstruction>(i + 1, idxLoad));
            }

            // 自动跳过：模式消失（游戏/Nebula 改版）则原样返回，不抛错。
            if (sites.Count == 0)
            {
                BlueprintOffsetPlugin.LogToolbox("[联机崩溃兜底] RunBehavior_Defense_Ground 未找到弹丸池访问点，跳过（可能已被官方/联机修复）");
                return codes;
            }

            // 2) 尾部 trampoline：pop(弹掉 buffer) ; ret。挂在最后一条 ret 之后，自然流不会落入，仅守卫分支可达。
            var exitLbl = il.DefineLabel();
            var popIns = new CodeInstruction(OpCodes.Pop);
            popIns.labels.Add(exitLbl);
            codes.Add(popIns);
            codes.Add(new CodeInstruction(OpCodes.Ret));

            // 3) 逆序插入守卫，保持前面的插入点索引稳定。
            //    dup ; ldlen ; conv.i4 ; <复刻索引加载> ; ble.un → exitLbl
            //    ble.un：栈 [len, idx]，len<=idx(无符号)即越界（负索引按无符号为巨值 likewise 命中）。
            for (int k = sites.Count - 1; k >= 0; k--)
            {
                int at = sites[k].Key;
                var idxLoad = sites[k].Value;
                var guard = new List<CodeInstruction>
                {
                    new CodeInstruction(OpCodes.Dup),
                    new CodeInstruction(OpCodes.Ldlen),
                    new CodeInstruction(OpCodes.Conv_I4),
                    new CodeInstruction(idxLoad.opcode, idxLoad.operand),
                    new CodeInstruction(OpCodes.Ble_Un, exitLbl),
                };
                codes.InsertRange(at, guard);
            }

            BlueprintOffsetPlugin.LogToolbox(
                $"[联机崩溃兜底] RunBehavior_Defense_Ground 弹丸池越界守卫：sites={sites.Count} guarded（索引合法时恒不触发，Nebula 修复后自动失效）");
            return codes;
        }

        private static bool IsLdloc(CodeInstruction c)
        {
            return c.opcode == OpCodes.Ldloc || c.opcode == OpCodes.Ldloc_S ||
                   c.opcode == OpCodes.Ldloc_0 || c.opcode == OpCodes.Ldloc_1 ||
                   c.opcode == OpCodes.Ldloc_2 || c.opcode == OpCodes.Ldloc_3;
        }
    }
}