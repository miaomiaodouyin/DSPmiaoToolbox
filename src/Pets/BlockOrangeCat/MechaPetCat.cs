// =====================================================================================
// 方块大橘（内置橘猫宠物包）专属实现 —— 不属于宠物框架，框架（PetCatalog/PetUi）不感知本类。
// 由 Pets\BlockOrangeCat\BlockOrangeCat.cs 在启动时注册进 PetCatalog；选「方块大橘」时框架
// 创建本组件所在 GameObject 并加载它的模型+行为（状态机/动画见 CatBrain.cs，网格模型见 PetMeshCat.cs）。
// 切换宠物 / 关总开关时框架销毁整个对象（OnDestroy 清理 _cat 视觉体），行为与模型随对象卸载。
// =====================================================================================
// 猫宠物 v2（4.7.1，行为状态机 + 程序化动画，纯客户端视觉不碰联机同步）
// 迭代背景：v1 只有「走/坐」两态，用户实测「像一块木头拖着走」。本版参考猫科行为学
//   （ethogram：walk/trot/gallop、crouch+butt-wiggle、pounce、groom、stretch、alert、zoomies）
//   做成 9 态行为状态机，动画全代码驱动（三角函数 + 抛物线跳跃），仍 0 外部资源。
// 状态机：
//   Follow   跟随机甲（速度分档：Trot 小跑 / Gallop 飞奔双联步+躯干起伏+过弯侧倾）
//   Circle   机甲停下时绕着机甲跑圈（偶发）
//   Zoomies  猫突进抽风：绕机甲高速蛇形冲刺 1.5s（稀有彩蛋）
//   CrouchWiggle  飞扑前摇：压低屁股 + 左右扭臀瞄准（猫科标志动作）
//   Pounce   飞扑：抛物线跃向机甲，前腿前伸后腿后蹬，落地压扁回弹
//   Sit      坐下（尾巴绕身，偶发东张西望）
//   Groom    舔毛（低头舔侧腹 + 抬前爪节律轻推）
//   Stretch  伸懒腰（前低后高，尾巴竖起轻颤）
//   Alert    瞬移落地后的警觉定格（尾巴炸毛 0.4s）
// cfg「猫宠物/PetCat」：启用/大小/侧向间距/后向间距/瞬移距离/表演频率（行为池抽中花活的概率权重）。
// 安全：Update 全程 try/catch，出错自动停用。

using System;
using System.IO;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

[assembly: InternalsVisibleTo("CatHot")] // 热更新大脑程序集：允许访问猫的内部状态字段（仅开发迭代用）

namespace DSPBlueprintOffset
{
    /// <summary>猫行为大脑接口：内置 CatBrain 与热更新 CatHot.dll 共用。
    /// Tick 每帧被 MechaPetCat 调用，负责状态机/移动/动画；异常会被 MechaPetCat.Update 捕获并停用猫。</summary>
    internal interface ICatBrain
    {
        void Tick(MechaPetCat cat);
    }
    internal sealed class MechaPetCat : MonoBehaviour
    {
        private static ConfigEntry<float> _scale;
        private static ConfigEntry<float> _sideOff;
        private static ConfigEntry<float> _backOff;
        private static ConfigEntry<float> _teleportDist;
        private static ConfigEntry<float> _fancyRate;
        private static ConfigEntry<bool> _meshCat;
        internal bool IsMeshCat; // 精致网格猫模式（整体动画）
        internal Transform _meshVisual;   // 网格视觉子节点（姿态动画作用于此，根节点只管朝向/定位）
        internal Vector3 _meshBaseScale;

        private const string Section = "猫宠物/PetCat";

        public static void Init(ConfigFile cfg)
        {
            // 方块大橘专属配置（节「猫宠物/PetCat」）；总开关「启用」归宠物框架 PetCatalog（同一节同一键）
            _scale = cfg.Bind(Section, "大小", 1f, "猫的体型缩放，1 = 标准（肩高约 0.35m）。范围 0.4~3。");
            _sideOff = cfg.Bind(Section, "侧向间距", 3.4f, "跟随点在机甲侧方多少米。范围 0.5~6。");
            _backOff = cfg.Bind(Section, "后向间距", 2.2f, "跟随点在机甲后方多少米。范围 0~6。");
            _teleportDist = cfg.Bind(Section, "瞬移距离", 20f, "猫与机甲距离超过该值（米）瞬移到机甲后方 5m 处并进入警觉。范围 5~60。");
            _fancyRate = cfg.Bind(Section, "表演频率", 1f, "花活（绕圈/飞扑/舔毛/伸懒腰/抽风冲刺）出现频率倍率，0.2~3，默认 1。");
            _meshCat = cfg.Bind(Section, "精致模型", false, "true = 用图生 3D 网格猫（plugins/PetCat3D/petcat.obj + petcat.png）；false = 程序化方块猫。文件缺失自动回退。");
        }

