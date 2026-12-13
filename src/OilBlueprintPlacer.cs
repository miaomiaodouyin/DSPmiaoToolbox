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

        private readonly PlanetData _planet;
        private readonly Player _player;
        private readonly PlanetFactory _factory;
        private readonly float _realRadius;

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

        public int Placed { get; private set; }
        public int WellTotal => _wellIds.Count;
        public bool Done => _cursor >= _wellIds.Count;
        public string Status { get; private set; } = "";

        public OilPlacementJob(PlanetData planet, Player player, PlanetFactory factory, BlueprintData bp)
        {
            _planet = planet; _player = player; _factory = factory;
            _realRadius = planet.realRadius;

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

            // 枚举油井（type==Oil），跳过已被萃取器覆盖的
            var vp = factory.veinPool;
            for (int i = 1; i < factory.veinCursor; i++)
            {
                var v = vp[i];
                if (v.id != i || v.type != EVeinType.Oil || v.amount <= 0) continue;
                if (IsWellCovered(v.pos)) continue;
                _wellIds.Add(i); _wellPos.Add(v.pos);
            }
            Status = $"油井 {_wellIds.Count} 口待摆";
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

        /// <summary>分帧推进：预算内逐井盖章。返回本帧是否还有剩余。</summary>
        public bool Advance(float budgetMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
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
            Status = Done ? $"完成：{Placed} 口油井已摆" : $"摆放中 {Placed}/{_wellIds.Count}";
            return !Done;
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
            bool anyReal = false;
            for (int i = 0; i < n; i++)
            {
                var s = _stamp[i];
                bool haveItem = TakeItem(s.itemId);
                if (haveItem) anyReal = true;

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

        public static bool IsRunning => _job != null && !_job.Done;
        public static string StatusText => _job != null ? _job.Status : "";
        public static int PlacedCount => _job != null ? _job.Placed : 0;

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
            try { if (!_job.Advance(12f)) _job = null; }
            catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[油井摆放] 异常: " + ex); _job = null; }
        }
    }
}