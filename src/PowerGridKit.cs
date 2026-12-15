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
    }
}