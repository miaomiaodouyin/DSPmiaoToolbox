// GammaRateTestHook —— 射线角度计算倍率（m07572）仿真验证钩子。
// 命令通道 invoke：type=DSPBlueprintOffset.GammaRateTestHook, method=GrProbe / GrRate / GrSetRate(int)
using System;
using System.Reflection;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    public static class GammaRateTestHook
    {
        private static bool _inited;

        private static void EnsureInit()
        {
            if (_inited) return;
            _inited = true;
        }

        /// <summary>当前倍率 + transpiler 挂载状态。</summary>
        public static string GrRate()
        {
            try
            {
                EnsureInit();
                MethodInfo m = typeof(PowerGeneratorComponent).GetMethod(nameof(PowerGeneratorComponent.EnergyCap_Gamma_Req));
                int trans = 0;
                var p = Harmony.GetPatchInfo(m);
                if (p != null && p.Transpilers != null) trans = p.Transpilers.Count;
                return "{\"rate\":" + GammaAngleRateFeature.Rate + ",\"slope\":" + GammaAngleRateFeature.EffectiveSlope() +
                       ",\"transpilers\":" + trans + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }

        /// <summary>设置倍率（intArg），回读确认。</summary>
        public static string GrSetRate(int v)
        {
            try
            {
                EnsureInit();
                GammaAngleRateFeature.SetRate(v);
                return "{\"set\":" + v + ",\"now\":" + GammaAngleRateFeature.Rate + ",\"slope\":" + GammaAngleRateFeature.EffectiveSlope() + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }

        /// <summary>
        /// 生效探针：直接构造 PowerGeneratorComponent（struct，可 new）调 EnergyCap_Gamma_Req，
        /// 用「背光弱角度」让斜率差异可观测：receiver=(-0.3,0,0.954)，sun=(0.95,0,0.312) → 点积≈0.013。
        /// 原版斜率 6：0.013*6+0.5≈0.58 → strength≈0.58；斜率 6*30=180：0.013*180+0.5=2.84 → clamp 1.0。
        /// 返回两倍率下的请求量（genEnergyPerTick=1000, warmup=1）——倍率 30 请求应显著更大且 strength 饱和。
        /// </summary>
        public static string GrProbe()
        {
            try
            {
                EnsureInit();
                int savedRate = GammaAngleRateFeature.Rate;

                var run = new Func<int, long>(rate =>
                {
                    GammaAngleRateFeature.SetRate(rate);
                    var g = new PowerGeneratorComponent();
                    g.x = -0.3f; g.y = 0f; g.z = 0.954f;        // 接收站朝向（建造时固定的径向）
                    g.genEnergyPerTick = 1000L;
                    g.warmup = 1f;
                    g.ionEnhance = 0f;
                    long req = g.EnergyCap_Gamma_Req(0.95f, 0f, 0.312f, 0f, 1f);  // 太阳方向 / 增幅 0 / eta 1
                    return req;
                });

                long q1 = run(1);
                long q30 = run(savedRate);
                GammaAngleRateFeature.SetRate(savedRate);          // 恢复原值

                // 重复 rate=1 与 rate=30 各一次拿 strength（run 里改了 rate，重新构造）
                GammaAngleRateFeature.SetRate(1);
                var g1 = new PowerGeneratorComponent();
                g1.x = -0.3f; g1.y = 0f; g1.z = 0.954f; g1.genEnergyPerTick = 1000L; g1.warmup = 1f; g1.ionEnhance = 0f;
                g1.EnergyCap_Gamma_Req(0.95f, 0f, 0.312f, 0f, 1f);
                float s1 = g1.currentStrength;
                GammaAngleRateFeature.SetRate(30);
                var g30 = new PowerGeneratorComponent();
                g30.x = -0.3f; g30.y = 0f; g30.z = 0.954f; g30.genEnergyPerTick = 1000L; g30.warmup = 1f; g30.ionEnhance = 0f;
                g30.EnergyCap_Gamma_Req(0.95f, 0f, 0.312f, 0f, 1f);
                float s30 = g30.currentStrength;
                GammaAngleRateFeature.SetRate(savedRate);          // 再恢复

                return "{\"reqRate1\":" + q1 + ",\"reqNow\":" + q30 + ",\"strength1\":" + s1.ToString("0.###") +
                       ",\"strength30\":" + s30.ToString("0.###") + ",\"rateNow\":" + savedRate + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }
        /// <summary>
        /// 计算器路径探针（m07737）：按 OrbitCalcUI.CalcGamma 同一路径跑完整 GammaScanner 扫描，
        /// 对比 rate=1 与 rate=30 的输出（best/equator/polar/bestBand）。两者应有显著差异；
        /// 若相同 → 计算侧未吃到滑条倍率；若不同 → 计算路径 OK，问题在 UI 层。
        /// </summary>
        public static string GrCalcProbe()
        {
            try
            {
                EnsureInit();
                if (GameMain.data == null || GameMain.data.localPlanet == null)
                    return "{\"error\":\"no-local-planet\"}";
                PlanetData planet = GameMain.data.localPlanet;
                int savedRate = GammaAngleRateFeature.Rate;

                var run = new Func<int, string>(rate =>
                {
                    GammaAngleRateFeature.SetRate(rate);
                    ScanSamples s = ScanSamples.SampleCache.Get(planet, OrbitMath.SampleCount, false,
                        ScanSamples.SampleWindowMode.RotationDay);
                    var sc = new GammaScanner();
                    sc.target = planet;
                    sc.Start(s);
                    int guard = 0;
                    while (!sc.Step(999) && guard++ < 200) { }   // 一次性跑完 61 行
                    var o = sc.Output;
                    return "\"best\":" + o.best.score.ToString("0.###") + ",\"eq\":" + o.equatorScore.ToString("0.###") +
                           ",\"po\":" + o.polarScore.ToString("0.###") + ",\"band\":" + o.bestBandScore.ToString("0.###") +
                           ",\"bandLat\":" + o.bestBandLat.ToString("0.#");
                });

                string r1 = run(1);
                string r30 = run(30);
                GammaAngleRateFeature.SetRate(savedRate);
                return "{\"planet\":" + planet.id + ",\"rate1\":{" + r1 + "},\"rate30\":{" + r30 + "}}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }
    }
}
