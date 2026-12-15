using System.Collections.Generic;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 电网配套公共算法（4.4.2 起油井 / 大矿机共用，不再各算各的）：
    /// ① 覆盖共享——一座卫星配电站(2212)供电覆盖半径实测 26.5m，远大于矿机/油井间距，
    ///    一座可罩多台用电设备；已被「既有配电站」（含另一功能摆下的）覆盖的设备直接跳过，
    ///    落定一座后把覆盖半径内的设备全部标记已覆盖。配电站数≈簇数而非设备数。
    /// ② 中继数加权 Prim MST——优先把 ≤步长 的边（0 中继）连进树，直接最小化中继配电站总数；
    ///    超距树边等弧长展开成中继航点。电力节点建成瞬间原生自动连结「连结距离」内其他节点，
    ///    故相邻站间距控到连结距离内即全星球（含油井网+矿机网）自动合并成一张。
    /// 两功能各保留自己的落地机械（大矿机原生验证器 / 油井直接虚影），本类只共享纯算法。
    /// </summary>
    internal static class PowerGridKit
    {
        /// <summary>4.4.7 步长安全系数全局调参口（仿真迭代用）：&gt;0 时覆盖油井/大矿机各自的 GridMargin 常量。
        /// 默认 0 = 用各类自己的常量（0.88）。放宽该值→中继间距变大→中继数变少，但超过原生连结距离会断链。</summary>
        public static float MarginOverride = 0f;
        public static float EffectiveMargin(float def) { return MarginOverride > 0f ? MarginOverride : def; }

        /// <summary>归一化球面上两点的弧长（米）。a/b 须已归一化。</summary>
        public static float ArcLen(Vector3 a, Vector3 b, float radius)
        {
            return Mathf.Acos(Mathf.Clamp(Vector3.Dot(a, b), -1f, 1f)) * radius;
        }

        /// <summary>收集星球上已落地的卫星配电站(2212)位置（实体+虚影），用于跨功能覆盖共享。</summary>
        public static List<Vector3> CollectExistingStations(PlanetFactory factory)
        {
            var list = new List<Vector3>();
            if (factory == null) return list;
            var ep = factory.entityPool;
            for (int i = 1; i < factory.entityCursor; i++)
            {
                ref var e = ref ep[i];
                if (e.id == i && e.protoId == 2212) list.Add(e.pos);
            }
            var pp = factory.prebuildPool;
            for (int i = 1; i < factory.prebuildCursor; i++)
            {
                ref var p = ref pp[i];
                if (p.id == i && p.protoId == 2212) list.Add(p.pos);
            }
            return list;
        }

        /// <summary>既有电力节点（位置 + 供电覆盖半径 + 电力连结距离）。2201 感应塔覆盖/连结小、2212 配电站大，各自取值。</summary>
        public struct ExistingNode { public Vector3 pos; public float coverR; public float conn; }

        /// <summary>
        /// 4.4.5：收集星球上已落地的全部电力节点——卫星配电站(2212) + 电力感应塔(2201，含油井蓝图自带的)。
        /// 之前只收 2212，油井感应塔被漏在电网计算外；现在一并纳入覆盖共享与中继 MST 的锚点。
        /// </summary>
        public static List<ExistingNode> CollectExistingPowerNodes(PlanetFactory factory)
        {
            var list = new List<ExistingNode>();
            if (factory == null) return list;
            float teslaCover = 10.5f, stationCover = 26.5f, teslaConn = 16f, stationConn = 60f;
            if (LDB.items != null)
            {
                var t = LDB.items.Select(2201);
                if (t != null && t.prefabDesc != null) { if (t.prefabDesc.powerCoverRadius > 0f) teslaCover = t.prefabDesc.powerCoverRadius; if (t.prefabDesc.powerConnectDistance > 0f) teslaConn = t.prefabDesc.powerConnectDistance; }
                var s = LDB.items.Select(2212);
                if (s != null && s.prefabDesc != null) { if (s.prefabDesc.powerCoverRadius > 0f) stationCover = s.prefabDesc.powerCoverRadius; if (s.prefabDesc.powerConnectDistance > 0f) stationConn = s.prefabDesc.powerConnectDistance; }
            }
            var ep = factory.entityPool;
            for (int i = 1; i < factory.entityCursor; i++)
            {
                ref var e = ref ep[i];
                if (e.id != i) continue;
                if (e.protoId == 2212) list.Add(new ExistingNode { pos = e.pos, coverR = stationCover, conn = stationConn });
                else if (e.protoId == 2201) list.Add(new ExistingNode { pos = e.pos, coverR = teslaCover, conn = teslaConn });
            }
            var pp = factory.prebuildPool;
            for (int i = 1; i < factory.prebuildCursor; i++)
            {
                ref var p = ref pp[i];
                if (p.id != i) continue;
                if (p.protoId == 2212) list.Add(new ExistingNode { pos = p.pos, coverR = stationCover, conn = stationConn });
                else if (p.protoId == 2201) list.Add(new ExistingNode { pos = p.pos, coverR = teslaCover, conn = teslaConn });
            }
            return list;
        }

        /// <summary>4.4.5 异型节点覆盖共享：按各节点自身覆盖半径（感应塔小/配电站大）标记已覆盖设备。</summary>
        public static void InitCoveredByExistingNodes(List<Vector3> consumers, bool[] covered, List<ExistingNode> nodes)
        {
            for (int i = 0; i < consumers.Count; i++)
            {
                if (covered[i]) continue;
                for (int s = 0; s < nodes.Count; s++)
                {
                    float r2 = nodes[s].coverR * nodes[s].coverR;
                    if ((consumers[i] - nodes[s].pos).sqrMagnitude <= r2) { covered[i] = true; break; }
                }
            }
        }

        /// <summary>
        /// 4.4.5：从既有节点里剔除「本工程刚摆下的节点」（位置与 ownPos 重合者）。建中继 MST 时本工程的
        /// 新节点已落地进 entity/prebuild 池，若不排除会被当成锚点预先入树，导致新节点连到自己的复制品、
        /// 中继航点全空。eps 取 2m（建筑间距远大于此）。
        /// </summary>
        public static List<ExistingNode> ExcludeNear(List<ExistingNode> nodes, List<Vector3> ownPos, float eps)
        {
            var result = new List<ExistingNode>();
            if (nodes == null) return result;
            float e2 = eps * eps;
            for (int i = 0; i < nodes.Count; i++)
            {
                bool own = false;
                if (ownPos != null)
                    for (int j = 0; j < ownPos.Count; j++)
                        if ((nodes[i].pos - ownPos[j]).sqrMagnitude <= e2) { own = true; break; }
                if (!own) result.Add(nodes[i]);
            }
            return result;
        }

        /// <summary>把已被既有配电站覆盖（弦距≤coverR）的用电设备标记已覆盖。</summary>
        public static void InitCoveredByExisting(List<Vector3> consumers, bool[] covered, List<Vector3> existingStations, float coverR)
        {
            float r2 = coverR * coverR;
            for (int i = 0; i < consumers.Count; i++)
            {
                if (covered[i]) continue;
                for (int s = 0; s < existingStations.Count; s++)
                    if ((consumers[i] - existingStations[s]).sqrMagnitude <= r2) { covered[i] = true; break; }
            }
        }

        /// <summary>落定一座配电站后，把覆盖半径内（弦距≤coverR）的用电设备全部标记已覆盖。</summary>
        public static void MarkCovered(List<Vector3> consumers, bool[] covered, Vector3 stationPos, float coverR)
        {
            float r2 = coverR * coverR;
            for (int i = 0; i < consumers.Count; i++)
                if (!covered[i] && (consumers[i] - stationPos).sqrMagnitude <= r2) covered[i] = true;
        }

        /// <summary>覆盖半径内未覆盖用电设备计数——给候选落点打分（贪心最大覆盖）。</summary>
        public static int CountUncoveredNear(List<Vector3> consumers, bool[] covered, Vector3 stationPos, float coverR)
        {
            int c = 0; float r2 = coverR * coverR;
            for (int i = 0; i < consumers.Count; i++)
                if (!covered[i] && (consumers[i] - stationPos).sqrMagnitude <= r2) c++;
            return c;
        }

        /// <summary>
        /// 端点异型中继航点（4.4.3 油井用）：端点是蓝图自带的电力感应塔(2201，连结距离 endpointConn 小)，
        /// 中继是卫星配电站(2212，连结距离 relayConn 大)。原生 OnNodeAdded 实证：两节点按
        /// 「max(双方连结距离)」判连（PowerSystem.cs:928-933），故感应塔↔配电站按 relayConn 判连、
        /// 感应塔↔感应塔按 endpointConn 判连。MST 边 D：D≤endpointConn 直连(0 中继)；否则需中继链
        /// A(塔)-r1-…-rk-B(塔)，每段≤relayConn×margin，k=max(1,ceil(D/reach)-1)。
        /// 权重=中继数×100000+弧长，优先少中继边。walkRef 为航点所属树边起点端点下标。
        /// </summary>
        public static void BuildRelayWalkEndpoints(List<Vector3> endpointPos, float radius,
            float endpointConn, float relayConn, float margin,
            out List<Vector3> walk, out List<int> walkRef)
        {
            walk = new List<Vector3>();
            walkRef = new List<int>();
            int n = endpointPos.Count;
            if (n < 2) return;
            float reach = relayConn * margin;          // 中继↔中继 / 塔↔中继 步长
            float direct = endpointConn * margin;      // 塔↔塔 直连阈值
            var pos = new Vector3[n];
            for (int i = 0; i < n; i++) pos[i] = endpointPos[i].normalized;
            var inTree = new bool[n];
            var dist = new float[n];
            var parent = new int[n];
            for (int i = 0; i < n; i++) { dist[i] = float.MaxValue; parent[i] = -1; }
            dist[0] = 0f;
            for (int k = 0; k < n; k++)
            {
                int u = -1; float best = float.MaxValue;
                for (int i = 0; i < n; i++) if (!inTree[i] && dist[i] < best) { best = dist[i]; u = i; }
                if (u < 0) break;
                inTree[u] = true;
                for (int v = 0; v < n; v++)
                {
                    if (inTree[v]) continue;
                    float arc = ArcLen(pos[u], pos[v], radius);
                    int relays = arc <= direct ? 0 : Mathf.Max(1, Mathf.CeilToInt(arc / reach) - 1);
                    float w = relays * 100000f + arc;
                    if (w < dist[v]) { dist[v] = w; parent[v] = u; }
                }
            }
            for (int v = 1; v < n; v++)
            {
                if (parent[v] < 0) continue;
                float arc = ArcLen(pos[parent[v]], pos[v], radius);
                if (arc <= direct) continue;           // 塔塔直连，无需中继
                int seg = Mathf.Max(2, Mathf.CeilToInt(arc / reach));
                for (int i = 1; i < seg; i++)
                {
                    walk.Add(Vector3.Slerp(pos[parent[v]], pos[v], (float)i / seg) * radius);
                    walkRef.Add(parent[v]);
                }
            }
        }

        /// <summary>
        /// 中继数加权 Prim MST → 中继航点。stationPos 为已落地配电站球面坐标；conn 为电力连结距离
        /// （PrefabDesc.powerConnectDistance，异常回退 60m）；margin 为步长安全系数。
        /// 返回 walk（航点球面坐标）+ walkRef（航点所属树边起点配电站下标，水上铺地基的桥面高度基准）。
        /// 权重 = 该边所需中继数×100000 + 弧长：优先 0 中继边，同中继数再比弧长取短。
        /// </summary>
        public static void BuildRelayWalk(List<Vector3> stationPos, float radius, float conn, float margin,
            out List<Vector3> walk, out List<int> walkRef)
        {
            walk = new List<Vector3>();
            walkRef = new List<int>();
            int n = stationPos.Count;
            if (n < 2) return;
            float reach = conn * margin;
            var pos = new Vector3[n];
            for (int i = 0; i < n; i++) pos[i] = stationPos[i].normalized;
            var inTree = new bool[n];
            var dist = new float[n];
            var parent = new int[n];
            for (int i = 0; i < n; i++) { dist[i] = float.MaxValue; parent[i] = -1; }
            dist[0] = 0f;
            for (int k = 0; k < n; k++)
            {
                int u = -1; float best = float.MaxValue;
                for (int i = 0; i < n; i++) if (!inTree[i] && dist[i] < best) { best = dist[i]; u = i; }
                if (u < 0) break;
                inTree[u] = true;
                for (int v = 0; v < n; v++)
                {
                    if (inTree[v]) continue;
                    float arc = ArcLen(pos[u], pos[v], radius);
                    int relays = arc <= reach ? 0 : Mathf.CeilToInt(arc / reach) - 1;
                    float w = relays * 100000f + arc; // 中继数优先，弧长做同权 tie-break
                    if (w < dist[v]) { dist[v] = w; parent[v] = u; }
                }
            }
            for (int v = 1; v < n; v++)
            {
                if (parent[v] < 0) continue;
                float arc = ArcLen(pos[parent[v]], pos[v], radius);
                if (arc <= reach) continue; // 建成即自动互联，无需中继
                int seg = Mathf.CeilToInt(arc / reach);
                for (int i = 1; i < seg; i++)
                {
                    walk.Add(Vector3.Slerp(pos[parent[v]], pos[v], (float)i / seg) * radius);
                    walkRef.Add(parent[v]);
                }
            }
        }

        /// <summary>
        /// 4.4.5 锚定中继航点（异型节点）：把「新电力节点」连进既有电网，并互联新节点。anchors 是星球上
        /// 已落地的电力节点（油井感应塔 2201 + 既有配电站 2212），预先入树（视为已在同一张既有网上）；
        /// 新节点经 Prim 接到「最近的既有节点或另一新节点」。原生按 max(双方连结距离) 判连：
        /// 树边直连阈值 = max(connU,connV)×margin；超距则补中继链，中继是配电站(2212)，步长 = relayConn×margin。
        /// stationConn 为新节点连结距离（大矿机=配电站 conn，油井=感应塔 conn）。walkRef 指向「新节点+锚点」
        /// 合并表 nodeTable 的下标（供铺地基取桥面高度）。无锚点时退化为新节点自连。
        /// </summary>
        public static void BuildRelayWalkAnchored(List<Vector3> stationPos, float stationConn, List<ExistingNode> anchors,
            float radius, float relayConn, float margin,
            out List<Vector3> walk, out List<int> walkRef, out List<Vector3> nodeTable, bool rootAnchors = true)
        {
            walk = new List<Vector3>();
            walkRef = new List<int>();
            nodeTable = new List<Vector3>();
            int ns = stationPos != null ? stationPos.Count : 0;
            int na = anchors != null ? anchors.Count : 0;
            if (ns == 0 && rootAnchors) return;
            int n = ns + na;
            if (n < 2) return;
            var pos = new Vector3[n];
            var conn = new float[n];
            for (int i = 0; i < ns; i++) { pos[i] = stationPos[i].normalized; conn[i] = stationConn; nodeTable.Add(stationPos[i]); }
            for (int i = 0; i < na; i++) { pos[ns + i] = anchors[i].pos.normalized; conn[ns + i] = anchors[i].conn; nodeTable.Add(anchors[i].pos); }
            float reach = relayConn * margin;   // 中继↔中继 / 节点↔中继 步长（中继均为配电站）
            // 4.4.9 多线程预算全部边权：ArcLen 含 acos，O(n²) 属重计算，按行 Parallel.For 并行。
            // 预算成权重矩阵后 Prim 顺序跑（dist/parent 更新无竞争），结果与串行完全一致。
            var wmat = new float[n][];
            for (int i = 0; i < n; i++) wmat[i] = new float[n];
            System.Threading.Tasks.Parallel.For(0, n, i =>
            {
                for (int v = 0; v < n; v++)
                {
                    if (i == v) { wmat[i][v] = float.MaxValue; continue; }
                    float arc = ArcLen(pos[i], pos[v], radius);
                    float direct = Mathf.Max(conn[i], conn[v]) * margin;
                    int relays = arc <= direct ? 0 : Mathf.Max(1, Mathf.CeilToInt(arc / reach) - 1);
                    wmat[i][v] = relays * 100000f + arc;
                }
            });
            var inTree = new bool[n];
            var dist = new float[n];
            var parent = new int[n];
            for (int i = 0; i < n; i++) { dist[i] = float.MaxValue; parent[i] = -1; }
            // 锚点预先入树：既有节点已原生互联，不必再为它们彼此补中继。
            // 4.4.9 rootAnchors=false（全局电网）：锚点（如油井感应塔）彼此其实孤立，不能假设已互联，
            // 全部节点一起进 Prim 生成树，感应塔之间也补中继连成一张网。
            if (rootAnchors)
            {
                for (int i = ns; i < n; i++) { inTree[i] = true; dist[i] = 0f; }
                if (na == 0) dist[0] = 0f; // 无锚点：以首个新节点为根
                else
                {
                    // 4.4.6 关键修正：锚点已 inTree，Prim 循环不会再处理它们，若不先松弛「锚点→新节点」
                    // 的边，新节点 dist 永远是 MaxValue、只会彼此相连而从不接到锚点 → 新电网与既有电网
                    // 各自孤岛。这里先用每个锚点松弛所有新节点，让新节点能直接挂到最近的既有节点上。
                    for (int a = ns; a < n; a++)
                        for (int v = 0; v < ns; v++)
                            if (wmat[a][v] < dist[v]) { dist[v] = wmat[a][v]; parent[v] = a; }
                }
            }
            else
            {
                dist[0] = 0f; // 全部节点（含锚点）一起生成树，以首节点为根
            }
            for (int k = 0; k < n; k++)
            {
                int u = -1; float best = float.MaxValue;
                for (int i = 0; i < n; i++) if (!inTree[i] && dist[i] < best) { best = dist[i]; u = i; }
                if (u < 0) break;
                inTree[u] = true;
                for (int v = 0; v < n; v++)
                    if (!inTree[v] && wmat[u][v] < dist[v]) { dist[v] = wmat[u][v]; parent[v] = u; }
            }
            // 展开树边补中继：rootAnchors=true 只展开新节点（锚点已互联）；false 展开全部节点（含锚点彼此）。
            int expandN = rootAnchors ? ns : n;
            for (int v = 0; v < expandN; v++)
            {
                if (parent[v] < 0) continue;
                float arc = ArcLen(pos[parent[v]], pos[v], radius);
                float direct = Mathf.Max(conn[parent[v]], conn[v]) * margin;
                if (arc <= direct) continue;
                int seg = Mathf.Max(2, Mathf.CeilToInt(arc / reach));
                for (int i = 1; i < seg; i++)
                {
                    walk.Add(Vector3.Slerp(pos[parent[v]], pos[v], (float)i / seg) * radius);
                    walkRef.Add(parent[v]);
                }
            }
        }
    }
}