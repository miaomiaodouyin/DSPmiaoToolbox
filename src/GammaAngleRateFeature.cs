// GammaAngleRateFeature —— 射线接收站「角度计算倍率」（用户 m07572）。
//
// 原版机制（反编译实证，PowerGeneratorComponent.EnergyCap_Gamma_Req，decomp\PowerGeneratorComponent.cs:411-424）：
//   currentStrength = clamp01( (sunDir·receiverDir + increase*0.8 + 离子增强) * 6 + 0.5 )
// 斜率 6 意味着点积 ≥ 1/12 时强度即封顶 —— 接收站背着太阳 8° 就"满角度"了，
// 但"半强度带"（晨昏线附近）仍由这个 6 控制。每帧 tick 都跑（阶段 1201）。
//
// 本功能：把斜率 6 换成 6 × 倍率（1~30，默认 1=原版）。倍率越大，
// 越小的对日角度就能达到满接收强度 —— 玩家自行权衡（更早满功率 vs 非真实角度）。
// 实现：transpiler 只替换那一个 ldc.r4 6f（方法体内 6f 唯一），调 EffectiveSlope() 返回 6*rate。
// 倍率=1 时 6*1=6f 与原版浮点逐位一致，行为零变化；
// 未来游戏更新改了这条算式、模式失配 → 找不到 6f+mul 即原样返回不打补丁（graceful skip）。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    internal static class GammaAngleRateFeature
    {
        public const int MinRate = 1;
        public const int MaxRate = 30;
        public const int DefaultRate = 1;

        private static ConfigEntry<int> _rateEntry;

        /// <summary>当前倍率（1~30，cfg 持久化）。读热路径：每帧每接收站一次，走本地缓存。</summary>
        public static int Rate
        {
            get
            {
                int v = _rateEntry != null ? _rateEntry.Value : DefaultRate;
                return v < MinRate ? MinRate : (v > MaxRate ? MaxRate : v);
            }
        }

        /// <summary>transpiler 调用：有效斜率 = 6 × 倍率。倍率=1 → 6f（与原版位级一致）。</summary>
        public static float EffectiveSlope() { return 6f * Rate; }

        /// <summary>UI/测试钩子写入：钳制 + cfg 落盘。</summary>
        public static void SetRate(int v)
        {
            v = v < MinRate ? MinRate : (v > MaxRate ? MaxRate : v);
            if (_rateEntry != null) _rateEntry.Value = v;
        }

        internal static void Init(ConfigFile cfg)
        {
            if (_rateEntry != null) return;
            _rateEntry = cfg.Bind("射线接收倍率/GammaAngleRate", "角度计算倍率/AngleSlopeRate", DefaultRate,
                new ConfigDescription(L10n.T(
                    "射线接收站角度→强度斜率倍率：1=原版，越大越容易达到满接收强度（1~30）",
                    "Ray receiver angle→strength slope multiplier: 1 = vanilla, higher reaches full reception more easily (1-30)"),
                    new AcceptableValueRange<int>(MinRate, MaxRate)));
        }
    }

    // ---- Harmony 补丁：把 EnergyCap_Gamma_Req 里的点积斜率 6f 换成 6×倍率 ----
    [HarmonyPatch(typeof(PowerGeneratorComponent), nameof(PowerGeneratorComponent.EnergyCap_Gamma_Req))]
    internal static class Patch_GammaAngleRate
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            var slope = typeof(GammaAngleRateFeature).GetMethod(nameof(GammaAngleRateFeature.EffectiveSlope),
                BindingFlags.Public | BindingFlags.Static);

            // 找「ldc.r4 6 ; mul」——点积斜率。方法体内 6f 仅此一处（其余常量 0.8/0.5/1.5/4/1.388e-5/0.75 均不同）。
            for (int i = 0; i < codes.Count - 1; i++)
            {
                if (codes[i].opcode == OpCodes.Ldc_R4 && codes[i].operand is float f && f == 6f &&
                    codes[i + 1].opcode == OpCodes.Mul)
                {
                    codes[i] = new CodeInstruction(OpCodes.Call, slope);
                    BlueprintOffsetPlugin.LogToolbox("[射线倍率] 角度斜率 6→6×" + GammaAngleRateFeature.Rate + " 补丁已挂载（倍率=1 时与原版一致）");
                    return codes;
                }
            }
            BlueprintOffsetPlugin.LogToolboxWarning("[射线倍率] 未找到点积斜率 6f（游戏版本变更？），跳过不打补丁");
            return codes;
        }
    }
}
