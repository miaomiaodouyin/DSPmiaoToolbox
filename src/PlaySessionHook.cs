// 代打游玩会话钩子（FangZhenqi 命令通道 invoke 调用；不参与正常游玩逻辑）。
// 所有方法 public static，返回 JSON 字符串；签名 ()/(int)/(string)。
// PlayStart：大矿机全球摆放（全部矿脉类型 + 油井蓝图）+ 自动研究队列 + 建造秒完成（按背包判定）。
// PlayStatus：会话进度快照。PlaySave：原生存档到当前存档名。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace DSPBlueprintOffset
{
    public static class PlaySessionHook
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
        private static string Q(string s) { var sb = new StringBuilder(); Esc(sb, s); return sb.ToString(); }

        private static PlanetFactory F()
        {
            if (!GameMain.isRunning || GameMain.data == null) return null;
            PlanetData p = GameMain.localPlanet;
            return p != null ? p.factory : null;
        }

        private static object GmJob()
        {
            FieldInfo fi = typeof(GiantMinerPlacerFeature).GetField("_job", BindingFlags.NonPublic | BindingFlags.Static);
            return fi != null ? fi.GetValue(null) : null;
        }

        /// <summary>开局：大矿机（全类型）+ 油井蓝图 + 自动研究 + 建造秒完成。</summary>
        public static string PlayStart()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            var sb = new StringBuilder();
            sb.Append("{\"status\":\"ok\"");
            // 大矿机筛选窗口确认路径同款入口：StartJob(null) = 全部矿脉类型（内部同时启动油井蓝图 job）
            bool gmStarted = false; string gmErr = null;
            try
            {
                MethodInfo mi = typeof(GiantMinerPlacerFeature).GetMethod("StartJob", BindingFlags.NonPublic | BindingFlags.Static);
                if (mi != null) { mi.Invoke(null, new object[] { null }); gmStarted = GmJob() != null || OilBlueprintPlacerFeature.IsRunning; }
                else gmErr = "StartJob not found";
            }
            catch (Exception e) { gmErr = e.InnerException != null ? e.InnerException.Message : e.Message; }
            sb.Append(",\"gmStarted\":").Append(gmStarted ? "true" : "false");
            if (gmErr != null) sb.Append(",\"gmError\":").Append(Q(gmErr));
            sb.Append(",\"oilRunning\":").Append(OilBlueprintPlacerFeature.IsRunning ? "true" : "false");
            // 自动研究队列
            bool rq = false;
            try { AutoResearchQueueFeature.SetEnable(true); rq = AutoResearchQueueFeature.GetEnable(); } catch { }
            sb.Append(",\"research\":").Append(rq ? "true" : "false");
            // 建造秒完成（按背包判定：背包有料立即完工，没料保持白影）
            bool ib = false;
            try { InstantBuildFeature.SetEnable(true); ib = InstantBuildFeature.Enabled; } catch { }
            sb.Append(",\"instantBuild\":").Append(ib ? "true" : "false");
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>会话进度快照：星球 / 任务状态 / 虚影与实体普查 / 研究队列。</summary>
        public static string PlayStatus()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            PlanetData lp = GameMain.localPlanet;
            PlanetFactory f = F();
            var sb = new StringBuilder();
            sb.Append("{\"status\":\"ok\"");
            sb.Append(",\"planet\":").Append(lp != null ? Q(lp.displayName) : "null");
            sb.Append(",\"gmRunning\":").Append(GmJob() != null ? "true" : "false");
            sb.Append(",\"oilRunning\":").Append(OilBlueprintPlacerFeature.IsRunning ? "true" : "false");
            sb.Append(",\"oilPlaced\":").Append(OilBlueprintPlacerFeature.LastPlaced);
            sb.Append(",\"oilSubstations\":").Append(OilBlueprintPlacerFeature.LastSubstations);
            sb.Append(",\"oilRelay\":").Append(OilBlueprintPlacerFeature.LastRelay);
            sb.Append(",\"oilSkippedUnderwater\":").Append(OilBlueprintPlacerFeature.LastSkippedUnderwater);
            // 普查：大矿机 / 萃取器 / 卫星配电站 的虚影与实体
            int gmId = 0;
            try { ItemProto it = GiantMinerResolver.Find(); if (it != null) gmId = it.ID; } catch { }
            int preTotal = 0, entTotal = 0, gmPre = 0, gmEnt = 0, extPre = 0, extEnt = 0, subPre = 0, subEnt = 0;
            if (f != null)
            {
                for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
                {
                    var pd = f.prebuildPool[i];
                    if (pd.id != i || pd.isDestroyed) continue;
                    preTotal++;
                    if (gmId > 0 && pd.protoId == gmId) gmPre++;
                    if (pd.protoId == 2307) extPre++;
                    if (pd.protoId == 2212) subPre++;
                }
                for (int i = 1; i < f.entityCursor && i < f.entityPool.Length; i++)
                {
                    var e = f.entityPool[i];
                    if (e.id != i) continue;
                    entTotal++;
                    if (gmId > 0 && e.protoId == gmId) gmEnt++;
                    if (e.protoId == 2307) extEnt++;
                    if (e.protoId == 2212) subEnt++;
                }
            }
            sb.Append(",\"gmItem\":").Append(gmId);
            sb.Append(",\"preTotal\":").Append(preTotal).Append(",\"entTotal\":").Append(entTotal);
            sb.Append(",\"gmPre\":").Append(gmPre).Append(",\"gmEnt\":").Append(gmEnt);
            sb.Append(",\"extPre\":").Append(extPre).Append(",\"extEnt\":").Append(extEnt);
            sb.Append(",\"subPre\":").Append(subPre).Append(",\"subEnt\":").Append(subEnt);
            // 研究
            GameHistoryData h = GameMain.data.history;
            if (h != null)
            {
                sb.Append(",\"rqEnable\":").Append(AutoResearchQueueFeature.GetEnable() ? "true" : "false");
                sb.Append(",\"currentTech\":").Append(h.currentTech);
                sb.Append(",\"queueLen\":").Append(h.techQueueLength);
            }
            sb.Append(",\"instantBuild\":").Append(InstantBuildFeature.Enabled ? "true" : "false");
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>覆盖校验：每台已建成大矿机到最近卫星配电站(2212，含虚影)的弦距是否≤供电覆盖半径。
        /// 验证「覆盖贪心」既省配电站又不漏供电。返回 miners/subs/covered/uncovered/maxDist。</summary>
        public static string PlayGmCoverage()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            PlanetFactory f = F();
            if (f == null) return "{\"status\":\"no-factory\"}";
            int gmId = 0;
            try { ItemProto it = GiantMinerResolver.Find(); if (it != null) gmId = it.ID; } catch { }
            if (gmId <= 0) return "{\"status\":\"no-gm-item\"}";
            float coverR = 26.5f;
            try { ItemProto st = LDB.items.Select(2212); if (st != null && st.prefabDesc != null && st.prefabDesc.powerCoverRadius > 0f) coverR = st.prefabDesc.powerCoverRadius; } catch { }
            var subs = new List<Vector3>();
            for (int i = 1; i < f.entityCursor && i < f.entityPool.Length; i++)
            { var e = f.entityPool[i]; if (e.id == i && e.protoId == 2212) subs.Add(e.pos); }
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            { var pd = f.prebuildPool[i]; if (pd.id == i && !pd.isDestroyed && pd.protoId == 2212) subs.Add(pd.pos); }
            int miners = 0, covered = 0, uncovered = 0; float maxD = 0f, minD = float.MaxValue;
            // 矿机位置：实体 + 虚影（虚影位置即最终位置，覆盖是位置关系，建成前后一致）
            var minerPos = new List<Vector3>();
            for (int i = 1; i < f.entityCursor && i < f.entityPool.Length; i++)
            { var e = f.entityPool[i]; if (e.id == i && e.protoId == gmId) minerPos.Add(e.pos); }
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            { var pd = f.prebuildPool[i]; if (pd.id == i && !pd.isDestroyed && pd.protoId == gmId) minerPos.Add(pd.pos); }
            // 4.4.8 覆盖判定计入全部电力节点（配电站2212 coverR≈26.5 + 油井感应塔2201 coverR≈10.5）：
            // 被感应塔罩住的矿机同样有电，旧口径只数2212会把它误报成 uncovered。
            var pnodes = PowerGridKit.CollectExistingPowerNodes(f);
            var uncPos = new List<Vector3>();
            for (int m = 0; m < minerPos.Count; m++)
            {
                Vector3 mp = minerPos[m];
                miners++;
                float bestAny = float.MaxValue, bestCover = float.MaxValue; bool cov = false;
                for (int s = 0; s < pnodes.Count; s++)
                {
                    float d = (mp - pnodes[s].pos).magnitude;
                    if (d < bestAny) bestAny = d;
                    if (d <= pnodes[s].coverR + 0.5f) { cov = true; if (d < bestCover) bestCover = d; }
                }
                float reportD = cov ? bestCover : bestAny;
                if (cov) covered++; else { uncovered++; uncPos.Add(mp); }
                if (reportD > maxD) maxD = reportD;
                if (reportD < minD) minD = reportD;
            }
            // 电网连通性：配电站两两弦距≤原生连结距离(53.5)即互联，并查集数连通分量。
            // =1 表示全星球配电站合成一张网（中继链路无断点）；>1 表示有孤立网段。
            float connD = 53.5f;
            try { ItemProto st2 = LDB.items.Select(2212); if (st2 != null && st2.prefabDesc != null && st2.prefabDesc.powerConnectDistance > 0f) connD = st2.prefabDesc.powerConnectDistance; } catch { }
            int sn = subs.Count;
            var uf = new int[sn]; for (int i = 0; i < sn; i++) uf[i] = i;
            System.Func<int, int> find = null;
            find = x => { while (uf[x] != x) { uf[x] = uf[uf[x]]; x = uf[x]; } return x; };
            float conn2 = connD * connD;
            for (int i = 0; i < sn; i++)
                for (int j = i + 1; j < sn; j++)
                    if ((subs[i] - subs[j]).sqrMagnitude <= conn2) { int ri = find(i), rj = find(j); if (ri != rj) uf[ri] = rj; }
            int components = 0; for (int i = 0; i < sn; i++) if (find(i) == i) components++;
            return "{\"status\":\"ok\",\"miners\":" + miners + ",\"subs\":" + subs.Count +
                   ",\"covered\":" + covered + ",\"uncovered\":" + uncovered +
                   ",\"coverR\":" + coverR.ToString("F1") +
                   ",\"maxDist\":" + (miners > 0 ? maxD.ToString("F1") : "0") +
                   ",\"minDist\":" + (miners > 0 ? minD.ToString("F1") : "0") +
                   ",\"gridComponents\":" + components +
                   ",\"stationPlaced\":" + GiantMinerPlacerFeature.LastStationPlaced +
                   ",\"relayPlaced\":" + GiantMinerPlacerFeature.LastRelayPlaced +
                   ",\"stationSkippedCovered\":" + GiantMinerPlacerFeature.LastStationSkippedCovered +
                   ",\"uncPos\":\"" + (uncPos.Count > 0 ? uncPos[0].ToString("F1") : "") + "\"}";
        }

        /// <summary>矿机间距分布诊断：统计两两弦距 ≤2*coverR(可共享一座配电站) 的矿机对数，
        /// 以及最近邻距离分布。判断覆盖共享是否有空间。</summary>
        public static string PlayGmSpacing()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            PlanetFactory f = F();
            if (f == null) return "{\"status\":\"no-factory\"}";
            int gmId = 0;
            try { ItemProto it = GiantMinerResolver.Find(); if (it != null) gmId = it.ID; } catch { }
            if (gmId <= 0) return "{\"status\":\"no-gm-item\"}";
            float coverR = 26.5f;
            try { ItemProto st = LDB.items.Select(2212); if (st != null && st.prefabDesc != null && st.prefabDesc.powerCoverRadius > 0f) coverR = st.prefabDesc.powerCoverRadius; } catch { }
            var mp = new List<Vector3>();
            for (int i = 1; i < f.entityCursor && i < f.entityPool.Length; i++)
            { var e = f.entityPool[i]; if (e.id == i && e.protoId == gmId) mp.Add(e.pos); }
            for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
            { var pd = f.prebuildPool[i]; if (pd.id == i && !pd.isDestroyed && pd.protoId == gmId) mp.Add(pd.pos); }
            int n = mp.Count;
            int shareablePairs = 0; float sumNN = 0f; float minNN = float.MaxValue, maxNN = 0f;
            int nnLe53 = 0;
            for (int i = 0; i < n; i++)
            {
                float nn = float.MaxValue;
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    float d = (mp[i] - mp[j]).magnitude;
                    if (d < nn) nn = d;
                    if (i < j && d <= 2f * coverR) shareablePairs++;
                }
                if (nn < float.MaxValue) { sumNN += nn; if (nn < minNN) minNN = nn; if (nn > maxNN) maxNN = nn; if (nn <= 2f * coverR) nnLe53++; }
            }
            return "{\"status\":\"ok\",\"miners\":" + n + ",\"coverR\":" + coverR.ToString("F1") +
                   ",\"shareablePairs\":" + shareablePairs +
                   ",\"minersWithShareableNN\":" + nnLe53 +
                   ",\"avgNN\":" + (n > 0 ? (sumNN / n).ToString("F1") : "0") +
                   ",\"minNN\":" + (n > 0 ? minNN.ToString("F1") : "0") +
                   ",\"maxNN\":" + (n > 0 ? maxNN.ToString("F1") : "0") + "}";
        }

        /// <summary>权威核实卫星配电站覆盖/连接半径：
        /// (1) 直接读 LDB 各电力节点 prefabDesc 的 powerCoverRadius/powerConnectDistance；
        /// (2) 读当前星球 PowerSystem.nodePool 里已放置 2212 节点的真实 coverRadius（游戏运行时实际用的值）；
        /// (3) 用游戏自己的 consumerPool.plugPos + networkId 实测每座配电站覆盖到的耗电建筑最远距离。
        /// 三路对照，确认覆盖半径到底是多少。</summary>
        public static string PlaySubstationSpec()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            var sb = new System.Text.StringBuilder();
            sb.Append("{\"status\":\"ok\",\"ldb\":[");
            bool first = true;
            for (int id = 2210; id <= 2214; id++)
            {
                try
                {
                    ItemProto it = LDB.items.Select(id);
                    if (it == null || it.prefabDesc == null) continue;
                    if (!first) sb.Append(","); first = false;
                    sb.Append("{\"id\":").Append(id)
                      .Append(",\"name\":\"").Append(it.name).Append("\"")
                      .Append(",\"isPowerNode\":").Append(it.prefabDesc.isPowerNode ? "true" : "false")
                      .Append(",\"coverR\":").Append(it.prefabDesc.powerCoverRadius.ToString("F2"))
                      .Append(",\"connD\":").Append(it.prefabDesc.powerConnectDistance.ToString("F2")).Append("}");
                }
                catch { }
            }
            sb.Append("],\"runtimeNodes\":[");
            PlanetFactory f = F();
            if (f != null && f.powerSystem != null)
            {
                PowerSystem ps = f.powerSystem;
                first = true;
                int shown = 0;
                for (int i = 1; i < ps.nodeCursor && i < ps.nodePool.Length && shown < 8; i++)
                {
                    var nd = ps.nodePool[i];
                    if (nd.id != i) continue;
                    int eid = nd.entityId;
                    if (eid <= 0 || eid >= f.entityPool.Length) continue;
                    var e = f.entityPool[eid];
                    if (e.id != eid || e.protoId != 2212) continue;
                    // 实测：同 networkId 的耗电建筑 plugPos 到该节点的最远/最近弦距
                    float maxD = 0f, minD = float.MaxValue; int cnt = 0;
                    for (int c = 1; c < ps.consumerCursor && c < ps.consumerPool.Length; c++)
                    {
                        var cs = ps.consumerPool[c];
                        if (cs.id != c || cs.networkId != nd.networkId || cs.networkId == 0) continue;
                        float d = (cs.plugPos - e.pos).magnitude;
                        if (d > maxD) maxD = d; if (d < minD) minD = d; cnt++;
                    }
                    if (!first) sb.Append(","); first = false; shown++;
                    sb.Append("{\"node\":").Append(i)
                      .Append(",\"coverRadius\":").Append(nd.coverRadius.ToString("F2"))
                      .Append(",\"connectDistance\":").Append(nd.connectDistance.ToString("F2"))
                      .Append(",\"net\":").Append(nd.networkId)
                      .Append(",\"consumers\":").Append(cnt)
                      .Append(",\"maxPlugDist\":").Append(cnt > 0 ? maxD.ToString("F1") : "0")
                      .Append(",\"minPlugDist\":").Append(cnt > 0 ? minD.ToString("F1") : "0").Append("}");
                }
            }
            sb.Append("],\"grid\":{");
            try
            {
                var pl = f.planet;
                float seg = pl.aux.mainGrid.segment; float rr = pl.realRadius;   // 网格段数取 mainGrid.segment（planet.segment 是另一粗字段）
                float gridMeter = rr * (Mathf.PI * 2f / (seg * 5f));   // 水平一格弧长（赤道）
                float coverR2212 = 26.5f;
                try { ItemProto st = LDB.items.Select(2212); if (st != null && st.prefabDesc != null && st.prefabDesc.powerCoverRadius > 0f) coverR2212 = st.prefabDesc.powerCoverRadius; } catch { }
                sb.Append("\"segment\":").Append(seg)
                  .Append(",\"realRadius\":").Append(rr.ToString("F1"))
                  .Append(",\"gridMeter\":").Append(gridMeter.ToString("F4"))
                  .Append(",\"coverR2212\":").Append(coverR2212.ToString("F2"))
                  .Append(",\"coverageInGrids\":").Append((coverR2212 / gridMeter).ToString("F2"));
            }
            catch { sb.Append("\"error\":1"); }
            sb.Append("}}");
            return sb.ToString();
        }

        /// <summary>拆除本星球所有大矿机+卫星配电站(2212)（实体+虚影），还原干净星球用于覆盖共享正向测试。
        /// 测试专用：考试脚本备份/恢复存档，拆除不永久影响用户存档。</summary>
        public static string PlayGmReset()
        {
            PlanetFactory f = F();
            if (f == null) return NoSave();
            int gmId = 0;
            try { ItemProto it = GiantMinerResolver.Find(); if (it != null) gmId = it.ID; } catch { }
            var set = new HashSet<int> { 2212 };
            if (gmId > 0) set.Add(gmId);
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

        /// <summary>只启动大矿机摆放（排除油井，避免油井蓝图额外配电站干扰覆盖校验）。</summary>
        public static string PlayGmOnly()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            var filter = new HashSet<int>();
            foreach (EVeinType v in Enum.GetValues(typeof(EVeinType))) if (v != EVeinType.Oil) filter.Add((int)v);
            bool started = false; string err = null;
            try
            {
                MethodInfo mi = typeof(GiantMinerPlacerFeature).GetMethod("StartJob", BindingFlags.NonPublic | BindingFlags.Static);
                if (mi != null) { mi.Invoke(null, new object[] { filter }); started = GmJob() != null; }
                else err = "StartJob not found";
            }
            catch (Exception e) { err = e.InnerException != null ? e.InnerException.Message : e.Message; }
            return "{\"status\":\"ok\",\"gmRunning\":" + (started ? "true" : "false") +
                   (err != null ? ",\"error\":" + Q(err) : "") + "}";
        }

        /// <summary>原生存档到当前存档名（继续游玩的 _lastexit_ 或用户选中的存档）。</summary>
        public static string PlaySave()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            string name = DSPGame.LoadFile;
            bool ok = false; string err = null;
            try { ok = GameSave.SaveCurrentGame(name); }
            catch (Exception e) { err = e.Message; }
            return "{\"status\":\"" + (ok ? "ok" : "fail") + "\",\"saveName\":" + Q(name) +
                   (err != null ? ",\"error\":" + Q(err) : "") + "}";
        }
    }
}