        // ---- 行为状态机 ----
        internal enum PetState
        {
            Follow,        // 跟随（内部分 Trot/Gallop 两档）
            Fly,           // 展翅飞行：机甲低空飞行时张开翅膀同高度跟随
            Circle,        // 绕机甲跑圈
            Zoomies,       // 高速蛇形冲刺（彩蛋）
            CrouchWiggle,  // 飞扑前摇：压低+扭臀
            Pounce,        // 飞扑抛物线
            Sit,           // 坐
            Groom,         // 舔毛
            Stretch,       // 伸懒腰
            Alert,         // 警觉定格
            LookAround,    // 坐着左右张望（机甲静止时的随机花活 v8）
        }

        internal GameObject _cat;
        internal Transform _body, _head, _tailA, _tailB, _tailC;
        internal Transform _headRig;                     // 头部挂架：恒等旋转 + 逆缩放抵消 body 非等比（v7：头球不剪切）
        internal Vector3 _bodyBase = Vector3.one;        // body 基准外形 (0.5,0.46,1.05)，squash 乘在这上面
        private static float _rootScale = 1.6f; // 由 Build() 设置；NewBox/SetHeadLocal 逆缩放基准
        internal Transform[] _legs;
        internal bool _selfDisabled;
        internal static BepInEx.Logging.ManualLogSource Log; // 插件入口注入；出错必须留痕（旧版 catch 静默吞异常）
        private Vector3 _lastMechaPos;
        private Vector3 _lastFwd = Vector3.forward; // 机甲上一帧有效朝向（切平面）
        private float _lpRotPrev = -9999f;
        internal Vector3 _curPos;
        internal bool _posValid;
        internal float _t;
        internal PetState _state = PetState.Sit;
        internal float _stateT;          // 当前状态已持续秒数
        internal float _stateDur = 2f;   // 当前状态计划持续秒数
        internal float _circleAngle;     // 绕圈相位
        internal float _zigPhase;        // 抽风蛇形相位
        internal float _weaveT;          // v9.3 跟随摆动相位（活体 S 形跑动）
        internal Vector3 _pounceFrom, _pounceTo; internal float _pounceT;
        internal float _landSquash;      // 落地压扁剩余时间
        internal bool _wasFar;           // 上一帧是否处于远距（瞬移检测）
        internal float _turnLean;        // 过弯侧倾平滑值（CatBrain 每帧计算）
        internal float _gaitPhase;       // 步态相位（由真实地速推进，堵住即停，不空蹬）

        // ---- 猫脸零件（眨眼/耳抽动等微表情用）----
        internal Transform _earL, _earR, _eyeL, _eyeR;
        internal Vector3 _eyeBaseScale;
        internal Vector3[] _legBase; // 站立基准髋位（腿挂根节点；坐姿类状态下后髋需下移到贴地层）

        // ---- 贴地常量（cat-local 单位）：髋高 0.3 + 爪深 0.66 → 爪底离根点 0.36 ----
        // 旧值 0.66 把「爪相对腿枢轴的深度」当成了「爪相对根点的深度」，多算髋高 0.3×体型缩放
        // （默认体型悬空 0.48m，体型 3 悬空 1.44m）。
        internal const float PawLift = 0.36f;
        internal const float BodyCtr = 0.60f;  // 身体中心离根点（Fly 高度匹配用）

        // ---- 热更新大脑（v9）：默认内置 CatBrain；PetTestHook.HotLoad() 可换成 CatHot.dll 运行时热替换 ----
        internal ICatBrain Brain;

        // ---- 每帧环境快照（主类算好，大脑只读）：热更大脑无需重算星球系/切平面等几何 ----
        internal Vector3 EnvMpos;        // 机甲世界坐标
        internal Transform EnvMtr;       // 机甲 transform
        internal float EnvSpeed;         // 机甲切平面速度（m/s）
        internal Vector3 EnvFwd, EnvRight; // 机甲切平面朝向/右向
        internal Vector3 EnvFollow;      // 跟随目标点（已贴地）
        internal bool EnvFar;            // 距离超过瞬移阈值
        internal float EnvAlt;           // 机甲离地高度
        internal bool EnvFly;            // 机甲低空飞行中

