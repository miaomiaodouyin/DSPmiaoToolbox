// DSPMiaoToolbox —— 屏蔽官方异常统计检查（隐藏功能：README / UI / 功能列表均不提及）
// 实现参考工作区 DSPDouDizhu v2.8.9 的 AbnormalityGuard（DSPDouDizhu\src\VFInputBlock.cs:46-93）。
// 游戏的 ABN_* 异常统计检查（ABN.GameAbnormalityData_0925.TriggerAbnormality）一旦把记录写进存档：
//   - PropertyLogic.get_active = NothingAbnormal() && isSelfFormalGame → 元数据停止贡献；
//   - AchievementLogic.get_active 同因 → 成就检测禁用；
//   - 元数据面板红字“当前存档统计数据存在异常，该星区已停止贡献元数据”。
// 双保险修复：
//   ① 前缀补丁拦截 TriggerAbnormality → 异常记录永不写入（含官方 Debug.LogWarning 噪声）；
//   ② Tick() 在游戏数据加载后的首帧调 ClearAbnormality(0) 官方 API 清空已有记录
//      （等价官方 clearAllAbnormality 路径；存档里的脏数据一次性洗净并随保存落盘）。
// 配置 cfg「屏蔽异常检查/AbnormalityGuard」Enabled=true 开启（默认）；关闭后两项全部还原官方行为。
// IL 依据：UIPropertyWindow._OnOpen 红字分支 = !NothingAbnormal()；
// GameScenarioLogic.GameTick 的 clearAllAbnormality 一次性走 ClearAbnormality(0)。
using System;
using BepInEx.Configuration;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    [HarmonyPatch]
    internal static class AbnormalityGuard
    {
        private static ConfigEntry<bool> _enabled;

        /// <summary>已清洗过的 GameData 实例（存档重载会换新实例，重新清洗）。</summary>
        private static GameData _clearedFor;

        internal static void Init(ConfigFile config)
        {
            _enabled = config.Bind("屏蔽异常检查/AbnormalityGuard", "Enabled", true,
                "屏蔽官方异常统计检测：拦截异常记录写入并自动清空存档中已有的异常数据（元数据与成就恢复正常判定）");
        }

        /// <summary>配置开关（Init 未跑或配置缺失时按关闭处理，还原官方行为）。</summary>
        internal static bool Enabled
        {
            get { return _enabled != null && _enabled.Value; }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(ABN.GameAbnormalityData_0925), "TriggerAbnormality")]
        public static bool BeforeTriggerAbnormality()
        {
            // 返回 false 跳过官方记录；配置关闭时放行官方检测
            return !Enabled;
        }

        /// <summary>BlueprintOffsetPlugin.Update 每帧调用（开销 = 两次判空 + 一次引用比较）。</summary>
        public static void Tick()
        {
            if (!Enabled) return;
            GameData data = GameMain.data;
            if (data == null || data.abnormalData == null) return;
            if (ReferenceEquals(data, _clearedFor)) return;
            _clearedFor = data;
            try
            {
                data.abnormalData.ClearAbnormality(0); // 官方 API：清空全部异常记录
                BlueprintOffsetPlugin.LogToolbox("[异常屏蔽] 已清空本存档的异常统计数据（元数据/成就恢复正常判定）");
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolbox("[异常屏蔽] 清空异常统计数据失败：" + ex.Message);
            }
        }
    }
}
