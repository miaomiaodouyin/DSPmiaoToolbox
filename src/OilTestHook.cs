// 油井抽油蓝图自动摆放 无人值守测试钩子。
// 仅由 FangZhenqi 命令通道（通用 invoke 反射）调用，不参与正常游玩逻辑。
// 所有方法 public static，返回 JSON 字符串；签名 ()/(int)/(string)。
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace DSPBlueprintOffset
{
    public static class OilTestHook
    {
        // 印章涉及的物品 id
        private static readonly int[] StampItems = { 2307, 2201, 2103, 2014, 2001, 2003 };

        private static string NoSave() { return "{\"status\":\"no-save\"}"; }

        private static void Esc(StringBuilder sb, string s)
        {
            if (s == null) { sb.Append("null"); return; }
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
        private static string Q(string s) { var sb = new StringBuilder(); Esc(sb, s); return sb.ToString(); }

        private static PlanetFactory F()
        {
            if (!GameMain.isRunning || GameMain.data == null) return null;
            PlanetData p = GameMain.localPlanet;
            return p != null ? p.factory : null;
        }

        /// <summary>诊断：枚举全部电力节点物品的真实覆盖半径/连结距离（核实卫星配电站数值用）。</summary>
        public static string PowerNodeInfo()
        {
            var sb = new StringBuilder();
            sb.Append("{\"nodes\":[");
            bool first = true;
            ItemProto[] items = LDB.items.dataArray;
            for (int i = 0; i < items.Length; i++)
            {
                var it = items[i];
                if (it == null || it.prefabDesc == null) continue;
                var d = it.prefabDesc;
                if (!d.isPowerNode) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"id\":").Append(it.ID)
                  .Append(",\"name\":").Append(Q(it.name))
                  .Append(",\"gen\":").Append(d.isPowerGen ? "true" : "false")
                  .Append(",\"cover\":").Append(d.powerCoverRadius.ToString("0.##"))
                  .Append(",\"conn\":").Append(d.powerConnectDistance.ToString("0.##"))
                  .Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>当前星球 / 工厂就绪状态 + 油井数。</summary>
        public static string OilWhereAmI()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            PlanetData lp = GameMain.localPlanet;
            Player player = GameMain.mainPlayer;
            if (lp == null) return "{\"status\":\"no-planet\"}";
            int wells = CountWells(lp.factory);
            return "{\"status\":\"ok\",\"id\":" + lp.id +
                   ",\"name\":" + Q(lp.displayName) +
                   ",\"type\":" + (int)lp.type +
                   ",\"realRadius\":" + lp.realRadius.ToString("0.#") +
                   ",\"loaded\":" + (lp.loaded ? "true" : "false") +
                   ",\"factoryLoaded\":" + (lp.factoryLoaded ? "true" : "false") +
                   ",\"playerFactory\":" + (player != null && player.factory != null ? "true" : "false") +
                   ",\"oilWells\":" + wells + "}";
        }

        private static int CountWells(PlanetFactory f)
        {
            if (f == null || f.veinPool == null) return 0;
            int n = 0;
            for (int i = 1; i < f.veinCursor && i < f.veinPool.Length; i++)
            {
                var v = f.veinPool[i];
                if (v.id == i && v.type == EVeinType.Oil && v.amount > 0) n++;
            }
            return n;
        }

        /// <summary>列出前若干口油井位置（验证识别）。</summary>
        public static string OilWells()
        {
            PlanetFactory f = F();
            if (f == null) return NoSave();
            var sb = new StringBuilder();
            sb.Append("{\"total\":").Append(CountWells(f)).Append(",\"wells\":[");
            int shown = 0;
            for (int i = 1; i < f.veinCursor && i < f.veinPool.Length && shown < 8; i++)
            {
                var v = f.veinPool[i];
                if (v.id != i || v.type != EVeinType.Oil || v.amount <= 0) continue;
                if (shown > 0) sb.Append(',');
                sb.Append("{\"id\":").Append(v.id)
                  .Append(",\"amount\":").Append(v.amount)
                  .Append(",\"pos\":[").Append(v.pos.x.ToString("F1")).Append(',').Append(v.pos.y.ToString("F1")).Append(',').Append(v.pos.z.ToString("F1")).Append("]}");
                shown++;
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>启动油井摆放（真实门面路径）。</summary>
        public static string OilStart()
        {
            bool started = OilBlueprintPlacerFeature.Start();
            return "{\"started\":" + (started ? "true" : "false") +
                   ",\"running\":" + (OilBlueprintPlacerFeature.IsRunning ? "true" : "false") +
                   ",\"statusText\":" + Q(OilBlueprintPlacerFeature.StatusText) + "}";
        }

        /// <summary>手动推进 n 帧（确定性测试；正常游玩由 LateUpdate 每帧驱动）。</summary>
        public static string OilTick(int frames)
        {
            if (frames < 1) frames = 1;
            if (frames > 100000) frames = 100000;
            for (int i = 0; i < frames; i++) OilBlueprintPlacerFeature.LateTick();
            return "{\"running\":" + (OilBlueprintPlacerFeature.IsRunning ? "true" : "false") +
                   ",\"placed\":" + OilBlueprintPlacerFeature.PlacedCount +
                   ",\"statusText\":" + Q(OilBlueprintPlacerFeature.StatusText) + "}";
        }

        /// <summary>取消。</summary>
        public static string OilCancel()
        {
            OilBlueprintPlacerFeature.Cancel();
            return "{\"running\":" + (OilBlueprintPlacerFeature.IsRunning ? "true" : "false") + "}";
        }

        /// <summary>普查：印章各物品虚影/实体计数（extractor=2307 单独列出）。</summary>
        public static string OilCensus()
        {
            PlanetFactory f = F();
            var pre = new Dictionary<int, int>();
            var ent = new Dictionary<int, int>();
            foreach (int it in StampItems) { pre[it] = 0; ent[it] = 0; }
            int preTotal = 0, entTotal = 0;
            if (f != null)
            {
                for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
                {
                    var pd = f.prebuildPool[i];
                    if (pd.id != i || pd.isDestroyed) continue;
                    preTotal++;
                    if (pre.ContainsKey(pd.protoId)) pre[pd.protoId]++;
                }
                for (int i = 1; i < f.entityCursor && i < f.entityPool.Length; i++)
                {
                    var e = f.entityPool[i];
                    if (e.id != i) continue;
                    entTotal++;
                    if (ent.ContainsKey(e.protoId)) ent[e.protoId]++;
                }
            }
            var sb = new StringBuilder();
            sb.Append("{\"prebuildTotal\":").Append(preTotal).Append(",\"entityTotal\":").Append(entTotal);
            sb.Append(",\"pre\":{");
            bool first = true;
            foreach (int it in StampItems) { if (!first) sb.Append(','); first = false; sb.Append('"').Append(it).Append("\":").Append(pre[it]); }
            sb.Append("},\"ent\":{");
            first = true;
            foreach (int it in StampItems) { if (!first) sb.Append(','); first = false; sb.Append('"').Append(it).Append("\":").Append(ent[it]); }
            sb.Append("}}");
            return sb.ToString();
        }

        /// <summary>探针：萃取器虚影最小间距 + 连接数（验证不重叠/物流链路）。</summary>
        public static string OilProbe()
        {
            PlanetFactory f = F();
            if (f == null) return NoSave();
            var pos = new List<Vector3>();
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            {
                var pd = f.prebuildPool[i];
                if (pd.id != i || pd.isDestroyed || pd.protoId != 2307) continue;
                pos.Add(pd.pos);
            }
            float minSqr = float.MaxValue;
            for (int i = 0; i < pos.Count; i++)
                for (int j = i + 1; j < pos.Count; j++)
                {
                    float d = (pos[i] - pos[j]).sqrMagnitude;
                    if (d < minSqr) minSqr = d;
                }
            return "{\"extractorPrebuilds\":" + pos.Count +
                   ",\"minSpacing\":" + (pos.Count >= 2 ? Mathf.Sqrt(minSqr).ToString("F2") : "null") + "}";
        }

        /// <summary>把机甲移到第一口油井上方。</summary>
        public static string OilGotoWell()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            Player player = GameMain.mainPlayer;
            PlanetData planet = GameMain.localPlanet;
            PlanetFactory f = F();
            if (player == null || planet == null || f == null) return "{\"status\":\"no-planet\"}";
            for (int i = 1; i < f.veinCursor && i < f.veinPool.Length; i++)
            {
                var v = f.veinPool[i];
                if (v.id != i || v.type != EVeinType.Oil || v.amount <= 0) continue;
                Vector3 c = v.pos.normalized;
                player.position = c * (planet.realRadius + 2f);
                player.uVelocity = VectorLF3.zero;
                player.uPosition = planet.uPosition + new VectorLF3(c.x, c.y, c.z) * (planet.realRadius + 2.0);
                return "{\"status\":\"ok\",\"wellId\":" + i + "}";
            }
            return "{\"status\":\"no-well\"}";
        }

        /// <summary>对萃取器虚影驱动原生 BuildFinally（模拟完工），验证实体生成。</summary>
        public static string OilComplete()
        {
            Player player = GameMain.mainPlayer;
            if (player == null || player.factory == null) return "{\"status\":\"no-factory\"}";
            PlanetFactory f = player.factory;
            var ids = new List<int>();
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            {
                var pd = f.prebuildPool[i];
                if (pd.id == i && pd.protoId == 2307) ids.Add(i);
            }
            int built = 0;
            foreach (int id in ids)
            {
                try { f.BuildFinally(player, id, false, false); built++; }
                catch { }
            }
            return "{\"status\":\"ok\",\"attempted\":" + ids.Count + ",\"built\":" + built + "}";
        }

        /// <summary>诊断：把全部印章建筑虚影(含PLS)驱动原生 BuildFinally，验证 PLS 是否被蓝图感应塔原生供电。</summary>
        public static string OilCompleteAll()
        {
            Player player = GameMain.mainPlayer;
            if (player == null || player.factory == null) return "{\"status\":\"no-factory\"}";
            PlanetFactory f = player.factory;
            var set = new HashSet<int>(StampItems);
            var ids = new List<int>();
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            {
                var pd = f.prebuildPool[i];
                if (pd.id == i && !pd.isDestroyed && set.Contains(pd.protoId)) ids.Add(i);
            }
            int built = 0;
            foreach (int id in ids) { try { f.BuildFinally(player, id, false, false); built++; } catch { } }
            return "{\"status\":\"ok\",\"attempted\":" + ids.Count + ",\"built\":" + built + "}";
        }

        /// <summary>发放印章所需物品（已付款路径测试）。</summary>
        public static string OilGrant(int each)
        {
            Player player = GameMain.mainPlayer;
            if (player == null) return "{\"status\":\"no-player\"}";
            if (each < 1) each = 50;
            StorageComponent pkg = player.package;
            var sb = new StringBuilder();
            sb.Append("{\"status\":\"ok\",\"added\":{");
            bool first = true;
            foreach (int it in StampItems)
            {
                int remain = 0;
                int added = pkg != null ? pkg.AddItemStacked(it, each, 0, out remain) : 0;
                if (!first) sb.Append(','); first = false;
                sb.Append('"').Append(it).Append("\":").Append(added);
            }
            sb.Append("}}");
            if (player.mecha != null) player.mecha.coreEnergy = player.mecha.coreEnergyCap;
            return sb.ToString();
        }

        /// <summary>清空手 + 背包（虚影路径测试）。</summary>
        public static string OilClear()
        {
            Player player = GameMain.mainPlayer;
            if (player == null) return "{\"status\":\"no-player\"}";
            try { player.SetHandItems(0, 0); } catch { }
            StorageComponent pkg = player.package;
            int cleared = 0;
            if (pkg != null && pkg.grids != null)
            {
                for (int i = 0; i < pkg.grids.Length; i++)
                    if (pkg.grids[i].count > 0 || pkg.grids[i].itemId > 0)
                    { pkg.grids[i].itemId = 0; pkg.grids[i].count = 0; pkg.grids[i].inc = 0; pkg.grids[i].stackSize = 0; cleared++; }
                try { pkg.NotifyStorageChange(); } catch { }
            }
            return "{\"status\":\"ok\",\"gridsCleared\":" + cleared + "}";
        }

        /// <summary>拆除本星球所有印章类建筑（实体+虚影），还原干净油井星球用于正向摆放测试。
        /// 测试专用：考试脚本会备份/恢复存档，拆除不永久影响用户存档。</summary>
        public static string OilReset()
        {
            PlanetFactory f = F();
            if (f == null) return NoSave();
            var set = new HashSet<int>(StampItems);
            var preIds = new List<int>();
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            { var pd = f.prebuildPool[i]; if (pd.id == i && !pd.isDestroyed && set.Contains(pd.protoId)) preIds.Add(i); }
            for (int k = preIds.Count - 1; k >= 0; k--) { try { f.RemovePrebuildWithComponents(preIds[k]); } catch { } }
            var entIds = new List<int>();
            for (int i = 1; i < f.entityCursor && i < f.entityPool.Length; i++)
            { var e = f.entityPool[i]; if (e.id == i && set.Contains(e.protoId)) entIds.Add(i); }
            int removed = 0;
            for (int k = entIds.Count - 1; k >= 0; k--) { try { f.RemoveEntityWithComponents(entIds[k], false); removed++; } catch { } }
            return "{\"status\":\"ok\",\"preRemoved\":" + preIds.Count + ",\"entRemoved\":" + removed + "}";
        }

        /// <summary>列出本恒星系所有行星（找有油井的星球用）。</summary>
        public static string OilPlanets()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            StarData star = GameMain.localStar;
            if (star == null || star.planets == null) return "{\"status\":\"no-star\"}";
            var sb = new StringBuilder();
            sb.Append("{\"localPlanetId\":").Append(GameMain.localPlanet != null ? GameMain.localPlanet.id : -1);
            sb.Append(",\"planets\":[");
            for (int i = 0; i < star.planets.Length; i++)
            {
                PlanetData p = star.planets[i];
                if (p == null) continue;
                if (i > 0) sb.Append(',');
                sb.Append("{\"id\":").Append(p.id)
                  .Append(",\"name\":"); Esc(sb, p.displayName);
                sb.Append(",\"type\":").Append((int)p.type)
                  .Append(",\"factoryLoaded\":").Append(p.factoryLoaded ? "true" : "false")
                  .Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>最近一次摆放结果（含电网配套与水下跳过计数）。</summary>
        public static string OilGrid()
        {
            return "{\"running\":" + (OilBlueprintPlacerFeature.IsRunning ? "true" : "false") +
                   ",\"placed\":" + OilBlueprintPlacerFeature.LastPlaced +
                   ",\"substations\":" + OilBlueprintPlacerFeature.LastSubstations +
                   ",\"relay\":" + OilBlueprintPlacerFeature.LastRelay +
                   ",\"skippedUnderwater\":" + OilBlueprintPlacerFeature.LastSkippedUnderwater +
                   ",\"skippedCovered\":" + OilBlueprintPlacerFeature.LastSkippedCovered +
                   ",\"wellTotal\":" + OilBlueprintPlacerFeature.LastWellTotal +
                   ",\"statusText\":" + Q(OilBlueprintPlacerFeature.StatusText) + "}";
        }

        /// <summary>电力节点普查：所有 isPowerNode 且非发电的虚影/实体按 protoId 计数（验证配电站/中继落地）。</summary>
        public static string OilPowerCensus()
        {
            PlanetFactory f = F();
            var pre = new Dictionary<int, int>();
            var ent = new Dictionary<int, int>();
            int preTotal = 0, entTotal = 0;
            if (f != null)
            {
                for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
                {
                    var pd = f.prebuildPool[i];
                    if (pd.id != i || pd.isDestroyed) continue;
                    ItemProto it = LDB.items.Select(pd.protoId);
                    if (it == null || it.prefabDesc == null || !it.prefabDesc.isPowerNode || it.prefabDesc.isPowerGen) continue;
                    preTotal++;
                    if (!pre.ContainsKey(pd.protoId)) pre[pd.protoId] = 0;
                    pre[pd.protoId]++;
                }
                for (int i = 1; i < f.entityCursor && i < f.entityPool.Length; i++)
                {
                    var e = f.entityPool[i];
                    if (e.id != i) continue;
                    ItemProto it = LDB.items.Select(e.protoId);
                    if (it == null || it.prefabDesc == null || !it.prefabDesc.isPowerNode || it.prefabDesc.isPowerGen) continue;
                    entTotal++;
                    if (!ent.ContainsKey(e.protoId)) ent[e.protoId] = 0;
                    ent[e.protoId]++;
                }
            }
            var sb = new StringBuilder();
            sb.Append("{\"preTotal\":").Append(preTotal).Append(",\"entTotal\":").Append(entTotal).Append(",\"pre\":{");
            bool first = true;
            foreach (var kv in pre) { if (!first) sb.Append(','); first = false; sb.Append('"').Append(kv.Key).Append("\":").Append(kv.Value); }
            sb.Append("},\"ent\":{");
            first = true;
            foreach (var kv in ent) { if (!first) sb.Append(','); first = false; sb.Append('"').Append(kv.Key).Append("\":").Append(kv.Value); }
            sb.Append("}}");
            return sb.ToString();
        }

        /// <summary>油井按海平面分类计数（验证水面过滤口径）。</summary>
        public static string OilWellWater()
        {
            PlanetFactory f = F();
            PlanetData p = GameMain.localPlanet;
            if (f == null || p == null) return NoSave();
            float sea = Mathf.Max(p.waterHeight, p.realRadius) + 0.05f;
            int above = 0, below = 0;
            for (int i = 1; i < f.veinCursor && i < f.veinPool.Length; i++)
            {
                var v = f.veinPool[i];
                if (v.id != i || v.type != EVeinType.Oil || v.amount <= 0) continue;
                if (v.pos.magnitude < sea) below++; else above++;
            }
            return "{\"seaLevel\":" + sea.ToString("0.##") + ",\"above\":" + above + ",\"below\":" + below + "}";
        }

        /// <summary>4.4.2 共享电网算法自检（确定性，不依赖存档）：覆盖共享 + 中继数加权 MST。
        /// 验证 PowerGridKit 的 InitCoveredByExisting / MarkCovered / BuildRelayWalk 正确。</summary>
        public static string PowerGridSelfTest()
        {
            float R = 200f, coverR = 26.5f;
            // 三个用电设备：c0/c1 相距 ~10m（可共址），c2 距 c0 ~120m（必须独立）。
            var consumers = new List<Vector3>
            {
                new Vector3(R, 0f, 0f),
                new Vector3(R, 10f, 0f).normalized * R,
                new Vector3(R, 120f, 0f).normalized * R
            };
            // 既有配电站（模拟大矿机摆下的）落在 c0 旁 5m → 应覆盖 c0、c1，不覆盖 c2。
            var existing = new List<Vector3> { new Vector3(R, 5f, 0f).normalized * R };
            var covered = new bool[3];
            PowerGridKit.InitCoveredByExisting(consumers, covered, existing, coverR);
            bool initOk = covered[0] && covered[1] && !covered[2];
            // 在 c2 旁落一座新站 → MarkCovered 应只标记 c2。
            var covered2 = new bool[3];
            Vector3 newStation = new Vector3(R, 122f, 0f).normalized * R;
            PowerGridKit.MarkCovered(consumers, covered2, newStation, coverR);
            bool markOk = !covered2[0] && !covered2[1] && covered2[2];
            // 中继 MST：三站沿大圆等距 80m，conn=60 margin=0.88 → reach=52.8，每边需 ceil(80/52.8)-1=1 中继，共 2。
            float ang = 80f / R;
            var stations = new List<Vector3>
            {
                new Vector3(R, 0f, 0f),
                new Vector3(Mathf.Cos(ang) * R, Mathf.Sin(ang) * R, 0f),
                new Vector3(Mathf.Cos(2f * ang) * R, Mathf.Sin(2f * ang) * R, 0f)
            };
            List<Vector3> walk; List<int> walkRef;
            PowerGridKit.BuildRelayWalk(stations, R, 60f, 0.88f, out walk, out walkRef);
            bool relayOk = walk.Count == 2 && walkRef.Count == 2;
            // 近距三站（间距 30m ≤ reach）→ 0 中继。
            float ang2 = 30f / R;
            var near = new List<Vector3>
            {
                new Vector3(R, 0f, 0f),
                new Vector3(Mathf.Cos(ang2) * R, Mathf.Sin(ang2) * R, 0f),
                new Vector3(Mathf.Cos(2f * ang2) * R, Mathf.Sin(2f * ang2) * R, 0f)
            };
            List<Vector3> walk2; List<int> walkRef2;
            PowerGridKit.BuildRelayWalk(near, R, 60f, 0.88f, out walk2, out walkRef2);
            bool nearOk = walk2.Count == 0;
            bool all = initOk && markOk && relayOk && nearOk;
            return "{\"ok\":" + (all ? "true" : "false") +
                   ",\"initCoveredByExisting\":" + (initOk ? "true" : "false") +
                   ",\"markCovered\":" + (markOk ? "true" : "false") +
                   ",\"relayWeightedMst\":" + (relayOk ? "true" : "false") + ",\"relayCount\":" + walk.Count +
                   ",\"nearZeroRelay\":" + (nearOk ? "true" : "false") + "}";
        }

        /// <summary>4.4.3 端点异型中继自检：感应塔(小连结)为节点、卫星配电站(大连结)为中继。
        /// 验证 BuildRelayWalkEndpoints 的「塔塔直连阈值 vs 塔↔中继步长」区分正确。</summary>
        public static string PowerGridEndpointSelfTest()
        {
            float R = 200f;
            // 三塔沿大圆：T0=0m, T1=30m, T2=200m。endpointConn=16, relayConn=60, margin=0.88
            // → direct=14.08, reach=52.8。MST: T0-T1(30m,1中继)+T1-T2(170m,3中继)=4 中继。
            var tesla = new List<Vector3>
            {
                new Vector3(R, 0f, 0f),
                new Vector3(Mathf.Cos(30f / R) * R, Mathf.Sin(30f / R) * R, 0f),
                new Vector3(Mathf.Cos(200f / R) * R, Mathf.Sin(200f / R) * R, 0f)
            };
            List<Vector3> walk; List<int> walkRef;
            PowerGridKit.BuildRelayWalkEndpoints(tesla, R, 16f, 60f, 0.88f, out walk, out walkRef);
            bool countOk = walk.Count == 4 && walkRef.Count == 4;
            // 两塔相距 10m ≤ direct(14.08) → 塔塔直连，0 中继。
            var near = new List<Vector3>
            {
                new Vector3(R, 0f, 0f),
                new Vector3(Mathf.Cos(10f / R) * R, Mathf.Sin(10f / R) * R, 0f)
            };
            List<Vector3> w2; List<int> r2;
            PowerGridKit.BuildRelayWalkEndpoints(near, R, 16f, 60f, 0.88f, out w2, out r2);
            bool nearOk = w2.Count == 0;
            // 两塔相距 30m > direct 但 ≤ reach → 需 1 中继（不能误判直连）。
            var mid = new List<Vector3>
            {
                new Vector3(R, 0f, 0f),
                new Vector3(Mathf.Cos(30f / R) * R, Mathf.Sin(30f / R) * R, 0f)
            };
            List<Vector3> w3; List<int> r3;
            PowerGridKit.BuildRelayWalkEndpoints(mid, R, 16f, 60f, 0.88f, out w3, out r3);
            bool midOk = w3.Count == 1;
            bool all = countOk && nearOk && midOk;
            return "{\"ok\":" + (all ? "true" : "false") +
                   ",\"mixedRelayCount\":" + walk.Count + ",\"countOk\":" + (countOk ? "true" : "false") +
                   ",\"nearDirectZero\":" + (nearOk ? "true" : "false") +
                   ",\"midNeedsOneRelay\":" + (midOk ? "true" : "false") + "}";
        }

        /// <summary>诊断：印章各物品是否耗电设备(isPowerConsumer)——核实 PLS(2103) 是否需供电。
        /// 同时统计已放置 PLS 实体在 consumerPool 的 networkId（0=未接电网）。</summary>
        public static string StampPowerInfo()
        {
            var sb = new StringBuilder();
            sb.Append("{\"items\":[");
            bool first = true;
            foreach (int id in StampItems)
            {
                ItemProto it = LDB.items != null ? LDB.items.Select(id) : null;
                var d = it != null ? it.prefabDesc : null;
                if (!first) sb.Append(','); first = false;
                sb.Append("{\"id\":").Append(id)
                  .Append(",\"isPowerConsumer\":").Append(d != null && d.isPowerConsumer ? "true" : "false")
                  .Append(",\"isPowerNode\":").Append(d != null && d.isPowerNode ? "true" : "false")
                  .Append(",\"workEnergyPerTick\":").Append(d != null ? d.workEnergyPerTick : 0)
                  .Append('}');
            }
            sb.Append("],\"plsConsumers\":[");
            PlanetFactory f = F();
            if (f != null && f.powerSystem != null && f.powerSystem.consumerPool != null)
            {
                var ps = f.powerSystem;
                bool fp = true;
                for (int i = 1; i < ps.consumerCursor && i < ps.consumerPool.Length; i++)
                {
                    var cs = ps.consumerPool[i];
                    if (cs.id != i || cs.entityId <= 0) continue;
                    int eid = cs.entityId;
                    if (eid >= f.entityCursor || f.entityPool[eid].id != eid) continue;
                    if (f.entityPool[eid].protoId != 2103) continue;
                    if (!fp) sb.Append(','); fp = false;
                    sb.Append("{\"entity\":").Append(eid).Append(",\"networkId\":").Append(cs.networkId).Append('}');
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>4.4.3 电网连通性实测：建成全部电力节点虚影(2201感应塔+2212中继)后，
        /// 读 PowerSystem.nodePool 统计感应塔所属独立电网数。全部感应塔同网=油井电网合成一张。</summary>
        public static string OilGridConnectivity()
        {
            PlanetFactory f = F();
            Player player = GameMain.mainPlayer;
            if (f == null || player == null) return NoSave();
            // 先把电力节点虚影驱动原生 BuildFinally 成实体（触发 OnNodeAdded 自动连结）。
            int built = 0;
            var ids = new List<int>();
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            {
                var pd = f.prebuildPool[i];
                if (pd.id == i && !pd.isDestroyed && (pd.protoId == 2201 || pd.protoId == 2212)) ids.Add(i);
            }
            foreach (int id in ids) { try { f.BuildFinally(player, id, false, false); built++; } catch { } }
            // 统计感应塔(2201)节点的 networkId 分布。
            var ps = f.powerSystem;
            var nets = new HashSet<int>();
            int teslaNodes = 0, relayNodes = 0, isolated = 0;
            if (ps != null && ps.nodePool != null)
            {
                for (int i = 1; i < ps.nodeCursor && i < ps.nodePool.Length; i++)
                {
                    var nd = ps.nodePool[i];
                    if (nd.id != i || nd.entityId <= 0) continue;
                    int eid = nd.entityId;
                    if (eid >= f.entityCursor || f.entityPool[eid].id != eid) continue;
                    int proto = f.entityPool[eid].protoId;
                    if (proto == 2201) { teslaNodes++; nets.Add(nd.networkId); if (nd.networkId == 0) isolated++; }
                    else if (proto == 2212) relayNodes++;
                }
            }
            return "{\"status\":\"ok\",\"builtPower\":" + built +
                   ",\"teslaNodes\":" + teslaNodes + ",\"relayNodes\":" + relayNodes +
                   ",\"teslaNetworks\":" + nets.Count + ",\"isolatedTesla\":" + isolated + "}";
        }

        /// <summary>4.4.6 全电网普查：建成全部电力节点虚影后，统计 PowerSystem.nodePool 里「所有」电力节点
        /// （感应塔2201/配电站2212/无线塔2202/各类发电设备）的独立 networkId 总数——这才是玩家点开电塔看到
        /// 的电网数。只数感应塔会漏掉大矿机配电站自成孤岛的情形。同时给出每类节点数与孤立(networkId=0)数。</summary>
        public static string GridNetworkCensus()
        {
            PlanetFactory f = F();
            Player player = GameMain.mainPlayer;
            if (f == null || player == null) return NoSave();
            int built = 0;
            var ids = new List<int>();
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            {
                var pd = f.prebuildPool[i];
                if (pd.id == i && !pd.isDestroyed && IsPowerProto(pd.protoId)) ids.Add(i);
            }
            foreach (int id in ids) { try { f.BuildFinally(player, id, false, false); built++; } catch { } }
            var ps = f.powerSystem;
            var nets = new HashSet<int>();
            int total = 0, isolated = 0, tesla = 0, sub = 0, other = 0;
            var netSize = new Dictionary<int, int>();
            var netPos = new Dictionary<int, Vector3>();
            if (ps != null && ps.nodePool != null)
            {
                for (int i = 1; i < ps.nodeCursor && i < ps.nodePool.Length; i++)
                {
                    var nd = ps.nodePool[i];
                    if (nd.id != i || nd.entityId <= 0) continue;
                    int eid = nd.entityId;
                    if (eid >= f.entityCursor || f.entityPool[eid].id != eid) continue;
                    int proto = f.entityPool[eid].protoId;
                    if (!IsPowerProto(proto)) continue;
                    total++;
                    if (proto == 2201) tesla++; else if (proto == 2212) sub++; else other++;
                    if (nd.networkId == 0) { isolated++; continue; }
                    nets.Add(nd.networkId);
                    int c; netSize.TryGetValue(nd.networkId, out c); netSize[nd.networkId] = c + 1;
                    if (!netPos.ContainsKey(nd.networkId)) netPos[nd.networkId] = f.entityPool[eid].pos;
                }
            }
            var sizes = new List<string>();
            string smallPos = "";
            foreach (var kv in netSize) { sizes.Add(kv.Key + ":" + kv.Value); if (kv.Value <= 1) smallPos += netPos[kv.Key].ToString("F1") + ";"; }
            return "{\"status\":\"ok\",\"builtPower\":" + built +
                   ",\"powerNodes\":" + total + ",\"tesla\":" + tesla + ",\"substation\":" + sub + ",\"other\":" + other +
                   ",\"networks\":" + nets.Count + ",\"isolated\":" + isolated +
                   ",\"netSizes\":\"" + string.Join(",", sizes.ToArray()) + "\",\"smallNetPos\":\"" + smallPos + "\"}";
        }

        private static bool IsPowerProto(int proto)
        {
            // 电力节点：感应塔/无线塔/配电站 + 常见发电设备（风电2203/火电2204/核电2205/太阳2206/射线2207/小太阳2208/锅2209）
            return proto == 2201 || proto == 2202 || proto == 2212 ||
                   (proto >= 2203 && proto <= 2209);
        }

        /// <summary>4.4.7 调参：设置电网步长安全系数全局覆盖（intArg=margin×1000，880=0.880 / 950=0.950 / 1000=1.0；0=恢复各类默认）。
        /// 放宽→中继间距变大→中继数变少；超过原生连结距离会断链成多网。配合 GridNetworkCensus 迭代找「最宽且 1 网」最优。</summary>
        public static string SetGridMargin(int marginMilli)
        {
            PowerGridKit.MarginOverride = marginMilli > 0 ? marginMilli / 1000f : 0f;
            return "{\"status\":\"ok\",\"marginOverride\":" + PowerGridKit.MarginOverride.ToString("0.###") + "}";
        }

        /// <summary>4.4.8 诊断：扫描已建成实体两两 buildCollider 世界 OBB 相交，报告模型碰撞对。
        /// 用于核实「摆完+建成后是否有穿模」。只统计不同实体间的重叠（同一实体多碰撞盒不算）。</summary>
        public static string CollisionScan()
        {
            PlanetFactory f = F();
            if (f == null) return NoSave();
            var boxes = new List<GmpBox>();
            var owner = new List<int>();
            var proto = new List<int>();
            int entCount = 0;
            for (int e = 1; e < f.entityCursor && e < f.entityPool.Length; e++)
            {
                var ed = f.entityPool[e];
                if (ed.id != e || ed.protoId <= 0) continue;
                var item = LDB.items.Select(ed.protoId);
                if (item == null) continue;
                var desc = item.prefabDesc;
                if (desc == null || desc.buildColliders == null || desc.buildColliders.Length == 0) continue;
                entCount++;
                Pose pose = new Pose(ed.pos, ed.rot);
                for (int c = 0; c < desc.buildColliders.Length; c++)
                {
                    boxes.Add(GmpBox.FromColliderData(desc.buildColliders[c]).BindToPose(pose));
                    owner.Add(e); proto.Add(ed.protoId);
                }
            }
            var seen = new HashSet<string>();
            var pairs = new List<string>();
            var realPairs = new List<string>();
            int colliding = 0;
            int powerCollisions = 0;   // 涉及电力节点(2201/2212)的穿模——电网工程真正该清零的指标
            int connectedOverlaps = 0; // 相连建筑接口处搭接（蓝图设计，良性）
            int realCollisions = 0;    // 不相连却相交——真穿模
            for (int i = 0; i < boxes.Count; i++)
            {
                for (int j = i + 1; j < boxes.Count; j++)
                {
                    if (owner[i] == owner[j]) continue;
                    if (!GmpGeometry.ObbObb(boxes[i], boxes[j])) continue;
                    int a = Math.Min(owner[i], owner[j]), b = Math.Max(owner[i], owner[j]);
                    string key = a + "-" + b;
                    if (!seen.Add(key)) continue;
                    colliding++;
                    bool powerInvolved = proto[i] == 2201 || proto[i] == 2212 || proto[j] == 2201 || proto[j] == 2212;
                    if (powerInvolved) powerCollisions++;
                    // 相连建筑（带→站接口，含经分拣器/带的 2 跳间接相连）在接口处碰撞体天然搭接，属蓝图设计、非穿模。
                    bool connected = AreConnected(f, owner[i], owner[j]) || AreConnected2Hop(f, owner[i], owner[j]);
                    if (connected) connectedOverlaps++;
                    else
                    {
                        realCollisions++;
                        if (realPairs.Count < 40)
                        {
                            Vector3 pa = f.entityPool[a].pos, pb = f.entityPool[b].pos;
                            realPairs.Add(proto[i] + "#" + a + " x " + proto[j] + "#" + b + " d=" + (pa - pb).magnitude.ToString("0.0"));
                        }
                    }
                    if (pairs.Count < 40 && powerInvolved)
                    {
                        Vector3 pa = f.entityPool[a].pos, pb = f.entityPool[b].pos;
                        pairs.Add(proto[i] + "#" + a + " x " + proto[j] + "#" + b + " d=" + (pa - pb).magnitude.ToString("0.0"));
                    }
                }
            }
            return "{\"status\":\"ok\",\"entities\":" + entCount + ",\"boxes\":" + boxes.Count +
                   ",\"collidingPairs\":" + colliding + ",\"powerCollisions\":" + powerCollisions +
                   ",\"connectedOverlaps\":" + connectedOverlaps + ",\"realCollisions\":" + realCollisions +
                   ",\"powerPairs\":\"" + string.Join(";", pairs.ToArray()) +
                   "\",\"realPairs\":\"" + string.Join(";", realPairs.ToArray()) + "\"}";
        }

        /// <summary>4.4.9 全局后置电网是否已收尾（无挂起请求且无摆放/电网 job 在跑）。测试等它再普查/建成。</summary>
        public static string GridIdle()
        {
            return "{\"idle\":" + (GlobalPowerGrid.IsIdle ? "true" : "false") + "}";
        }

        public static string GridRepairDiag()
        {
            return "{\"diag\":\"" + GiantMinerPlacementJob.LastRepairDiag.Replace("\"", "'") + "\"}";
        }

        /// <summary>两实体是否经任一插槽直连（ReadObjectConn 双向任一侧命中即算相连）。</summary>
        private static bool AreConnected(PlanetFactory f, int a, int b)
        {
            for (int s = 0; s < 16; s++)
            {
                bool o; int other, oslot;
                f.ReadObjectConn(a, s, out o, out other, out oslot);
                if (other == b) return true;
                f.ReadObjectConn(b, s, out o, out other, out oslot);
                if (other == a) return true;
            }
            return false;
        }

        /// <summary>2 跳间接相连：a→x→b（带→分拣器→站这类印章内部转运）。只读 a 的邻居再查其是否连 b。</summary>
        private static bool AreConnected2Hop(PlanetFactory f, int a, int b)
        {
            for (int s = 0; s < 16; s++)
            {
                bool o; int mid, oslot;
                f.ReadObjectConn(a, s, out o, out mid, out oslot);
                if (mid > 0 && mid != b && AreConnected(f, mid, b)) return true;
                f.ReadObjectConn(b, s, out o, out mid, out oslot);
                if (mid > 0 && mid != a && AreConnected(f, mid, a)) return true;
            }
            return false;
        }

        /// <summary>4.4.6 诊断：只建成感应塔(2201)虚影、中继配电站(2212)仍留虚影，数感应塔 networkId 分布。
        /// 复现玩家「只建了电塔、中继还没建」时看到的多电网现象——若 networks&gt;1 说明电网靠中继建成才连通。</summary>
        public static string OilGridTeslaOnly()
        {
            PlanetFactory f = F();
            Player player = GameMain.mainPlayer;
            if (f == null || player == null) return NoSave();
            int built = 0;
            var ids = new List<int>();
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            {
                var pd = f.prebuildPool[i];
                if (pd.id == i && !pd.isDestroyed && pd.protoId == 2201) ids.Add(i);
            }
            foreach (int id in ids) { try { f.BuildFinally(player, id, false, false); built++; } catch { } }
            var ps = f.powerSystem;
            var nets = new HashSet<int>();
            int teslaNodes = 0, isolated = 0;
            if (ps != null && ps.nodePool != null)
            {
                for (int i = 1; i < ps.nodeCursor && i < ps.nodePool.Length; i++)
                {
                    var nd = ps.nodePool[i];
                    if (nd.id != i || nd.entityId <= 0) continue;
                    int eid = nd.entityId;
                    if (eid >= f.entityCursor || f.entityPool[eid].id != eid) continue;
                    if (f.entityPool[eid].protoId != 2201) continue;
                    teslaNodes++;
                    if (nd.networkId == 0) { isolated++; continue; }
                    nets.Add(nd.networkId);
                }
            }
            return "{\"status\":\"ok\",\"builtTesla\":" + built + ",\"teslaNodes\":" + teslaNodes +
                   ",\"networks\":" + nets.Count + ",\"isolated\":" + isolated + "}";
        }

        /// <summary>诊断：每座已建成 PLS(2103) 到最近感应塔(2201)节点的球面投影弦距 vs 感应塔覆盖半径，
        /// 定位「覆盖圈外」边缘案例的几何根因（蓝图经度网格随纬度拉伸）。须先 OilCompleteAll 建成。</summary>
        public static string OilPlsCoverageDiag()
        {
            PlanetFactory f = F();
            if (f == null || f.powerSystem == null) return NoSave();
            var ps = f.powerSystem;
            float coverR = 0f;
            ItemProto tower = LDB.items != null ? LDB.items.Select(2201) : null;
            if (tower != null && tower.prefabDesc != null) coverR = tower.prefabDesc.powerCoverRadius;
            float num = f.planet.realRadius + 0.2f;
            // 收集感应塔(2201)实体的球面投影位置（与 PowerSystem.OnNodeAdded 同式：pos/(alt/num)）。
            var teslaPos = new List<Vector3>();
            var teslaNet = new List<int>();
            for (int i = 1; i < ps.nodeCursor && i < ps.nodePool.Length; i++)
            {
                var nd = ps.nodePool[i];
                if (nd.id != i || nd.entityId <= 0) continue;
                int eid = nd.entityId;
                if (eid >= f.entityCursor || f.entityPool[eid].id != eid) continue;
                if (f.entityPool[eid].protoId != 2201) continue;
                float ta = f.entityPool[eid].alt / num;
                Vector3 tp = f.entityPool[eid].pos;
                teslaPos.Add(new Vector3(tp.x / ta, tp.y / ta, tp.z / ta));
                teslaNet.Add(nd.networkId);
            }
            var sb = new StringBuilder();
            sb.Append("{\"coverRadius\":").Append(coverR.ToString("F2")).Append(",\"pls\":[");
            bool first = true;
            for (int i = 1; i < ps.consumerCursor && i < ps.consumerPool.Length; i++)
            {
                var cs = ps.consumerPool[i];
                if (cs.id != i || cs.entityId <= 0) continue;
                int eid = cs.entityId;
                if (eid >= f.entityCursor || f.entityPool[eid].id != eid) continue;
                if (f.entityPool[eid].protoId != 2103) continue;
                float pa = cs.plugAlt / num;
                Vector3 pp = new Vector3(cs.plugPos.x / pa, cs.plugPos.y / pa, cs.plugPos.z / pa);
                float best = float.MaxValue; int bestNet = 0;
                for (int t = 0; t < teslaPos.Count; t++)
                {
                    float dx = pp.x - teslaPos[t].x, dy = pp.y - teslaPos[t].y, dz = pp.z - teslaPos[t].z;
                    float d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 < best) { best = d2; bestNet = teslaNet[t]; }
                }
                float dist = best < float.MaxValue ? Mathf.Sqrt(best) : -1f;
                if (!first) sb.Append(','); first = false;
                sb.Append("{\"entity\":").Append(eid)
                  .Append(",\"dist\":").Append(dist.ToString("F2"))
                  .Append(",\"inCover\":").Append(dist >= 0f && dist <= coverR ? "true" : "false")
                  .Append(",\"networkId\":").Append(cs.networkId)
                  .Append(",\"lat\":").Append((Mathf.Asin(Mathf.Clamp(pp.normalized.y, -1f, 1f)) * Mathf.Rad2Deg).ToString("F1"))
                  .Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }
}