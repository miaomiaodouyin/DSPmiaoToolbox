// GammaAngleRateFeature —— 射线接收站「对日角度计算间隔」（用户 m07572 → m07797 语义修正）。
//
// 原版机制（反编译实证）：PowerGeneratorComponent.EnergyCap_Gamma_Req（decomp\PowerGeneratorComponent.cs:411-424）
// 由 PowerSystem.RequestDysonSpherePower 每游戏 tick 对每座射线接收站调用（阶段 1201，GameLogic.cs:848），
// 每次都重算：太阳方向·接收站朝向点积 → currentStrength（对日角度匹配）→ 请求量。
// 太阳相对行星方向每 tick 只挪一丁点，逐帧重算纯属浪费 —— 大群接收站 + 大戴森球时显著耗 CPU。
//
// 本功能（m07797）：滑条 = 「对日角度计算间隔」N tick（1~30，默认 1=每帧重算，原版）。
//   N>1 时每站每 N tick 才真正重算一次方向匹配；其余 tick 直接返回上次缓存请求量，
//   currentStrength/warmupSpeed 等沿用上次值 —— 即"对日角度更新时间放大 N 倍"，计算量降为 1/N。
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
        //   自己把 gamma 角度计算降为 20-tick 并行段（GameLogic._power_gen_gamma_parallel，
        //   栈采样实证）—— 它在场时本滑条直通（等价原版每帧重算，SASH 的降频层在其内部生效），
        //   避免两层节流互相打架。检测一次缓存；SASH 卸载后重进游戏即恢复本功能。
        private static bool? _sashOn;
        internal static bool SashEnabled
        {
            get
            {
                if (_sashOn.HasValue) return _sashOn.Value;
                try
                {
                    var infos = BepInEx.Bootstrap.Chainloader.PluginInfos;   // BepInEx 5.4+ 公开：GUID → PluginInfo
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
            _probeId = -1;
            _probeTicks.Clear();
        }

        internal static void Init(ConfigFile cfg)
        {
            if (_rateEntry != null) return;
            _rateEntry = cfg.Bind("射线接收角度间隔/GammaAngleInterval", "角度计算间隔/AngleCalcInterval", DefaultRate,
                new ConfigDescription(L10n.T(
                    "对日角度计算间隔（tick）：1=每帧重算（原版），N=每 N tick 重算一次方向匹配，其余 tick 用缓存值，计算量降为 1/N（1~30）",
                    "Sun-angle recompute interval (ticks): 1 = every frame (vanilla), N = recompute every N ticks and use the cached value otherwise; CPU cost drops to 1/N (1-30)"),
                    new AcceptableValueRange<int>(MinRate, MaxRate)));
        }

        // 每站缓存：id → (间隔N, 所在bucket, 缓存请求量)
        // ★ 线程安全：RequestDysonSpherePower 在多线程模式下按工厂分片并行跑
        //   （GameLogic.FactoryBeforePowerGameTick_Parallel），多个 worker 线程同时进入本补丁
        //   —— 无锁 Dictionary 会数据竞争（首轮仿真实证：cacheSize 虚增到 2222、missBucket 43k、
        //   命中率仅 33%）。一把全局锁足够：每 tick 每站各一次进出（纳秒级），远低于省下的重算。
        private struct Entry { public int k; public long bucket; public long result; }
        private static readonly Dictionary<int, Entry> _cache = new Dictionary<int, Entry>(256);
        private static readonly object _gate = new object();

        internal static void CountCall() { System.Threading.Interlocked.Increment(ref _totalCalls); }
        internal static void CountReal() { System.Threading.Interlocked.Increment(ref _realCalcs); }
        internal static void CountHit() { System.Threading.Interlocked.Increment(ref _cacheHits); }
        private static long _totalCalls, _realCalcs, _cacheHits;
        internal static long TotalCalls { get { return _totalCalls; } }
        internal static long RealCalcs { get { return _realCalcs; } }
        internal static long CacheHits { get { return _cacheHits; } }

        // 诊断：前 3 次调用的栈样本 + 首个站 id 的调用 tick 序列（判定 gameTick 与调用频率的相位）
        internal static volatile string _who1, _who2, _who3;
        internal static int _probeId = -1;
        internal static readonly System.Collections.Generic.List<long> _probeTicks = new System.Collections.Generic.List<long>(16);
        internal static void DiagWho(int id)
        {
            try
            {
                long n = _totalCalls;
                if (n <= 3)   // 只采样前 3 次：StackTrace 构造贵，绝不进常态热路径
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

        internal static bool TryGetCached(int id, int k, out long result)
        {
            lock (_gate)
            {
                result = 0;
                if (_cache.TryGetValue(id, out Entry e) && e.k == k)
                {
                    if (e.bucket == Bucket(GameMain.gameTick, k))
                    {
                        result = e.result;
                        return true;
                    }
                    _missBucket++;    // 诊断：同站但 bucket 已翻（间隔到期）
                    return false;
                }
                _missNoEntry++;       // 诊断：无缓存 / 间隔变更
                return false;
            }
        }

        internal static long _missNoEntry, _missBucket;

        internal static void Store(int id, int k, long result)
        {
            lock (_gate)
            {
                _cache[id] = new Entry { k = k, bucket = Bucket(GameMain.gameTick, k), result = result };
            }
        }

        internal static void ResetStats() { _totalCalls = _realCalcs = _cacheHits = _missNoEntry = _missBucket = 0; }
        internal static void ClearCache() { lock (_gate) { _cache.Clear(); } }
        internal static int CacheSize { get { lock (_gate) { return _cache.Count; } } }
    }

    // ---- Harmony 补丁：节流 EnergyCap_Gamma_Req（每帧重算 → 每 N tick 重算） ----
    [HarmonyPatch(typeof(PowerGeneratorComponent), nameof(PowerGeneratorComponent.EnergyCap_Gamma_Req))]
    internal static class Patch_GammaAngleRate
    {
        // 返回 false = 跳过原方法（用缓存结果）；true = 照常重算。
        // __instance 是 struct 拷贝（只读 id，无字段写回需求）；__result 引用传出缓存值。
        static bool Prefix(PowerGeneratorComponent __instance, ref long __result)
        {
            GammaAngleRateFeature.CountCall();
            if (GammaAngleRateFeature.SashEnabled) { GammaAngleRateFeature.CountReal(); return true; }   // SASH 在场：让位
            GammaAngleRateFeature.DiagWho(__instance.id);
            int k = GammaAngleRateFeature.Rate;
            if (k <= 1) { GammaAngleRateFeature.CountReal(); return true; }   // 快路径：原版行为
            if (GammaAngleRateFeature.TryGetCached(__instance.id, k, out long cached))
            {
                GammaAngleRateFeature.CountHit();
                __result = cached;
                return false;
            }
            GammaAngleRateFeature.CountReal();   // K=1 与 K>1 未命中都走原方法
            return true;    // 未命中（新 bucket / 新站 / 间隔变了）→ 原方法重算，Postfix 记缓存
        }

        static void Postfix(PowerGeneratorComponent __instance, long __result)
        {
            int k = GammaAngleRateFeature.Rate;
            if (k > 1 && !GammaAngleRateFeature.SashEnabled) GammaAngleRateFeature.Store(__instance.id, k, __result);
        }
    }
}