        // ---- cfg 数值出口（大脑只读）----
        internal float CfgScale   { get { return _scale != null ? _scale.Value : 1f; } }
        internal float CfgSide    { get { return _sideOff != null ? _sideOff.Value : 3.4f; } }
        internal float CfgBack    { get { return _backOff != null ? _backOff.Value : 2.2f; } }
        internal float CfgTeleport{ get { return _teleportDist != null ? _teleportDist.Value : 20f; } }
        internal float CfgFancy   { get { return _fancyRate != null ? _fancyRate.Value : 1f; } }
        internal static System.Action<string> OnStateShot;  // 测试钩子注入（截图回调）
        internal static float FlyDemoUntil;                 // 测试钩子：机甲强制低空飞行截止时间
        internal static Vector3 FlyDemoBase;                // 测试钩子：机甲原地基点
        internal static float WalkDemoUntil;                // 测试钩子：模拟机甲行走截止时间
        internal static float WalkDemoSpeed;                // 测试钩子：模拟行走速度（m/s）
        internal static int WalkDir;                        // 测试钩子：行走方向 0前 1后 2左 3右 4升 5降
        internal static float WalkDemoBaseR;                // 测试钩子：升降起始半径（绝对高度，防重力拉回）
        internal static float WalkDemoT0;                   // 测试钩子：升降起始时间
        internal static Vector3 DbgFollow;                  // 测试诊断：当前 follow 目标点
        internal static Vector3 DbgCur;                     // 测试诊断：当前 _curPos
        internal static float DbgSpeed;                     // 测试诊断：本帧测得机甲速度（星球本地系）
        internal static string DbgLp;                       // 测试诊断：localPlanet 名 + 星球旋转角速度采样
        internal static float DbgLpRotDelta;                // 测试诊断：星球 transform 旋转角帧间变化（度/秒）
        internal static Vector3 DbgPush;                    // 测试诊断：本帧建筑碰撞推出的总位移
        internal static float DbgCurMoved;                  // 测试诊断：本帧 _curPos 实际位移量
        internal static int DbgEnterCount;                  // 测试诊断：Enter 总调用数
        internal static string DbgLastEnter;                // 测试诊断：最近一次 Enter 的状态
        internal static float DbgDt;                        // 测试诊断：最近一帧 deltaTime
        internal static int DbgFrame;                       // 测试诊断：Tick 帧计数
        internal static int DbgMoveN;                       // 测试诊断：MoveTowards 执行计数
        internal static Vector3 DbgTarget;                  // 测试诊断：最近一次移动目标
        internal static float DbgRunSpeed;                  // 测试诊断：最近一次移动速度
        internal static Vector3 DbgAfterMove;               // 测试诊断：MoveTowards 后位置
        internal static Vector3 DbgAfterSnap;               // 测试诊断：SnapToTerrain 后位置
        internal static Vector3 DbgAfterResolve;            // 测试诊断：ResolveBuildingCollision 后位置
        internal static Vector3 DbgLegEuler;                // 测试诊断：腿0 当前欧拉角（验证 Animate 真在驱动腿）
        internal static Vector3 DbgTailEuler;               // 测试诊断：尾B 当前欧拉角
        internal static Vector3 DbgHeadEuler;               // 测试诊断：头 当前欧拉角
        internal static System.Action<MechaPetCat> OnPostTick; // 仿真指标采样回调（PetTestHook.PetMetrics 武装，完事置空）

        internal string StateName { get { return _state.ToString(); } }

        private void Update()
        {
            if (_selfDisabled) return;
            try { Tick(); }
            catch (Exception ex)
            {
                // 旧版静默吞掉任何异常直接把猫藏了——错误从此不可见。必须留痕一次。
                _selfDisabled = true;
                if (_cat != null) _cat.SetActive(false);
                if (Log != null) Log.LogError("[Pets] 猫停用（异常）: " + ex);
                else UnityEngine.Debug.LogError("[Pets] 猫停用（异常）: " + ex);
            }
        }

        private void Tick()
        {
            Player player = GameMain.mainPlayer;
            if (player == null)
            {
                if (_cat != null && _cat.activeSelf) _cat.SetActive(false);
                _posValid = false;
                return;
            }
            // v1.2 航行模式：不在任何星球上（星际航行/气态巨星太空段）→ 隐藏宠物，只在行星表面显示
            if (PetTestHook.EffectiveLocalPlanet == null)
            {
                if (_cat != null && _cat.activeSelf) _cat.SetActive(false);
                _posValid = false;
                _lastMechaPos = Vector3.zero;
                return;
            }
            if (_cat == null) BuildCat();
            if (_cat == null) { _selfDisabled = true; return; }
            if (!_cat.activeSelf) _cat.SetActive(true);

            _t += Time.deltaTime;
            _stateT += Time.deltaTime;
            DbgDt = Time.deltaTime; DbgFrame++;
            // 测试钩子：强制机甲 6m 低空（只动 transform，到期自然落地）
            if (FlyDemoUntil > Time.time && FlyDemoBase.magnitude > 1f)
            {
                float r = FlyDemoBase.magnitude;
                player.transform.position = FlyDemoBase * (1f + 6f / r);
            }
            Vector3 mpos = player.position;
            Transform mtr = player.transform;

            // 测试钩子：模拟机甲六向移动（前/后/左/右/升/降，复现「机甲移动猫跟不跟」场景）
            if (WalkDemoUntil > Time.time && WalkDemoSpeed > 0.1f)
            {
                Vector3 wUp = mpos.normalized;
                Vector3 wF = mtr.forward; wF -= wUp * Vector3.Dot(wF, wUp);
                if (wF.sqrMagnitude < 1e-4f) wF = _lastFwd;
                wF.Normalize();
                Vector3 wR = Vector3.Cross(wUp, wF).normalized;
                Vector3 wDir;
                if (WalkDir == 4 || WalkDir == 5)
                {
                    // 升降：按绝对半径爬升/下降（增量会被游戏重力逐帧拉回）
                    float climb = (WalkDir == 4 ? 1f : -1f) * WalkDemoSpeed * (Time.time - WalkDemoT0);
                    float targetR = Mathf.Max(WalkDemoBaseR + climb, 0.5f);
                    Vector3 wU2 = mpos.normalized;
                    player.transform.position = wU2 * targetR;
                    mpos = player.transform.position;
                }
                else
                {
                    switch (WalkDir)
                    {
                        case 1: wDir = -wF; break;   // 后退
                        case 2: wDir = -wR; break;   // 左移
                        case 3: wDir = wR; break;    // 右移
                        default: wDir = wF; break;   // 前进
                    }
                    player.transform.position = mpos + wDir * (WalkDemoSpeed * Time.deltaTime);
                    mpos = player.transform.position;
                }
            }

            // v8 关键修复：速度按「星球本地坐标系」衡量。旧算法用世界坐标差——星球自转/公转
            // 让站定的机甲世界坐标恒动（表面线速度 >0.4 m/s），空闲花活永远被打断，猫只会僵站。
            // 站在星球上：位置换算进星球本地系（逆转自转+减公转位移）后差分才是真实移动；
            // 在太空：世界差分即真实移动。
            // v8.1：猫挂到星球本地系。星球自转时 Unity 自动带着猫一起转——否则猫在世界坐标里
            // 相对地面滑动，1.2m 挪位阈值被星球自转反复触发，定格类花活（坐/理毛/张望）刚摆好就被打断。
            var lp = GameMain.localPlanet;
            Transform desiredParent = (lp != null && lp.gameObject != null) ? lp.gameObject.transform : null;
            if (_cat.transform.parent != desiredParent) _cat.transform.SetParent(desiredParent, true);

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
                dv -= lUp * Vector3.Dot(dv, lUp); // v8.2：速度只算切平面分量（径向起落不算移动）
                speed = dv.magnitude / Mathf.Max(0.0001f, Time.deltaTime);
            }
            _lastMechaPos = mposMeasure;

