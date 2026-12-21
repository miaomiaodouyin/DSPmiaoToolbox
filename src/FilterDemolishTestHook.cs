// ---------------------------------------------------------------------------
// FilterDemolishTestHook.cs —— 筛选删除仿真测试钩子（仅测试用，正式功能零依赖）
// 通道 invoke: assembly=DSPMiaoToolbox type=DSPBlueprintOffset.FilterDemolishTestHook
//   FdSpawn(intArg n)          星球表面免料铺 n 段独立传送带
//   FdFillCargo(intArg perBelt) 每段带头插入 intArg 堆货物（item 1101）
//   FdRun(intArg protoId)       反射驱动真实筛选删除管线（BeginDemolish→PumpDemolish 全拆完）
//   FdFlushStress(intArg count) 聚合返还器巨型数量压测（Add×3 → Flush）
//   FdCensus()                  皮带/实体/货物计数（JSON）
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Reflection;
using DSPBlueprintOffset;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal static class FilterDemolishTestHook
    {
        private static List<int> _beltIds = new List<int>();

        private static PlanetFactory F()
        {
            PlanetData p = GameMain.localPlanet;
            return p != null ? p.factory : null;
        }

        public static string FdSpawn(int n)
        {
            if (n <= 0) n = 200;
            PlanetFactory f = F();
            Player player = GameMain.mainPlayer;
            if (f == null || player == null) return "{\"error\":\"no-factory\"}";
            Vector3 origin = player.position;
            Vector3 up = origin.normalized;
            Vector3 east = Vector3.Cross(Vector3.up, up);
            if (east.sqrMagnitude < 1e-6f) east = Vector3.Cross(up, Vector3.forward);
            east.Normalize();
            Vector3 north = Vector3.Cross(up, east).normalized;
            float radius = f.planet != null ? f.planet.realRadius : origin.magnitude;
            float step = 7f; float len = 3f;
            int built = 0, belts = 0; string err = null;
            int cols = (int)Math.Sqrt(n) + 1;
            for (int i = 0; i < n; i++)
            {
                int row = i / cols, col = i % cols;
                Vector3 s = origin + east * ((col - cols / 2) * step) + north * (row * step * 4f);
                Vector3 e = s + east * len;
                Vector3 u1 = s.normalized, u2 = e.normalized;
                Vector3 l1 = u1 * radius, l2 = u2 * radius;
                PrebuildData pd = default(PrebuildData);
                pd.protoId = 2001;
                pd.pos = l1; pd.pos2 = l2;
                pd.rot = Quaternion.LookRotation((l2 - l1).normalized, u1);
                pd.rot2 = pd.rot;
                try
                {
                    int beltCursorBefore = f.cargoTraffic != null ? f.cargoTraffic.beltCursor : 0;
                    int preId = f.AddPrebuildDataWithComponents(pd);
                    if (preId <= 0) { err = "prebuild-fail"; break; }
                    f.prebuildPool[preId].itemRequired = 0;
                    f.BuildFinally(player, preId, false, false);
                    built++;
                    if (f.cargoTraffic != null)
                    {
                        int beltCursorAfter = f.cargoTraffic.beltCursor;
                        for (int b = beltCursorBefore; b < beltCursorAfter && b < f.cargoTraffic.beltPool.Length; b++)
                            if (f.cargoTraffic.beltPool[b].segPathId > 0 || f.cargoTraffic.beltPool[b].entityId > 0)
                                _beltIds.Add(b);
                        belts = _beltIds.Count;
                    }
                }
                catch (Exception ex) { err = ex.GetType().Name + ":" + ex.Message + "@" + (ex.StackTrace != null ? ex.StackTrace.Split((char)10)[0].Trim() : "nostack"); break; }
            }
            return "{\"built\":" + built + ",\"belts\":" + belts + (err != null ? ",\"error\":\"" + err.Replace("\"", "'") + "\"" : "") + "}";
        }

        public static string FdFillCargo(int per)
        {
            if (per <= 0) per = 4;
            PlanetFactory f = F();
            if (f == null || f.cargoTraffic == null) return "{\"error\":\"no-factory\"}";
            int filled = 0;
            foreach (int b in _beltIds.ToArray())
            {
                if (b <= 0 || b >= f.cargoTraffic.beltPool.Length) continue;
                try { if (f.cargoTraffic.TryInsertItemAtHead(b, 1101, (byte)per, 0)) filled++; }
                catch (Exception) { }
            }
            return "{\"belts\":" + _beltIds.Count + ",\"filled\":" + filled + "}";
        }

        public static string FdRun(int protoId)
        {
            if (protoId <= 0) protoId = 2001;
            PlanetFactory f = F();
            PlayerAction_Build ab = null;
            Player p = GameMain.mainPlayer;
            if (f == null || p == null || p.controller == null) return "{\"error\":\"no-player\"}";
            ab = p.controller.actionBuild;
            if (ab == null) return "{\"error\":\"no-actionBuild\"}";
            try
            {
                BindingFlags BF = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
                var t = typeof(FilterWindow);
                t.GetMethod("Ensure", BF).Invoke(null, null);
                FieldInfo fs = t.GetField("_s", BF);
                object win = fs.GetValue(null);
                if (win == null) return "{\"error\":\"no-window\"}";
                FieldInfo fsel = t.GetField("_selected", BF);
                var sel = (HashSet<int>)fsel.GetValue(win);
                sel.Clear(); sel.Add(protoId);
                t.GetMethod("BeginDemolish", BF).Invoke(win, null);
                FieldInfo frun = t.GetField("_demolishRunning", BF);
                int loops = 0;
                while ((bool)frun.GetValue(win) && loops < 20000)
                {
                    t.GetMethod("PumpDemolish", BF).Invoke(win, null);
                    loops++;
                }
                FieldInfo fdone = t.GetField("_pendingDone", BF);
                FieldInfo ffail = t.GetField("_pendingFailed", BF);
                FieldInfo fagg = t.GetField("_agg", BF);
                object agg = fagg.GetValue(win);
                int total = (int)agg.GetType().GetProperty("TotalCount").GetValue(agg, null);
                long lost = (long)agg.GetType().GetProperty("LostValue").GetValue(agg, null);
                return "{\"loops\":" + loops + ",\"done\":" + fdone.GetValue(win)
                     + ",\"failed\":" + ffail.GetValue(win)
                     + ",\"refundTotal\":" + total + ",\"lost\":" + lost + "}";
            }
            catch (Exception ex)
            {
                return "{\"exception\":\"" + ex.GetType().Name + ": " + ex.Message.Replace("\"", "'") + "\"}";
            }
        }

        public static string FdFlushStress(int count)
        {
            if (count <= 0) count = 1000000;
            try
            {
                BindingFlags BF = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
                var t = typeof(FilterWindow);
                t.GetMethod("Ensure", BF).Invoke(null, null);
                object win = t.GetField("_s", BF).GetValue(null);
                object agg = t.GetField("_agg", BF).GetValue(win);
                agg.GetType().GetMethod("ResetJob").Invoke(agg, null);
                var mAdd = agg.GetType().GetMethod("Add", new[] { typeof(int), typeof(int), typeof(int) });
                mAdd.Invoke(agg, new object[] { 1101, count, 0 });
                mAdd.Invoke(agg, new object[] { 1102, count, 0 });
                mAdd.Invoke(agg, new object[] { 1103, count, 0 });
                Player player = GameMain.mainPlayer;
                bool ok = (bool)agg.GetType().GetMethod("Flush").Invoke(agg, new object[] { player });
                int total = (int)agg.GetType().GetProperty("TotalCount").GetValue(agg, null);
                long lost = (long)agg.GetType().GetProperty("LostValue").GetValue(agg, null);
                return "{\"ok\":" + (ok ? "true" : "false") + ",\"total\":" + total + ",\"lost\":" + lost + "}";
            }
            catch (Exception ex)
            {
                return "{\"exception\":\"" + ex.GetType().Name + ": " + ex.Message.Replace("\"", "'") + "\"}";
            }
        }

        public static string FdCensus()
        {
            PlanetFactory f = F();
            if (f == null) return "{\"error\":\"no-factory\"}";
            long ents = 0, beltEnts = 0;
            EntityData[] pool = f.entityPool;
            int limit = Math.Min(f.entityCursor, pool.Length);
            for (int i = 1; i < limit; i++)
            {
                if (pool[i].id == 0) continue;
                ents++;
                if (pool[i].beltId > 0) beltEnts++;
            }
            int paths = f.cargoTraffic != null ? f.cargoTraffic.pathCursor : 0;
            return "{\"entities\":" + ents + ",\"beltEntities\":" + beltEnts + ",\"paths\":" + paths
                 + ",\"trackedBelts\":" + _beltIds.Count + "}";
        }
    }
}
