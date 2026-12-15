// 自动航路配发核心（合并自 DSPAutoRoute.RouteLogic，逻辑保持不变）：
// 运行在逻辑线程，由 GalacticTransport.GameTick 的后缀（AutoRoutePatches）驱动。
// 按物品聚合全星区各物流塔的「远程供应 / 远程需求」，为每个需求星球挑最近的供应星球，
// 维护 astro→astro 航路并打上 comment="[auto]" 标签；只增删自己创建的航路，
// 玩家手动航路一律不动。确实有变化时才发一次批量 RefreshTraffic。
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal static class AutoRouteLogic
    {
        internal const string AutoTag = "[auto]";
        internal const long AutoIntervalTicks = 1800;   // 30s（60 逻辑 tick/s）

        // 配置镜像（主线程写，逻辑线程读）。
        internal static bool AutoEnabled;
        internal static bool IgnoreCollectors = true;

        private static bool _manualFlag;
        private static bool _restoreFlag;
        private static long _nextAutoTick;
        private static long _nextListTick;

        // 给界面读的状态（逻辑线程写、主线程读；良性竞争，只用于显示）。
        internal static int LastAdded;
        internal static int LastRemoved;
        internal static int OwnRouteCount;
        internal static string LastResult = L10n.T("尚未配发", "Not assigned yet");
        internal static bool Running;
        /// <summary>每跑一次配发/恢复就 +1（界面与验收用来确认「开关一动就真的重算了」）。</summary>
        internal static int PassSerial;

        // ---- 4.5.1 大存档并行 + 最近优先队列 ----
        /// <summary>每个（需求星球,物品）按距离升序保留前 N 个供应星球的航路（1=只最近，保持旧行为；>1=最近优先队列，最近的在队首）。主线程写、逻辑线程读。</summary>
        internal static int NearestQueueLen = 1;
        /// <summary>塔数超过此阈值才启用并行聚合/排序（小存档走单线程，零线程开销）。测试钩子可临时调低以在小存档验证并行路径。</summary>
        internal static int ParallelThreshold = 256;
        // 分段计时（毫秒，逻辑线程写、界面/钩子读）：聚合 / 距离排序 / 差分应用 / RefreshTraffic。
        internal static double LastAggregateMs, LastSortMs, LastApplyMs, LastRefreshMs;
        internal static bool LastParallel;          // 上一次配发是否走了并行路径
        internal static int LastStationCount;       // 上一次配发扫描的塔数
        internal static int LastDemandPairs;        // 上一次配发的（需求,物品）任务数
        internal static bool LastCacheHit;          // 上一次配发是否命中增量缓存（供需未变，跳过聚合+排序）
        // 增量缓存：供需聚合指纹 + 上次算好的期望航路集。供需没变就整段跳过重算（大存档绝大多数航路稳定）。
        private static long _lastAggHash;
        private static int _lastQueueLen;
        private static HashSet<long> _cachedDesired;

        // 自有航路展示快照（最多 50 行）：由逻辑线程重建，界面读这个不可变数组。
        internal const int MaxRouteLines = 70;        // 界面一次可见的航路行数（4.3.8 起 +20 行）
        internal const int MaxRouteLinesHard = 400;  // 文本缓存上限：常规存档（百来条）全部列出，只防极端爆量
        internal static string[] RouteLines = new string[0];
        internal static int RouteLineTotal;
        internal static int RouteListVersion;

        /// <summary>主线程入口：请求在下一个逻辑 tick 配发一次。</summary>
        internal static void RequestManual() { _manualFlag = true; }

        /// <summary>主线程入口：请求在下一个逻辑 tick 清除全部 [auto] 航路（调用方同时复位倍率/自动）。</summary>
        internal static void RequestRestore() { _restoreFlag = true; }

        // 测试专用扩展点：下一次配发之前（逻辑线程）执行一次的动作，供钩子搭确定性场景。
        internal static System.Action PendingLogicAction;

        /// <summary>由 GameTick 后缀在逻辑线程调用。</summary>
        internal static void OnGameTick(long time)
        {
            if (Running) return;
            // 即使没到配发时机，也以 ~1Hz 刷新航路展示（读档后列表能立刻出来），成本很低。
            if (time >= _nextListTick) { _nextListTick = time + 60; RefreshRouteList(); }
            bool restore = _restoreFlag;
            _restoreFlag = false;
            bool manual = _manualFlag;
            bool autoDue = AutoEnabled && time >= _nextAutoTick;
            if (!restore && !manual && !autoDue) return;

            _manualFlag = false;
            if (autoDue) _nextAutoTick = time + AutoIntervalTicks;

            PassSerial++;
            Running = true;
            try
            {
                if (restore) { RemoveAllAutoRoutes(); return; }
                System.Action act = PendingLogicAction;
                if (act != null) { PendingLogicAction = null; act(); }
                Reconcile();
            }
            catch (System.Exception ex)
            {
                LastResult = L10n.T("配发异常：", "Assign failed: ") + ex.Message;
                AutoRouteFeature.Log("配发异常：" + ex);
            }
            finally { Running = false; }
        }

        /// <summary>逻辑线程：清除全部 [auto] 航路，只留玩家手动航路——「恢复官方默认」的兜底。一次批量 RefreshTraffic。</summary>
        private static void RemoveAllAutoRoutes()
        {
            GameData data = GameMain.data;
            if (data == null || data.galacticTransport == null)
            {
                LastResult = L10n.T("无存档", "No save loaded");
                return;
            }
            GalacticTransport gt = data.galacticTransport;
            List<long> remove = new List<long>();
            foreach (KeyValuePair<long, LogisticShipRoute> kv in gt.astro2astroRoutes)
                if (kv.Value != null && kv.Value.comment == AutoTag) remove.Add(kv.Key);
            for (int i = 0; i < remove.Count; i++)
            {
                LogisticShipRoute r;
                if (gt.astro2astroRoutes.TryGetValue(remove[i], out r))
                {
                    if (r != null) r.Free();
                    gt.astro2astroRoutes.Remove(remove[i]);
                }
            }
            if (remove.Count > 0) gt.RefreshTraffic(0);
            OwnRouteCount = 0;
            LastAdded = 0;
            LastRemoved = remove.Count;
            LastResult = L10n.T("已恢复官方默认：清除 " + remove.Count + " 条自动航路，调度倍率=1",
                                "Restored vanilla: removed " + remove.Count + " auto routes, dispatch multiplier = 1");
            RefreshRouteList();
        }

        private static void Reconcile()
        {
            GameData data = GameMain.data;
            if (data == null || data.galacticTransport == null || data.galaxy == null) return;
            GalacticTransport gt = data.galacticTransport;
            AstroData[] astros = data.galaxy.astrosData;
            if (astros == null) return;
            StationComponent[] pool = gt.stationPool;
            int cursor = gt.stationCursor;
            if (pool == null) return;
            bool useParallel = cursor > ParallelThreshold;
            LastParallel = useParallel;
            LastStationCount = cursor;
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();

            // 1) 按物品聚合「供应星球 / 需求星球」集合（大存档并行，小存档单线程）。
            Dictionary<int, HashSet<int>> supplyByItem, demandByItem;
            Aggregate(pool, cursor, astros.Length, useParallel, out supplyByItem, out demandByItem);
            long aggHash = HashAgg(supplyByItem, demandByItem, gt.astro2astroBans.Count);
            LastAggregateMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();

            // 2) 目标航路：每个（需求星球,物品）按距离升序取前 N 个供应星球（最近优先队列）。
            //    增量缓存：供需指纹没变就直接复用上次的期望集，跳过整段距离排序（大存档稳定态的大头收益）。
            HashSet<long> desired;
            int queueLen = NearestQueueLen < 1 ? 1 : NearestQueueLen;
            if (_cachedDesired != null && aggHash == _lastAggHash && queueLen == _lastQueueLen)
            {
                desired = _cachedDesired;
                LastCacheHit = true;
                LastDemandPairs = 0;
            }
            else
            {
                LastCacheHit = false;
                desired = BuildDesired(gt, astros, supplyByItem, demandByItem, queueLen, useParallel);
                _cachedDesired = desired;
                _lastAggHash = aggHash;
                _lastQueueLen = queueLen;
            }
            LastSortMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();

            // 3) 已有的自有航路。
            HashSet<long> existingAuto = new HashSet<long>();
            foreach (KeyValuePair<long, LogisticShipRoute> kv in gt.astro2astroRoutes)
                if (kv.Value != null && kv.Value.comment == AutoTag) existingAuto.Add(kv.Key);

            // 4) 差分 + 应用（批量，最后只发一次 RefreshTraffic）。写游戏状态必须单线程（逻辑线程）。
            int added = 0, removed = 0;
            foreach (long key in desired)
            {
                if (existingAuto.Contains(key)) continue;
                if (gt.astro2astroRoutes.ContainsKey(key)) continue;   // 玩家手动航路：绕开
                LogisticShipRoute r = new LogisticShipRoute();
                r.Init();
                r.comment = AutoTag;
                gt.astro2astroRoutes.Add(key, r);
                added++;
            }
            foreach (long key in existingAuto)
            {
                if (desired.Contains(key)) continue;
                LogisticShipRoute r;
                if (gt.astro2astroRoutes.TryGetValue(key, out r))
                {
                    if (r != null) r.Free();
                    gt.astro2astroRoutes.Remove(key);
                }
                removed++;
            }
            LastApplyMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            if (added > 0 || removed > 0) gt.RefreshTraffic(0);
            LastRefreshMs = sw.Elapsed.TotalMilliseconds;

            LastAdded = added;
            LastRemoved = removed;
            OwnRouteCount = CountOwn(gt);
            LastResult = (added == 0 && removed == 0)
                ? L10n.T("无变化（自有航路 " + OwnRouteCount + "）", "No change (own routes " + OwnRouteCount + ")")
                : "+" + added + " -" + removed + L10n.T("（自有航路 " + OwnRouteCount + "）", " (own routes " + OwnRouteCount + ")");
            RefreshRouteList();
        }

        /// <summary>聚合供需。useParallel 时每线程局部字典、结束合并（无锁热路径）；否则单线程。
        /// 只读 stationPool/astros，运行在 GameTick 后缀（游戏逻辑暂停），worker 不碰 Unity API、不改游戏状态。</summary>
        private static void Aggregate(StationComponent[] pool, int cursor, int astroLen, bool useParallel,
            out Dictionary<int, HashSet<int>> supplyByItem, out Dictionary<int, HashSet<int>> demandByItem)
        {
            supplyByItem = new Dictionary<int, HashSet<int>>();
            demandByItem = new Dictionary<int, HashSet<int>>();
            bool ignore = IgnoreCollectors;
            if (!useParallel)
            {
                for (int i = 1; i < cursor && i < pool.Length; i++)
                    AccumStation(pool[i], i, astroLen, ignore, supplyByItem, demandByItem);
                return;
            }
            object mergeLock = new object();
            Dictionary<int, HashSet<int>> sup = supplyByItem, dem = demandByItem;
            Parallel.For(1, cursor,
                () => new Dictionary<int, HashSet<int>>[2] { new Dictionary<int, HashSet<int>>(), new Dictionary<int, HashSet<int>>() },
                (i, loop, local) =>
                {
                    if (i < pool.Length) AccumStation(pool[i], i, astroLen, ignore, local[0], local[1]);
                    return local;
                },
                local =>
                {
                    lock (mergeLock)
                    {
                        MergeInto(sup, local[0]);
                        MergeInto(dem, local[1]);
                    }
                });
        }

        private static void AccumStation(StationComponent st, int gid, int astroLen, bool ignore,
            Dictionary<int, HashSet<int>> supply, Dictionary<int, HashSet<int>> demand)
        {
            if (st == null || st.id <= 0 || st.gid != gid) return;
            int astro = st.planetId;
            if (astro <= 0 || astro >= astroLen) return;
            bool skipSupply = ignore && st.isCollector;
            StationStore[] storage = st.storage;
            if (storage == null) return;
            for (int s = 0; s < storage.Length; s++)
            {
                int item = storage[s].itemId;
                if (item <= 0) continue;
                if (storage[s].remoteLogic == ELogisticStorage.Supply && !skipSupply) Add(supply, item, astro);
                else if (storage[s].remoteLogic == ELogisticStorage.Demand) Add(demand, item, astro);
            }
        }

        private static void MergeInto(Dictionary<int, HashSet<int>> dst, Dictionary<int, HashSet<int>> src)
        {
            foreach (KeyValuePair<int, HashSet<int>> kv in src)
            {
                HashSet<int> set;
                if (!dst.TryGetValue(kv.Key, out set)) { set = new HashSet<int>(); dst[kv.Key] = set; }
                foreach (int a in kv.Value) set.Add(a);
            }
        }

        /// <summary>供需聚合指纹（含 bans 数，ban 变化也会使缓存失效）。用于增量缓存判定。</summary>
        private static long HashAgg(Dictionary<int, HashSet<int>> supply, Dictionary<int, HashSet<int>> demand, int banCount)
        {
            unchecked
            {
                long h = 17;
                foreach (KeyValuePair<int, HashSet<int>> kv in supply)
                {
                    h = h * 31 + kv.Key;
                    foreach (int a in kv.Value) h = h * 31 + a + 1;
                }
                foreach (KeyValuePair<int, HashSet<int>> kv in demand)
                {
                    h = h * 31 + kv.Key + 2;
                    foreach (int a in kv.Value) h = h * 31 + a + 3;
                }
                h = h * 31 + banCount;
                return h;
            }
        }

        /// <summary>为每个（需求星球,物品）按距离升序取前 queueLen 个供应星球，产出期望航路集。
        /// 大存档并行排序（per-index 无锁缓冲），小存档单线程。只读 astros/bans，worker 不改游戏状态。</summary>
        private static HashSet<long> BuildDesired(GalacticTransport gt, AstroData[] astros,
            Dictionary<int, HashSet<int>> supplyByItem, Dictionary<int, HashSet<int>> demandByItem,
            int queueLen, bool useParallel)
        {
            // 展开成任务表（单线程，廉价）：跳过「同星球已有供应」的需求。
            List<int> taskItem = new List<int>(256);
            List<int> taskDemand = new List<int>(256);
            foreach (KeyValuePair<int, HashSet<int>> kv in demandByItem)
            {
                int item = kv.Key;
                HashSet<int> supplySet;
                if (!supplyByItem.TryGetValue(item, out supplySet) || supplySet.Count == 0) continue;
                foreach (int d in kv.Value)
                {
                    if (supplySet.Contains(d)) continue;
                    if (d >= astros.Length) continue;
                    taskItem.Add(item); taskDemand.Add(d);
                }
            }
            int T = taskItem.Count;
            LastDemandPairs = T;
            long[][] perTask = new long[T][];
            HashSet<long> bans = gt.astro2astroBans;
            if (useParallel)
            {
                Parallel.For(0, T, t =>
                {
                    perTask[t] = SortedKeys(astros, bans, supplyByItem[taskItem[t]], taskDemand[t], taskItem[t], queueLen);
                });
            }
            else
            {
                for (int t = 0; t < T; t++)
                    perTask[t] = SortedKeys(astros, bans, supplyByItem[taskItem[t]], taskDemand[t], taskItem[t], queueLen);
            }
            HashSet<long> desired = new HashSet<long>();
            for (int t = 0; t < T; t++)
            {
                long[] keys = perTask[t];
                if (keys == null) continue;
                for (int k = 0; k < keys.Length; k++) desired.Add(keys[k]);
            }
            return desired;
        }

        /// <summary>单个（需求,物品）：把供应星球按平方距离升序排，取前 queueLen 个，返回航路 key（最近=队首）。
        /// 纯计算、只读 astros/bans；key 用位打包内联（a|b&lt;&lt;22|item&lt;&lt;44），不调 gt 方法，worker 安全。</summary>
        private static long[] SortedKeys(AstroData[] astros, HashSet<long> bans, HashSet<int> supplySet, int d, int item, int queueLen)
        {
            VectorLF3 dp = astros[d].uPos;
            List<KeyValuePair<double, long>> cand = new List<KeyValuePair<double, long>>(supplySet.Count);
            foreach (int s in supplySet)
            {
                if (s == d || s >= astros.Length) continue;
                // 与 GalacticTransport.CalculateAstro2AstroKey 一致：小星球 id 在低位（纯位打包，worker 安全）。
                int lo = s < d ? s : d, hi = s < d ? d : s;
                long key = (long)lo | ((long)hi << 22) | ((long)item << 44);
                if (bans.Contains(key)) continue;
                VectorLF3 sp = astros[s].uPos;
                double dx = sp.x - dp.x, dy = sp.y - dp.y, dz = sp.z - dp.z;
                cand.Add(new KeyValuePair<double, long>(dx * dx + dy * dy + dz * dz, key));
            }
            if (cand.Count == 0) return null;
            cand.Sort((x, y) => x.Key.CompareTo(y.Key));
            int n = cand.Count < queueLen ? cand.Count : queueLen;
            long[] keys = new long[n];
            for (int i = 0; i < n; i++) keys[i] = cand[i].Value;
            return keys;
        }

        /// <summary>逻辑线程：生成最多 50 行自有航路展示文本，每行「供应星球 → 需求星球 · 物品」。
        /// 方向由各物流塔的远程供应/需求位推断（航路对象本身不存方向）。</summary>
        private static void RefreshRouteList()
        {
            GameData data = GameMain.data;
            if (data == null || data.galacticTransport == null || data.galaxy == null)
            { RouteLines = new string[0]; RouteLineTotal = 0; RouteListVersion++; return; }
            GalacticTransport gt = data.galacticTransport;
            GalaxyData galaxy = data.galaxy;

            // 仅用于给每条航路定向的「按物品供应/需求星球」集合。
            Dictionary<int, HashSet<int>> supply = new Dictionary<int, HashSet<int>>();
            Dictionary<int, HashSet<int>> demand = new Dictionary<int, HashSet<int>>();
            StationComponent[] pool = gt.stationPool;
            int cursor = gt.stationCursor;
            for (int i = 1; i < cursor && i < pool.Length; i++)
            {
                StationComponent st = pool[i];
                if (st == null || st.id <= 0 || st.gid != i) continue;
                int astro = st.planetId;
                if (astro <= 0) continue;
                StationStore[] storage = st.storage;
                if (storage == null) continue;
                for (int s = 0; s < storage.Length; s++)
                {
                    int item = storage[s].itemId;
                    if (item <= 0) continue;
                    if (storage[s].remoteLogic == ELogisticStorage.Supply) Add(supply, item, astro);
                    else if (storage[s].remoteLogic == ELogisticStorage.Demand) Add(demand, item, astro);
                }
            }

            List<string> lines = new List<string>(128);
            int total = 0;
            foreach (KeyValuePair<long, LogisticShipRoute> kv in gt.astro2astroRoutes)
            {
                if (kv.Value == null || kv.Value.comment != AutoTag) continue;
                total++;
                if (lines.Count >= MaxRouteLinesHard) continue;   // 只防极端爆量；常规存档全部列入
                long key = kv.Key;
                int a = (int)(key & 0x3FFFFF);
                int b = (int)((key >> 22) & 0x3FFFFF);
                int item = (int)(key >> 44);
                int src = a, dst = b;
                HashSet<int> sup, dem;
                bool aSup = supply.TryGetValue(item, out sup) && sup.Contains(a);
                bool bDem = demand.TryGetValue(item, out dem) && dem.Contains(b);
                bool bSup = supply.TryGetValue(item, out sup) && sup.Contains(b);
                bool aDem = demand.TryGetValue(item, out dem) && dem.Contains(a);
                if (aSup && bDem) { src = a; dst = b; }
                else if (bSup && aDem) { src = b; dst = a; }
                lines.Add(PlanetName(galaxy, src) + " → " + PlanetName(galaxy, dst) + "  ·  " + ItemName(item));
            }
            string[] arr = lines.ToArray();
            bool changed = total != RouteLineTotal || arr.Length != RouteLines.Length;
            if (!changed)
                for (int i = 0; i < arr.Length; i++)
                    if (arr[i] != RouteLines[i]) { changed = true; break; }
            RouteLines = arr;
            RouteLineTotal = total;
            OwnRouteCount = total;   // 列表刷新顺带同步自有航路总数：读档后 1 秒内界面就是真实数字，不必等第一次配发
            if (changed) RouteListVersion++;
        }

        private static string PlanetName(GalaxyData galaxy, int planetId)
        {
            PlanetData p = galaxy.PlanetById(planetId);
            if (p != null && !string.IsNullOrEmpty(p.displayName)) return p.displayName;
            return L10n.T("星球", "Planet ") + planetId;
        }

        private static string ItemName(int item)
        {
            ItemProto proto = LDB.items.Select(item);
            if (proto != null && !string.IsNullOrEmpty(proto.name)) return proto.name;
            return L10n.T("物品", "Item ") + item;
        }

        private static int CountOwn(GalacticTransport gt)
        {
            int n = 0;
            foreach (KeyValuePair<long, LogisticShipRoute> kv in gt.astro2astroRoutes)
                if (kv.Value != null && kv.Value.comment == AutoTag) n++;
            return n;
        }

        private static void Add(Dictionary<int, HashSet<int>> map, int item, int astro)
        {
            HashSet<int> set;
            if (!map.TryGetValue(item, out set)) { set = new HashSet<int>(); map[item] = set; }
            set.Add(astro);
        }

        /// <summary>测试专用：用真实星球位置合成「items 种物品 × 每物品 supplyPer 供应星球 × demandPer 需求星球」的大存档数据，
        /// 直接计时并行/单线程的距离排序段（BuildDesired），不创建假塔、不碰真实游戏状态。返回 JSON。</summary>
        internal static string PerfSynthSort(int items, int supplyPer, int demandPer, int queueLen, bool parallel)
        {
            GameData data = GameMain.data;
            if (data == null || data.galacticTransport == null || data.galaxy == null) return "{\"error\":\"no-save\"}";
            GalacticTransport gt = data.galacticTransport;
            AstroData[] astros = data.galaxy.astrosData;
            if (astros == null || astros.Length < 2) return "{\"error\":\"no-astros\"}";
            // 收集真实星球 id（有 uPos 的）。
            List<int> planets = new List<int>(astros.Length);
            for (int i = 1; i < astros.Length; i++) planets.Add(i);
            int P = planets.Count;
            if (P < 2) return "{\"error\":\"too-few-planets\"}";
            System.Random rng = new System.Random(12345);
            Dictionary<int, HashSet<int>> supply = new Dictionary<int, HashSet<int>>();
            Dictionary<int, HashSet<int>> demand = new Dictionary<int, HashSet<int>>();
            for (int it = 0; it < items; it++)
            {
                int item = 1001 + it;   // 合成物品 id（仅用于 key 打包，不查 LDB）
                HashSet<int> sup = new HashSet<int>(), dem = new HashSet<int>();
                for (int k = 0; k < supplyPer; k++) sup.Add(planets[rng.Next(P)]);
                for (int k = 0; k < demandPer; k++) dem.Add(planets[rng.Next(P)]);
                supply[item] = sup; demand[item] = dem;
            }
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            HashSet<long> desired = BuildDesired(gt, astros, supply, demand, queueLen < 1 ? 1 : queueLen, parallel);
            sw.Stop();
            return "{\"items\":" + items + ",\"supplyPer\":" + supplyPer + ",\"demandPer\":" + demandPer
                 + ",\"planets\":" + P + ",\"parallel\":" + (parallel ? "true" : "false")
                 + ",\"sortMs\":" + sw.Elapsed.TotalMilliseconds.ToString("0.###")
                 + ",\"desiredRoutes\":" + desired.Count + ",\"demandPairs\":" + LastDemandPairs + "}";
        }
    }
}