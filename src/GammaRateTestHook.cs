// GammaRateTestHook —— 射线「对日角度计算间隔」节流（m07572 → m07797）仿真验证钩子。
// 命令通道 invoke：type=DSPBlueprintOffset.GammaRateTestHook, method=GrRate / GrSetRate(int) / GrProbe / GrStats
using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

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
        // ============ m08104 闪烁复现：观察钩子 ============
        // GrObserveStart：锁定首个射线接收站（跨全工厂），此后每次该站进 Req 补丁就记录
        //   [tick, currentStrength, capacityCurrentTick, warmup, warmupSpeed, 返回值]（cap 300）。
        // GrObserveDump：返回 CSV。GrTeleport：机甲传送到该站地表旁（相机跟随），供连续截图。
        internal static int _watchGenId = -1;   // genPool 槽号
        internal static int _watchFactory = -1; // 所在工厂索引（genId 各工厂独立编号，防串站）
        internal static readonly System.Collections.Generic.List<string> _watch = new System.Collections.Generic.List<string>(300);

        public static string GrObserveStart()
        {
            try
            {
                EnsureInit();
                _watchGenId = -1; _watchFactory = -1; _watch.Clear();
                if (GameMain.data == null || GameMain.data.factories == null) return "{\"error\":\"no-save\"}";
                for (int fi = 0; fi < GameMain.data.factoryCount; fi++)
                {
                    PlanetFactory f = GameMain.data.factories[fi];
                    if (f == null || f.powerSystem == null) continue;
                    var ps = f.powerSystem;
                    for (int g = 1; g < ps.genCursor && g < ps.genPool.Length; g++)
                    {
                        var gen = ps.genPool[g];
                        if (gen.id != g || !gen.gamma || gen.entityId <= 0) continue;
                        _watchGenId = g;
                        _watchFactory = fi;
                        return "{\"genId\":" + g + ",\"factory\":" + fi + ",\"entityId\":" + gen.entityId +
                               ",\"planet\":\"" + f.planet.displayName + "\"}";
                    }
                }
                return "{\"error\":\"no-gamma-generator\"}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }

        public static string GrObserveDump()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("{\"genId\":").Append(_watchGenId).Append(",\"n\":").Append(_watch.Count).Append(",\"rows\":\"");
                sb.Append("tick,stg,cap,warm,wspeed,ret\\n");
                lock (_watch) { foreach (string r in _watch) sb.Append(r.Replace("\"", "")); }
                sb.Append("\"}");
                return sb.ToString();
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + "\"}"; }
        }

        internal static void WatchSample(ref PowerGeneratorComponent gen, long ret)
        {
            if (_watchGenId != gen.id || _watch.Count >= 300) return;
            lock (_watch) _watch.Add("R," + GameMain.gameTick + "," + gen.currentStrength.ToString("F4") + "," +
                gen.capacityCurrentTick + "," + gen.warmup.ToString("F4") + "," + gen.warmupSpeed.ToString("E2") + "," + ret + "\\n");
        }

        // m08230: 发电相 EnergyCap_Gamma(response) 探针——渲染 power 读取的就是它衰减后的 cap。
        // 与请求相探针交错，可直接看到每 tick 内「谁写了什么、response 多少」的完整时间线。
        internal static void EcgSample(ref PowerGeneratorComponent gen, float response)
        {
            if (_watchGenId != gen.id || _watch.Count >= 300) return;
            lock (_watch) _watch.Add("G," + GameMain.gameTick + "," + gen.currentStrength.ToString("F4") + "," +
                gen.capacityCurrentTick + "," + response.ToString("F3") + "\\n");
        }

        /// <summary>机甲传送到观察站旁（跨星球也行；等待游戏自动加载）。站顶上方 40m 看天线。</summary>
        public static string GrTeleport()
        {
            try
            {
                if (GameMain.data == null || GameMain.data.factories == null) return "{\"error\":\"no-save\"}";
                if (_watchGenId < 0 || _watchFactory < 0) return "{\"error\":\"call GrObserveStart first\"}";
                PlanetFactory f = GameMain.data.factories[_watchFactory];
                if (f == null || f.powerSystem == null) return "{\"error\":\"factory-gone\"}";
                var ps = f.powerSystem;
                var gen = ps.genPool[_watchGenId];
                if (gen.id != _watchGenId) return "{\"error\":\"gen-gone\"}";
                Vector3 lpos = f.entityPool[gen.entityId].pos;
                PlanetData pd = f.planet;
                VectorLF3 up = new VectorLF3(lpos.x, lpos.y, lpos.z);
                up = up.normalized;
                VectorLF3 world = pd.uPosition + up * (pd.realRadius + 40.0);
                var player = GameMain.mainPlayer;
                player.uPosition = world;
                player.uRotation = Quaternion.LookRotation((Vector3)(-(Vector3)up));
                return "{\"teleported\":true,\"planet\":\"" + pd.displayName + "\",\"planetId\":" + pd.id + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }
    }

    // 发电相衰减探针补丁（仅测试钩子用；与功能补丁独立，正式功能不受影响）
    [HarmonyPatch(typeof(PowerGeneratorComponent), nameof(PowerGeneratorComponent.EnergyCap_Gamma))]
    internal static class Patch_EcgWatch
    {
        static void Postfix(ref PowerGeneratorComponent __instance, float response)
        {
            GammaRateTestHook.EcgSample(ref __instance, response);
        }
    }
}
