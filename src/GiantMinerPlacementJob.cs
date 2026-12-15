using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace DSPBlueprintOffset
{
/// <summary>
/// 大矿机全球自动摆放任务。
/// 主线程分帧状态机（由 Plugin 驱动，每帧预算约 6ms）：
///   收集矿点 → 按矿物类型聚类 → 逐簇执行（刷新障碍 → 网格枚举候选 → 确定性贪心求解 → 原生验证落地）。
///
/// 求解与落地配方与 UXAssist「快速铺设采矿机」一致：
///   - 候选覆盖判定 = MinerComponent.IsTargetVeinInRange 的大矿机版扇形（中心后偏 10m、前 7.75m、侧 6.25m、外接圆半径 10m，200m 球面缩放坐标）
///   - 落地 = BuildTool_Click.CheckBuildConditions 原生权威验证（自动混类型/碰撞/地形/范围检查）
///   - PrebuildData.parameters 偏移 2048 起写矿点 id（游戏原生大矿机参数格式），建成自动接 Miner+Station 组件。
/// </summary>
internal sealed class GiantMinerPlacementJob
{
    // ===== 与游戏原生逻辑一致的常量 =====
    private const int ParamOffset = 2048;   // 大矿机 prebuild.parameters 矿点表偏移（游戏原生）
    // —— 原生 settings 参数区（游戏 ApplyPrebuildParametersToEntity 链路，与蓝图粘贴同一机制）——
    private const int ParamSettingsBase = 320; // settings 记录基址（原生布局：192 仓库×6 + 128 槽位×4）
    private const int ParamSlotEnergy = 320;   // [320] workEnergyPerTick：>0 门控并覆写能量
    private const int ParamSlotPiler = 328;    // [328] pilerCount：>=0 才覆写（-1 = 保留原生默认）
    private const int ParamSlotSpeed = 329;    // [329] MinerComponent.speed：>0 回填（300% = 30000）
    private const int ParamSettingsEnd = 384;  // settings 记录终点（步长 64）
    private const int MinCoverage = 3;      // 每台至少覆盖 3 个矿点
    private const float Scale = 200f;       // 矿机几何的球面→局部缩放
    private const float FanF = 7.75f;       // 扇形前向（MinerComponent.kFanRadius / kMK2FanLength）
    private const float FanS = 6.25f;       // 扇形侧向（MinerComponent.kMK2FanWidth）
    private const float FanMax2 = 100f;     // |d|² ≤ 100（扇形外接圆）
    private const float CenterBack = 10f;   // 圈选中心沿 -forward 偏移
    private const float QueryRadius = 18f;  // 原生 GetVeinsInAreaNonAlloc 查询半径（collector）
    private const float Eps = 1e-3f;
    private const int YawCount = 24;        // 每 15° 一个朝向（用户设定：24 方位，探测量比 36 方位少 1/3）
    private const int YawStep = 360 / YawCount;
    private const int MaxPasses = 24;       // 每簇贪心趟数上限（每趟一台；无 gain≥3 候选时提前收敛）
    private const int EnumPerCall = 512;    // 每次 Advance 一批候选数（整批 Parallel.For 并行判定；LateTick 兜底限帧）
    private const int SolvePerCall = 4096;  // 每次 Advance 打分数（内层 512/片并行）
    private const int CommitPerCall = 3;    // 每次 Advance 落地台数
    private const int MaxCandidatesPerCluster = 6000;
    private const float ClusterLinkDist2 = 30f * 30f; // 同型矿点归为同一簇的连接距离
    private const int MaxWorksetNodes = 128;          // 单簇矿点上限：散点 30m 链接可链成行星级巨簇，必须拆分
    private const int MaxClusterObstacles = 8192;     // 单簇障碍上限：巨簇不再吞全星球碰撞体（安全近似）

    private enum Phase
    {
        FindNodes,        // 收集全星球可见固体矿点 + 已占用标记
        MakeWorksets,     // 按矿物类型聚类
        ClusterGather,    // 当前簇：收集障碍/矿点碰撞盒/混类型矿点
        ClusterEnumerate, // 当前簇：网格枚举候选
        ClusterSolve,     // 当前簇：多趟确定性贪心
        ClusterCommit,    // 当前簇：原生验证 + 落地
        PlaceStations,    // 全部矿机落地后：逐台配套卫星配电站
        GridLink,         // 全部配电站落地后：相邻段超原生连结距离的补中继配电站（建成即自动互联）
        GridRepair,       // 4.4.9 全局电网：建成电力节点后按真实 networkId 查连通，孤岛补中继链直至一张网
    }

    // ===== 数据结构 =====
    private sealed class VeinNode
    {
        public int Id;            // veinPool 下标
        public EVeinType Type;
        public int GroupIndex;    // 原生矿脉组（veinGroups 下标，游戏"XX 个铁矿脉"标注的分组）
        public Vector3 Pos;       // 真实坐标
        public Vector3 SPos;      // pos.normalized * 200（矿机几何缩放坐标）
    }

    private sealed class Workset
    {
        public EVeinType Type;
        public int GroupId;       // 原生矿脉组下标（-1=散点聚合）
        public List<int> Nodes;   // 本簇矿点下标
        public Vector3 Center;    // 簇中心（球面）
        public Vector3 Right, Forward; // 局部平面系
        public float MinX, MaxX, MinY, MaxY; // 局部平面包围盒（含 margin）
        public float Radius;      // 簇粗判半径（含查询半径）
    }

    private sealed class Candidate
    {
        public Vector3 Pos;
        public Quaternion Rot;
        public EVeinType Type;
        public int[] Reach;       // 扇形可达矿点下标
        public float Jitter;      // 贪心抖动（0.65–1.35，确定性）

        public List<int> Buried;     // 扇形罩到的混型矿点下标（Commit 前临时掩埋，簇尾复原）
    }

    // ===== 只读上下文 =====
    private readonly Player _player;
    private readonly PlanetData _planet;
    private readonly PlanetFactory _factory;
    private readonly ItemProto _item;
    private readonly PrefabDesc _desc;
    private readonly ItemProto _stationItem;  // 卫星配电站（null = 自动配电功能关闭）
    private readonly PrefabDesc _stationDesc;
    private readonly float _realRadius;
    private readonly float _kScale;

    // ===== 状态机 =====
    private Phase _phase = Phase.FindNodes;
    private bool _cancelled;
    private bool _finished;
    private string _result;
    // 4.4.9 全局后置电网：DeferGrid=摆完矿机即收尾（电网交给 GlobalPowerGrid 统一算）；
    // GridOnly=不摆矿机、只对全星球既有矿机+油井做「最少配电站覆盖+中继成网」。
    public bool DeferGrid;
    public bool GridOnly;
    private bool _gridConsumersReady;

    // —— 矿点 ——
    private readonly List<VeinNode> _nodes = new List<VeinNode>(1024);
    private readonly Dictionary<int, int> _veinIndexById = new Dictionary<int, int>(1024);
    private bool[] _claimed; // 开局即被占用（已有矿机/预build认领）
    private bool[] _coveredGlobal; // 全局已被本会话矿机/开局矿机覆盖（兜底轮 AddsCoverage 用）
    private const int MaxMinersPerCluster = 1; // 每个矿脉簇最多摆几台大矿机（用户设定：1 台）
    private float _centerLx, _centerLy; // 簇质心（节点平均）局部平面坐标（质心候选用）
    private int _centEnumIdx; // 质心候选枚举进度（0..YawCount）
    private readonly HashSet<int> _failedCand = new HashSet<int>(); // 本簇原生验证已失败的候选下标（兜底轮不重试）

    // —— 聚类 ——
    private readonly List<Workset> _worksets = new List<Workset>(64);
    private int _clusterIdx;
    private Workset _ws;
    private readonly HashSet<int> _typeFilter; // 矿脉类型筛选（EVeinType 的 int 值；null = 不筛选）

    // —— 建造几何 ——
    private GmpBox[] _buildBoxes;         // 大矿机预build碰撞盒（局部）
    private float _footprintRadius;    // 机身粗判半径
    private float _halfDiagonal;       // 主碰撞盒半对角（保护距离用）
    private Vector3[] _landPoints;
    private float _landOffset;
    private readonly List<Vector3> _ejectors = new List<Vector3>(16);

    // —— 当前簇收集 ——
    private readonly List<GmpBox> _clusterObstacles = new List<GmpBox>(256);
    private readonly List<int> _clusterOthers = new List<int>(64);
    private float _clusterR2;
    private int _gatherPhase = -1; // -1=待 BeginCluster, 0=障碍, 1=混类型（已收尾）
    private int _scanI; // phase1 混型矿点扫描游标（phase0 colChunks 扫描已废弃，随缓存化删除 _scanChunk/_scanVisited）
    private List<GmpBox> _planetObstacles; // 全星球 isForBuild 障碍快照（v2.25.14 起只扫一次，全簇共用；colChunks 全量扫描数百万条目×28簇=分钟级假死，已废弃）
    private readonly System.Diagnostics.Stopwatch _callSw = new System.Diagnostics.Stopwatch(); // 单次 Advance 调用内计时（调用内也要掐时间：一次调用跑满 512 候选×36 射线在密地形上能冻结数秒）
    private int _enumBatch = 64; // 枚举自适应批大小：起步 64，按上一批耗时在 32..EnumPerCall 间指数伸缩（构造即重置）

    // —— 枚举 ——
    private readonly List<Candidate> _candidates = new List<Candidate>(4096);
    private float _dw, _dh;
    private int _gridCols, _gridRows, _gridTotal, _enumIdx;
    private int _nodeEnumIdx; // 矿点驱动枚举索引（网格枚举完后的贴矿补充枚举）

    // —— 求解 ——
    private int _clusterBestUnique = -1;
    private int _scanIdx, _bestIdx, _pass;
    private float _bestScore;
    private int[] _clusterBestPicks;

    // —— 落地 ——
    private BuildTool_Click _tool;
    private BuildPreview _preview;
    private bool _toolReady;
    private float _savedBuildArea = -1f;
    private int _commitIdx;
    private int _commitMode;   // 0=贪心解轮 1=兜底轮（剩余候选逐个送原生验证）
    private int _fallbackIdx;
    private int _fallbackPlaced; // 兜底轮额外摆放台数（诊断）
    private int _fallbackCluster; // 本簇兜底轮摆放台数（每簇重置，诊断）
    private int _placed, _coveredTotal, _failed;
    private int _clusterPlaced, _clusterFailed;
    private static readonly bool _diagVerbose = false; // 逐台成功/失败日志（默认关：字符串拼接+文件IO逐候选开销明显，只留 Finish 汇总一条）
    /// <summary>占位盒重叠(条件 34)放宽档位：验证时临时把 buildColliders.ext 乘以该系数（原 ext × 档位值）。</summary>
    private static readonly float[] BcRelaxSteps = { 0.55f, 0.32f };

    // —— 卫星配电站（全球矿机落地后逐台配套；单环探测，距离=最远可用值且不超出供电覆盖半径） ——
    private GmpBox[] _stationBoxes;             // 配电站预build碰撞盒（局部）
    private float _stationFootprint;            // 配电站机身粗判半径
    private Vector3[] _stationLandPoints;
    private float _stationLandOffset;
    private const int StationYawCount = 24;     // 方位角数量（每 15°，用户设定：与主枚举一致不穷举）
    private const float StationDistStep = 3f;   // 距离外推步长
    private const float StationDistMax = 9f;    // 基准最远距离（实际 distMax=min(9+12, powerCoverRadius-1.5)，无覆盖数据时 9）
    private const int StationProbesPerCall = 16; // 每帧最多探测几个点位（原生验证较贵，防卡帧）
    private readonly List<Vector3> _placedPos = new List<Vector3>(64); // 成功落地的矿机位置（配套配电站用）
    private readonly List<Pose> _placedMinerPoses = new List<Pose>(64); // 已落地矿机位姿（配电站 OBB 防穿模用）
    private readonly List<Vector3> _stationDonePos = new List<Vector3>(64); // 已落地配电站位置（防互叠）
    private readonly List<Pose> _stationDonePoses = new List<Pose>(64); // 已落地配电站位姿（OBB 防互叠）
    private int _stationIdx;                    // 当前处理的矿机下标
    private int _stationTry;                    // 当前矿机已尝试的探测点位数（分帧恢复用）
    private int _stationPlaced, _stationFailed;
    private bool _stationFlattened;             // 当前矿机已为配电站铺过一次地基（防无限重试）
    private int _stationFlatWait;               // 配电站垫块铺设后的冷却帧数（等地形碰撞体重建）
    // —— 覆盖共享（4.4.1：配电站覆盖半径 26.5m 远大于矿机间距，一座可罩多台矿机；不再每台各摆一座） ——
    private bool[] _minerCovered;               // 每台已落地矿机是否已被某座配电站覆盖（覆盖半径内）
    private float _stationCoverR;               // 配电站供电覆盖半径（PrefabDesc.powerCoverRadius，实测 26.5m）
    private List<Vector3> _stationCandidates;   // 当前矿机的配电站候选落点（按「能罩最多未覆盖矿机」降序：矿机对中点优先，环形兜底）
    private int _stationSkippedCovered;         // 因已被覆盖而跳过的矿机数（诊断：省下的配电站）

    // —— 电网中继（配电站间自动补中继成网；游戏在节点建成时自动连结连结距离内的节点，无需显式接线） ——
    private readonly bool _gridRelay;            // cfg「矿机间电网中继」
    private readonly List<Vector3> _stationPosList = new List<Vector3>(64); // 已落地配电站位置（球面，含矿机旁各一座）
    private const float GridMargin = 0.98f;      // 连结距离安全系数（4.4.7 放宽迭代最优：0.88→0.98，reach=53.5×0.98=52.4m，弦长≈52.3m，留 ~1.2m 余量抗摆放偏移）。
                                                 // 实测 0.98/0.99/1.00 同为最少配电站且 1 网，1.01 断链；0.88 的「双侧外推 6m 仍≤53.5」是 worst-case 保证，0.98 依赖实际偏移较小（平坦地形成立）。
    private const int GridProbesPerCall = 12;    // 每帧探测预算（原生验证较贵）
    private List<Vector3> _gridWalk;             // MST 逐段展开的中继航点（球面坐标）
    private int _gridWalkIdx;                    // 当前航点下标
    private int _gridTry;                        // 当前航点已尝试的探测数
    private bool _gridInit;                      // 航点已生成
    private int _relayPlaced, _relayFailed;      // 统计
    private readonly List<int> _powerPrebuildIds = new List<int>(); // 4.4.6 本工程配电站+中继虚影id，收尾自动建成连网
    private List<int> _gridWalkRef;              // 每个航点所属树边的起点节点下标（桥面高度基准，指向 _gridNodePos）
    private List<Vector3> _gridNodePos;          // 4.4.5：新配电站 + 既有电力节点（油井感应塔/既有配电站）合并表，供航点取桥面高度
    private bool _gridFlattened;                 // 当前航点已铺过一次地基（防无限重试）
    private int _gridFlatWait;                   // 中继垫块铺设后的冷却帧数（等地形碰撞体重建）
    private int _gridFlatOk, _gridFlatNoSand, _gridFlatNoTech; // 电网中继自动铺地基统计
    // 4.4.9 全局电网连通修复：建成电力节点后按真实 networkId 查连通分量，孤岛补中继链直至一张网
    private int _repairIter;                     // 已修复轮数（防死循环）
    private int _repairWait;                     // 建成后等待电力网计算的冷却帧
    private int _repairState;                    // 0=刚建成待冷却 1=已冷却待查连通
    private int _repairAdded;                    // 修复额外补的中继数
    private const int RepairMaxIter = 24;        // 最多修复轮（每轮连通若干孤岛）
    internal static string LastRepairDiag = "(未运行)";   // 诊断：最近一次修复的分量/补链情况（测试钩子读）
    private Vector3[] _flattenPoints;            // 整平刷子网格点缓存（电网中继自动铺地基）
    private int[] _flattenIndices;
    private const int FlattenBrush = 10;                 // 刷子尺寸 10 → 半径 ≈9.91m（原生地基同款）
    private const float FlattenRadiusFactor = 0.990946f; // 原生 ExecuteBrushAction 同款系数

    // —— 混型矿点临时掩埋（UXAssist AllowVeinReform 同机制：Commit 前下埋绕过原生混型检查，簇尾复原） ——
    private const float BuryDepth = 50f; // 掩埋深度 = realRadius - 50（UXAssist 同款）
    private readonly HashSet<int> _buriedNow = new HashSet<int>();                          // 本簇已掩埋矿点下标（去重）
    private readonly Dictionary<int, Vector3> _buriedOrigin = new Dictionary<int, Vector3>(); // 下标 → 原始位置
    private readonly List<int> _buriedPending = new List<int>();                            // 复原队列
    private int _buryCount;    // 累计掩埋点数（诊断）
    private int _buryCluster;  // 本簇掩埋点数（每簇重置，诊断）

    // —— 诊断 ——
    private int _rejFan, _rejMixed, _rejRestrict, _rejObstacle, _rejGround;
    private int _skipCovered;                     // 整簇矿点已被已有矿机覆盖而跳过的簇数（诊断）

    // ===== 并行求解（System.Threading.Tasks.Parallel.For）=====
    // 候选判定流水线：①扇形计数 ②混型标记 ③保护区 ④绑盒 ⑤SAT 粗测 全是纯数学；
    // ⑥地形/水面射线在 Unity 2020.2+（DSP=2022）允许工作线程查询。
    // 批量期间 _ws/_clusterObstacles/_clusterOthers/_claimed/_buriedNow/_nodes 只读、
    // 写入全部落在本线程独有的 per-index 缓冲 → 无锁并行；Parallel.For 期间主线程阻塞等待，
    // 不与游戏模拟并发，Physics 查询无写入竞争。任一线程异常 → 整批串行重跑（结果与旧串行实现一致）。
    internal static bool ParallelEnable = true;   // 候选判定/打分并行总开关（运行期可关）
    private static bool _parallelPhysics = true;  // 射线并行能力；不支持时永久降级（verdict=5 挂起，主线程补查）
    private struct ProbeReq { public float X, Y; public int Yaw; }
    private readonly ProbeReq[] _probeReq = new ProbeReq[EnumPerCall];
    private readonly byte[] _probeVerdict = new byte[EnumPerCall]; // 0=通过 1=扇形不足 2=保护区 3=压建筑 4=地形 5=射线待主线程补
    private readonly Vector3[] _probePos = new Vector3[EnumPerCall];
    private readonly Quaternion[] _probeRot = new Quaternion[EnumPerCall];
    private readonly int[][] _probeReach = new int[EnumPerCall][];
    private readonly List<int>[] _probeBuried = new List<int>[EnumPerCall];
    private readonly float[] _probeJitter = new float[EnumPerCall];
    private int _nodeCur = -1;                    // 矿点驱动阶段的待产矿点（每点产 3 方位，跨批续）
    private int _nodeK;
    private bool _physicsError;                   // 本批内任一线程射线异常 → 整批降级串行重跑
    private float[] _scores;                      // 打分并行缓冲（每簇 StartSolve 分配）
    private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
    private long _clusterStartMs;                 // 当前簇开始时刻（诊断：逐簇耗时）
    private readonly List<string> _diag = new List<string>(64);    private readonly Dictionary<int, int> _condFails = new Dictionary<int, int>(16); // 提交失败时 preview.condition 分布
    private readonly Dictionary<int, int> _condFailsCluster = new Dictionary<int, int>(16); // 本簇条件失败分布（诊断）

    private string CondFailStr()
    {
        if (_condFailsCluster.Count == 0) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var kv in _condFailsCluster) sb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value);
        return sb.ToString();
    }

    // —— 科技锁定 → 只摆虚影 ——（没科技/没料都不建实体）
    private readonly bool _ghostOnlyMiner;   // 大矿机科技未解锁 → 跳过扣料，itemRequired 恒为 1
    private readonly bool _ghostOnlyStation; // 卫星配电站科技未解锁 → 同上

    public bool IsFinished => _finished;
    public string Result => _result ?? string.Empty;
    public bool PlacementSucceeded => _placed > 0;

    public GiantMinerPlacementJob(Player player, PlanetData planet, ItemProto item, ItemProto stationItem = null, HashSet<int> typeFilter = null, bool gridRelay = true, bool gridOnly = false)
    {
        GridOnly = gridOnly; // 必须在构造体内 if(GridOnly) 之前置位：对象初始化器在构造后才赋值，会让 GridOnly 分支失效、误初始化矿机几何并走摆矿机流程
        _player = player;
        _planet = planet;
        _factory = planet.factory;
        _item = item;
        _desc = item.prefabDesc;
        _stationItem = stationItem;
        _stationDesc = stationItem != null ? stationItem.prefabDesc : null;
        _typeFilter = typeFilter; // 矿脉类型筛选（Alt+T 窗口选择；null = 全部类型）
        _gridRelay = gridRelay;   // 配电站间自动补中继成网（依赖配电站先行落地）
        // 科技未解锁 → 只摆虚影：不扣料、itemRequired=1，解锁补料后由施工系统续建（对齐原版蓝图行为）
        GameHistoryData hist = GameMain.history;
        _ghostOnlyMiner = hist == null || !hist.ItemUnlocked(item.ID);
        _ghostOnlyStation = stationItem != null && (hist == null || !hist.ItemUnlocked(stationItem.ID));
        _realRadius = planet.realRadius;
        _kScale = Scale / _realRadius;
        if (GridOnly)
        {
            // 全局电网模式：不摆矿机，跳过矿机几何/保护器初始化，直接进配电站覆盖阶段。
            InitStationGeometry();
            _phase = Phase.PlaceStations;
            return;
        }
        InitBuildGeometry();
        InitProtectors();
        InitStationGeometry();
    }

    // ===== 驱动入口：每次调用推进一个协作分块；返回 true 表示任务结束 =====
    public bool Advance()
    {
        if (_finished) return true;
        try
        {
            Phase before = _phase;
            _callSw.Restart();
            switch (_phase)
            {
                case Phase.FindNodes: DoFindNodes(); break;
                case Phase.MakeWorksets: DoMakeWorksets(); break;
                case Phase.ClusterGather: DoClusterGather(); break;
                case Phase.ClusterEnumerate: DoClusterEnumerate(); break;
                case Phase.ClusterSolve: DoClusterSolve(); break;
                case Phase.ClusterCommit: DoClusterCommit(); break;
                case Phase.PlaceStations: DoPlaceStations(); break;
                case Phase.GridLink: DoGridLink(); break;
                case Phase.GridRepair: DoGridRepair(); break;
                default: Finish(); break;
            }
            if (_phase != before) // 阶段切换诊断：定位单簇耗时分布
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[阶段] {before}→{_phase} @ {_sw.ElapsedMilliseconds}ms 簇{_clusterIdx}/{_worksets.Count}");
            else if (_callSw.ElapsedMilliseconds > 200) // 慢调用探针：单次 Advance 超时 200ms 说明有未分块的耗时段，直接报出位置
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[慢调用] {before} 耗时={_callSw.ElapsedMilliseconds}ms 簇{_clusterIdx}/{_worksets.Count} gatherPhase={_gatherPhase} 候选={_candidates.Count} 障碍={_clusterObstacles.Count}");
        }
        catch (Exception ex)
        {
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("布局任务异常: " + ex);
            CleanupTool();
            RestoreBuriedVeins(); // 异常终止也必须把临时掩埋的混型矿点搬回原位（否则永久埋没且随存档持久化）
            _result = DSPBlueprintOffset.L10n.T("大矿机布局发生异常: ", "Giant miner layout error: ") + ex.Message;
            _finished = true;
        }
        return _finished;
    }

    /// <summary>外部强制中止（会话切换/读档等）：复原全部临时状态后标记结束。</summary>
    internal void Abort()
    {
        if (_finished) return;
        _cancelled = true;
        CleanupTool();
        RestoreBuriedVeins();
        _result = DSPBlueprintOffset.L10n.T("大矿机布局已中止", "Giant miner layout aborted");
        _finished = true;
    }

    /// <summary>任务绑定的星球（Plugin 会话守卫用：切换星球后中止旧任务）。</summary>
    internal PlanetData Planet => _planet;
    internal int ClusterIdx => _clusterIdx;     // 当前进度（诊断/气泡刷新）
    internal int WorksetCount => _worksets != null ? _worksets.Count : 0;
    internal int PlacedCount => _placed;
    internal string PhaseName => _phase.ToString();
    internal long ClusterElapsedMs => _sw.ElapsedMilliseconds - _clusterStartMs;

    public void Cancel()
    {
        if (_finished) return;
        _cancelled = true;
        if (_phase != Phase.ClusterCommit) Finish(); // 落地阶段不打断（保留已摆好的）
    }

    // ===== 阶段 1：收集矿点 =====
    private void DoFindNodes()
    {
        var vp = _factory.veinPool;
        float visibleMin = _realRadius - 40f; // 与 UXAssist 一致：pos.magnitude < realRadius-40 视为已掩埋
        for (int id = 1; id < vp.Length; id++)
        {
            var v = vp[id];
            if (v.id != id || v.type == EVeinType.Oil) continue; // 只按矿脉本身计（用户设定：不按储量筛）
            if (_typeFilter != null && !_typeFilter.Contains((int)v.type)) continue; // Alt+T 类型筛选：未勾选的类型直接剔除
            if (v.pos.magnitude < visibleMin) continue; // 已掩埋的矿点不参与
            var node = new VeinNode
            {
                Id = id,
                Type = v.type,
                GroupIndex = v.groupIndex,
                Pos = v.pos,
                SPos = v.pos.normalized * Scale,
            };
            _veinIndexById[id] = _nodes.Count;
            _nodes.Add(node);
        }
        if (_nodes.Count == 0)
        {
            _result = DSPBlueprintOffset.L10n.T("当前星球没有可开采的固体矿脉",
                "No mineable solid veins on this planet");
            Finish();
            return;
        }

        // 已被占用矿点：在采的矿机（minerCount>0）+ 未完成的矿机预build（parameters 中的矿点）
        _claimed = new bool[_nodes.Count];
        _coveredGlobal = new bool[_nodes.Count];
        _coveredTotal = 0; // 全局累计：整个摆放会话只清零这一次（原误写在每台落地处，导致汇总只剩最后一台的数量）
        for (int id = 1; id < vp.Length; id++)
        {
            var v = vp[id];
            if (v.id == id && v.minerCount > 0 && _veinIndexById.TryGetValue(id, out int idx))
            {
                _claimed[idx] = true;
                _coveredGlobal[idx] = true; // 已有矿机的点视为已覆盖
            }
        }
        var pbPool = _factory.prebuildPool;
        var descCache = new Dictionary<int, PrefabDesc>();
        for (int i = 1; i < pbPool.Length; i++)
        {
            var pb = pbPool[i];
            if (pb.protoId <= 0 || pb.parameters == null) continue;
            if (!descCache.TryGetValue(pb.protoId, out var d))
            {
                var proto = LDB.items.Select(pb.protoId); // prebuild.protoId 即物品 id
                d = proto != null ? proto.prefabDesc : null;
                descCache[pb.protoId] = d;
            }
            if (d == null || !d.veinMiner) continue;
            int off = d.isVeinCollector ? ParamOffset : 0; // 大矿机矿点表从 2048 起
            int cnt = pb.paramCount - off;
            for (int k = 0; k < cnt && off + k < pb.parameters.Length; k++)
            {
                int vid = pb.parameters[off + k];
                if (vid > 0 && _veinIndexById.TryGetValue(vid, out int idx))
                {
                    _claimed[idx] = true;
                    _coveredGlobal[idx] = true;
                }
            }
        }
        _phase = Phase.MakeWorksets;
    }

    // ===== 阶段 2：按原生矿脉组建工作集（游戏"XX 个铁矿脉"标注的分组） =====
    private void DoMakeWorksets()
    {
        var vgs = _factory.veinGroups;
        int vgLen = vgs != null ? vgs.Length : 0;

        // 主分组：groupIndex 直接分桶（同组=游戏标注的一个矿脉簇）
        var byGroup = new Dictionary<int, List<int>>();
        var loose = new List<int>(); // groupIndex 无效的散点 → 30m 近邻聚合兜底
        for (int i = 0; i < _nodes.Count; i++)
        {
            int g = _nodes[i].GroupIndex;
            if (g >= 1 && g < vgLen) // 原生 1-based：0 = 无组（被拆组的散矿），走散点聚合兜底
            {
                if (!byGroup.TryGetValue(g, out var list)) { list = new List<int>(); byGroup[g] = list; }
                list.Add(i);
            }
            else loose.Add(i);
        }

        // margin 是实米：CenterBack(10 缩放米) 与覆盖半径(√100=10 缩放米) 都要 ×_kScale 换算到实米
        float margin = (CenterBack + Mathf.Sqrt(FanMax2)) * _kScale + 2f;

        foreach (var kv in byGroup)
        {
            AddWorksetsSplit(kv.Value, _nodes[kv.Value[0]].Type, kv.Key, margin);
        }

        if (loose.Count > 0)
        {
            var byType = new Dictionary<EVeinType, List<int>>();
            for (int i = 0; i < loose.Count; i++)
            {
                var t = _nodes[loose[i]].Type;
                if (!byType.TryGetValue(t, out var list)) { list = new List<int>(); byType[t] = list; }
                list.Add(loose[i]);
            }
            foreach (var kv in byType)
            {
                var idxs = kv.Value;
                int n = idxs.Count;
                var parent = new int[n];
                for (int i = 0; i < n; i++) parent[i] = i;

                int Find(int x)
                {
                    while (parent[x] != x)
                    {
                        parent[x] = parent[parent[x]];
                        x = parent[x];
                    }
                    return x;
                }

                for (int a = 0; a < n; a++)
                {
                    for (int b = a + 1; b < n; b++)
                    {
                        if ((_nodes[idxs[a]].Pos - _nodes[idxs[b]].Pos).sqrMagnitude <= ClusterLinkDist2)
                        {
                            int ra = Find(a), rb = Find(b);
                            if (ra != rb) parent[rb] = ra;
                        }
                    }
                }

                var clusters = new Dictionary<int, List<int>>();
                for (int i = 0; i < n; i++)
                {
                    int r = Find(i);
                    if (!clusters.TryGetValue(r, out var cl)) { cl = new List<int>(); clusters[r] = cl; }
                    cl.Add(idxs[i]);
                }

                foreach (var cl in clusters.Values) AddWorksetsSplit(cl, kv.Key, -1, margin);
            }
        }

        // 大簇优先
        _worksets.Sort((a, b) => b.Nodes.Count.CompareTo(a.Nodes.Count));
        _clusterIdx = 0;
        _gatherPhase = -1;
        if (_worksets.Count == 0)
        {
            Finish();
        }
        else
        {
            // 进簇即提示：不等第一簇跑完才报进度（反馈延迟）
            DSPBlueprintOffset.GiantMinerPlacerFeature.ShowTip("[GM] " + DSPBlueprintOffset.L10n.T(
                "规划中 1/" + _worksets.Count + " 簇，已摆 0 台…",
                "Planning 1/" + _worksets.Count + " clusters, 0 placed…"));
            _phase = Phase.ClusterGather;
        }
    }

    /// <summary>超 MaxWorksetNodes 的簇拆成多个工作集，防行星级巨簇拖死枚举/碰撞收集。</summary>
    private void AddWorksetsSplit(List<int> cl, EVeinType type, int gid, float margin)
    {
        for (int s = 0; s < cl.Count; s += MaxWorksetNodes)
        {
            int cnt = Math.Min(MaxWorksetNodes, cl.Count - s);
            AddWorkset(cnt == cl.Count ? cl : cl.GetRange(s, cnt), type, gid, margin);
        }
    }

    // 用一组矿点下标构造工作集（局部平面系 + 包围盒 + 粗判半径）
    private void AddWorkset(List<int> cl, EVeinType type, int gid, float margin)
    {
        Vector3 sum = Vector3.zero;
        float maxDist = 0f;
        float minx = float.MaxValue, maxx = float.MinValue;
        float miny = float.MaxValue, maxy = float.MinValue;
        foreach (int ni in cl) sum += _nodes[ni].Pos.normalized;
        Vector3 dir = sum.sqrMagnitude > 1e-8f ? sum.normalized : _nodes[cl[0]].Pos.normalized;
        Vector3 center = dir * _realRadius;
        Quaternion q = Maths.SphericalRotation(center, 0f);
        Vector3 right = q * Vector3.right;
        Vector3 fwd = q * Vector3.forward;
        foreach (int ni in cl)
        {
            Vector3 p = _nodes[ni].Pos - center;
            float ux = Vector3.Dot(p, right);
            float uy = Vector3.Dot(p, fwd);
            if (ux < minx) minx = ux;
            if (ux > maxx) maxx = ux;
            if (uy < miny) miny = uy;
            if (uy > maxy) maxy = uy;
            float d = p.magnitude;
            if (d > maxDist) maxDist = d;
        }
        _worksets.Add(new Workset
        {
            Type = type,
            GroupId = gid,
            Nodes = cl,
            Center = center,
            Right = right,
            Forward = fwd,
            MinX = minx - margin,
            MaxX = maxx + margin,
            MinY = miny - margin,
            MaxY = maxy + margin,
            Radius = maxDist + margin + QueryRadius + 4f,
        });
    }

    // ===== 阶段 3：当前簇收集（障碍/矿点盒/混类型矿点） =====
    private void BeginCluster()
    {
        _clusterStartMs = _sw.ElapsedMilliseconds;
        _ws = _worksets[_clusterIdx];
        _clusterObstacles.Clear();
        _clusterOthers.Clear();
        _candidates.Clear();
        _clusterBestPicks = null;
        _clusterBestUnique = -1;
        _clusterR2 = _ws.Radius * _ws.Radius;
        if (float.IsNaN(_clusterR2) || float.IsInfinity(_clusterR2))
        {
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[异常簇] 簇{_clusterIdx} 半径异常 R={_ws.Radius} 矿点={_ws.Nodes.Count}（按 50m 兜底）");
            _ws.Radius = 50f;
            _clusterR2 = 50f * 50f;
        }
        DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[簇开始] #{_clusterIdx}/{_worksets.Count} 矿点={_ws.Nodes.Count} 半径={_ws.Radius:F1}m 中心=({_ws.Center.x:F0},{_ws.Center.y:F0},{_ws.Center.z:F0})");
        _rejFan = _rejMixed = _rejRestrict = _rejObstacle = _rejGround = 0;
        _clusterPlaced = _clusterFailed = 0;
        _scanI = 0;
        _gatherPhase = 0;
    }

    private void DoClusterGather()
    {
        if (_gatherPhase < 0) BeginCluster();

        if (_gatherPhase == 0)
        {
            // 障碍：全部 isForBuild 碰撞体（含建筑），限制在本簇半径内。
            // v2.25.14：不再逐簇重扫全星球 colChunks（数百万条目×28 簇=分钟级假死，草原-2号星实测 26s 扫不完一簇），
            // 改为从 nearColliderLogic.colliderObjs（游戏注册的实际交互碰撞体，量级=真实建筑数）一次性快照，全簇共用。
            // 已知取舍：快照不含本会话摆放期间新建的建筑（原生 CheckBuildConditions 仍是权威，硬重叠必拒）。
            if (_planetObstacles == null)
            {
                var objs = GmpCompat.GetColliderObjs(_planet.physics.nearColliderLogic); // colliderObjs 为 private：走反射
                _planetObstacles = new List<GmpBox>();
                if (objs != null)
                {
                    foreach (var kv in objs)
                    {
                        var cd = _planet.physics.GetColliderData(kv.Key); // ColliderObject 只有 id/collider：用公开 API 反查 ColliderData
                        if (cd.idType == 0 || !cd.isForBuild) continue;
                        _planetObstacles.Add(GmpBox.FromColliderData(cd));
                    }
                }
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[障碍缓存] 全星球 isForBuild={_planetObstacles.Count}（注册总数={(objs != null ? objs.Count : 0)}）");
            }
            for (int i = 0; i < _planetObstacles.Count && _clusterObstacles.Count < MaxClusterObstacles; i++)
            {
                var ob = _planetObstacles[i];
                if ((ob.Center - _ws.Center).sqrMagnitude <= _clusterR2) _clusterObstacles.Add(ob);
            }
            _gatherPhase = 1;
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[簇收集0完] 簇{_clusterIdx} 障碍={_clusterObstacles.Count} 缓存={_planetObstacles.Count}");
            return;
        }

        if (_gatherPhase == 1)
        {
            // 混类型矿点：出现在候选扇形内原生必然判类型冲突，直接淘汰
            while (_scanI < _nodes.Count)
            {
                int ni = _scanI++;
                var node = _nodes[ni];
                if (node.Type != _ws.Type && (node.Pos - _ws.Center).sqrMagnitude <= _clusterR2)
                    _clusterOthers.Add(ni);
            }

            InitGrid();
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[簇收集完] 簇{_clusterIdx} 混型={_clusterOthers.Count} 网格候选={_gridTotal} 耗时={_sw.ElapsedMilliseconds - _clusterStartMs}ms");
            _phase = Phase.ClusterEnumerate;
        }
    }

    // ===== 阶段 4：网格枚举候选 =====
    private void InitGrid()
    {
        float w = Mathf.Max(1f, _ws.MaxX - _ws.MinX);
        float h = Mathf.Max(1f, _ws.MaxY - _ws.MinY);
        float step = Mathf.Max(2.5f, Mathf.Sqrt(w * h / 1200f));
        int cols = Mathf.Max(1, Mathf.CeilToInt(w / step));
        int rows = Mathf.Max(1, Mathf.CeilToInt(h / step));
        if (cols * rows * YawCount > MaxCandidatesPerCluster)
        {
            float f = Mathf.Sqrt((float)(cols * rows * YawCount) / MaxCandidatesPerCluster);
            step *= f;
            cols = Mathf.Max(1, Mathf.CeilToInt(w / step));
            rows = Mathf.Max(1, Mathf.CeilToInt(h / step));
        }
        _dw = w / cols;
        _dh = h / rows;
        _gridCols = cols;
        _gridRows = rows;
        _gridTotal = cols * rows * YawCount;
        _enumIdx = 0;
        _nodeEnumIdx = 0;
        _centEnumIdx = 0;
        // 簇质心（节点平均局部平面坐标）——用户要求机身对准矿脉白点摆放
        // 注意：必须用实坐标 Pos 与 Center 同系相减（SPos 是 200 缩放域，与实半径 Center 混用会按 200/R 缩放错位）
        float sx = 0f, sy = 0f;
        for (int i = 0; i < _ws.Nodes.Count; i++)
        {
            Vector3 d = _nodes[_ws.Nodes[i]].Pos - _ws.Center;
            sx += Vector3.Dot(d, _ws.Right);
            sy += Vector3.Dot(d, _ws.Forward);
        }
        _centerLx = sx / _ws.Nodes.Count;
        _centerLy = sy / _ws.Nodes.Count;
    }

    private void DoClusterEnumerate()
    {
        // 簇内矿点已全部被已有矿机覆盖（重复按 Alt+T / 上轮已摆）→ 整簇跳过，避免叠加摆放
        bool anyFree = false;
        var wsNodes = _ws.Nodes;
        for (int i = 0; i < wsNodes.Count; i++)
            if (!_coveredGlobal[wsNodes[i]]) { anyFree = true; break; }
        if (!anyFree)
        {
            _skipCovered++; // 整簇已被已有矿机覆盖，防重复摆放跳过
            NextCluster();
            return;
        }
        int n = 0;
        while (n < _enumBatch && NextProbeReq(out ProbeReq req)) _probeReq[n++] = req;
        if (n == 0)
        {
            _phase = Phase.ClusterSolve;
            StartSolve();
            return;
        }
        long batchBefore = _callSw.ElapsedMilliseconds;
        RunProbeBatch(n);

        // 自适应批大小：固定 512 时密地形单批（512×36 物理查询）远超调用预算，而掐表只在整批
        // 结束后才发生 → 单帧尖峰失控（密地形冻结数秒的根因）。按上一批耗时调下一批：
        // 目标 ≈3ms/批，超标 6ms 缩批 ×3/8、≤1ms 增批 ×2，下限 32；串行物理降级路径同样受益。
        long dt = _callSw.ElapsedMilliseconds - batchBefore;
        if (dt >= 6 && _enumBatch > 32) _enumBatch = Math.Max(32, _enumBatch * 3 / 8);
        else if (dt <= 1 && _enumBatch < EnumPerCall) _enumBatch = Math.Min(EnumPerCall, _enumBatch * 2);

        if (_callSw.ElapsedMilliseconds >= 10) return; // 调用内时间预算：批间掐表，枚举游标可跨帧恢复（LateTick 兜底限帧）
    }

    /// <summary>按旧串行枚举的顺序产出下一候选请求（质心圈×方位 → 网格×朝向 → 矿点驱动三方位），跨批续游标。</summary>
    private bool NextProbeReq(out ProbeReq req)
    {
        if (_centEnumIdx < YawCount)
        {
            // 第一遍：覆盖矩形中心对准簇质心（白点位置）× 24 方位——机身绕质心一圈、朝向质心
            int yawIdx = _centEnumIdx++;
            float dirAng = yawIdx * YawStep * Mathf.Deg2Rad;
            float dx = Mathf.Sin(dirAng);
            float dy = Mathf.Cos(dirAng);
            req = new ProbeReq
            {
                X = _centerLx + dx * CenterBack,
                Y = _centerLy + dy * CenterBack,
                Yaw = Mathf.RoundToInt(Mathf.Repeat(yawIdx * YawStep + 180f, 360f)),
            };
            return true;
        }
        if (_enumIdx < _gridTotal)
        {
            // 第二遍：网格 × 朝向
            int p = _enumIdx++;
            int yawIdx = p % YawCount;
            int pt = p / YawCount;
            int gx = pt % _gridCols;
            int gy = pt / _gridCols;
            req = new ProbeReq
            {
                X = _ws.MinX + (gx + 0.5f) * _dw,
                Y = _ws.MinY + (gy + 0.5f) * _dh,
                Yaw = yawIdx * YawStep,
            };
            return true;
        }
        if (_nodeCur < 0 && _nodeEnumIdx < _ws.Nodes.Count)
        {
            // 第三遍：矿点驱动——覆盖中心(机身背面 -forward*10)对准每个矿点，每点 3 个方位（-30°/0°/+30°）
            _nodeCur = _ws.Nodes[_nodeEnumIdx++];
            _nodeK = 0;
        }
        if (_nodeCur >= 0)
        {
            var node = _nodes[_nodeCur];
            Vector3 d = node.Pos - _ws.Center; // 实坐标（与 Center 同系）
            float lx0 = Vector3.Dot(d, _ws.Right);
            float ly0 = Vector3.Dot(d, _ws.Forward);
            float mag = Mathf.Sqrt(lx0 * lx0 + ly0 * ly0);
            float ux = mag > 0.01f ? lx0 / mag : 0f;
            float uy = mag > 0.01f ? ly0 / mag : 1f;
            float a = (_nodeK - 1) * 30f * Mathf.Deg2Rad;
            float dx = ux * Mathf.Cos(a) - uy * Mathf.Sin(a);
            float dy = ux * Mathf.Sin(a) + uy * Mathf.Cos(a);
            req = new ProbeReq
            {
                X = lx0 + dx * CenterBack,
                Y = ly0 + dy * CenterBack,
                Yaw = Mathf.RoundToInt(Mathf.Repeat(Mathf.Atan2(dx, dy) * Mathf.Rad2Deg + 180f, 360f)),
            };
            if (++_nodeK >= 3) _nodeCur = -1;
            return true;
        }
        req = default(ProbeReq);
        return false;
    }

    /// <summary>并行判定一批候选：线程内纯判定（含物理查询），主线程按批序统计淘汰并记录幸存者。</summary>
    private void RunProbeBatch(int n)
    {
        if (ParallelEnable)
        {
            _physicsError = false;
            bool batchOk = true;
            try
            {
                Parallel.For(0, n, i =>
                {
                    try { ProbeMath(i); }
                    catch { _probeVerdict[i] = 4; _physicsError = true; } // 单迭代失败 → 整批降级重跑
                });
            }
            catch (Exception)
            {
                batchOk = false; // 线程框架层异常（罕见）→ 本批串行重算
            }
            if (_physicsError && _parallelPhysics)
            {
                _parallelPhysics = false; // 物理查询不支持多线程（旧 Unity 运行时）→ 永久降级
                BlueprintOffsetPlugin.LogToolbox("[大矿机摆放] 多线程物理查询不可用，永久降级为串行射线");
            }
            if (!batchOk || _physicsError)
            {
                for (int i = 0; i < n; i++) ProbeMath(i); // 整批串行重跑（判定以串行为准，与旧实现一致）
            }
        }
        else
        {
            for (int i = 0; i < n; i++) ProbeMath(i);
        }

        // 主线程收尾：按批序统计淘汰 + 补挂起的射线 + 记录幸存者（顺序与旧串行实现一致）
        for (int i = 0; i < n; i++)
        {
            switch (_probeVerdict[i])
            {
                case 1: _rejFan++; break;
                case 2: _rejRestrict++; break;
                case 3: _rejObstacle++; break;
                case 4: _rejGround++; break;
                case 5: // 射线并行不可用：主线程补查
                    if (!HasGround(_probePos[i], _probeRot[i])) { _rejGround++; break; }
                    RecordCandidate(i);
                    break;
                default:
                    RecordCandidate(i);
                    break;
            }
        }
    }

    private void RecordCandidate(int i)
    {
        _candidates.Add(new Candidate
        {
            Pos = _probePos[i],
            Rot = _probeRot[i],
            Type = _ws.Type,
            Reach = _probeReach[i],
            Jitter = _probeJitter[i],
            Buried = _probeBuried[i],
        });
    }

    /// <summary>候选判定流水线（可在工作线程执行）：扇形计数 → 混型标记 → 保护区 → SAT → 地形/水面射线。
    /// 判定写入 _probeVerdict[i]；射线段在 _parallelPhysics=false 时挂起（verdict=5）由主线程补查。</summary>
    private void ProbeMath(int i)
    {
        _probeVerdict[i] = 1;
        _probeBuried[i] = null;
        ProbeReq r = _probeReq[i];
        float x = r.X, y = r.Y;
        int yawDeg = r.Yaw;
        Vector3 pos = (_ws.Center + _ws.Right * x + _ws.Forward * y).normalized * _realRadius;
        Vector3 up = pos.normalized;
        Quaternion rot = Quaternion.LookRotation(Quaternion.AngleAxis(yawDeg, up) * _ws.Forward, up);
        Vector3 fS = rot * Vector3.forward;
        Vector3 rS = rot * Vector3.right;
        Vector3 sc = pos.normalized * Scale - fS * CenterBack; // 圈选中心（先缩放到 200 再后偏，与原生 IsTargetVeinInRange 一致）

        // 1) 扇形可达矿点计数（廉价检查优先）
        int count = 0;
        var nodes = _ws.Nodes;
        for (int k = 0; k < nodes.Count; k++)
            if (InFan(_nodes[nodes[k]].SPos, sc, fS, rS)) count++;
        if (count < MinCoverage) return; // verdict=1

        // 2) 混类型矿点落在扇形内 → 记录为待掩埋点（已认领/已掩埋的点不动）
        List<int> buried = null;
        for (int k = 0; k < _clusterOthers.Count; k++)
        {
            int oi = _clusterOthers[k];
            if (_claimed[oi] || _buriedNow.Contains(oi)) continue;
            if (InFan(_nodes[oi].SPos, sc, fS, rS))
            {
                if (buried == null) buried = new List<int>(4);
                buried.Add(oi);
            }
        }

        // 3) 电弧弹射器保护区
        if (Restricted(pos)) { _probeVerdict[i] = 2; return; }

        // 4) 机身碰撞盒绑定到候选位姿
        int bn = _buildBoxes.Length;
        var world = new GmpBox[bn];
        for (int b = 0; b < bn; b++) world[b] = _buildBoxes[b].BindToPose(new Pose(pos, rot));

        // 5) SAT：建筑障碍（原生只查 isForBuild 建筑碰撞体；矿点不算障碍）
        for (int k = 0; k < _clusterObstacles.Count; k++)
        {
            var ob = _clusterObstacles[k];
            if ((ob.Center - pos).sqrMagnitude > BroadphaseR2(ob)) continue;
            for (int b = 0; b < bn; b++)
                if (GmpGeometry.ObbObb(world[b], ob)) { _probeVerdict[i] = 3; return; }
        }

        // 6) 地面（地形高差 + 水面）。不达标直接淘汰（已移除自动地基/整平功能）。
        if (_parallelPhysics)
        {
            if (!HasGround(pos, rot)) { _probeVerdict[i] = 4; return; }
        }
        else
        {
            // 射线并行不可用：挂起判定，位置/朝向与通过项一起存好，由主线程补查（verdict=5）
            _probePos[i] = pos;
            _probeRot[i] = rot;
            _probeReach[i] = BuildReach(nodes, sc, fS, rS, count);
            _probeJitter[i] = JitterOf(pos, yawDeg);
            _probeBuried[i] = buried;
            _probeVerdict[i] = 5;
            return;
        }

        // 7) 通过 → 存结果
        _probePos[i] = pos;
        _probeRot[i] = rot;
        _probeReach[i] = BuildReach(nodes, sc, fS, rS, count);
        _probeJitter[i] = JitterOf(pos, yawDeg);
        _probeBuried[i] = buried;
        _probeVerdict[i] = 0;
    }

    private int[] BuildReach(List<int> nodes, Vector3 sc, Vector3 fS, Vector3 rS, int count)
    {
        var reach = new int[count];
        int k = 0;
        for (int i = 0; i < nodes.Count; i++)
            if (InFan(_nodes[nodes[i]].SPos, sc, fS, rS)) reach[k++] = nodes[i];
        return reach;
    }

    private static bool InFan(Vector3 sp, Vector3 sc, Vector3 fS, Vector3 rS)
    {
        Vector3 d = sp - sc;
        if (d.sqrMagnitude > FanMax2 + Eps) return false;
        if (Mathf.Abs(Vector3.Dot(d, -fS)) > FanF + Eps) return false;
        if (Mathf.Abs(Vector3.Dot(d, rS)) > FanS + Eps) return false;
        return true;
    }

    private bool Restricted(Vector3 pos)
    {
        for (int i = 0; i < _ejectors.Count; i++)
            if ((pos - _ejectors[i]).magnitude < 7.2f + _halfDiagonal) return true;
        return false;
    }

    private float BroadphaseR2(GmpBox b)
    {
        float r = _footprintRadius + b.BoundRadius + 0.5f;
        return r * r;
    }

    private bool HasGround(Pose pose)
    {
        return HasGround(pose.position, pose.rotation);
    }

    private bool HasGround(Vector3 position, Quaternion rotation)
    {
        var lps = _landPoints;
        for (int i = 0; i < lps.Length; i++)
        {
            Vector3 lp = lps[i];
            lp.y = 0f; // 原生在变换前把 landPoint.y 置 0
            if (!LandPointOk(position + rotation * lp, _landOffset)) return false;
        }
        return true;
    }

    /// <summary>
    /// 单落点检查（对齐原生 CheckBuildConditions 的 landPoints 循环）：
    /// origin = p + n*3；地形与水面两条射线共用同一 origin（对称判定）。
    /// 注意：0.10.35 原生另有一项沿 cursorTarget（鼠标指向）的 0.025R 偏移——那是水平方向
    /// 且依赖鼠标状态，不能按落点法向照抄（照抄会让射线起点钻进地形壳内，全部候选误判）。
    /// </summary>
    private bool LandPointOk(Vector3 p, float lo)
    {
        Vector3 n = p.normalized;
        Vector3 origin = p + n * 3f;
        // 地形/平台层（Terrain=13, Platform=9 → 掩码 8704），往下打 18m
        if (!Physics.Raycast(origin, -n, out var hit, 18f, 8704, QueryTriggerInteraction.Ignore)) return false;
        if (hit.point.magnitude < _realRadius - 0.3f - lo) return false;
        // 水面层（4 → 掩码 16）：与地形射线同起点
        float waterDist = 1000f;
        if (Physics.Raycast(origin, -n, out var wh, 20f, 16, QueryTriggerInteraction.Ignore)) waterDist = wh.distance;
        if (hit.distance - waterDist > 0.27f + lo) return false;
        return true;
    }

    /// <summary>
    /// NeedGround(23) 受控复核：逐 landPoint 用自有射线确认地面在水线以上（严格于 LandPointOk）。
    /// 水线取 max(waterHeight, realRadius)——水面贴球基半径的星球 waterHeight 字段为 0。
    /// 只信物理射线结果：垫块/高地 → 接受；浅滩/水下 → 拒绝（绝不摆半淹的配电站）。
    /// </summary>
    private bool GroundAboveSeaAll(Quaternion rot, Vector3 p)
    {
        float sea = Mathf.Max(_planet.waterHeight, _realRadius) + 0.05f;
        for (int i = 0; i < _stationLandPoints.Length; i++)
        {
            Vector3 lp = _stationLandPoints[i];
            lp.y = 0f;
            Vector3 wp = p + rot * lp;
            Vector3 n = wp.normalized;
            if (!Physics.Raycast(wp + n * 3f, -n, out var hit, 18f, 8704, QueryTriggerInteraction.Ignore)) return false;
            if (hit.point.magnitude < sea) return false;
        }
        return true;
    }

    /// <summary>确定性抖动（murmur 风格混淆），替代随机数，保证同一星球重跑结果可复现。</summary>
    private static float JitterOf(Vector3 pos, int yawDeg)
    {
        uint h = (uint)((int)(pos.x * 1000f) * 73856093)
               ^ (uint)((int)(pos.y * 1000f) * 19349663)
               ^ (uint)((int)(pos.z * 1000f) * 83492791)
               ^ (uint)(yawDeg * -1640531527);
        h ^= h >> 16;
        h *= 0x7feb352dU;
        h ^= h >> 15;
        h *= 0x846ca68bU;
        h ^= h >> 16;
        return 0.65f + 0.70f * (h & 0xFFFFU) / 65535f;
    }

    // ===== 阶段 5：确定性贪心求解（每簇只选 1 台最优，趟>0 加抖动探索） =====
    private void StartSolve()
    {
        // 候选按扇形罩点数降序：贪心首位=罩点最多；兜底轮按同序遍历=“哪个覆盖最多先试哪个”
        _candidates.Sort((a, b) => b.Reach.Length.CompareTo(a.Reach.Length));
        _pass = 0;
        _scanIdx = 0;
        _bestIdx = -1;
        _bestScore = 0f;
        _clusterBestPicks = null;
        _clusterBestUnique = -1;
        _failedCand.Clear();
        _scores = new float[Mathf.Max(_candidates.Count, 1)]; // 打分并行缓冲（候选在枚举结束后已定）
    }

    private void DoClusterSolve()
    {
        if (_candidates.Count == 0)
        {
            EndClusterSolve();
            return;
        }
        int budget = SolvePerCall;
        while (budget-- > 0)
        {
            if (_scanIdx < _candidates.Count)
            {
                int end = Math.Min(_scanIdx + 512, _candidates.Count);
                bool jitter = _pass > 0;
                // 打分=纯读取（_coveredGlobal/_candidates 本趟只读）→ 512/片并行；主线程顺序扫 best（严格 > 与旧实现一致）
                if (ParallelEnable && end - _scanIdx >= 256 && _scores != null)
                {
                    int from = _scanIdx;
                    Parallel.For(from, end, i => { _scores[i] = ScoreOf(i, jitter); });
                }
                else
                {
                    for (int i = _scanIdx; i < end; i++) _scores[i] = ScoreOf(i, jitter);
                }
                for (; _scanIdx < end; _scanIdx++)
                {
                    if (_scores[_scanIdx] > _bestScore)
                    {
                        _bestScore = _scores[_scanIdx];
                        _bestIdx = _scanIdx;
                    }
                }
            }
            else
            {
                // 本趟扫描结束：评估该趟选出的 1 台
                if (_bestIdx >= 0)
                {
                    var c = _candidates[_bestIdx];
                    int gain = 0;
                    for (int i = 0; i < c.Reach.Length; i++)
                        if (!_coveredGlobal[c.Reach[i]]) gain++;
                    if (gain > _clusterBestUnique)
                    {
                        _clusterBestUnique = gain;
                        _clusterBestPicks = new[] { _bestIdx }; // 每簇只保留 1 台
                    }
                }

                if (++_pass >= MaxPasses)
                {
                    EndClusterSolve();
                    return;
                }

                // 开下一趟（加入抖动探索）
                _scanIdx = 0;
                _bestIdx = -1;
                _bestScore = 0f;
            }
        }
    }

    /// <summary>候选打分（纯读取，可并行）：gain=罩到的新增矿点数；掩埋点惩罚；兜底趟乘抖动。</summary>
    private float ScoreOf(int idx, bool jitter)
    {
        var c = _candidates[idx];
        var r = c.Reach;
        // gain = 罩到的新增矿点数（已覆盖/已认领的点不算——重复运行不再叠加）
        int gain = 0;
        for (int i = 0; i < r.Length; i++)
            if (!_coveredGlobal[r[i]]) gain++;
        if (gain < MinCoverage) return 0f; // 原生要求每台至少 3 个矿点
        // 掩埋点惩罚（覆盖优先、少掩埋）
        float score = gain * 1000f
            - (c.Buried != null ? c.Buried.Count * 300f : 0f);
        if (jitter) score *= c.Jitter;
        return score;
    }

    private void EndClusterSolve()
    {
        if (_clusterBestPicks == null || _clusterBestPicks.Length == 0)
        {
            // 贪心无解 → 直接进兜底轮（仍可能有个别候选过官方验证）
            _commitMode = 1;
            _commitIdx = 0;
            _fallbackIdx = 0;
            _phase = Phase.ClusterCommit;
            return;
        }
        _commitMode = 0;
        _commitIdx = 0;
        _phase = Phase.ClusterCommit;
    }

    // ===== 阶段 6：原生验证 + 落地 =====
    private void InitTool()
    {
        _tool = new BuildTool_Click();
        _tool._Init(GameMain.data);
        _tool.planet = _planet;
        _tool.factory = _factory;
        _tool.handItem = _item;
        _tool.handPrefabDesc = _desc;
        GmpCompat.SetTmpPackage(_tool, new StorageComponent(1)); // tmpPackage 为 private：走反射
        _preview = new BuildPreview();
        _tool.buildPreviews.Add(_preview);
        _savedBuildArea = _player.mecha.buildArea;
        _player.mecha.buildArea = 1e9f; // 全球摆放：临时绕过“距离机甲太远”检查，结束恢复
        _toolReady = true;
    }

    private void DoClusterCommit()
    {
        if (_cancelled)
        {
            Finish();
            return;
        }
        if (!_toolReady) InitTool();
        int n = 0;
        if (_commitMode == 0)
        {
            // 第一轮：贪心最优解逐台落地
            while (_commitIdx < _clusterBestPicks.Length && n < CommitPerCall)
            {
                int ci = _clusterBestPicks[_commitIdx++];
                var c = _candidates[ci];
                bool okG;
                try { okG = TryPlace(c); }
                catch (Exception ex) { okG = false; DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[候选异常跳过] pos=" + c.Pos + " : " + ex.Message); }
                if (okG) { _placed++; _clusterPlaced++; _placedPos.Add(c.Pos); _placedMinerPoses.Add(new Pose(c.Pos, c.Rot)); }
                else { _failed++; _clusterFailed++; _failedCand.Add(ci); }
                n++;
            }
            if (_commitIdx >= _clusterBestPicks.Length)
            {
                _commitMode = 1; // 转兜底轮
                _fallbackIdx = 0;
            }
            return;
        }
        // 第二轮兜底：所有还有新增覆盖价值的候选（含贪心失败位姿）逐个送原生验证，
        // 官方碰撞条件说了算——通过即摆放（缺料自动转虚影），不通过直接抛弃。簇限 1 台。
        while (_fallbackIdx < _candidates.Count && n < CommitPerCall)
        {
            if (_clusterPlaced >= MaxMinersPerCluster) { _fallbackIdx = _candidates.Count; break; }
            var c = _candidates[_fallbackIdx++];
            n++;
            if (_failedCand.Contains(_fallbackIdx - 1)) continue; // 已失败的原生验证不重试
            if (!AddsCoverage(c)) continue; // 罩到的矿点必须还有未被覆盖的
            bool okF;
            try { okF = TryPlace(c); }
            catch (Exception ex) { okF = false; DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[候选异常跳过] pos=" + c.Pos + " : " + ex.Message); }
            if (okF) { _placed++; _clusterPlaced++; _fallbackPlaced++; _fallbackCluster++; _placedPos.Add(c.Pos); _placedMinerPoses.Add(new Pose(c.Pos, c.Rot)); }
            else { _failed++; _failedCand.Add(_fallbackIdx - 1); }
        }
        if (_fallbackIdx >= _candidates.Count) NextCluster();
    }

    /// <summary>该候选至少罩到 1 个尚未被覆盖的矿点（兜底轮只为新增覆盖而摆）。</summary>
    private bool AddsCoverage(Candidate c)
    {
        var r = c.Reach;
        for (int i = 0; i < r.Length; i++)
            if (!_coveredGlobal[r[i]]) return true;
        return false;
    }

    private void NextCluster()
    {
        int cIdx = _clusterIdx;
        _diag.Add($"簇#{cIdx} 组={(_ws.GroupId >= 0 ? _ws.GroupId.ToString() : "散")} type={_ws.Type} 矿点={_ws.Nodes.Count} 候选={_candidates.Count} 耗时={_sw.ElapsedMilliseconds - _clusterStartMs}ms 淘汰:扇形不足={_rejFan} 掩埋={_buryCluster} 保护区={_rejRestrict} 压建筑={_rejObstacle} 地形/水面={_rejGround} → 落地 {_clusterPlaced} 台(兜底 {_fallbackCluster}, 簇限{MaxMinersPerCluster})/失败 {_clusterFailed} 条件分布[{CondFailStr()}]");
        RestoreBuriedVeins(); // 本簇临时掩埋的混型矿点全部复原
        _buryCluster = 0;
        _fallbackCluster = 0;
        _condFailsCluster.Clear();
        _candidates.Clear();
        _ws = null;
        _clusterIdx++;
        // 实时进度提示：扫描期间不再“无反馈”，防止用户误以为没启动而再按键（那会取消任务）
        if (_clusterIdx < _worksets.Count)
            DSPBlueprintOffset.GiantMinerPlacerFeature.ShowTip("[GM] " + DSPBlueprintOffset.L10n.T(
                "规划中 " + (_clusterIdx + 1) + "/" + _worksets.Count + " 簇，已摆 " + _placed + " 台…",
                "Planning " + (_clusterIdx + 1) + "/" + _worksets.Count + " clusters, " + _placed + " placed…"));
        else
        {
            // 大矿机全部落地 → 逐台配套卫星配电站（功能关闭或一台矿机都没摆时直接收尾）
            // 4.4.9 DeferGrid：矿机摆完即收尾，电网交给全局后置 GlobalPowerGrid 统一算最少配电站。
            if (DeferGrid) { Finish(); return; }
            if (_stationItem != null && _placedPos.Count > 0)
            {
                _phase = Phase.PlaceStations;
                return;
            }
            Finish();
            return;
        }
        _gatherPhase = -1; // 触发下一簇的 BeginCluster
        _phase = Phase.ClusterGather;
    }

    /// <summary>
    /// 落地一台：游戏原生 CheckBuildConditions 权威验证（混类型/碰撞/地形/覆盖数全部由游戏判定），
    /// 通过后扣料（手上→背包→无料摆虚影）并 AddPrebuildDataWithComponents。
    /// </summary>
    private bool TryPlace(Candidate c)
    {
        // （自动地基已移除：落点不达标候选在 Probe 阶段即被淘汰）

        // 守卫：星球工厂未加载（factory/veinPool 为空）时原生矿点圈选段必然空引用——跳过该候选点
        if (_tool.factory == null || _tool.factory.veinPool == null)
        {
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[摆放跳过] BuildTool.factory/veinPool 为空，跳过该候选点 pos=" + c.Pos);
            return false;
        }

        // 临时掩埋扇形罩到的混型矿点 → 原生圈选查询查不到地下碰撞体 → 混型检查通过（簇尾统一复原）
        if (c.Buried != null)
            for (int i = 0; i < c.Buried.Count; i++) BuryIfNeeded(c.Buried[i]);

        var preview = _preview;
        preview.ResetAll();
        preview.item = _item;
        preview.desc = _desc;
        preview.lpos = c.Pos;
        preview.lrot = c.Rot;
        preview.lpos2 = c.Pos;
        preview.lrot2 = c.Rot;
        preview.condition = (EBuildCondition)0;
        GmpCompat.SetTmpInhand(_tool, _item.ID, 1); // tmpInhandId/Count 为 private：走反射

        var cmd = _player.controller.cmd;
        Vector3 savedTest = cmd.test;
        var abModel = _player.controller.actionBuild.model;
        int savedCursorState = abModel.cursorState;
        string savedCursorText = abModel.cursorText;
        int savedUiCursor = GmpCompat.GetCursorIndex(); // cursorIndex 为 private static：走反射
        cmd.test = c.Pos;
        try
        {
            // 激活候选点附近碰撞体，并把本候选矿点的碰撞体手动挂进 nearColliderLogic
            //（未激活的矿点碰撞体物理查询查不到——UXAssist 同款关键技巧）
            var physics = _planet.physics;
            physics.nearColliderLogic.ActiveCollidersInArea(c.Pos, _footprintRadius + 16f);
            for (int i = 0; i < c.Reach.Length; i++) InjectVeinColliders(c.Reach[i]);
            Physics.SyncTransforms();

            // —— 占位盒重叠(条件 34“距离大型采矿机太近”)渐进放宽 ——
            // 原生用 Physics.CheckBox(占位盒, layer11) 拒绝紧凑摆放；没有可调常量，
            // 改为验证时临时缩小 desc.buildColliders 的 ext（共享数据，验证完立刻恢复），
            // 让大矿机可以贴近已有大矿机摆放。只放宽 34，其他失败条件不放宽。
            ColliderData[] savedBC = null;
            int loosen = 0;
            bool ok;
            try
            {
                while (true)
                {
                    ok = _tool.CheckBuildConditions() &&
                         preview.condition == (EBuildCondition)0 &&
                         preview.coverObjId == 0 &&
                         preview.parameters != null;
                    int cond34 = (int)preview.condition;
                    if (ok || cond34 != 34 || loosen >= BcRelaxSteps.Length) break;
                    if (savedBC == null)
                    {
                        savedBC = new ColliderData[_desc.buildColliders.Length];
                        Array.Copy(_desc.buildColliders, savedBC, savedBC.Length);
                    }
                    float f = BcRelaxSteps[loosen];
                    var arr = _desc.buildColliders;
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var cd = arr[i];
                        cd.ext = savedBC[i].ext * f;
                        arr[i] = cd;
                    }
                    loosen++;
                    preview.condition = (EBuildCondition)0;
                    if (_diagVerbose) DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[放宽34] 罩点={c.Reach.Length} 档位={loosen}(×{f}) pos={c.Pos}");
                }
            }
            catch (Exception ex)
            {
                // 兼容性兜底：CheckBuildConditions 被 CheatEnabler（无视建造条件/去电力空间限制）
                // 与 UXAssist（简化建造条件/解除建造范围/离格建造）共 5 层 transpiler 重写，
                // 个别候选点会在补丁后的 IL 里抛 NRE——单点跳过，绝不让整局布局中止
                //（0.10.35 实测：33 簇提交到第 26 簇时矿点圈选段 NRE，整局夭折→配电站阶段没跑）。
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[检查异常] 单点跳过 pos=" + c.Pos + " : " + ex.Message);
                return false;
            }
            finally
            {
                if (savedBC != null) Array.Copy(savedBC, _desc.buildColliders, savedBC.Length);
            }

            if (!ok)
            {
                int cond = (int)preview.condition;
                _condFails.TryGetValue(cond, out int c0);
                _condFails[cond] = c0 + 1;
                _condFailsCluster.TryGetValue(cond, out int c1);
                _condFailsCluster[cond] = c1 + 1;
                if (_diagVerbose) DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[摆放失败] mode={_commitMode} 罩点={c.Reach.Length} cond={cond} pos={c.Pos} yawRot={c.Rot.eulerAngles.y:F0}");
                return false;
            }

            // 原生圈出的矿点做最终过滤（同类型、未消失）；去重：注入的矿点碰撞体链
            // 每点含多个 collider，原生按 collider 返回会把同一矿点 id 列两次
            var vp = _factory.veinPool;
            var finalIds = new List<int>(c.Reach.Length);
            var seenIds = new HashSet<int>();
            for (int i = 0; i < preview.paramCount && i < preview.parameters.Length; i++)
            {
                int vid = preview.parameters[i];
                if (vid <= 0 || vid >= vp.Length) continue;
                var v = vp[vid];
                if (v.id != vid || v.type != c.Type) continue; // 同上：不按储量筛，只认矿脉
                if (!seenIds.Add(vid)) continue;
                finalIds.Add(vid);
            }
            if (finalIds.Count < MinCoverage) return false;

            // 扣料：手上优先（必须先核对物品 id——UseHandItems 只按数量消耗，不比对 id），
            // 背包其次；没料或科技未解锁(_ghostOnlyMiner) → 摆放待建虚影（itemRequired=1，物流机自动补建）
            bool haveItem = false;
            if (!_ghostOnlyMiner)
            {
                try
                {
                    if (_player.inhandItemId == _item.ID && _player.inhandItemCount > 0 && _player.UseHandItems(1, out _) > 0)
                        haveItem = true;
                }
                catch (Exception) { }
                if (!haveItem && _player.package != null)
                {
                    int itemId = _item.ID;
                    int cnt = 1;
                    _player.package.TakeTailItems(ref itemId, ref cnt, out _, false);
                    haveItem = itemId != 0; // 原生语义（StorageComponent.TakeTailItems 反编译）：取到料 itemId 保持原值，没取到才清零
                }
            }

            // 组装 PrebuildData：矿点表写在 parameters[2048..]（游戏原生大矿机参数格式）
            var pre = default(PrebuildData);
            pre.protoId = (short)_item.ID;
            pre.modelIndex = (short)_desc.modelIndex;
            pre.pos = c.Pos;
            pre.pos2 = c.Pos;
            pre.rot = c.Rot;
            pre.rot2 = c.Rot;
            pre.itemRequired = haveItem ? 0 : 1;
            pre.filterId = vp[finalIds[0]].productId;
            int paramLen = ParamOffset + finalIds.Count;
            if (paramLen < ParamSettingsEnd) paramLen = ParamSettingsEnd; // 数组须容纳 settings 记录区
            pre.InitParametersArray(paramLen);
            for (int i = 0; i < finalIds.Count; i++) pre.parameters[ParamOffset + i] = finalIds[i];
            // 原生 settings @320：建造完成瞬间由 CreateEntityLogicComponents→ApplyPrebuildParametersToEntity
            // 读本数组回填（蓝图粘贴同链路）——速度随 prebuild 走，虚影建完即是设定值，不再依赖事后扫描。
            int speedPct = GiantMinerPlacerFeature.ClampMiningSpeedPct();
            if (speedPct > 100)
            {
                long perTick = _desc.workEnergyPerTick; // [320] 门控+能量覆写：取 PrefabDesc 原生同值，不改变功耗
                if (perTick > 0 && perTick <= int.MaxValue)
                {
                    pre.parameters[ParamSlotEnergy] = (int)perTick;
                    pre.parameters[ParamSlotPiler] = -1;             // 不动 pilerCount
                    pre.parameters[ParamSlotSpeed] = speedPct * 100; // 开采速度（300% ⇒ 30000）
                }
            }

            int prebuildId = _factory.AddPrebuildDataWithComponents(pre);
            if (prebuildId == 0)
            {
                if (haveItem) _player.TryAddItemToPackage(_item.ID, 1, 0, true, 0, false); // 退款
                return false;
            }
            // （用户设定：不再逐台登记建成改速；统一速度由启动摆放/筛选窗口按钮的 NormalizeMiningSpeeds 完成）
            for (int i = 0; i < finalIds.Count; i++)
            {
                int ni;
                if (_veinIndexById.TryGetValue(finalIds[i], out ni) && !_coveredGlobal[ni])
                {
                    _coveredGlobal[ni] = true;
                    _coveredTotal++; // 只统计新覆盖的矿点
                }
            }
            if (_diagVerbose) DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[摆放成功] mode={_commitMode} 理论罩点={c.Reach.Length} 实际落地矿点={finalIds.Count} {(haveItem ? "实体" : "虚影(待材料)")} pos={c.Pos}");
            return true;
        }
        finally
        {
            cmd.test = savedTest;
            abModel.cursorState = savedCursorState;
            abModel.cursorText = savedCursorText;
            GmpCompat.SetCursorIndex(savedUiCursor);
            // 立即复原本台掩埋的矿点：把掩埋窗口从整轮压缩到单台验证期
            //（下台候选若又罩到这些点，BuryIfNeeded 会重新掩埋；枚举扇形用缓存坐标，与实际位置无关）
            RestoreBuriedVeins();
        }
    }

    /// <summary>把矿点碰撞体沿 colliderId→link 链挂进 nearColliderLogic（未激活的查不到）。</summary>
    private void InjectVeinColliders(int nodeIdx)
    {
        var logic = _planet.physics.nearColliderLogic;
        int cid = _factory.veinPool[_nodes[nodeIdx].Id].colliderId;
        int guard = 0;
        while (cid > 0 && guard++ < 16)
        {
            var cd = _planet.physics.GetColliderData(cid);
            var objs = GmpCompat.GetColliderObjs(logic); // colliderObjs 为 private：走反射
            if (objs != null)
            {
                if (!objs.TryGetValue(cid, out var obj))
                    objs[cid] = new ColliderObject(cid, cd);
                else
                    obj.live = true;
            }
            cid = cd.link;
        }
    }

    // ===== 混型矿点临时掩埋（UXAssist AllowVeinReform 同机制） =====

    /// <summary>把扇形罩到的混型矿点下埋到 realRadius-50 深处（去重），使原生圈选查询查不到它。</summary>
    private void BuryIfNeeded(int idx)
    {
        if (_buriedNow.Contains(idx)) return;
        var vein = _factory.veinPool[_nodes[idx].Id];
        _buriedOrigin[idx] = vein.pos;
        _buriedNow.Add(idx);
        _buriedPending.Add(idx);
        MoveVein(idx, vein.pos, vein.pos.normalized * (_realRadius - BuryDepth));
        _buryCount++;
        _buryCluster++;
    }

    /// <summary>簇结束/收尾：把本簇临时掩埋的混型矿点全部搬回原位（幂等）。</summary>
    private void RestoreBuriedVeins()
    {
        for (int i = 0; i < _buriedPending.Count; i++)
        {
            int idx = _buriedPending[i];
            Vector3 origin;
            if (!_buriedOrigin.TryGetValue(idx, out origin)) continue;
            MoveVein(idx, _factory.veinPool[_nodes[idx].Id].pos, origin);
        }
        if (_buriedPending.Count > 0)
        {
            _planet.physics.SetPlanetPhysicsColliderDirty();
            Physics.SyncTransforms();
        }
        _buriedPending.Clear();
        _buriedNow.Clear();
        _buriedOrigin.Clear();
    }

    /// <summary>
    /// 搬运矿点：vein.pos + 全部碰撞体链同步到新半径（碰撞体沿法向 +0.4m 与原生 Reform 分支一致），
    /// 位移明显时 AlterModel 跟随模型。已认领矿点（有矿机/预build）不会被掩埋，故无需处理矿机底座模型。
    /// </summary>
    private void MoveVein(int idx, Vector3 oldPos, Vector3 newPos)
    {
        int vid = _nodes[idx].Id;
        var physics = _planet.physics;
        float newMag = newPos.magnitude;
        int cid = _factory.veinPool[vid].colliderId;
        int guard = 0;
        while (cid > 0 && guard++ < 16)
        {
            var cd = physics.GetColliderData(cid); // struct 拷贝，读链+算位置
            Vector3 cpos = cd.pos.normalized * (newMag + 0.4f);
            int chunkId = cid >> 20;
            int poolId = cid & 1048575;
            var chunks = physics.colChunks;
            if (chunkId >= 0 && chunkId < chunks.Length)
            {
                var pool = chunks[chunkId].colliderPool;
                if (poolId >= 0 && poolId < pool.Length) pool[poolId].pos = cpos; // 写回池（拷贝无效）
            }
            cid = cd.link;
        }
        // VeinData 是 struct：必须写回数组元素本身（副本赋值不会更新 veinPool）
        _factory.veinPool[vid].pos = newPos;
        if ((newPos - oldPos).sqrMagnitude > 0.01f)
        {
            Quaternion rot = Maths.SphericalRotation(newPos, 0f);
            GameMain.gpuiManager.AlterModel(_factory.veinPool[vid].modelIndex, _factory.veinPool[vid].modelId, vid, newPos, rot, false);
        }
        physics.SetPlanetPhysicsColliderDirty();
    }

    // ===== 初始化 =====
    private void InitBuildGeometry()
    {
        var cols = _desc.buildColliders;
        var list = new List<GmpBox>(cols != null ? cols.Length : 0);
        float fp = 0f;
        var main = _desc.buildCollider;
        if (main.idType != 0)
            _halfDiagonal = Mathf.Sqrt(main.ext.x * main.ext.x + main.ext.z * main.ext.z);
        if (cols != null)
        {
            for (int i = 0; i < cols.Length; i++)
            {
                var cd = cols[i];
                if (cd.idType == 0) continue;
                var b = GmpBox.FromColliderData(cd);
                list.Add(b);
                fp = Mathf.Max(fp, b.Center.magnitude + b.Ext.magnitude);
            }
        }
        _buildBoxes = list.ToArray();
        _footprintRadius = Mathf.Max(fp, 1f);
        var lp = _desc.landPoints;
        _landPoints = (lp != null && lp.Length > 0) ? lp : new[] { Vector3.zero };
        _landOffset = _desc.landOffset;
    }

    private void InitProtectors()
    {
        // 电弧弹射器集合（物品表扫描 isEjector，再匹配实体 protoId）
        var ejectorProtos = new HashSet<int>();
        var items = LDB.items.dataArray;
        for (int i = 0; i < items.Length; i++)
        {
            var it = items[i];
            if (it != null && it.prefabDesc != null && it.prefabDesc.isEjector) ejectorProtos.Add(it.ID);
        }
        var ep = _factory.entityPool;
        for (int i = 1; i < ep.Length; i++)
        {
            if (ep[i].protoId <= 0) continue;
            if (ejectorProtos.Contains(ep[i].protoId)) _ejectors.Add(ep[i].pos);
        }
    }

    // ===== 阶段 7：卫星配电站配套 =====

    private void InitStationGeometry()
    {
        if (_stationItem == null || _stationDesc == null) return;
        var cols = _stationDesc.buildColliders;
        var list = new List<GmpBox>(cols != null ? cols.Length : 0);
        float fp = 0f;
        if (cols != null)
        {
            for (int i = 0; i < cols.Length; i++)
            {
                var cd = cols[i];
                if (cd.idType == 0) continue;
                var b = GmpBox.FromColliderData(cd);
                list.Add(b);
                fp = Mathf.Max(fp, b.Center.magnitude + b.Ext.magnitude);
            }
        }
        _stationBoxes = list.ToArray();
        _stationFootprint = Mathf.Max(fp, 1f);
        var lp = _stationDesc.landPoints;
        _stationLandPoints = (lp != null && lp.Length > 0) ? lp : new[] { Vector3.zero };
        _stationLandOffset = _stationDesc.landOffset;
    }

    /// <summary>
    /// 为每台已落地的大矿机配套一座卫星配电站：以矿机为中心 24 方位 × 单环探测（距离=最远可用值，"约 6 格"兜底）
    /// 环形探测，地面/水检通过后送游戏原生 CheckBuildConditions 权威验证（建筑碰撞/覆盖全由游戏判定），
    /// 通过即扣料落地（缺料自动转虚影）。全点位失败则跳过该台（不影响已摆矿机）。
    /// 每帧限 StationProbesPerCall 次探测（原生验证较贵），进度可跨帧恢复。
    /// </summary>
    private void DoPlaceStations()
    {
        if (_cancelled) { Finish(); return; }
        // 4.4.9 全局电网模式：等油井印章全部摆完（电力感应塔落地）再算电网，确保锚点齐全。
        if (GridOnly && OilBlueprintPlacerFeature.IsRunning) return;
        // 4.4.9 全局电网模式：覆盖目标 = 全星球既有大矿机(2316) + 油井印章用电设备(萃取器2307/运输站2103/分拣器2014)。
        // 一次性收集进 _placedPos（复用既有覆盖贪心+中继 MST 机械），已被既有节点覆盖的随后自动跳过。
        if (GridOnly && !_gridConsumersReady)
        {
            _gridConsumersReady = true;
            CollectGridConsumers(_placedPos);
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[全局电网] 覆盖目标 {_placedPos.Count} 个（矿机+油井用电设备），既有电力节点 {PowerGridKit.CollectExistingPowerNodes(_factory).Count} 个");
            if (_placedPos.Count == 0) { Finish(); return; }
        }
        // 铺完垫块的冷却：FlattenTerrainReform 的地形碰撞体要等游戏按帧重建（原生只标脏），
        // 实测中继垫块（12 探测/帧、天然隔 2-3 帧）全成、配电站（16/帧、隔 1 帧）重探必败
        // cond 23——垫块已成功铺出（铺地基计数 10→11 实证）但射线仍打旧水下地形。
        // 这里在探测前先烧掉冷却帧，保证重探前地形碰撞体已重建。
        if (_stationFlatWait > 0) { _stationFlatWait--; return; }
        if (!_toolReady) InitTool();
        // 大矿机已全部落地，验证器直接切换到配电站
        if (_tool.handItem != _stationItem)
        {
            _tool.handItem = _stationItem;
            _tool.handPrefabDesc = _stationDesc;
        }
        // 覆盖共享（4.4.1）：卫星配电站供电覆盖半径实测 26.5m，远大于矿机间距——一座可罩多台矿机。
        // 不再「每台矿机各摆一座」，改为：已被既有配电站覆盖的矿机跳过；为未覆盖矿机选「能罩最多
        // 未覆盖矿机」的方位落一座，落定后把覆盖半径内的矿机全部标记已覆盖。配电站数≈簇数而非矿机数。
        if (_minerCovered == null || _minerCovered.Length != _placedPos.Count)
        {
            _minerCovered = new bool[_placedPos.Count];
            _stationCoverR = _stationDesc != null && _stationDesc.powerCoverRadius > 0f ? _stationDesc.powerCoverRadius : 26.5f;
            // 4.4.2 跨功能共享：已被既有配电站（含油井功能摆下的）覆盖的矿机直接跳过，不再各摆一座。
            // 4.4.5：既有节点扩到「配电站 2212 + 油井感应塔 2201」，按各自覆盖半径判覆盖。
            PowerGridKit.InitCoveredByExistingNodes(_placedPos, _minerCovered, PowerGridKit.CollectExistingPowerNodes(_factory));
        }
        // 探测距离：单环大环。尽量取远（覆盖半径-1.5，保证本矿机仍在覆盖内）以最大化罩到邻矿机；
        // 基准 21m 用于 clears 大矿机长条机身的 OBB。无覆盖数据时回退 21m。
        float distMax = StationDistMax + 12f; // 21m
        if (_stationDesc != null && _stationDesc.powerCoverRadius > distMax + 1.5f)
            distMax = _stationDesc.powerCoverRadius - 1.5f; // 实测 26.5-1.5=25m
        int n = 0;
        while (_stationIdx < _placedPos.Count && n < StationProbesPerCall)
        {
            // 已被既有配电站覆盖 → 跳过（省一座配电站，也少一个电网中继节点）
            if (_minerCovered[_stationIdx])
            {
                _stationSkippedCovered++;
                _stationIdx++; _stationTry = 0; _stationCandidates = null; _stationFlattened = false;
                continue;
            }
            Vector3 mpos = _placedPos[_stationIdx];
            // 当前矿机首次探测：生成候选落点（与邻近未覆盖矿机的中点优先——一座罩两台；环形兜底），
            // 按「能罩多少未覆盖矿机」降序。中点共享是省配电站的关键（矿机间距≤2*覆盖半径即可共址）。
            if (_stationCandidates == null) BuildStationCandidates(mpos, distMax, _stationCoverR);
            int tries = _stationCandidates.Count;
            Vector3 spos = _stationCandidates[_stationTry % tries];
            bool ok = TryPlaceStation(spos);
            n++;
            _stationTry++;
            if (ok || _stationTry >= tries)
            {
                if (ok)
                {
                    _stationPlaced++; _stationDonePos.Add(spos); _stationDonePoses.Add(new Pose(spos, Maths.SphericalRotation(spos, 0f))); _stationPosList.Add(spos);
                    MarkCovered(spos, _stationCoverR); // 覆盖半径内的矿机（含本台）全部标记已覆盖
                }
                else if (!_stationFlattened && TryFlattenUnderStation(mpos, distMax))
                {
                    // 候选全泡水/坡陡（湖边沙洲矿机）：自动铺一块露出海平面的地基后原地重探。
                    // 铺完必须本帧收工并进入冷却（见 DoPlaceStations 开头），下一帧续探
                    _stationFlattened = true;
                    _stationTry = 0;
                    _stationFlatWait = 2;
                    return; // 结束本帧（不推进矿机、不计失败），冷却后续探
                }
                else
                {
                    _stationFailed++;
                    DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[配电站] 矿机#{_stationIdx} pos={mpos} 候选 {tries} 处均无可用位置（铺地基后仍失败/无法铺/矿脉占位），该台跳过");
                }
                _stationIdx++;
                _stationTry = 0;
                _stationCandidates = null;
                _stationFlattened = false;
            }
        }
        if (_stationIdx >= _placedPos.Count)
        {
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[配电站] 覆盖共享：矿机 {_placedPos.Count} 台 → 配电站 {_stationPlaced} 座（跳过已覆盖 {_stationSkippedCovered} 台，失败 {_stationFailed}），覆盖半径 {_stationCoverR:F1}m");
            if (_gridRelay && _stationPosList.Count > 1)
            {
                _phase = Phase.GridLink;
                _gridInit = false;
            }
            else Finish();
        }
    }

    /// <summary>4.4.9 全局电网：收集全星球用电设备位置——大矿机(2316) + 油井印章的萃取器(2307)/
    /// 行星运输站(2103)/分拣器(2014)。实体+虚影都收（虚影建成后才供电，但覆盖规划先按位置算）。</summary>
    private void CollectGridConsumers(List<Vector3> outPos)
    {
        var ep = _factory.entityPool;
        for (int i = 1; i < _factory.entityCursor; i++)
        {
            ref var e = ref ep[i];
            if (e.id != i) continue;
            if (e.protoId == 2316 || e.protoId == 2307 || e.protoId == 2103 || e.protoId == 2014) outPos.Add(e.pos);
        }
        var pp = _factory.prebuildPool;
        for (int i = 1; i < _factory.prebuildCursor; i++)
        {
            ref var p = ref pp[i];
            if (p.id != i || p.isDestroyed) continue;
            if (p.protoId == 2316 || p.protoId == 2307 || p.protoId == 2103 || p.protoId == 2014) outPos.Add(p.pos);
        }
    }

    /// <summary>覆盖半径内（弦距≤coverR）的未覆盖矿机计数——用于给方位打分（贪心最大覆盖）。</summary>
    private int CountUncoveredNear(Vector3 spos, float coverR)
    {
        int c = 0; float r2 = coverR * coverR;
        for (int i = 0; i < _placedPos.Count; i++)
            if (!_minerCovered[i] && (_placedPos[i] - spos).sqrMagnitude <= r2) c++;
        return c;
    }

    /// <summary>把覆盖半径内的矿机全部标记已覆盖（落定一座配电站后调用，含本台）。</summary>
    private void MarkCovered(Vector3 spos, float coverR)
    {
        float r2 = coverR * coverR;
        for (int i = 0; i < _placedPos.Count; i++)
            if (!_minerCovered[i] && (_placedPos[i] - spos).sqrMagnitude <= r2) _minerCovered[i] = true;
    }

    /// <summary>生成当前矿机的配电站候选落点，按「能罩多少未覆盖矿机」降序：
    /// ① 与邻近未覆盖矿机（弦距≤2*coverR）的中点——一座同时罩两台（共享关键）；
    /// ② 环形兜底（24 方位 × distMax，clears 矿机长条机身 OBB）。中点若压矿脉/泡水由 TryPlaceStation 否决，自动退到环形。</summary>
    private void BuildStationCandidates(Vector3 mpos, float distMax, float coverR)
    {
        var cand = new List<Vector3>();
        float share2 = (2f * coverR) * (2f * coverR);
        // ① 矿机对中点（覆盖≥2 台，优先）
        for (int j = 0; j < _placedPos.Count; j++)
        {
            if (_minerCovered[j]) continue;
            Vector3 o = _placedPos[j];
            if ((o - mpos).sqrMagnitude > share2) continue;
            Vector3 mid = (mpos + o) * 0.5f;
            if (mid.sqrMagnitude < 1e-6f) continue;
            cand.Add(mid.normalized * _realRadius);
        }
        // ② 环形兜底（覆盖≥1 台）
        for (int y = 0; y < StationYawCount; y++)
            cand.Add(StationSpot(mpos, y * (360f / StationYawCount), distMax));
        // ③ 近环兜底（4.4.8）：远环全泡水/坡陡/被占时，近处可能尚有一小块实地可罩住本机。
        // 偏转半格避开远环同方位；是否压机身 OBB/泡水仍由 TryPlaceStation 权威把关，覆盖数打分天然把它排到最后。
        // 4.4.9：近环罩住的 tough 矿机若配电站被地形孤立，由 DoGridRepair 的绕地形侧移补链兜底连回主网。
        for (int y = 0; y < StationYawCount; y++)
            cand.Add(StationSpot(mpos, y * (360f / StationYawCount) + (180f / StationYawCount), distMax * 0.55f));
        // 4.4.9 多线程打分：CountUncoveredNear 只读 _placedPos/_minerCovered（打分期间无写入），可并行。
        int n = cand.Count;
        var score = new int[n];
        if (n >= 12)
            Parallel.For(0, n, k => { score[k] = CountUncoveredNear(cand[k], coverR); });
        else
            for (int k = 0; k < n; k++) score[k] = CountUncoveredNear(cand[k], coverR);
        // 按覆盖数降序排序（n≤24+邻矿机数，很小）
        var order = new int[n];
        for (int k = 0; k < n; k++) order[k] = k;
        Array.Sort(order, (a, b) => score[b].CompareTo(score[a]));
        _stationCandidates = new List<Vector3>(n);
        for (int k = 0; k < n; k++) _stationCandidates.Add(cand[order[k]]);
    }

    /// <summary>矿机旁环形探测点：切平面偏移 dist 后投影回球面。</summary>
    private Vector3 StationSpot(Vector3 mpos, float yawDeg, float dist)
    {
        Vector3 fwd = mpos.normalized;
        Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
        if (right.sqrMagnitude < 1e-6f) right = Vector3.Cross(fwd, Vector3.right).normalized;
        float rad = yawDeg * Mathf.Deg2Rad;
        Vector3 p = mpos + right * (Mathf.Sin(rad) * dist) + fwd * (Mathf.Cos(rad) * dist);
        return p.normalized * _realRadius;
    }

    // ===== 阶段 8：电网中继 =====
    //
    // 原生机制：电力节点在建成瞬间自动连结「连结距离」内的其他节点（谁后建成谁主动连上对方，
    // 与建造顺序无关），连接关系随存档持久化。因此只要把相邻配电站的间距控制到连结距离内，
    // 全星球自动合并成一张电网——本阶段不接任何线，只补"垫脚"的中继配电站。
    //
    // 算法：配电站坐标建最小生成树（球面弧长为边权，Prim O(n²)，n≤几十）→ 弧长超过
    // 连结距离×安全系数的树边按等弧长展开成中继航点 → 逐航点复用配电站探测/落地机械
    // （36 方位 × 0/1.5/3m 外推，原生 CheckBuildConditions 权威验证，缺料自动虚影）。

    /// <summary>MST 树边展开中继航点。电力连结距离取配电站 PrefabDesc.powerConnectDistance（异常回退 60m）。</summary>
    private void BuildGridWaypoints()
    {
        float conn = _stationDesc != null && _stationDesc.powerConnectDistance > 0f ? _stationDesc.powerConnectDistance : 60f;
        // 4.4.2：与油井共用 PowerGridKit 的中继数加权 MST（原弧长 MST 会选「略超步长」的边平白多摆中继）。
        // 4.4.5：把油井电力感应塔(2201) + 既有配电站(2212) 作为锚点纳入电网计算——新配电站直接连进
        // 既有电网（含油井网），不再各算各的成孤岛；锚点预先入树，只为新站补中继，中继数只减不增。
        var existing = PowerGridKit.ExcludeNear(PowerGridKit.CollectExistingPowerNodes(_factory), _stationPosList, 2f);
        // 4.4.9 全局电网（GridOnly）：油井感应塔彼此孤立，不能当「已互联锚点」，须全部节点一起生成树连成一张网。
        PowerGridKit.BuildRelayWalkAnchored(_stationPosList, conn, existing, _realRadius, conn, PowerGridKit.EffectiveMargin(GridMargin), out _gridWalk, out _gridWalkRef, out _gridNodePos, rootAnchors: !GridOnly);
        DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[电网中继] 新配电站 {_stationPosList.Count} 座 + 既有电力节点 {existing.Count} 个（含油井感应塔），连结距离 {conn:F0}m（步长 {conn * GridMargin:F0}m）→ 中继航点 {_gridWalk.Count} 个");
    }

    /// <summary>
    /// 逐航点落地中继配电站：围绕航点 36 方位 × 0/1.5/3m 外推探测（中继点周边空旷，0 偏移优先），
    /// 原生验证通过即落地。单个航点全探测失败则跳过该点（该段链路可能断开，记日志不影响其他段）。
    /// 相邻航点设计间距 ≤ 连结距离×0.88，双方各外推最多 3m 后仍 ≤ 原生连结距离，链接必然成立。
    /// </summary>
    private void DoGridLink()
    {
        if (_cancelled) { Finish(); return; }
        if (_gridFlatWait > 0) { _gridFlatWait--; return; } // 垫块后冷却帧（等地形碰撞体重建，同 DoPlaceStations）
        if (!_toolReady) InitTool();
        if (!_gridInit) { _gridInit = true; BuildGridWaypoints(); }
        if (_gridWalk.Count == 0) { Finish(); return; }
        // 大矿机与配电站均已落地，验证器保持在配电站
        if (_tool.handItem != _stationItem)
        {
            _tool.handItem = _stationItem;
            _tool.handPrefabDesc = _stationDesc;
        }
        int tries = StationYawCount * 3; // 36 方位 × 0/1.5/3m
        int n = 0;
        while (_gridWalkIdx < _gridWalk.Count && n < GridProbesPerCall)
        {
            Vector3 wp = _gridWalk[_gridWalkIdx];
            int t = _gridTry;
            Vector3 wp_spot = StationSpot(wp, (t % StationYawCount) * (360f / StationYawCount),
                                          1.5f * (t / StationYawCount));
            bool ok = TryPlaceStation(wp_spot);
            n++;
            _gridTry++;
            if (ok || _gridTry >= tries)
            {
                if (ok)
                {
                    _relayPlaced++;
                }
                else if (!_gridFlattened && TryFlattenUnderRelay(wp))
                {
                    // 航点泡水/低洼：自动铺地基（桥面=树边起点配电站高度）。铺完本帧收工并冷却
                    // （地形碰撞体按帧重建，见 DoGridLink 开头），下一帧续探
                    _gridFlattened = true;
                    _gridTry = 0;
                    _gridFlatWait = 2;
                    return; // 结束本帧（不推进航点、不计失败），冷却后续探
                }
                else
                {
                    _relayFailed++;
                    DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[电网中继] 航点#{_gridWalkIdx} pos={wp} 周边无可用位置（铺地基后仍失败/无法铺），该点跳过（链路可能断开）");
                }
                _gridWalkIdx++;
                _gridTry = 0;
                _gridFlattened = false;
            }
        }
        if (_gridWalkIdx >= _gridWalk.Count)
        {
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[电网中继] 完成: 中继={_relayPlaced} 失败={_relayFailed} 自动铺地基={_gridFlatOk} 沙土不足={_gridFlatNoSand} 未解锁={_gridFlatNoTech}（配电站建成时自动互相连结成全网）");
            // 4.4.9 连通修复对普通大矿机任务与全局电网任务一视同仁：中继航点被地形跳过会断链成多张网，
            // 统一进 GridRepair 按真实 networkId 补链到一张网（此前仅 GridOnly 进入，普通任务遗留多网）。
            _phase = Phase.GridRepair; _repairIter = 0; _repairState = 0; _repairWait = 0;
        }
    }

    /// <summary>
    /// 4.4.9 全局电网连通修复：中继航点可能因地形/建筑被跳过导致链路断开成多张网。这里先把电力虚影建成
    /// （只有建成才触发原生 OnNodeAdded 自动连结），等电力网算出 networkId，再按真实连通分量找孤岛，
    /// 对每个孤岛找最近的主网节点补一条中继链，建成后再查，直到全星球一张网（或达迭代上限）。
    /// </summary>
    private void DoGridRepair()
    {
        if (_repairState == 0)
        {
            AutoBuildPower(true);      // 强制建成本工程电力虚影（含待料）
            ForceBuildAllPower();      // 再把全星球其余电力虚影（油井感应塔等）也建成，才能读到完整真实 networkId
            _repairState = 1;
            _repairWait = 6;           // 等电力网把 networkId 算稳
            return;
        }
        if (_repairWait > 0) { _repairWait--; return; }

        // 读真实连通分量：nodePool 里每个电力节点的 networkId（0=孤立）。按 networkId 分组。
        var ps = _factory != null ? _factory.powerSystem : null;
        if (ps == null || ps.nodePool == null) { Finish(); return; }
        var compOf = new Dictionary<int, int>();      // entityId → 分量号
        var compNodes = new List<List<Vector3>>();    // 分量 → 节点位置
        var netToComp = new Dictionary<int, int>();
        int isoComp = -1;
        for (int i = 1; i < ps.nodeCursor && i < ps.nodePool.Length; i++)
        {
            var nd = ps.nodePool[i];
            if (nd.id != i || nd.entityId <= 0 || nd.entityId >= _factory.entityCursor) continue;
            ref var ed = ref _factory.entityPool[nd.entityId];
            if (ed.id != nd.entityId) continue;
            Vector3 pos = ed.pos;
            int comp;
            if (nd.networkId == 0)
            {
                // 孤立节点各自成一个分量
                comp = compNodes.Count; compNodes.Add(new List<Vector3> { pos });
            }
            else
            {
                if (!netToComp.TryGetValue(nd.networkId, out comp))
                { comp = compNodes.Count; compNodes.Add(new List<Vector3>()); netToComp[nd.networkId] = comp; }
                compNodes[comp].Add(pos);
            }
            compOf[nd.entityId] = comp;
        }
        if (compNodes.Count <= 1)
        {
            LastRepairDiag = $"一张网 分量={compNodes.Count} 补中继={_repairAdded} 轮={_repairIter}";
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[电网修复] 全星球一张网（修复补中继 {_repairAdded} 座，{_repairIter} 轮）");
            Finish(); return;
        }
        if (_repairIter >= RepairMaxIter)
        {
            RemoveUselessIsolatedNodes(compNodes, compOf);
            LastRepairDiag = $"达上限 分量={compNodes.Count} 补中继={_repairAdded} 轮={_repairIter}";
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[电网修复] 达迭代上限仍 {compNodes.Count} 张网（补中继 {_repairAdded}），收尾");
            Finish(); return;
        }
        _repairIter++;

        // 找最大分量作主网，其余孤岛逐个连进主网
        int main = 0;
        for (int c = 1; c < compNodes.Count; c++) if (compNodes[c].Count > compNodes[main].Count) main = c;
        float conn = _stationDesc != null && _stationDesc.powerConnectDistance > 0f ? _stationDesc.powerConnectDistance : 60f;
        float margin = PowerGridKit.EffectiveMargin(GridMargin);
        int addedThisRound = 0;
        var detail = new System.Text.StringBuilder();
        for (int c = 0; c < compNodes.Count; c++)
        {
            if (c == main || compNodes[c].Count == 0) continue;
            // 孤岛 c 与主网最近节点对
            Vector3 bestA = default, bestB = default; float bestD = float.MaxValue;
            for (int a = 0; a < compNodes[c].Count; a++)
                for (int b = 0; b < compNodes[main].Count; b++)
                {
                    float d = PowerGridKit.ArcLen(compNodes[c][a].normalized, compNodes[main][b].normalized, _realRadius);
                    if (d < bestD) { bestD = d; bestA = compNodes[c][a]; bestB = compNodes[main][b]; }
                }
            if (bestD <= conn) { detail.Append($"[c{c} n={compNodes[c].Count} d={bestD:F1}<=conn跳过]"); continue; }
            int got = PlaceRepairChain(bestA, bestB, conn, margin);
            detail.Append($"[c{c} n={compNodes[c].Count} d={bestD:F1} walk={LastChainWalk} 落={got} 条件={LastChainCond} 末因={LastPlaceFailReason} GO={GridOnly} mp={_placedMinerPoses.Count} bb={(_buildBoxes==null?-1:_buildBoxes.Length)} sd={_stationDonePoses.Count}]");
            addedThisRound += got;
        }
        _repairAdded += addedThisRound;
        LastRepairDiag = $"第{_repairIter}轮 分量={compNodes.Count} 主网={compNodes[main].Count} 本轮补={addedThisRound} {detail}";
        DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[电网修复] 第{_repairIter}轮: {compNodes.Count} 张网，本轮补中继 {addedThisRound} 座");
        if (addedThisRound == 0) { RemoveUselessIsolatedNodes(compNodes, compOf); LastRepairDiag += " (补不动收尾)"; Finish(); return; } // 补不动了（地形全堵），清掉无覆盖孤岛后收尾避免死循环
        _repairState = 0; // 建成新中继 → 再冷却 → 再查
    }

    /// <summary>4.4.9 收尾清理：修复仍补不动的孤岛里，凡是"冗余"的——不覆盖任何用电设备（纯中继被地形挤成孤岛），
    /// 或它覆盖的设备全都同时被主网节点覆盖（重复覆盖）——直接拆除，它既不供电也不独占覆盖，留着只会让
    /// "全星球一张网"统计多出一个无意义孤网。独占覆盖到设备的孤岛保留（拆了会让设备漏供）。
    /// 用偏大的 coverR 判定是保守安全的：大半径内都没有设备，真实(更小)半径内必然也没有。</summary>
    private void RemoveUselessIsolatedNodes(List<List<Vector3>> compNodes, Dictionary<int, int> compOf)
    {
        if (_factory == null || compNodes.Count <= 1) return;
        int main = 0;
        for (int c = 1; c < compNodes.Count; c++) if (compNodes[c].Count > compNodes[main].Count) main = c;
        var consumers = new List<Vector3>();
        CollectGridConsumers(consumers);
        float coverR = _stationCoverR > 0f ? _stationCoverR : (_stationDesc != null && _stationDesc.powerCoverRadius > 0f ? _stationDesc.powerCoverRadius : 26.5f);
        float r2 = coverR * coverR;
        var mainNodes = compNodes[main];
        int removed = 0;
        for (int c = 0; c < compNodes.Count; c++)
        {
            if (c == main || compNodes[c].Count != 1) continue;
            Vector3 pos = compNodes[c][0];
            // 该孤岛覆盖的设备，是否全都同时被主网覆盖（冗余）？只要有一台是它独占覆盖就保留。
            bool redundant = true;
            for (int m = 0; m < consumers.Count; m++)
            {
                if ((consumers[m] - pos).sqrMagnitude > r2) continue;   // 不归它覆盖
                bool alsoMain = false;
                for (int n = 0; n < mainNodes.Count; n++)
                    if ((consumers[m] - mainNodes[n]).sqrMagnitude <= r2) { alsoMain = true; break; }
                if (!alsoMain) { redundant = false; break; }            // 独占覆盖 → 不能拆
            }
            if (!redundant) continue;
            foreach (var kv in compOf)
                if (kv.Value == c)
                {
                    try { _factory.RemoveEntityWithComponents(kv.Key, false); removed++; } catch { }
                    break;
                }
        }
        if (removed > 0) DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[电网修复] 清理冗余孤岛中继 {removed} 座");
    }

    internal static int LastChainWalk = 0;
    internal static string LastChainCond = "";
    internal static string LastPlaceFailReason = "";

    /// <summary>修复用：在 a、b 两节点间按等弧长展开中继航点并逐个落地（宽探测+自动铺地基）。返回落地数。</summary>
    private int PlaceRepairChain(Vector3 a, Vector3 b, float conn, float margin)
    {
        List<Vector3> walk; List<int> wref; List<Vector3> nodes;
        var pair = new List<Vector3> { a, b };
        PowerGridKit.BuildRelayWalkAnchored(pair, conn, null, _realRadius, conn, margin,
            out walk, out wref, out nodes, rootAnchors: false);
        LastChainWalk = walk.Count;
        var condBefore = new Dictionary<int, int>(_condFails);
        int placed = 0;
        for (int w = 0; w < walk.Count; w++)
        {
            Vector3 wp = walk[w];
            bool ok = false; Vector3 okSpot = wp;
            // 宽探测：48 方位 × 0/1.5/3/4.5/6/7.5m（比主干中继更宽，跨过油井印章建筑/地形障碍）
            for (int t = 0; t < 48 * 6 && !ok; t++)
            {
                Vector3 spot = StationSpot(wp, (t % 48) * (360f / 48f), 1.5f * (t / 48));
                ok = TryPlaceStation(spot); if (ok) okSpot = spot;
            }
            if (!ok)
            {
                // 铺地基后再试一圈（桥面取较高端节点半径，且必须露出海平面——否则垫完仍泡水 cond23）
                float h = Mathf.Max(a.magnitude, b.magnitude);
                float wh = _planet != null ? _planet.waterHeight : 0f;
                if (wh > 0f && h < wh + 0.4f) h = wh + 0.4f;
                h += 0.3f;
                if (FlattenPadAt(wp, h))
                {
                    for (int t = 0; t < 48 * 6 && !ok; t++)
                    {
                        Vector3 spot = StationSpot(wp, (t % 48) * (360f / 48f), 1.5f * (t / 48));
                        ok = TryPlaceStation(spot); if (ok) okSpot = spot;
                    }
                }
            }
            if (!ok)
            {
                // 4.4.9 绕地形侧移：直线航点被水面/陡坡/建筑堵死时，沿垂直于 a→b 弧的方向侧移，
                // 在仍够得着两端（弦距≤conn）的范围内找一块实地把中继"绕"过去——专治跨湖/绕山补链。
                Vector3 perp = Vector3.Cross(wp.normalized, (b - a));
                if (perp.sqrMagnitude > 1e-6f)
                {
                    perp.Normalize();
                    float reach = conn * 0.995f;
                    for (int side = 0; side < 2 && !ok; side++)
                    {
                        Vector3 dir = side == 0 ? perp : -perp;
                        for (float off = 4f; off <= 36f && !ok; off += 4f)
                        {
                            Vector3 spot = (wp + dir * off).normalized * _realRadius;
                            if ((spot - a).magnitude > reach || (spot - b).magnitude > reach) continue;
                            if (TryPlaceStation(spot)) { ok = true; okSpot = spot; }
                        }
                    }
                }
            }
            if (ok)
            {
                placed++;
                _stationDonePos.Add(okSpot);
                _stationDonePoses.Add(new Pose(okSpot, Maths.SphericalRotation(okSpot, 0f)));
            }
        }
        var cs = new System.Text.StringBuilder();
        foreach (var kv in _condFails)
        {
            int before; condBefore.TryGetValue(kv.Key, out before);
            int delta = kv.Value - before;
            if (delta > 0) cs.Append(kv.Key + ":" + delta + " ");
        }
        LastChainCond = cs.ToString();
        return placed;
    }

    /// <summary>
    /// 电网中继航点泡水/低洼时自动铺地基（整平主干复刻原生 BuildTool_Reform.DoFlattenExecute：
    /// ReformSnap 取刷子网格 → ComputeFlattenTerrainReform 算沙土 → FlattenTerrainReform 整平，扣沙土）。
    /// 唯一差异：整平目标高度不取水下地形，改取该航点所属树边起点配电站的半径——
    /// 桥面与岸上配电站平齐、露出水面，中继站落在桥上后原生电力连结自动跨湖成网。
    /// </summary>
    private bool TryFlattenUnderRelay(Vector3 wp)
    {
        var history = GameMain.data.history;
        if (!history.foundationUnlocked) { _gridFlatNoTech++; return false; }
        if (_gridWalkRef == null || _gridWalkIdx >= _gridWalkRef.Count) return false;
        int refIdx = _gridWalkRef[_gridWalkIdx];
        // 4.4.5：桥面高度基准取「新站+既有节点」合并表（航点树边起点可能是油井感应塔/既有配电站）
        var nodeTable = _gridNodePos ?? _stationPosList;
        if (refIdx < 0 || refIdx >= nodeTable.Count) return false;
        return FlattenPadAt(wp, nodeTable[refIdx].magnitude);
    }

    /// <summary>
    /// 配电站大环全失败时的自动铺地基：在 36 个探测方位里选地形最高（最靠岸）的一个，
    /// 铺一块与矿机同高的地基（沙土不足/未解锁地基科技则放弃，计数入中继统计）。
    /// 矿脉占位无法靠整平清除——若点位恰有矿脉，第二轮探测仍失败并按原样跳过。
    /// </summary>
    private bool TryFlattenUnderStation(Vector3 mpos, float distMax)
    {
        var history = GameMain.data.history;
        if (!history.foundationUnlocked) { _gridFlatNoTech++; return false; }
        Vector3 best = default(Vector3);
        float bestH = float.MinValue;
        for (int k = 0; k < StationYawCount; k++)
        {
            Vector3 spot = StationSpot(mpos, k * (360f / StationYawCount), distMax).normalized;
            float h = _planet.data.QueryModifiedHeight(spot);
            if (h > bestH) { bestH = h; best = spot; }
        }
        if (bestH <= 0f) return false;
        // 垫块目标面必须露出海平面：原生地面检查拒收"地形比水面低 >0.27m"的点位（cond 23），
        // 沙洲矿机地面常被海水浅淹（地面 200.0、海平面可 >200.3），垫块只抬 0.3m 仍泡水。
        // 取 max(矿机地面+0.3, 海平面+0.4)——海平面之上必为干地；waterHeight<=0 为无海星球跳过
        float padR = mpos.magnitude + 0.3f;
        float wh = _planet.waterHeight;
        if (wh > 0f && padR < wh + 0.4f) padR = wh + 0.4f;
        bool ok = FlattenPadAt(best, padR);
        DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[垫块诊断] 矿机#{_stationIdx} 地面={mpos.magnitude:F2} 海平面={wh:F2} 垫面={padR:F2} 最高地形={bestH:F2} 方位={best:F2} 整地化={_planet.levelized} 结果={ok}");
        return ok;
    }

    /// <summary>
    /// 整平主干（复刻原生 BuildTool_Reform.DoFlattenExecute：ReformSnap 取刷子网格 →
    /// ComputeFlattenTerrainReform 算沙土 → FlattenTerrainReform 整平，扣沙土）。
    /// 唯一差异：整平目标高度不取水下地形，改取调用方给定的基准半径——
    /// 中继桥面=树边起点配电站高度、配电站地基面=矿机地面高度，露出水面/与岸齐平。
    /// </summary>
    private bool FlattenPadAt(Vector3 wp, float targetRadius)
    {
        if (_flattenPoints == null)
        {
            _flattenPoints = new Vector3[256];
            _flattenIndices = new int[256];
        }
        var platform = _factory.platformSystem;
        platform.EnsureReformData();
        // reformMode 必须 >0（原生整平 dock 传 1）：mode=0 是涂色去重语义，会把
        // (type,color)===(reformType,reformColor) 的格子全部排除——原始地形恰为 (0,0)，
        // 传 0 会导致 cnt 恒 0、整平永远不执行（ReformSnapTo IL_008E/IL_024F 实证）
        int cnt = _planet.aux.ReformSnap(wp, 1, FlattenBrush, 0, 0,
            _flattenPoints, _flattenIndices, platform, out Vector3 center);
        if (cnt <= 0) return false;
        // 关键差异：把整平中心从水下地形抬到基准半径（填海到目标面高度，沙土按填方量计费）
        center = center.normalized * targetRadius;

        float radius = FlattenRadiusFactor * FlattenBrush;
        int costSand = 0, getSand = 0;
        _factory.ComputeFlattenTerrainReform(_flattenPoints, center, radius, cnt,
            ref costSand, ref getSand, 3f, 1f);
        int needSand = costSand - getSand;
        if (needSand > 0 && _player.sandCount < needSand) { _gridFlatNoSand++; return false; }

        // 2026-12-07 游戏更新：FlattenTerrainReform 移除了 out 参数，签名变为
        // (Vector3 center, float radius, int reformSize, bool veinBuried, bool keepVeges, float fade0)
        _factory.FlattenTerrainReform(center, radius, FlattenBrush, false, false, 3f);
        if (needSand > 0) _player.SetSandCount(_player.sandCount - needSand, ESandSource.Reform);
        _gridFlatOk++;
        return true;
    }

    /// <summary>
    /// 落地一座卫星配电站：配电站 landPoints 地面/水检 → 原生 CheckBuildConditions 权威验证
    /// → 扣料（手持/背包/缺料虚影）。不做自动整平、不做掩埋、不做条件放宽——
    /// 不合格就换方位试下一个点。配电站不参与「开采速度」登记（补丁只认 isVeinCollector）。
    /// </summary>
    private bool TryPlaceStation(Vector3 p)
    {
        if (_tool.factory == null)
        {
            LastPlaceFailReason = "factoryNull";
            DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[配电站跳过] BuildTool.factory 为空 pos=" + p);
            return false;
        }
        Quaternion rot = Maths.SphericalRotation(p, 0f);
        Pose pose = new Pose(p, rot);

        // 精确防穿模：配电站碰撞盒 vs 已落地矿机/配电站碰撞盒做 OBB 相交检测。
        //（不用球形最小间距：大矿机机身长条形，粗判半径 20m+ 会把 distMax≤21m 的全部探测位误杀；
        //  障碍缓存是摆放前快照、施工虚影碰撞体未注册，原生校验也拦不住，必须自己查。）
        var sWorld = new GmpBox[_stationBoxes.Length];
        for (int b = 0; b < sWorld.Length; b++) sWorld[b] = _stationBoxes[b].BindToPose(pose);
        for (int m = 0; m < _placedMinerPoses.Count; m++)
        {
            var mp = _placedMinerPoses[m];
            for (int b = 0; b < _buildBoxes.Length; b++)
            {
                var wb = _buildBoxes[b].BindToPose(mp);
                for (int s = 0; s < sWorld.Length; s++)
                    if (GmpGeometry.ObbObb(wb, sWorld[s])) { LastPlaceFailReason = "obbMiner"; return false; }
            }
        }
        for (int m = 0; m < _stationDonePoses.Count; m++)
        {
            var mp = _stationDonePoses[m];
            for (int b = 0; b < _stationBoxes.Length; b++)
            {
                var wb = _stationBoxes[b].BindToPose(mp);
                for (int s = 0; s < sWorld.Length; s++)
                    if (GmpGeometry.ObbObb(wb, sWorld[s])) { LastPlaceFailReason = "obbStation"; return false; }
            }
        }

        for (int i = 0; i < _stationLandPoints.Length; i++)
        {
            Vector3 lp = _stationLandPoints[i];
            lp.y = 0f;
            if (!LandPointOk(pose.position + pose.rotation * lp, _stationLandOffset)) { LastPlaceFailReason = "landPoint"; return false; }
        }

        var preview = _preview;
        preview.ResetAll();
        preview.item = _stationItem;
        preview.desc = _stationDesc;
        preview.lpos = p;
        preview.lrot = rot;
        preview.lpos2 = p;
        preview.lrot2 = rot;
        preview.condition = (EBuildCondition)0;
        GmpCompat.SetTmpInhand(_tool, _stationItem.ID, 1);

        var cmd = _player.controller.cmd;
        Vector3 savedTest = cmd.test;
        var abModel = _player.controller.actionBuild.model;
        int savedCursorState = abModel.cursorState;
        string savedCursorText = abModel.cursorText;
        int savedUiCursor = GmpCompat.GetCursorIndex();
        cmd.test = p;
        try
        {
            _planet.physics.nearColliderLogic.ActiveCollidersInArea(p, _stationFootprint + 16f);
            Physics.SyncTransforms();

            bool ok;
            try
            {
                ok = _tool.CheckBuildConditions() &&
                     preview.condition == (EBuildCondition)0 &&
                     preview.coverObjId == 0;
            }
            catch (Exception ex)
            {
                // 同 TryPlace：补丁叠层的 CheckBuildConditions 偶发 NRE——单探测位跳过，换下一个方位
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[配电站检查异常] 单探测位跳过 pos=" + p + " : " + ex.Message);
                return false;
            }
            if (!ok && preview.condition == EBuildCondition.NeedGround && GroundAboveSeaAll(rot, p))
            {
                // NeedGround(23) 受控例外：原生地面/水检与我们自检的唯一实现差异是
                // QueryTriggerInteraction（原生 Collide、我们 Ignore）——水面碰撞体是触发器时
                // 两边结论不一致，垫块已把地面抬到水线上方仍被原生否决（织女三沙洲矿机实证：
                // 垫面 200.30 > 水线 ≈200.0，24 方位唯一到达原生的探位仍 23）。
                // 用自有射线逐 landPoint 严格复核（地面须高于水线 +0.05）通过时接受该探位；
                // 复核不过照旧回退（绝不摆半淹的配电站）。
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[配电站] 矿机#{_stationIdx} 原生 NeedGround 被水线复核推翻，接受该位 pos={p}");
                ok = true;
            }
            if (!ok)
            {
                int cond = (int)preview.condition;
                _condFails.TryGetValue(cond, out int c0);
                _condFails[cond] = c0 + 1;
                return false;
            }

            bool haveItem = false;
            if (!_ghostOnlyStation) // 配电站科技未解锁 → 只摆虚影
            {
                try
                {
                    if (_player.inhandItemId == _stationItem.ID && _player.inhandItemCount > 0 && _player.UseHandItems(1, out _) > 0)
                        haveItem = true;
                }
                catch (Exception) { }
                if (!haveItem && _player.package != null)
                {
                    int itemId = _stationItem.ID;
                    int cnt = 1;
                    _player.package.TakeTailItems(ref itemId, ref cnt, out _, false);
                    haveItem = itemId != 0; // 原生语义（StorageComponent.TakeTailItems）：取到料 itemId 保持原值，没取到才清零
                    // ↑ 与矿机路径（上方 1378 行）同口径。此处曾误写成 itemId == 0，
                    //   导致「背包有站 → 料被扣走却判定为缺料（白丢一件实物、落地需补料的虚影）」，
                    //   以及「背包无站 → 判定为有料（免费落地实体站、AddPrebuildDataWithComponents 返回 0 时还凭空返还一件）」。
                }
            }

            var pre = default(PrebuildData);
            pre.protoId = (short)_stationItem.ID;
            pre.modelIndex = (short)_stationDesc.modelIndex;
            pre.pos = p;
            pre.pos2 = p;
            pre.rot = rot;
            pre.rot2 = rot;
            pre.itemRequired = haveItem ? 0 : 1;
            int prebuildId = _factory.AddPrebuildDataWithComponents(pre);
            if (prebuildId == 0)
            {
                if (haveItem) _player.TryAddItemToPackage(_stationItem.ID, 1, 0, true, 0, false); // 退款
                return false;
            }
            if (_diagVerbose)
                DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[配电站成功] {(haveItem ? "实体" : "虚影(待材料)")} pos={p}");
            _powerPrebuildIds.Add(prebuildId);
            return true;
        }
        finally
        {
            cmd.test = savedTest;
            abModel.cursorState = savedCursorState;
            abModel.cursorText = savedCursorText;
            GmpCompat.SetCursorIndex(savedUiCursor);
        }
    }

    // ===== 收尾 =====
    private void Finish()
    {
        if (_finished) return;
        CleanupTool();
        RestoreBuriedVeins(); // 取消/收尾时复原所有仍被掩埋的混型矿点（幂等）
        AutoBuildPower();     // 4.4.6 把本工程配电站+中继虚影即时建成，电网当场互联成一张（不留孤岛）
        // 诊断日志：逐簇明细 + 条件失败分布
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < _diag.Count; i++) sb.AppendLine("[诊断] " + _diag[i]);
        if (_condFails.Count > 0)
        {
            sb.Append("[诊断] 原生验证失败 condition 分布: ");
            bool first = true;
            foreach (var kv in _condFails)
            {
                if (!first) sb.Append(", ");
                sb.Append(kv.Key).Append("×").Append(kv.Value);
                first = false;
            }
        }
        if (sb.Length > 0) DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[大矿机全球自动摆放]\n" + sb.ToString());
        DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox($"[大矿机全球自动摆放] 完成: 矿点总数={_nodes.Count} 摆放={_placed}(其中兜底轮 {_fallbackPlaced}) 失败={_failed} 覆盖矿点={_coveredTotal} 簇数={_worksets.Count}(已覆盖跳过={_skipCovered}) 总耗时={_sw.ElapsedMilliseconds}ms 掩埋混型点={_buryCount} 卫星配电站: 成功={_stationPlaced} 失败={_stationFailed} 电网中继: 成功={_relayPlaced} 失败={_relayFailed} 自动铺地基: 成功={_gridFlatOk} 沙土不足={_gridFlatNoSand} 未解锁={_gridFlatNoTech}");
        if (_result == null)
        {
            if (_placed > 0)
            {
                _result = DSPBlueprintOffset.L10n.T(
                    "已摆放 " + _placed + " 台大型采矿机，覆盖 " + _coveredTotal + " 个矿点",
                    "Placed " + _placed + " giant miner(s), covering " + _coveredTotal + " vein point(s)");
                if (_stationPlaced > 0) _result += DSPBlueprintOffset.L10n.T(
                    "，配套 " + _stationPlaced + " 座卫星配电站",
                    ", plus " + _stationPlaced + " satellite substation(s)");
                if (_relayPlaced > 0) _result += DSPBlueprintOffset.L10n.T(
                    "，电网补 " + _relayPlaced + " 座中继配电站",
                    ", grid relay: " + _relayPlaced + " more substation(s)");
                if (_failed > 0) _result += DSPBlueprintOffset.L10n.T(
                    "（另有 " + _failed + " 个位置未通过原生验证）",
                    " (" + _failed + " spot(s) failed vanilla validation)");
            }
            else if (_cancelled)
            {
                _result = DSPBlueprintOffset.L10n.T("大矿机布局已取消", "Giant miner layout cancelled");
            }
            else
            {
                _result = DSPBlueprintOffset.L10n.T(
                    "未找到可摆放大型采矿机的位置（每台需覆盖≥3 个矿点，且不与建筑/地形冲突）",
                    "No valid spot for a giant miner (each needs \u22653 vein points, clear of buildings/terrain)");
            }
        }
        GiantMinerPlacerFeature.NormalizeMiningSpeeds(_planet); // 布局结束再统一一次：覆盖本轮虚影已建成但启动时的统一未覆盖到的
        GiantMinerPlacerFeature.LastStationPlaced = _stationPlaced;
        GiantMinerPlacerFeature.LastStationFailed = _stationFailed;
        GiantMinerPlacerFeature.LastRelayPlaced = _relayPlaced;
        GiantMinerPlacerFeature.LastRelayFailed = _relayFailed;
        GiantMinerPlacerFeature.LastStationSkippedCovered = _stationSkippedCovered;
        _finished = true;
    }

    /// <summary>
    /// 4.4.6：收尾把本工程摆下的配电站+中继虚影驱动原生 BuildFinally 建成实体。电力节点只有「建成」才触发
    /// OnNodeAdded 自动连结——只留虚影时玩家建了矿机/电塔而配电站仍是虚影，各节点自成孤岛（玩家看到多张电网）。
    /// 这里把已扣料(itemRequired==0)的电力虚影立即建成，全星球当场合并成一张网；缺料虚影保留给玩家补料。
    /// </summary>
    private void AutoBuildPower(bool force = false)
    {
        int built = 0;
        foreach (int pid in _powerPrebuildIds)
        {
            if (pid <= 0 || pid >= _factory.prebuildCursor || pid >= _factory.prebuildPool.Length) continue;
            ref var pd = ref _factory.prebuildPool[pid];
            if (pd.id != pid || pd.isDestroyed) continue;
            if (!force && pd.itemRequired > 0) continue;
            try { _factory.BuildFinally(_player, pid, false, false); built++; }
            catch (Exception ex) { DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[大矿机电网] 自动建成配电站#" + pid + " 异常: " + ex.Message); }
        }
        if (built > 0) DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox("[大矿机电网] 自动建成配电站+中继 " + built + " 座，电网即时互联成网");
    }

    /// <summary>修复用：把全星球所有电力虚影（含油井感应塔 2201、其它工程留下的配电站/中继）强制建成，
    /// 与 GridNetworkCensus 同口径（BuildFinally 不看 itemRequired），确保连通分量分析覆盖全部电力节点。</summary>
    private void ForceBuildAllPower()
    {
        if (_factory == null || _factory.prebuildPool == null) return;
        var ids = new List<int>();
        for (int i = 1; i < _factory.prebuildCursor && i < _factory.prebuildPool.Length; i++)
        {
            var pd = _factory.prebuildPool[i];
            if (pd.id != i || pd.isDestroyed) continue;
            int p = pd.protoId;
            if (p == 2201 || p == 2202 || p == 2212 || (p >= 2203 && p <= 2209)) ids.Add(i);
        }
        foreach (int id in ids) { try { _factory.BuildFinally(_player, id, false, false); } catch (Exception) { } }
    }

    private void CleanupTool()
    {
        if (!_toolReady) return;
        try
        {
            if (_savedBuildArea >= 0f) _player.mecha.buildArea = _savedBuildArea;
        }
        catch (Exception) { }
        try { _tool._Free(); } catch (Exception) { }
        _toolReady = false;
    }
}

}