            // v8.2 关键修复：机甲朝向投影到「切平面」（减径向分量），而不是世界 Y 压平。
            // 旧算法 fwd.y=0 在径向≈世界Y的地形（如本存档 -107 纬度带）会留下巨大径向分量，
            // follow = mpos - fwd*5 被顶到离地 4m 的空中——猫沿径向追、贴地逻辑每帧把半径拍回，
            // 原地跑步机（moved=0），且永远距 follow >1.2m，闲置花活全被打断。
            Vector3 up1 = mpos.normalized;
            Vector3 fwd = mtr.forward - up1 * Vector3.Dot(mtr.forward, up1); // 切平面投影
            if (fwd.sqrMagnitude < 1e-4f) fwd = _lastFwd; // 机甲垂直向下看时沿用上一帧朝向
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward - up1 * Vector3.Dot(Vector3.forward, up1);
            fwd.Normalize();
            _lastFwd = fwd;
            Vector3 right = Vector3.Cross(up1, fwd); // 切平面右向（球面正确）
            Vector3 follow = SnapToGround(mpos - fwd * 5f); // 猫在机甲正后方 5m 的「地面」上（地面/飞行统一用贴地目标，Fly 只在高度上另算）
            DbgFollow = follow;
            DbgCur = _curPos;
            DbgSpeed = speed;
            if (lp != null && lp.gameObject != null)
            {
                float e = lp.gameObject.transform.eulerAngles.y;
                if (_lpRotPrev != -9999f) DbgLpRotDelta = Mathf.Abs(Mathf.DeltaAngle(_lpRotPrev, e)) / Mathf.Max(0.0001f, Time.deltaTime);
                _lpRotPrev = e;
                if (DbgLp == null) DbgLp = lp.name;
            }

            // —— v9：环境快照填给大脑（几何在主类算一次，内置大脑与热更大脑共用，免重算星球系/切平面）——
            float mechaAlt = mpos.magnitude - GroundRadius(up1, mpos.magnitude); // 机甲离地高度（飞行判定基准）
            bool mechaFlying = mechaAlt > 1.5f;                                  // 低空飞行：猫切换 Fly 展翅
            // v10 距离度量修复：旧算法把世界 XZ 压平当距离——星球上径向(高度)混进距离、纬向移动被漏算，
            // 离地/贴地差 5m+ 就会误触瞬移阈值（r0 基线 fly 段实测 10 帧两套距离 >5m 不一致）。
            // 弦长距离在球面各向同性：地面跟随/瞬移判定/扑击距离全部统一。
            float distToMecha = Vector3.Distance(_curPos, mpos);
            bool mechaFar = distToMecha > CfgTeleport;                            // 超瞬移阈值：猫瞬移回机甲身边
            EnvMpos = mpos; EnvMtr = mtr; EnvSpeed = speed; EnvFwd = fwd; EnvRight = right;
            EnvFollow = follow; EnvFar = mechaFar; EnvAlt = mechaAlt; EnvFly = mechaFlying;

            // —— v9 热更架构：行为大脑（状态机/移动/动画全在 CatBrain.cs，一份源码两处编译）——
            // 默认 = 内置 CatBrain；PetTestHook.HotLoad() 可运行时换成 dist\CatHot.dll，改行为秒级热验证免重启。
            if (Brain == null) Brain = new CatBrain();
            Brain.Tick(this);

