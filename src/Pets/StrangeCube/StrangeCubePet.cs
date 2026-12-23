// =====================================================================================
// 奇异方块（宠物包）专属实现 —— 不属于宠物框架，框架（PetCatalog/PetUi）不感知本类。
// 由 Pets\StrangeCube\StrangeCube.cs 在启动时注册进 PetCatalog；选「奇异方块」时框架创建本组件
// 所在 GameObject；切换宠物 / 关总开关时框架销毁整个对象（OnDestroy 清理视觉体）。
//
// 模型（方案 A：运行时加载游戏原版 Prefab）：
//   Resources.Load<GameObject>("Vegetation/Decoration/Prefabs/strange-cube") → Instantiate
//   —— 原网格(729 顶点) + 原 VF 着色器（深色立方体 + 青色发光棱纹 + 自带悬浮/自转）全部保留，
//      模组不打包/不分发任何游戏资产文件。加载失败（路径变更/返回 null）回退程序化方块：
//      深色立方体 + 12 条青色自发光棱边（Unlit/Color），不会崩溃或隐身。
//   Prefab 内部子节点自带 y=2 偏移与旋转 → 构建时按 Renderer 包围盒自动居中到视觉容器原点。
//
// 行为（悬浮神秘方块，无腿不抄猫）：机甲静止时方块永不停止——所有空闲态都是绕机甲的轨道（圆/椭圆随机）。
//   状态机 7 态（4 个轨道空闲态 + 3 个动态态）：
//   Follow  跟随：不固定方位——左右/后方随机换位并平滑扫掠，转向带惯性、弹簧滞后跟随，移动时顺速度方向倾斜
//   Fly     机甲低空飞行时同高伴飞（不固定方位游走 + 高度起伏）
//   Orbit   绕机甲盘旋：随机圆/椭圆轨道（半径/方向/角速度每次进入随机），侧倾入弯
//   Pulse   充能：贴身小椭圆快速绕行 + 加速自转（先升后降）+ 微颤
//   Scan    扫描：贴身小椭圆慢速绕机甲观察，俯仰摇摆
//   Hover   大椭圆慢速漂移：最安静的轨道态（超大椭圆 + 极慢角速度 + 高度起伏）
//   Alert   距离过远瞬移回机甲身边后的短暂警觉（快速抖动，唯一非轨道空闲段）
// 常驻：缓慢自转（各状态角速度不同并平滑过渡）；纯客户端视觉，不碰联机同步。
// cfg「奇异方块/StrangeCube」：大小/侧向间距/后向间距/瞬移距离/表演频率。
// 安全：Update 全程 try/catch，出错留痕并停用。
// =====================================================================================
using System;
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal sealed class StrangeCubePet : MonoBehaviour
    {
        private const string Section = "奇异方块/StrangeCube";
        internal const string PrefabPath = "Vegetation/Decoration/Prefabs/strange-cube";
        private const float BaseVisualScale = 1.56f;   // 原模型包围盒约 1.41×1.55×1.44 单位 → 放大 3 倍后边长约 2.34m（0.52 × 3）
        private const float FallbackScale = 1.42f;     // 程序化立方体（边长 1.0）对齐原模型大小
        private const float HoverAlt = 1.15f;          // 默认悬浮高度（方块中心离地）

        private static ConfigEntry<float> _scale;
        private static ConfigEntry<float> _sideOff;
        private static ConfigEntry<float> _backOff;
        private static ConfigEntry<float> _teleportDist;
        private static ConfigEntry<float> _fancyRate;
        internal static BepInEx.Logging.ManualLogSource Log; // 插件入口注入
        internal static string LastError = "not-called";

        public static void Init(ConfigFile cfg)
        {
            _scale = cfg.Bind(Section, "大小", 1f, "奇异方块的体型缩放，1 = 默认体型（v4.8.4 起模型整体缩小 20%，边长约 1.87m）。范围 0.3~3。");
            _sideOff = cfg.Bind(Section, "侧向间距", 3f, "跟随点在机甲侧方多少米。范围 0.5~6。");
            _backOff = cfg.Bind(Section, "后向间距", 2f, "跟随点在机甲后方多少米。范围 0~6。");
            _teleportDist = cfg.Bind(Section, "瞬移距离", 20f, "奇异方块与机甲距离超过该值（米）瞬移回机甲身边并进入警觉。范围 5~60。");
            _fancyRate = cfg.Bind(Section, "表演频率", 1f, "花活（绕圈盘旋/充能旋转/扫描）出现频率倍率，0.2~3，默认 1。");
        }

        // ---- cfg 数值出口 ----
        /// <summary>v4.8.4：模型整体缩小 20%（1 = 原版装饰资产标准体型 × 0.8）。</summary>
        internal const float ModelShrink = 0.8f;

        internal float CfgScale { get { return _scale != null ? Mathf.Clamp(_scale.Value, 0.3f, 3f) : 1f; } }
        internal float CfgSide { get { return _sideOff != null ? Mathf.Clamp(_sideOff.Value, 0.5f, 6f) : 3f; } }
        internal float CfgBack { get { return _backOff != null ? Mathf.Clamp(_backOff.Value, 0f, 6f) : 2f; } }
        internal float CfgTeleport { get { return _teleportDist != null ? Mathf.Clamp(_teleportDist.Value, 5f, 60f) : 20f; } }
        internal float CfgFancy { get { return _fancyRate != null ? Mathf.Clamp(_fancyRate.Value, 0.2f, 3f) : 1f; } }

        internal enum CubeState
        {
            Follow,   // 跟随机甲
            Fly,      // 机甲低空飞行：同高伴飞
            Hover,    // 原地悬浮起伏
            Orbit,    // 绕机甲盘旋
            Pulse,    // 充能加速自转
            Scan,     // 贴近扫描
            Alert,    // 瞬移后警觉抖动
            Mine,     // 机甲挖矿：飞到矿脉上空，同款火花 + 采集抖动
            Build,    // 协助建设：飞到最近虚影上空巡航（真实建造由机甲无人机完成）
            Return,   // 建设收工：全星球虚影建完，从远处飞回机甲身边（不瞬移）
        }

        /// <summary>空闲态绕机甲的轨道图案（v1.3.5：六种花样，每次进入空闲随机抽取）。</summary>
        internal enum OrbitPattern
        {
            Ellipse,    // 经典圆/椭圆
            Spiral,     // 黄金对数螺旋（斐波那契螺旋，展开↔收拢往复）
            Rosette,    // 斐波那契太阳花点阵绕行（137.5° 黄金角步进 + sqrt 半径）
            Lissajous,  // 利萨茹曲线绕行（不同频率比的 3D 花样）
            Lemniscate, // 双纽线（8 字绕行）
            Helix,      // 椭圆轨道 + 大幅垂直起落（螺旋波浪）
        }

        internal GameObject _visual;       // 可见体容器（旋转变换/缩放/挂原版 prefab 实例或程序化方块）
        internal bool UsingPrefab;
        // ---- 自定义模型钩子（CustomMecha 等外部宠物注入）：工厂返回 "ok" 即整段接管模型表现，
        // 接管后跳过自转/摇摆/变色/啄击缩放（机甲模型自带动画，状态色/自转只适用于方块贴图）。
        // （自定义模型注入钩子已随仿真脚手架移除，2026-12-23 正式版合规清理）
        internal bool CustomActive;                              // 本实例当前由自定义模型接管
        internal Vector3 VisFlatVel { get; private set; }        // 接管期间每帧更新的星球切平面速度
        internal CubeState _state = CubeState.Hover;
        internal float _stateT;
        internal float _stateDur = 2.5f;
        internal Vector3 _curPos;
        internal bool _selfDisabled;
        internal string StateName { get { return _state.ToString(); } }
        internal bool VisualExists { get { return _visual != null; } }
        internal bool VisualActive { get { return _visual != null && _visual.activeSelf; } }
        internal bool BubbleActive { get { return _bubbleRoot != null && _bubbleRoot.gameObject.activeSelf; } }
        /// <summary>气泡背景的世界尺寸（米，仿真验证放大效果用）。</summary>
        internal float BubbleScale { get { return _bubbleRoot != null ? 1.7f * _bubbleRoot.localScale.x : 0f; } }

        private bool _posValid;
        private float _t;
        private float _spinYaw;      // 累计自转角（度）
        private float _spinSpeed;    // 平滑后的自转角速度（度/秒）
        private float _orbitAngle;
        private float _orbitRx;      // 当前轨道前后向半径（椭圆长轴分量）
        private float _orbitRy;      // 当前轨道左右向半径（与 Rx 接近=圆，差异大=椭圆）
        private int _orbitDir = 1;   // 轨道方向（1 顺 / -1 逆，每次进入随机）
        private float _orbitSpeed;   // 轨道角速度（弧度/秒，每种空闲态不同区间）

        // ---- v1.3.5 空闲轨道花样：六种绕行图案 + 轨道/自转速度自动快慢 ----
        private OrbitPattern _orbitPattern = OrbitPattern.Ellipse;
        private float _patternT;        // 图案本地时间
        private float _orbSpeedNow;     // 当前有效轨道角速度（含快慢调制，诊断用）
        // 速度快慢调制（轨道 & 自转共用风格，各自独立参数）
        private float _speedModAmp;     // 轨道角速度调制幅度（0.3~0.55）
        private float _speedModFreq;    // 调制频率
        private float _speedModPhase;
        private float _spinModAmp;      // 自转调制幅度（0.35~0.65）
        private float _spinModFreq;
        private float _spinModPhase;
        // 黄金螺旋（Fibonacci spiral）参数
        private float _spiralRMin, _spiralRMax;
        private float _spiralS;         // 当前展开弧长（θ 单位）
        private float _spiralSMax;      // 最大展开
        private int _spiralSign = 1;
        // 太阳花（斐波那契点阵）参数
        private float _rosStep;         // 当前步（每步一个小弧段）
        private float _rosRate;         // 步/秒
        private const float GOLDEN_ANGLE = 2.39996323f; // 137.50776°
        private const int ROS_CYCLE = 36;
        private float _rosRMin, _rosRMax;
        // 利萨茹参数
        private int _lissA, _lissB;
        private float _lissPhase;
        // 螺旋波浪（垂直起落）参数
        private float _helixAmp, _helixFreq;
        private float _followAngle;        // 当前跟随方位角（弧度：0=正后方，正=右侧，负=左侧）
        private float _followAngleTarget;  // 目标方位角（每次随机换位，左右/后方不固定）
        private float _followAngleRate;    // 方位扫掠角速度（弧度/秒）
        private float _followAngleTimer;   // 距离下次换位（秒）
        private float _followRadius;       // 当前跟随半径（平滑趋近目标半径）
        private float _followRadiusTarget;
        private float _followSeed;         // 呼吸/高度起伏相位种子（每次进入随机）
        private Vector3 _followRefFwd;     // 平滑后的跟随参考朝向（转向带惯性，不瞬间锁死）
        private Vector3 _followVel;        // SmoothDamp 速度（跟随轨迹带滞后与缓冲）
        private bool _followInit;
        private bool _followHeadingReset;
        private bool _followChooseNow;

        internal float FollowAngleDeg { get { return _followAngle * Mathf.Rad2Deg; } }
        internal float FollowTargetDeg { get { return _followAngleTarget * Mathf.Rad2Deg; } }
        internal float FollowRadius { get { return _followRadius; } }
        internal string OrbitPatternName { get { return _orbitPattern.ToString(); } }
        internal float SpinNow { get { return _spinSpeed; } }
        internal float OrbSpeedNow { get { return _orbSpeedNow; } }
        internal bool PosValid { get { return _posValid; } }
        internal float TickT { get { return _t; } }
        private Vector3 _lastMechaPos;
        private Vector3 _lastFwd = Vector3.forward;
        private float _tiltX, _tiltZ; // 状态姿态倾斜（平滑）
        private bool _pulseQueued;    // 协助产出脉冲待播（火花 + 抖一下）
        private int _pulseEffect;     // 待播特效 id
        private float _punchT;        // 采集"啄击"动画剩余时间
        private Vector3 _mineTarget;  // 挖矿悬停点（世界坐标）
        private int _mineItemId;      // 当前挖矿脉的产物（气泡图标用）
        private Vector3 _buildTarget; // 协助建设巡航点（世界坐标）
        internal Vector3 BuildTargetWorld => _buildTarget; // 测试钩子读取
        private float _buildBurstT;   // 建设巡航时的火花节奏
        private Transform _bubbleRoot;    // 挖矿气泡（世界空间，朝向相机）
        private SpriteRenderer _bubbleIcon;
        private static Sprite _bubbleCircle;
        private float _bubblePopT;        // 每挖到 1 个矿：气泡弹一下（0.28s 回弹计时器）
        // --- 模型贴图重着色（v1.3）：不外加罩子，直接改本体贴图里"蓝色部分"的色相 ---
        private Material[] _tintMats;      // 克隆出的本体材质实例（_MainTex 指向 _liveTex）
        private Texture2D _baseTex;        // 原始贴图的可读降采样副本（128²）
        private Texture2D _liveTex;        // 每帧重着色输出，赋给材质 _MainTex（v1.3b 起弃用，保留字段兼容）
        private Texture2D _emisTex;        // 发光缝遮罩贴图（白×alpha 阈值化），赋给材质 _EmissionMap
        internal static int _satSampleIdx = -1; // 饱和度最高像素索引（诊断采样点：换色的直接证据）
        private float _baseHue = 210f;     // 实测的本体蓝色基准色相（度）
        private float _tintHue = -1f;      // 当前已应用目标色相（度；-1=未初始化）
        private float _tintSatMul = 1f;    // 当前已应用饱和度系数（白色阶段 <0.1）
        internal static string TintState = "cycle"; // 诊断：red=战斗还击中 / green=派无人机建设中 / cycle=待机五色轮换
        internal Vector3 _dbgFollow; internal float _dbgMove; internal float _dbgSpeed; internal float _dbgDistM;

        private void OnEnable()
        {
            if (StrangeCubeAssist.OnMinePulse == null) StrangeCubeAssist.OnMinePulse = HandleMinePulse;
        }

        private void HandleMinePulse(int effectId)
        {
            _pulseQueued = true;
            _pulseEffect = effectId;
            _bubblePopT = 0.28f;   // 挖一个矿，气泡弹一次
        }

        private void Update()
        {
            if (_selfDisabled) return;
            try { Tick(); }
            catch (Exception ex)
            {
                _selfDisabled = true;
                if (_visual != null) _visual.SetActive(false);
                LastError = "tick-" + ex.GetType().Name + ":" + ex.Message;
                if (Log != null) Log.LogError("[Pets] 奇异方块停用（异常）: " + ex);
                else UnityEngine.Debug.LogError("[Pets] 奇异方块停用（异常）: " + ex);
            }
        }

        private void Tick()
        {
            Player player = GameMain.mainPlayer;
            if (player == null)
            {
                if (_visual != null && _visual.activeSelf) _visual.SetActive(false);
                UpdateBubble(false, Vector3.up);
                _posValid = false;
                return;
            }
            if (_visual == null) BuildVisual();
            if (_visual == null) { _selfDisabled = true; return; }

            // ---- 航行模式：不在任何星球上（星际航行）→ 隐藏宠物（只在行星/气态巨星表面显示）----
            if (GameMain.localPlanet == null)
            {
                if (_visual.activeSelf) _visual.SetActive(false);
                UpdateBubble(false, Vector3.up);
                _posValid = false;
                _lastMechaPos = Vector3.zero;
                return;
            }
            if (!_visual.activeSelf) _visual.SetActive(true);

            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            _t += dt;
            _stateT += dt;

            Vector3 mpos = player.position;
            Transform mtr = player.transform;

            // 根对象保持顶层（DontDestroyOnLoad 语义不能被星球挂载破坏：星际航行时旧星球
            // 会被卸载/失活，挂在其下的宠物根会被连带销毁或停摆——落地后宠物就再也出不来，
            // 这就是「航行结束降落后方块不出现」的根因）。方块位置每帧从机甲重推，
            // 星球自转的补偿由逐帧重算天然完成，无需挂到星球下。
            if (transform.parent != null) transform.SetParent(null, true);

            // 机甲真实移动速度（星球本地系、切平面分量；避免星球自转被误判为移动）
            var lp = GameMain.localPlanet;
            Vector3 mposMeasure = mpos;
            if (lp != null && lp.gameObject != null)
            {
                Transform ptr = lp.gameObject.transform;
                mposMeasure = Quaternion.Inverse(ptr.rotation) * (mpos - ptr.position);
            }
            float speed = 0f;
            if (_lastMechaPos != Vector3.zero)
            {
                Vector3 dv = mposMeasure - _lastMechaPos;
                Vector3 lUp = mposMeasure.sqrMagnitude > 1e-4f ? mposMeasure.normalized : Vector3.up;
                dv -= lUp * Vector3.Dot(dv, lUp);
                speed = dv.magnitude / Mathf.Max(0.0001f, Time.deltaTime);
            }
            _lastMechaPos = mposMeasure;

            // 切平面坐标系：up = 球面径向；fwd/right 投影到切平面
            Vector3 up = mpos.sqrMagnitude > 1e-4f ? mpos.normalized : Vector3.up;
            Vector3 fwd = mtr.forward - up * Vector3.Dot(mtr.forward, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = _lastFwd;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward - up * Vector3.Dot(Vector3.forward, up);
            fwd.Normalize();
            _lastFwd = fwd;
            Vector3 right = Vector3.Cross(up, fwd);

            float mechaAlt = mpos.magnitude - GroundRadius(up, mpos.magnitude);
            bool mechaFlying = mechaAlt > 1.5f;

            // ---- 机甲挖矿检测：机甲瞄准矿脉 → 方块飞到矿脉上空（Mine 态）----
            bool miningVein = false;
            Vector3 veinWorld = Vector3.zero;
            try
            {
                var mine = player.controller != null ? player.controller.actionMine : null;
                var fac = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (mine != null && mine.miningType == EObjectType.Vein && mine.miningId > 0 && fac != null)
                {
                    VeinData vein = fac.veinPool[mine.miningId];
                    if (vein.id == mine.miningId && vein.pos.sqrMagnitude > 1f)
                    {
                        Transform lpt = (lp != null && lp.gameObject != null) ? lp.gameObject.transform : null;
                        veinWorld = lpt != null ? lpt.TransformPoint(vein.pos) : vein.pos;
                        miningVein = true;
                        try { var vp = LDB.veins.Select((int)vein.type); _mineItemId = vp != null ? vp.MiningItem : 0; }
                        catch (Exception) { _mineItemId = 0; }
                    }
                }
            }
            catch (Exception) { }
            if (miningVein)
            {
                Vector3 toM = mpos - veinWorld;
                toM -= up * Vector3.Dot(toM, up);
                if (toM.sqrMagnitude > 1e-4f) toM = toM.normalized * 1.0f; else toM = right * 0.8f;
                _mineTarget = SnapHover(veinWorld + toM, 1.0f);
                if (_state != CubeState.Mine) Enter(CubeState.Mine);
            }
            else if (_state == CubeState.Mine)
            {
                Enter(speed > 0.4f ? CubeState.Follow : PickIdle());
            }

            // ---- 协助建设：assist 每 2 秒全星球扫描绿色虚影 → 方块自行飞过去建造 ----
            bool buildingGhost = false;
            if (!miningVein && StrangeCubeAssist.AssistBuilding)
            {
                // v1.3.1：仅在存在空闲目标(BuildTargetId>0)时才飞往虚影悬停；无空闲（全被机甲
                // 无人机在建或已建完）时平滑飞回机甲旁，不再守着过期虚影位置傻等。
                if (StrangeCubeAssist.BuildTargetId > 0)
                {
                    Transform lpt = (lp != null && lp.gameObject != null) ? lp.gameObject.transform : null;
                    Vector3 ghostWorld = lpt != null ? lpt.TransformPoint(StrangeCubeAssist.BuildTargetPos) : StrangeCubeAssist.BuildTargetPos;
                    // v1.2 修复：不再飞到虚影正上方——高建筑会顶到建筑本体/被遮挡导致无人机派发异常。
                    // 改为虚影旁 2m 范围内悬停（以机甲→虚影方向为基准的侧向偏移，位置稳定不抖）。
                    Vector3 offDir = mpos - ghostWorld;
                    offDir -= up * Vector3.Dot(offDir, up);
                    if (offDir.sqrMagnitude < 1e-4f) offDir = right;
                    offDir.Normalize();
                    _buildTarget = SnapHover(ghostWorld + offDir * 2.0f, 1.2f);
                    buildingGhost = true;
                }
            }
            if (buildingGhost)
            {
                if (_state != CubeState.Build) Enter(CubeState.Build);
            }
            else if (_state == CubeState.Build)
            {
                // 全星球绿色可建造虚影全部建完 → 平滑飞回机甲边上（Return 态，不瞬移）
                Enter(CubeState.Return, 9999f);
            }

            // ---- 跟随目标：不固定方位（左右/后方随机换位并缓慢扫掠）+ 半径呼吸 + 转向参考惯性 ----
            if (_state == CubeState.Follow || _state == CubeState.Fly) StepFollowMotion(dt, fwd, up);
            if (_followRefFwd.sqrMagnitude < 1e-4f) _followRefFwd = fwd;
            Vector3 radDir = -_followRefFwd * Mathf.Cos(_followAngle) + Vector3.Cross(up, _followRefFwd) * Mathf.Sin(_followAngle);
            if (radDir.sqrMagnitude < 1e-4f) radDir = -fwd;
            float breatheR = Mathf.Sin(_t * 1.15f + _followSeed) * 0.30f + Mathf.Sin(_t * 2.35f + 1.3f) * 0.10f;
            float followR = Mathf.Max(2.25f, _followRadius + breatheR);
            Vector3 follow = SnapHover(mpos + radDir * followR, HoverAltForState());

            // 伴飞目标（不贴地，跟随机甲高度附近；同样不固定方位，带上下起伏）
            float flyR = followR + Mathf.Max(0.4f, CfgSide * 0.12f);
            Vector3 flyTarget = mpos + radDir * flyR + up * (Mathf.Sin(_t * 1.9f + _followSeed) * 0.45f);

            float distToMecha = Vector3.Distance(_curPos, mpos);
            bool far = distToMecha > CfgTeleport;

            // ---- 状态切换 ----
            bool idle = _state == CubeState.Hover || _state == CubeState.Orbit || _state == CubeState.Pulse || _state == CubeState.Scan;
            if (mechaFlying && !miningVein && _state != CubeState.Build && _state != CubeState.Return)
            {
                if (_state != CubeState.Fly) Enter(CubeState.Fly, 9999f);
            }
            else if (_state == CubeState.Fly)
            {
                Enter(speed > 0.4f ? CubeState.Follow : PickIdle());
            }
            if (!mechaFlying && speed > 0.4f && idle) Enter(CubeState.Follow);
            // 空闲轨道态只在离机甲本体过远时才召回（轨道半径本身 3~7m，不能拿跟随点距离判断，否则永远转不起来）
            if (!mechaFlying && idle && Vector3.Distance(_curPos, mpos) > CfgSide + 8f) Enter(CubeState.Follow);
            // 超距召回：Build/Return 态豁免——方块正赶往远处虚影或正在归队，不许被传送拽回
            if (far && !mechaFlying && _state != CubeState.Build && _state != CubeState.Return)
            {
                _curPos = follow;
                _posValid = true;
                if (_state != CubeState.Alert) Enter(CubeState.Alert, 0.5f);
            }

            switch (_state)
            {
                case CubeState.Alert:
                    if (_stateT >= _stateDur) Enter(speed > 0.4f ? CubeState.Follow : PickIdle());
                    break;
                case CubeState.Follow:
                    if (speed < 0.4f && _stateT > 1.0f && distToMecha < 8f) Enter(PickIdle());
                    break;
                case CubeState.Return:
                {
                    // 用切平面水平距离判定归队完成：机甲站在高地/低空时垂直分量不该阻止收敛（v1.2 修复）
                    Vector3 d3 = _curPos - mpos;
                    float hDist = (d3 - up * Vector3.Dot(d3, up)).magnitude;
                    if (hDist < 6f) Enter(speed > 0.4f ? CubeState.Follow : PickIdle());
                    break;
                }
                case CubeState.Hover:
                case CubeState.Orbit:
                case CubeState.Pulse:
                case CubeState.Scan:
                    if (_stateT >= _stateDur) Enter(speed > 0.4f ? CubeState.Follow : PickIdle());
                    break;
            }

            // ---- 位置推进 ----
            Vector3 prevPos = _curPos;
            Vector3 target = follow;
            float moveSpeed = 9f;
            switch (_state)
            {
                case CubeState.Follow:
                {
                    target = follow;
                    // 弹簧滞后跟随：转向/加减速时机甲先动、方块带一点惯性划弧跟上（不再逐帧刚性锁死）
                    float st = Mathf.Clamp(2.1f / Mathf.Max(speed, 5f), 0.12f, 0.34f);
                    float maxSpd = Mathf.Max(14f, speed * 1.55f + 5f);
                    if (_posValid) _curPos = Vector3.SmoothDamp(_curPos, target, ref _followVel, st, maxSpd, dt);
                    break;
                }
                case CubeState.Fly:
                {
                    target = flyTarget;
                    float st = Mathf.Clamp(2.4f / Mathf.Max(speed, 8f), 0.07f, 0.24f);
                    float maxSpd = Mathf.Max(20f, speed * 1.5f + 8f);
                    if (_posValid) _curPos = Vector3.SmoothDamp(_curPos, target, ref _followVel, st, maxSpd, dt);
                    break;
                }
                case CubeState.Orbit:
                case CubeState.Pulse:
                case CubeState.Scan:
                case CubeState.Hover:
                {
                    // 空闲态全部走轨道：机甲静止时方块永不停止；图案/参数/快慢调制每次进入随机
                    _patternT += dt;
                    // 轨道角速度自动快慢：0.3~0.55 幅度的正弦调制（用户要求「绕行机甲速度自动快慢」）
                    float spdMod = 1f + _speedModAmp * Mathf.Sin(_t * _speedModFreq + _speedModPhase);
                    _orbSpeedNow = _orbitSpeed * _orbitDir * spdMod;
                    _orbitAngle += dt * _orbSpeedNow;
                    Vector3 off;
                    switch (_orbitPattern)
                    {
                        case OrbitPattern.Spiral:
                        {
                            // 黄金对数螺旋：r = rMin·e^(b·S)，b=ln(φ)/(π/2)；S 在 [0,SMax] 往复
                            _spiralS += dt * _orbitSpeed * spdMod * _spiralSign;
                            if (_spiralS < 0f) { _spiralS = 0f; _spiralSign = 1; }
                            else if (_spiralS > _spiralSMax) { _spiralS = _spiralSMax; _spiralSign = -1; }
                            float r = _spiralRMin * Mathf.Pow(1.618034f, _spiralS * 4f / Mathf.PI);
                            float th = _orbitAngle + _spiralS * _spiralSign;
                            off = fwd * (Mathf.Cos(th) * r) + right * (Mathf.Sin(th) * r);
                            break;
                        }
                        case OrbitPattern.Rosette:
                        {
                            // 斐波那契太阳花：每步角度 +137.5°（黄金角）、半径 sqrt(n/cycle)，
                            // 步间用 smoothstep 插值出连续弧线；周期回卷保证半径在 [rMin,rMax] 循环
                            _rosStep += dt * _rosRate * spdMod;
                            int n = (int)_rosStep;
                            float frac = Mathf.SmoothStep(0f, 1f, _rosStep - n);
                            float a1 = n * GOLDEN_ANGLE;
                            float a2 = (n + 1) * GOLDEN_ANGLE;
                            float r1 = _rosRMin + (_rosRMax - _rosRMin) * Mathf.Sqrt((n % ROS_CYCLE) / (float)(ROS_CYCLE - 1));
                            float r2 = _rosRMin + (_rosRMax - _rosRMin) * Mathf.Sqrt(((n + 1) % ROS_CYCLE) / (float)(ROS_CYCLE - 1));
                            float ang = a1 + (a2 - a1) * frac;
                            float rad = r1 + (r2 - r1) * frac;
                            off = fwd * (Mathf.Cos(ang) * rad) + right * (Mathf.Sin(ang) * rad);
                            break;
                        }
                        case OrbitPattern.Lissajous:
                        {
                            // 利萨茹：前后向/左右向不同频率比 + 相位差 → 稳定的 3D 花样轨迹
                            float w = _orbitSpeed * _orbitDir * spdMod;
                            off = fwd * (_orbitRx * Mathf.Sin(_lissA * w * _patternT + _lissPhase))
                                + right * (_orbitRy * Mathf.Sin(_lissB * w * _patternT));
                            break;
                        }
                        case OrbitPattern.Lemniscate:
                        {
                            // 双纽线（8 字）：x=R·cosθ，z=R·0.55·sinθ·cosθ
                            off = fwd * (_orbitRx * Mathf.Cos(_orbitAngle))
                                + right * (_orbitRx * 0.55f * Mathf.Sin(_orbitAngle) * Mathf.Cos(_orbitAngle));
                            break;
                        }
                        case OrbitPattern.Helix:
                        {
                            // 椭圆轨道 + 大幅垂直起落（起伏量在 HoverAltForState 里叠加）
                            off = fwd * (Mathf.Cos(_orbitAngle) * _orbitRx) + right * (Mathf.Sin(_orbitAngle) * _orbitRy);
                            break;
                        }
                        default:
                            off = fwd * (Mathf.Cos(_orbitAngle) * _orbitRx) + right * (Mathf.Sin(_orbitAngle) * _orbitRy);
                            break;
                    }
                    target = SnapHover(mpos + off, HoverAltForState());
                    if (_posValid) _curPos = Vector3.MoveTowards(_curPos, target, 10f * dt);
                    break;
                }
                case CubeState.Alert:
                    target = _curPos;
                    break;
                case CubeState.Mine:
                    target = _mineTarget;
                    moveSpeed = Mathf.Max(14f, (target - _curPos).magnitude * 3.2f);
                    if (_posValid) _curPos = Vector3.MoveTowards(_curPos, target, moveSpeed * dt);
                    break;
                case CubeState.Build:
                    target = SnapHover(_buildTarget, 1.6f);
                    moveSpeed = Mathf.Max(14f, (target - _curPos).magnitude * 3.0f);
                    if (_posValid) _curPos = Vector3.MoveTowards(_curPos, target, moveSpeed * dt);
                    break;
                case CubeState.Return:
                    // 机甲在高处（低空飞行/站在高地）时直接飞向机甲本体，否则贴地目标点会让
                    // 三维距离卡在「机甲离地高度」上永远 >6m 不收敛（v1.2 修复）
                    target = mechaFlying ? flyTarget : follow;
                    moveSpeed = Mathf.Max(18f, (target - _curPos).magnitude * 2.2f);
                    if (_posValid) _curPos = Vector3.MoveTowards(_curPos, target, moveSpeed * dt);
                    _dbgFollow = target; _dbgSpeed = moveSpeed; _dbgDistM = (target - _curPos).magnitude;
                    break;
            }

            if (_state != CubeState.Fly)
            {
                // 贴地悬浮：沿径向拍回「地形高度 + 当前悬浮高度」（含各状态起伏）
                _curPos = SnapHover(_curPos, HoverAltForState());
            }
            _posValid = true;
            transform.position = _curPos;
            _dbgMove = (_curPos - prevPos).magnitude;
            UpdateBubble(_state == CubeState.Mine && miningVein, up);

            // ---- 产出脉冲：方块位置放与机甲同款采矿火花 + "啄击"动画 ----
            if (_pulseQueued)
            {
                _pulseQueued = false;
                _punchT = 0.22f;
                try
                {
                    if (_pulseEffect > 0)
                    {
                        // 根对象不再挂星球下：特效需要的星球本地坐标在此显式换算（与原 localPosition 同值）
                        Transform lpt = (lp != null && lp.gameObject != null) ? lp.gameObject.transform : null;
                        Vector3 wpos = transform.position;
                        Vector3 lpos = lpt != null ? Quaternion.Inverse(lpt.rotation) * (wpos - lpt.position) : wpos;
                        VFEffectEmitter.Emit(_pulseEffect, lpos, Maths.SphericalRotation(lpos, 0f));
                    }
                }
                catch (Exception) { }
            }
            if (_punchT > 0f) _punchT = Mathf.Max(0f, _punchT - dt);

            // ---- 建设巡航：到位后按 0.5s 节奏「啄击」（施工感）----
            if (_state == CubeState.Build)
            {
                _buildBurstT -= dt;
                if (_buildBurstT <= 0f)
                {
                    _buildBurstT = 0.5f;
                    _punchT = 0.22f;
                }
            }

            // ---- 自转（各状态目标角速度不同，平滑过渡）----
            float spinTarget;
            switch (_state)
            {
                case CubeState.Follow: spinTarget = 65f; break;
                case CubeState.Fly: spinTarget = 120f; break;
                case CubeState.Orbit: spinTarget = 100f; break;
                case CubeState.Pulse:
                {
                    float k = Mathf.Clamp01(_stateT / Mathf.Max(0.1f, _stateDur));
                    float env = Mathf.Sin(k * Mathf.PI);
                    spinTarget = 30f + 620f * env * env;
                    break;
                }
                case CubeState.Scan: spinTarget = 22f; break;
                case CubeState.Alert: spinTarget = 300f * Mathf.Clamp01(1f - _stateT / Mathf.Max(0.1f, _stateDur)); break;
                case CubeState.Mine: spinTarget = 240f; break;
                case CubeState.Build: spinTarget = 200f; break;
                case CubeState.Return: spinTarget = 110f; break;
                default: spinTarget = 38f; break; // Hover
            }
            // 自转速度自动快慢（用户要求）：空闲态叠加 0.35~0.65 幅度的正弦调制
            bool idleState = _state == CubeState.Hover || _state == CubeState.Orbit || _state == CubeState.Pulse || _state == CubeState.Scan;
            if (idleState) spinTarget *= 1f + _spinModAmp * Mathf.Sin(_t * _spinModFreq + _spinModPhase);
            _spinSpeed = Mathf.Lerp(_spinSpeed, spinTarget, 1f - Mathf.Exp(-5f * dt));
            _spinYaw = Mathf.Repeat(_spinYaw + _spinSpeed * dt, 360f);

            // ---- 姿态：切平面基 + 自转偏航 + 状态摇摆 + 速度前倾 ----
            float wobX = 0f, wobZ = 0f;
            switch (_state)
            {
                case CubeState.Hover: wobX = Mathf.Sin(_t * 1.3f) * 5f; wobZ = Mathf.Sin(_t * 0.9f + 0.7f) * 6f; break;
                case CubeState.Orbit: wobZ = -12f; break; // 向心内倾
                case CubeState.Pulse: wobX = Mathf.Sin(_t * 26f) * 2.0f; wobZ = Mathf.Sin(_t * 31f) * 2.0f; break;
                case CubeState.Scan: wobX = Mathf.Sin(_t * 2.3f) * 12f; wobZ = Mathf.Sin(_t * 1.1f + 0.5f) * 10f; break;
                case CubeState.Alert: wobZ = Mathf.Sin(_t * 46f) * 7f; wobX = Mathf.Sin(_t * 39f) * 4f; break;
                case CubeState.Mine:
                {
                    float punch = _punchT > 0f ? Mathf.Sin(Mathf.PI * _punchT / 0.22f) : 0f;
                    wobX = Mathf.Sin(_t * 33f) * 5f + punch * 9f;
                    wobZ = Mathf.Sin(_t * 27f + 1f) * 5f + punch * 7f;
                    break;
                }
            }
            _tiltX = Mathf.Lerp(_tiltX, wobX, 1f - Mathf.Exp(-8f * dt));
            _tiltZ = Mathf.Lerp(_tiltZ, wobZ, 1f - Mathf.Exp(-8f * dt));

            // ---- 自定义模型接管：位置层照旧（悬浮/轨道/跟随全复用），表现层交给 Tick 钩子 ----
            if (CustomActive)
            {
                Vector3 cvel = (_curPos - prevPos) / Mathf.Max(1e-4f, dt);
                Vector3 cflat = cvel - up * Vector3.Dot(cvel, up);
                VisFlatVel = cflat;
                return;
            }

            Quaternion baseRot = Quaternion.LookRotation(fwd, up);
            Quaternion q = baseRot * Quaternion.Euler(_tiltX, _spinYaw, _tiltZ);
            if (_state != CubeState.Alert)
            {
                Vector3 vel = (_curPos - prevPos) / Mathf.Max(1e-4f, dt);
                Vector3 flatVel = vel - up * Vector3.Dot(vel, up);
                if (flatVel.magnitude > 0.3f)
                {
                    float tiltDeg = Mathf.Clamp(flatVel.magnitude * 1.15f, 0f, 16f);
                    Vector3 axis = Vector3.Cross(up, flatVel.normalized);
                    if (axis.sqrMagnitude > 1e-6f) q = Quaternion.AngleAxis(tiltDeg, axis.normalized) * q;
                }
            }
            _visual.transform.rotation = q;
            float vs = BaseVisualScale * ModelShrink * CfgScale * (UsingPrefab ? 1f : FallbackScale);
            if (_punchT > 0f) vs *= 1f + 0.14f * Mathf.Sin(Mathf.PI * _punchT / 0.22f); // 啄击缩放
            _visual.transform.localScale = Vector3.one * vs;
            UpdateTint();
        }

        private float HoverAltForState()
        {
            switch (_state)
            {
                case CubeState.Hover: return HoverAlt + Mathf.Sin(_t * 1.7f) * 0.12f;
                case CubeState.Follow: return HoverAlt + 0.05f + Mathf.Sin(_t * 1.9f + _followSeed) * 0.15f;
                case CubeState.Orbit: return HoverAlt + 0.18f + Mathf.Sin(_t * 2.2f) * 0.12f
                    + (_orbitPattern == OrbitPattern.Helix ? _helixAmp * Mathf.Sin(_t * _helixFreq) : 0f);
                case CubeState.Pulse: return HoverAlt + 0.08f + Mathf.Sin(_t * 9f) * 0.05f;
                case CubeState.Scan: return HoverAlt + 0.25f + Mathf.Sin(_t * 1.2f) * 0.08f;
                case CubeState.Alert: return HoverAlt + 0.10f + Mathf.Sin(_t * 18f) * 0.03f;
                case CubeState.Mine: return 1.0f + Mathf.Sin(_t * 12f) * 0.04f;
                case CubeState.Build: return 1.6f + Mathf.Sin(_t * 6f) * 0.10f;
                case CubeState.Return: return HoverAlt + 0.5f;
                default: return HoverAlt;
            }
        }

        /// <summary>跟随基准半径：随「侧向间距/后向间距」配置缩放，下限兼顾放大后的模型体型。</summary>
        private float BaseFollowRadius()
        {
            return Mathf.Clamp(2.25f + CfgSide * 0.24f + CfgBack * 0.12f, 2.45f, 7.0f);
        }

        /// <summary>
        /// 跟随游走：参考朝向平滑滞后（转弯不瞬间扳死）、方位角定时随机换边并缓慢扫掠、
        /// 半径缓慢呼吸变化；左右侧/后方都可能出现，不再固定右后方。
        /// </summary>
        private void StepFollowMotion(float dt, Vector3 fwd, Vector3 up)
        {
            if (dt <= 0f) return;
            if (!_followInit)
            {
                _followInit = true;
                float sign = UnityEngine.Random.value < 0.5f ? 1f : -1f;
                _followAngle = sign * UnityEngine.Random.Range(35f, 108f) * Mathf.Deg2Rad;
                _followAngleTarget = _followAngle;
                _followAngleRate = UnityEngine.Random.Range(0.75f, 1.25f);
                _followAngleTimer = UnityEngine.Random.Range(2.8f, 5.0f);
                float baseR = BaseFollowRadius();
                _followRadius = baseR + UnityEngine.Random.Range(-0.15f, 0.45f);
                _followRadiusTarget = _followRadius;
                _followSeed = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                _followRefFwd = fwd;
                _followHeadingReset = false;
                _followChooseNow = false;
            }
            if (_followHeadingReset)
            {
                _followRefFwd = fwd;
                _followHeadingReset = false;
            }
            if (_followChooseNow)
            {
                _followChooseNow = false;
                PickFollowBearing();
            }
            if (_followRefFwd.sqrMagnitude < 1e-4f) _followRefFwd = fwd;
            Vector3 rf = Vector3.Slerp(_followRefFwd, fwd, 1f - Mathf.Exp(-2.6f * dt));
            rf -= up * Vector3.Dot(rf, up);
            if (rf.sqrMagnitude < 1e-4f) rf = fwd;
            else rf.Normalize();
            _followRefFwd = rf;

            _followAngleTimer -= dt;
            if (_followAngleTimer <= 0f) PickFollowBearing();
            _followAngle = Mathf.MoveTowards(_followAngle, _followAngleTarget, _followAngleRate * dt);
            _followRadius = Mathf.MoveTowards(_followRadius, _followRadiusTarget, 0.9f * dt);
        }

        /// <summary>随机挑下一个跟随方位（偏重切换左右侧；偶尔贴近正后方），并随机新半径与换位间隔。</summary>
        private void PickFollowBearing()
        {
            float mag = UnityEngine.Random.value < 0.12f
                ? UnityEngine.Random.Range(6f, 26f)
                : UnityEngine.Random.Range(36f, 116f);
            float cur = _followAngleTarget;
            float sign;
            if (Mathf.Abs(cur) < 0.2f) sign = UnityEngine.Random.value < 0.5f ? 1f : -1f;
            else sign = UnityEngine.Random.value < 0.68f ? -Mathf.Sign(cur) : Mathf.Sign(cur);
            float target = sign * mag * Mathf.Deg2Rad;
            if (Mathf.Abs(target - cur) < 0.45f)
            {
                sign = -sign;
                target = sign * UnityEngine.Random.Range(55f, 110f) * Mathf.Deg2Rad;
            }
            _followAngleTarget = target;
            _followAngleRate = UnityEngine.Random.Range(0.75f, 1.25f);
            _followAngleTimer = UnityEngine.Random.Range(3.0f, 5.8f);
            _followRadiusTarget = Mathf.Max(2.3f, BaseFollowRadius() + UnityEngine.Random.Range(-0.35f, 0.85f));
        }

        private void Enter(CubeState s) { Enter(s, -1f); }

        private void Enter(CubeState s, float dur)
        {
            CubeState prev = _state;
            _state = s;
            _stateT = 0f;
            if ((s == CubeState.Follow && prev != CubeState.Follow) ||
                (s == CubeState.Fly && prev != CubeState.Fly && prev != CubeState.Follow))
            {
                // 每次进入跟随/伴飞：清掉旧惯性，朝向重新对齐，并立即随机挑一个新方位
                _followVel = Vector3.zero;
                _followHeadingReset = true;
                _followChooseNow = _followInit;
            }
            if (s == CubeState.Orbit || s == CubeState.Pulse || s == CubeState.Scan || s == CubeState.Hover)
                RollOrbit(s);   // 每次进入空闲轨道：随机圆/椭圆 + 随机方向 + 随机角速度
            if (dur > 0f) { _stateDur = dur; return; }
            switch (s)
            {
                case CubeState.Alert: _stateDur = 0.5f; break;
                case CubeState.Orbit: _stateDur = UnityEngine.Random.Range(4.5f, 7.5f); break;   // 转够一整段弧
                case CubeState.Pulse: _stateDur = UnityEngine.Random.Range(2.5f, 3.6f); break;
                case CubeState.Scan: _stateDur = UnityEngine.Random.Range(4.0f, 6.5f); break;
                case CubeState.Hover: _stateDur = UnityEngine.Random.Range(6.0f, 10.0f); break;  // 超大椭圆慢漂要转得久
                case CubeState.Mine: _stateDur = 9999f; break;
                case CubeState.Build: _stateDur = 9999f; break;
                case CubeState.Return: _stateDur = 9999f; break;
                case CubeState.Follow: _stateDur = 1.5f; break;
                case CubeState.Fly: _stateDur = 9999f; break;
                default: _stateDur = 2f; break;
            }
        }

        /// <summary>随机一条绕机甲轨道：圆或椭圆（两轴半径独立随机，接近=圆、差异大=椭圆），方向与角速度也随机。</summary>
        private void RollOrbit(CubeState s)
        {
            _orbitAngle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            _orbitDir = UnityEngine.Random.value < 0.5f ? 1 : -1;
            _patternT = 0f;
            // 速度自动快慢调制参数（每次进入随机）
            _speedModAmp = UnityEngine.Random.Range(0.30f, 0.55f);
            _speedModFreq = UnityEngine.Random.Range(0.4f, 0.9f);
            _speedModPhase = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            _spinModAmp = UnityEngine.Random.Range(0.35f, 0.65f);
            _spinModFreq = UnityEngine.Random.Range(0.5f, 1.1f);
            _spinModPhase = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            // 图案抽取（均匀近似）：椭圆保底 30%，其余五种各 ~14%
            float pr = UnityEngine.Random.value;
            if (pr < 0.30f) _orbitPattern = OrbitPattern.Ellipse;
            else if (pr < 0.44f) _orbitPattern = OrbitPattern.Spiral;
            else if (pr < 0.58f) _orbitPattern = OrbitPattern.Rosette;
            else if (pr < 0.72f) _orbitPattern = OrbitPattern.Lissajous;
            else if (pr < 0.86f) _orbitPattern = OrbitPattern.Lemniscate;
            else _orbitPattern = OrbitPattern.Helix;
            // 图案参数
            _spiralRMin = UnityEngine.Random.Range(1.5f, 2.1f);
            _spiralRMax = UnityEngine.Random.Range(4.2f, 5.8f) + CfgSide * 0.3f;
            _spiralS = 0f;
            // SMax：让 r 恰好展开到 rMax —— r=rMin·φ^(4S/π) → S=π/4·log_φ(rMax/rMin)
            _spiralSMax = (Mathf.PI / 4f) * Mathf.Log(_spiralRMax / _spiralRMin, 1.618034f);
            _spiralSign = UnityEngine.Random.value < 0.5f ? 1 : -1;
            if (_spiralSign < 0) _spiralS = _spiralSMax; // 从外往内收拢
            _rosStep = 0f;
            _rosRate = UnityEngine.Random.Range(1.2f, 2.2f);
            _rosRMin = UnityEngine.Random.Range(1.8f, 2.4f);
            _rosRMax = UnityEngine.Random.Range(4.5f, 6.5f) + CfgSide * 0.3f;
            int[] la = { 1, 2 }; int[] lb = { 2, 3 };
            _lissA = la[UnityEngine.Random.Range(0, la.Length)];
            _lissB = lb[UnityEngine.Random.Range(0, lb.Length)];
            _lissPhase = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            _helixAmp = UnityEngine.Random.Range(0.8f, 1.4f);
            _helixFreq = UnityEngine.Random.Range(0.7f, 1.3f);
            switch (s)
            {
                case CubeState.Orbit:   // 标准盘旋：中等圆/椭圆
                    _orbitRx = UnityEngine.Random.Range(3.0f, 5.5f) + CfgSide * 0.3f;
                    _orbitRy = UnityEngine.Random.Range(2.0f, 5.5f) + CfgSide * 0.3f;
                    _orbitSpeed = UnityEngine.Random.Range(0.8f, 1.4f);
                    break;
                case CubeState.Pulse:   // 贴身小椭圆快速绕行（充能感）
                    _orbitRx = UnityEngine.Random.Range(1.8f, 2.6f);
                    _orbitRy = UnityEngine.Random.Range(1.2f, 2.0f);
                    _orbitSpeed = UnityEngine.Random.Range(2.2f, 3.0f);
                    break;
                case CubeState.Scan:    // 贴身小椭圆慢速观察
                    _orbitRx = UnityEngine.Random.Range(1.6f, 2.4f);
                    _orbitRy = UnityEngine.Random.Range(0.9f, 1.4f);
                    _orbitSpeed = UnityEngine.Random.Range(0.5f, 0.9f);
                    break;
                default:                // Hover：超大椭圆慢速漂移（最安静的轨道）
                    _orbitRx = UnityEngine.Random.Range(4.0f, 7.0f) + CfgSide * 0.3f;
                    _orbitRy = UnityEngine.Random.Range(3.0f, 6.0f) + CfgSide * 0.3f;
                    _orbitSpeed = UnityEngine.Random.Range(0.25f, 0.45f);
                    break;
            }
            if (_orbitPattern == OrbitPattern.Spiral || _orbitPattern == OrbitPattern.Rosette)
            {
                // 螺旋/太阳花自带展开节奏，基础角速度降一档避免太快
                _orbitSpeed *= 0.8f;
            }
        }

        private CubeState PickIdle()
        {
            float fancy = CfgFancy;
            float r = UnityEngine.Random.value;
            // 花活占比随表演频率加权；Hover 为安静态兜底
            if (r < 0.30f * fancy) return CubeState.Orbit;
            if (r < 0.50f * fancy) return CubeState.Pulse;
            if (r < 0.68f * fancy) return CubeState.Scan;
            return CubeState.Hover;
        }

        /// <summary>查询球面方向的地形半径（与方块大橘同口径）；失败退回参考半径。</summary>
        private static float GroundRadius(Vector3 dir, float fallback)
        {
            var pd = GameMain.localPlanet;
            if (pd != null && pd.data != null)
            {
                try
                {
                    float h = pd.data.QueryModifiedHeight(dir);
                    if (h > 0f) return h;
                }
                catch (Exception) { }
            }
            return fallback;
        }

        /// <summary>把球面上的点抬到「地形高度 + alt」的悬浮高度。</summary>
        private static Vector3 SnapHover(Vector3 p, float alt)
        {
            float m = p.magnitude;
            if (m < 1f) return p;
            Vector3 dir = p / m;
            return dir * (GroundRadius(dir, m) + alt);
        }

        // =====================================================================
        //  模型加载：游戏原版 Prefab（方案 A）→ 失败回退程序化自发光方块
        // =====================================================================

        private void BuildVisual()
        {
            _visual = new GameObject("CubeVisual");
            _visual.transform.SetParent(transform, false);
            _visual.transform.localPosition = Vector3.zero;
            _visual.transform.localRotation = Quaternion.identity;

            UsingPrefab = false;
            GameObject prefab = null;
            try { prefab = Resources.Load<GameObject>(PrefabPath); }
            catch (Exception ex) { LastError = "res-" + ex.GetType().Name + ":" + ex.Message; }

            if (prefab != null)
            {
                GameObject inst = null;
                try
                {
                    inst = UnityEngine.Object.Instantiate(prefab);
                    inst.name = "strange-cube";
                    inst.transform.SetParent(_visual.transform, false);
                    inst.transform.localPosition = Vector3.zero;
                    inst.transform.localRotation = Quaternion.identity;
                    inst.transform.localScale = Vector3.one;
                    StripColliders(inst);
                    // 居中：原 Prefab 子节点自带平移/旋转，按全部 Renderer 包围盒中心对齐到 _visual 原点
                    var rends = inst.GetComponentsInChildren<Renderer>(true);
                    if (rends.Length > 0)
                    {
                        Bounds b = rends[0].bounds;
                        for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
                        inst.transform.position -= (b.center - _visual.transform.position);
                    }
                    UsingPrefab = true;
                    LastError = "ok";
                }
                catch (Exception ex)
                {
                    LastError = "inst-" + ex.GetType().Name + ":" + ex.Message;
                    if (inst != null) { try { UnityEngine.Object.Destroy(inst); } catch (Exception) { } }
                }
            }
            else if (LastError == "not-called")
            {
                LastError = "prefab-null";
            }

            if (!UsingPrefab) BuildFallback();
            SetupModelTint();
            _visual.transform.localScale = Vector3.one * (BaseVisualScale * ModelShrink * CfgScale * (UsingPrefab ? 1f : FallbackScale));
        }

        /// <summary>模型贴图重着色准备：克隆本体材质，把原贴图经 RenderTexture 拷成可读 128² 副本，并实测蓝色基准色相。失败则静默降级为原色模型。</summary>
        private void SetupModelTint()
        {
            try
            {
                var mrs = _visual.GetComponentsInChildren<MeshRenderer>(true);
                var withTex = new System.Collections.Generic.List<Material>();
                Renderer mainRend = null;
                for (int i = 0; i < mrs.Length; i++)
                {
                    if (mrs[i] == null || mrs[i].sharedMaterial == null) continue;
                    var clone = new Material(mrs[i].sharedMaterial);   // 克隆，绝不改原型材质/贴图
                // 保留原版 VF Strange Cube shader（_Color 同时驱动瓷砖色调与发光底板色，
                // 仿真实锤 shot-13/20：红4→瓷砖红+缝白热；(0.1,1,1)→青砖青缝）。不再换 Standard。
                var mats = mrs[i].sharedMaterials;
                    for (int k = 0; k < mats.Length; k++) mats[k] = clone;
                    mrs[i].sharedMaterials = mats;
                    if (mainRend == null) mainRend = mrs[i];
                    if (clone.HasProperty("_MainTex"))
                    {
                        var t = clone.GetTexture("_MainTex") as Texture2D;
                        if (t != null) { withTex.Add(clone); continue; }
                    }
                }
                if (withTex.Count == 0) return;
                // 砖缝发光核心：砖缝是方块几何体之间的真实缝隙（贴图为纯灰度，无缝线），
                // 在内部放一个自发光核心体，透过砖缝看到的就是状态色。
                try
                {
                    if (mainRend != null)
                    {
                        var old = mainRend.transform.Find("_tintCore");
                        if (old != null) UnityEngine.Object.Destroy(old.gameObject);
                        var core = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        core.name = "_tintCore";
                        var col = core.GetComponent<Collider>();
                        if (col != null) UnityEngine.Object.Destroy(col);
                        core.transform.SetParent(mainRend.transform, false);
                        var b = mainRend.bounds;   // 世界包围盒
                        core.transform.position = b.center;
                        // 略小于本体（0.92 倍）：外层砖块会遮住它，只在砖缝处透出状态色
                        core.transform.localScale = Vector3.one * Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)) * 0.5f;
                        core.transform.rotation = mainRend.transform.rotation;
                        Shader unlit = Shader.Find("Unlit/Color");
                        if (unlit == null) unlit = Shader.Find("Sprites/Default");
                        _coreMat = new Material(unlit);
                        _coreMat.color = Color.red;
                        core.GetComponent<MeshRenderer>().sharedMaterial = _coreMat;
                        _coreGo = core;
                    }
                }
                catch (Exception) { _coreMat = null; }
                if (_coreGo != null && _coreScaleHide) _coreGo.transform.localScale = Vector3.zero;   // 核心体已由 emission 取代，默认隐藏
                const int S = 128;
                var src = withTex[0].GetTexture("_MainTex");
                var rt = RenderTexture.GetTemporary(S, S, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(src, rt);
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                _baseTex = new Texture2D(S, S, TextureFormat.RGBA32, false);
                _baseTex.ReadPixels(new Rect(0, 0, S, S), 0, 0);
                _baseTex.Apply(false, false);
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                // Standard 方案：暗簇（lum<48）做 emission 遮罩 → 黑瓷砖与缝区域随状态发光
                if (_shaderSwap)
                {
                    try
                    {
                        var bp = _baseTex.GetPixels32();
                        _emisTex = new Texture2D(_baseTex.width, _baseTex.height, TextureFormat.RGBA32, false);
                        var mb = new Color32[bp.Length];
                        for (int i = 0; i < bp.Length; i++)
                        {
                            Color32 c = bp[i];
                            int lum = (c.r * 299 + c.g * 587 + c.b * 114) / 1000;
                            // 亮度渐变遮罩：越黑发光越强，暗簇整体保持高发光（160~255）保证状态色鲜明
                            byte e = lum < 48 ? (byte)Mathf.Clamp(160 + (48 - lum) * 95 / 48, 160, 255) : (byte)0;
                            mb[i] = new Color32(e, e, e, 255);
                        }
                        _emisTex.SetPixels32(mb);
                        _emisTex.Apply(false, false);
                        for (int i = 0; i < withTex.Count; i++)
                        {
                            var mm = withTex[i];
                            mm.SetTexture("_EmissionMap", _emisTex);
                            mm.EnableKeyword("_EMISSION");
                        }
                    }
                    catch (Exception) { _emisTex = null; }
                }
                // 实测蓝色基准色相：按饱和度加权的平均色相
                var px = _baseTex.GetPixels32();
                float sx = 0f, sy = 0f, w = 0f;
                for (int i = 0; i < px.Length; i++)
                {
                    float h, s, v; Color32 c = px[i];
                    Color.RGBToHSV(new Color(c.r / 255f, c.g / 255f, c.b / 255f), out h, out s, out v);
                    if (s < 0.15f || v < 0.15f) continue;
                    float rad = h * Mathf.PI * 2f;
                    sx += Mathf.Cos(rad) * s; sy += Mathf.Sin(rad) * s; w += s;
                }
                if (w > 0f) _baseHue = Mathf.Atan2(sy, sx) * Mathf.Rad2Deg; if (_baseHue < 0f) _baseHue += 360f;
                _staticBaseHue = _baseHue;
                // 选基准贴图中饱和度最高的像素作为诊断采样点
                float bestS = -1f;
                for (int i = 0; i < px.Length; i++)
                {
                    Color32 c = px[i];
                    float h, s, v;
                    Color.RGBToHSV(new Color(c.r / 255f, c.g / 255f, c.b / 255f), out h, out s, out v);
                    if (s > bestS) { bestS = s; _satSampleIdx = i; }
                }
                _tintMats = withTex.ToArray();
            }
            catch (Exception) { _tintMats = null; _liveTex = null; }
        }

        private Material _coreMat;         // 砖缝发光核心体材质（Unlit/Color，状态色）
        private GameObject _coreGo;        // 核心体对象（scale 控制显隐）
        internal static bool _coreScaleHide = true; // 核心体隐藏（原版 shader 的 _Color 底板发光取代了透缝核心体）
        internal static bool _shaderSwap = false;   // 实锤：VF Strange Cube 的砖缝=材质 _Color 驱动的发光底板（HDR>1 过曝泛光），保留原 shader 直接写 _Color 即可换色

        /// <summary>状态色写入材质 _Color（VF Strange Cube 实锤机制：_Color 驱动瓷砖色+发光底板色，HDR>1 底板泛光）：hue 度，satMul 0=白光/1=全饱和，pulse∈[0,1] 控发光强度。</summary>
        private void ApplyEmission(float hueDeg, float satMul, float pulse)
        {
            float hue01 = ((hueDeg % 360f) + 360f) % 360f / 360f;
            Color c = Color.HSVToRGB(hue01, Mathf.Clamp01(satMul), 1f);
            c *= 1.15f + 0.55f * pulse;   // HDR 强度：1.15~1.7（底板过曝泛光，瓷砖同色调）
            if (_coreMat != null) _coreMat.color = c;   // 砖缝核心体：透缝看到状态色
            if (_tintMats == null) return;
            for (int i = 0; i < _tintMats.Length; i++)
            {
                var m = _tintMats[i];
                if (m == null) continue;
                // 原版 VF shader：_Color = 状态色（瓷砖与发光底板同步变色）
                if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(c.r, c.g, c.b, 1f));
            }
        }

        /// <summary>把 _baseTex 按目标色相重着色写入 _liveTex（旧全染色方案，仅备用）：贴图 alpha>0.35 的发光缝直接染成目标色（保留亮度层次）；饱和度足够的其他像素换色相；灰白/黑保持不变。</summary>
        private void RecolorInto(float hueDeg, float satMul)
        {
            if (_baseTex == null || _liveTex == null) return;
            var px = _baseTex.GetPixels32();
            float hue01 = ((hueDeg % 360f) + 360f) % 360f / 360f;
            var buf = new Color32[px.Length];
            for (int i = 0; i < px.Length; i++)
            {
                Color32 c = px[i];
                float h, s, v;
                Color rgb = new Color(c.r / 255f, c.g / 255f, c.b / 255f);
                Color.RGBToHSV(rgb, out h, out s, out v);
                if (c.a > 89)   // 发光缝（alpha 遮罩，>0.35）：染目标色
                {
                    float lum = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
                    float vv = Mathf.Clamp(0.45f + lum / 255f * 0.55f, 0.45f, 1f);
                    rgb = Color.HSVToRGB(hue01, Mathf.Clamp01(0.9f * satMul), vv);
                    rgb.a = 1f;
                    buf[i] = rgb;
                }
                else if (s >= 0.15f && v >= 0.15f)   // 有色像素：换色相
                {
                    s = Mathf.Clamp01(s * satMul);
                    rgb = Color.HSVToRGB(hue01, s, v);
                    rgb.a = c.a / 255f;
                    buf[i] = rgb;
                }
                else buf[i] = c;
            }
            _liveTex.SetPixels32(buf);
            _liveTex.Apply(false, false);
        }

        private static float _staticBaseHue = 210f; // _baseHue 的静态镜像（供静态插值 helper 读取，SetupModelTint 时同步）

        private static readonly float[] TintCycleHues = new float[] { -1f, 120f, 50f, 0f, 285f, -2f }; // 蓝(=本体基准)/绿/黄/红/紫/白(-2=去饱和)

        /// <summary>状态变色（v1.3 贴图重着色）：战斗还击=常红（优先）；Mine=常黄；Build=常绿；待机 = 蓝→绿→黄→红→紫→白六色轮换（每色 1.2s）。色相与饱和度双向平滑过渡。</summary>
        private void UpdateTint()
        {
            TintState = StrangeCubeCombat.Firing ? "red"
                : (_state == CubeState.Mine ? "yellow" : (_state == CubeState.Build ? "green" : "cycle"));
            if (_tintMats == null && _coreMat == null) return;
            float hue, satMul;
            if (TintState == "red") { hue = 0f; satMul = 1f; }
            else if (TintState == "green") { hue = 120f; satMul = 1f; }
            else if (TintState == "yellow") { hue = 50f; satMul = 1f; }
            else
            {
                float tt = Mathf.Repeat(_t, 7.2f) / 1.2f;
                int seg = (int)tt % TintCycleHues.Length;
                float f = tt - Mathf.Floor(tt);
                f = f * f * (3f - 2f * f);   // smoothstep 过渡
                float h0 = TintCycleHues[seg], h1 = TintCycleHues[(seg + 1) % 5];
                hue = LerpHue(h0, h1, f);
                satMul = LerpSat(h0, h1, f);
            }
            // 平滑收敛：色相走最短弧，饱和度系数线性趋近
            if (_tintHue < 0f) { _tintHue = hue; _tintSatMul = satMul; }
            float dh = Mathf.DeltaAngle(_tintHue, hue);
            float k = 1f - Mathf.Exp(-Time.deltaTime * 8f);
            _tintHue += dh * k;
            _tintSatMul += (satMul - _tintSatMul) * k;
            // v1.3b：纯 emission 上色——瓷砖贴图保持原样（银面金属），只有发光缝随状态变色
            float pulse = 0.5f + 0.5f * Mathf.Sin(_t * 6f);
            if (TintState != "cycle") pulse = 0.65f + 0.35f * Mathf.Sin(_t * 6f);   // 挖掘/建造明显脉动
            ApplyEmission(_tintHue, _tintSatMul * 0.9f, pulse);
        }

        private static float LerpHue(float a, float b, float f)
        {
            float ha = a < 0f ? _staticBaseHue : a;           // -1 = 保持本体蓝色
            float hb = b < 0f ? _staticBaseHue : b;
            return ha + Mathf.DeltaAngle(ha, hb) * f;
        }

        private static float LerpSat(float a, float b, float f)
        {
            float sa = a <= -1.5f ? 0.06f : 1f;               // -2 = 白（去饱和）
            float sb = b <= -1.5f ? 0.06f : 1f;
            return sa + (sb - sa) * f;
        }

        private static void StripColliders(GameObject go)
        {
            var cols = go.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
                if (cols[i] != null) UnityEngine.Object.Destroy(cols[i]);
        }

        /// <summary>回退方案：深色立方体 + 12 条青色自发光棱边（程序化，零外部资源）。</summary>
        private void BuildFallback()
        {
            Shader sh = Shader.Find("Standard");
            if (sh == null) sh = Shader.Find("Diffuse");
            if (sh == null) sh = Shader.Find("Unlit/Color");
            if (sh == null) { LastError = "no-shader"; return; }

            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "fallback-body";
            cube.transform.SetParent(_visual.transform, false);
            cube.transform.localPosition = Vector3.zero;
            cube.transform.localRotation = Quaternion.identity;
            cube.transform.localScale = Vector3.one;
            var col = cube.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);
            Material body = new Material(sh);
            body.color = new Color(0.055f, 0.075f, 0.10f);
            cube.GetComponent<MeshRenderer>().sharedMaterial = body;

            Shader glowSh = Shader.Find("Unlit/Color");
            if (glowSh == null) glowSh = sh;
            Material glow = new Material(glowSh);
            glow.color = new Color(0.10f, 0.92f, 1.0f);

            float e = 0.5f, t = 0.055f, len = 1.0f + t;
            for (int a = 0; a < 3; a++)
            {
                for (int s1 = -1; s1 <= 1; s1 += 2)
                {
                    for (int s2 = -1; s2 <= 1; s2 += 2)
                    {
                        GameObject bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        bar.name = "edge";
                        bar.transform.SetParent(_visual.transform, false);
                        var bc = bar.GetComponent<Collider>();
                        if (bc != null) UnityEngine.Object.Destroy(bc);
                        Vector3 pos, scl;
                        if (a == 0) { pos = new Vector3(0f, e * s1, e * s2); scl = new Vector3(len, t, t); }
                        else if (a == 1) { pos = new Vector3(e * s1, 0f, e * s2); scl = new Vector3(t, len, t); }
                        else { pos = new Vector3(e * s1, e * s2, 0f); scl = new Vector3(t, t, len); }
                        bar.transform.localPosition = pos;
                        bar.transform.localRotation = Quaternion.identity;
                        bar.transform.localScale = scl;
                        bar.GetComponent<MeshRenderer>().sharedMaterial = glow;
                    }
                }
            }
            LastError = "fallback-procedural";
        }

        private void OnDestroy()
        {
            CustomActive = false;
            if (_visual != null) UnityEngine.Object.Destroy(_visual);
            if (_bubbleRoot != null) UnityEngine.Object.Destroy(_bubbleRoot.gameObject);
            _tintMats = null; _liveTex = null; _emisTex = null; _baseTex = null; _coreMat = null;
        }

        // =====================================================================
        // 挖矿气泡：白色圆泡 + 矿脉产物图标，悬在方块头顶、始终朝向相机
        // =====================================================================

        /// <summary>挖矿气泡显隐/跟随：世界空间，头顶 1.7m，每帧朝向主相机。</summary>
        private void UpdateBubble(bool show, Vector3 up)
        {
            if (show)
            {
                EnsureBubble();
                if (_bubbleRoot == null) return;
                if (!_bubbleRoot.gameObject.activeSelf) _bubbleRoot.gameObject.SetActive(true);
                _bubbleRoot.position = transform.position + up * 2.4f;
                Camera cam = Camera.main;
                if (cam == null) { try { cam = GameCamera.main; } catch (Exception) { } }
                if (cam != null) _bubbleRoot.rotation = cam.transform.rotation;
                // 每挖 1 矿弹跳：0.28s 内 scale 从 1.45 回落到 1（ease-out）
                if (_bubblePopT > 0f)
                {
                    _bubblePopT -= Time.deltaTime;
                    float k = Mathf.Clamp01(_bubblePopT / 0.28f);
                    float s = 1f + 0.45f * k * k;   // 回弹曲线
                    _bubbleRoot.localScale = Vector3.one * s;
                }
                else if (_bubbleRoot.localScale.x != 1f)
                {
                    _bubbleRoot.localScale = Vector3.one;
                }
                if (_bubbleIcon != null)
                {
                    Sprite sp = null;
                    try
                    {
                        var ip = _mineItemId > 0 ? LDB.items.Select(_mineItemId) : null;
                        sp = ip != null ? ip.iconSprite : null;
                    }
                    catch (Exception) { sp = null; }
                    _bubbleIcon.sprite = sp;
                    if (_bubbleIcon.gameObject.activeSelf != (sp != null))
                        _bubbleIcon.gameObject.SetActive(sp != null);
                }
            }
            else if (_bubbleRoot != null && _bubbleRoot.gameObject.activeSelf)
            {
                _bubbleRoot.gameObject.SetActive(false);
            }
        }

        private void EnsureBubble()
        {
            if (_bubbleRoot != null) return;
            _bubbleRoot = new GameObject("CubeBubble").transform;

            GameObject bgGo = new GameObject("bubble-bg");
            bgGo.transform.SetParent(_bubbleRoot, false);
            SpriteRenderer bg = bgGo.AddComponent<SpriteRenderer>();
            bg.sprite = MakeBubbleCircle();
            bg.sortingOrder = 90;
            bgGo.transform.localScale = Vector3.one * 1.7f;

            GameObject icGo = new GameObject("bubble-icon");
            icGo.transform.SetParent(_bubbleRoot, false);
            icGo.transform.localPosition = new Vector3(0f, 0.01f, -0.01f);
            icGo.transform.localScale = Vector3.one * 1.1f;
            _bubbleIcon = icGo.AddComponent<SpriteRenderer>();
            _bubbleIcon.sortingOrder = 91;
            icGo.SetActive(false);

            _bubbleRoot.gameObject.SetActive(false);
        }

        /// <summary>程序化白色圆片（64px，软边），零外部资源。</summary>
        private static Sprite MakeBubbleCircle()
        {
            if (_bubbleCircle != null) return _bubbleCircle;
            int s = 64;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            float r = s * 0.5f - 2f;
            Vector2 c = new Vector2(s * 0.5f, s * 0.5f);
            var px = new Color[s * s];
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), c);
                    float a = d <= r - 1.5f ? 1f : (d <= r ? (r - d) / 1.5f : 0f);
                    px[y * s + x] = new Color(1f, 1f, 1f, a * 0.92f);
                }
            }
            tex.SetPixels(px);
            tex.Apply();
            _bubbleCircle = Sprite.Create(tex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f), 100f);
            return _bubbleCircle;
        }
    }
}
