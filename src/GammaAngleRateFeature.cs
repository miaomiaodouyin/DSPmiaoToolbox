// GammaAngleRateFeature —— 射线接收站「对日角度计算间隔」（用户 m07572 → m07797 语义修正）。
//
// 原版机制（反编译实证）：PowerGeneratorComponent.EnergyCap_Gamma_Req（decomp\PowerGeneratorComponent.cs:411-424）
// 由 PowerSystem.RequestDysonSpherePower 每游戏 tick 对每座射线接收站调用（阶段 1201），
// 每次都重算：太阳方向·接收站朝向点积 → currentStrength（对日角度匹配）→ 请求量，
// 并把返回值累进 dysonSphere.energyReqCurrentTick（PowerSystem.cs:1527-1532）。
//
// 本功能（m07797）：滑条 = 「对日角度计算间隔」N tick（1~30，默认 1=每帧重算，原版）。
//   N>1 时每站每 N tick 才真正重算一次方向匹配；其余 tick 用**线性外推**合成请求量：
//     强度_est = 上次真实强度 + 斜率 × 经过的 tick 数（太阳相对方向逐 tick 近似匀速移动），
//     warmup/催化剂状态读当前字段（新鲜），公式逐字复刻原方法。
//   返回值逐 tick 连续 —— 修复 4.6.0 的「接收站闪烁」：那时跳过 tick 直接返回 K tick 前的
//   陈旧缓存，太阳持续推进 → 请求量每 N tick 阶跳一次 → 接收功率/射线视觉周期性跳变（m08050）。
//   N=1 走快路径（无缓存查找），与原版行为位级一致。
// 实现：Prefix+Postfix 节流（不改原方法 IL，比 transpiler 更稳）。
//   失配安全：游戏更新改了方法签名 → Harmony 自动跳过整个补丁（prefix 挂不上即原样运行），不硬崩。
using System;
using System.Collections.Generic;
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

        // ★ SampleAndHoldSim 让位（m07970 用户指示）：SASH（GUID starfi5h.SampleAndHoldSim）
        //   自己把 gamma 角度计算降为 20-tick 并行段 —— 它在场时本滑条直通（等价原版每帧重算），
        //   避免两层节流互相打架。检测一次缓存；SASH 卸载后重进游戏即恢复本功能。
        private static bool? _sashOn;
        internal static bool SashEnabled
        {
            get
            {
                if (_sashOn.HasValue) return _sashOn.Value;
                try
                {
                    var infos = BepInEx.Bootstrap.Chainloader.PluginInfos;
                    if (infos != null && infos.ContainsKey("starfi5h.SampleAndHoldSim")) { _sashOn = true; return true; }
                }
                catch { }
                _sashOn = false;
                return false;
            }
        }

        /// <summary>当前间隔 N tick（1~30，cfg 持久化）。读热路径：每帧每接收站一次，走本地缓存。</summary>
        public static int Rate
        {
            get
            {
                int v = _rateEntry != null ? _rateEntry.Value : DefaultRate;
                return v < MinRate ? MinRate : (v > MaxRate ? MaxRate : v);
            }
        }

        /// <summary>UI/测试钩子写入：钳制 + cfg 落盘。改间隔自动清运行统计 + 诊断探针（重新观测）。</summary>
        public static void SetRate(int v)
        {
            v = v < MinRate ? MinRate : (v > MaxRate ? MaxRate : v);
            if (_rateEntry != null) _rateEntry.Value = v;
            ResetStats();
            ClearCache();
            _probeId = -1;
            _probeTicks.Clear();
        }

        internal static void Init(ConfigFile cfg)
        {
            if (_rateEntry != null) return;
            _rateEntry = cfg.Bind("射线接收角度间隔/GammaAngleInterval", "角度计算间隔/AngleCalcInterval", DefaultRate,
                new ConfigDescription(L10n.T(
                    "对日角度计算间隔（tick）：1=每帧重算（原版），N=每 N tick 重算一次方向匹配，其余 tick 线性外推（连续不闪烁），计算量明显下降（1~30）",
                    "Sun-angle recompute interval (ticks): 1 = every frame (vanilla), N = recompute every N ticks and linearly interpolate between recomputes (no visual flicker); CPU cost drops significantly (1-30)"),
                    new AcceptableValueRange<int>(MinRate, MaxRate)));
        }

        // 每站缓存：id → (间隔N, 所在bucket, 上次真实强度, 强度斜率/tick, 上次真实tick)
        // ★ 线程安全：RequestDysonSpherePower 在多线程模式下按工厂分片并行跑，
        //   多个 worker 线程同时进入本补丁 —— 一把全局锁足够：每 tick 每站各一次进出（纳秒级）。
        private struct Entry { public int k; public long bucket; public float strength; public float slope; public long tick; }
        private static readonly Dictionary<int, Entry> _cache = new Dictionary<int, Entry>(256);
        private static readonly object _gate = new object();

        internal static void CountCall() { System.Threading.Interlocked.Increment(ref _totalCalls); }
        internal static void CountReal() { System.Threading.Interlocked.Increment(ref _realCalcs); }
        internal static void CountHit() { System.Threading.Interlocked.Increment(ref _cacheHits); }
        private static long _totalCalls, _realCalcs, _cacheHits;
        internal static long TotalCalls { get { return _totalCalls; } }
        internal static long RealCalcs { get { return _realCalcs; } }
        internal static long CacheHits { get { return _cacheHits; } }

        // 诊断：前 3 次调用的栈样本 + 首个站 id 的调用 tick 序列
        internal static volatile string _who1, _who2, _who3;
        internal static int _probeId = -1;
        internal static readonly System.Collections.Generic.List<long> _probeTicks = new System.Collections.Generic.List<long>(16);
        internal static void DiagWho(int id)
        {
            try
            {
                long n = _totalCalls;
                if (n <= 3)
                {
                    string st = Environment.StackTrace;
                    if (n == 1) _who1 = st; else if (n == 2) _who2 = st; else _who3 = st;
                }
                if (_probeId < 0) _probeId = id;
                if (id == _probeId && _probeTicks.Count < 16) _probeTicks.Add(GameMain.gameTick);
            }
            catch { }
        }

        private static long Bucket(long tick, int k) { return tick / k; }

        /// <summary>命中（同 bucket）时取外推基线：上次真实强度 / 斜率 / 基线 tick。</summary>
        internal static bool TryGetEntry(int id, int k, out float strength, out float slope, out long baseTick)
        {
            lock (_gate)
            {
                strength = 0f; slope = 0f; baseTick = 0;
                if (_cache.TryGetValue(id, out Entry e) && e.k == k)
                {
                    if (e.bucket == Bucket(GameMain.gameTick, k))
                    {
                        strength = e.strength; slope = e.slope; baseTick = e.tick;
                        return true;
                    }
                    _missBucket++;    // 同站但 bucket 已翻（间隔到期）→ 真实重算
                    return false;
                }
                _missNoEntry++;       // 无缓存 / 间隔变更
                return false;
            }
        }

        internal static long _missNoEntry, _missBucket;

        /// <summary>真实重算后记录强度快照，并刷新外推斜率（本次强度−上次强度)/经过 tick）。</summary>
        internal static void Store(int id, int k, float strength)
        {
            lock (_gate)
            {
                long now = GameMain.gameTick;
                float slope = 0f;
                if (_cache.TryGetValue(id, out Entry e) && e.k == k && now > e.tick && e.tick > 0)
                    slope = (strength - e.strength) / (now - e.tick);
                else if (_cache.TryGetValue(id, out Entry e2) && e2.k == k)
                    slope = e2.slope;
                _cache[id] = new Entry { k = k, bucket = Bucket(now, k), strength = strength, slope = slope, tick = now };
            }
        }

        internal static void ResetStats() { _totalCalls = _realCalcs = _cacheHits = _missNoEntry = _missBucket = 0; }
        internal static void ClearCache() { lock (_gate) { _cache.Clear(); } }
        internal static int CacheSize { get { lock (_gate) { return _cache.Count; } } }
    }

    // ---- Harmony 补丁：节流 EnergyCap_Gamma_Req（每帧重算 → 每 N tick 重算，间隔内线性外推） ----
    [HarmonyPatch(typeof(PowerGeneratorComponent), nameof(PowerGeneratorComponent.EnergyCap_Gamma_Req))]
    internal static class Patch_GammaAngleRate
    {
        // ★ m08104 修复：标记「本调用是否真的跑了原方法」。外推跳过的 tick 不能 Store——
        //   否则基线被外推值自身刷新、slope 归零、stg 冻结在台阶上（= 渲染层闪烁的根因）。
        [ThreadStatic] private static bool _ranOriginal;

        // 返回 false = 跳过原方法（外推合成结果）；true = 照常重算。
        // ★ m08230 修复：PowerGeneratorComponent 是 struct —— __instance 必须声明 ref，
        //   否则外推写的 currentStrength / capacityCurrentTick 落在栈拷贝上，
        //   真实 genPool[i] 从不被外推更新（cap 被 EnergyCap_Gamma 连乘衰减、stg 冻结）→ 渲染闪烁。
        static bool Prefix(ref PowerGeneratorComponent __instance, ref long __result, float eta)
        {
            _ranOriginal = false;
            GammaAngleRateFeature.CountCall();
            if (GammaAngleRateFeature.SashEnabled) { GammaAngleRateFeature.CountReal(); _ranOriginal = true; return true; }   // SASH 在场：让位
            GammaAngleRateFeature.DiagWho(__instance.id);
            int k = GammaAngleRateFeature.Rate;
            if (k <= 1) { GammaAngleRateFeature.CountReal(); _ranOriginal = true; return true; }   // 快路径：原版行为
            if (GammaAngleRateFeature.TryGetEntry(__instance.id, k, out float strength, out float slope, out long baseTick))
            {
                GammaAngleRateFeature.CountHit();
                // ---- 外推合成（公式逐字复刻 EnergyCap_Gamma_Req:411-424，太阳项换外推值）----
                long now = GameMain.gameTick;
                float stg = strength + slope * (now - baseTick);
                stg = (stg > 1f) ? 1f : ((stg < 0f) ? 0f : stg);
                __instance.currentStrength = stg;
                int acc = ((__instance.catalystPoint > 0) ? __instance.catalystIncLevel :
                           ((__instance.catalystCount > 0) ? (__instance.catalystInc / __instance.catalystCount) : 0));
                acc = (acc > 0) ? ((acc > 10) ? 10 : acc) : 0;
                float accMilli = (float)Cargo.accTableMilli[acc];
                int catId = ((__instance.catalystPoint > 0) ? __instance.curCatalystId :
                             ((__instance.catalystCount > 0) ? __instance.catalystId : 0));
                float ability = ItemProto.catalystAbilityById[catId];
                __instance.capacityCurrentTick = (long)(stg * (1f + __instance.warmup * 1.5f)
                    * ((ability > 0f) ? (ability * (1f + accMilli)) : 1f)
                    * ((__instance.productId > 0) ? 8f : 1f) * (float)__instance.genEnergyPerTick);
                float etaAdj = 1f - (1f - eta) * (1f - __instance.warmup * __instance.warmup * 0.4f);
                __instance.warmupSpeed = (stg - 0.75f) * 4f * 1.3888889E-05f;
                __result = (long)((double)__instance.capacityCurrentTick / (double)etaAdj + 0.49999999);
                return false;
            }
            GammaAngleRateFeature.CountReal();   // 新 bucket / 新站 / 间隔变了 → 原方法重算
            _ranOriginal = true;
            return true;
        }

        static void Postfix(ref PowerGeneratorComponent __instance, ref long __result)
        {
            GammaRateTestHook.WatchSample(ref __instance, __result);   // m08104 观察采样（原方法跑完/跳过合成后）
            // ★ 只有真实重算的调用才记基线（外推 tick 不能 Store，否则基线被外推值污染、slope 归零）
            if (_ranOriginal)
            {
                int k = GammaAngleRateFeature.Rate;
                if (k > 1 && !GammaAngleRateFeature.SashEnabled)
                    GammaAngleRateFeature.Store(__instance.id, k, __instance.currentStrength);
            }
        }
    }
}