            // —— 仿真指标采样点（PetMetrics 武装时才非空）：Tick 全部完成后逐帧记账 ——
            var hook = OnPostTick;
            if (hook != null) hook(this);
        }

        /// <summary>与建筑碰撞：猫心点与任何物理碰撞体重叠时沿最小穿透方向推出。
        /// 竖直方向（地形）不推——贴地由 SnapToTerrain 负责，避免被地面弹飞。</summary>
        internal void ResolveBuildingCollision()
        {
            if (_cat == null) return;
            float s = _cat.transform.localScale.x;
            float radius = 0.42f * s;
            var hits = Physics.OverlapSphere(_curPos, radius);
            Vector3 up = _curPos.normalized;
            for (int i = 0; i < hits.Length; i++)
            {
                var col = hits[i];
                if (col == null || col.transform.IsChildOf(_cat.transform)) continue;
                // ClosestPoint 仅支持 Box/Sphere/Capsule/convex Mesh：地形等非凸 MeshCollider
                // 用它会刷 Unity 警告且返回零向量，直接跳过（地表交给 SnapToTerrain 贴地）
                if (!(col is BoxCollider || col is SphereCollider || col is CapsuleCollider
                      || (col is MeshCollider mc && mc.convex))) continue;
                Vector3 closest = col.ClosestPoint(_curPos);
                Vector3 push = _curPos - closest;
                float d = push.magnitude;
                if (d >= radius) continue;
                if (d < 1e-4f)
                {
                    push = _curPos - col.transform.position;
                    d = push.magnitude;
                    if (d < 1e-4f) continue;
                    push /= d;
                }
                else push /= d;
                // 推出方向接近竖直 = 地形/地表碰撞体，跳过交给 SnapToTerrain
                if (Mathf.Abs(Vector3.Dot(push, up)) > 0.72f) continue;
                _curPos += push * (radius - d + 0.02f);
                DbgPush += push * (radius - d + 0.02f);
            }
        }

        internal void FaceTo(Vector3 point, float rate)
        {            Vector3 dir = _curPos.normalized;                 // 球面径向 = 站立 up
            Vector3 face = point - _cat.transform.position;
            face -= dir * Vector3.Dot(face, dir);             // 前进方向投影到切平面
            if (face.sqrMagnitude < 1e-6f) return;
            Quaternion want = Quaternion.LookRotation(face.normalized, dir);
            _cat.transform.rotation = Quaternion.Slerp(_cat.transform.rotation, want, 1f - Mathf.Exp(-rate * Time.deltaTime));
        }

        // —— 状态进入：按状态类型给默认持续时长 ——
        internal void Enter(PetState s, float dur)
        {
            _state = s; _stateT = 0f; _stateDur = dur;
            DbgEnterCount++; DbgLastEnter = s.ToString();
        }

        internal void Enter(PetState s)
        {
            float d;
            switch (s)
            {
                case PetState.Alert: d = 0.45f; break;
                case PetState.Zoomies: d = UnityEngine.Random.Range(1.4f, 2.2f); break;
                case PetState.Circle: d = UnityEngine.Random.Range(2f, 4.5f); break;
                case PetState.CrouchWiggle: d = UnityEngine.Random.Range(0.7f, 1.1f); break;
                case PetState.Groom: d = UnityEngine.Random.Range(2.5f, 4.5f); break;
                case PetState.Stretch: d = UnityEngine.Random.Range(1.8f, 2.8f); break;
                case PetState.LookAround: d = UnityEngine.Random.Range(2.5f, 4.5f); break;
                case PetState.Sit: d = UnityEngine.Random.Range(2f, 3.5f); break; // v9.1 缩短：空档轮换更快，猫不长时间定格
                case PetState.Follow: d = 1.5f; break;
                default: d = UnityEngine.Random.Range(3f, 6f); break;
            }
            Enter(s, d);
        }

        // 机甲停下后，从行为池挑下一态（花活按表演频率加权，多数时候还是安静的坐/理毛）。
        // 只挑不 Enter——由调用方统一 Enter，避免二次覆盖时长。
        internal PetState PickIdle(float speed)
        {
            if (speed > 0.4f) return PetState.Follow;
            float fancy = Mathf.Clamp(_fancyRate != null ? _fancyRate.Value : 1f, 0.2f, 3f);
            float r = UnityEngine.Random.value;
            // v9.1 用户两轮反馈「猫没动作像木头」：空档大幅偏向可见动作（跑圈/抽风/飞扑链），安静态减半
            if (r < 0.12f * fancy) return PetState.CrouchWiggle;   // 飞扑前摇 → 必接 Pounce
            if (r < 0.26f * fancy) return PetState.Circle;          // 绕机甲跑圈
            if (r < 0.40f * fancy) return PetState.Zoomies;         // 高速蛇形冲刺
            if (r < 0.52f * fancy) return PetState.Groom;
            if (r < 0.64f * fancy) return PetState.Stretch;
            if (r < 0.86f * fancy) return PetState.LookAround;      // 坐姿大幅左右张望
            return PetState.Sit;
        }

