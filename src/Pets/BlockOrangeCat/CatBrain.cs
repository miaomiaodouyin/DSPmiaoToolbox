// ✅<热更新> 猫行为大脑 v10 —— 一份源码两处编译：
//   1) 编进主 DLL（默认大脑，随正式包发布）；
//   2) build-hot.ps1 单独编成 CatHot.dll → PetTestHook.HotLoad() 运行时热替换，
//      改行为 → 秒级编译 → 游戏内注入 → PetInfo/PetShot/PetMetrics 验证，全程不退出游戏。
// Tick 内含：状态机推进 + 移动目标 + 贴地/碰撞后置 + 朝向 + 全套程序化动画。
// 依赖 MechaPetCat 的公共面：Env* 环境快照（主类每帧算好）、内部状态字段、Enter/PickIdle/
// StartPounce/SnapToGround/SnapToTerrain/GroundRadius/FaceTo/SetHeadLocal/ResolveBuildingCollision。
// 热替换安全：状态字段全在 MechaPetCat 上，换大脑后行为无缝继续；Mono 无法卸载程序集，
// 每次热替换泄漏旧程序集（~几十 KB），开发会话内可忽略。
//
// v10「活物化」要点（r0 基线实测 snapMax.leg=117°/帧、idleAlive=0.50 后针对性改造）：
//   ① 姿态阻尼：所有关节目标角不再单帧硬赋值，改指数 Slerp（腿 26/s、身 13/s、头 17/s、尾 13/s），
//      状态切换从 117° 瞬移变成 ~0.15s 连续过渡——这是「灵活」的第一来源。
//   ② 步态与真实地速绑定：_gaitPhase 按本帧实际位移推进，腿摆幅 ∝ 速度。机甲停/猫被挡 →
//      步频归零腿自然站住（旧版按时间恒频空蹬=跑步机空转）。
//   ③ 微表情常开：呼吸起伏全状态覆盖、每 4.6s 眨眼、偶发耳朵抽动、跟随中周期性回头瞥机甲。
//   ④ 过弯侧倾 _turnLean 真正计算（旧版字段从未赋值恒 0，侧倾特性是死的）。
//   ⑤ 距离度量改弦长（旧 XZ 压平：高度混入/纬向漏算）、Alert 不再每帧重入、扑击切平面修复。
using System;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal sealed class CatBrain : ICatBrain
    {
#if HOT_BRAIN
        public static string Ver = "hot";
#else
        public static string Ver = "builtin";
#endif

        private static float K(float rate) { return 1f - Mathf.Exp(-rate * Time.deltaTime); }

        // v11 角速度限幅：指数阻尼遇到状态切换的大角度差（如 Sit 后腿 88 → Follow -52，
        // 140°×0.26/帧 ≈ 46°/帧 = r3 idle snapMax 实测值）会单帧猛跳。
        // v11b 1300→1100：r5 实测尖帧（dtMax 0.237s/0.049s）下 1300 仍出 20.3/23.5°/帧，
        // 1100 对应 ≤18/20°，且步态峰值 <1100°/s 恰好不被削。
        private const float MaxRotRate = 1100f;

        private static void DRot(Transform t, Quaternion want, float rate)
        {
            if (t == null) return;
            Quaternion cur = t.localRotation;
            Quaternion next = Quaternion.Slerp(cur, want, K(rate));
            // v11b 用 smoothDeltaTime 而非 deltaTime：渲染尖峰帧（r4 walk snapMax 59.4°/帧
            // ≈ 45ms 尖帧 × 1300°/s 实锤）下限幅也跟着放大；平滑值在尖帧保持 ~10ms 量级，
            // 单帧步进仍 ≤13°，持续低帧率时又能跟上真实帧时。
            t.localRotation = Quaternion.RotateTowards(cur, next, MaxRotRate * Time.smoothDeltaTime);
        }

        private static void DPos(Transform t, Vector3 want, float rate)
        { if (t != null) t.localPosition = Vector3.Lerp(t.localPosition, want, K(rate)); }

        private static void DScale(Transform t, Vector3 want, float rate)
        { if (t != null) t.localScale = Vector3.Lerp(t.localScale, want, K(rate)); }

        public void Tick(MechaPetCat c)
        {
            Vector3 mpos = c.EnvMpos;
            Transform mtr = c.EnvMtr;
            float speed = c.EnvSpeed;
            Vector3 fwd = c.EnvFwd;
            Vector3 right = c.EnvRight;
            float dt = Time.deltaTime;
            Vector3 prevCur = c._curPos; // v10 过弯侧倾：记录 Tick 起点位置

            // v9.3 活体跟随：跟随点不再是死槽位——侧向正弦摆动 + 距离呼吸 + 速度起伏，
            // 猫画出 S 形曲线跑动（v9.2 固定侧后点被反馈「位置固定、非常呆」）。
            if (speed > 0.4f) c._weaveT += dt; else c._weaveT = 0f;
            float weave = Mathf.Sin(c._weaveT * 2.1f) * 1.15f + Mathf.Sin(c._weaveT * 4.7f + 1.3f) * 0.3f;
            float back = Mathf.Max(1.2f, c.CfgBack * 0.75f) + Mathf.Sin(c._weaveT * 1.4f + 0.8f) * 0.6f;
            float side = c.CfgSide * 0.55f + weave;
            Vector3 follow = c.SnapToGround(mpos - fwd * back + right * side);
            MechaPetCat.DbgFollow = follow; // v10：遥测跟随大脑实际目标（旧版报的是主类固定正后方5m）

            // v10 距离度量：弦长代替世界 XZ 压平（与主类 EnvFar 同口径）
            float distToMecha = Vector3.Distance(c._curPos, mpos);
            bool mechaFar = c.EnvFar;

            // —— 机甲离地检测（主类已算 EnvFly）：飞行是最高优先级 ——
            bool mechaFlying = c.EnvFly;
            if (mechaFlying && c._state != MechaPetCat.PetState.Fly) c.Enter(MechaPetCat.PetState.Fly);
            if (!mechaFlying && c._state == MechaPetCat.PetState.Fly) c.Enter(speed > 0.4f ? MechaPetCat.PetState.Follow : c.PickIdle(0f));

            // —— 机甲一动，猫立刻跟上：打断一切定格/花活状态（不让猫被落下）——
            if (!mechaFlying && speed > 0.4f &&
                (c._state == MechaPetCat.PetState.Sit || c._state == MechaPetCat.PetState.Groom || c._state == MechaPetCat.PetState.Stretch ||
                  c._state == MechaPetCat.PetState.CrouchWiggle || c._state == MechaPetCat.PetState.Circle || c._state == MechaPetCat.PetState.LookAround))
                c.Enter(MechaPetCat.PetState.Follow);

            // —— 机甲原地转身同理：猫该在正后方 5m，偏离超过 1.2m 就起身挪位（防止机甲模型转到猫身上）——
            if (!mechaFlying && (follow - c._curPos).magnitude > 1.2f &&
                (c._state == MechaPetCat.PetState.Sit || c._state == MechaPetCat.PetState.Groom || c._state == MechaPetCat.PetState.Stretch ||
                  c._state == MechaPetCat.PetState.CrouchWiggle || c._state == MechaPetCat.PetState.LookAround))
                c.Enter(MechaPetCat.PetState.Follow);

            // —— 远距：瞬移 + Alert（任何状态打断；机甲飞行时不瞬移，靠 Fly 追上去）——
            if (mechaFar && !mechaFlying)
            {
                c._curPos = follow;
                c.SnapToTerrain();
                c._posValid = true;
                // v10 修复：旧条件 (wasFar || state!=Alert) 在远距期间每帧都成立 → Alert 被逐帧重入，
                // _stateT 永远清零、Enter 计数爆炸。只在「不是 Alert」时进入一次。
                if (c._state != MechaPetCat.PetState.Alert) c.Enter(MechaPetCat.PetState.Alert, 0.45f);
            }
            c._wasFar = mechaFar;

            // —— 状态机推进 ——
            switch (c._state)
            {
                case MechaPetCat.PetState.Alert:
                    if (c._stateT >= c._stateDur) c.Enter(mechaFar ? MechaPetCat.PetState.Alert : c.PickIdle(speed));
                    break;
                case MechaPetCat.PetState.Follow:
                    // v10：只有「贴近机甲」才转入空闲——旧版机甲一停 1.2s 后猫哪怕还落在 9m 外也切定格态，
                    // 定格不位移 → 半路冻住再被 1.2m 规则拽回，来回抖。贴近了再坐下才自然。
                    if (speed < 0.4f && c._stateT > 1.2f && distToMecha < 4.5f) c.Enter(c.PickIdle(speed));
                    else if (speed > 2f && c._stateT > 1f && distToMecha > 4.5f && distToMecha < 9f && UnityEngine.Random.value < dt * 0.12f)
                        c.StartPounce(mpos + fwd * 1.5f); // v9.3 追跑途中偶尔飞扑到机甲前方， playful
                    break;
                case MechaPetCat.PetState.Circle:
                case MechaPetCat.PetState.Zoomies:
                    if (c._stateT >= c._stateDur || distToMecha > c.CfgTeleport * 0.6f) c.Enter(MechaPetCat.PetState.Follow);
                    break;
                case MechaPetCat.PetState.CrouchWiggle:
                    if (c._stateT >= c._stateDur) c.StartPounce(mpos);
                    break;
                case MechaPetCat.PetState.Pounce:
                    if (c._stateT >= c._pounceT)
                    {
                        c._landSquash = 0.22f;
                        c.Enter(c.PickIdle(0f), UnityEngine.Random.Range(2f, 5f));
                    }
                    break;
                default: // Sit / Groom / Stretch / LookAround
                    if (c._stateT >= c._stateDur) c.Enter(speed > 0.4f ? MechaPetCat.PetState.Follow : c.PickIdle(0f));
                    break;
            }

            // —— 位置目标 ——
            Vector3 target = follow;
            float runSpeed = 9f;
            switch (c._state)
            {
                case MechaPetCat.PetState.Circle:
                {
                    c._circleAngle += dt * 2.6f;
                    target = c.SnapToGround(mpos + (fwd * Mathf.Cos(c._circleAngle) + right * Mathf.Sin(c._circleAngle)) * Mathf.Max(5f, 2.4f + c.CfgSide * 0.3f)); // v5 距机甲至少 5m；v8.2 切平面环+贴地
                    runSpeed = 7f;
                    break;
                }
                case MechaPetCat.PetState.Zoomies:
                {
                    c._zigPhase += dt * 9f;
                    float r = Mathf.Max(5f, 3.2f + Mathf.Sin(c._zigPhase * 0.7f) * 1.2f); // v5 距机甲至少 5m
                    c._circleAngle += dt * 5.2f;
                    target = c.SnapToGround(mpos + (fwd * Mathf.Cos(c._circleAngle) + right * Mathf.Sin(c._circleAngle)) * r);
                    runSpeed = 21f;
                    break;
                }
                case MechaPetCat.PetState.Fly:
                {
                    // 展翅飞行 v9.3：侧向摆动 + 距离呼吸 + 高度起伏，像鸟一样忽左忽右地伴飞
                    if (speed > 0.4f) c._weaveT += dt;
                    float fw = Mathf.Sin(c._weaveT * 1.6f) * 1.6f + Mathf.Sin(c._weaveT * 3.1f + 0.9f) * 0.5f;
                    float fb = 5f + Mathf.Sin(c._weaveT * 1.1f + 0.4f) * 1.4f;
                    target = mpos - fwd * fb + right * fw;
                    runSpeed = Mathf.Max(14f, speed * 1.6f, (target - c._curPos).magnitude * 2.2f);
                    c._curPos = Vector3.MoveTowards(c._curPos, target, runSpeed * dt);
                    // v10：bodyC 改用 BodyCtr=0.6（身体中心离根点的真实距离；旧 0.66 是爪深，语义混用）
                    Vector3 cdir = c._curPos.normalized;
                    float catGroundR = MechaPetCat.GroundRadius(cdir, c._curPos.magnitude);
                    float bodyC = MechaPetCat.BodyCtr * (c._cat != null ? c._cat.transform.localScale.x : 1.6f);
                    float wantAlt = Mathf.Max(0.2f, c.EnvAlt - bodyC) + Mathf.Sin(c._weaveT * 2.3f) * 0.55f;
                    c._curPos = cdir * Mathf.Lerp(c._curPos.magnitude, catGroundR + wantAlt, 1f - Mathf.Exp(-10f * dt));
                    break;
                }
                case MechaPetCat.PetState.CrouchWiggle:
                    target = c._curPos; // 原地压低瞄准
                    break;
                case MechaPetCat.PetState.Pounce:
                {
                    // 抛物线：沿球面插值方向 + 查询脚下地形高度 + 竖直 sin 弧（飞扑不穿地）
                    float k = Mathf.Clamp01(c._stateT / Mathf.Max(0.15f, c._pounceT));
                    Vector3 fdir = Vector3.Lerp(c._pounceFrom, c._pounceTo, k);
                    float fm = fdir.magnitude;
                    Vector3 fd = fm < 0.01f ? c._pounceFrom.normalized : fdir / fm;
                    float arc = Mathf.Sin(k * Mathf.PI) * 0.85f;
                    float gr = MechaPetCat.GroundRadius(fd, fm) + MechaPetCat.PawLift * (c._cat != null ? c._cat.transform.localScale.x : 1.6f); // v10: 爪底贴地
                    c._curPos = fd * (gr + arc);
                    c._cat.transform.position = c._curPos;
                    MechaPetCat.DbgCurMoved = (c._curPos - MechaPetCat.DbgCur).magnitude; // v10: 扑击帧也记账（旧版早退跳过，指标读到陈旧值）
                    c.FaceTo(mpos, 14f);
                    Animate(c);
                    return;
                }
                default:
                    // 及时跟随：距离越远追得越猛（速度不足时按距离补足），贴身则自然减速；
                    // v9.3 速度起伏 ±12%：匀速直线太机械，忽快忽慢才像活物
                    runSpeed = Mathf.Max(9f, speed * 1.35f, (target - c._curPos).magnitude * 1.8f) * (1f + Mathf.Sin(c._weaveT * 2.1f + 0.5f) * 0.12f);
                    break;
            }

            if (c._state != MechaPetCat.PetState.Pounce && c._state != MechaPetCat.PetState.Fly) // 飞行/飞扑自管高度，不走地面追踪
            {
                if (c._state == MechaPetCat.PetState.CrouchWiggle || c._state == MechaPetCat.PetState.Sit || c._state == MechaPetCat.PetState.Groom || c._state == MechaPetCat.PetState.Stretch || c._state == MechaPetCat.PetState.Alert || c._state == MechaPetCat.PetState.LookAround)
                {
                    // 定格类状态：不位移
                }
                else
                {
                    MechaPetCat.DbgMoveN++; MechaPetCat.DbgTarget = target; MechaPetCat.DbgRunSpeed = runSpeed;
                    c._curPos = Vector3.MoveTowards(c._curPos, target, runSpeed * dt);
                    MechaPetCat.DbgAfterMove = c._curPos;
                }
            }

            if (c._state != MechaPetCat.PetState.Fly) c.SnapToTerrain(); // 每帧贴地：保持与伊卡洛斯同一地面高度（飞行时同机甲高度）
            MechaPetCat.DbgAfterSnap = c._curPos;
            MechaPetCat.DbgPush = Vector3.zero;
            c.ResolveBuildingCollision(); // 与建筑碰撞：重叠时沿推出方向滑出，不穿模
            MechaPetCat.DbgCurMoved = (c._curPos - MechaPetCat.DbgCur).magnitude;
            MechaPetCat.DbgAfterResolve = c._curPos;
            c._cat.transform.position = c._curPos;

            // 朝向：跑动朝目标，定格朝机甲
            Vector3 face = (c._state == MechaPetCat.PetState.Circle || c._state == MechaPetCat.PetState.Zoomies || c._state == MechaPetCat.PetState.Follow)
                ? (target - c._curPos) : (mpos - c._curPos);
            c.FaceTo(c._cat.transform.position + (face.sqrMagnitude > 1e-6f ? face : (mtr != null ? mtr.forward : fwd)), c._state == MechaPetCat.PetState.Zoomies ? 12f : 8f);

            // —— v10 过弯侧倾（旧版 _turnLean 从未被赋值=恒0，Follow 姿势里的侧倾是死特性）——
            {
                Vector3 upL = c._curPos.normalized;
                Vector3 vel = (c._curPos - prevCur) / Mathf.Max(1e-5f, dt);
                Vector3 vFlat = vel - upL * Vector3.Dot(vel, upL);
                Vector3 fFlat = face - upL * Vector3.Dot(face, upL);
                float leanTgt = 0f;
                if (vFlat.magnitude > 1.2f && vFlat.magnitude < 15f && fFlat.sqrMagnitude > 1e-4f)
                {
                    float sgn = Vector3.Dot(Vector3.Cross(fFlat.normalized, vFlat.normalized), upL);
                    leanTgt = Mathf.Clamp(sgn * 35f, -20f, 20f);
                }
                c._turnLean = Mathf.Lerp(c._turnLean, leanTgt, 1f - Mathf.Exp(-5f * dt));
            }

            Animate(c);
        }

        // =====================================================================
        //  程序化动画：每个状态一套姿势/节律（全部三角函数驱动，无动画文件）
        //  v10：先算出各关节「目标姿态」，最后统一指数阻尼落位 —— 状态之间连续过渡，不再单帧跳变。
        // =====================================================================
        private void Animate(MechaPetCat c)
        {
            float t = c._t;
            float dt = Time.deltaTime;
            // 诊断采样：腿/尾/头欧拉角进静态遥测（PetInfo 读取，验证动画真在驱动关节）
            if (c._legs != null && c._legs.Length > 0 && c._legs[0] != null) MechaPetCat.DbgLegEuler = c._legs[0].localEulerAngles;
            if (c._tailB != null) MechaPetCat.DbgTailEuler = c._tailB.localEulerAngles;
            if (c._head != null) MechaPetCat.DbgHeadEuler = c._head.localEulerAngles;

            // ---- 本帧真实地速（主类已结算 DbgCurMoved）：步态的油门 ----
            float act = MechaPetCat.DbgCurMoved / Mathf.Max(1e-5f, dt);
            if (act < 0f) act = 0f;
            bool gaitState = c._state == MechaPetCat.PetState.Follow || c._state == MechaPetCat.PetState.Circle || c._state == MechaPetCat.PetState.Zoomies;
            // 步频 = 实际速度 / 步幅（堵住 → 频率归零 → 腿停，不再空蹬）；摆幅随速度饱和
            if (gaitState) c._gaitPhase += Mathf.Clamp(act / 1.1f, 0f, 13f) * 2f * Mathf.PI * dt;
            float gait = Mathf.Clamp01(act / 2.4f);
            float w = c._gaitPhase;

            // ================= 精致网格猫：整体动画（无分部件） =================
            if (c.IsMeshCat)
            {
                float squashM = c._landSquash > 0f ? Mathf.Clamp01(c._landSquash / 0.22f) : 0f;
                if (c._landSquash > 0f) c._landSquash -= dt;
                float bob = 0f, pitch = 0f, roll = 0f, sq = 0f;
                switch (c._state)
                {
                    case MechaPetCat.PetState.Follow:
                    case MechaPetCat.PetState.Circle:
                    case MechaPetCat.PetState.Zoomies:
                        bob = Mathf.Abs(Mathf.Sin(w)) * 0.06f * gait;         // 跑动弹跳（v10 速度绑定）
                        pitch = Mathf.Sin(w) * 4f * gait;
                        sq = Mathf.Abs(Mathf.Sin(w)) * 0.04f * gait;
                        break;
                    case MechaPetCat.PetState.Fly:
                        bob = Mathf.Sin(t * 4f) * 0.05f;
                        pitch = -8f + Mathf.Sin(t * 2f) * 3f;               // 机头微沉 + 起伏
                        roll = Mathf.Sin(t * 1.5f) * 6f;
                        break;
                    case MechaPetCat.PetState.Pounce:
                        pitch = -14f;                                        // 飞扑俯冲姿态
                        break;
                    case MechaPetCat.PetState.Sit:
                    case MechaPetCat.PetState.Groom:
                        sq = Mathf.Sin(t * 3f) * 0.02f;                     // 坐姿呼吸起伏
                        break;
                    case MechaPetCat.PetState.Alert:
                        pitch = -12f;                                        // 警觉抬头
                        roll = Mathf.Sin(t * 40f) * 1.5f;                   // 炸毛微颤
                        break;
                }
                Vector3 sc = Vector3.one;
                if (squashM > 0f) sc = new Vector3(1f + squashM * 0.25f, 1f - squashM * 0.35f, 1f + squashM * 0.25f);
                else if (sq > 0f) sc = new Vector3(1f + sq, 1f - sq, 1f + sq);
                if (c._meshVisual != null)
                {
                    // v10 阻尼：网格猫姿态同样平滑过渡
                    DScale(c._meshVisual, Vector3.Scale(c._meshBaseScale, sc), 18f);
                    DPos(c._meshVisual, Vector3.up * bob, 16f);
                    DRot(c._meshVisual, Quaternion.Euler(pitch, 0f, roll), 15f);
                }
                return;
            }

            // ================= 方块猫：目标姿态（先声明默认站姿，各状态覆写） =================
            Vector3 bodyP = new Vector3(0f, 0.62f, 0f);
            Quaternion bodyR = Quaternion.identity;
            Quaternion l0 = Quaternion.identity, l1 = Quaternion.identity, l2 = Quaternion.identity, l3 = Quaternion.identity;
            // v11 髋位目标（腿挂根节点，不随身体动；坐姿类状态把后髋下移到贴地层，后腿才能放平不悬空）
            Vector3[] lb = c._legBase;
            Vector3 h0 = lb != null ? lb[0] : new Vector3(-0.18f, 0.3f, 0.36f);
            Vector3 h1 = lb != null ? lb[1] : new Vector3(0.18f, 0.3f, 0.36f);
            Vector3 h2 = lb != null ? lb[2] : new Vector3(-0.18f, 0.3f, -0.36f);
            Vector3 h3 = lb != null ? lb[3] : new Vector3(0.18f, 0.3f, -0.36f);
            Vector3 headLp = new Vector3(0f, 0.5f, 0.72f);
            Quaternion headR = Quaternion.identity;
            Quaternion tA = Quaternion.identity, tB = Quaternion.identity, tC = Quaternion.identity;
            Vector3 tCs = Vector3.one;

            switch (c._state)
            {
                case MechaPetCat.PetState.Fly:
                {
                    // 展翅飞行 v10：前腿当主翼「大幅扇翼」（注释早就承诺但旧代码是固定角=死的），
                    // 后腿反相小幅度配平；下压-上抬 2.07Hz；身体起伏/侧倾随扇动
                    float fw = t * 13f;
                    bodyP = new Vector3(0f, 0.66f, 0f);
                    bodyR = Quaternion.Euler(-10f + Mathf.Sin(fw) * 4f, 0f, Mathf.Sin(fw * 0.5f) * 4f);
                    float flap = Mathf.Sin(fw) * 38f;
                    l0 = Quaternion.Euler(-46f + flap, 0f, 0f);
                    l1 = Quaternion.Euler(-46f + Mathf.Sin(fw + 0.3f) * 38f, 0f, 0f); // 左右翼微相位差，不机械同步
                    l2 = Quaternion.Euler(74f - flap * 0.5f, 0f, 0f);
                    l3 = Quaternion.Euler(74f - Mathf.Sin(fw + 0.3f) * 19f, 0f, 0f);
                    headLp = new Vector3(0f, 0.5f, 0.72f);
                    headR = Quaternion.Euler(-8f + Mathf.Sin(fw) * 3f, 0f, 0f);
                    tA = Quaternion.Euler(-24f + Mathf.Sin(fw) * 4f, 0f, 0f); // 尾巴拉直当舵
                    tB = Quaternion.identity;
                    tC = Quaternion.identity;
                    tCs = Vector3.one;
                    break;
                }
                case MechaPetCat.PetState.Alert:
                {
                    // 定格抬头，尾巴竖直炸毛（微颤）
                    bodyP = new Vector3(0f, 0.66f, 0f);
                    bodyR = Quaternion.Euler(-14f, 0f, 0f);
                    headLp = new Vector3(0f, 0.44f, 0.55f); // v11b 降头补缝：0.55/0.6 时头底离身顶 0.25（r4 shot-1010 悬空实锤），0.44/0.55 + 脖子块搭桥
                    headR = Quaternion.Euler(-22f, 0f, 0f);
                    float quiver = Mathf.Sin(t * 40f) * 2f;
                    tA = Quaternion.Euler(78f + quiver, 0f, 0f);
                    tB = Quaternion.identity;
                    tC = Quaternion.identity;
                    tCs = Vector3.one * 1.35f;
                    break;
                }
                case MechaPetCat.PetState.Follow:
                {
                    // 速度分档：慢=Trot 对角步；快=Gallop 双联步（v10：摆幅/起伏全部 ∝ 真实地速）
                    bool gallop = Vector3.Distance(c._curPos, c.EnvMpos) > c.CfgSide + 1.2f || act > 7f;
                    if (gallop)
                    {
                        float swing = 52f * gait;
                        l0 = Quaternion.Euler(Mathf.Sin(w) * swing, 0f, 0f);
                        l1 = Quaternion.Euler(Mathf.Sin(w + 0.25f) * swing, 0f, 0f);
                        l2 = Quaternion.Euler(Mathf.Sin(w + Mathf.PI) * swing, 0f, 0f);
                        l3 = Quaternion.Euler(Mathf.Sin(w + Mathf.PI + 0.25f) * swing, 0f, 0f);
                        float rock = Mathf.Sin(w * 0.5f) * 12f * gait;
                        bodyR = Quaternion.Euler(rock, 0f, c._turnLean);
                        bodyP = new Vector3(0f, 0.62f + Mathf.Abs(Mathf.Sin(w * 0.5f)) * 0.12f * gait, 0f);
                    }
                    else
                    {
                        float swing = 38f * gait;
                        for (int i = 0; i < 4; i++)
                        {
                            float ph = w + ((i == 0 || i == 3) ? 0f : Mathf.PI);
                            Quaternion q = Quaternion.Euler(Mathf.Sin(ph) * swing, 0f, 0f);
                            if (i == 0) l0 = q; else if (i == 1) l1 = q; else if (i == 2) l2 = q; else l3 = q;
                        }
                        bodyR = Quaternion.Euler(Mathf.Sin(w) * 5f * gait, 0f, c._turnLean);
                        bodyP = new Vector3(0f, 0.62f + Mathf.Abs(Mathf.Sin(w)) * 0.05f * gait, 0f);
                    }
                    headLp = new Vector3(0f, 0.5f, 0.72f);
                    // v10 回头瞥一眼机甲：每 6.8s 一个 1s 窗，头甩回去看主人再甩回来（活物的「确认」动作）
                    float yawGlance = 0f;
                    float glanceWin = Mathf.Repeat(t + 2.3f, 6.8f);
                    float glance = glanceWin < 1.0f ? Mathf.Sin(glanceWin * Mathf.PI) : 0f;
                    if (glance > 0.01f && c._cat != null)
                    {
                        Vector3 upG = c._curPos.normalized;
                        Vector3 toM = c.EnvMpos - c._curPos;
                        toM -= upG * Vector3.Dot(toM, upG);
                        if (toM.sqrMagnitude > 1e-4f)
                        {
                            Vector3 lh = c._cat.transform.InverseTransformDirection(toM.normalized);
                            yawGlance = Mathf.Clamp(Mathf.Atan2(lh.x, lh.z) * Mathf.Rad2Deg, -85f, 85f) * glance;
                        }
                    }
                    headR = Quaternion.Euler(Mathf.Sin(w * 0.5f) * 4f * gait, yawGlance, 0f);
                    // 尾巴流线摆（三节相位递进，尾梢最活泼）
                    float trate = gallop ? 8f : 5.5f;
                    tA = Quaternion.Euler(0f, Mathf.Sin(t * trate) * 7f, 26f);
                    tB = Quaternion.Euler(0f, Mathf.Sin(t * trate + 0.8f) * (0.5f * 7f + 0.3f * 26f), 0f);
                    tC = Quaternion.Euler(0f, Mathf.Sin(t * trate + 1.6f) * 26f * 0.7f, 0f);
                    tCs = Vector3.one;
                    break;
                }
                case MechaPetCat.PetState.Circle:
                case MechaPetCat.PetState.Zoomies:
                {
                    // 跑圈/抽风：倾身入弯（roll 随向心方向）+ 步频快（v10 摆幅随速度）
                    bool zoom = c._state == MechaPetCat.PetState.Zoomies;
                    float swing = (zoom ? 58f : 44f) * gait;
                    for (int i = 0; i < 4; i++)
                    {
                        float ph = w + ((i == 0 || i == 3) ? 0f : Mathf.PI);
                        Quaternion q = Quaternion.Euler(Mathf.Sin(ph) * swing, 0f, 0f);
                        if (i == 0) l0 = q; else if (i == 1) l1 = q; else if (i == 2) l2 = q; else l3 = q;
                    }
                    float lean = (zoom ? 18f : 12f) * Mathf.Lerp(0.4f, 1f, gait); // 向内倾
                    bodyR = Quaternion.Euler(Mathf.Sin(w * 0.5f) * 8f * gait, 0f, lean);
                    bodyP = new Vector3(0f, 0.62f + Mathf.Abs(Mathf.Sin(w * 0.5f)) * 0.09f * gait, 0f);
                    headLp = new Vector3(0f, 0.48f, 0.72f);
                    headR = Quaternion.Euler(6f, 0f, lean * 0.3f);
                    float trate = zoom ? 11f : 9f;
                    tA = Quaternion.Euler(0f, Mathf.Sin(t * trate) * 10f, 26f);
                    tB = Quaternion.Euler(0f, Mathf.Sin(t * trate + 0.8f) * 16f, 0f);
                    tC = Quaternion.Euler(0f, Mathf.Sin(t * trate + 1.6f) * 22f, 0f);
                    tCs = Vector3.one;
                    break;
                }
                case MechaPetCat.PetState.CrouchWiggle:
                {
                    // v11b 飞扑前摇（r4 shot-970 教训：v11 的 +6° 几乎水平、读作站立猫）：
                    // 玩具弓要「胸口贴地 + 臀部翘起」的强轮廓 —— 俯角加大到 28°，身体整体
                    // 抬到 0.26（前底 -0.19 贴地、后顶 0.71 翘起），四腿垂直踩实，
                    // 屁股左右扭 + 尾巴尖高频抽动
                    float wig = Mathf.Sin(t * 14f);
                    bodyP = new Vector3(0f, 0.26f, -0.02f);
                    bodyR = Quaternion.Euler(28f, wig * 9f, wig * 3f);
                    l0 = Quaternion.identity;
                    l1 = Quaternion.identity;
                    l2 = Quaternion.identity;
                    l3 = Quaternion.identity;
                    headLp = new Vector3(0f, 0.30f, 0.62f);
                    headR = Quaternion.Euler(-14f, -wig * 5f, 0f); // 头随瞄准微摆
                    tA = Quaternion.Euler(0f, Mathf.Sin(t * 21f) * 22f, 30f);
                    tB = Quaternion.Euler(0f, Mathf.Sin(t * 21f + 1.1f) * 24f, 0f);
                    tC = Quaternion.Euler(0f, Mathf.Sin(t * 21f + 2.2f) * 26f, 0f);
                    tCs = Vector3.one;
                    break;
                }
                case MechaPetCat.PetState.Pounce:
                {
                    // 飞扑空中：前腿前伸后腿后蹬成「飞展」姿势，躯干拱起
                    float k = Mathf.Clamp01(c._stateT / Mathf.Max(0.15f, c._pounceT));
                    float ext = Mathf.Sin(k * Mathf.PI); // 空中伸展度
                    bodyP = new Vector3(0f, 0.66f, 0f);
                    bodyR = Quaternion.Euler(-12f * ext, 0f, 0f);
                    l0 = Quaternion.Euler(-70f * ext, 0f, 0f);
                    l1 = Quaternion.Euler(-64f * ext, 0f, 0f);
                    l2 = Quaternion.Euler(70f * ext, 0f, 0f);
                    l3 = Quaternion.Euler(64f * ext, 0f, 0f);
                    headLp = new Vector3(0f, 0.5f, 0.74f);
                    headR = Quaternion.Euler(-24f * ext, 0f, 0f);
                    tA = Quaternion.Euler(30f + 30f * ext, 0f, 0f);
                    tB = Quaternion.Euler(0f, Mathf.Sin(t * 18f) * 10f, 0f);
                    tC = Quaternion.identity;
                    tCs = Vector3.one;
                    break;
                }
                case MechaPetCat.PetState.Sit:
                {
                    // v11 立坐重做（几何解析定论：腿挂根节点、髋高 .3、地面 = 根 -0.36）：
                    // ① 旧 bodyR +26 符号反了 —— Unity Euler +X = 低头 => 头低臀高（r1 疑点坐实）；
                    // ② 旧后腿 +88° 放平但髋固定 .3 => 后爪悬在 0.66m 半空；
                    // ③ 旧 bodyP .6 臀部离地 .66 根本没坐下。
                    // 新配方：臀部落地（bodyP .06 + 前倾 -24 抬胸口），后髋下移贴地、后腿放平在臀后，
                    // 前腿垂直踩实，尾巴随身体挂架从低臀升起成问号
                    bodyP = new Vector3(0f, 0.06f, -0.10f);
                    bodyR = Quaternion.Euler(-24f, 0f, 0f);
                    l0 = Quaternion.Euler(-4f, 0f, 0f);   // 前腿垂直
                    l1 = Quaternion.Euler(-4f, 0f, 0f);
                    h2 = new Vector3(-0.18f, -0.30f, -0.20f); // 后髋下移到贴地层
                    h3 = new Vector3(0.18f, -0.30f, -0.20f);
                    l2 = Quaternion.Euler(88f, 0f, 0f);   // 后腿放平贴地（爪底 -0.36 ✓）
                    l3 = Quaternion.Euler(88f, 0f, 0f);
                    float look = Mathf.Sin(t * 0.6f) * 24f;
                    headLp = new Vector3(0f, 0.42f, 0.6f);
                    headR = Quaternion.Euler(-10f, look, 0f);
                    // 尾巴竖成问号（向上翘 + 尾尖内勾），缓慢轻摆
                    tA = Quaternion.Euler(64f + Mathf.Sin(t * 1.8f) * 6f, Mathf.Sin(t * 1.2f) * 8f, 0f);
                    tB = Quaternion.Euler(34f, 0f, 0f);
                    tC = Quaternion.Euler(38f, Mathf.Sin(t * 1.8f + 0.6f) * 14f, 0f);
                    tCs = Vector3.one;
                    break;
                }
                case MechaPetCat.PetState.Groom:
                {
                    // v11 舔爪重做：旧 -98° 抬爪在髋高 .3 处横伸，嘴却在 ~.9 —— 腿长 .66
                    // 根本够不到（几何上不可能，r3 shot-920 爪悬半空）。新配方：坐姿底座
                    // （同 Sit：臀落地 + 后髋贴地），左前爪抬到 -140°（爪心到嘴前 ~0.15 内），
                    // 低头迎爪、爪随舔舐节律轻送
                    float n = Mathf.Sin(t * 6f);
                    bodyP = new Vector3(0f, 0.06f, -0.08f);
                    bodyR = Quaternion.Euler(-20f, 0f, 0f);
                    l0 = Quaternion.Euler(-140f + n * 10f, 0f, 0f); // 抬左前爪到嘴前、节律送舔
                    l1 = Quaternion.Euler(-4f, 0f, 0f);
                    h2 = new Vector3(-0.18f, -0.30f, -0.18f);
                    h3 = new Vector3(0.18f, -0.30f, -0.18f);
                    l2 = Quaternion.Euler(86f, 0f, 0f);
                    l3 = Quaternion.Euler(86f, 0f, 0f);
                    headLp = new Vector3(0f, 0.40f, 0.6f);
                    headR = Quaternion.Euler(48f + n * 6f, -14f, 8f); // 低头迎向爪子
                    tA = Quaternion.Euler(0f, Mathf.Sin(t * 2.6f) * 10f, 40f);
                    tB = Quaternion.Euler(0f, Mathf.Sin(t * 2.6f + 0.9f) * 12f, 0f);
                    tC = Quaternion.Euler(0f, Mathf.Sin(t * 2.6f + 1.8f) * 14f, 0f);
                    tCs = Vector3.one;
                    break;
                }
                case MechaPetCat.PetState.LookAround:
                {
                    // v8 坐着左右张望：头大幅扫视 ±55°（转到侧面定住看，像被声音吸引），尾巴盘在脚边、尾尖高频甩
                    // v11 底座与 Sit 同步重做（旧 +26 反号 + 后髋悬空，见 Sit 注释）
                    bodyP = new Vector3(0f, 0.06f, -0.10f);
                    bodyR = Quaternion.Euler(-24f, 0f, 0f);
                    l0 = Quaternion.Euler(-4f, 0f, 0f);
                    l1 = Quaternion.Euler(-4f, 0f, 0f);
                    h2 = new Vector3(-0.18f, -0.30f, -0.20f);
                    h3 = new Vector3(0.18f, -0.30f, -0.20f);
                    l2 = Quaternion.Euler(88f, 0f, 0f);
                    l3 = Quaternion.Euler(88f, 0f, 0f);
                    float sweep = Mathf.Sin(t * 1.1f);
                    float sweep2 = Mathf.Sign(sweep) * Mathf.Pow(Mathf.Abs(sweep), 0.6f); // 平顶：侧面停留更久
                    headLp = new Vector3(0f, 0.44f, 0.34f);
                    headR = Quaternion.Euler(-6f + Mathf.Sin(t * 2.7f) * 3f, sweep2 * 55f, 0f);
                    tA = Quaternion.Euler(6f, 30f, 0f);
                    tB = Quaternion.Euler(0f, 34f, 0f);
                    tC = Quaternion.Euler(0f, 20f + Mathf.Sin(t * 7f) * 26f, 0f);
                    tCs = Vector3.one;
                    break;
                }
                case MechaPetCat.PetState.Stretch:
                {
                    // v11 伸懒腰重做：旧 bodyR -16-k*5 反了（+X=低头，前躯该压低却在抬头），
                    // 且前爪 -84° 横伸时爪尖只降到 -.09 悬空。新配方：前躯下压（+20~24°）胸口近地，
                    // 前爪前伸 -25° 近地踩实，后腿垂直蹬直撑起抬高的臀部，头前伸下探，尾巴竖起轻颤
                    float k = 0.5f + 0.5f * Mathf.Sin(t * 1.6f); // 深浅呼吸式起伏
                    bodyP = new Vector3(0f, 0.30f, -0.06f);
                    bodyR = Quaternion.Euler(20f + k * 4f, 0f, 0f);
                    l0 = Quaternion.Euler(-25f, 0f, 0f);
                    l1 = Quaternion.Euler(-25f, 0f, 0f);
                    l2 = Quaternion.identity;
                    l3 = Quaternion.identity;
                    headLp = new Vector3(0f, 0.14f, 0.72f);
                    headR = Quaternion.Euler(-30f, 0f, 0f);
                    float quiver = Mathf.Sin(t * 17f) * 6f;
                    tA = Quaternion.Euler(70f + quiver, 0f, 0f);
                    tB = Quaternion.Euler(quiver * 0.5f, 0f, 0f);
                    tC = Quaternion.identity;
                    tCs = Vector3.one;
                    break;
                }
            }

            // ---- 落地压扁回弹（快速包络，直接作用于身体缩放）----
            float squash = c._landSquash > 0f ? Mathf.Clamp01(c._landSquash / 0.22f) : 0f;
            if (c._landSquash > 0f) c._landSquash -= dt;

            // ---- v10 公共微动作：呼吸常开（所有地面状态、飞行/扑击除外）——「木头」变「活物」的基础层 ----
            if (c._state != MechaPetCat.PetState.Fly && c._state != MechaPetCat.PetState.Pounce)
            {
                bodyP += Vector3.up * (Mathf.Sin(t * 1.9f + 0.7f) * 0.012f);
                bodyP.z += Mathf.Sin(t * 0.9f + 2.1f) * 0.006f; // 重心微漂
            }

            // ---- v10 眨眼：每 4.6s 一次 0.13s 快速闭合（双眼同步）----
            if (c._eyeL != null && c._eyeBaseScale.sqrMagnitude > 0f)
            {
                float bl = Mathf.Repeat(t + 1.37f, 4.6f);
                float close = bl < 0.13f ? Mathf.Sin(bl / 0.13f * Mathf.PI) : 0f;
                Vector3 es = new Vector3(c._eyeBaseScale.x,
                    Mathf.Max(0.001f, c._eyeBaseScale.y * (1f - 0.9f * close)), c._eyeBaseScale.z);
                c._eyeL.localScale = es;
                if (c._eyeR != null) c._eyeR.localScale = es;
            }

            // ---- v10 耳朵抽动：每 7.3s 一次 0.22s 后抿（被动耳）----
            {
                float tw = Mathf.Repeat(t + 3.1f, 7.3f);
                float flick = tw < 0.22f ? Mathf.Sin(tw / 0.22f * Mathf.PI) : 0f;
                DRot(c._earL, Quaternion.Euler(-flick * 12f, 0f, 0f), 20f);
                DRot(c._earR, Quaternion.Euler(-flick * 12f, 0f, 0f), 20f);
            }

            // ---- 落地压扁：身体非等比缩放直接置（包络本身已平滑）----
            Vector3 bodyScale = squash > 0f ? new Vector3(1f + squash * 0.25f, 1f - squash * 0.35f, 1f + squash * 0.25f) : Vector3.one;
            if (c._body != null) c._body.localScale = Vector3.Scale(c._bodyBase, bodyScale);

            // ---- 统一阻尼落位：状态切换时目标角突变、实际角指数逼近 → 连续过渡（r0: 117°/帧 → r1: 24~59°）----
            // v11 髋位落位：坐姿类状态下移后髋贴地（h2/h3），退出状态时随 hN 回到站立基准平滑复位
            if (c._legs != null && c._legs.Length > 3)
            {
                DPos(c._legs[0], h0, 15f);
                DPos(c._legs[1], h1, 15f);
                DPos(c._legs[2], h2, 15f);
                DPos(c._legs[3], h3, 15f);
            }
            // v10b 腿 26→30：切换瞬间大角度差（如 Follow±52 → CrouchWiggle 66）再顺一点
            DRot(c._legs != null && c._legs.Length > 3 ? c._legs[0] : null, l0, 30f);
            DRot(c._legs != null && c._legs.Length > 3 ? c._legs[1] : null, l1, 30f);
            DRot(c._legs != null && c._legs.Length > 3 ? c._legs[2] : null, l2, 30f);
            DRot(c._legs != null && c._legs.Length > 3 ? c._legs[3] : null, l3, 30f);
            DPos(c._body, bodyP, 15f);
            DRot(c._body, bodyR, 13f);
            // 头部挂架位置（等价 SetHeadLocal 的逆缩放换算，但带阻尼）
            if (c._headRig != null && c._body != null)
            {
                Vector3 bs = c._body.localScale;
                Vector3 rp = new Vector3(
                    headLp.x / Mathf.Max(1e-4f, bs.x),
                    headLp.y / Mathf.Max(1e-4f, bs.y),
                    headLp.z / Mathf.Max(1e-4f, bs.z));
                DPos(c._headRig, rp, 15f);
            }
            DRot(c._head, headR, 17f);
            DRot(c._tailA, tA, 13f);
            DRot(c._tailB, tB, 13f);
            DRot(c._tailC, tC, 13f);
            DScale(c._tailC, tCs, 8f);
        }
    }
}
