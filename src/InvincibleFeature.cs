using System;
using BepInEx.Configuration;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 无敌开关（3.6.16）：机甲无敌 + 玩家建筑无敌（仅工具箱 UI 开关，无快捷键）。
    ///
    /// 机甲无敌（零补丁）：原生 Player.invincibleTicks > 0 即免疫一切伤害——
    /// Mecha.TakeDamage 首行 if(!player.invincible) 才扣血（IL 实证 0.10.35.29642，
    /// 游戏自用该字段做重生保护 PlayerAction_Death.INVINCIBLE_TICKS_AFTER_RESPAWN）。
    /// Tick 每帧补 60，关闭瞬间清 0 立即失效；Player Export/Import 自动持久化。
    ///
    /// 建筑无敌（4 个前缀，HarmonyLib 2.5.5 支持 ref 返回）：伤害全部汇聚 SkillSystem 四入口——
    ///   DamageObject（总闸，内部转发地面/机甲）
    ///   DamageGroundObjectByLocalCaster / DamageGroundObjectByRemoteCaster（地面立即伤害）
    ///   AddCombatStatHPIncoming（导弹/炮弹 HandleRemoving、敌人 RunBehavior_Defense_Ground、
    ///   高斯炮塔 Shoot_Gauss 的缓冲伤害，TickSkillLogic 每帧结算）
    /// IL 实证地面分派：target.type 4=Enemy→enemyPool，6=Craft→craftPool，
    /// 0=Entity→entityPool→CombatStat.hp 扣血（玩家建筑唯一伤害路径）；1/2=植被/矿脉。
    /// 前缀仅拦 ETargetType.Entity（=0 玩家建筑）：黑雾(4)/无人机(6)/植被/矿脉/机甲(15)全部放行。
    /// 三个 CombatStat&amp; 返回方法拦截后返回 Reset 后的 CombatStat.temp（原生 id&lt;=0 时的等价返回）；
    /// 伤害在写入 hp 之前拦截 → HandleZeroHp（摧毁）永不触发 → 无同帧秒杀穿透。
    /// </summary>
    internal static class InvincibleFeature
    {
        internal static ConfigEntry<bool> MechaInvincible;    // 机甲无敌
        internal static ConfigEntry<bool> BuildingInvincible; // 玩家建筑无敌

        private static bool _mechaWasOn;   // 关闭瞬间把 invincibleTicks 清 0（只清一次）

        internal static void Init(ConfigFile cfg)
        {
            try
            {
                MechaInvincible = cfg.Bind("无敌/Invincible", "机甲无敌/Mecha invincible", false,
                    "伊卡洛斯免疫一切伤害（环境/敌人/撞击）。/Icarus takes no damage (environment, enemies, impact).");
                BuildingInvincible = cfg.Bind("无敌/Invincible", "建筑无敌/Building invincible", false,
                    "玩家建筑免疫伤害（黑雾建筑不受影响，照常可打）。/Player buildings are immune (dark fog buildings unaffected).");
            }
            catch (Exception ex) { BlueprintOffsetPlugin.LogToolbox("[无敌开关] 配置绑定失败: " + ex.Message); }
        }

        /// <summary>UI 开关：机甲无敌是否启用（cfg 缺失视为关闭）。</summary>
        internal static bool GetMecha()
        {
            try { return MechaInvincible != null && MechaInvincible.Value; } catch { return false; }
        }

        /// <summary>UI 开关：建筑无敌是否启用（cfg 缺失视为关闭）。</summary>
        internal static bool GetBuilding()
        {
            try { return BuildingInvincible != null && BuildingInvincible.Value; } catch { return false; }
        }

        /// <summary>UI 开关：写机甲无敌状态并落盘。</summary>
        internal static void SetMecha(bool value)
        {
            try
            {
                if (MechaInvincible != null)
                {
                    MechaInvincible.Value = value;
                    BuildFeatures.SaveQuiet();
                }
            }
            catch (Exception ex) { BlueprintOffsetPlugin.LogToolbox("[无敌开关] 写机甲无敌失败: " + ex.Message); }
        }

        /// <summary>UI 开关：写建筑无敌状态并落盘。</summary>
        internal static void SetBuilding(bool value)
        {
            try
            {
                if (BuildingInvincible != null)
                {
                    BuildingInvincible.Value = value;
                    BuildFeatures.SaveQuiet();
                }
            }
            catch (Exception ex) { BlueprintOffsetPlugin.LogToolbox("[无敌开关] 写建筑无敌失败: " + ex.Message); }
        }

        /// <summary>每帧（BlueprintOffsetPlugin.Update 调用）：机甲无敌补原生 invincibleTicks；关闭瞬间清 0 立即失效。</summary>
        internal static void Tick()
        {
            try
            {
                GameData data = GameMain.data;
                Player player = (data != null) ? data.mainPlayer : null;
                if (player == null) { _mechaWasOn = false; return; }
                if (GetMecha())
                {
                    if (player.invincibleTicks < 60) player.invincibleTicks = 60;
                    _mechaWasOn = true;
                }
                else if (_mechaWasOn)
                {
                    player.invincibleTicks = 0;
                    _mechaWasOn = false;
                }
            }
            catch (Exception)
            {
                // 主菜单/读档瞬间 GameMain.data 可能瞬时不可用，静默跳过
            }
        }

        /// <summary>
        /// 建筑无敌前缀组：SkillTarget.type == Entity（玩家建筑）时跳过原伤害逻辑。
        /// 黑雾(Enemy=4)/无人机(Craft=6)/植被(1)/矿脉(2)/机甲(Player=15)全部放行。
        /// </summary>
        [HarmonyPatch]
        internal static class Patch_Invincible
        {
            private static bool Block(ETargetType t)
            {
                return InvincibleFeature.GetBuilding() && t == ETargetType.Entity;
            }

            [HarmonyPrefix]
            [HarmonyPatch(typeof(SkillSystem), nameof(SkillSystem.DamageObject))]
            public static bool DamageObjectPrefix(ref SkillTarget target, ref CombatStat __result)
            {
                if (!Block(target.type)) return true;
                CombatStat.temp.Reset();
                __result = ref CombatStat.temp;
                return false;
            }

            [HarmonyPrefix]
            [HarmonyPatch(typeof(SkillSystem), nameof(SkillSystem.DamageGroundObjectByLocalCaster))]
            public static bool GroundLocalPrefix(ref SkillTargetLocal target, ref CombatStat __result)
            {
                if (!Block(target.type)) return true;
                CombatStat.temp.Reset();
                __result = ref CombatStat.temp;
                return false;
            }

            [HarmonyPrefix]
            [HarmonyPatch(typeof(SkillSystem), nameof(SkillSystem.DamageGroundObjectByRemoteCaster))]
            public static bool GroundRemotePrefix(ref SkillTargetLocal target, ref CombatStat __result)
            {
                if (!Block(target.type)) return true;
                CombatStat.temp.Reset();
                __result = ref CombatStat.temp;
                return false;
            }

            [HarmonyPrefix]
            [HarmonyPatch(typeof(SkillSystem), nameof(SkillSystem.AddCombatStatHPIncoming))]
            public static bool IncomingPrefix(ref SkillTarget obj, ref int __result)
            {
                if (!Block(obj.type)) return true;
                __result = 0;
                return false;
            }
        }
    }
}