        internal void StartPounce(Vector3 mechaPos)
        {
            // v10 修复：扑击方向必须投到「猫所在位置的切平面」——旧版 dir.y=0 是世界 Y 压平，
            // 在纬度高的地表（up≈世界Y）方向几乎被压没、径向分量又被算进距离，扑击落点乱飘；
            // 且旧版「已在 5m 内改侧扑」的兜底分支条件 d<0.5 永假（前一行 Max(0.5,...) 保证 ≥0.5），死代码。
            Vector3 up = _curPos.normalized;
            Vector3 dir = mechaPos - _curPos;
            dir -= up * Vector3.Dot(dir, up);
            float distM = dir.magnitude;
            float d = Mathf.Clamp(distM, 0.8f, 2.2f);
            if (distM - d < 5f) d = Mathf.Max(0.5f, distM - 5f); // v5 落点距机甲至少 5m
            if (dir.sqrMagnitude < 1e-4f) dir = _cat.transform.forward;
            dir.Normalize();
            if (d <= 0.55f || distM < 5.2f)
            {
                d = 1.2f; // 距机甲不足 5m：沿切向侧扑，不逼近机甲（v10：条件改为必然可触发）
                dir = Vector3.Cross(up, dir).normalized;
                if (dir.sqrMagnitude < 1e-4f) dir = _cat.transform.forward;
            }
            _pounceFrom = _curPos;
            _pounceTo = _curPos + dir * d;
            _pounceT = Mathf.Clamp(d * 0.22f, 0.3f, 0.5f);
            Enter(PetState.Pounce, _pounceT);
        }

        // =====================================================================
        //  程序化建模（v2 与 v1 相同骨架）
        // =====================================================================
        private Material _matBody, _matDark, _matLight;

