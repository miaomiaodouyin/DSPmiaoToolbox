// 气态采集站全球自动摆放（自独立模组 DSPGasCollectorPlacer 1.0.0 合并）。
//
// 合并约定（用户要求）：不再保留独立模组的悬浮面板 UI 与 Ctrl+Shift+G 快捷键；
// 功能控件（数量输入 + 开始/取消按钮 + 状态行）直接并入工具箱主窗口的「快捷键设置」页，
// 由该页的按钮触发摆放。引擎/球面布局算法原样移植，仅把日志/提示接入工具箱并做双语化。
//
// 官方建造路径（镜像 BuildTool_BlueprintPaste.CreatePrebuilds）：
//   * 优先从手持/背包取一台采集站（UseHandItems / TakeTailItems）；
//   * factory.AddPrebuildDataWithComponents(pd) 生成虚影；
//   * 未取到材料则 pd.itemRequired = 1，留待建造无人机送料；取到则 itemRequired = 0（已付料）；
//   * 不做 BuildFinally/瞬间完工——原生建造系统按自己的节奏组装并消耗物流材料。
// 任务按帧切片（每帧数毫秒），摆 400 台也不卡顿；带会话守卫，离开星球/停档即中止。
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 球面点位布局（纯托管数学，无游戏状态）。原 DSPGasCollectorPlacer.SphereLayout 原样移植。
    /// 已验证事实：气巨星 EPlanetType.Gas，realRadius = radius(80)*scale(10) = 800m；
    /// 原生采集站轨道半径 = realRadius*1.025 + 0.2；原生采集站最小间距平方 = 14297（约 119.57m）。
    /// Rings：纬度带间距 d 的自避让点阵（r=800 时 432 个合法位）；
    /// Fibonacci：黄金角螺旋，作为旋转备用点阵补在 Rings 之后，绕开既有建筑（绝不并入主点阵以免降低间距）。
    /// </summary>
    internal static class GasSphereLayout
    {
        private static readonly float GoldenAngle = Mathf.PI * (3f - Mathf.Sqrt(5f));

        public static List<Vector3> Fibonacci(int count, float radius)
        {
            return Fibonacci(count, radius, 0f);
        }

        public static List<Vector3> Fibonacci(int count, float radius, float rotation)
        {
            var pts = new List<Vector3>(count > 0 ? count : 0);
            if (count <= 0) return pts;
            for (int i = 0; i < count; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / count;
                float r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
                float th = GoldenAngle * i + rotation;
                pts.Add(new Vector3(Mathf.Cos(th) * r, y, Mathf.Sin(th) * r) * radius);
            }
            return pts;
        }

        public static List<Vector3> Rings(float radius, float d)
        {
            var pts = new List<Vector3>();
            if (radius <= 0f || d <= 0f) return pts;

            float dy = d;
            int k = 0;
            float y = radius - dy * 0.5f;
            while (y > -radius + dy * 0.25f)
            {
                float rho = Mathf.Sqrt(Mathf.Max(0f, radius * radius - y * y));
                int n;
                if (rho > d * 0.5f)
                {
                    float arg = Mathf.Clamp01(d / (2f * rho));
                    n = Mathf.FloorToInt(Mathf.PI / Mathf.Asin(arg));
                    if (n < 1) n = 1;
                }
                else
                {
                    n = 1;
                }

                float phase = (k % 2) * (Mathf.PI / n);
                float step = 2f * Mathf.PI / n;
                for (int j = 0; j < n; j++)
                {
                    float a = phase + j * step;
                    pts.Add(new Vector3(rho * Mathf.Cos(a), y, rho * Mathf.Sin(a)));
                }
                y -= dy;
                k++;
            }
            return pts;
        }
    }

    /// <summary>
    /// 摆放引擎。原 DSPGasCollectorPlacer.CollectorPlacer 移植：
    /// Plugin.Log → BlueprintOffsetPlugin.LogToolbox；状态/提示双语化；Start 失败同时写 _status 供 UI 显示。
    /// </summary>
    internal static class GasCollectorPlacer
    {
        private const int CollectorItemId = 2105;          // 轨道气态采集站物品 id
        private const float MinSpacingSqr = 14297f;        // 原生碰撞半径平方（约 119.57m）
        private const float AltitudeFactor = 1.025f;       // 原生采集站轨道高度系数
        private const float SpareRotation = 2.0f;          // 备用螺旋经度偏移（弧度）
        private const double FrameBudgetMs = 6.0;          // 每帧摆放时间预算
        private const int MaxCount = 2000;                 // 引擎硬上限（UI 另有 40~494 约束）

        private static bool _running;
        private static PlanetData _planet;
        private static PlanetFactory _factory;
        private static Player _player;
        private static int _target;
        private static int _placed;
        private static int _cursor;
        private static short _modelIndex;
        private static List<Vector3> _candidates;
        private static List<Vector3> _occupied;
        private static string _status = string.Empty;

        // 首个 BuildOne 的诊断捕获（测试钩子可见性专用）。
        internal static int DiagInhandBranch;
        internal static int DiagFirstInhandId = -1;
        internal static int DiagFirstInhandCount = -1;
        internal static int DiagFirstPkgCollectors = -1;
        internal static int DiagFirstTaken = -1;

        public static bool Running { get { return _running; } }
        public static int Placed { get { return _placed; } }
        public static int Target { get { return _target; } }
        public static string Status { get { return _status; } }

        private static string T(string zh, string en) { return L10n.T(zh, en); }

        /// <summary>校验会话并启动摆放任务。不合规则返回 false（同时写提示与状态）。</summary>
        public static bool Start(int count)
        {
            if (_running) { Cancel(); return false; }

            if (!GameMain.isRunning || DSPGame.IsMenuDemo) { Fail(T("请先进入游戏存档", "Enter a save first")); return false; }
            Player player = GameMain.mainPlayer;
            PlanetData planet = GameMain.localPlanet;
            if (player == null || planet == null || planet.factory == null) { Fail(T("请先降落到一颗星球", "Land on a planet first")); return false; }
            if (planet.type != EPlanetType.Gas) { Fail(T("只有气态巨星 / 冰巨星才能摆放气态采集站", "Only gas/ice giants can host orbital collectors")); return false; }
            if (planet.gasItems == null || planet.gasItems.Length == 0) { Fail(T("这颗气巨星没有可采集的气体", "This gas giant has no collectible gas")); return false; }

            ItemProto item = LDB.items.Select(CollectorItemId);
            if (item == null || !item.IsEntity || item.prefabDesc == null) { Fail(T("未找到气态采集站原型（游戏数据未就绪）", "Collector proto not found (game data not ready)")); return false; }

            if (count < 1) count = 1;
            if (count > MaxCount) count = MaxCount;

            _player = player;
            _planet = planet;
            _factory = planet.factory;
            _target = count;
            _placed = 0;
            _cursor = 0;
            DiagInhandBranch = 0;
            DiagFirstInhandId = -1;
            DiagFirstInhandCount = -1;
            DiagFirstPkgCollectors = -1;
            DiagFirstTaken = -1;
            _modelIndex = (short)item.prefabDesc.modelIndex;

            float radius = planet.realRadius * AltitudeFactor + 0.2f;
            float d = Mathf.Sqrt(MinSpacingSqr);
            _candidates = GasSphereLayout.Rings(radius, d);
            _candidates.AddRange(GasSphereLayout.Fibonacci(count * 2, radius, SpareRotation));
            _occupied = CollectOccupied(_factory);
            _running = true;
            _status = T("摆放中 0/", "Placing 0/") + count;
            BlueprintOffsetPlugin.LogToolbox(T("开始摆放气态采集站：目标 ", "Start placing orbital collectors: target ") + count +
                       T("，星球 ", ", planet ") + planet.displayName +
                       T("，轨道半径 ", ", orbit radius ") + radius.ToString("F1") + "m" +
                       T("，已有建筑 ", ", existing buildings ") + _occupied.Count);
            return true;
        }

        /// <summary>在小时间预算内推进任务。由 BlueprintOffsetPlugin.Update 每帧调用。</summary>
        public static void Tick()
        {
            if (!_running) return;

            if (!GameMain.isRunning || GameMain.data == null || GameMain.localPlanet != _planet ||
                _factory == null || _player == null)
            {
                Finish(T("会话已变化，停止摆放（已摆 ", "Session changed, stopped (") + _placed + T(" 个）", " placed)"));
                return;
            }

            Stopwatch sw = Stopwatch.StartNew();
            while (_cursor < _candidates.Count && _placed < _target &&
                   sw.Elapsed.TotalMilliseconds < FrameBudgetMs)
            {
                Vector3 pos = _candidates[_cursor++];
                if (!IsFree(pos)) continue;
                if (BuildOne(pos))
                {
                    _occupied.Add(pos);
                    _placed++;
                }
            }

            if (_placed >= _target)
            {
                Finish(T("已摆放 ", "Placed ") + _placed + T(" 个气态采集站", " orbital collectors"));
            }
            else if (_cursor >= _candidates.Count)
            {
                Finish(T("已摆放 ", "Placed ") + _placed + "/" + _target + T(" 个（球面空间已被占用，无法继续）", " (sphere space occupied, cannot continue)"));
            }
            else
            {
                _status = T("摆放中 ", "Placing ") + _placed + "/" + _target;
            }
        }

        public static void Cancel()
        {
            if (!_running) return;
            Finish(T("已取消摆放（已摆 ", "Cancelled (") + _placed + T(" 个）", " placed)"));
        }

        private static bool BuildOne(Vector3 pos)
        {
            Quaternion rot = Maths.SphericalRotation(pos, 0f);
            PrebuildData pd = default(PrebuildData);
            pd.isDestroyed = false;
            pd.protoId = (short)CollectorItemId;
            pd.modelIndex = _modelIndex;
            pd.pos = pos;
            pd.pos2 = pos;
            pd.rot = rot;
            pd.rot2 = rot;
            pd.tilt = 0f;
            pd.pickOffset = 0;
            pd.insertOffset = 0;
            pd.recipeId = 0;
            pd.filterId = 0;
            pd.paramCount = 0;

            int id = CollectorItemId;
            int taken;
            bool first = DiagFirstTaken < 0;
            if (first)
            {
                DiagFirstInhandId = _player.inhandItemId;
                DiagFirstInhandCount = _player.inhandItemCount;
                int pc = 0;
                StorageComponent pk = _player.package;
                if (pk != null && pk.grids != null)
                    for (int i = 0; i < pk.grids.Length; i++)
                        if (pk.grids[i].itemId == CollectorItemId) pc += pk.grids[i].count;
                DiagFirstPkgCollectors = pc;
            }
            if (_player.inhandItemId == id && _player.inhandItemCount > 0)
            {
                DiagInhandBranch++;
                taken = 1;
                _player.UseHandItems(taken, out _);
            }
            else
            {
                taken = 1;
                _player.package.TakeTailItems(ref id, ref taken, out _, false);
            }
            if (first) DiagFirstTaken = taken;
            if (taken != 1)
            {
                pd.itemRequired = 1;   // 无材料：留虚影，无人机送料后再建
            }

            int preId = _factory.AddPrebuildDataWithComponents(pd);
            return preId > 0;
        }

        private static bool IsFree(Vector3 pos)
        {
            for (int i = 0; i < _occupied.Count; i++)
            {
                if ((pos - _occupied[i]).sqrMagnitude < MinSpacingSqr) return false;
            }
            return true;
        }

        private static List<Vector3> CollectOccupied(PlanetFactory factory)
        {
            var list = new List<Vector3>();
            PlanetTransport transport = factory.transport;
            if (transport != null && transport.stationPool != null)
            {
                for (int i = 1; i < transport.stationCursor; i++)
                {
                    StationComponent st = transport.stationPool[i];
                    if (st == null || st.id != i) continue;
                    int eid = st.entityId;
                    if (eid > 0 && eid < factory.entityPool.Length)
                    {
                        EntityData e = factory.entityPool[eid];
                        if (e.id == eid) list.Add(e.pos);
                    }
                }
            }
            PrebuildData[] pb = factory.prebuildPool;
            if (pb != null)
            {
                for (int i = 1; i < factory.prebuildCursor && i < pb.Length; i++)
                {
                    PrebuildData p = pb[i];
                    if (p.id == i && !p.isDestroyed) list.Add(p.pos);
                }
            }
            return list;
        }

        private static void Finish(string msg)
        {
            _running = false;
            _status = msg;
            Tip(msg);
            BlueprintOffsetPlugin.LogToolbox(msg);
        }

        private static void Fail(string msg)
        {
            _status = msg;
            Tip(msg);
        }

        private static void Tip(string msg)
        {
            try { UIRealtimeTip.Popup(msg, false, 0); }
            catch { /* 提示系统未就绪：忽略 */ }
        }
    }

    /// <summary>
    /// 功能门面：配置（数量）+ 独立版接管 + 供「快捷键设置」页 UI 读写的接口。无快捷键、无悬浮面板。
    /// </summary>
    internal static class GasCollectorPlacerFeature
    {
        // 独立版真实 BepInEx GUID（Plugin.cs: [BepInPlugin("com.miao.dspgascollectorplacer", ...)]）。
        // 注意：不是程序集/文件夹名 "DSPGasCollectorPlacer"——Chainloader.PluginInfos 的键是 GUID。
        private const string StandaloneGuid = "com.miao.dspgascollectorplacer";
        private const string StandaloneAssembly = "DSPGasCollectorPlacer";

        internal const int MinCount = 40;
        internal const int MaxCount = 494;
        internal const int DefaultCount = 400;

        // 合并语义：工具箱接管。检测到独立版时不再「休眠让位」，而是直接停用独立版运行时
        // （禁用其插件组件 → 悬浮面板/快捷键/摆放引擎全部停摆），内置功能始终可用。
        internal static bool StandalonePresent { get; private set; }
        private static float _nextSuppressCheck;

        internal static ConfigEntry<int> CountEntry;

        /// <summary>绑定 cfg（由 BlueprintOffsetPlugin.Awake 调用，config = DSPBlueprintOffset.cfg）。</summary>
        internal static void Init(ConfigFile cfg)
        {
            CountEntry = cfg.Bind("气态采集站摆放/GasCollectorPlacer", "摆放数量", DefaultCount,
                new ConfigDescription("在当前气态巨星 / 冰巨星轨道上自动摆放的气态采集站数量（40~494）。" +
                    "在工具箱主窗口「快捷键设置」页修改并点「应用」，再点「开始摆放」执行；摆放中可点「取消」停止剩余。" +
                    "若安装了独立版 DSPGasCollectorPlacer，工具箱自动接管（停用其面板与快捷键）。",
                    new AcceptableValueRange<int>(MinCount, MaxCount)));

            SuppressStandalone();
        }

        /// <summary>
        /// 接管独立版：把其插件组件 enabled=false（Update 停摆 → 面板/快捷键/引擎全停），
        /// 并反射销毁可能已建好的悬浮面板。返回本次停用的组件数。
        /// 工具箱自身程序集名为 DSPMiaoToolbox，不会误判。
        /// </summary>
        private static int SuppressStandalone()
        {
            int n = 0;
            try
            {
                var infos = Chainloader.PluginInfos;
                if (infos == null) { StandalonePresent = false; return 0; }
                bool any = false;
                foreach (var kv in infos)
                {
                    var inst = kv.Value != null ? kv.Value.Instance : null;
                    if (inst == null) continue;
                    bool isGas = kv.Key == StandaloneGuid ||
                                 inst.GetType().Assembly.GetName().Name == StandaloneAssembly;
                    if (!isGas) continue;
                    any = true;
                    var beh = inst as Behaviour;
                    if (beh != null && beh.enabled) { beh.enabled = false; n++; }
                    try
                    {
                        var uiType = inst.GetType().Assembly.GetType("DSPGasCollectorPlacer.CollectorUi");
                        if (uiType != null)
                        {
                            var destroy = uiType.GetMethod("Destroy",
                                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                            if (destroy != null) destroy.Invoke(null, null);
                        }
                    }
                    catch { }
                }
                StandalonePresent = any;
                if (n > 0)
                {
                    BlueprintOffsetPlugin.LogToolbox("[气态采集站摆放] 检测到独立版 DSPGasCollectorPlacer，工具箱已接管（独立版面板/快捷键已停用，使用工具箱「快捷键设置」页操作）。");
                }
            }
            catch (System.Exception) { }
            return n;
        }

        /// <summary>仍在运行的独立版组件数（0 = 已全部接管/不存在）。供测试与状态展示。</summary>
        internal static int StandaloneEnabledCount()
        {
            int n = 0;
            try
            {
                var infos = Chainloader.PluginInfos;
                if (infos == null) return 0;
                foreach (var kv in infos)
                {
                    var inst = kv.Value != null ? kv.Value.Instance : null;
                    if (inst == null) continue;
                    if (kv.Key == StandaloneGuid || inst.GetType().Assembly.GetName().Name == StandaloneAssembly)
                    {
                        var beh = inst as Behaviour;
                        if (beh != null && beh.enabled) n++;
                    }
                }
            }
            catch (System.Exception) { }
            return n;
        }

        /// <summary>当前数量（读取做下限/上限钳制，兼容旧 cfg 越界值）。</summary>
        internal static int Count
        {
            get
            {
                int v = CountEntry != null ? CountEntry.Value : DefaultCount;
                if (v < MinCount) v = MinCount;
                if (v > MaxCount) v = MaxCount;
                return v;
            }
        }

        /// <summary>UI「快捷键设置」用：读数量原文。</summary>
        internal static string GetCountText()
        {
            return Count.ToString();
        }

        /// <summary>UI「快捷键设置」用：写数量并钳制、写盘。成功返回规范化文本；非法返回 null。</summary>
        internal static string SetCountText(string raw)
        {
            int v;
            if (!int.TryParse(raw, out v)) return null;
            if (v < MinCount) v = MinCount;
            if (v > MaxCount) v = MaxCount;
            if (CountEntry != null) CountEntry.Value = v;
            try { BuildFeatures.SaveQuiet(); } catch (System.Exception) { }
            return v.ToString();
        }

        internal static bool IsPlacing { get { return GasCollectorPlacer.Running; } }
        internal static string StatusText { get { return GasCollectorPlacer.Status; } }

        /// <summary>当前星球是否可摆放（供 UI 状态行提示）。</summary>
        internal static string PlanetHint()
        {
            if (!GameMain.isRunning || DSPGame.IsMenuDemo) return L10n.T("请先进入游戏存档", "Enter a save first");
            PlanetData planet = GameMain.localPlanet;
            if (planet == null || planet.factory == null) return L10n.T("请先降落到一颗星球", "Land on a planet first");
            if (planet.type != EPlanetType.Gas) return L10n.T("仅气态巨星 / 冰巨星可摆放", "Gas/ice giants only");
            return L10n.T("当前星球可摆放", "Current planet eligible");
        }

        /// <summary>每帧推进摆放任务（由 BlueprintOffsetPlugin.Update 调用）。</summary>
        internal static void Tick()
        {
            // 加载顺序兜底：独立版可能晚于工具箱 Awake 加载，或被重新启用；
            // 每 2s 复查一次接管（已接管后此检查极廉价）。
            float now = UnityEngine.Time.unscaledTime;
            if (now >= _nextSuppressCheck) { _nextSuppressCheck = now + 2f; SuppressStandalone(); }
            GasCollectorPlacer.Tick();
        }

        /// <summary>开始摆放（按钮触发）。返回是否成功启动。</summary>
        internal static bool StartPlacement()
        {
            return GasCollectorPlacer.Start(Count);
        }

        /// <summary>取消剩余摆放（已摆好的保留）。</summary>
        internal static void CancelPlacement()
        {
            GasCollectorPlacer.Cancel();
        }
    }
}