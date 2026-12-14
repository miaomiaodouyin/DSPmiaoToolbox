// 自动航路配发核心（合并自 DSPAutoRoute.RouteLogic，逻辑保持不变）：
// 运行在逻辑线程，由 GalacticTransport.GameTick 的后缀（AutoRoutePatches）驱动。
// 按物品聚合全星区各物流塔的「远程供应 / 远程需求」，为每个需求星球挑最近的供应星球，
// 维护 astro→astro 航路并打上 comment="[auto]" 标签；只增删自己创建的航路，
// 玩家手动航路一律不动。确实有变化时才发一次批量 RefreshTraffic。
using System.Collections.Generic;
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

            // 1) 按物品聚合「供应星球 / 需求星球」集合。
            Dictionary<int, HashSet<int>> supplyByItem = new Dictionary<int, HashSet<int>>();
            Dictionary<int, HashSet<int>> demandByItem = new Dictionary<int, HashSet<int>>();
            StationComponent[] pool = gt.stationPool;
            int cursor = gt.stationCursor;
            for (int i = 1; i < cursor && i < pool.Length; i++)
            {
                StationComponent st = pool[i];
                if (st == null || st.id <= 0 || st.gid != i) continue;
                int astro = st.planetId;
                if (astro <= 0 || astro >= astros.Length) continue;
                bool skipSupply = IgnoreCollectors && st.isCollector;
                StationStore[] storage = st.storage;
                if (storage == null) continue;
                for (int s = 0; s < storage.Length; s++)
                {
                    int item = storage[s].itemId;
                    if (item <= 0) continue;
                    if (storage[s].remoteLogic == ELogisticStorage.Supply && !skipSupply)
                        Add(supplyByItem, item, astro);
                    else if (storage[s].remoteLogic == ELogisticStorage.Demand)
                        Add(demandByItem, item, astro);
                }
            }

            // 2) 目标航路：每个（需求星球, 物品）挑最近的供应星球。
            HashSet<long> desired = new HashSet<long>();
            foreach (KeyValuePair<int, HashSet<int>> kv in demandByItem)
            {
                int item = kv.Key;
                HashSet<int> supplySet;
                if (!supplyByItem.TryGetValue(item, out supplySet) || supplySet.Count == 0) continue;
                foreach (int d in kv.Value)
                {
                    if (supplySet.Contains(d)) continue;    // 同星球已有供应，无需星际航路
                    if (d >= astros.Length) continue;
                    VectorLF3 dp = astros[d].uPos;
                    long bestKey = 0; double bestDist = double.MaxValue; bool found = false;
                    foreach (int s in supplySet)
                    {
                        if (s == d || s >= astros.Length) continue;
                        long key = gt.CalculateAstro2AstroKey(s, d, item);
                        if (gt.astro2astroBans.Contains(key)) continue;
                        VectorLF3 sp = astros[s].uPos;
                        double dx = sp.x - dp.x, dy = sp.y - dp.y, dz = sp.z - dp.z;
                        double dist = dx * dx + dy * dy + dz * dz;
                        if (dist < bestDist) { bestDist = dist; bestKey = key; found = true; }
                    }
                    if (found) desired.Add(bestKey);
                }
            }

            // 3) 已有的自有航路。
            HashSet<long> existingAuto = new HashSet<long>();
            foreach (KeyValuePair<long, LogisticShipRoute> kv in gt.astro2astroRoutes)
                if (kv.Value != null && kv.Value.comment == AutoTag) existingAuto.Add(kv.Key);

            // 4) 差分 + 应用（批量，最后只发一次 RefreshTraffic）。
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
            if (added > 0 || removed > 0) gt.RefreshTraffic(0);

            LastAdded = added;
            LastRemoved = removed;
            OwnRouteCount = CountOwn(gt);
            LastResult = (added == 0 && removed == 0)
                ? L10n.T("无变化（自有航路 " + OwnRouteCount + "）", "No change (own routes " + OwnRouteCount + ")")
                : "+" + added + " -" + removed + L10n.T("（自有航路 " + OwnRouteCount + "）", " (own routes " + OwnRouteCount + ")");
            RefreshRouteList();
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
    }
}