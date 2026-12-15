using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 油井自动摆放：把内嵌蓝图「14k双出口抽油 小塔」逐口油井盖章。
    /// 锚点=蓝图里的原油萃取器(2307)，把它对准每口油井，其余建筑（分拣器/双高速带/PLS/电力感应塔）
    /// 按蓝图局部偏移做球面经纬变换铺开。不旋转（保留蓝图 yaw）、无视回归线（不做纬度吸附）。
    /// 只摆水面上的油井（水面下的忽略）。
    /// 4.4.3 起：蓝图自带电力感应塔(2201)就地供电，不再每口井旁另摆卫星配电站。
    /// 电网以各印章的感应塔为节点，按「中继数加权 MST」仅在塔与塔之间补卫星配电站(2212)中继，
    /// 把全星球油井电网合成一张（原生 max(双方连结距离) 自动连结，与矿机网就近自动合并）。
    /// PLS(2103) 只作物流收集、不为它单独配电（用户要求忽略）：它虽是耗电设备，但由蓝图感应塔
    /// 原生覆盖供电，本功能不给它另摆配电站/中继，也不把它当电网节点。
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
        private const float StationSpacing = 4f;     // 中继配电站之间最小间距（防互叠）
        private const float GridMargin = 0.98f;      // 电网中继步长安全系数（4.4.7 放宽迭代最优：0.88→0.98，74→70 座配电站；
                                                     // 实测 0.98/0.99/1.00 同为 70 座且 1 网，1.01 断链成 2 网；取 0.98 留 ~1.2m 弦长余量抗摆放偏移）

        private enum Phase { Stamps, Relay, Finished }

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

        // 电网配套（4.4.3：节点=蓝图自带感应塔，中继=卫星配电站）
        private readonly ItemProto _stationItem;     // 卫星配电站 2212（仅作中继；null=未解锁 → 跳过中继）
        private readonly PrefabDesc _stationDesc;
        private readonly List<Vector3> _stationPos = new List<Vector3>();   // 已落地中继配电站（球面）
        private readonly List<int> _powerPrebuildIds = new List<int>();     // 4.4.6 本工程电力节点虚影id（感应塔+中继），收尾自动建成连网
        private int _teslaIdx = -1;                  // 印章里电力感应塔(2201)的下标
        private readonly ItemProto _teslaItem;       // 电力感应塔 2201（蓝图自带，电网节点）
        private readonly PrefabDesc _teslaDesc;
        private readonly List<Vector3> _teslaPos = new List<Vector3>();     // 各印章感应塔世界位（电网节点）
        private int _plsIdx = -1;                    // 印章里行星内物流运输站(2103)的下标
        private readonly List<Vector3> _plsPos = new List<Vector3>();       // 各印章 PLS 世界位（需被电网覆盖）
        private List<Vector3> _gridWalk;             // MST 中继航点
        private List<int> _gridWalkRef;              // 航点所属树边起点感应塔下标（桥面高度基准）
        private int _gridCursor;
        private Phase _phase = Phase.Stamps;
        // 4.4.9 全局后置电网：true=只盖油井印章即收尾，电网（含感应塔连网）交给 GlobalPowerGrid 统一算。
        public bool DeferGrid;

        public int Placed { get; private set; }
        public int SubstationsPlaced { get; private set; }   // 4.4.3 恒 0（不再每井另摆配电站）
        public int RelayPlaced { get; private set; }
        public int SkippedCovered { get; private set; }   // 4.4.3 恒 0（保留接口兼容）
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

            // 中继用卫星配电站（覆盖半径最大的纯电力节点，同大矿机 FindStation）
            _stationItem = GiantMinerPlacerFeature.FindStation();
            _stationDesc = _stationItem != null ? _stationItem.prefabDesc : null;

            // 蓝图自带电力感应塔(2201)：找它在印章里的下标，作为电网节点（不再每井另摆配电站）
            for (int i = 0; i < _stamp.Length; i++)
                if (_stamp[i].itemId == 2201) { _teslaIdx = i; break; }
            _teslaItem = LDB.items != null ? LDB.items.Select(2201) : null;
            _teslaDesc = _teslaItem != null ? _teslaItem.prefabDesc : null;

            // PLS(2103)：只作物流、不单独配电，但它是耗电设备，须落在某电力节点覆盖圈内（见 EnsurePlsCoverage）
            for (int i = 0; i < _stamp.Length; i++)
                if (_stamp[i].itemId == 2103) { _plsIdx = i; break; }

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
                    // 4.4.9 DeferGrid：印章盖完即收尾，电网（感应塔连网+最少配电站）交给全局后置 GlobalPowerGrid。
                    if (DeferGrid) { AutoBuildPower(); _phase = Phase.Finished; }
                    // 4.4.3：感应塔已是电网节点，直接进中继阶段（不再每井摆配电站）。
                    else if (_stationItem != null && _teslaPos.Count > 1) { BuildGridWaypoints(); _phase = Phase.Relay; _gridCursor = 0; }
                    else { if (_stationItem != null) EnsurePlsCoverage(); AutoBuildPower(); _phase = Phase.Finished; }
                }
            }

            if (_phase == Phase.Relay)
            {
                while (_gridCursor < _gridWalk.Count && sw.Elapsed.TotalMilliseconds < budgetMs)
                {
                    int idx = _gridCursor;
                    _gridCursor++;
                    try { if (PlaceRelayProbe(idx)) RelayPlaced++; }
                    catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井电网中继] 异常: " + ex.Message); }
                }
                if (_gridCursor >= _gridWalk.Count) { EnsurePlsCoverage(); AutoBuildPower(); _phase = Phase.Finished; }
            }

            Status = _phase == Phase.Finished
                ? $"完成：{Placed} 口井（自带感应塔）+ {RelayPlaced} 中继配电站"
                : _phase == Phase.Stamps ? $"摆放中 {Placed}/{_wellIds.Count}"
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
            // 4.4.3：记录本印章感应塔世界位作为电网节点（仅当感应塔虚影成功落地）。
            if (_teslaIdx >= 0 && _teslaIdx < n && objIds[_teslaIdx] != 0)
            {
                _teslaPos.Add(lpos[_teslaIdx]);
                if (objIds[_teslaIdx] < 0) _powerPrebuildIds.Add(-objIds[_teslaIdx]);
            }
            // 记录 PLS 世界位（须被电网覆盖；感应塔覆盖半径小，PLS 偏远，靠中继配电站覆盖）
            if (_plsIdx >= 0 && _plsIdx < n && objIds[_plsIdx] != 0)
                _plsPos.Add(lpos[_plsIdx]);
        }

        // ===== 电网配套 =====

        private bool TooCloseToStation(Vector3 pos)
        {
            for (int i = 0; i < _stationPos.Count; i++)
                if ((_stationPos[i] - pos).sqrMagnitude < StationSpacing * StationSpacing) return true;
            return false;
        }

        // ===== 4.4.8 防穿模：中继配电站 vs 已有建筑(实体+虚影) 世界 OBB 相交检测 =====
        // 印章建筑摆下时是虚影，碰撞体未注册进 nearColliderLogic，原生 CheckBuildConditions 拦不住
        // 「中继压印章/PLS」。必须自己用 buildCollider 世界 OBB 逐一查（同大矿机 TryPlaceStation 的精确防穿模）。
        private List<GmpBox> _obstacleBoxes;   // 障碍碰撞盒快照（首次用时构建，摆一座中继追加一座）

        private void AppendProtoBoxes(List<GmpBox> list, int protoId, Vector3 pos, Quaternion rot)
        {
            var item = LDB.items != null ? LDB.items.Select(protoId) : null;
            if (item == null) return;
            var desc = item.prefabDesc;
            if (desc == null || desc.buildColliders == null) return;
            Pose pose = new Pose(pos, rot);
            for (int c = 0; c < desc.buildColliders.Length; c++)
                list.Add(GmpBox.FromColliderData(desc.buildColliders[c]).BindToPose(pose));
        }

        private void AppendStationBoxes(List<GmpBox> list, Vector3 pos)
        {
            if (_stationDesc == null || _stationDesc.buildColliders == null) return;
            Pose pose = new Pose(pos, Maths.SphericalRotation(pos.normalized, 0f));
            for (int c = 0; c < _stationDesc.buildColliders.Length; c++)
                list.Add(GmpBox.FromColliderData(_stationDesc.buildColliders[c]).BindToPose(pose));
        }

        private void BuildObstacleBoxes()
        {
            _obstacleBoxes = new List<GmpBox>();
            for (int e = 1; e < _factory.entityCursor && e < _factory.entityPool.Length; e++)
            {
                var ed = _factory.entityPool[e];
                if (ed.id != e || ed.protoId <= 0) continue;
                AppendProtoBoxes(_obstacleBoxes, ed.protoId, ed.pos, ed.rot);
            }
            for (int pb = 1; pb < _factory.prebuildCursor && pb < _factory.prebuildPool.Length; pb++)
            {
                var pd = _factory.prebuildPool[pb];
                if (pd.id != pb || pd.isDestroyed || pd.protoId <= 0) continue;
                AppendProtoBoxes(_obstacleBoxes, pd.protoId, pd.pos, pd.rot);
            }
            for (int i = 0; i < _stationPos.Count; i++) AppendStationBoxes(_obstacleBoxes, _stationPos[i]);
        }

        /// <summary>候选中继位是否与任何已有建筑/已摆中继穿模。</summary>
        private bool StationCollides(Vector3 pos)
        {
            if (_stationDesc == null || _stationDesc.buildColliders == null) return false;
            if (_obstacleBoxes == null) BuildObstacleBoxes();
            Pose pose = new Pose(pos, Maths.SphericalRotation(pos.normalized, 0f));
            for (int c = 0; c < _stationDesc.buildColliders.Length; c++)
            {
                var wb = GmpBox.FromColliderData(_stationDesc.buildColliders[c]).BindToPose(pose);
                for (int i = 0; i < _obstacleBoxes.Count; i++)
                    if (GmpGeometry.ObbObb(wb, _obstacleBoxes[i])) return true;
            }
            return false;
        }

        /// <summary>4.4.8：中继航点落地；若穿模被拒，沿垂直航向两侧由近及远探（垂向位移对邻距影响小，
        /// 保住 MST 连通），最多外探 10m。航点本身不穿模则原位落地。</summary>
        private bool PlaceRelayProbe(int idx)
        {
            Vector3 wp = _gridWalk[idx];
            float targetR = _teslaPos[_gridWalkRef[idx]].magnitude;
            if (PlaceSubstationAt(wp, targetR)) return true;
            Vector3 up = wp.normalized;
            Vector3 fwd = Vector3.zero;
            if (idx + 1 < _gridWalk.Count && _gridWalkRef[idx + 1] == _gridWalkRef[idx]) fwd = _gridWalk[idx + 1] - wp;
            else if (idx > 0 && _gridWalkRef[idx - 1] == _gridWalkRef[idx]) fwd = wp - _gridWalk[idx - 1];
            fwd -= up * Vector3.Dot(fwd, up);
            Vector3 side = fwd.sqrMagnitude > 0.01f
                ? Vector3.Cross(up, fwd.normalized).normalized
                : Vector3.Cross(up, Vector3.up).normalized;
            if (side.sqrMagnitude < 0.01f) side = Vector3.Cross(up, Vector3.right).normalized;
            for (int ring = 1; ring <= 4; ring++)
            {
                float dist = ring * 2.5f;
                if (PlaceSubstationAt((wp + side * dist).normalized * targetR, targetR)) return true;
                if (PlaceSubstationAt((wp - side * dist).normalized * targetR, targetR)) return true;
            }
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
            if (StationCollides(p)) return false;                             // 4.4.8 防穿模：压已有建筑/中继则拒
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
            _powerPrebuildIds.Add(pid);
            if (_obstacleBoxes != null) AppendStationBoxes(_obstacleBoxes, p);   // 4.4.8 新中继也算后续障碍
            return true;
        }

        /// <summary>
        /// 4.4.6：收尾把本工程摆下的电力节点虚影（感应塔+中继配电站）驱动原生 BuildFinally 建成实体。
        /// 电力节点只有「建成」才触发 OnNodeAdded 自动连结——若只留虚影，玩家建了电塔而中继仍是虚影时
        /// 各塔自成孤岛（实测 17 塔=17 网）。这里把已扣料(itemRequired==0)的电力虚影立即建成，全星球
        /// 当场合并成一张网；缺料虚影(itemRequired&gt;0)保留给玩家补料，不强建。生产建筑(萃取器/带/PLS)不在此列。
        /// </summary>
        private void AutoBuildPower()
        {
            int built = 0;
            foreach (int pid in _powerPrebuildIds)
            {
                if (pid <= 0 || pid >= _factory.prebuildCursor || pid >= _factory.prebuildPool.Length) continue;
                ref var pd = ref _factory.prebuildPool[pid];
                if (pd.id != pid || pd.isDestroyed || pd.itemRequired > 0) continue;
                try { _factory.BuildFinally(_player, pid, false, false); built++; }
                catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井电网] 自动建成电力节点#" + pid + " 异常: " + ex.Message); }
            }
            if (built > 0) DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井电网] 自动建成电力节点 " + built + " 座（感应塔+中继），电网即时互联成网");
        }

        /// <summary>
        /// 4.4.3：以各印章感应塔(2201)为电网节点建中继数加权 MST，仅在塔与塔之间补卫星配电站中继。
        /// 原生 OnNodeAdded 按 max(双方连结距离) 判连：塔↔塔按感应塔连结距离、塔↔中继按配电站连结距离。
        /// </summary>
        private void BuildGridWaypoints()
        {
            float relayConn = _stationDesc != null && _stationDesc.powerConnectDistance > 0f ? _stationDesc.powerConnectDistance : 60f;
            float teslaConn = _teslaDesc != null && _teslaDesc.powerConnectDistance > 0f ? _teslaDesc.powerConnectDistance : 16f;
            PowerGridKit.BuildRelayWalkEndpoints(_teslaPos, _realRadius, teslaConn, relayConn, PowerGridKit.EffectiveMargin(GridMargin), out _gridWalk, out _gridWalkRef);
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[油井电网] 感应塔节点 {_teslaPos.Count} 座（塔连结 {teslaConn:F0}m），中继配电站连结 {relayConn:F0}m（步长 {relayConn * GridMargin:F0}m）→ 中继航点 {_gridWalk.Count} 个");
        }

        /// <summary>
        /// 4.4.4：确保每座 PLS(2103) 落在某电力节点覆盖圈内。感应塔(2201)覆盖半径仅 ~10.5m，
        /// 而蓝图里 PLS 距感应塔 ~13-14m（固定偏移，旋转改不了距离），故 PLS 实际靠中继配电站(2212,
        /// 覆盖 ~26.5m)供电。中继航点只保证塔与塔连通，个别 PLS 可能离所有中继都远——对这些落单 PLS
        /// 就近补一座中继配电站（仅在确有未覆盖时才补，正常印章不额外加塔）。
        /// </summary>
        private void EnsurePlsCoverage()
        {
            if (_stationItem == null || _plsPos.Count == 0) return;
            float teslaCover = _teslaDesc != null && _teslaDesc.powerCoverRadius > 0f ? _teslaDesc.powerCoverRadius : 10.5f;
            float stationCover = _stationDesc != null && _stationDesc.powerCoverRadius > 0f ? _stationDesc.powerCoverRadius : 26.5f;
            float tc2 = teslaCover * teslaCover, sc2 = stationCover * stationCover;
            // 覆盖判定须与原生 PowerSystem 同式：把各点投影到参考球面（pos/(alt/num)≈normalized*num）再量弦距。
            float num = _factory.planet.realRadius + 0.2f;
            // 关键：覆盖来源要算上「全星球已有电力节点」——大矿机工程先摆的中继配电站/感应塔（含虚影）
            // 往往已罩住多数 PLS。只盯着本次油井中继会误判落单、白补塔。扫 entityPool(已建)+prebuildPool(虚影)。
            var nodePos = new List<Vector3>();
            var nodeR2 = new List<float>();
            for (int e = 1; e < _factory.entityCursor && e < _factory.entityPool.Length; e++)
            {
                if (_factory.entityPool[e].id != e) continue;
                int pid = _factory.entityPool[e].protoId;
                if (pid != 2201 && pid != 2212) continue;
                nodePos.Add(_factory.entityPool[e].pos.normalized * num);
                nodeR2.Add(pid == 2212 ? sc2 : tc2);
            }
            for (int pb = 1; pb < _factory.prebuildCursor && pb < _factory.prebuildPool.Length; pb++)
            {
                if (_factory.prebuildPool[pb].id != pb) continue;
                int pid = _factory.prebuildPool[pb].protoId;
                if (pid != 2201 && pid != 2212) continue;
                nodePos.Add(_factory.prebuildPool[pb].pos.normalized * num);
                nodeR2.Add(pid == 2212 ? sc2 : tc2);
            }
            int added = 0;
            for (int i = 0; i < _plsPos.Count; i++)
            {
                Vector3 p = _plsPos[i].normalized * num;
                bool covered = false;
                for (int n = 0; n < nodePos.Count && !covered; n++)
                    if ((nodePos[n] - p).sqrMagnitude <= nodeR2[n]) covered = true;
                if (covered) continue;
                // 落单 PLS：优先往「背离最近感应塔」方向外推 6m（印章建筑都聚在井/塔附近，此外侧最空旷），
                // 再退而绕它切平面 8 向试摆；第一个能落地的中继配电站即用。
                Vector3 up = p.normalized;
                Vector3 t1 = Vector3.Cross(up, Vector3.up);
                if (t1.sqrMagnitude < 0.01f) t1 = Vector3.Cross(up, Vector3.right);
                t1.Normalize();
                Vector3 t2 = Vector3.Cross(up, t1).normalized;
                Vector3 away = Vector3.zero;
                float bestT = float.MaxValue;
                for (int t = 0; t < _teslaPos.Count; t++)
                {
                    float d2 = (_teslaPos[t] - p).sqrMagnitude;
                    if (d2 < bestT) { bestT = d2; away = (p - _teslaPos[t]); }
                }
                away -= up * Vector3.Dot(away, up); // 投影到切平面
                bool placedOne = false;
                // 4.4.8 防穿模：由近及远探（6→22m，仍在配电站覆盖半径 26.5m 内，PLS 仍被罩住），
                // 优先背离最近感应塔方向（印章建筑聚在井/塔附近，外侧最空旷），再绕切平面 8 向。
                float[] probeDist = { 6f, 9f, 12f, 15f, 18f, 22f };
                for (int di = 0; di < probeDist.Length && !placedOne; di++)
                {
                    float dist = probeDist[di];
                    if (away.sqrMagnitude > 0.01f)
                    {
                        Vector3 cand = p + away.normalized * dist;
                        try { if (PlaceSubstationAt(cand, p.magnitude)) { RelayPlaced++; added++; placedOne = true; nodePos.Add(cand.normalized * num); nodeR2.Add(sc2); } }
                        catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井PLS覆盖] 异常: " + ex.Message); }
                    }
                    for (int k = 0; k < 8 && !placedOne; k++)
                    {
                        float ang = k * Mathf.PI / 4f;
                        Vector3 cand = p + (t1 * Mathf.Cos(ang) + t2 * Mathf.Sin(ang)) * dist;
                        try { if (PlaceSubstationAt(cand, p.magnitude)) { RelayPlaced++; added++; placedOne = true; nodePos.Add(cand.normalized * num); nodeR2.Add(sc2); } }
                        catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井PLS覆盖] 异常: " + ex.Message); }
                    }
                }
            }
            if (added > 0)
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[油井PLS覆盖] 为 {added} 座落单 PLS 就近补中继配电站");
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
            // 4.4.9 全局后置电网：只盖印章，电网交给 GlobalPowerGrid 统一算（感应塔连网+最少配电站）。
            _job.DeferGrid = true;
            GlobalPowerGrid.Request();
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