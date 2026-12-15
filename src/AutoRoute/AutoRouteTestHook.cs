// 自动航路 无人值守测试钩子。
// 仅由 FangZhenqi 命令通道（通用 invoke 反射）调用，不参与正常游戏逻辑。
// 所有方法 public static，返回 JSON 字符串；签名 ()/(int)/(string)。
// 会改游戏状态的动作用 PendingLogicAction + RequestManual 推迟到逻辑线程，避免与模拟竞争。
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace DSPBlueprintOffset
{
    public static class AutoRouteTestHook
    {
        private static bool _setupOk;
        private static string _setupReason = "";
        private static int _testItem;
        private static int _supplyAstro;
        private static int _demandAstro;
        private static long _testKey;
        private static int _supplyGid = -1, _demandGid = -1;
        private static int _supplySlot = -1, _demandSlot = -1;
        private static StationStore _supplyOrig, _demandOrig;
        private static bool _hasOrig;

        private static GalacticTransport Gt()
        {
            GameData d = GameMain.data;
            return d != null ? d.galacticTransport : null;
        }

        private static string B(bool b) { return b ? "true" : "false"; }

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

        private static string Q(string s) { StringBuilder sb = new StringBuilder(); Esc(sb, s); return sb.ToString(); }

        // ---------------- 状态 / 控制 ----------------

        public static string ArStatus()
        {
            StringBuilder sb = new StringBuilder(256);
            sb.Append("{\"ready\":").Append(B(AutoRouteFeature.Ready))
              .Append(",\"standalone\":").Append(B(AutoRouteFeature.StandalonePresent))
              .Append(",\"autoEnabled\":").Append(B(AutoRouteLogic.AutoEnabled))
              .Append(",\"ignoreCollectors\":").Append(B(AutoRouteLogic.IgnoreCollectors))
              .Append(",\"mult\":").Append(AutoRoutePatches.DispatchMult)
              .Append(",\"ownRouteCount\":").Append(AutoRouteLogic.OwnRouteCount)
              .Append(",\"lastAdded\":").Append(AutoRouteLogic.LastAdded)
              .Append(",\"lastRemoved\":").Append(AutoRouteLogic.LastRemoved)
              .Append(",\"running\":").Append(B(AutoRouteLogic.Running))
              .Append(",\"passSerial\":").Append(AutoRouteLogic.PassSerial)
              .Append(",\"lastResult\":").Append(Q(AutoRouteLogic.LastResult))
              .Append("}");
            return sb.ToString();
        }

        public static string ArReconcile() { AutoRouteLogic.RequestManual(); return "requested"; }

        public static string ArRestoreVanilla() { AutoRouteFeature.RestoreDefaults(); return "requested"; }

        public static string ArSetAuto(int v) { AutoRouteFeature.SetAuto(v != 0); return B(v != 0); }

        public static string ArSetIgnore(int v) { AutoRouteFeature.SetIgnoreCollectors(v != 0); return B(v != 0); }

        public static string ArSetMult(int v) { AutoRouteFeature.SetMult(v); return AutoRoutePatches.DispatchMult.ToString(); }

        // ---- 4.5.1 大存档并行 + 最近优先队列 探针 ----

        /// <summary>上一次配发的分段计时与并行/缓存状态。</summary>
        public static string ArPerf()
        {
            return "{\"parallel\":" + B(AutoRouteLogic.LastParallel)
                 + ",\"stations\":" + AutoRouteLogic.LastStationCount
                 + ",\"demandPairs\":" + AutoRouteLogic.LastDemandPairs
                 + ",\"cacheHit\":" + B(AutoRouteLogic.LastCacheHit)
                 + ",\"queueLen\":" + AutoRouteLogic.NearestQueueLen
                 + ",\"aggregateMs\":" + AutoRouteLogic.LastAggregateMs.ToString("0.###")
                 + ",\"sortMs\":" + AutoRouteLogic.LastSortMs.ToString("0.###")
                 + ",\"applyMs\":" + AutoRouteLogic.LastApplyMs.ToString("0.###")
                 + ",\"refreshMs\":" + AutoRouteLogic.LastRefreshMs.ToString("0.###")
                 + ",\"ownRoutes\":" + AutoRouteLogic.OwnRouteCount + "}";
        }

        public static string ArSetQueue(int v) { AutoRouteFeature.SetNearestQueueLen(v); return AutoRouteLogic.NearestQueueLen.ToString(); }

        /// <summary>临时调并行阈值（0=强制并行，便于在小存档验证并行路径；-1 恢复默认 256）。</summary>
        public static string ArSetParallelThreshold(int v)
        {
            AutoRouteLogic.ParallelThreshold = v < 0 ? 256 : v;
            return AutoRouteLogic.ParallelThreshold.ToString();
        }

        /// <summary>合成大存档数据计时距离排序段。参数 CSV："items,supplyPer,demandPer,queueLen,parallel(0/1)"。</summary>
        public static string ArPerfSynth(string csv)
        {
            int items = 200, supplyPer = 60, demandPer = 60, queueLen = 1; bool parallel = true;
            if (!string.IsNullOrEmpty(csv))
            {
                string[] p = csv.Split(',');
                if (p.Length > 0) int.TryParse(p[0], out items);
                if (p.Length > 1) int.TryParse(p[1], out supplyPer);
                if (p.Length > 2) int.TryParse(p[2], out demandPer);
                if (p.Length > 3) int.TryParse(p[3], out queueLen);
                if (p.Length > 4) parallel = p[4] != "0";
            }
            return AutoRouteLogic.PerfSynthSort(items, supplyPer, demandPer, queueLen, parallel);
        }

        public static string ArCountAuto()
        {
            GalacticTransport gt = Gt();
            if (gt == null) return "-1";
            int n = 0;
            foreach (KeyValuePair<long, LogisticShipRoute> kv in gt.astro2astroRoutes)
                if (kv.Value != null && kv.Value.comment == AutoRouteLogic.AutoTag) n++;
            return n.ToString();
        }

        /// <summary>派船轮询探针：给定 tick 下优先级 1/2/4 是否派发（倍率生效与否直接看这里）。</summary>
        public static string ArDispatchProbe(int time)
        {
            bool p1 = StationComponent.DetermineFramingDispatchTime(time, 1);
            bool p2 = StationComponent.DetermineFramingDispatchTime(time, 2);
            bool p4 = StationComponent.DetermineFramingDispatchTime(time, 4);
            return "{\"p1\":" + B(p1) + ",\"p2\":" + B(p2) + ",\"p4\":" + B(p4)
                 + ",\"mult\":" + AutoRoutePatches.DispatchMult + "}";
        }

        // ---------------- 确定性场景（供应星球 / 需求星球各一个塔） ----------------

        public static string ArSetupScenario()
        {
            AutoRouteLogic.PendingLogicAction = DoSetup;
            AutoRouteLogic.RequestManual();
            return "requested";
        }

        public static string ArSetupInfo()
        {
            return "{\"ok\":" + B(_setupOk)
                 + ",\"reason\":" + Q(_setupReason)
                 + ",\"item\":" + _testItem
                 + ",\"supplyAstro\":" + _supplyAstro
                 + ",\"demandAstro\":" + _demandAstro
                 + ",\"key\":" + _testKey + "}";
        }

        public static string ArVerifyTestRoute()
        {
            GalacticTransport gt = Gt();
            if (gt == null || !_setupOk) return "false";
            LogisticShipRoute r;
            if (!gt.astro2astroRoutes.TryGetValue(_testKey, out r)) return "false";
            return B(r != null && r.comment == AutoRouteLogic.AutoTag);
        }

        public static string ArCleanupScenario()
        {
            AutoRouteLogic.PendingLogicAction = DoCleanup;
            AutoRouteLogic.RequestManual();
            return "requested";
        }

        private static void DoSetup()
        {
            _setupOk = false; _setupReason = ""; _hasOrig = false;
            GalacticTransport gt = Gt();
            if (gt == null) { _setupReason = "no-galacticTransport"; return; }
            StationComponent[] pool = gt.stationPool;
            int cursor = gt.stationCursor;

            // 找两个不同星球、有**任一空闲槽位**（itemId==0 且 remoteLogic==None）的非采集站，
            // 覆盖那个槽位不会破坏真实航路（运输槽位 → 需求槽位）。
            StationComponent a = null, b = null;
            int sa = -1, sb = -1;
            for (int i = 1; i < cursor && i < pool.Length && (a == null || b == null); i++)
            {
                StationComponent st = pool[i];
                if (st == null || st.id <= 0 || st.gid != i || st.isCollector) continue;
                if (st.storage == null || st.storage.Length == 0) continue;
                int free = -1;
                for (int s = 0; s < st.storage.Length; s++)
                {
                    if (st.storage[s].itemId == 0 && st.storage[s].remoteLogic == ELogisticStorage.None) { free = s; break; }
                }
                if (free < 0) continue;
                if (a == null) { a = st; sa = free; continue; }
                if (b == null && st.planetId != a.planetId) { b = st; sb = free; }
            }
            if (a == null || b == null) { _setupReason = "insufficient-idle-stations"; return; }

            int[] candidates = { 1101, 1102, 1103, 1201, 1202, 1301, 1001, 1002 };
            int item = 0; long key = 0;
            foreach (int it in candidates)
            {
                long k = gt.CalculateAstro2AstroKey(a.planetId, b.planetId, it);
                if (!gt.astro2astroRoutes.ContainsKey(k) && !gt.astro2astroBans.Contains(k)) { item = it; key = k; break; }
            }
            if (item == 0) { _setupReason = "no-free-item-key"; return; }

            _supplyOrig = a.storage[sa];
            _demandOrig = b.storage[sb];
            _supplyGid = a.gid; _demandGid = b.gid;
            _supplySlot = sa; _demandSlot = sb;
            _hasOrig = true;

            a.storage[sa].itemId = item;
            a.storage[sa].count = 5000;
            a.storage[sa].max = 10000;
            a.storage[sa].remoteLogic = ELogisticStorage.Supply;
            a.storage[sa].remoteOrder = 0;

            b.storage[sb].itemId = item;
            b.storage[sb].count = 0;
            b.storage[sb].max = 10000;
            b.storage[sb].remoteLogic = ELogisticStorage.Demand;
            b.storage[sb].remoteOrder = 0;

            _testItem = item; _supplyAstro = a.planetId; _demandAstro = b.planetId; _testKey = key;
            _setupOk = true; _setupReason = "ok";
        }

        private static void DoCleanup()
        {
            if (!_hasOrig) return;
            GalacticTransport gt = Gt();
            if (gt == null) return;
            StationComponent[] pool = gt.stationPool;
            if (_supplyGid >= 0 && _supplyGid < pool.Length && pool[_supplyGid] != null
                && pool[_supplyGid].storage != null && _supplySlot >= 0 && _supplySlot < pool[_supplyGid].storage.Length)
                pool[_supplyGid].storage[_supplySlot] = _supplyOrig;
            if (_demandGid >= 0 && _demandGid < pool.Length && pool[_demandGid] != null
                && pool[_demandGid].storage != null && _demandSlot >= 0 && _demandSlot < pool[_demandGid].storage.Length)
                pool[_demandGid].storage[_demandSlot] = _demandOrig;
            _hasOrig = false;
            _setupOk = false;
        }

        // ---------------- 列表 / 界面探针 ----------------

        public static string ArList()
        {
            string[] lines = AutoRouteLogic.RouteLines;
            int shown = lines != null ? lines.Length : 0;
            StringBuilder sb = new StringBuilder(256);
            sb.Append("{\"total\":").Append(AutoRouteLogic.RouteLineTotal)
              .Append(",\"shown\":").Append(shown)
              .Append(",\"version\":").Append(AutoRouteLogic.RouteListVersion)
              .Append(",\"rows\":").Append(AutoRouteUi.RouteRowCount)
              .Append(",\"first\":").Append(shown > 0 ? Q(lines[0]) : "null")
              .Append("}");
            return sb.ToString();
        }

        /// <summary>页签探针：页签 5 是否已建、高度、控件是否齐备、当前 _uiTab。</summary>
        public static string ArPage()
        {
            BlueprintOffsetPlugin inst = BlueprintOffsetPlugin.Instance;
            int tab = inst != null ? inst._uiTab : -1;
            bool win = inst != null && inst._showWindow;
            return "{\"tab\":" + tab
                 + ",\"window\":" + B(win)
                 + ",\"built\":" + B(AutoRouteUi.Built)
                 + ",\"pageH\":" + AutoRouteUi.PageHeight.ToString("0.#")
                 + ",\"assignButton\":" + B(AutoRouteUi.AssignButton != null)
                 + ",\"restoreButton\":" + B(AutoRouteUi.RestoreButton != null)
                 + ",\"slider\":" + B(AutoRouteUi.MultSlider != null)
                 + ",\"sliderMin\":" + (AutoRouteUi.MultSlider != null ? AutoRouteUi.MultSlider.Min.ToString("0") : "-1")
                 + ",\"sliderMax\":" + (AutoRouteUi.MultSlider != null ? AutoRouteUi.MultSlider.Max.ToString("0") : "-1")
                 + ",\"sliderValue\":" + (AutoRouteUi.MultSlider != null ? AutoRouteUi.MultSlider.IntValue.ToString() : "-1")
                 + ",\"toggles\":" + AutoRouteUi.ToggleCount
                 + ",\"captions\":" + AutoRouteUi.CaptionCount
                 + ",\"routeList\":" + B(AutoRouteUi.RouteListBuilt)
                 + ",\"routeRows\":" + AutoRouteUi.RouteRowCount
                 + ",\"routeShown\":" + (AutoRouteLogic.RouteLines != null ? AutoRouteLogic.RouteLines.Length : 0)
                 + ",\"routeTotal\":" + AutoRouteLogic.RouteLineTotal
                 + ",\"scale\":" + BlueprintOffsetPlugin.UgScaleNow.ToString("0.###")
                 + ",\"windowPx\":" + ((112f + AutoRouteUi.PageHeight + 8f) * BlueprintOffsetPlugin.UgScaleNow).ToString("0.#")
                 + ",\"screenH\":" + Screen.height + "}";
        }

        /// <summary>打开主窗口并切到自动航路页（等价于点页签胶囊），下一帧 UGUI 主窗口会构建本页。</summary>
        public static string ArOpenTab()
        {
            BlueprintOffsetPlugin inst = BlueprintOffsetPlugin.Instance;
            if (inst == null) return "no-instance";
            inst._showWindow = true;
            inst._uiTab = 4;
            return "{\"tab\":" + inst._uiTab + ",\"window\":true}";
        }

        /// <summary>点一次「立即配发」按钮（走真实控件 onClick）。</summary>
        public static string ArClickAssign()
        {
            if (AutoRouteUi.AssignButton == null) return "no-button";
            AutoRouteUi.AssignButton.onClick.Invoke();
            return "clicked";
        }

        /// <summary>点一次「恢复官方默认」按钮。</summary>
        public static string ArClickRestore()
        {
            if (AutoRouteUi.RestoreButton == null) return "no-button";
            AutoRouteUi.RestoreButton.onClick.Invoke();
            return "clicked";
        }
    }
}