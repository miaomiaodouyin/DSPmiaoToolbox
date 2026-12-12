// ---------------------------------------------------------------------------
// NebulaWreckageRespawnShield.cs —— Nebula 死亡重生空引用护盾（3.6.20 新增）
//
// 背景（用户实际崩溃栈，游戏 0.10.35.29659 + Nebula 0.9.24）：
//   玩家死亡重生时（PlayerAction_Death.RespawnLogic → MechaArmorModel.
//   WreckagesRespawnLogic），Nebula 的 prefix
//   (NebulaPatcher.Patches.Dynamic.MechaArmorModel_Patch.WreckagesRespawnLogic_Prefix)
//   把【旧版】ArmorWreckage.RespawnLogic 的逻辑整体内联进了 prefix 并无条件
//   return false 跳过原方法。当前游戏版本已把该逻辑移回 ArmorWreckage.RespawnLogic，
//   且重生时机甲处于碎片状态，partModels/boneModels[armorId]（或其 part_renderer /
//   meshObject / armorObject）可为 null —— Nebula 内联代码不判空 → NRE：
//   System.NullReferenceException at WreckagesRespawnLogic_Prefix [0x00076]。
//
// 修复策略：在同一个目标方法上挂一个【更高优先级】的 prefix（HarmonyPriority.First，
//   保证先于 Nebula 的 prefix 执行），逐残骸判空后调用公开的原版
//   ArmorWreckage.RespawnLogic(tick)（与原版 MechaArmorModel.WreckagesRespawnLogic
//   逐残骸行为完全一致），然后 return false —— 跳过 Nebula 的坏 prefix 和原方法。
//   单残骸模型缺失时只跳过该残骸的复位动画，不再打死重生流程。
//
// 只有检测到 Nebula 在场才挂载；cfg 可关（兼容护盾/Nebula 重生空引用护盾，默认开）。
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal static class NebulaWreckageRespawnShield
    {
        private const string ShieldSection = "兼容护盾/Compatibility Shield";
        private const string ShieldKey = "Nebula 重生空引用护盾/Nebula Wreckage Respawn Shield";

        private static ConfigEntry<bool> _enabled;
        private static int _skipCount;
        private static bool _loggedOnce;

        /// <summary>检测 Nebula 是否在场（按程序集名前缀，大小写不敏感）。
        /// 4.3.5：原来匹配 "NebulaMultiplayerMod" 子串——那是 r2modman 的包名，Nebula 实际
        /// 程序集名是 NebulaModel / NebulaNetwork / NebulaPatcher / NebulaWorld，没有一个含
        /// 该子串 → 检测恒 false，护盾从未挂载（4.3.4 的头条修复在生产中是死代码）。
        /// 改为 "Nebula" 前缀：覆盖现有四个程序集及 NebulaAPI；护盾逻辑与原版等价且逐残骸
        /// 判空，即使只装了 NebulaAPI 而误挂也无副作用。</summary>
        private static bool NebulaPresent()
        {
            try
            {
                Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < all.Length; i++)
                {
                    string n;
                    try { n = all[i].GetName().Name; } catch { continue; }
                    if (!string.IsNullOrEmpty(n) &&
                        n.StartsWith("Nebula", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>Awake 里调用：Nebula 在场且 cfg 开启时挂 prefix。任何失败都不影响主功能。</summary>
        internal static void TryInstall(Harmony harmony, ConfigFile cfg)
        {
            try
            {
                if (harmony == null) return;
                _enabled = cfg == null ? null : cfg.Bind(ShieldSection, ShieldKey, true,
                    "当安装 Nebula 联机模组时，拦截死亡重生（MechaArmorModel.WreckagesRespawnLogic）中的空引用崩溃：" +
                    "Nebula 0.9.x 的 prefix 内联了旧版重生逻辑且不判空，重生时机甲碎片模型的部件/骨骼可为 null。" +
                    "本护盾先于 Nebula 执行，逐残骸判空后走原版 RespawnLogic。未装 Nebula 时不挂任何补丁。");
                if (_enabled != null && !_enabled.Value)
                {
                    LogToolboxSafe("[护盾] 已在 cfg 中关闭（兼容护盾/Nebula 重生空引用护盾），未挂载。");
                    return;
                }
                if (!NebulaPresent())
                {
                    LogToolboxSafe("[护盾] 未检测到 Nebula，不挂载重生空引用护盾。");
                    return;
                }
                MethodInfo target = AccessTools.Method(typeof(MechaArmorModel), "WreckagesRespawnLogic");
                if (target == null)
                {
                    LogToolboxSafe("[护盾] 找不到 MechaArmorModel.WreckagesRespawnLogic，护盾未挂载。");
                    return;
                }
                MethodInfo pre = AccessTools.Method(typeof(NebulaWreckageRespawnShield), nameof(Prefix));
                // priority First(800)：保证先于 Nebula 的默认优先级 prefix 执行；
                // 我们 return false 后 Nebula 的 prefix 与原方法都会被跳过。
                harmony.Patch(target, prefix: new HarmonyMethod(pre) { priority = Priority.First });   // 800，先于 Nebula 的默认 prefix
                LogToolboxSafe("[护盾] Nebula 重生空引用护盾已挂载：MechaArmorModel.WreckagesRespawnLogic（先于 Nebula prefix，逐残骸判空）。");
            }
            catch (Exception ex)
            {
                LogToolboxSafe("[护盾] 挂载失败（不影响其它功能）：" + ex);
            }
        }

        /// <summary>
        /// 原版等价逻辑 + 逐残骸判空。恒 return false：跳过 Nebula 的内联 prefix 与原方法。
        /// 只访问公开 API（all_wreckages / partModels / boneModels / RespawnLogic），
        /// 不碰 ArmorWreckage 的私有 trans/pose 字段。
        /// </summary>
        internal static bool Prefix(MechaArmorModel __instance, int tick)
        {
            List<ArmorWreckage> wrecks = MechaArmorModel.all_wreckages;
            if (wrecks != null && __instance != null)
            {
                for (int i = 0; i < wrecks.Count; i++)
                {
                    ArmorWreckage w = wrecks[i];
                    if (w == null) continue;
                    try
                    {
                        // 与原版 ArmorWreckage.RespawnLogic 相同的解引用链，提前判空
                        if (w.isPart)
                        {
                            PartArmorModel pm = __instance.partModels[w.armorId];
                            if (pm == null || pm.part_renderer == null || pm.transform == null) { Skip(w); continue; }
                        }
                        else
                        {
                            BoneArmorModel bm = __instance.boneModels[w.armorId];
                            if (bm == null || bm.meshObject == null || bm.armorObject == null) { Skip(w); continue; }
                        }
                        w.RespawnLogic(tick);   // 原版公开方法（内部用主玩家模型，行为与原版一致）
                    }
                    catch (Exception)
                    {
                        Skip(w);   // 单残骸失败不拖垮整个重生流程
                    }
                }
            }
            return false;
        }

        private static void Skip(ArmorWreckage w)
        {
            _skipCount++;
            if (!_loggedOnce)
            {
                _loggedOnce = true;
                LogToolboxSafe($"[护盾] 首次跳过缺失机甲模型的残骸复位（armorId={w.armorId} isPart={w.isPart}，累计 {_skipCount}）。" +
                    "这是 Nebula 0.9.x 重生 prefix 不判空导致的问题，本护盾已代为兜底。");
            }
        }

        private static void LogToolboxSafe(string msg)
        {
            try { BlueprintOffsetPlugin.LogToolbox(msg); } catch { }
        }
    }
}
