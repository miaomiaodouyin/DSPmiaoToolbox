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
    }
}