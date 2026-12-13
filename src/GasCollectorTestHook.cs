// 气态采集站全球摆放（合并版）无人值守测试钩子。
// 仅由 FangZhenqi 命令通道（通用 invoke 反射）调用，不参与正常游玩逻辑。
// 所有方法 public static，返回 JSON 字符串；签名 ()/(int)/(string)。
using System;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace DSPBlueprintOffset
{
    public static class GasCollectorTestHook
    {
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

        private static PlanetFactory F()
        {
            if (!GameMain.isRunning || GameMain.data == null) return null;
            PlanetData p = GameMain.localPlanet;
            return p != null ? p.factory : null;
        }

        /// <summary>总状态：功能门面 + 引擎 + 当前星球 + 采集站虚影/实体计数。</summary>
        public static string GcState()
        {
            var sb = new StringBuilder();
            sb.Append('{');
            sb.Append("\"standalonePresent\":").Append(GasCollectorPlacerFeature.StandalonePresent ? "true" : "false");
            sb.Append(",\"standaloneEnabled\":").Append(GasCollectorPlacerFeature.StandaloneEnabledCount());
            sb.Append(",\"count\":").Append(GasCollectorPlacerFeature.Count);
            sb.Append(",\"countText\":"); Esc(sb, GasCollectorPlacerFeature.GetCountText());
            sb.Append(",\"placing\":").Append(GasCollectorPlacerFeature.IsPlacing ? "true" : "false");
            sb.Append(",\"placed\":").Append(GasCollectorPlacer.Placed);
            sb.Append(",\"target\":").Append(GasCollectorPlacer.Target);
            sb.Append(",\"statusText\":"); Esc(sb, GasCollectorPlacerFeature.StatusText);
            sb.Append(",\"planetHint\":"); Esc(sb, GasCollectorPlacerFeature.PlanetHint());
            PlanetData p = GameMain.isRunning && GameMain.data != null ? GameMain.localPlanet : null;
            if (p != null)
            {
                sb.Append(",\"planetName\":"); Esc(sb, p.displayName);
                sb.Append(",\"planetType\":").Append((int)p.type);
                sb.Append(",\"planetTypeName\":"); Esc(sb, p.type.ToString());
                sb.Append(",\"realRadius\":").Append(p.realRadius.ToString("F2"));
                sb.Append(",\"gasItems\":").Append(p.gasItems != null ? p.gasItems.Length : 0);
            }
            else sb.Append(",\"planet\":null");
            int pre, ent;
            CountCollectors(out pre, out ent);
            sb.Append(",\"collectorPrebuilds\":").Append(pre);
            sb.Append(",\"collectorEntities\":").Append(ent);
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>设置数量（走门面钳制 + 写盘），返回规范化文本。</summary>
        public static string GcSetCount(int n)
        {
            string canonical = GasCollectorPlacerFeature.SetCountText(n.ToString());
            return "{\"requested\":" + n + ",\"canonical\":" + (canonical ?? "null") +
                   ",\"count\":" + GasCollectorPlacerFeature.Count + "}";
        }

        /// <summary>按当前数量开始摆放。</summary>
        public static string GcStart()
        {
            bool started = GasCollectorPlacerFeature.StartPlacement();
            return "{\"started\":" + (started ? "true" : "false") +
                   ",\"placing\":" + (GasCollectorPlacerFeature.IsPlacing ? "true" : "false") +
                   ",\"target\":" + GasCollectorPlacer.Target +
                   ",\"statusText\":" + Q(GasCollectorPlacerFeature.StatusText) + "}";
        }

        /// <summary>先设数量再开始（小批量测试用）。</summary>
        public static string GcStartCount(int n)
        {
            GasCollectorPlacerFeature.SetCountText(n.ToString());
            return GcStart();
        }

        /// <summary>手动推进引擎 n 帧（确定性测试；正常游玩由 Update 每帧驱动）。</summary>
        public static string GcTick(int frames)
        {
            if (frames < 1) frames = 1;
            if (frames > 100000) frames = 100000;
            for (int i = 0; i < frames; i++) GasCollectorPlacer.Tick();
            int pre, ent;
            CountCollectors(out pre, out ent);
            return "{\"placed\":" + GasCollectorPlacer.Placed +
                   ",\"target\":" + GasCollectorPlacer.Target +
                   ",\"running\":" + (GasCollectorPlacer.Running ? "true" : "false") +
                   ",\"collectorPrebuilds\":" + pre +
                   ",\"collectorEntities\":" + ent +
                   ",\"statusText\":" + Q(GasCollectorPlacerFeature.StatusText) + "}";
        }

        /// <summary>取消剩余摆放。</summary>
        public static string GcCancel()
        {
            GasCollectorPlacerFeature.CancelPlacement();
            return "{\"placing\":" + (GasCollectorPlacerFeature.IsPlacing ? "true" : "false") +
                   ",\"placed\":" + GasCollectorPlacer.Placed +
                   ",\"statusText\":" + Q(GasCollectorPlacerFeature.StatusText) + "}";
        }

        /// <summary>探针：采集站虚影计数 + 最小两两间距 + 轨道半径范围（验证球面布局/避让）。</summary>
        public static string GcProbe()
        {
            PlanetFactory f = F();
            if (f == null) return NoSave();
            var pos = new System.Collections.Generic.List<Vector3>();
            PrebuildData[] pb = f.prebuildPool;
            if (pb != null)
                for (int i = 1; i < f.prebuildCursor && i < pb.Length; i++)
                    if (pb[i].id == i && !pb[i].isDestroyed && pb[i].protoId == 2105) pos.Add(pb[i].pos);
            int ent = 0;
            EntityData[] ep = f.entityPool;
            if (ep != null)
                for (int i = 1; i < f.entityCursor && i < ep.Length; i++)
                    if (ep[i].id == i && ep[i].protoId == 2105) ent++;

            float minSqr = float.MaxValue, minR = float.MaxValue, maxR = 0f;
            for (int i = 0; i < pos.Count; i++)
            {
                float r = pos[i].magnitude;
                if (r < minR) minR = r;
                if (r > maxR) maxR = r;
                for (int j = i + 1; j < pos.Count; j++)
                {
                    float d = (pos[i] - pos[j]).sqrMagnitude;
                    if (d < minSqr) minSqr = d;
                }
            }
            return "{\"collectorPrebuilds\":" + pos.Count +
                   ",\"collectorEntities\":" + ent +
                   ",\"minSpacing\":" + (pos.Count >= 2 ? Mathf.Sqrt(minSqr).ToString("F2") : "null") +
                   ",\"minSpacingSqr\":" + (pos.Count >= 2 ? minSqr.ToString("F1") : "null") +
                   ",\"orbitRadiusMin\":" + (pos.Count > 0 ? minR.ToString("F2") : "null") +
                   ",\"orbitRadiusMax\":" + (pos.Count > 0 ? maxR.ToString("F2") : "null") + "}";
        }

        /// <summary>列出 HotkeyHub 所有条目标签（验证合并后无气态采集站快捷键）。</summary>
        public static string GcHotkeys()
        {
            var sb = new StringBuilder();
            sb.Append("{\"entries\":[");
            DSPMiaoToolbox.HotkeyHub.Entry[] es = DSPMiaoToolbox.HotkeyHub.Entries;
            bool hasGas = false;
            if (es != null)
            {
                for (int i = 0; i < es.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    Esc(sb, es[i].Label);
                    string lab = (es[i].Label ?? "") + (es[i].LabelEn ?? "");
                    if (lab.IndexOf("气态", StringComparison.Ordinal) >= 0 ||
                        lab.IndexOf("采集站", StringComparison.Ordinal) >= 0 ||
                        lab.IndexOf("collector", StringComparison.OrdinalIgnoreCase) >= 0) hasGas = true;
                }
            }
            sb.Append("],\"count\":").Append(es != null ? es.Length : 0);
            sb.Append(",\"hasGasEntry\":").Append(hasGas ? "true" : "false");
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>列出本恒星系所有行星类型（找真实气巨星用）。</summary>
        public static string GcPlanets()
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
                sb.Append("{\"id\":").Append(p.id);
                sb.Append(",\"index\":").Append(i);
                sb.Append(",\"name\":"); Esc(sb, p.displayName);
                sb.Append(",\"type\":").Append((int)p.type);
                sb.Append(",\"typeName\":"); Esc(sb, p.type.ToString());
                sb.Append(",\"gasItems\":").Append(p.gasItems != null ? p.gasItems.Length : 0);
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        // 测试场景脚手架：把当前星球强制设为气巨星（on=1）/恢复（on=0），
        // 以便在没有天然气巨星的存档里也能驱动真实 Start() 路径。仅测试用。
        private static EPlanetType _origType;
        private static int[] _origGas;
        private static bool _forced;

        public static string GcForceGas(int on)
        {
            PlanetData p = GameMain.isRunning && GameMain.data != null ? GameMain.localPlanet : null;
            if (p == null) return NoSave();
            if (on != 0)
            {
                if (!_forced) { _origType = p.type; _origGas = p.gasItems; _forced = true; }
                p.type = EPlanetType.Gas;
                if (p.gasItems == null || p.gasItems.Length == 0) p.gasItems = new int[] { 1011, 1012 }; // 氢/可燃冰
                return "{\"forced\":true,\"type\":" + (int)p.type + ",\"gasItems\":" + p.gasItems.Length + "}";
            }
            if (_forced) { p.type = _origType; p.gasItems = _origGas; _forced = false; }
            return "{\"forced\":false,\"type\":" + (int)p.type + "}";
        }

        /// <summary>当前星球 / 工厂就绪状态。</summary>
        public static string GcWhereAmI()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            PlanetData lp = GameMain.localPlanet;
            Player player = GameMain.mainPlayer;
            if (lp == null) return "{\"status\":\"no-planet\"}";
            return "{\"status\":\"ok\",\"id\":" + lp.id +
                   ",\"name\":" + Q(lp.displayName) +
                   ",\"type\":" + (int)lp.type +
                   ",\"realRadius\":" + lp.realRadius.ToString("0.#") +
                   ",\"loaded\":" + (lp.loaded ? "true" : "false") +
                   ",\"factoryLoaded\":" + (lp.factoryLoaded ? "true" : "false") +
                   ",\"playerFactory\":" + (player != null && player.factory != null ? "true" : "false") + "}";
        }

        /// <summary>列出全银河所有气巨星（EPlanetType.Gas）。</summary>
        public static string GcListGas()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            GameData game = GameMain.data;
            if (game.galaxy == null || game.galaxy.stars == null) return "{\"status\":\"no-galaxy\"}";
            var sb = new StringBuilder();
            sb.Append("{\"planets\":[");
            bool first = true;
            foreach (StarData st in game.galaxy.stars)
            {
                if (st == null || st.planets == null) continue;
                foreach (PlanetData p in st.planets)
                {
                    if (p == null || p.type != EPlanetType.Gas) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"id\":").Append(p.id)
                      .Append(",\"name\":"); Esc(sb, p.displayName);
                    sb.Append(",\"realRadius\":").Append(p.realRadius.ToString("0.#"))
                      .Append(",\"gasItems\":").Append(p.gasItems != null ? p.gasItems.Length : 0)
                      .Append(",\"factoryLoaded\":").Append(p.factoryLoaded ? "true" : "false")
                      .Append('}');
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static PlanetData FindGasGiant(int planetId)
        {
            GameData game = GameMain.data;
            if (game == null || game.galaxy == null || game.galaxy.stars == null) return null;
            PlanetData firstGas = null;
            foreach (StarData st in game.galaxy.stars)
            {
                if (st == null || st.planets == null) continue;
                foreach (PlanetData p in st.planets)
                {
                    if (p == null || p.type != EPlanetType.Gas) continue;
                    if (p.gasItems == null || p.gasItems.Length == 0) continue;
                    if (planetId > 0 && p.id == planetId) return p;
                    if (firstGas == null) firstGas = p;
                }
            }
            return planetId > 0 ? null : firstGas;
        }

        /// <summary>跃迁到气巨星（planetId&lt;=0 选第一个）。LeavePlanet+传送+ArrivePlanet+Load+LoadFactory。</summary>
        public static string GcWarp(int planetId)
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            GameData game = GameMain.data;
            Player player = GameMain.mainPlayer;
            if (player == null) return "{\"status\":\"no-player\"}";
            PlanetData target = FindGasGiant(planetId);
            if (target == null) return "{\"status\":\"no-gas-giant\",\"id\":" + planetId + "}";
            if (game.localPlanet == target && target.factoryLoaded && player.factory != null)
                return "{\"status\":\"ready\",\"id\":" + target.id + "}";
            if (game.localPlanet != null) game.LeavePlanet();
            Vector3 landDir = new Vector3(0.3f, 0.5f, 0.8f).normalized;
            try
            {
                VectorLF3 dir = player.uPosition - target.uPosition;
                double mag = Math.Sqrt(dir.x * dir.x + dir.y * dir.y + dir.z * dir.z);
                if (mag < 1.0) dir = new VectorLF3(0.3, 0.5, 0.8);
                dir = dir.normalized;
                player.uPosition = target.uPosition + dir * ((double)target.realRadius + 20.0);
                player.uVelocity = VectorLF3.zero;
                landDir = new Vector3((float)dir.x, (float)dir.y, (float)dir.z).normalized;
            }
            catch { }
            game.ArrivePlanet(target);
            if (!target.loaded) target.Load();
            if (!target.factoryLoaded && target.loaded) target.LoadFactory();
            if (player.planetId == target.id) player.position = landDir * (target.realRadius + 2f);
            return "{\"status\":\"ok\",\"id\":" + target.id + ",\"realRadius\":" + target.realRadius.ToString("0.#") + "}";
        }

        /// <summary>清空手 + 背包，使下一次摆放必走虚影路径。</summary>
        public static string GcClearMaterials()
        {
            Player player = GameMain.mainPlayer;
            if (player == null) return "{\"status\":\"no-player\"}";
            try { player.SetHandItems(0, 0); } catch { }
            StorageComponent pkg = player.package;
            int cleared = 0;
            if (pkg != null && pkg.grids != null)
            {
                for (int i = 0; i < pkg.grids.Length; i++)
                {
                    if (pkg.grids[i].count > 0 || pkg.grids[i].itemId > 0)
                    {
                        pkg.grids[i].itemId = 0; pkg.grids[i].count = 0;
                        pkg.grids[i].inc = 0; pkg.grids[i].stackSize = 0;
                        cleared++;
                    }
                }
                try { pkg.NotifyStorageChange(); } catch { }
            }
            return "{\"status\":\"ok\",\"gridsCleared\":" + cleared + ",\"collectorsLeft\":" + CountCollectorsInHand(player) + "}";
        }

        private static int CountCollectorsInHand(Player player)
        {
            int n = 0;
            if (player == null) return 0;
            if (player.inhandItemId == 2105) n += player.inhandItemCount;
            StorageComponent pkg = player.package;
            if (pkg != null && pkg.grids != null)
                for (int i = 0; i < pkg.grids.Length; i++)
                    if (pkg.grids[i].itemId == 2105) n += pkg.grids[i].count;
            return n;
        }

        /// <summary>发放采集站 + 满能量，供已付款路径测试。</summary>
        public static string GcGrantMaterials(int count)
        {
            Player player = GameMain.mainPlayer;
            if (player == null) return "{\"status\":\"no-player\"}";
            if (count < 1) count = 400;
            StorageComponent pkg = player.package;
            int remain = 0;
            int added = pkg != null ? pkg.AddItemStacked(2105, count, 0, out remain) : 0;
            if (player.mecha != null) player.mecha.coreEnergy = player.mecha.coreEnergyCap;
            return "{\"status\":\"ok\",\"requested\":" + count + ",\"added\":" + added + ",\"remain\":" + remain + "}";
        }

        /// <summary>上一次任务首个 BuildOne 的取材分支诊断。</summary>
        public static string GcBuildDiag()
        {
            return "{\"inhandBranch\":" + GasCollectorPlacer.DiagInhandBranch +
                   ",\"firstInhandId\":" + GasCollectorPlacer.DiagFirstInhandId +
                   ",\"firstInhandCount\":" + GasCollectorPlacer.DiagFirstInhandCount +
                   ",\"firstPkgCollectors\":" + GasCollectorPlacer.DiagFirstPkgCollectors +
                   ",\"firstTaken\":" + GasCollectorPlacer.DiagFirstTaken + "}";
        }

        /// <summary>采集站虚影/实体普查（paid=已付款 ghost=虚影）。</summary>
        public static string GcCensus()
        {
            PlanetFactory f = F();
            int pbTotal = 0, pbPaid = 0, pbGhost = 0, entTotal = 0;
            if (f != null)
            {
                for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
                {
                    PrebuildData pd = f.prebuildPool[i];
                    if (pd.id != i || pd.protoId != 2105) continue;
                    pbTotal++;
                    if (pd.itemRequired > 0) pbGhost++; else pbPaid++;
                }
                for (int i = 1; i < f.entityCursor && i < f.entityPool.Length; i++)
                {
                    EntityData e = f.entityPool[i];
                    if (e.id == i && e.protoId == 2105) entTotal++;
                }
            }
            return "{\"prebuildTotal\":" + pbTotal + ",\"prebuildPaid\":" + pbPaid +
                   ",\"prebuildGhost\":" + pbGhost + ",\"entityTotal\":" + entTotal + "}";
        }

        /// <summary>把机甲移到采集站虚影质心上方，供原生建造可达。</summary>
        public static string GcGotoGhosts()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            GameData game = GameMain.data;
            Player player = GameMain.mainPlayer;
            if (player == null || game.localPlanet == null || player.factory == null) return "{\"status\":\"no-planet\"}";
            PlanetFactory f = player.factory;
            PlanetData planet = game.localPlanet;
            int n = 0; Vector3 sum = Vector3.zero;
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            {
                PrebuildData pd = f.prebuildPool[i];
                if (pd.id != i || pd.protoId != 2105) continue;
                n++; sum += pd.pos;
            }
            if (n == 0) return "{\"status\":\"ok\",\"ghosts\":0}";
            Vector3 c = (sum / n).normalized;
            player.position = c * (planet.realRadius + 2f);
            player.uVelocity = VectorLF3.zero;
            player.uPosition = planet.uPosition + new VectorLF3(c.x, c.y, c.z) * (planet.realRadius + 2.0);
            return "{\"status\":\"ok\",\"ghosts\":" + n + "}";
        }

        /// <summary>对每个采集站虚影驱动原生 BuildFinally（模拟无人机完工），证明虚影经官方路径转为实体。</summary>
        public static string GcCompleteGhosts()
        {
            Player player = GameMain.mainPlayer;
            if (player == null || player.factory == null) return "{\"status\":\"no-factory\"}";
            PlanetFactory f = player.factory;
            var ids = new System.Collections.Generic.List<int>();
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            {
                PrebuildData pd = f.prebuildPool[i];
                if (pd.id == i && pd.protoId == 2105) ids.Add(i);
            }
            int built = 0;
            foreach (int id in ids)
            {
                try { f.BuildFinally(player, id, false, false); built++; }
                catch { }
            }
            return "{\"status\":\"ok\",\"attempted\":" + ids.Count + ",\"built\":" + built + "}";
        }

        private static void CountCollectors(out int pre, out int ent)
        {
            pre = 0; ent = 0;
            PlanetFactory f = F();
            if (f == null) return;
            PrebuildData[] pb = f.prebuildPool;
            if (pb != null)
                for (int i = 1; i < f.prebuildCursor && i < pb.Length; i++)
                    if (pb[i].id == i && !pb[i].isDestroyed && pb[i].protoId == 2105) pre++;
            EntityData[] ep = f.entityPool;
            if (ep != null)
                for (int i = 1; i < f.entityCursor && i < ep.Length; i++)
                    if (ep[i].id == i && ep[i].protoId == 2105) ent++;
        }

        private static string Q(string s)
        {
            var sb = new StringBuilder();
            Esc(sb, s);
            return sb.ToString();
        }
    }
}