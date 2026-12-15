// GammaRateTestHook —— 射线「对日角度计算间隔」节流（m07572 → m07797）仿真验证钩子。
// 命令通道 invoke：type=DSPBlueprintOffset.GammaRateTestHook, method=GrRate / GrSetRate(int) / GrProbe / GrStats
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

        /// <summary>当前间隔 + 节流补丁挂载状态 + 运行统计。</summary>
        public static string GrRate()
        {
            try
            {
                EnsureInit();
                MethodInfo m = typeof(PowerGeneratorComponent).GetMethod(nameof(PowerGeneratorComponent.EnergyCap_Gamma_Req));
                int prefixes = 0, postfixes = 0;
                var p = Harmony.GetPatchInfo(m);
                if (p != null)
                {
                    if (p.Prefixes != null) prefixes = p.Prefixes.Count;
                    if (p.Postfixes != null) postfixes = p.Postfixes.Count;
                }
                return "{\"interval\":" + GammaAngleRateFeature.Rate + ",\"prefixes\":" + prefixes + ",\"postfixes\":" + postfixes +
                       ",\"sash\":" + (GammaAngleRateFeature.SashEnabled ? "true" : "false") +
                       ",\"total\":" + GammaAngleRateFeature.TotalCalls + ",\"real\":" + GammaAngleRateFeature.RealCalcs +
                       ",\"hits\":" + GammaAngleRateFeature.CacheHits + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }

        /// <summary>设置间隔（intArg），回读确认（清统计）。</summary>
        public static string GrSetRate(int v)
        {
            try
            {
                EnsureInit();
                GammaAngleRateFeature.SetRate(v);
                return "{\"set\":" + v + ",\"now\":" + GammaAngleRateFeature.Rate + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }

        /// <summary>
        /// 节流机制单元探针（同 tick 内三次直接调用 EnergyCap_Gamma_Req，走 Prefix/Postfix 真链路）：
        ///   ① interval=30 首调（新站 id=99901）→ 未命中缓存 → 原方法真实计算，结果 R1；
        ///   ② 同 tick 再调 → 命中缓存 → 返回 R1（不进原方法），total+1 hits+1；
        ///   ③ interval=1 再调 → 快路径直通原方法（每帧语义），real+1。
        /// 断言：两次结果相等、hits==1、real==2、total==3。
        /// </summary>
        public static string GrProbe()
        {
            try
            {
                EnsureInit();
                int saved = GammaAngleRateFeature.Rate;
                GammaAngleRateFeature.ResetStats();
                GammaAngleRateFeature.ClearCache();

                var mk = new Func<PowerGeneratorComponent>(() =>
                {
                    var g = new PowerGeneratorComponent();
                    g.id = 99901;                     // 测试专用站 id，与游戏内站不冲突
                    g.x = -0.3f; g.y = 0f; g.z = 0.954f;
                    g.genEnergyPerTick = 1000L; g.warmup = 1f; g.ionEnhance = 0f;
                    return g;
                });

                GammaAngleRateFeature.SetRate(30);    // 清统计（SetRate 会清）
                long r1 = mk().EnergyCap_Gamma_Req(0.95f, 0f, 0.312f, 0f, 1f);   // miss → real
                long r2 = mk().EnergyCap_Gamma_Req(0.95f, 0f, 0.312f, 0f, 1f);   // hit（同 tick 同 bucket）
                long t30 = GammaAngleRateFeature.TotalCalls, h30 = GammaAngleRateFeature.CacheHits, c30 = GammaAngleRateFeature.RealCalcs;

                GammaAngleRateFeature.SetRate(1);     // 清统计
                long r3 = mk().EnergyCap_Gamma_Req(0.95f, 0f, 0.312f, 0f, 1f);   // 快路径直通
                long t1 = GammaAngleRateFeature.TotalCalls, h1 = GammaAngleRateFeature.CacheHits, c1 = GammaAngleRateFeature.RealCalcs;

                GammaAngleRateFeature.SetRate(saved);
                return "{\"r1\":" + r1 + ",\"r2cached\":" + r2 + ",\"r3k1\":" + r3 +
                       ",\"k30\":{total:" + t30 + ",hits:" + h30 + ",real:" + c30 + "}" +
                       ",\"k1\":{total:" + t1 + ",hits:" + h1 + ",real:" + c1 + "}}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }

        private static string Trunc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string[] lines = s.Replace("\r", "").Split('\n');
            // 去头部 Invoke/Prefix 自身帧，取后续 8 帧压缩成 A|B|C
            var keep = new System.Collections.Generic.List<string>();
            for (int i = 0; i < lines.Length && keep.Count < 8; i++)
            {
                string t = lines[i].Trim();
                if (t.Length == 0 || t.StartsWith("at System.Environment.get_StackTrace")) continue;
                if (t.StartsWith("at DSPBlueprintOffset.")) continue;
                keep.Add(t);
            }
            return string.Join(" | ", keep).Replace("\"", "'");
        }

        /// <summary>真实运行统计（smoke 后读）：total/real/hits + miss 原因拆分。</summary>
        public static string GrStats()
        {
            try
            {
                EnsureInit();
                return "{\"interval\":" + GammaAngleRateFeature.Rate +
                       ",\"total\":" + GammaAngleRateFeature.TotalCalls +
                       ",\"real\":" + GammaAngleRateFeature.RealCalcs +
                       ",\"hits\":" + GammaAngleRateFeature.CacheHits +
                       ",\"missNoEntry\":" + GammaAngleRateFeature._missNoEntry +
                       ",\"missBucket\":" + GammaAngleRateFeature._missBucket +
                       ",\"cacheSize\":" + GammaAngleRateFeature.CacheSize +
                       ",\"gameTick\":" + GameMain.gameTick +
                       ",\"probeId\":" + GammaAngleRateFeature._probeId +
                       ",\"probeTicks\":\"" + (string.Join(",", GammaAngleRateFeature._probeTicks)) + "\"" +
                       ",\"who1\":\"" + Trunc(GammaAngleRateFeature._who1) + "\"" +
                       ",\"who2\":\"" + Trunc(GammaAngleRateFeature._who2) + "\"}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }
    }
}
