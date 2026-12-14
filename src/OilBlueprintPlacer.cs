using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 油井自动摆放：把内嵌蓝图「14k双出口抽油 小塔」逐口油井盖章。
    /// 锚点=蓝图里的原油萃取器(2307)，把它对准每口油井，其余建筑（分拣器/双高速带/PLS/储液罐）
    /// 按蓝图局部偏移做球面经纬变换铺开。不旋转（保留蓝图 yaw）、无视回归线（不做纬度吸附）。
    /// 只摆水面上的油井（水面下的忽略）。摆完后用覆盖共享配电（4.4.2 起与大矿机共用 PowerGridKit）：
    /// 一座卫星配电站罩多口井、已被既有配电站（含大矿机摆下的）覆盖的井跳过，再按中继数加权最小生成树
    /// 补中继配电站把全星球油井电网合成一张（原生自动连结机制，与矿机网就近自动合并）。
    /// 复用大矿机工程的扣料/整平/虚影范式；联机不同步问题按用户要求不处理。
    /// </summary>
    internal sealed class OilPlacementJob
    {
        private const float GridH = 1.3333333f;     // 局部 z 每单位对应米（原生 BuildPreview）
        private const float PlaceLift = 0.2f;        // 原生 lpos 抬升
        private const int Segment = 200;             // 经纬网格段数（area.areaSegments）
        private const float MinSpacing = 11f;        // 相邻印章最小间距（防重叠，约蓝图对角线）
        private const int FlattenBrush = 5;          // 整平刷半径（reformSize 为 int）
        private const float FlattenRadiusFactor = 1.6f;
        private const float StationSpacing = 4f;     // 配电站之间最小间距（防互叠）
        private const float StampClearance = 10f;    // 共享中点站须离印章中心 ≥10m（印章 8×10 格半对角≈8.5m，防压带/PLS/储液罐）
        private const float GridMargin = 0.88f;      // 电网中继步长安全系数（4.4.2 与大矿机统一，原 0.85）

        private enum Phase { Stamps, Substations, Relay, Finished }

        private readonly PlanetData _planet;
        private readonly Player _player;
        private readonly PlanetFactory _factory;
        private readonly float _realRadius;
        private readonly float _seaLevel;            // 海平面半径（水面下油井忽略）

        // 印章模板（蓝图建筑，相对锚点的偏移）
        private struct StampB
        {
            public int itemId; public short modelIndex;
            public Vector3 relOff; public float yaw; public float tilt;
            public int recipeId; public int filterId; public int[] parameters;
            public int outIdx, inIdx;
            public int outFromSlot, outToSlot, inFromSlot, inToSlot;
            public int outOff, inOff;
            public bool isExtractor;
        }
        private readonly StampB[] _stamp;
        private readonly Vector3 _anchorOff;

        private readonly List<int> _wellIds = new List<int>();
        private readonly List<Vector3> _wellPos = new List<Vector3>();
        private int _cursor;
        private readonly List<Vector3> _placedPos = new List<Vector3>();
        private Vector3[] _flattenPoints; private int[] _flattenIndices;

        // 电网配套
        private readonly ItemProto _stationItem;     // 卫星配电站（null=未解锁/无电力节点 → 跳过供电）
        private readonly PrefabDesc _stationDesc;
        private readonly List<Vector3> _stationPos = new List<Vector3>();   // 已落地配电站（球面）
        private List<Vector3> _gridWalk;             // MST 中继航点
        private List<int> _gridWalkRef;              // 航点所属树边起点配电站下标（桥面高度基准）
        private int _stationCursor, _gridCursor;
        private Phase _phase = Phase.Stamps;
        // 4.4.2 覆盖共享（与大矿机共用 PowerGridKit）：一座配电站罩多口井，已被既有配电站覆盖的井跳过。
        private bool[] _wellCovered;
        private float _stationCoverR;
        private bool _coverInit;

        public int Placed { get; private set; }
        public int SubstationsPlaced { get; private set; }
        public int RelayPlaced { get; private set; }
        public int SkippedCovered { get; private set; }   // 4.4.2 已被既有配电站覆盖而省下的井数
        public int SkippedUnderwater { get; private set; }
        public int WellTotal => _wellIds.Count;
        public bool Done => _phase == Phase.Finished;
        public string Status { get; private set; } = "";

        public OilPlacementJob(PlanetData planet, Player player, PlanetFactory factory, BlueprintData bp)
        {
            _planet = planet; _player = player; _factory = factory;
            _realRadius = planet.realRadius;
            _seaLevel = Mathf.Max(planet.waterHeight, planet.realRadius) + 0.05f;

            // 找锚点：原油萃取器 2307
            int anchor = -1;
            for (int i = 0; i < bp.buildings.Length; i++)
                if (bp.buildings[i].itemId == 2307) { anchor = i; break; }
            if (anchor < 0) throw new InvalidOperationException("蓝图里没有原油萃取器(2307)");
            var ab = bp.buildings[anchor];
            _anchorOff = new Vector3(ab.localOffset_x, ab.localOffset_y, ab.localOffset_z);

            _stamp = new StampB[bp.buildings.Length];
            for (int i = 0; i < bp.buildings.Length; i++)
            {
                var b = bp.buildings[i];
                _stamp[i] = new StampB
                {
                    itemId = b.itemId,
                    modelIndex = b.modelIndex,
                    relOff = new Vector3(b.localOffset_x, b.localOffset_y, b.localOffset_z) - _anchorOff,
                    yaw = b.yaw,
                    tilt = b.tilt,
                    recipeId = b.recipeId,
                    filterId = b.filterId,
                    parameters = b.parameters,
                    outIdx = b.tempOutputObjIdx, inIdx = b.tempInputObjIdx,
                    outFromSlot = b.outputFromSlot, outToSlot = b.outputToSlot,
                    inFromSlot = b.inputFromSlot, inToSlot = b.inputToSlot,
                    outOff = b.outputOffset, inOff = b.inputOffset,
                    isExtractor = (i == anchor)
                };
            }

            // 卫星配电站（覆盖半径最大的纯电力节点，同大矿机 FindStation）
            _stationItem = GiantMinerPlacerFeature.FindStation();
            _stationDesc = _stationItem != null ? _stationItem.prefabDesc : null;

            // 枚举油井（type==Oil）：水面下忽略、已被萃取器覆盖的跳过
            var vp = factory.veinPool;
            for (int i = 1; i < factory.veinCursor; i++)
            {
                var v = vp[i];
                if (v.id != i || v.type != EVeinType.Oil || v.amount <= 0) continue;
                if (v.pos.magnitude < _seaLevel) { SkippedUnderwater++; continue; } // 水面下油井不摆
                if (IsWellCovered(v.pos)) continue;
                _wellIds.Add(i); _wellPos.Add(v.pos);
            }
            Status = $"油井 {_wellIds.Count} 口待摆" + (SkippedUnderwater > 0 ? $"（水下跳过 {SkippedUnderwater}）" : "");
        }

        // 该油井附近是否已有萃取器（实体或虚影）
        private bool IsWellCovered(Vector3 pos)
        {
            var ep = _factory.entityPool;
            for (int i = 1; i < _factory.entityCursor; i++)
            {
                ref var e = ref ep[i];
                if (e.id != i || e.protoId != 2307) continue;
                if ((e.pos - pos).sqrMagnitude < 16f) return true;
            }
            var pp = _factory.prebuildPool;
            for (int i = 1; i < _factory.prebuildCursor; i++)
            {
                ref var p = ref pp[i];
                if (p.id != i || p.protoId != 2307) continue;
                if ((p.pos - pos).sqrMagnitude < 16f) return true;
            }
            return false;
        }

        /// <summary>分帧推进：盖章 → 配套配电站 → 电网中继。返回是否还有剩余。</summary>
        public bool Advance(float budgetMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();

            if (_phase == Phase.Stamps)
            {
                while (_cursor < _wellIds.Count && sw.Elapsed.TotalMilliseconds < budgetMs)
                {
                    int vid = _wellIds[_cursor];
                    Vector3 wpos = _wellPos[_cursor];
                    _cursor++;
                    var vp = _factory.veinPool;
                    if (vid >= vp.Length || vp[vid].id != vid || vp[vid].type != EVeinType.Oil) continue;
                    if (TooCloseToPlaced(wpos)) continue;
                    try { PlaceStamp(vid, wpos); }
                    catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井摆放] 井#" + vid + " 异常: " + ex.Message); }
                }
                if (_cursor >= _wellIds.Count)
                {
                    if (_stationItem != null && _placedPos.Count > 0) { _phase = Phase.Substations; _stationCursor = 0; }
                    else _phase = Phase.Finished;
                }
            }

            if (_phase == Phase.Substations)
            {
                if (!_coverInit)
                {
                    _coverInit = true;
                    _stationCoverR = _stationDesc != null && _stationDesc.powerCoverRadius > 0f ? _stationDesc.powerCoverRadius : 26.5f;
                    _wellCovered = new bool[_placedPos.Count];
                    // 跨功能共享：已被既有配电站（含大矿机摆下的）覆盖的井直接跳过，不再各摆一座。
                    PowerGridKit.InitCoveredByExisting(_placedPos, _wellCovered, PowerGridKit.CollectExistingStations(_factory), _stationCoverR);
                }
                while (_stationCursor < _placedPos.Count && sw.Elapsed.TotalMilliseconds < budgetMs)
                {
                    int idx = _stationCursor;
                    Vector3 wpos = _placedPos[idx];
                    _stationCursor++;
                    if (_wellCovered[idx]) { SkippedCovered++; continue; }
                    try
                    {
                        // 先试「两口井中点」共享站（一座罩多井，须避开印章），不成再退井后扇形探。
                        if (PlaceSharedMidpoint(idx) || PlaceSubstationNear(wpos))
                        {
                            SubstationsPlaced++;
                            // 落定一座后把覆盖半径内的井全部标记已覆盖（一座罩多口井）。
                            PowerGridKit.MarkCovered(_placedPos, _wellCovered, _stationPos[_stationPos.Count - 1], _stationCoverR);
                        }
                    }
                    catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井配电] 异常: " + ex.Message); }
                }
                if (_stationCursor >= _placedPos.Count)
                {
                    DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[油井配电] 覆盖共享：井 {_placedPos.Count} 口 → 配电站 {SubstationsPlaced} 座（跳过已覆盖 {SkippedCovered} 口），覆盖半径 {_stationCoverR:F1}m");
                    BuildGridWaypoints();
                    _phase = Phase.Relay; _gridCursor = 0;
                }
            }

            if (_phase == Phase.Relay)
            {
                while (_gridCursor < _gridWalk.Count && sw.Elapsed.TotalMilliseconds < budgetMs)
                {
                    Vector3 wp = _gridWalk[_gridCursor];
                    float targetR = _stationPos[_gridWalkRef[_gridCursor]].magnitude;
                    _gridCursor++;
                    try { if (PlaceSubstationAt(wp, targetR)) RelayPlaced++; }
                    catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井电网中继] 异常: " + ex.Message); }
                }
                if (_gridCursor >= _gridWalk.Count) _phase = Phase.Finished;
            }

            Status = _phase == Phase.Finished
                ? $"完成：{Placed} 口井 + {SubstationsPlaced} 配电站 + {RelayPlaced} 中继"
                : _phase == Phase.Stamps ? $"摆放中 {Placed}/{_wellIds.Count}"
                : _phase == Phase.Substations ? $"配套配电站 {SubstationsPlaced}/{_placedPos.Count}"
                : $"电网中继 {RelayPlaced}/{_gridWalk.Count}";
            return _phase != Phase.Finished;
        }

        private bool TooCloseToPlaced(Vector3 pos)
        {
            for (int i = 0; i < _placedPos.Count; i++)
                if ((_placedPos[i] - pos).sqrMagnitude < MinSpacing * MinSpacing) return true;
            return false;
        }

        private void PlaceStamp(int veinId, Vector3 wpos)
        {
            Vector3 up = wpos.normalized;
            float lngW = BlueprintUtils.GetLongitudeRad(up);
            float latW = BlueprintUtils.GetLatitudeRad(up);
            float refRadius = wpos.magnitude;
            float lngPerGrid = BlueprintUtils.GetLongitudeRadPerGrid(latW, Segment);
            float latPerGrid = BlueprintUtils.GetLatitudeRadPerGrid(Segment);

            // 整平印章足迹（best-effort：沙土够才整，不够也照摆）
            TryFlatten(wpos, refRadius);

            // 逐建筑算世界位姿
            int n = _stamp.Length;
            var lpos = new Vector3[n];
            var lrot = new Quaternion[n];
            for (int i = 0; i < n; i++)
            {
                var s = _stamp[i];
                float lng = lngW + s.relOff.x * lngPerGrid;
                float lat = latW + s.relOff.y * latPerGrid;
                Vector3 dir = BlueprintUtils.GetDir(lng, lat);
                lpos[i] = dir * (refRadius + s.relOff.z * GridH + PlaceLift);
                lrot[i] = Maths.SphericalRotation(dir, s.yaw);
            }

            // 扣料 + 建虚影
            var objIds = new int[n];
            for (int i = 0; i < n; i++)
            {
                var s = _stamp[i];
                bool haveItem = TakeItem(s.itemId);

                var pre = default(PrebuildData);
                pre.protoId = (short)s.itemId;
                pre.modelIndex = s.modelIndex;
                pre.pos = lpos[i]; pre.pos2 = lpos[i];
                pre.rot = lrot[i]; pre.rot2 = lrot[i];
                pre.tilt = s.tilt;
                pre.pickOffset = (short)s.inOff; pre.insertOffset = (short)s.outOff;
                pre.recipeId = s.recipeId;
                pre.filterId = s.isExtractor ? 1007 : s.filterId;
                pre.itemRequired = haveItem ? 0 : 1;

                if (s.isExtractor)
                {
                    // 萃取器绑定油井：parameters[0]=veinId（原生油井参数格式）
                    int plen = Math.Max(s.parameters != null ? s.parameters.Length : 0, 1);
                    pre.InitParametersArray(plen);
                    pre.parameters[0] = veinId;
                }
                else if (s.parameters != null && s.parameters.Length > 0)
                {
                    pre.InitParametersArray(s.parameters.Length);
                    Array.Copy(s.parameters, pre.parameters, s.parameters.Length);
                }

                int pid = _factory.AddPrebuildDataWithComponents(pre);
                if (pid == 0)
                {
                    if (haveItem) _player.TryAddItemToPackage(s.itemId, 1, 0, true, 0, false);
                    objIds[i] = 0;
                    continue;
                }
                objIds[i] = -pid; // 原生 objId 约定：负 prebuildId
            }

            // 连接（带/分拣器/PLS 之间的物流链路）
            for (int i = 0; i < n; i++)
            {
                if (objIds[i] == 0) continue;
                var s = _stamp[i];
                if (s.outIdx >= 0 && s.outIdx < n && objIds[s.outIdx] != 0)
                    _factory.WriteObjectConn(objIds[i], s.outFromSlot, true, objIds[s.outIdx], s.outToSlot);
                if (s.inIdx >= 0 && s.inIdx < n && objIds[s.inIdx] != 0)
                    _factory.WriteObjectConn(objIds[i], s.inToSlot, false, objIds[s.inIdx], s.inFromSlot);
            }

            Placed++;
            _placedPos.Add(wpos);
        }

        // ===== 电网配套 =====

        /// <summary>井位切平面上偏移 (dx,dy) 米处的球面点（半径=井位半径）。</summary>
        private Vector3 TangentPos(Vector3 well, float dx, float dy)
        {
            Vector3 up = well.normalized;
            float lngW = BlueprintUtils.GetLongitudeRad(up);
            float latW = BlueprintUtils.GetLatitudeRad(up);
            float cosLat = Mathf.Max(Mathf.Cos(latW), 0.1f);
            float lng = lngW + dx / (_realRadius * cosLat);
            float lat = latW + dy / _realRadius;
            return BlueprintUtils.GetDir(lng, lat) * well.magnitude;
        }

        /// <summary>
        /// 覆盖共享：在本井与另一口未覆盖井的中点试摆一座共享站（一座罩多井）。
        /// 中点须露出水面、不压印章（离所有印章中心 ≥StampClearance）、不与既有站互叠；
        /// 取覆盖未覆盖井最多者（至少 2 口才值得共享）。无合适中点返回 false（退回井后扇形探）。
        /// </summary>
        private bool PlaceSharedMidpoint(int idx)
        {
            Vector3 a = _placedPos[idx];
            int bestScore = 1;                 // 须 ≥2（本井 + 至少一口邻井）才算共享
            Vector3 best = Vector3.zero; bool found = false;
            for (int j = 0; j < _placedPos.Count; j++)
            {
                if (j == idx || _wellCovered[j]) continue;
                Vector3 b = _placedPos[j];
                if ((a - b).magnitude > 2f * _stationCoverR) continue;   // 中点罩不住两口
                Vector3 mid = (a + b).normalized * a.magnitude;
                if (mid.magnitude < _seaLevel) continue;                 // 水下不摆
                if (TooCloseToStation(mid)) continue;                    // 防互叠
                if (TooCloseToStamp(mid)) continue;                      // 防压印章
                int score = PowerGridKit.CountUncoveredNear(_placedPos, _wellCovered, mid, _stationCoverR);
                if (score > bestScore) { bestScore = score; best = mid; found = true; }
            }
            return found && PlaceSubstationAt(best, a.magnitude);
        }

        private bool TooCloseToStamp(Vector3 pos)
        {
            for (int i = 0; i < _placedPos.Count; i++)
                if ((_placedPos[i] - pos).sqrMagnitude < StampClearance * StampClearance) return true;
            return false;
        }

        /// <summary>
        /// 为每口井在印章背后（-y 半球，避开 +y 的带/PLS 与 +x 的储液罐）扇形探测一座配电站：
        /// 16 方位 × 7/10/13m，取第一个露出水面且不与已有配电站互叠的位置。覆盖半径远大于偏移，必供电。
        /// </summary>
        private bool PlaceSubstationNear(Vector3 well)
        {
            float[] angles = { -90f, -60f, -120f, -45f, -135f, -30f, -150f, -15f, -165f, 0f, 180f, 15f, 165f, 30f, 150f, 45f };
            float[] dists = { 7f, 10f, 13f };
            foreach (float d in dists)
            {
                foreach (float adeg in angles)
                {
                    float a = adeg * Mathf.Deg2Rad;
                    Vector3 cand = TangentPos(well, d * Mathf.Cos(a), d * Mathf.Sin(a));
                    if (cand.magnitude < _seaLevel) continue;                 // 水下不摆
                    if (TooCloseToStation(cand)) continue;                    // 防互叠
                    if (PlaceSubstationAt(cand, well.magnitude)) return true;
                }
            }
            return false;
        }

        private bool TooCloseToStation(Vector3 pos)
        {
            for (int i = 0; i < _stationPos.Count; i++)
                if ((_stationPos[i] - pos).sqrMagnitude < StationSpacing * StationSpacing) return true;
            return false;
        }

        /// <summary>在给定球面点落地一座卫星配电站（整平到 targetRadius → 扣料 → 虚影）。露出水面才摆。</summary>
        private bool PlaceSubstationAt(Vector3 pos, float targetRadius)
        {
            if (_stationItem == null) return false;
            if (TooCloseToStation(pos)) return false;
            TryFlatten(pos, targetRadius);
            Vector3 up = pos.normalized;
            Vector3 p = up * targetRadius;
            if (p.magnitude < _seaLevel) return false;                        // 整平后仍在水下（缺沙土）→ 跳过
            Quaternion rot = Maths.SphericalRotation(up, 0f);
            bool haveItem = TakeItem(_stationItem.ID);
            var pre = default(PrebuildData);
            pre.protoId = (short)_stationItem.ID;
            pre.modelIndex = (short)_stationDesc.modelIndex;
            pre.pos = p; pre.pos2 = p;
            pre.rot = rot; pre.rot2 = rot;
            pre.itemRequired = haveItem ? 0 : 1;
            int pid = _factory.AddPrebuildDataWithComponents(pre);
            if (pid == 0)
            {
                if (haveItem) _player.TryAddItemToPackage(_stationItem.ID, 1, 0, true, 0, false);
                return false;
            }
            _stationPos.Add(p);
            return true;
        }

        /// <summary>
        /// 配电站坐标建最小生成树（球面弧长，Prim O(n²)），超连结距离的树边等弧长展开成中继航点。
        /// 原生机制：电力节点建成瞬间自动连结「连结距离」内的其他节点 → 间距控到连结距离内即全星球成一张网。
        /// </summary>
        private void BuildGridWaypoints()
        {
            float conn = _stationDesc != null && _stationDesc.powerConnectDistance > 0f ? _stationDesc.powerConnectDistance : 60f;
            // 4.4.2：与大矿机共用 PowerGridKit 的中继数加权 MST（原纯弧长 MST 会多摆中继）。
            PowerGridKit.BuildRelayWalk(_stationPos, _realRadius, conn, GridMargin, out _gridWalk, out _gridWalkRef);
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[油井电网] 配电站 {_stationPos.Count} 座，连结距离 {conn:F0}m（步长 {conn * GridMargin:F0}m）→ 中继航点 {_gridWalk.Count} 个");
        }

        private bool TakeItem(int itemId)
        {
            try
            {
                if (_player.inhandItemId == itemId && _player.inhandItemCount > 0 && _player.UseHandItems(1, out _) > 0)
                    return true;
            }
            catch (Exception) { }
            if (_player.package != null)
            {
                int id = itemId; int cnt = 1;
                _player.package.TakeTailItems(ref id, ref cnt, out _, false);
                return id != 0;
            }
            return false;
        }

        private void TryFlatten(Vector3 wp, float targetRadius)
        {
            try
            {
                if (_flattenPoints == null) { _flattenPoints = new Vector3[256]; _flattenIndices = new int[256]; }
                var platform = _factory.platformSystem;
                platform.EnsureReformData();
                int cnt = _planet.aux.ReformSnap(wp, 1, FlattenBrush, 0, 0, _flattenPoints, _flattenIndices, platform, out Vector3 center);
                if (cnt <= 0) return;
                center = center.normalized * targetRadius;
                float radius = FlattenRadiusFactor * FlattenBrush;
                int costSand = 0, getSand = 0;
                _factory.ComputeFlattenTerrainReform(_flattenPoints, center, radius, cnt, ref costSand, ref getSand, 3f, 1f);
                int needSand = costSand - getSand;
                if (needSand > 0 && _player.sandCount < needSand) return;
                _factory.FlattenTerrainReform(center, radius, FlattenBrush, false, false, 3f);
                if (needSand > 0) _player.SetSandCount(_player.sandCount - needSand, ESandSource.Reform);
            }
            catch (Exception) { }
        }
    }

    /// <summary>油井自动摆放门面（挂进自动大矿机筛选窗口的「油井」入口）。</summary>
    internal static class OilBlueprintPlacerFeature
    {
        private static OilPlacementJob _job;
        private static ConfigEntry<bool> _enable;
        private static BlueprintData _bp;

        // 最近一次摆放结果（job 完成后保留，供测试/状态查询）
        public static int LastPlaced { get; private set; }
        public static int LastSubstations { get; private set; }
        public static int LastRelay { get; private set; }
        public static int LastSkippedUnderwater { get; private set; }
        public static int LastWellTotal { get; private set; }
        public static int LastSkippedCovered { get; private set; }   // 4.4.2 覆盖共享省下的井数

        public static bool IsRunning => _job != null && !_job.Done;
        public static string StatusText => _job != null ? _job.Status : "";
        public static int PlacedCount => _job != null ? _job.Placed : LastPlaced;

        private static void Capture(OilPlacementJob j)
        {
            LastPlaced = j.Placed;
            LastSubstations = j.SubstationsPlaced;
            LastRelay = j.RelayPlaced;
            LastSkippedUnderwater = j.SkippedUnderwater;
            LastWellTotal = j.WellTotal;
            LastSkippedCovered = j.SkippedCovered;
        }

        public static void Init(ConfigFile cfg)
        {
            _enable = cfg.Bind("油井摆放", "启用", true, "自动大矿机筛选窗口里显示「油井」入口");
        }

        public static bool Enabled => _enable == null || _enable.Value;

        private static BlueprintData LoadBp()
        {
            if (_bp != null) return _bp;
            var bd = new BlueprintData();
            var err = bd.FromBase64String(OilBlueprintData.OilBp);
            if (bd.buildings == null || bd.buildings.Length == 0)
                throw new InvalidOperationException("蓝图解析为空: " + err);
            _bp = bd;
            return _bp;
        }

        /// <summary>在玩家当前星球启动油井摆放。返回是否成功启动。</summary>
        public static bool Start()
        {
            var player = GameMain.mainPlayer;
            if (player == null) return false;
            var planet = GameMain.localPlanet;
            if (planet == null || planet.factory == null) return false;
            BlueprintData bp;
            try { bp = LoadBp(); }
            catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井摆放] 蓝图解析失败: " + ex.Message); return false; }
            _job = new OilPlacementJob(planet, player, planet.factory, bp);
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井摆放] 启动 " + _job.Status);
            return true;
        }

        public static void Cancel() { _job = null; }

        /// <summary>主线程 LateTick 分帧推进。</summary>
        public static void LateTick()
        {
            if (_job == null) return;
            if (GameMain.localPlanet == null || GameMain.mainPlayer == null) { _job = null; return; }
            try { if (!_job.Advance(12f)) { Capture(_job); _job = null; } }
            catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井摆放] 异常: " + ex); _job = null; }
        }
    }
}