        private void BuildCat()
        {
            // 精致网格猫：优先尝试加载图生 3D OBJ（plugins/PetCat3D/），失败回退方块猫
            PetMeshCat.LastError = _meshCat == null ? "bind-null" : (_meshCat.Value ? "loading" : "cfg-off");
            if (_meshCat != null && _meshCat.Value)
            {
                try
                {
                    string dir = Path.Combine(BepInEx.Paths.PluginPath, "PetCat3D");
                    float h = Mathf.Clamp(_scale.Value, 0.4f, 3f) * 1.6f * 0.8f; // 网格总高（含头）对应方块模式肩高
                    GameObject meshGo = PetMeshCat.Load(dir, h);
                    if (meshGo != null)
                    {
                        _cat = new GameObject("MiaoPetCat");
                        UnityEngine.Object.DontDestroyOnLoad(_cat);
                        meshGo.transform.SetParent(_cat.transform, false);
                        meshGo.transform.localRotation = Quaternion.Euler(0f, -90f, 0f); // 图生网格头朝 +X，方块猫坐标系头朝 +Z
                        _meshVisual = meshGo.transform;
                        _meshBaseScale = _meshVisual.localScale;
                        IsMeshCat = true;
                        return;
                    }
                }
                catch (Exception) { /* 回退方块 */ }
            }

            Shader sh = Shader.Find("Standard");
            if (sh == null) sh = Shader.Find("Diffuse");
            if (sh == null) { _selfDisabled = true; return; }
            _matBody = new Material(sh) { color = new Color(0.96f, 0.64f, 0.25f) };  // MC 橘猫主色（提亮防阴影发棕）
            _matDark = new Material(sh) { color = new Color(0.42f, 0.24f, 0.08f) };
            _matLight = new Material(sh) { color = new Color(0.98f, 0.94f, 0.88f) };
            Material stripe = new Material(sh) { color = new Color(0.78f, 0.42f, 0.10f) }; // 虎斑深橘
            var eyeSh = Shader.Find("Unlit/Color");                // 无光照着色器：眼睛任何角度都亮绿
            Material eye;
            if (eyeSh != null)
            {
                eye = new Material(eyeSh) { color = new Color(0.2f, 1f, 0.45f) };
            }
            else
            {   // 回退：Standard + 自发光（发光变体需运行时启用关键字）
                eye = new Material(Shader.Find("Standard"));
                eye.color = new Color(0.2f, 1f, 0.45f);
                eye.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                eye.EnableKeyword("_EMISSION");
                eye.SetColor("_EmissionColor", new Color(0.2f, 1f, 0.45f) * 2.2f);
            }

            _cat = new GameObject("MiaoPetCat");
            UnityEngine.Object.DontDestroyOnLoad(_cat);
            // v3：整体视觉放大 1.6×（cfg 大小仍为相对倍率，0.4~3）——1.0 时肩高约 0.55m，镜头拉远也能一眼看到猫
            float s = Mathf.Clamp(_scale.Value, 0.4f, 3f) * 1.6f;
            _cat.transform.localScale = Vector3.one * s;
            _rootScale = s; // NewBox 逆缩放基准：盒子尺寸/位置保持 ×猫缩放语义

            _body = NewBox(_cat.transform, "body", _matBody, new Vector3(0f, 0.6f, 0f), new Vector3(0.5f, 0.46f, 1.05f)); // v5 拉长身躯
            _bodyBase = _body.localScale; // (0.5,0.46,1.05)
            // v7 头部挂架：恒等旋转 + 逆缩放，抵消 body 非等比缩放——头球在 rig 下任意旋转都是正球（旧代码头直接挂 body，低头/扭头时被剪切变扁）
            _headRig = new GameObject("headRig").transform;
            _headRig.SetParent(_body, false);
            _headRig.localRotation = Quaternion.identity;
            _headRig.localScale = new Vector3(1f / _bodyBase.x, 1f / _bodyBase.y, 1f / _bodyBase.z);
            _head = NewSphere(_headRig, "head", _matBody, Vector3.zero, new Vector3(0.62f, 0.62f, 0.62f)); // v6 正球头
            SetHeadLocal(new Vector3(0f, 0.62f, 0.78f)); // 探出身体前缘
            // v11 脖子补块：头球与身体前缘在多姿势下悬空（r4 摆拍 980 Sit / 1010 Alert /
            // 1030 Fly 缝隙实锤，解析缝 0.05~0.25 猫单位）。挂 headRig（恒等旋转，不随头
            // yaw 扭转），位置在头心后下方 —— 各姿势下介于头底与身体顶之间，自动搭桥；
            // 头贴身的姿势里整块埋进身体/头球，不可见。
            NewBox(_headRig, "neck", _matBody, new Vector3(0f, -0.295f, -0.16f), new Vector3(0.26f, 0.40f, 0.30f));
            NewBox(_body, "belly", _matLight, new Vector3(0f, -0.18f, 0.04f), new Vector3(0.42f, 0.28f, 0.85f));
            // v3：后躯垫高一块（坐姿时臀部落地、立坐轮廓更明显）
            NewBox(_body, "hind", _matBody, new Vector3(0f, -0.02f, -0.42f), new Vector3(0.46f, 0.42f, 0.28f));
            NewBox(_head, "earL", _matDark, new Vector3(-0.22f, 0.4f, 0f), new Vector3(0.2f, 0.32f, 0.1f));
            NewBox(_head, "earR", _matDark, new Vector3(0.22f, 0.4f, 0f), new Vector3(0.2f, 0.32f, 0.1f));
            _earL = _head.Find("earL");
            _earR = _head.Find("earR");
            NewBox(_head, "eyeL", eye, new Vector3(-0.19f, 0.1f, 0.29f), new Vector3(0.14f, 0.18f, 0.04f));
            NewBox(_head, "eyeR", eye, new Vector3(0.19f, 0.1f, 0.29f), new Vector3(0.14f, 0.18f, 0.04f));
            _eyeL = _head.Find("eyeL");
            _eyeR = _head.Find("eyeR");
            if (_eyeL != null) _eyeBaseScale = _eyeL.localScale; // 眨眼基准（v10 微表情）
            // MC 虎斑条纹：头顶 + 背部三道
            NewBox(_head, "headStripe", stripe, new Vector3(0f, 0.3f, 0.02f), new Vector3(0.16f, 0.04f, 0.4f));
            NewBox(_body, "stripeF", stripe, new Vector3(0f, 0.24f, 0.3f), new Vector3(0.52f, 0.03f, 0.1f));
            NewBox(_body, "stripeM", stripe, new Vector3(0f, 0.24f, 0.02f), new Vector3(0.52f, 0.03f, 0.1f));
            NewBox(_body, "stripeB", stripe, new Vector3(0f, 0.24f, -0.3f), new Vector3(0.52f, 0.03f, 0.1f));

            _legs = new Transform[4];
            Vector3[] lp =
            {
                new Vector3(-0.18f, 0.3f,  0.36f),
                new Vector3( 0.18f, 0.3f,  0.36f),
                new Vector3(-0.18f, 0.3f, -0.36f),
                new Vector3( 0.18f, 0.3f, -0.36f),
            };
            _legBase = lp; // 站立基准髋位快照（CatBrain 坐姿类状态会下移后髋，退出时回到这里）
            for (int i = 0; i < 4; i++)
            {
                GameObject leg = new GameObject("leg" + i);
                leg.transform.SetParent(_cat.transform, false);
                leg.transform.localPosition = lp[i];
                NewBox(leg.transform, "stick", _matBody, new Vector3(0f, -0.3f, 0f), new Vector3(0.2f, 0.6f, 0.2f));
                NewBox(leg.transform, "paw", _matLight, new Vector3(0f, -0.6f, 0.02f), new Vector3(0.18f, 0.12f, 0.2f)); // v3 白爪
                _legs[i] = leg.transform;
            }

            // v11 尾巴挂架：尾巴根随身体（旧版挂根节点 y=0.8，为站立设计——身体一放低
            // （坐姿 bodyP .06）尾巴就悬在半空）。挂架 = body 子级 + 逆缩放（同 headRig 手法），
            // 站立时等价旧位 (0, .8, -.6)：body 中心 .62 + 偏移 .18。
            var tailRigT = new GameObject("tailRig").transform;
            tailRigT.SetParent(_body, false);
            tailRigT.localRotation = Quaternion.identity;
            tailRigT.localScale = new Vector3(1f / _bodyBase.x, 1f / _bodyBase.y, 1f / _bodyBase.z);
            tailRigT.localPosition = new Vector3(0f, 0.18f / _bodyBase.y, -0.6f / _bodyBase.z);
            _tailA = NewBox(tailRigT, "tailA", _matBody, Vector3.zero, new Vector3(0.15f, 0.15f, 0.4f));
            _tailB = NewBox(_tailA, "tailB", _matBody, new Vector3(0f, 0.14f, -0.27f), new Vector3(0.13f, 0.13f, 0.34f));
            _tailC = NewBox(_tailB, "tailC", _matDark, new Vector3(0f, 0.14f, -0.23f), new Vector3(0.11f, 0.11f, 0.28f));

            // v4.9 去翅膀：MC 方块猫不该有翅膀（折叠态在背面视角像两根灰条）
        }

        // 头部位置赋值：lp 语义 = 相对 body 的偏移（猫单位）；rig 位置按 body 当前缩放逆换算
        internal void SetHeadLocal(Vector3 lp)
        {
            if (_headRig == null || _body == null) return;
            Vector3 bs = _body.localScale;
            _headRig.localPosition = new Vector3(
                lp.x / Mathf.Max(1e-4f, bs.x),
                lp.y / Mathf.Max(1e-4f, bs.y),
                lp.z / Mathf.Max(1e-4f, bs.z));
        }

        private static Transform NewBox(Transform parent, string name, Material mat, Vector3 localPos, Vector3 size)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            Vector3 psc = parent.lossyScale; // 消除 body 非等比缩放：值保持 ×猫缩放 语义
            go.transform.localPosition = new Vector3(
                localPos.x * _rootScale / Mathf.Max(1e-4f, psc.x),
                localPos.y * _rootScale / Mathf.Max(1e-4f, psc.y),
                localPos.z * _rootScale / Mathf.Max(1e-4f, psc.z));
            go.transform.localRotation = Quaternion.identity;
            Vector3 ps = parent.lossyScale; // 补偿父级缩放（body 是非等比缩放的），保证盒子世界尺寸 = size
            go.transform.localScale = new Vector3(
                size.x * _rootScale / Mathf.Max(1e-4f, ps.x),
                size.y * _rootScale / Mathf.Max(1e-4f, ps.y),
                size.z * _rootScale / Mathf.Max(1e-4f, ps.z));
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            return go.transform;
        }

        /// <summary>圆头：球体图元，缩放/位置补偿语义与 NewBox 相同。</summary>
        private static Transform NewSphere(Transform parent, string name, Material mat, Vector3 localPos, Vector3 size)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = name;
            go.transform.SetParent(parent, false);
            Vector3 psc = parent.lossyScale;
            go.transform.localPosition = new Vector3(
                localPos.x * _rootScale / Mathf.Max(1e-4f, psc.x),
                localPos.y * _rootScale / Mathf.Max(1e-4f, psc.y),
                localPos.z * _rootScale / Mathf.Max(1e-4f, psc.z));
            go.transform.localRotation = Quaternion.identity;
            Vector3 ps = parent.lossyScale;
            go.transform.localScale = new Vector3(
                size.x * _rootScale / Mathf.Max(1e-4f, ps.x),
                size.y * _rootScale / Mathf.Max(1e-4f, ps.y),
                size.z * _rootScale / Mathf.Max(1e-4f, ps.z));
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            return go.transform;
        }

        /// <summary>把 _curPos 贴到脚下地形高度（球面方向 × QueryModifiedHeight），与伊卡洛斯同一地面。
        /// 根点需抬高「爪底离根点的本地距离×缩放」，否则整条腿埋进地形。</summary>
        internal void SnapToTerrain()
        {
            float m = _curPos.magnitude;
            if (m < 1f) return;
            Vector3 dir = _curPos / m;
            float h = GroundRadius(dir, m);
            float lift = PawLift * (_cat != null ? _cat.transform.localScale.x : 1.6f); // v10: 爪底=根点-0.36（旧0.66悬空0.3×缩放）
            _curPos = dir * (h + lift);
        }

        /// <summary>查询球面方向的地形半径；失败时退回参考半径。</summary>
        internal static float GroundRadius(Vector3 dir, float fallback)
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

        /// <summary>把球面切平面上的点投到地面高度（v8.2）：目标点必须落在地上，
        /// 否则猫会沿径向追空中楼阁、又被贴地逻辑拍回，原地跑步机。</summary>
        internal Vector3 SnapToGround(Vector3 p)
        {
            float m = p.magnitude;
            if (m < 1f) return p;
            Vector3 dir = p / m;
            float lift = PawLift * (_cat != null ? _cat.transform.localScale.x : 1.6f); // v10: 与爪底同基准（旧0.66目标点虚高0.48m）
            return dir * (GroundRadius(dir, m - lift) + lift);
        }

        private void OnDestroy()
        {
            if (_cat != null) UnityEngine.Object.Destroy(_cat);
        }
    }
}
