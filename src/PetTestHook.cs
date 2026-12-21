// �?测试钩子> 猫宠物行�?外观验证（仅开发与仿真器回归用，随包发布但平时不被调用�?// PetInfo()      �?{ state, stateT, stateDur, pos, mechaPos, dist } JSON：观察状态机推进
// PetPose(int)   �?强制进入指定状态（0 Follow 1 Circle 2 Zoomies 3 CrouchWiggle 4 Pounce 5 Sit 6 Groom 7 Stretch 8 Alert），
//                  供逐态截图比对姿�?// PetShot(arg)   �?独立肖像相机多角度截图到 reports\pet\shot-<编号>.png；arg = 编号*10+视角
//                  （视�?0 右侧 1 正面 2 背面 3 左侧 4 俯视 5 四分之三；arg<10 兼容旧调�?右侧�?
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace DSPBlueprintOffset
{
    public static class PetTestHook
    {
        private static MechaPetCat Cat
        {
            get
            {
                if (GameMain.mainPlayer == null) return null;
                return UnityEngine.Object.FindObjectOfType<MechaPetCat>();
            }
        }

        private static StrangeCubePet Cube
        {
            get
            {
                if (GameMain.mainPlayer == null) return null;
                return UnityEngine.Object.FindObjectOfType<StrangeCubePet>();
            }
        }

        internal static string Esc(string s)
        {
            return s == null ? "" : s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        public static string PetInfo()
        {
            var cat = Cat;
            var sb = new StringBuilder(256);
            sb.Append('{');
            if (cat == null)
            {
                sb.Append("\"alive\":false");
            }
            else
            {
                Vector3 p = GameMain.mainPlayer != null ? GameMain.mainPlayer.position : Vector3.zero;
                sb.Append("\"alive\":true");
                sb.Append(",\"insts\":").Append(UnityEngine.Object.FindObjectsOfType<MechaPetCat>().Length);
                sb.Append(",\"state\":\"").Append(Esc(cat.StateName)).Append('"');
                // 大脑来源：实例程序集名（builtin=DSPMiaoToolbox / 热更=CatHot�? �?Ver 静态字�?
                
                    string brainAsm = cat.Brain != null ? cat.Brain.GetType().Assembly.GetName().Name : "null";
                string brainVer = "?";
                if (cat.Brain != null)
                {
                    var vf = cat.Brain.GetType().GetField("Ver");
                    if (vf != null) brainVer = (vf.GetValue(null) ?? "?").ToString();
                }
                sb.Append(",\"brain\":\"").Append(Esc(brainAsm)).Append("/").Append(Esc(brainVer)).Append('"');
                sb.Append(",\"mesh\":\"").Append(Esc(PetMeshCat.LastError)).Append('"');
                try
                {
                    // 独立模组版：入口�?MiaoPetPlugin，配置走 BepInEx 标准 Config（无 _configPath 字段�?
                    
                    // 合并版（4.8.0 起宠物并入工具箱）：入口是 BlueprintOffsetPlugin，cfgPath 走工具箱主配置
                    var pl = UnityEngine.Object.FindObjectOfType<BlueprintOffsetPlugin>();
                    if (pl != null) sb.Append(",\"cfgPath\":\"").Append(Esc(pl.ConfigPath)).Append('"');
                }
                catch (Exception) { }
                var f = typeof(MechaPetCat).GetField("_stateT", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var d = typeof(MechaPetCat).GetField("_stateDur", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (f != null) sb.Append(",\"stateT\":").Append(((float)f.GetValue(cat)).ToString("0.00"));
                if (d != null) sb.Append(",\"stateDur\":").Append(((float)d.GetValue(cat)).ToString("0.00"));
                sb.Append(",\"mechaPos\":[").Append(p.x.ToString("0.0")).Append(',').Append(p.y.ToString("0.0")).Append(',').Append(p.z.ToString("0.0")).Append(']');
                sb.Append(",\"tgt\":[").Append(MechaPetCat.DbgFollow.x.ToString("0.0")).Append(',').Append(MechaPetCat.DbgFollow.y.ToString("0.0")).Append(',').Append(MechaPetCat.DbgFollow.z.ToString("0.0")).Append(']');
                sb.Append(",\"cur\":[").Append(MechaPetCat.DbgCur.x.ToString("0.0")).Append(',').Append(MechaPetCat.DbgCur.y.ToString("0.0")).Append(',').Append(MechaPetCat.DbgCur.z.ToString("0.0")).Append(']');
                sb.Append(",\"speed\":").Append(MechaPetCat.DbgSpeed.ToString("0.00"));
                sb.Append(",\"lp\":\"").Append(Esc(MechaPetCat.DbgLp ?? "null")).Append('"');
                sb.Append(",\"lpRotDps\":").Append(MechaPetCat.DbgLpRotDelta.ToString("0.00"));
                sb.Append(",\"moved\":").Append(MechaPetCat.DbgCurMoved.ToString("0.000"));
                sb.Append(",\"enterN\":").Append(MechaPetCat.DbgEnterCount);
                sb.Append(",\"lastEnter\":\"").Append(Esc(MechaPetCat.DbgLastEnter ?? "")).Append('"');
                sb.Append(",\"dt\":").Append(MechaPetCat.DbgDt.ToString("0.000"));
                sb.Append(",\"frame\":").Append(MechaPetCat.DbgFrame);
                sb.Append(",\"moveN\":").Append(MechaPetCat.DbgMoveN);
                sb.Append(",\"afterMove\":[").Append(MechaPetCat.DbgAfterMove.x.ToString("0.00")).Append(',').Append(MechaPetCat.DbgAfterMove.y.ToString("0.00")).Append(',').Append(MechaPetCat.DbgAfterMove.z.ToString("0.00")).Append(']');
                sb.Append(",\"afterSnap\":[").Append(MechaPetCat.DbgAfterSnap.x.ToString("0.00")).Append(',').Append(MechaPetCat.DbgAfterSnap.y.ToString("0.00")).Append(',').Append(MechaPetCat.DbgAfterSnap.z.ToString("0.00")).Append(']');
                sb.Append(",\"afterResolve\":[").Append(MechaPetCat.DbgAfterResolve.x.ToString("0.00")).Append(',').Append(MechaPetCat.DbgAfterResolve.y.ToString("0.00")).Append(',').Append(MechaPetCat.DbgAfterResolve.z.ToString("0.00")).Append(']');
                sb.Append(",\"moveTarget\":[").Append(MechaPetCat.DbgTarget.x.ToString("0.0")).Append(',').Append(MechaPetCat.DbgTarget.y.ToString("0.0")).Append(',').Append(MechaPetCat.DbgTarget.z.ToString("0.0")).Append(']');
                sb.Append(",\"runSpd\":").Append(MechaPetCat.DbgRunSpeed.ToString("0.0"));
                sb.Append(",\"push\":[").Append(MechaPetCat.DbgPush.x.ToString("0.00")).Append(',').Append(MechaPetCat.DbgPush.y.ToString("0.00")).Append(',').Append(MechaPetCat.DbgPush.z.ToString("0.00")).Append(']');
                sb.Append(",\"catParent\":\"").Append(Esc(cat.name)).Append('"');
                sb.Append(",\"legE\":[").Append(MechaPetCat.DbgLegEuler.x.ToString("0")).Append(',').Append(MechaPetCat.DbgLegEuler.y.ToString("0")).Append(',').Append(MechaPetCat.DbgLegEuler.z.ToString("0")).Append(']');
                sb.Append(",\"tailE\":[").Append(MechaPetCat.DbgTailEuler.x.ToString("0")).Append(',').Append(MechaPetCat.DbgTailEuler.y.ToString("0")).Append(',').Append(MechaPetCat.DbgTailEuler.z.ToString("0")).Append(']');
                sb.Append(",\"headE\":[").Append(MechaPetCat.DbgHeadEuler.x.ToString("0")).Append(',').Append(MechaPetCat.DbgHeadEuler.y.ToString("0")).Append(',').Append(MechaPetCat.DbgHeadEuler.z.ToString("0")).Append(']');
                // v11 摆拍对账：身体姿�?+ 头挂架在猫根本地的位置（猫单位）——判�?                // 拍到的帧是否真处于目标姿势（r5 shot-970 之谜：图�?vs 配方矛盾�?                if (cat._body != null)
{
                    Vector3 be = cat._body.localEulerAngles;
                    sb.Append(",\"bodyE\":[").Append(be.x.ToString("0")).Append(',').Append(be.y.ToString("0")).Append(',').Append(be.z.ToString("0")).Append(']');
                    sb.Append(",\"bodyP\":[").Append(cat._body.localPosition.x.ToString("0.00")).Append(',').Append(cat._body.localPosition.y.ToString("0.00")).Append(',').Append(cat._body.localPosition.z.ToString("0.00")).Append(']');
                    if (cat._headRig != null && cat._cat != null)
                    {
                        Vector3 hw = cat._cat.transform.InverseTransformPoint(cat._headRig.position);
                        sb.Append(",\"headW\":[\"").Append(hw.x.ToString("0.00")).Append("\",\"").Append(hw.y.ToString("0.00")).Append("\",\"").Append(hw.z.ToString("0.00")).Append("\"]");
                    }
                }
            }
            sb.Append('}');
            return sb.ToString();
        }

        // �?热更�? 运行时热替换猫行为大脑（v9，仅仿真�?开发迭代用，不退出游戏）�?        // �?CatHot.dll（build-hot.ps1 编译产物）→ Assembly.Load �?实例�?ICatBrain �?换掉 cat.Brain�?        // 查找路径：① 插件目录（与�?DLL 同目录）�?dist 输出目录（免拷贝直接读）�?        // 注意：Mono 无法卸载程序集，每次热替换泄漏一个旧程序集（开发会话可忽略）；状态字段在
        // MechaPetCat 上，换脑后行为无缝衔接�?
public static string HotLoad()
        {
            try
            {
                var cat = Cat;
                if (cat == null) return "{\"ok\":false,\"err\":\"cat not found\"}";
                string asmDir = System.IO.Path.GetDirectoryName(typeof(PetTestHook).Assembly.Location) ?? "";
                string path = System.IO.Path.Combine(asmDir, "CatHot.dll");
                if (!System.IO.File.Exists(path)) path = @"G:\deepseekwork\DSPMiaoToolbox\dist\CatHot.dll";
                if (!System.IO.File.Exists(path)) return "{\"ok\":false,\"err\":\"CatHot.dll not found\"}";
                byte[] raw = System.IO.File.ReadAllBytes(path);
                var asm = System.Reflection.Assembly.Load(raw);
                System.Type brainType = null;
                foreach (var t in asm.GetTypes())
                {
                    if (typeof(ICatBrain).IsAssignableFrom(t) && t != typeof(ICatBrain)) { brainType = t; break; }
                }
                if (brainType == null) return "{\"ok\":false,\"err\":\"no ICatBrain in CatHot.dll\"}";
                var brain = System.Activator.CreateInstance(brainType, true) as ICatBrain;
                if (brain == null) return "{\"ok\":false,\"err\":\"brain instance null\"}";
                cat.Brain = brain;
                var verF = brainType.GetField("Ver");
                string ver = verF != null ? (verF.GetValue(null) ?? "?").ToString() : "?";
                return "{\"ok\":true,\"brain\":\"" + Esc(brainType.Name) + "\",\"ver\":\"" + Esc(ver)
                    + "\",\"path\":\"" + Esc(path) + "\",\"asm\":\"" + Esc(asm.FullName) + "\"}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.ToString()) + "\"}";
            }
        }

        // ==================== 仿真指标（Round 0，只记账不改行为�?====================
        // PetMetrics(ms)      �?武装逐帧采样 ms 毫秒（立刻生效，覆盖上一轮）
        // PetMetricsRead()    �?读走汇�?JSON 并停止采样（可重复读同一轮）
        // 量化四类问题：姿态跳�?snap) / 僵死(idleAlive) / 空转(moon) / 距离度量错误(distMis)
private static float _mEnd;
        private static int _mFrames;
        private static float _mSec;
        private static string _mPrevState;
        private static float _mSinceTrans;
        private static int _mTrans;
        private static readonly System.Collections.Generic.Dictionary<string, float> _mStateT =
            new System.Collections.Generic.Dictionary<string, float>();
        private static Quaternion _pLeg, _pBody, _pHead, _pTail;
        private static Vector3 _pBodyP;                 // v10: body 位置（呼吸起伏计入活性）
        private static float _pEyeS;                    // v10: 眼睛缩放（眨眼计入活性）
        private static bool _mHasPrev;
        private static float _mMaxLeg, _mMaxBody, _mMaxHead, _mMaxTail, _mSumLeg, _mMaxFrame;
        private static int _mAliveF, _mIdleF, _mIdleAliveF, _mIdleJointF;
        private static float _mBlocked, _mSnapAfterT;
        private static int _mMoon, _mDistMis, _mFarFalse;
        private static float _mDtMax; // v11 诊断：窗口内最大帧时（�?59.4°/�?类尖帧来源）
        private static readonly System.Collections.Generic.Dictionary<string, int[]> _mStF =
            new System.Collections.Generic.Dictionary<string, int[]>(); // v11 诊断：每状态[帧数, 活性帧数]（定 fly idleAlive=0.03 之谜）
        private static float _mSumAct, _mSumEnv;
        private static int _mSpdN;

        private static readonly string[] IdleStates =
            { "Sit", "Groom", "Stretch", "LookAround", "Alert" };

        private static void MetricsReset()
        {
            _mFrames = 0; _mSec = 0f; _mPrevState = null; _mSinceTrans = 0f; _mTrans = 0;
            _mStateT.Clear(); _mHasPrev = false;
            _mMaxLeg = _mMaxBody = _mMaxHead = _mMaxTail = _mSumLeg = _mMaxFrame = 0f;
            _mDtMax = 0f; _mStF.Clear();
            _mAliveF = _mIdleF = _mIdleAliveF = _mIdleJointF = 0;
            _pBodyP = Vector3.zero; _pEyeS = 0f;
            _mBlocked = _mSnapAfterT = 0f; _mMoon = _mDistMis = _mFarFalse = 0;
            _mSumAct = _mSumEnv = 0f; _mSpdN = 0;
        }

        private static void MetricsRecord(MechaPetCat c)
        {
            try
            {
                if (Time.time > _mEnd) { MechaPetCat.OnPostTick = null; return; }
                float dt = Mathf.Max(1e-5f, MechaPetCat.DbgDt);
                if (dt > _mDtMax) _mDtMax = dt;
                string st = c.StateName;
                Vector3 lp = c._legs != null && c._legs.Length > 0 && c._legs[0] != null
                    ? c._legs[0].localRotation.eulerAngles : Vector3.zero;
                Quaternion qLeg = c._legs != null && c._legs.Length > 0 && c._legs[0] != null
                    ? c._legs[0].localRotation : Quaternion.identity;
                Quaternion qBody = c._body != null ? c._body.localRotation : Quaternion.identity;
                Quaternion qHead = c._head != null ? c._head.localRotation : Quaternion.identity;
                Quaternion qTail = c._tailB != null ? c._tailB.localRotation : Quaternion.identity;
                Vector3 bodyP = c._body != null ? c._body.localPosition : Vector3.zero;
                float eyeS = c._eyeL != null ? c._eyeL.localScale.y : 0f;

                _mFrames++; _mSec += dt;
                float aLeg = 0f, aBody = 0f, aHead = 0f, aTail = 0f, aBodyP = 0f, aEye = 0f;
                if (_mHasPrev)
                {
                    aLeg = Quaternion.Angle(_pLeg, qLeg);
                    aBody = Quaternion.Angle(_pBody, qBody);
                    aHead = Quaternion.Angle(_pHead, qHead);
                    aTail = Quaternion.Angle(_pTail, qTail);
                    aBodyP = Vector3.Distance(_pBodyP, bodyP);
                    aEye = Mathf.Abs(_pEyeS - eyeS);
                    _mMaxLeg = Mathf.Max(_mMaxLeg, aLeg);
                    _mMaxBody = Mathf.Max(_mMaxBody, aBody);
                    _mMaxHead = Mathf.Max(_mMaxHead, aHead);
                    _mMaxTail = Mathf.Max(_mMaxTail, aTail);
                    _mSumLeg += aLeg;
                    float frame = Mathf.Max(aLeg, Mathf.Max(aBody, Mathf.Max(aHead, aTail)));
                    _mMaxFrame = Mathf.Max(_mMaxFrame, frame);
                    // v10 活性口径扩展：关节�?>0.02°，或呼吸(位置)>0.0004，或眨眼(眼缩�?>0.001 —�?                    // 旧版只看关节角，呼吸/眨眼这类微动作全被算成「僵死」（r1 实测 idleAlive=0.14 的假阴性）�?                    
                    bool moving = frame > 0.02f || aBodyP > 0.0004f || aEye > 0.001f;
                    
                    bool jointMoving = frame > 0.02f;
                    if (moving) _mAliveF++;
                    int[] sf;
                    if (!_mStF.TryGetValue(st, out sf)) { sf = new int[2]; _mStF[st] = sf; }
                    sf[0]++; if (moving) sf[1]++;
                    bool isIdle = System.Array.IndexOf(IdleStates, st) >= 0;
                    if (isIdle)
                    {
                        _mIdleF++;
                        if (moving) _mIdleAliveF++;
                        if (jointMoving) _mIdleJointF++; // 严格口径：只有关节在动（区分「呼吸活着」与「关节在表演」）
                    }
                }
                _pLeg = qLeg; _pBody = qBody; _pHead = qHead; _pTail = qTail;
                _pBodyP = bodyP; _pEyeS = eyeS; _mHasPrev = true;

                // 状态推移（原注释）
                if (_mPrevState == null) { _mPrevState = st; _mSinceTrans = 0f; }
                else if (st != _mPrevState)
                {
                    _mTrans++;
                    _mSnapAfterT = Mathf.Max(_mSnapAfterT, Mathf.Max(aLeg, Mathf.Max(aBody, Mathf.Max(aHead, aTail))));
                    float holding = _mSinceTrans;
                    if (_mStateT.ContainsKey(_mPrevState)) _mStateT[_mPrevState] += holding;
                    else _mStateT[_mPrevState] = holding;
                    _mPrevState = st; _mSinceTrans = 0f;
                }
                _mSinceTrans += dt;

                // 速度与距离（Pounce/Fly �?DbgCurMoved 可能陈旧，跳过空转统计）
                
                    bool flyFrame = st == "Pounce" || st == "Fly";
                float act = MechaPetCat.DbgCurMoved / dt;
                Vector3 cur = c._curPos, mec = c.EnvMpos;
                float chord = Vector3.Distance(cur, mec);
                float xz = Vector3.Distance(new Vector3(cur.x, 0f, cur.z), new Vector3(mec.x, 0f, mec.z));
                float tele = c.CfgTeleport;
                if (Mathf.Abs(chord - xz) > 5f) _mDistMis++;
                if ((chord > tele) != (xz > tele)) _mFarFalse++;
                _mSumAct += act; _mSumEnv += c.EnvSpeed; _mSpdN++;
                if (!flyFrame)
                {
                    if (st == "Follow" && c.EnvSpeed > 1f && act < 0.1f) _mBlocked += dt;
                    if (st == "Follow" && c.EnvSpeed > 1f && act < 0.08f && aLeg > 3f) _mMoon++;
                }
            }
            catch (Exception) { /* 指标自身绝不拖垮游戏 */ }
        }

        public static string PetMetrics(int ms)
        {
            MetricsReset();
            _mEnd = Time.time + Mathf.Clamp(ms, 500, 120000) / 1000f;
            MechaPetCat.OnPostTick = MetricsRecord;
            return "{\"ok\":true,\"ms\":" + Mathf.Clamp(ms, 500, 120000) + "}";
        }

        public static string PetMetricsRead()
        {
            MechaPetCat.OnPostTick = null;
            var sb = new StringBuilder(1024);
            sb.Append("{\"ok\":true,\"frames\":").Append(_mFrames);
            sb.Append(",\"secs\":").Append(_mSec.ToString("0.00"));
            sb.Append(",\"fps\":").Append((_mSec > 0f ? _mFrames / _mSec : 0f).ToString("0.0"));
            sb.Append(",\"transitions\":").Append(_mTrans);
            sb.Append(",\"snapMax\":{\"leg\":").Append(_mMaxLeg.ToString("0.0"));
            sb.Append(",\"body\":").Append(_mMaxBody.ToString("0.0"));
            sb.Append(",\"head\":").Append(_mMaxHead.ToString("0.0"));
            sb.Append(",\"tail\":").Append(_mMaxTail.ToString("0.0")).Append('}');
            sb.Append(",\"snapMeanLeg\":").Append((_mFrames > 1 ? _mSumLeg / (_mFrames - 1) : 0f).ToString("0.000"));
            sb.Append(",\"frameMaxDeg\":").Append(_mMaxFrame.ToString("0.0"));
            sb.Append(",\"aliveFrac\":").Append((_mFrames > 1 ? (float)_mAliveF / (_mFrames - 1) : 0f).ToString("0.00"));
            sb.Append(",\"idleAliveFrac\":").Append((_mIdleF > 0 ? (float)_mIdleAliveF / _mIdleF : 0f).ToString("0.00"));
            sb.Append(",\"idleJointFrac\":").Append((_mIdleF > 0 ? (float)_mIdleJointF / _mIdleF : 0f).ToString("0.00"));
            sb.Append(",\"blockedSec\":").Append(_mBlocked.ToString("0.00"));
            sb.Append(",\"moonFrames\":").Append(_mMoon);
            sb.Append(",\"distMisFrames\":").Append(_mDistMis);
            sb.Append(",\"farFalseFrames\":").Append(_mFarFalse);
            sb.Append(",\"snapAfterTrans\":").Append(_mSnapAfterT.ToString("0.0"));
            sb.Append(",\"avgActSpd\":").Append((_mSpdN > 0 ? _mSumAct / _mSpdN : 0f).ToString("0.00"));
            sb.Append(",\"avgEnvSpd\":").Append((_mSpdN > 0 ? _mSumEnv / _mSpdN : 0f).ToString("0.00"));
            sb.Append(",\"dtMax\":").Append(_mDtMax.ToString("0.000"));
            sb.Append(",\"stAlive\":{");
            bool f1 = true;
            foreach (var kv in _mStF)
            {
                if (!f1) sb.Append(',');
                f1 = false;
                sb.Append('"').Append(Esc(kv.Key)).Append("\":[").Append(kv.Value[0]).Append(',').Append(kv.Value[1]).Append(']');
            }
            sb.Append('}');
            // v10 修复：先把「当前态未结算时长」折进字典再序列化——旧版直接追加，状态二�?            // 回访时同一�?key 输出两次（r1 实测 CrouchWiggle 出现 3.37+0.35 两段）�?            if (_mPrevState != null)
{
                if (_mStateT.ContainsKey(_mPrevState)) _mStateT[_mPrevState] += _mSinceTrans;
                else _mStateT[_mPrevState] = _mSinceTrans;
            }
            sb.Append(",\"stateTime\":{");
            bool first = true;
            foreach (var kv in _mStateT)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(Esc(kv.Key)).Append("\":").Append(kv.Value.ToString("0.00"));
            }
            sb.Append("}}");
            return sb.ToString();
        }

        public static string WalkDemo(int secs)
        {
            // 测试钩子：模拟机甲沿朝向行走（默�?8 m/s），复现「机甲移动猫跟不跟」场�?            if (GameMain.mainPlayer == null) return "{\"ok\":false,\"err\":\"player missing\"}";
            MechaPetCat.WalkDir = 0;
            MechaPetCat.WalkDemoSpeed = 8f;
            MechaPetCat.WalkDemoUntil = Time.time + Mathf.Max(3, secs);
            return "{\"ok\":true,\"msg\":\"walk demo " + Mathf.Max(3, secs) + "s @8m/s fwd\"}";
        }

        public static string WalkDemoDir(int arg)
        {
            // 测试钩子：六向移动测试。arg = 方向*100 + 秒数�?�?1�?2�?3�?4�?5降）
            if (GameMain.mainPlayer == null) return "{\"ok\":false,\"err\":\"player missing\"}";
            int dir = Mathf.Clamp(arg / 100, 0, 5);
            int secs = Mathf.Max(3, arg % 100);
            MechaPetCat.WalkDir = dir;
            MechaPetCat.WalkDemoSpeed = dir == 4 || dir == 5 ? 6f : 8f;
            if (dir == 4 || dir == 5)
            {
                MechaPetCat.WalkDemoBaseR = GameMain.mainPlayer.position.magnitude;
                MechaPetCat.WalkDemoT0 = Time.time;
            }
            MechaPetCat.WalkDemoUntil = Time.time + secs;
            return "{\"ok\":true,\"msg\":\"walk dir " + dir + " " + secs + "s\"}";
        }

        public static string PetPose(int stateIdx)
        {
            var cat = Cat;
            if (cat == null) return "{\"ok\":false,\"err\":\"cat not found\"}";
            System.Reflection.MethodInfo m = null;
            foreach (var mi in typeof(MechaPetCat).GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
            {
                if (mi.Name != "Enter") continue;
                var ps = mi.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType.Name == "PetState") { m = mi; break; }
            }
            if (m == null) return "{\"ok\":false,\"err\":\"Enter(PetState) missing\"}";
            if (stateIdx < 0 || stateIdx > 10) return "{\"ok\":false,\"err\":\"bad index\"}"; // 0 Follow 1 Fly 2 Circle ... 9 Alert 10 LookAround
            var enumVal = System.Enum.ToObject(m.GetParameters()[0].ParameterType, stateIdx);
            m.Invoke(cat, new object[] { enumVal });
            cat._stateDur = 30f; // v11 摆拍保持：旧�?stateDur 2~5s，拍到第二张时猫已退出姿势（r3 shot-955 站立法实锤）
            return "{\"ok\":true,\"state\":\"" + Esc(cat.StateName) + "\"}";
        }

        public static string FlyDemo()
        {
            // 测试钩子：把机甲抬到 6m 低空持续 5 秒（之后自然落地），验证猫的展翅飞行跟随
            if (GameMain.mainPlayer == null) return "{\"ok\":false,\"err\":\"player missing\"}";
            MechaPetCat.FlyDemoBase = GameMain.mainPlayer.position;
            MechaPetCat.FlyDemoUntil = Time.time + 12f;
            return "{\"ok\":true,\"msg\":\"fly demo 12s\"}";
        }

        public static string PetShot(int arg)
        {
            try
            {
                var cat = Cat;
                if (cat == null) return "{\"ok\":false,\"err\":\"cat missing\"}";
                var catField = typeof(MechaPetCat).GetField("_cat", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var catGo = catField != null ? catField.GetValue(cat) as GameObject : null;
                if (catGo == null) return "{\"ok\":false,\"err\":\"cat model missing\"}";
                Vector3 anchor = catGo.transform.position;
                var headT = catGo.transform.Find("body/headRig/head") ?? catGo.transform.Find("body/head"); // v7 头挂点
                var eyeLT = headT != null ? headT.Find("eyeL") : null;
                var eyeRT = headT != null ? headT.Find("eyeR") : null;
                Vector3 facePos = eyeLT != null && eyeRT != null
                    ? (eyeLT.position + eyeRT.position) * 0.5f
                    : (headT != null ? headT.position : anchor + catGo.transform.forward * 0.4f + anchor.normalized * 0.6f);
                // 按包围盒自适应取景距离
                var rends0 = catGo.GetComponentsInChildren<Renderer>(true);
                Bounds bnd = new Bounds(anchor, Vector3.zero);
                for (int i = 0; i < rends0.Length; i++) bnd.Encapsulate(rends0[i].bounds);
                float dist = Mathf.Max(2.4f, bnd.size.magnitude * 1.5f);
                Vector3 up = anchor.normalized; // 地表径向 = 猫的站立 up
                // arg = 编号*10 + 视角�? 右侧 / 1 正面 / 2 背面 / 3 左侧 / 4 俯视 / 5 四分之三斜角）；<10 旧调�?= 右侧
                int view = arg >= 10 ? arg % 10 : 0;
                if (view > 8) view = 8;
                Vector3 camAnchor = anchor;
                Vector3 camUp = up;
                if (view == 7)
                {   // 玩家视角：从机甲位置看向猫
                    camAnchor = GameMain.mainPlayer.position;
                    camUp = camAnchor.normalized;
                }
                Vector3 side = catGo.transform.right;   // 猫体坐标系右
                Vector3 fwd = catGo.transform.forward;  // 猫体坐标前（脸朝向）
                Vector3 dirEye; float pitchUp = bnd.size.y * 0.45f;
                // 经验正面：从根指向眼睛中点的切向（眼睛定义脸的朝向，�?transform.forward 可靠�?                
                    Vector3 faceDirEmp = facePos - catGo.transform.position;
                faceDirEmp -= up * Vector3.Dot(faceDirEmp, up);
                if (faceDirEmp.sqrMagnitude < 1e-4f) faceDirEmp = catGo.transform.forward;
                faceDirEmp.Normalize();
                switch (view)
                {
                    case 1: dirEye = faceDirEmp; break;                                     // 正面
                    case 2: dirEye = -faceDirEmp; break;                                    // 背面
                    case 3: dirEye = Vector3.Cross(up, faceDirEmp).normalized; break;       // 左侧
                    case 4: dirEye = up + catGo.transform.right * 0.35f; pitchUp = bnd.size.y * 0.1f; break; // 俯视
                    case 5: dirEye = (Vector3.Cross(up, faceDirEmp).normalized + faceDirEmp).normalized + up * 0.3f; break; // 四分之三
                    case 6: dirEye = faceDirEmp; pitchUp = 0f; dist = 3.0f; break;          // 脸部特写（对准眼睛中点）
                    case 7: dirEye = (camAnchor - anchor).normalized; pitchUp = 0f; dist = Mathf.Max(2.5f, (camAnchor - anchor).magnitude * 0.85f); break; // 机甲看向猫
                    default: dirEye = side; break;
                }
                dirEye.Normalize();
                // 避开机甲遮挡：目标方向若指向机甲，绕到另一�?                
                    Vector3 toMecha = GameMain.mainPlayer.position - anchor;
                if (Vector3.Dot(dirEye, toMecha) > 0f && toMecha.magnitude < dist * 2.5f)
                {
                    dirEye = (dirEye - up * Vector3.Dot(dirEye, up)).normalized;
                    dirEye = Quaternion.AngleAxis(150f, up) * dirEye;
                }
                Vector3 eye = anchor + dirEye * dist + up * pitchUp;
                if (view == 6) eye = facePos + dirEye * dist;
                if (view == 7) eye = camAnchor + camUp * 2f;
                string dir = @"G:\deepseekwork\FangZhenqi\reports\pet";
                if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, "shot-" + arg + "-v" + (arg % 10) + ".png");
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);

                // 独立肖像相机：只�?Default 层（猫的方块都在 Default），自带平行光，不受 DSP 主相机管线影�?                
                    var camGo = new GameObject("PetPortraitCam");
                UnityEngine.Object.DontDestroyOnLoad(camGo); // 猫在 DDOL 场景，相机必须同场景才渲染得�?                camGo.transform.position = eye;
                camGo.transform.LookAt(view == 6 ? facePos : anchor + up * 0.55f, up);
                var cam = camGo.AddComponent<Camera>();
                cam.cullingMask = 1 << 0;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.09f, 0.1f, 0.13f);
                cam.fieldOfView = 38f;
                cam.nearClipPlane = 0.05f;
                // 主光从相机方向打（保证面向镜头的一侧受光，不出现整面死黑）
                
                    var lightGo = new GameObject("PetPortraitLight");
                UnityEngine.Object.DontDestroyOnLoad(lightGo);
                lightGo.transform.position = anchor + dirEye * 6f + up * 5f;
                lightGo.transform.LookAt(anchor, up);
                var lit = lightGo.AddComponent<Light>();
                lit.type = LightType.Directional;
                lit.intensity = 1.05f;
                lit.cullingMask = 1 << 0;
                // 补光从相机反方向打弱光，暗部保留细节
                var fillGo = new GameObject("PetPortraitFill");
                UnityEngine.Object.DontDestroyOnLoad(fillGo);
                fillGo.transform.position = anchor - dirEye * 6f + up * 3f;
                fillGo.transform.LookAt(anchor, up);
                var fill = fillGo.AddComponent<Light>();
                fill.type = LightType.Directional;
                fill.intensity = 0.45f;
                fill.cullingMask = 1 << 0;
                // view 8：环绕模式——用世界轴投影出切向基，绕猫头 4 个 90° 增量，肉眼找零件
                if (view == 8)
{
                    Vector3 b1 = Vector3.right; b1 -= up * Vector3.Dot(b1, up);
                    if (b1.sqrMagnitude < 1e-3f) b1 = Vector3.forward;
                    b1.Normalize();
                    Vector3 b2 = Vector3.Cross(up, b1).normalized;
                    var saved = new System.Collections.Generic.List<string>();
                    var dots = new System.Collections.Generic.List<string>();
                    var oldActive2 = RenderTexture.active;
                    // 调试配色已移除：零件辨认完成（眼睛绿/口鼻浅色/耳深色即真实外观）
                    for (int k = 0; k < 4; k++)
                    {
                        Vector3 dir8 = k == 0 ? b1 : k == 1 ? b2 : k == 2 ? -b1 : -b2;
                        Vector3 toMecha8 = GameMain.mainPlayer.position - facePos;
                        if (Vector3.Dot(dir8, toMecha8) > 0f && toMecha8.magnitude < 8f)
                            dir8 = Quaternion.AngleAxis(150f, up) * dir8; // 避开机甲
                        camGo.transform.position = facePos + dir8 * 4f + up * 1.5f;
                        camGo.transform.LookAt(facePos, up);
                        lightGo.transform.position = facePos + dir8 * 6f + up * 5f;
                        lightGo.transform.LookAt(facePos, up);
                        fillGo.transform.position = facePos - dir8 * 6f + up * 3f;
                        fillGo.transform.LookAt(facePos, up);
                        string p8 = System.IO.Path.Combine(dir, "shot-" + arg + "-o" + k + ".png");
                        if (System.IO.File.Exists(p8)) System.IO.File.Delete(p8);
                        var rt8 = new RenderTexture(1280, 720, 24);
                        cam.targetTexture = rt8;
                        cam.Render();
                        RenderTexture.active = rt8;
                        var t8 = new Texture2D(1280, 720, TextureFormat.RGBA32, false);
                        t8.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                        t8.Apply();
                        RenderTexture.active = oldActive2;
                        System.IO.File.WriteAllBytes(p8, t8.EncodeToPNG());
                        UnityEngine.Object.Destroy(t8);
                        UnityEngine.Object.Destroy(rt8);
                        saved.Add(p8);
                        dots.Add(Vector3.Dot(headT != null ? headT.forward : Vector3.zero, k == 0 ? b1 : k == 1 ? b2 : k == 2 ? -b1 : -b2).ToString("0.0"));
                    }
                    UnityEngine.Object.Destroy(camGo);
                    UnityEngine.Object.Destroy(lightGo);
                    UnityEngine.Object.Destroy(fillGo);
                    return "{\"ok\":true,\"orbit\":[" + string.Join(",", saved.ConvertAll(Esc).ToArray())
                        + "],\"dots\":[" + string.Join(",", dots.ToArray()) + "]}"; // v10 修复：旧版多一�?} �?JSON 解析失败
                }
                // 旋转后计算：头朝向与相机方向点积�?0.5 = 镜头看到的是脸）
                
                    Vector3 camDirFromHead = (eye - (headT != null ? headT.position : facePos)).normalized;
                float faceDot = headT != null ? Vector3.Dot(headT.forward, camDirFromHead) : 99f;
                Vector3 headFwdLive = headT != null ? headT.forward : Vector3.zero;

                var rt = new RenderTexture(1280, 720, 24);
                cam.targetTexture = rt;
                cam.Render();
                var oldActive = RenderTexture.active;
                RenderTexture.active = rt;
                var tex = new Texture2D(1280, 720, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                tex.Apply();
                RenderTexture.active = oldActive;
                System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
                UnityEngine.Object.Destroy(tex);
                UnityEngine.Object.Destroy(rt);
                UnityEngine.Object.Destroy(camGo);
                UnityEngine.Object.Destroy(lightGo);
                UnityEngine.Object.Destroy(fillGo); // v10 修复：旧版漏销毁补光灯，每拍一张泄漏一�?DirectionalLight
                // 诊断：猫的渲染器数量 / 包围�?/ 位置（含未激活子物体 + _cat 字段状态）
                            return "{\"ok\":true,\"view\":" + view + ",\"path\":\"" + Esc(path) + "\",\"diag\":{\"active\":" + (cat.enabled ? "true" : "false")
                    + ",\"catGoActive\":" + (catGo.activeSelf ? "true" : "false")
                    + ",\"unlitSh\":" + (UnityEngine.Shader.Find("Unlit/Color") != null ? "true" : "false")
                    + ",\"head\":" + (headT != null ? "[" + headT.position.x.ToString("0.0") + "," + headT.position.y.ToString("0.0") + "," + headT.position.z.ToString("0.0") + "]" : "null")
                    + ",\"eyeL\":" + (eyeLT != null ? "[" + eyeLT.position.x.ToString("0.0") + "," + eyeLT.position.y.ToString("0.0") + "," + eyeLT.position.z.ToString("0.0") + "]" : "null")
                    + ",\"faceDot\":" + faceDot.ToString("0.00")
                    + ",\"headFwdLive\":[" + headFwdLive.x.ToString("0.0") + "," + headFwdLive.y.ToString("0.0") + "," + headFwdLive.z.ToString("0.0") + "]"
                    + ",\"fwd\":[" + catGo.transform.forward.x.ToString("0.0") + "," + catGo.transform.forward.y.ToString("0.0") + "," + catGo.transform.forward.z.ToString("0.0") + "]"
                    + ",\"pos\":[" + cat.transform.position.x.ToString("0.0") + "," + cat.transform.position.y.ToString("0.0") + "," + cat.transform.position.z.ToString("0.0") + "]"
                    + ",\"rends\":" + rends0.Length
                    + ",\"center\":[" + bnd.center.x.ToString("0.0") + "," + bnd.center.y.ToString("0.0") + "," + bnd.center.z.ToString("0.0") + "]"
                    + ",\"root\":[" + catGo.transform.position.x.ToString("0.0") + "," + catGo.transform.position.y.ToString("0.0") + "," + catGo.transform.position.z.ToString("0.0") + "]"
                    + ",\"tgt\":[" + MechaPetCat.DbgFollow.x.ToString("0.0") + "," + MechaPetCat.DbgFollow.y.ToString("0.0") + "," + MechaPetCat.DbgFollow.z.ToString("0.0") + "]"
                    + ",\"cur\":[" + MechaPetCat.DbgCur.x.ToString("0.0") + "," + MechaPetCat.DbgCur.y.ToString("0.0") + "," + MechaPetCat.DbgCur.z.ToString("0.0") + "]"
                    + ",\"size\":[" + bnd.size.x.ToString("0.0") + "," + bnd.size.y.ToString("0.0") + "," + bnd.size.z.ToString("0.0") + "]"
                    + ",\"groundR\":" + (GameMain.localPlanet != null && GameMain.localPlanet.data != null ? GameMain.localPlanet.data.QueryModifiedHeight(bnd.center.normalized).ToString("0.00") : "0")
                    + ",\"catR\":" + bnd.center.magnitude.ToString("0.00") + "}}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        // ================= v12~v14 宠物框架面板测试钩子 =================

        /// <summary>宠物页签控件布局 dump（4.8.0 页签化验收用）：列出 tabPetc 每个直接子控件的
        /// y/h/颜色/raycast，供无头仿真断言“深色列表视口不叠在开关按钮上方”。</summary>
public static string PetUiDump()
        {
            try
            {
                var sb = new StringBuilder(512);
                sb.Append("{\"ok\":true,\"open\":").Append(PetUi.IsOpen ? "true" : "false").Append(",\"items\":[");
                var tab = typeof(BlueprintOffsetPlugin).GetField("_ugTabPet",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                var rt = tab != null ? tab.GetValue(null) as RectTransform : null;
                if (rt != null)
                {
                    bool first = true;
                    for (int i = 0; i < rt.childCount; i++)
                    {
                        var ch = rt.GetChild(i) as RectTransform;
                        if (ch == null) continue;
                        var img = ch.GetComponent<UnityEngine.UI.Image>();
                        if (!first) sb.Append(',');
                        first = false;
                        sb.Append("{\"i\":").Append(i)
                          .Append(",\"name\":\"").Append(Esc(ch.name)).Append('"')
                          .Append(",\"bottom\":").Append((-ch.anchoredPosition.y + ch.rect.height).ToString("0.0"))
                          .Append(",\"top\":").Append((-ch.anchoredPosition.y).ToString("0.0"))
                          .Append(",\"h\":").Append(ch.rect.height.ToString("0.0"));
                        if (img != null)
                        {
                            sb.Append(",\"c\":\"").Append(img.color.r.ToString("0.00")).Append(',')
                              .Append(img.color.g.ToString("0.00")).Append(',')
                              .Append(img.color.b.ToString("0.00")).Append(',')
                              .Append(img.color.a.ToString("0.00")).Append('"')
                              .Append(",\"ray\":").Append(img.raycastTarget ? "true" : "false");
                        }
                        sb.Append('}');
                    }
                }
                sb.Append("]}");
                return sb.ToString();
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

public static string PetUiInfo()
        {
            try
            {
                var sb = new StringBuilder(480);
                sb.Append('{');
                sb.Append("\"ok\":true");
                sb.Append(",\"enabled\":").Append(PetCatalog.SystemEnabled ? "true" : "false");
                sb.Append(",\"open\":").Append(PetUi.IsOpen ? "true" : "false");
                sb.Append(",\"current\":\"").Append(Esc(PetCatalog.CurrentId)).Append('"');
                sb.Append(",\"currentName\":\"").Append(Esc(PetCatalog.DisplayName(PetCatalog.CurrentId))).Append('"');
                sb.Append(",\"activeId\":\"").Append(Esc(PetCatalog.ActiveId)).Append('"');
                sb.Append(",\"petExists\":").Append(PetCatalog.ActiveObject != null ? "true" : "false");
                bool exists = false, active = false;
                var cat = Cat;
                if (cat != null)
                {
                    var f = typeof(MechaPetCat).GetField("_cat", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    var go = f != null ? f.GetValue(cat) as GameObject : null;
                    exists = go != null;
                    active = go != null && go.activeSelf;
                }
                sb.Append(",\"catExists\":").Append(exists ? "true" : "false");
                sb.Append(",\"catActive\":").Append(active ? "true" : "false");
                var cube = Cube;
                bool sailingNow = false;
                try { sailingNow = GameMain.mainPlayer != null && GameMain.mainPlayer.sailing; } catch (Exception) { }
                sb.Append(",\"hiddenSailing\":").Append(PetCatalog.HiddenBySailing ? "true" : "false");
                sb.Append(",\"rootActive\":").Append(PetCatalog.ActiveObject != null && PetCatalog.ActiveObject.activeSelf ? "true" : "false");
                sb.Append(",\"sailing\":").Append(sailingNow ? "true" : "false");
                sb.Append(",\"moveState\":").Append(GameMain.mainPlayer != null ? (int)GameMain.mainPlayer.movementState : -1);
                sb.Append(",\"cubeExists\":").Append(cube != null && cube.VisualExists ? "true" : "false");
                sb.Append(",\"cubeActive\":").Append(cube != null && cube.VisualActive ? "true" : "false");
                sb.Append(",\"cubeModel\":\"").Append(cube == null ? "" : (cube.UsingPrefab ? "prefab" : "fallback")).Append('"');
                sb.Append(",\"cubeState\":\"").Append(cube != null ? Esc(cube.StateName) : "").Append('"');
                sb.Append(",\"cubeErr\":\"").Append(Esc(cube != null ? StrangeCubePet.LastError : "")).Append('"');
                sb.Append(",\"assist\":").Append(StrangeCubeAssist.Snapshot());
                sb.Append(",\"hotkey\":\"").Append(Esc(PetHotkey.Display)).Append('"');
                sb.Append(",\"mp\":\"").Append(Esc(MultiplayerGate.Status())).Append('"');
                sb.Append(",\"mpFeats\":").Append(MultiplayerGate.FeaturesEnabled ? "true" : "false");
                sb.Append(",\"uiErr\":\"").Append(Esc(PetUi.LastError)).Append('"');
                sb.Append(",\"catErr\":\"").Append(Esc(PetCatalog.LastError)).Append('"');
                sb.Append(",\"entries\":[");
                var es = PetCatalog.Entries;
                for (int i = 0; i < es.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append("{\"id\":\"").Append(Esc(es[i].Id)).Append("\",\"name\":\"").Append(Esc(es[i].Name)).Append("\"}");
                }
                sb.Append("]}");
                return sb.ToString();
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>开关面板（与热键同一条路径）�?/summary>
public static string PetUiToggle()
        {
            try
            {
                PetUi.ToggleOpen();
                return "{\"ok\":true,\"open\":" + (PetUi.IsOpen ? "true" : "false") + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>切换宠物：idx = PetCatalog.Entries 下标�?=方块大橘�?=奇异方块）�?/summary>
public static string PetUiSelect(int idx)
        {
            try
            {
                var es = PetCatalog.Entries;
                if (idx < 0 || idx >= es.Count) return "{\"ok\":false,\"err\":\"bad idx\"}";
                PetCatalog.Select(es[idx].Id);
                return "{\"ok\":true,\"current\":\"" + Esc(PetCatalog.CurrentId) + "\",\"activeId\":\"" + Esc(PetCatalog.ActiveId) + "\"}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>总开关（与面板按钮同一条路径）�?=启用宠物系统 0=关闭�?/summary>
public static string PetUiSystem(int arg)
        {
            try
            {
                PetCatalog.SetSystemEnabled(arg != 0);
                return "{\"ok\":true,\"enabled\":" + (PetCatalog.SystemEnabled ? "true" : "false") +
                       ",\"catErr\":\"" + Esc(PetCatalog.LastError) + "\"}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>奇异方块（StrangeCubePet）行�?模型诊断 JSON：alive/state/stateT/pos/dist/model/err/rends/sizeY/shader/vfShader�?/summary>
public static string PetCubeInfo()
        {
            try
            {
                var all = UnityEngine.Object.FindObjectsOfType<StrangeCubePet>(true);
                if (all.Length > 1)
                {
                    var sb0 = new StringBuilder(400);
                    sb0.Append("{\"ok\":true,\"multi\":true,\"n\":").Append(all.Length).Append(",\"insts\":[");
                    for (int i = 0; i < all.Length; i++)
                    {
                        var c = all[i];
                        if (i > 0) sb0.Append(',');
                        Vector3 pp = c.transform.position;
                        sb0.Append("{\"go\":\"").Append(Esc(c.gameObject.name)).Append("\",\"active\":").Append(c.gameObject.activeInHierarchy ? "true" : "false")
                           .Append(",\"enabled\":").Append(c.enabled ? "true" : "false")
                           .Append(",\"state\":\"").Append(Esc(c.StateName)).Append('"')
                           .Append(",\"tick\":").Append(c.TickT.ToString("0.00"))
                           .Append(",\"pv\":").Append(c.PosValid ? "true" : "false")
                           .Append(",\"pos\":[").Append(pp.x.ToString("0.00")).Append(',').Append(pp.y.ToString("0.00")).Append(',').Append(pp.z.ToString("0.00")).Append("]}");
                    }
                    sb0.Append("]}");
                    return sb0.ToString();
                }
                var cube = Cube;
                if (cube == null) return "{\"ok\":true,\"alive\":false}";
                Vector3 p = cube.transform.position;
                Vector3 mp = GameMain.mainPlayer != null ? GameMain.mainPlayer.position : Vector3.zero;
                var vis = cube._visual;
                int rends = 0;
                float sizeY = 0f, sizeX = 0f;
                string shaderName = "";
                bool vfShader = false;
                if (vis != null)
                {
                    var rs = vis.GetComponentsInChildren<Renderer>(true);
                    rends = rs.Length;
                    if (rs.Length > 0)
                    {
                        Bounds b = rs[0].bounds;
                        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
                        sizeY = b.size.y; sizeX = b.size.x;
                        var mrs = vis.GetComponentsInChildren<MeshRenderer>(true);
                        for (int i = 0; i < mrs.Length; i++)
                        {
                            var mat = mrs[i] != null ? mrs[i].sharedMaterial : null;
                            if (mat == null || mat.shader == null) continue;
                            if (i == 0) shaderName = mat.shader.name;
                            if (mat.shader.name.IndexOf("Strange Cube", StringComparison.OrdinalIgnoreCase) >= 0) { vfShader = true; shaderName = mat.shader.name; break; }
                        }
                    }
                }
                var sb = new StringBuilder(320);
                sb.Append("{\"ok\":true,\"alive\":true");
                sb.Append(",\"state\":\"").Append(Esc(cube.StateName)).Append('"');
                sb.Append(",\"stateT\":").Append(cube._stateT.ToString("0.00"));
                sb.Append(",\"pos\":[").Append(p.x.ToString("0.00")).Append(',').Append(p.y.ToString("0.00")).Append(',').Append(p.z.ToString("0.00")).Append(']');
                sb.Append(",\"dist\":").Append(Vector3.Distance(p, mp).ToString("0.00"));
                sb.Append(",\"model\":\"").Append(cube.UsingPrefab ? "prefab" : "fallback").Append('"');
                sb.Append(",\"err\":\"").Append(Esc(StrangeCubePet.LastError)).Append('"');
                sb.Append(",\"rends\":").Append(rends);
                sb.Append(",\"sizeX\":").Append(sizeX.ToString("0.00"));
                sb.Append(",\"sizeY\":").Append(sizeY.ToString("0.00"));
                sb.Append(",\"shader\":\"").Append(Esc(shaderName)).Append('"');
                sb.Append(",\"vfShader\":").Append(vfShader ? "true" : "false");
                sb.Append(",\"bubble\":").Append(cube.BubbleActive ? "true" : "false");
                sb.Append(",\"bubbleScale\":").Append(cube.BubbleScale.ToString("0.00"));
                sb.Append(",\"pattern\":\"").Append(Esc(cube.OrbitPatternName)).Append('"');
                sb.Append(",\"spin\":").Append(cube.SpinNow.ToString("0.0"));
                sb.Append(",\"orbSpd\":").Append(cube.OrbSpeedNow.ToString("0.00"));
                sb.Append(",\"followA\":").Append(cube.FollowAngleDeg.ToString("0.0"));
                sb.Append(",\"followAT\":").Append(cube.FollowTargetDeg.ToString("0.0"));
                sb.Append(",\"followR\":").Append(cube.FollowRadius.ToString("0.00"));
                sb.Append(",\"pv\":").Append(cube.PosValid ? "true" : "false");
                sb.Append(",\"tick\":").Append(cube.TickT.ToString("0.00"));
                sb.Append(",\"vis\":").Append(cube._visual != null && cube._visual.activeSelf ? "true" : "false");
                sb.Append(",\"mpos\":[").Append(mp.x.ToString("0.00")).Append(',').Append(mp.y.ToString("0.00")).Append(',').Append(mp.z.ToString("0.00")).Append(']');
                var df = cube._dbgFollow;
                sb.Append(",\"dbgF\":[").Append(df.x.ToString("0.00")).Append(',').Append(df.y.ToString("0.00")).Append(',').Append(df.z.ToString("0.00")).Append(']');
                sb.Append(",\"dbgMv\":").Append(cube._dbgMove.ToString("0.000"));
                sb.Append(",\"dbgSp\":").Append(cube._dbgSpeed.ToString("0.0"));
                sb.Append(",\"dbgD\":").Append(cube._dbgDistM.ToString("0.00"));
                // 高建筑验证：方块径向高度 vs 建造目标虚影径向高度（方块不得高于虚影底部太多，更不能顶到建筑�?
sb.Append(",\"cubeAlt\":").Append(p.magnitude.ToString("0.00"));
                sb.Append(",\"assist\":").Append(StrangeCubeAssist.AssistBuilding ? "true" : "false");
                sb.Append(",\"tint\":\"").Append(Esc(StrangeCubePet.TintState)).Append('"');
                sb.Append(",\"combat\":").Append(StrangeCubeCombat.Firing ? "true" : "false");
                sb.Append(",\"cerr\":\"").Append(Esc(StrangeCubeCombat.LastError)).Append('"');
                sb.Append(",\"aerr\":\"").Append(Esc(StrangeCubeAssist.LastError)).Append('"');
                sb.Append(",\"bdbg\":\"").Append(Esc(StrangeCubeAssist.BuildDbg ?? "")).Append('"');
                sb.Append(",\"btId\":").Append(StrangeCubeAssist.BuildTargetId);
                Vector3 bt = cube.BuildTargetWorld;
                sb.Append(",\"btPos\":[").Append(bt.x.ToString("0.00")).Append(',').Append(bt.y.ToString("0.00")).Append(',').Append(bt.z.ToString("0.00")).Append(']');
                sb.Append(",\"btAlt\":").Append(bt.magnitude.ToString("0.00"));
                sb.Append('}');
                return sb.ToString();
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>奇异方块肖像截图（独立相机，只渲 Default 层）：arg = 0 侧视 / 1 四分之三 / 2 俯视。存 reports\pet\cube-&lt;arg&gt;.png�?/summary>
        /// <summary>奇异方块战斗还击诊断 JSON：on/firing/target/targetAstro/shots/interval/damage/duration/range/err/dbg。</summary>
        public static string PetCubeCombatInfo()
        {
            return StrangeCubeCombat.Info();
        }

        /// <summary>仿真注入：enemyId&gt;0 = 伪装机甲刚被该本地行星敌攻击（触发还击循环与红色变色）；0 = 清空目标。</summary>
        public static string PetCubeCombatSim(int enemyId)
        {
            return StrangeCubeCombat.SimAttack(enemyId);
        }

        /// <summary>仿真注入：临时覆盖攻击射程（米，不写 cfg 文件；0 = 恢复 cfg 值）。</summary>
        public static string PetCubeCombatRange(int meters)
        {
            return StrangeCubeCombat.SimRange(meters);
        }

        /// <summary>仿真注入：伪装机甲被 n 个最近的本地行星地面敌攻击（多目标并行还击验证）；0=清空。</summary>
        public static string PetCubeCombatTargets(int n)
        {
            return StrangeCubeCombat.SimTargets(n);
        }

        /// <summary>全链路：调用真实 SkillSystem.AddMechaHatred（Harmony 补丁会命中）——模拟机甲被敌击中。
        /// enemyId<=0 时自动选最近地面敌。</summary>
        public static string PetCubeCombatHatred(int enemyId)
        {
            return StrangeCubeCombat.InvokeHatred(enemyId, 50);
        }

        /// <summary>仿真注入：联机安全门强制模式——0=自动探测（默认），1=强制单机，2=强制主机，3=强制客户端。返回当前状态与功能开关。</summary>
        public static string PetMpGate(int mode)
        {
            MultiplayerGate.TestForceMode = mode;
            return "{\"ok\":true,\"force\":" + mode + ",\"mp\":\"" + MultiplayerGate.Status()
                 + "\",\"features\":" + (MultiplayerGate.FeaturesEnabled ? "true" : "false") + "}";
        }

        /// <summary>战斗仿真用：枚举当前可攻击的敌（本地行星地面 enemyPool 与太空 enemyPool 的存活敌计数与样例 id）。</summary>
        public static string PetCubeEnemies()
        {
            try
            {
                var data = GameMain.data;
                var lp = GameMain.localPlanet;
                PlanetFactory lf = null;
                try { lf = data != null ? data.localLoadedPlanetFactory : null; } catch (Exception) { }
                int ground = 0;
                var ids = new StringBuilder(200);
                int nearest = 0;
                float nearestDist = -1f;
                Transform lpTr = lp != null && lp.gameObject != null ? lp.gameObject.transform : null;
                Vector3 mechaPos = GameMain.mainPlayer != null ? GameMain.mainPlayer.position : Vector3.zero;
                if (lf != null && lf.enemyPool != null)
                {
                    var pool = lf.enemyPool;
                    for (int i = 1; i < pool.Length; i++)
                        if (pool[i].id == i)
                        {
                            ground++; if (ids.Length < 160) ids.Append(i).Append(',');
                            if (lpTr != null)
                            {
                                Vector3 wpos = lpTr.TransformPoint(pool[i].pos);
                                float d = Vector3.Distance(wpos, mechaPos);
                                if (nearestDist < 0f || d < nearestDist) { nearestDist = d; nearest = i; }
                            }
                        }
                }
                int space = 0, spaceFirst = 0;
                SpaceSector sector = data != null ? data.spaceSector : null;
                if (sector != null && sector.enemyPool != null)
                {
                    var pool = sector.enemyPool;
                    for (int i = 1; i < pool.Length; i++)
                        if (pool[i].id == i) { space++; if (spaceFirst == 0) spaceFirst = i; }
                }
                return "{\"ok\":true,\"planet\":" + (lp != null ? lp.id : 0)
                    + ",\"ground\":" + ground
                    + ",\"groundIds\":\"" + Esc(ids.ToString()) + "\""
                    + ",\"nearest\":" + nearest
                    + ",\"nearestDist\":" + nearestDist.ToString("0.0")
                    + ",\"space\":" + space
                    + ",\"spaceFirst\":" + spaceFirst + "}";
            }
            catch (Exception ex) { return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}"; }
        }

        public static string PetCubeShot(int arg)
        {
            try
            {
                var cube = Cube;
                if (cube == null || cube._visual == null) return "{\"ok\":false,\"err\":\"cube missing\"}";
                var rends = cube._visual.GetComponentsInChildren<Renderer>(true);
                if (rends.Length == 0) return "{\"ok\":false,\"err\":\"no renderer\"}";
                Bounds b = rends[0].bounds;
                for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
                Vector3 anchor = b.center;
                Vector3 up = cube.transform.position.sqrMagnitude > 1e-4f ? cube.transform.position.normalized : Vector3.up;
                Transform mtr = GameMain.mainPlayer != null ? GameMain.mainPlayer.transform : null;
                Vector3 fwd = mtr != null ? mtr.forward : Vector3.forward;
                fwd -= up * Vector3.Dot(fwd, up);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward - up * Vector3.Dot(Vector3.forward, up);
                fwd.Normalize();
                Vector3 right = Vector3.Cross(up, fwd);
                Vector3 toMecha = GameMain.mainPlayer != null ? GameMain.mainPlayer.position - anchor : Vector3.forward;
                float dist = Mathf.Max(1.2f, b.size.magnitude * 1.8f);
                Vector3 dir;
                switch (arg)
                {
                    case 1: dir = (right + fwd * 0.6f + up * 0.2f).normalized; break;
                    case 2: dir = (up + right * 0.25f).normalized; break;
                    default: dir = (right + up * 0.15f).normalized; break;
                }
                if (Vector3.Dot(dir, toMecha.normalized) > 0.3f && toMecha.magnitude < dist * 3f)
                    dir = (-right + up * 0.15f).normalized;
                Vector3 eye = anchor + dir * dist;
                string dirPath = @"G:\deepseekwork\FangZhenqi\reports\pet";
                if (!System.IO.Directory.Exists(dirPath)) System.IO.Directory.CreateDirectory(dirPath);
                string path = System.IO.Path.Combine(dirPath, "cube-" + arg + ".png");
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);

                var camGo = new GameObject("PetCubeCam");
                UnityEngine.Object.DontDestroyOnLoad(camGo);
                camGo.transform.position = eye;
                camGo.transform.LookAt(anchor, up);
                var cam = camGo.AddComponent<Camera>();
                cam.cullingMask = 1 << 0;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.09f, 0.10f, 0.13f);
                cam.fieldOfView = 38f;
                cam.nearClipPlane = 0.05f;
                var lightGo = new GameObject("PetCubeLight");
                UnityEngine.Object.DontDestroyOnLoad(lightGo);
                lightGo.transform.position = anchor + dir * 6f + up * 5f;
                lightGo.transform.LookAt(anchor, up);
                var lit = lightGo.AddComponent<Light>();
                lit.type = LightType.Directional;
                lit.intensity = 1.05f;
                lit.cullingMask = 1 << 0;

                var rt = new RenderTexture(1280, 720, 24);
                cam.targetTexture = rt;
                cam.Render();
                var oldActive = RenderTexture.active;
                RenderTexture.active = rt;
                var tex = new Texture2D(1280, 720, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                tex.Apply();
                RenderTexture.active = oldActive;
                System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
                UnityEngine.Object.Destroy(tex);
                UnityEngine.Object.Destroy(rt);
                UnityEngine.Object.Destroy(camGo);
                UnityEngine.Object.Destroy(lightGo);
                return "{\"ok\":true,\"path\":\"" + Esc(path) + "\",\"sizeX\":" + b.size.x.ToString("0.00") + ",\"sizeY\":" + b.size.y.ToString("0.00") + ",\"sizeZ\":" + b.size.z.ToString("0.00") + ",\"rends\":" + rends.Length + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>全屏截图（ScreenCapture，包�?UGUI 面板；PetShot 是相机渲染拍不到 UI）�?/summary>
public static string PetUiShot(int arg)
        {
            try
            {
                string dir = @"G:\deepseekwork\FangZhenqi\reports\pet";
                if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, "ui-" + arg + ".png");
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                ScreenCapture.CaptureScreenshot(path);
                return "{\"ok\":true,\"path\":\"" + Esc(path) + "\",\"open\":" + (PetUi.IsOpen ? "true" : "false") + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        // ===== 奇异方块协助功能测试钩子 =====
        private static readonly System.Collections.Generic.List<int> _ghostIds = new System.Collections.Generic.List<int>();

        /// <summary>在玩家前方�?12 个建筑虚影（默认 2001 传送带，沿�?2m 间距），返回 {ok,count,ghostCount}�?/summary>
public static string PetAssistGhost(int protoId)
        {
            return SpawnGhostLine(protoId, 4f);
        }

        /// <summary>在玩家前�?distM 米处�?12 个虚影（验证方块远距离自主飞往建造点）�?/summary>
public static string PetAssistGhostFar(int distM)
        {
            return SpawnGhostLine(2001, distM <= 0 ? 150f : distM);
        }

        /// <summary>找出全物品最高建筑并在玩家前方造虚影（invoke 只支�?(int)，浮点参数走内部重载）�?/summary>
public static string PetAssistGhostTall(int count)
        {
            return PetAssistGhostTallCore(count, 0f, 30f);
        }

        /// <summary>全物品最高建筑的"高地/悬空"虚影（抬�?25m，模拟高地形建造场景），验证方块不飞正上方且能派无人机建成�?/summary>
public static string PetAssistGhostTallAir(int count)
        {
            return PetAssistGhostTallCore(count, 25f, 30f);
        }

        /// <summary>确定性高建筑验证钩子：在方块当前位置附近（切平面偏移约 7m）生成 count 个最高建筑虚影，
        /// 并把方块当前建造目标设为第 0 个（之后 ScanBuildTarget 的 keep 分支保持该目标）。</summary>
public static string PetAssistGhostTallNear(int count)
        {
            try
            {
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (factory == null) return "{\"ok\":false,\"err\":\"no planet\"}";
                var cube = Cube;
                var lp = GameMain.localPlanet;
                if (cube == null) return "{\"ok\":false,\"err\":\"no cube\"}";
                if (lp == null || lp.gameObject == null) return "{\"ok\":false,\"err\":\"no localPlanet\"}";
                int bestId = 0; float bestH = 0f;
                for (int id = 1800; id < 3000; id++)
                {
                    var proto = LDB.items.Select(id);
                    if (proto == null || proto.ModelIndex <= 0) continue;
                    var modelProto = LDB.models.Select(proto.ModelIndex);
                    if (modelProto == null || modelProto.prefabDesc == null) continue;
                    float hgt = modelProto.prefabDesc.roughHeight;
                    if (hgt > bestH) { bestH = hgt; bestId = id; }
                }
                if (bestId <= 0) return "{\"ok\":false,\"err\":\"no tall proto found\"}";
                var proto2 = LDB.items.Select(bestId);
                Transform lpt = lp.gameObject.transform;
                Vector3 cubeLocal = lpt.InverseTransformPoint(cube.transform.position);
                Vector3 up = cubeLocal.sqrMagnitude > 1e-4f ? cubeLocal.normalized : Vector3.up;
                Vector3 helper = Mathf.Abs(Vector3.Dot(up, Vector3.forward)) < 0.9f ? Vector3.forward : Vector3.right;
                Vector3 tx = Vector3.Cross(up, helper).normalized;
                Vector3 tz = Vector3.Cross(up, tx).normalized;
                _ghostIds.Clear();
                int n = count <= 0 ? 1 : Mathf.Min(count, 12);
                var reqs = new System.Text.StringBuilder();
                for (int k = 0; k < n; k++)
                {
                    Vector3 pos = cubeLocal + tx * ((k - (n - 1) * 0.5f) * 3.5f) + tz * 7.0f;
                    float h = factory.planet.data.QueryModifiedHeight(pos);
                    if (h < 1f) continue;
                    PrebuildData pd = default(PrebuildData);
                    pd.protoId = (short)proto2.ID;
                    pd.modelIndex = (short)proto2.ModelIndex;
                    pd.pos = pos.normalized * h;
                    pd.rot = Quaternion.identity;
                    int gid = factory.AddPrebuildDataWithComponents(pd);
                    if (gid > 0)
                    {
                        _ghostIds.Add(gid);
                        var gpd = factory.prebuildPool[gid];
                        if (reqs.Length > 0) reqs.Append(',');
                        reqs.Append("{\"id\":").Append(gid).Append(",\"req\":").Append(gpd.itemRequired)
                            .Append(",\"pos\":\"").Append(gpd.pos.ToString("0.0")).Append("\"}");
                    }
                }
                if (_ghostIds.Count == 0) return "{\"ok\":false,\"err\":\"spawn failed\"}";
                int g0 = _ghostIds[0];
                var g0pd = factory.prebuildPool[g0];
                StrangeCubeAssist.BuildTargetId = g0;
                StrangeCubeAssist.BuildTargetProtoId = g0pd.protoId;
                StrangeCubeAssist.BuildTargetPos = g0pd.pos;
                return "{\"ok\":true,\"count\":" + _ghostIds.Count + ",\"protoId\":" + bestId
                     + ",\"height\":" + bestH.ToString("0.0") + ",\"target\":" + g0
                     + ",\"cubeLocal\":\"" + cubeLocal.ToString("0.0") + "\",\"ghosts\":[" + reqs.ToString() + "]}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        private static string PetAssistGhostTallCore(int count, float altDelta, float distM)
        {
            try
            {
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (factory == null) return "{\"ok\":false,\"err\":\"no planet\"}";
                // 全物品段扫描 roughHeight 最高的建筑（不�?2200-2299；含轨道弹射�?发射井等超高层）
                
                    int bestId = 0; float bestH = 0f;
                for (int id = 1800; id < 3000; id++)
                {
                    var proto = LDB.items.Select(id);
                    if (proto == null || proto.ModelIndex <= 0) continue;
                    var modelProto = LDB.models.Select(proto.ModelIndex);
                    if (modelProto == null || modelProto.prefabDesc == null) continue;
                    float hgt = modelProto.prefabDesc.roughHeight;
                    if (hgt > bestH) { bestH = hgt; bestId = id; }
                }
                if (bestId <= 0) return "{\"ok\":false,\"err\":\"no tall proto found\"}";
                var proto2 = LDB.items.Select(bestId);
                var player = GameMain.mainPlayer;
                Vector3 fwd = player.transform.forward;
                Vector3 right = player.transform.right;
                _ghostIds.Clear();
                int n = count <= 0 ? 6 : count;
                for (int k = 0; k < n; k++)
                {
                    Vector3 pos = player.position + fwd * (distM <= 1f ? 30f : distM) + right * ((k - (n - 1) * 0.5f) * 3f);
                    float h = factory.planet.data.QueryModifiedHeight(pos);
                    if (altDelta > 0f) h += altDelta;
                    PrebuildData pd = default(PrebuildData);
                    pd.protoId = (short)proto2.ID;
                    pd.modelIndex = (short)proto2.ModelIndex;
                    pd.pos = pos.normalized * h;
                    pd.rot = Quaternion.identity;
                    _ghostIds.Add(factory.AddPrebuildDataWithComponents(pd));
                }
                var reqs = new System.Text.StringBuilder();
                for (int gi = 0; gi < _ghostIds.Count; gi++)
                {
                    int gid = _ghostIds[gi];
                    var gpd = factory.prebuildPool[gid];
                    if (gi > 0) reqs.Append(',');
                    reqs.Append("{\"id\":").Append(gid).Append(",\"req\":").Append(gpd.itemRequired)
                        .Append(",\"launch\":").Append(gpd.builderLaunched ? 1 : 0)
                        .Append(",\"bmid\":").Append(gpd.builderModuleId).Append('}');
                }
                var playerDbg = GameMain.mainPlayer;
                var cmDbg = playerDbg != null && playerDbg.mecha != null ? playerDbg.mecha.constructionModule : null;
                return "{\"ok\":true,\"count\":" + _ghostIds.Count + ",\"protoId\":" + bestId
                     + ",\"height\":" + bestH.ToString("0.0") + ",\"alt\":" + altDelta.ToString("0.0") + ",\"ghostCount\":" + CountAllGhosts(factory)
                     + ",\"ghosts\":[" + reqs.ToString() + "]"
                     + ",\"drones\":" + (cmDbg != null ? cmDbg.droneCount : -1)
                     + ",\"idle\":" + (cmDbg != null ? cmDbg.droneIdleCount : -1) + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>诊断：奇异方块模型每�?Renderer 的材质属性（shader/颜色属性名+�?常用浮点），用于定位模型蓝色来源�?/summary>
public static string PetCubeMats()
        {
            try
            {
                var cube = Cube;
                if (cube == null || cube._visual == null) return "{\"ok\":false,\"err\":\"no cube\"}";
                var mrs = cube._visual.GetComponentsInChildren<MeshRenderer>(true);
                var sb = new System.Text.StringBuilder(512);
                sb.Append("{\"ok\":true,\"n\":").Append(mrs.Length);
                // 组件枚举：青缝可能来�?prefab 内部点光或其它组�?
{
                    var allComps = cube._visual.GetComponentsInChildren<Component>(true);
                    var cd = new System.Text.StringBuilder();
                    for (int ci = 0; ci < allComps.Length; ci++)
                    {
                        var cp = allComps[ci];
                        if (cp == null) continue;
                        var t = cp.GetType().Name;
                        if (t == "Transform" || t == "MeshFilter") continue;
                        if (cd.Length > 0) cd.Append(',');
                        cd.Append(cp.gameObject.name).Append(':').Append(t);
                        var li = cp as Light;
                        if (li != null) cd.Append('(').Append(li.color.ToString("0.00")).Append(",int=").Append(li.intensity.ToString("0.0")).Append(",range=").Append(li.range.ToString("0.0")).Append(')');
                    }
                    sb.Append(",\"comps\":\"").Append(Esc(cd.ToString())).Append('"');
                }
                string[] probe = { "_Color", "_MainColor", "_TintColor", "_BaseColor", "_Color1", "_Color2", "_EmissionColor", "_EmissiveColor", "_RimColor", "_SpecColor" };
                for (int i = 0; i < mrs.Length; i++)
                {
                    var mr = mrs[i];
                    var mat = mr != null ? mr.sharedMaterial : null;
                    var allMats = mr != null ? mr.sharedMaterials : null;
                    sb.Append(",\"m").Append(i).Append("\":{");
                    if (mat == null) { sb.Append("\"mat\":null}"); continue; }
                    sb.Append("\"go\":\"").Append(Esc(mr.gameObject.name)).Append('"');
                    // 全部子材质：发光缝可能是独立子材质（此前只看�?[0]�?
sb.Append(",\"nmats\":").Append(allMats != null ? allMats.Length : 0);
                    if (allMats != null)
                        for (int mi = 0; mi < allMats.Length; mi++)
                        {
                            var mm = allMats[mi];
                            if (mm == null) { sb.Append(",\"sub").Append(mi).Append("\":null"); continue; }
                            string tx = "";
                            try { var t = mm.mainTexture; if (t != null) tx = t.width + "x" + t.height; } catch (Exception) { }
                            Color cc = Color.clear; try { cc = mm.color; } catch (Exception) { }
                            sb.Append(",\"sub").Append(mi).Append("\":\"").Append(Esc(mm.name)).Append('|').Append(mm.shader != null ? Esc(mm.shader.name) : "").Append("|col=").Append(cc.ToString("0.00")).Append("|tex=").Append(tx).Append('"');
                        }
                    sb.Append(",\"shader\":\"").Append(mat.shader != null ? Esc(mat.shader.name) : "").Append('"');
                    sb.Append(",\"color\":\"").Append(mat.color != null ? mat.color.ToString("0.00") : "").Append('"');
                    // 广撒网探测：找出�?shader 真正存在的颜�?贴图/浮点属性（蓝色发光来源定位�?
string[] names = { "_Color", "_MainTex", "_EmissionColor", "_EmissionMap", "_Emission", "_Emissive", "_EmissionScale", "_GlowColor", "_GlowTex", "_GlowStrength", "_MKGlowColor", "_MKGlowTex", "_MKGlowPower", "_RimColor", "_RimStrength", "_SpecColor", "_Shininess", "_BumpMap", "_TintColor", "_LightColor", "_BeamColor", "_Cutoff", "_Metallic", "_Glossiness", "_BumpScale", "_Cube", "_ReflectionColor", "_ReflectColor", "_FresnelColor", "_Fresnel", "_FresnelStrength", "_Energy", "_Power", "_Intensity", "_Alpha" };
                    var found = new System.Text.StringBuilder();
                    for (int p = 0; p < names.Length; p++)
                    {
                        if (!mat.HasProperty(names[p])) continue;
                        string kind;
                        try
                        {
                            if (mat.GetTexture(names[p]) != null) kind = "tex:" + mat.GetTexture(names[p]).width + "x" + mat.GetTexture(names[p]).height;
                            else if (names[p].IndexOf("Color", System.StringComparison.OrdinalIgnoreCase) >= 0) kind = mat.GetColor(names[p]).ToString("0.00");
                            else kind = mat.GetFloat(names[p]).ToString("0.00");
                        }
                        catch (Exception) { kind = "?"; }
                        if (found.Length > 0) found.Append(';');
                        found.Append(names[p]).Append('=').Append(kind);
                    }
                    sb.Append(",\"props\":\"").Append(Esc(found.ToString())).Append('"');
                    // 顶点色探测：青蓝发光可能烘焙在网格顶点色�?
try
{
                        var mf = mr.GetComponent<MeshFilter>();
                        var mesh = mf != null ? mf.sharedMesh : null;
                        if (mesh != null && mesh.colors32 != null && mesh.colors32.Length > 0)
                        {
                            var cs = mesh.colors32;
                            int n = cs.Length, step = Mathf.Max(1, n / 4096);
                            float r = 0, g = 0, b = 0; int cnt = 0, colored = 0;
                            for (int vi = 0; vi < n; vi += step)
                            {
                                var vc = cs[vi];
                                r += vc.r / 255f; g += vc.g / 255f; b += vc.b / 255f; cnt++;
                                float mx = Mathf.Max(vc.r, Mathf.Max(vc.g, vc.b)) / 255f;
                                float mn = Mathf.Min(vc.r, Mathf.Min(vc.g, vc.b)) / 255f;
                                if (mx - mn > 0.15f) colored++;
                            }
                            sb.Append(",\"vcol\":\"avg(RGB ").Append((r / cnt).ToString("0.00")).Append(',').Append((g / cnt).ToString("0.00")).Append(',').Append((b / cnt).ToString("0.00")).Append(") sat=").Append(colored * 100 / Mathf.Max(1, cnt)).Append("% n=").Append(n).Append('"');
                        }
                        else sb.Append(",\"vcol\":\"none\"");
                    }
                    catch (Exception vex) { sb.Append(",\"vcol\":\"err-").Append(Esc(vex.GetType().Name)).Append('"'); }
                    var mt = mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") as Texture2D : null;
                    if (mt != null)
                    {
                        try
                        {
                            var dbp = StrangeCubePet._dbgPx;
                            if (dbp != null && dbp.Length > 0)
                            {
                                int[] aH = new int[8], lH = new int[8];
                                int satCnt = 0, blueDom = 0, satIdx = -1;
                                float bestS = -1f; string bestCol = "";
                                for (int pi = 0; pi < dbp.Length; pi++)
                                {
                                    var q = dbp[pi];
                                    aH[Mathf.Min(7, q.a * 8 / 256)]++;
                                    int mx = Mathf.Max(q.r, Mathf.Max(q.g, q.b));
                                    int mn = Mathf.Min(q.r, Mathf.Min(q.g, q.b));
                                    lH[Mathf.Min(7, (byte)(0.299f * q.r + 0.587f * q.g + 0.114f * q.b) * 8 / 256)]++;
                                    if (mx - mn > 38) satCnt++;
                                    if (q.b > q.r + 20 && q.b > q.g + 10) blueDom++;
                                    float s = mx == 0 ? 0 : (mx - mn) / (float)mx;
                                    if (s > bestS) { bestS = s; bestCol = q.r + "," + q.g + "," + q.b + "," + q.a; satIdx = pi; }
                                }
                                sb.Append(",\"aHist\":[");
                                for (int bi = 0; bi < 8; bi++) { if (bi > 0) sb.Append(','); sb.Append(aH[bi]); }
                                sb.Append("],\"lHist\":[");
                                for (int bi = 0; bi < 8; bi++) { if (bi > 0) sb.Append(','); sb.Append(lH[bi]); }
                                sb.Append("],\"satPx\":").Append(satCnt).Append(",\"blueDom\":").Append(blueDom)
                                  .Append(",\"bestSat\":\"").Append(bestCol).Append("\",\"total\":").Append(dbp.Length);
                            }
                            else sb.Append(",\"tex\":\"no-dbg-px\"");
                            // 导出基准贴图为 PNG（放大 4 倍便于目检）
                            try
                            {
                                var dbp2 = StrangeCubePet._dbgPx;
                                if (dbp2 != null && dbp2.Length > 0)
                                {
                                    int S2 = Mathf.CeilToInt(Mathf.Sqrt(dbp2.Length));
                                    int Z = 4;
                                    var tex2 = new Texture2D(S2 * Z, S2 * Z, TextureFormat.RGBA32, false);
                                    var cols = new Color[S2 * Z * S2 * Z];
                                    for (int y = 0; y < S2 * Z; y++)
                                        for (int x = 0; x < S2 * Z; x++)
                                        {
                                            var q = dbp2[(y / Z) * S2 + (x / Z)];
                                            cols[y * S2 * Z + x] = new Color(q.r / 255f, q.g / 255f, q.b / 255f, 1f);
                                        }
                                    tex2.SetPixels(cols);
                                    tex2.Apply();
                                    var png = tex2.EncodeToPNG();
                                    var dumpPath = System.IO.Path.Combine(@"G:\deepseekwork\FangZhenqi\reports\pet", "cube-basetex.png");
                                    System.IO.File.WriteAllBytes(dumpPath, png);
                                    UnityEngine.Object.Destroy(tex2);
                                    sb.Append(",\"texDump\":\"").Append(Esc(dumpPath)).Append('"');
                                }
                            }
                            catch (Exception ex2) { sb.Append(",\"texDumpErr\":\"").Append(Esc(ex2.Message)).Append('"'); }
                        }
                        catch (Exception) { sb.Append(",\"tex\":\"unreadable\""); }
                    }
                    for (int p = 0; p < probe.Length; p++)
                    {
                        if (!mat.HasProperty(probe[p])) continue;
                        try
                        {
                            Color c = mat.GetColor(probe[p]);
                            sb.Append(",\"").Append(probe[p]).Append("\":\"").Append(c.ToString("0.00")).Append('"');
                        }
                        catch (Exception) { }
                    }
                    sb.Append('}');
                }
                sb.Append('}');
                return sb.ToString();
            }
            catch (Exception ex) { return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}"; }
        }

        #region �?砖缝观察> PetSeamObs —�?原版方块缝隙变色机制专研（不动宠物，自生成原版样本）
        // step 0: 生成原版样本 + 完整 dump（Unity 版本 / shader 全属性反射枚�?/ keywords / uv2 / 子网�?/ LOD�?        // step 1/2: 全局 shader 颜色探针 A/B 批（Shader.SetGlobalColor 红色，缝若变�?全局驱动�?        // step 3: 恢复全局探针 + 材质实例红色再确认（Instance 而非 sharedMaterial�?        // step 4: 关键词探针（逐个 Enable 常见发光关键词）
        // step 5: 启动 12s 时序采样器（�?10 帧记�?_Color/keywords/emission，看游戏是否运行时驱动缝色）
        // step 6: 回收时序结果并销毁样�?
private static GameObject _seamCube;
        private static List<string> _seamSeries = new List<string>();

        private sealed class SeamSeriesSampler : MonoBehaviour
        {
            public float until;         // Time.realtimeSinceStartup 截止
            public MeshRenderer mr;     // 样本 renderer
            public int frame;
            private void Update()
            {
                frame++;
                if (mr == null || Time.realtimeSinceStartup > until)
                {
                    UnityEngine.Object.Destroy(gameObject);
                    return;
                }
                if (frame % 10 != 0) return;
                var m = mr.material;
                var sb = new StringBuilder(160);
                sb.Append("t=").Append(Time.realtimeSinceStartup.ToString("0.0"));
                try { sb.Append(" col=").Append(m.HasProperty("_Color") ? m.GetColor("_Color").ToString("0.000") : "?"); } catch (Exception) { }
                try { sb.Append(" emis=").Append(m.HasProperty("_EmissionColor") ? m.GetColor("_EmissionColor").ToString("0.000") : "?"); } catch (Exception) { }
                try { sb.Append(" kw=[").Append(string.Join(",", m.shaderKeywords)).Append(']'); } catch (Exception) { }
                PetTestHook._seamSeries.Add(sb.ToString());
            }
        }

        public static string PetSeamObs(int step)
        {
            try
            {
                var player = GameMain.mainPlayer;
                if (player == null) return "{\"ok\":false,\"err\":\"no player\"}";
                if (step == 0)
                {
                    if (_seamCube != null) UnityEngine.Object.Destroy(_seamCube);
                    _seamSeries.Clear();
                    var prefab = Resources.Load<GameObject>("Vegetation/Decoration/Prefabs/strange-cube");
                    if (prefab == null) return "{\"ok\":false,\"err\":\"prefab-null\"}";
                    var inst = UnityEngine.Object.Instantiate(prefab);
                    var fwd = player.transform.forward;
                    var pos = player.position + fwd * 9f + Vector3.up * 4f;
                    float h = GameMain.data != null && GameMain.data.localLoadedPlanetFactory != null
                        ? GameMain.data.localLoadedPlanetFactory.planet.data.QueryModifiedHeight(pos) : pos.magnitude;
                    inst.transform.position = pos.normalized * h + Vector3.up * 3f;
                    inst.transform.rotation = Quaternion.LookRotation(-fwd);
                    inst.transform.localScale = Vector3.one * 2.5f;
                    _seamCube = inst;
                    var sb = new StringBuilder(1024);
                    sb.Append("{\"ok\":true,\"unity\":\"").Append(Esc(Application.unityVersion)).Append('"');
                    var mrs = inst.GetComponentsInChildren<MeshRenderer>(true);
                    // LODGroup：远�?LOD 可能换材�?                    
                    var lod = inst.GetComponentInChildren<LODGroup>();
                    if (lod != null)
                    {
                        var lods = lod.GetLODs();
                        sb.Append(",\"lodN\":").Append(lods.Length);
                        for (int i = 0; i < lods.Length; i++)
                        {
                            sb.Append(",\"lod").Append(i).Append("\":[");
                            var lr = lods[i].renderers;
                            for (int k = 0; k < lr.Length; k++) { if (k > 0) sb.Append(','); sb.Append('"').Append(Esc(lr[k] != null ? lr[k].gameObject.name : "null")).Append('"'); }
                            sb.Append(']');
                        }
                    }
                    for (int i = 0; i < mrs.Length; i++)
                    {
                        var mr = mrs[i];
                        var mat = mr != null ? mr.sharedMaterial : null;
                        if (mat == null) continue;
                        sb.Append(",\"m").Append(i).Append("\":{");
                        sb.Append("\"go\":\"").Append(Esc(mr.gameObject.name)).Append('"');
                        sb.Append(",\"shader\":\"").Append(mat.shader != null ? Esc(mat.shader.name) : "").Append('"');
                        sb.Append(",\"kw\":\"").Append(Esc(string.Join(",", mat.shaderKeywords))).Append('"');
                        sb.Append(",\"queue\":").Append(mat.renderQueue);
                        sb.Append(",\"giFlags\":").Append((int)mat.globalIlluminationFlags);
                        // —�?完整属性枚举：Unity 2019.3+ Shader.GetPropertyCount 反射（在则用，一网打尽全部输入）—�?                        
                    var shType = typeof(Shader);
                        
                    var mCnt = shType.GetMethod("GetPropertyCount", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                        var mName = shType.GetMethod("GetPropertyName", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                        var mType = shType.GetMethod("GetPropertyType", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                        var props = new StringBuilder();
                        if (mCnt != null && mName != null && mType != null)
                        {
                            int n = (int)mCnt.Invoke(null, new object[] { mat.shader });
                            var gComp = shType.GetMethod("GetPropertyTextureComponentName", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                            for (int pi = 0; pi < n; pi++)
                            {
                                var pn = (string)mName.Invoke(null, new object[] { mat.shader, pi });
                                var pt = mType.Invoke(null, new object[] { mat.shader, pi }).ToString();
                                string val = "";
                                try
                                {
                                    if (pt.IndexOf("Color") >= 0 && mat.HasProperty(pn)) val = mat.GetColor(pn).ToString("0.000");
                                    else if (pt.IndexOf("Float") >= 0 || pt.IndexOf("Range") >= 0) { if (mat.HasProperty(pn)) val = mat.GetFloat(pn).ToString("0.000"); }
                                    else if (pt.IndexOf("Texture") >= 0 && mat.HasProperty(pn)) { var tx = mat.GetTexture(pn); val = tx != null ? tx.name + "(" + tx.width + "x" + tx.height + ")" : "null"; }
                                    else if (pt.IndexOf("Vector") >= 0 && mat.HasProperty(pn)) val = mat.GetVector(pn).ToString("0.000");
                                }
                                catch (Exception) { val = "?"; }
                                if (props.Length > 0) props.Append("; ");
                                props.Append(pn).Append(':').Append(pt).Append('=').Append(val);
                            }
                            sb.Append(",\"allProps\":\"").Append(Esc(props.ToString())).Append('"');
                        }
                        else sb.Append(",\"allProps\":\"no-reflection-api\"");
                        // 网格：uv2 / 子网格数（缝可能采样 UV2 贴图通道�?
try
{
                            var mf = mr.GetComponent<MeshFilter>();
                            var mesh = mf != null ? mf.sharedMesh : null;
                            if (mesh != null)
                            {
                                sb.Append(",\"subMesh\":").Append(mesh.subMeshCount);
                                sb.Append(",\"uv2\":").Append(mesh.uv2 != null && mesh.uv2.Length > 0 ? "yes:" + mesh.uv2.Length : "none");
                                sb.Append(",\"verts\":").Append(mesh.vertexCount);
                            }
                        }
                        catch (Exception) { }
                        sb.Append('}');
                    }
                    sb.Append('}');
                    return sb.ToString();
                }
                if (_seamCube == null) return "{\"ok\":false,\"err\":\"no obs-cube (call step 0)\"}";
                // —�?全局颜色探针：红色为哨兵色，缝变�?全局属性驱�?—�?
string[] globA = { "_Global_SunColor", "_Global_MoonColor", "_Global_NightFactor", "_Global_DayNightFactor", "_Global_RimColor", "_Global_FresnelColor", "_Global_GlowColor", "_Global_EmissionColor", "_Global_EmissiveColor", "_Global_TintColor", "_Global_OverlayColor", "_Global_HighlightColor", "_Global_CoreColor" };
                string[] globB = { "_Global_SeamsColor", "_Global_EdgeColor", "_Global_LineColor", "_Global_EnergyColor", "_Global_PulseColor", "_Global_FlashColor", "_Global_AccentColor", "_Global_SelectColor", "_Global_BuildColor", "_Global_BlueprintColor", "_Global_StrangeColor", "_Global_LavaColor", "_Global_EffectColor" };
                if (step == 1 || step == 2)
                {
                    var names = step == 1 ? globA : globB;
                    for (int i = 0; i < names.Length; i++) Shader.SetGlobalColor(names[i], new Color(4f, 0f, 0f, 1f));
                    return "{\"ok\":true,\"step\":" + step + ",\"set\":" + names.Length + ",\"note\":\"red sentinel set, screenshot now\"}";
                }
                if (step == 3)
                {
                    for (int i = 0; i < globA.Length; i++) Shader.SetGlobalColor(globA[i], Color.white);
                    for (int i = 0; i < globB.Length; i++) Shader.SetGlobalColor(globB[i], Color.white);
                    // 材质实例（非 shared）红色再确认：排除实例差�?                    
                    var mrs3 = _seamCube.GetComponentsInChildren<MeshRenderer>(true);
                    
                    int changed = 0;
                    for (int i = 0; i < mrs3.Length; i++)
                    {
                        if (mrs3[i] == null || mrs3[i].sharedMaterial == null) continue;
                        var instMat = mrs3[i].material;
                        if (instMat.HasProperty("_Color")) { instMat.color = new Color(4f, 0f, 0f, 1f); changed++; }
                    }
                    return "{\"ok\":true,\"step\":3,\"globalsReset\":true,\"instanceRed\":" + changed + "}";
                }
                if (step == 7) // 绿色实例色（中强度）：验证缝色是否跟 _Color，且瓷砖是否保留
                {
                    var mrs7 = _seamCube.GetComponentsInChildren<MeshRenderer>(true);
                    int ch = 0;
                    for (int i = 0; i < mrs7.Length; i++)
                    {
                        if (mrs7[i] == null || mrs7[i].sharedMaterial == null) continue;
                        var m = mrs7[i].material;
                        if (m.HasProperty("_Color")) { m.color = new Color(0.2f, 2.5f, 0.2f, 1f); ch++; }
                    }
                    return "{\"ok\":true,\"step\":7,\"green\":" + ch + "}";
                }
                if (step == 8) // 低强度绿（1,1,1 级别）：看瓷砖是否被染色、缝是否只随强度
                {
                    var mrs8 = _seamCube.GetComponentsInChildren<MeshRenderer>(true);
                    int ch = 0;
                    for (int i = 0; i < mrs8.Length; i++)
                    {
                        if (mrs8[i] == null || mrs8[i].sharedMaterial == null) continue;
                        var m = mrs8[i].material;
                        if (m.HasProperty("_Color")) { m.color = new Color(0.1f, 1.0f, 0.1f, 1f); ch++; }
                    }
                    return "{\"ok\":true,\"step\":8,\"greenLow\":" + ch + "}";
                }
                if (step == 9) // 关掉 _ENABLE_VFINST：看青缝是否就是 VFINST 实例发光
                {
                    var mrs9 = _seamCube.GetComponentsInChildren<MeshRenderer>(true);
                    int ch = 0;
                    for (int i = 0; i < mrs9.Length; i++)
                    {
                        if (mrs9[i] == null || mrs9[i].sharedMaterial == null) continue;
                        var m = mrs9[i].material;
                        m.DisableKeyword("_ENABLE_VFINST"); ch++;
                    }
                    return "{\"ok\":true,\"step\":9,\"vfinstOff\":" + ch + "}";
                }
                if (step == 11) // 决定性实验：只染 _MainTex 亮纹素（lum>200）为品红，_Color 白
                {
                    var mrsB = _seamCube.GetComponentsInChildren<MeshRenderer>(true);
                    for (int i = 0; i < mrsB.Length; i++)
                    {
                        if (mrsB[i] == null || mrsB[i].sharedMaterial == null) continue;
                        var m = mrsB[i].material;
                        if (!m.HasProperty("_MainTex") || !m.HasProperty("_Color")) continue;
                        m.color = Color.white;
                        var srcT = m.GetTexture("_MainTex") as Texture2D;
                        if (srcT == null) return "{\"ok\":false,\"err\":\"no mainTex\"}";
                        // 贴图不可读（打包资产）：blit 到可读 RT 再取像素
                        int W = 256, H = 256;
                        var rt = RenderTexture.GetTemporary(W, H, 0, RenderTextureFormat.ARGB32);
                        Graphics.Blit(srcT, rt);
                        var prevA = RenderTexture.active;
                        RenderTexture.active = rt;
                        var readT = new Texture2D(W, H, TextureFormat.RGBA32, false);
                        readT.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                        readT.Apply();
                        RenderTexture.active = prevA;
                        RenderTexture.ReleaseTemporary(rt);
                        var px = readT.GetPixels32();
                        int dyed = 0;
                        for (int q = 0; q < px.Length; q++)
                        {
                            int lum = (299 * px[q].r + 587 * px[q].g + 114 * px[q].b) / 1000;
                            if (lum > 200) { px[q] = new Color32(255, 0, 255, px[q].a); dyed++; }
                        }
                        readT.SetPixels32(px); readT.Apply();
                        m.SetTexture("_MainTex", readT);
                        return "{\"ok\":true,\"step\":11,\"dyed\":" + dyed + ",\"tex\":" + srcT.width + "x" + srcT.height + "}";
                    }
                    return "{\"ok\":false,\"err\":\"no mat\"}";
                }
                if (step == 12) // 基线：_Color 白 + 贴图复原（重生成样本最干净，此处仅把 _Color 归一，贴图换新副本）
                {
                    var mrsC = _seamCube.GetComponentsInChildren<MeshRenderer>(true);
                    for (int i = 0; i < mrsC.Length; i++)
                    {
                        if (mrsC[i] == null || mrsC[i].sharedMaterial == null) continue;
                        var m = mrsC[i].material;
                        if (m.HasProperty("_Color")) m.color = new Color(0.1f, 1f, 1f, 1f); // 近似原青
                        // 贴图：直接把 shared 的原图引用回来
                        if (mrsC[i].sharedMaterial.HasProperty("_MainTex")) m.SetTexture("_MainTex", mrsC[i].sharedMaterial.GetTexture("_MainTex"));
                    }
                    return "{\"ok\":true,\"step\":12}";
                }
                if (step == 13) // 枚举全部 renderer：shader 名 + 所有 *Color* 属性值
                {
                    var mrsD = _seamCube.GetComponentsInChildren<Renderer>(true);
                    var parts = new List<string>();
                    string[] colProps = { "_Color", "_MainColor", "_TintColor", "_BaseColor", "_Color1", "_Color2", "_EmissionColor", "_EmissiveColor", "_RimColor", "_SpecColor", "_SeamColor", "_GlowColor", "_EdgeColor", "_LineColor", "_AccentColor", "_OverlayColor", "_HighlightColor", "_PrimaryColor", "_SecondaryColor", "_PatternColor", "_FillColor", "_BackColor", "_FaceColor", "_BaseTint", "_Tint" };
                    for (int i = 0; i < mrsD.Length; i++)
                    {
                        if (mrsD[i] == null || mrsD[i].sharedMaterial == null) continue;
                        var sm = mrsD[i].sharedMaterial;
                        var sbD = new StringBuilder(128);
                        sbD.Append(i).Append(':').Append(Esc(mrsD[i].gameObject.name)).Append('@').Append(Esc(sm.shader != null ? sm.shader.name : "?"));
                        for (int k = 0; k < colProps.Length; k++)
                        {
                            if (!sm.HasProperty(colProps[k])) continue;
                            try { sbD.Append('|').Append(colProps[k]).Append('=').Append(sm.GetColor(colProps[k]).ToString("0.00")); } catch (System.Exception) { }
                        }
                        // 也枚举该材质 keywords
                        sbD.Append("|kw=").Append(Esc(string.Join(",", sm.shaderKeywords)));
                        parts.Add(sbD.ToString());
                    }
                    return "{\"ok\":true,\"step\":13,\"n\":" + mrsD.Length + ",\"r\":[\"" + string.Join("\",\"", parts.ToArray()) + "\"]}";
                }
                if (step == 14) // 决定性 2：所有 renderer 的所有颜色属性全染红
                {
                    var mrsE = _seamCube.GetComponentsInChildren<Renderer>(true);
                    string[] colProps2 = { "_Color", "_MainColor", "_TintColor", "_BaseColor", "_Color1", "_Color2", "_EmissionColor", "_EmissiveColor", "_RimColor", "_SpecColor", "_SeamColor", "_GlowColor", "_EdgeColor", "_LineColor", "_AccentColor", "_OverlayColor", "_HighlightColor", "_PrimaryColor", "_SecondaryColor", "_PatternColor", "_FillColor", "_BackColor", "_FaceColor", "_BaseTint", "_Tint" };
                    int mats = 0;
                    var touched = new List<string>();
                    for (int i = 0; i < mrsE.Length; i++)
                    {
                        if (mrsE[i] == null || mrsE[i].sharedMaterial == null) continue;
                        var m = mrsE[i].material; mats++;
                        for (int k = 0; k < colProps2.Length; k++)
                        {
                            if (!m.HasProperty(colProps2[k])) continue;
                            try { m.SetColor(colProps2[k], new Color(4f, 0f, 0f, 1f)); touched.Add(colProps2[k]); } catch (System.Exception) { }
                        }
                    }
                    return "{\"ok\":true,\"step\":14,\"mats\":" + mats + ",\"set\":\"" + Esc(string.Join(",", touched.ToArray())) + "\"}";
                }
                if (step == 15) // 决定性 3：按 alpha>89（缝遮罩）染贴图为品红，blit 拷贝后写回
                {
                    var m = _seamCube.GetComponentsInChildren<Renderer>(true)[0].material;
                    var srcT = m.GetTexture("_MainTex") as Texture2D;
                    if (srcT == null) return "{\"ok\":false,\"err\":\"no mainTex\"}";
                    int W = srcT.width, H = srcT.height;
                    var rt = RenderTexture.GetTemporary(W, H, 0, RenderTextureFormat.ARGB32);
                    Graphics.Blit(srcT, rt);
                    var prevA = RenderTexture.active;
                    RenderTexture.active = rt;
                    var readT = new Texture2D(W, H, TextureFormat.RGBA32, false);
                    readT.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                    readT.Apply();
                    RenderTexture.active = prevA;
                    RenderTexture.ReleaseTemporary(rt);
                    var px = readT.GetPixels32();
                    int dyed = 0;
                    for (int q = 0; q < px.Length; q++)
                    {
                        if (px[q].a > 89) { px[q] = new Color32(255, 0, 255, px[q].a); dyed++; }
                    }
                    readT.SetPixels32(px); readT.Apply();
                    m.SetTexture("_MainTex", readT);
                    return "{\"ok\":true,\"step\":15,\"dyed\":" + dyed + ",\"total\":" + px.Length + "}";
                }
                if (step == 10) // 复原：shared 色写回白、关键词全关（看默认 _Color 是什么再定）
                {
                    var mrsA = _seamCube.GetComponentsInChildren<MeshRenderer>(true);
                    string colDump = "";
                    for (int i = 0; i < mrsA.Length; i++)
                    {
                        if (mrsA[i] == null || mrsA[i].sharedMaterial == null) continue;
                        var sm = mrsA[i].sharedMaterial;
                        if (sm.HasProperty("_Color")) colDump = sm.color.ToString("0.000");
                    }
                    return "{\"ok\":true,\"step\":10,\"sharedColor\":\"" + colDump + "\"}";
                }
                if (step == 4)
                {
                    string[] kws = { "_EMISSION", "EMISSION_ON", "_GLOW_ON", "GLOW_ON", "_RIM_ON", "RIMLIGHT_ON", "_FRESNEL_ON", "_PULSE_ON", "STRANGE_ON", "_SEAM_GLOW" };
                    var mrs4 = _seamCube.GetComponentsInChildren<MeshRenderer>(true);
                    var en = new List<string>();
                    for (int i = 0; i < mrs4.Length; i++)
                    {
                        if (mrs4[i] == null || mrs4[i].sharedMaterial == null) continue;
                        var m = mrs4[i].material;
                        for (int k = 0; k < kws.Length; k++) { m.EnableKeyword(kws[k]); en.Add(kws[k]); }
                    }
                    return "{\"ok\":true,\"step\":4,\"enabled\":\"" + Esc(string.Join(",", en.ToArray())) + "\"}";
                }
                if (step == 5)
                {
                    var mrs5 = _seamCube.GetComponentsInChildren<MeshRenderer>(true);
                    MeshRenderer mr0 = null;
                    for (int i = 0; i < mrs5.Length; i++) if (mrs5[i] != null && mrs5[i].sharedMaterial != null) { mr0 = mrs5[i]; break; }
                    if (mr0 == null) return "{\"ok\":false,\"err\":\"no renderer\"}";
                    _seamSeries.Clear();
                    var go = new GameObject("SeamSeriesSampler");
                    go.transform.SetParent(_seamCube.transform, false);
                    var smp = go.AddComponent<SeamSeriesSampler>();
                    smp.mr = mr0;
                    smp.until = Time.realtimeSinceStartup + 12f;
                    return "{\"ok\":true,\"step\":5,\"note\":\"sampling 12s\"}";
                }
                if (step == 6)
                {
                    var sb6 = new StringBuilder(256);
                    sb6.Append("{\"ok\":true,\"step\":6,\"samples\":").Append(_seamSeries.Count);
                    if (_seamCube != null) { UnityEngine.Object.Destroy(_seamCube); _seamCube = null; }
                    sb6.Append(",\"destroyed\":true}");
                    return sb6.ToString();
                }
                if (step == 66) // 读时序（不销毁）
                {
                    var sb66 = new StringBuilder(Math.Max(256, _seamSeries.Count * 80));
                    sb66.Append("{\"ok\":true,\"n\":").Append(_seamSeries.Count).Append(",\"series\":[");
                    for (int i = 0; i < _seamSeries.Count; i++) { if (i > 0) sb66.Append(','); sb66.Append('"').Append(Esc(_seamSeries[i])).Append('"'); }
                    sb66.Append("]}");
                    return sb66.ToString();
                }
                return "{\"ok\":false,\"err\":\"bad step\"}";
            }
            catch (Exception ex) { return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}"; }
        }

        /// <summary>奇异方块 shader 试穿�?=恢复�?Strange Cube shader�?=Standard�?=VF PBR Standard（普通版）；3=Self-Illumin/Diffuse。返回试穿后材质属性清单�?/summary>
public static string PetCubeShaderSwap(int arg)
        {
            try
            {
                var cube = Cube;
                if (cube == null || cube._visual == null) return "{\"ok\":false,\"err\":\"no cube\"}";
                string name;
                if (arg == 0) name = "VF Shaders/Forward/PBR Standard Strange Cube";
                else if (arg == 1) name = "Standard";
                else if (arg == 2) name = "VF Shaders/Forward/PBR Standard";
                else name = "Legacy Shaders/Self-Illumin/Diffuse";
                var sh = Shader.Find(name);
                if (sh == null) return "{\"ok\":false,\"err\":\"shader-not-found:" + Esc(name) + "\"}";
                var mrs = cube._visual.GetComponentsInChildren<MeshRenderer>(true);
                var sb = new System.Text.StringBuilder(256);
                sb.Append("{\"ok\":true,\"shader\":\"").Append(Esc(name)).Append('"');
                // 诊断：枚举整棵树的组件与灯光颜色（青缝可能来�?prefab 内部点光�?                
                    var allComps = cube._visual.GetComponentsInChildren<Component>(true);
                
                    var cd = new System.Text.StringBuilder();
                for (int ci = 0; ci < allComps.Length; ci++)
                {
                    var cp = allComps[ci];
                    if (cp == null) continue;
                    var t = cp.GetType().Name;
                    if (t == "Transform" || t == "MeshFilter") continue;
                    if (cd.Length > 0) cd.Append(',');
                    cd.Append(cp.gameObject.name).Append(':').Append(t);
                    var li = cp as Light;
                    if (li != null) cd.Append('(').Append(li.color.ToString("0.00")).Append(",int=").Append(li.intensity.ToString("0.0")).Append(",range=").Append(li.range.ToString("0.0")).Append(')');
                }
                sb.Append(",\"comps\":\"").Append(Esc(cd.ToString())).Append('"');
                for (int i = 0; i < mrs.Length; i++)
                {
                    if (mrs[i] == null || mrs[i].sharedMaterial == null) continue;
                    var mats = mrs[i].sharedMaterials;
                    for (int k = 0; k < mats.Length; k++) if (mats[k] != null) mats[k].shader = sh;
                    var m = mrs[i].sharedMaterials[0];
                    var fnd = new System.Text.StringBuilder();
                    // 探测候选隐藏属性（找控制青缝的通道�?
string[] probe = { "_Color", "_MainTex", "_EmissionColor", "_Emission", "_EmissionMap", "_RimColor", "_GlowColor", "_SpecColor", "_ReflectColor", "_TintColor", "_Cutoff", "_Metallic", "_Glossiness" };
                    for (int p = 0; p < probe.Length; p++)
                    {
                        if (!m.HasProperty(probe[p])) continue;
                        string v;
                        try
                        {
                            if (probe[p].EndsWith("Tex") || probe[p].EndsWith("Map")) v = m.GetTexture(probe[p]) != null ? m.GetTexture(probe[p]).name : "null";
                            else if (probe[p] == "_Metallic" || probe[p] == "_Glossiness" || probe[p] == "_Cutoff") v = m.GetFloat(probe[p]).ToString("0.00");
                            else v = m.GetColor(probe[p]).ToString("0.00");
                        }
                        catch (Exception) { v = "?"; }
                        if (fnd.Length > 0) fnd.Append(';');
                        fnd.Append(probe[p]).Append('=').Append(v);
                    }
                    sb.Append(",\"m").Append(i).Append("\":\"").Append(Esc(fnd.ToString())).Append('"');
                }
                sb.Append('}');
                return sb.ToString();
            }
            catch (Exception ex) { return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}"; }
        }

        /// <summary>诊断：本钩子创建的虚影的实时状态（bmid/builderLaunched/req/destroyed�? 方块位置与切面距离�?/summary>
public static string PetAssistGhostInfo()
        {
            try
            {
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (factory == null) return "{\"ok\":false,\"err\":\"no planet\"}";
                GameObject cubeGo = GameObject.Find("Pet_StrangeCube");
                Vector3 cubePos = Vector3.zero;
                bool hasCube = false;
                if (cubeGo != null)
                {
                    var c = cubeGo.transform;
                    var lp = GameMain.localPlanet;
                    if (lp != null && lp.gameObject != null) { cubePos = lp.gameObject.transform.InverseTransformPoint(c.position); hasCube = true; }
                }
                var sb = new System.Text.StringBuilder();
                sb.Append("{\"ok\":true,\"cube\":").Append(hasCube ? "true" : "false")
                  .Append(",\"cubeLocal\":\"").Append(cubePos.ToString("0.0")).Append('"');
                for (int gi = 0; gi < _ghostIds.Count; gi++)
                {
                    int gid = _ghostIds[gi];
                    if (gid <= 0 || gid >= factory.prebuildCursor || factory.prebuildPool[gid].id != gid)
                    { sb.Append(",\"g").Append(gi).Append("\":{\"gone\":true}"); continue; }
                    var pd = factory.prebuildPool[gid];
                    float tan = -1f;
                    if (hasCube)
                    {
                        Vector3 diff = pd.pos - cubePos;
                        float radial = Vector3.Dot(diff, cubePos.normalized);
                        tan = Mathf.Sqrt(Mathf.Max(0f, diff.sqrMagnitude - radial * radial));
                    }
                    sb.Append(",\"g").Append(gi).Append("\":{\"id\":").Append(pd.id)
                      .Append(",\"proto\":").Append(pd.protoId)
                      .Append(",\"req\":").Append(pd.itemRequired)
                      .Append(",\"launch\":").Append(pd.builderLaunched ? 1 : 0)
                      .Append(",\"bmid\":").Append(pd.builderModuleId)
                      .Append(",\"destroyed\":").Append(pd.isDestroyed ? 1 : 0)
                      .Append(",\"tan\":").Append(tan.ToString("0.0"))
                      .Append(",\"pos\":\"").Append(pd.pos.ToString("0.0")).Append("\"}");
                }
                sb.Append('}');
                return sb.ToString();
            }
            catch (Exception ex) { return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}"; }
        }

        /// <summary>诊断：最近的空闲绿色虚影列表 {ok,count,ghosts:[{id,proto,d(切面距方�?,d3,pos}]}，arg=数量(默认10)�?/summary>
public static string PetAssistNearestGhosts(int arg)
        {
            try
            {
                int want = arg > 0 ? arg : 10;
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (factory == null) return "{\"ok\":false,\"err\":\"no planet\"}";
                GameObject cubeGo = GameObject.Find("Pet_StrangeCube");
                Vector3 cubePos = Vector3.zero;
                bool hasCube = false;
                if (cubeGo != null && GameMain.localPlanet != null && GameMain.localPlanet.gameObject != null)
                { cubePos = GameMain.localPlanet.gameObject.transform.InverseTransformPoint(cubeGo.transform.position); hasCube = true; }
                var list = new System.Collections.Generic.List<(int id, int proto, float tan, float d3, Vector3 pos, bool grabbed)>();
                int cur = Mathf.Min(factory.prebuildCursor, factory.prebuildPool.Length);
                for (int i = 1; i < cur && list.Count < 4096; i++)
                {
                    var pd = factory.prebuildPool[i];
                    if (pd.id != i || pd.protoId <= 0 || pd.isDestroyed || pd.itemRequired != 0) continue;
                    bool grabbed = pd.builderLaunched || pd.builderModuleId == -1;
                    if (grabbed) continue;
                    float tan = -1f, d3 = -1f;
                    if (hasCube)
                    {
                        Vector3 diff = pd.pos - cubePos;
                        d3 = diff.magnitude;
                        float radial = Vector3.Dot(diff, cubePos.normalized);
                        tan = Mathf.Sqrt(Mathf.Max(0f, diff.sqrMagnitude - radial * radial));
                    }
                    list.Add((pd.id, pd.protoId, tan, d3, pd.pos, grabbed));
                }
                list.Sort((a, b) => a.tan.CompareTo(b.tan));
                var sb = new System.Text.StringBuilder();
                sb.Append("{\"ok\":true,\"cube\":").Append(hasCube ? "true" : "false")
                  .Append(",\"cubeLocal\":\"").Append(cubePos.ToString("0.0")).Append('"');
                int n = 0;
                foreach (var g in list)
                {
                    if (n >= want) break;
                    sb.Append(",\"g").Append(n++).Append("\":{\"id\":").Append(g.id)
                      .Append(",\"proto\":").Append(g.proto)
                      .Append(",\"tan\":").Append(g.tan.ToString("0.0"))
                      .Append(",\"d3\":").Append(g.d3.ToString("0.0"))
                      .Append(",\"pos\":\"").Append(g.pos.ToString("0.0")).Append("\"}");
                }
                sb.Append(",\"count\":").Append(n).Append(",\"freeTotal\":").Append(list.Count).Append('}');
                return sb.ToString();
            }
            catch (Exception ex) { return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}"; }
        }

        private static string SpawnGhostLine(int protoId, float ahead)
        {
            try
            {
                var player = GameMain.mainPlayer;
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (player == null || factory == null) return "{\"ok\":false,\"err\":\"no planet\"}";
                var proto = LDB.items.Select(protoId <= 0 ? 2001 : protoId);
                if (proto == null) return "{\"ok\":false,\"err\":\"no proto\"}";
                Vector3 fwd = player.transform.forward;
                Vector3 right = player.transform.right;
                _ghostIds.Clear();
                for (int k = 0; k < 12; k++)
                {
                    Vector3 pos = player.position + fwd * ahead + right * ((k - 5.5f) * 2f);
                    float h = factory.planet.data.QueryModifiedHeight(pos);
                    PrebuildData pd = default(PrebuildData);
                    pd.protoId = (short)proto.ID;
                    pd.modelIndex = (short)proto.ModelIndex;
                    pd.pos = pos.normalized * h;
                    pd.rot = Quaternion.identity;
                    _ghostIds.Add(factory.AddPrebuildDataWithComponents(pd));
                }
                return "{\"ok\":true,\"count\":" + _ghostIds.Count + ",\"ahead\":" + ahead.ToString("0") + ",\"ghostCount\":" + CountAllGhosts(factory) + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>测试钩子：临时覆盖 cfg「建设无人机上限」（cap&lt;=0 还原）。不写 cfg 文件。返回 {ok,cfgCap}。</summary>
public static string PetAssistDroneCap(int cap)
        {
            StrangeCubeAssist.TestCfgCap = cap >= 1 ? cap : -1;
            return "{\"ok\":true,\"cfgCap\":" + (cap >= 1 ? cap : -1) + "}";
        }

        /// <summary>测试钩子：临时设置机甲 constructionModule.droneCount（验证魔方无人机数量跟随科技；cap&lt;0 不改）。
        /// 返回 {ok,techDrone}。</summary>
public static string PetMechaDroneCount(int cap)
        {
            try
            {
                var player = GameMain.mainPlayer;
                if (player == null || player.mecha == null || player.mecha.constructionModule == null)
                    return "{\"ok\":false,\"err\":\"no mecha\"}";
                var cm = player.mecha.constructionModule;
                if (cap >= 0) cm.droneCount = Mathf.Clamp(cap, 0, 256);
                return "{\"ok\":true,\"techDrone\":" + cm.droneCount + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>兼容旧仿真脚本：v1.3.2 起魔方使用独立墓碑无人机，不再屏蔽/改道原版机甲派发；返回值恒为 suppress=false。</summary>
public static string PetAssistSuppress(int arg)
        {
            StrangeCubeAssist.TestSuppressVanilla = false;
            return "{\"ok\":true,\"suppress\":false}";
        }

        private static int _forceSail;   // 行星内航行隐藏测试：1=Sail 强制窗口 0=无

        /// <summary>TickForce 每帧强写 player.movementState（行星内航行隐藏测试窗口内）。</summary>
internal static void TickForceSail()
        {
            if (_forceSail == 0) return;
            try
            {
                var player = GameMain.mainPlayer;
                if (player == null) return;
                player.movementState = _forceSail > 0 ? EMovementState.Sail : EMovementState.Walk;
                if (player.controller != null)
                    player.controller.movementStateInFrame = player.movementState;
            }
            catch (Exception) { _forceSail = 0; }
        }

        /// <summary>行星内航行隐藏测试：arg=1 强制 sailing（movementState=Sail，但 localPlanet 保持非空）；arg=0 落地恢复 Walk。
        /// 返回 {ok,sailing,moveState,lp}。</summary>
public static string PetSailMode(int arg)
        {
            try
            {
                var player = GameMain.mainPlayer;
                if (player == null) return "{\"ok\":false,\"err\":\"no player\"}";
                _forceSail = arg == 1 ? 1 : (arg == 0 ? -1 : 0);
                EMovementState ms = arg == 1 ? EMovementState.Sail : EMovementState.Walk;
                player.movementState = ms;
                if (player.controller != null) player.controller.movementStateInFrame = ms;
                bool lp = GameMain.localPlanet != null;
                return "{\"ok\":true,\"sailing\":" + (player.sailing ? "true" : "false")
                    + ",\"moveState\":" + (int)player.movementState
                    + ",\"lp\":" + (lp ? "true" : "false") + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        private static Vector3 _sailHome;   // 航行测试：抬升前的地面位置（回落锚点）
        private static PlanetData _sailHomePlanet;  // 航行测试：抬升前的星球（回落时直接恢复 localPlanet，绕过原版航行再入流程）
        private static PlanetData _forceLp;   // 航行测试：每帧强制 localPlanet（原版航行态会反复清空）
        private static int _forceLpLeft;
        private static bool _forceLpNull;     // 航行测试：深空窗口——EffectiveLocalPlanet 强制 null（大星球上原版不清字段，测试需确定性）
        private static System.Reflection.FieldInfo _lpField;

        private static System.Reflection.FieldInfo LpField()
        {
            if (_lpField != null) return _lpField;
            // GameMain.localPlanet 是只读转发属性，真实存储�?GameMain.data.localPlanet（GameMainData 实例字段�?            
                    var data = GameMain.data;
            if (data != null)
                foreach (var f in data.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                    if (f.FieldType == typeof(PlanetData) && f.Name.ToLower().Contains("localplanet"))
                    { _lpField = f; break; }
            if (_lpField == null)
                foreach (var f in typeof(GameMain).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                    if (f.FieldType == typeof(PlanetData) && f.Name.ToLower().Contains("localplanet"))
                    { _lpField = f; break; }
            return _lpField;
        }

        /// <summary>TickSim 每帧强写 localPlanet（航行回落测试窗口内）�?/summary>
internal static void TickForceLp()
        {
            if (_forceLpLeft <= 0 || _forceLp == null) return;
            _forceLpLeft--;
            try
            {
                var f = LpField();
                if (f != null && GameMain.localPlanet == null)
                {
                    var data = GameMain.data;   // GameMainData 实例字段：必须传实例，传 null 会抛 TargetException
                    if (data != null) f.SetValue(f.IsStatic ? null : (object)data, _forceLp);
                }
            }
            catch (Exception) { _forceLpLeft = 0; }
        }

        /// <summary>宠物统一读取：测试窗口内返回强写星球，平时返�?GameMain.localPlanet（原版航行态每帧清空字段，测试无法用反射恢复）�?/summary>
internal static PlanetData EffectiveLocalPlanet
        {
            get
            {
                if (_forceLpLeft > 0) return _forceLpNull ? null : _forceLp;
                return GameMain.localPlanet;
            }
        }

        /// <summary>航行模式测试：alt&gt;0 把机甲垂直抬�?alt 米（离开星球→localPlanet �?null）；
        /// alt&lt;=0 落回星球表面（优�?_sailHome 锚点，其�?QueryModifiedHeight）。返�?{ok,alt,r,lp}�?/summary>
public static string PetSailTest(int alt)
        {
            try
            {
                var player = GameMain.mainPlayer;
                if (player == null) return "{\"ok\":false,\"err\":\"no player\"}";
                Vector3 p = player.position;
                float r = p.magnitude;
                float h;
                if (alt > 0)
                {
                    h = r + alt;
                    _sailHome = p;
                    _sailHomePlanet = GameMain.localPlanet;
                    _forceLp = null;
                    _forceLpNull = true;      // 深空窗口：宠物口径的 localPlanet 恒 null（大星球上原版不清字段，测试需确定性）
                    _forceLpLeft = int.MaxValue;
                }
                else if (_sailHome.sqrMagnitude > 1f)
                {
                    h = 0f;
                    player.transform.position = _sailHome;
                    if (GameMain.localPlanet == null && _sailHomePlanet != null)
                    {
                        _forceLp = _sailHomePlanet;
                        _forceLpNull = false;  // 落地：关闭深空窗口，恢复强写星球
                        _forceLpLeft = int.MaxValue;   // 无头高帧率下窗口会瞬间耗尽：落地后持久生效，下次抬升(alt>0)时清除
                    }
                    else if (_forceLpNull)
                    {
                        // 大星球场景：真实 localPlanet 从未被清空 → 直接关窗即可（EffectiveLocalPlanet 回落到真实值）
                        _forceLpNull = false;
                        _forceLpLeft = 0;
                    }
                    var lpHome = GameMain.localPlanet;
                    return "{\"ok\":true,\"alt\":" + alt + ",\"r\":" + _sailHome.magnitude.ToString("0.0")
                        + ",\"lp\":" + (lpHome != null ? "true" : "false")
                        + ",\"lpName\":\"" + Esc(lpHome != null ? lpHome.name : "") + "\"}";
                }
                else
                {
                    var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                    h = factory != null && factory.planet != null && factory.planet.data != null
                        ? factory.planet.data.QueryModifiedHeight(p.normalized)
                        : r;
                    _forceLpNull = false;   // 无锚点落地：同样关闭深空窗口
                    _forceLpLeft = 0;
                }
                Vector3 np = p.normalized * h;
                player.transform.position = np;
                var lp = GameMain.localPlanet;
                return "{\"ok\":true,\"alt\":" + alt + ",\"r\":" + h.ToString("0.0")
                    + ",\"lp\":" + (lp != null ? "true" : "false")
                    + ",\"lpName\":\"" + Esc(lp != null ? lp.name : "") + "\"}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>星球状态诊断：{lp,lpName,lpType,gas,type}。gas=true 表示当前 localPlanet 是气态巨星（航行模式判定同样视为行星，宠物应显示）�?/summary>
public static string PetPlanetState()
        {
            try
            {
                var lp = PetTestHook.EffectiveLocalPlanet;
                string typeStr = "";
                bool gas = false;
                if (lp != null)
                {
                    typeStr = lp.type.ToString();
                    gas = lp.type == EPlanetType.Gas;
                }
                return "{\"lp\":" + (lp != null ? "true" : "false")
                    + ",\"lpName\":\"" + Esc(lp != null ? lp.name : "")
                    + "\",\"lpType\":\"" + Esc(typeStr)
                    + "\",\"gas\":" + (gas ? "true" : "false")
                    + ",\"lpField\":\"" + Esc(LpField() != null ? LpField().Name : "")
                    + "\",\"force\":" + _forceLpLeft
                    + ",\"homeP\":" + (_sailHomePlanet != null ? "true" : "false") + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>删除 PetAssistGhost 造的全部虚影；arg=1 时清空全星球虚影。返�?{ok,removed,ghostCount}�?/summary>
public static string PetAssistGhostClear(int arg)
        {
            try
            {
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (factory == null) return "{\"ok\":false,\"err\":\"no planet\"}";
                int removed = 0;
                if (arg == 1)
                {
                    for (int i = 1; i < factory.prebuildPool.Length; i++)
                        if (factory.prebuildPool[i].id == i && factory.prebuildPool[i].protoId > 0 && !factory.prebuildPool[i].isDestroyed)
                        {
                            factory.RemovePrebuildWithComponents(i);
                            removed++;
                        }
                }
                else
                {
                    foreach (int gid in _ghostIds)
                        if (gid > 0 && gid < factory.prebuildPool.Length && factory.prebuildPool[gid].id == gid)
                        {
                            factory.RemovePrebuildWithComponents(gid);
                            removed++;
                        }
                }
                _ghostIds.Clear();
                return "{\"ok\":true,\"removed\":" + removed + ",\"ghostCount\":" + CountAllGhosts(factory) + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>
        /// 给玩家下一条真实的矿脉挖掘订单（与鼠标/RTS 挖矿完全同一入口：Player.Order(OrderNode.MineTarget)），
        /// �?vanilla PlayerAction_Rts/Navi/Mine 推动机甲走到矿脉旁并自然写入 actionMine.miningType/miningId�?        /// 用于真机验证「手动挖矿时方块协助采矿」，不伪�?actionMine 字段。arg=矿脉 id�?lt;=0 自动选最近非油矿脉）�?        /// </summary>
public static string PetAssistMineOrder(int veinId)
        {
            try
            {
                var player = GameMain.mainPlayer;
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (player == null || factory == null || player.controller == null)
                    return "{\"ok\":false,\"err\":\"no planet\"}";
                int best = 0;
                float bestDist = float.MaxValue;
                if (veinId > 0 && veinId < factory.veinPool.Length)
                {
                    var v0 = factory.veinPool[veinId];
                    if (v0.id == veinId && v0.amount > 0 && v0.type != EVeinType.Oil) { best = veinId; bestDist = Vector3.Distance(v0.pos, player.position); }
                }
                if (best <= 0)
                {
                    for (int i = 1; i < factory.veinPool.Length; i++)
                    {
                        var v = factory.veinPool[i];
                        if (v.id != i || v.amount <= 0 || v.type == EVeinType.Oil || v.pos.sqrMagnitude < 1f) continue;
                        VeinProto vp = LDB.veins.Select((int)v.type);
                        if (vp == null || vp.MiningItem <= 0) continue;
                        float d = Vector3.Distance(v.pos, player.position);
                        if (d < bestDist) { bestDist = d; best = i; }
                    }
                }
                if (best <= 0) return "{\"ok\":false,\"err\":\"no vein\"}";
                var vd = factory.veinPool[best];
                var proto = LDB.veins.Select((int)vd.type);
                Vector3 vpos = vd.pos;
                Vector3 dir = player.position - vpos;
                if (dir.sqrMagnitude < 1e-4f) dir = Vector3.up;
                dir.Normalize();
                float alt = vpos.magnitude > 1f ? vpos.magnitude : player.position.magnitude;
                Vector3 tgt = vpos + dir * 2.0f;
                if (tgt.sqrMagnitude > 1e-4f) tgt = tgt.normalized * alt;
                player.Order(OrderNode.MineTarget(tgt, EObjectType.Vein, best, vpos), false);
                return "{\"ok\":true,\"veinId\":" + best + ",\"type\":" + (int)vd.type
                    + ",\"item\":" + (proto != null ? proto.MiningItem : 0)
                    + ",\"amount\":" + vd.amount
                    + ",\"dist\":" + Vector3.Distance(vpos, player.position).ToString("0.0")
                    + ",\"target\":[" + tgt.x.ToString("0.0") + "," + tgt.y.ToString("0.0") + "," + tgt.z.ToString("0.0") + "]}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>
        /// 给玩家下一条真实的移动订单（与原版 RTS 右键移动同一入口：Player.Order(OrderNode.MoveTo)），
        /// 用于真机验证跟随移动时方�?轨迹（不伪造玩家位置）。arg=沿机甲当前前方切向的距离（米�?0~900，默�?00）�?        /// </summary>
public static string PetMoveOrder(int dist)
        {
            try
            {
                var player = GameMain.mainPlayer;
                if (player == null) return "{\"ok\":false,\"err\":\"no player\"}";
                if (dist < 10) dist = 300;
                if (dist > 900) dist = 900;
                Vector3 p = player.position;
                Vector3 up = p.sqrMagnitude > 1e-4f ? p.normalized : Vector3.up;
                Vector3 fwd = player.transform.forward;
                fwd -= up * Vector3.Dot(fwd, up);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward - up * Vector3.Dot(Vector3.forward, up);
                fwd.Normalize();
                Vector3 tgt = p + fwd * dist;
                if (tgt.sqrMagnitude > 1e-4f) tgt = tgt.normalized * p.magnitude;
                player.Order(OrderNode.MoveTo(tgt), false);
                return "{\"ok\":true,\"dist\":" + dist
                    + ",\"from\":[" + p.x.ToString("0.0") + "," + p.y.ToString("0.0") + "," + p.z.ToString("0.0") + "]"
                    + ",\"target\":[" + tgt.x.ToString("0.0") + "," + tgt.y.ToString("0.0") + "," + tgt.z.ToString("0.0") + "]}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>�?actionMine 的目标字段伪装成正在�?veinId（验证运行时门控路径），返回 {ok,miningId}�?        /// 同时武装 3600 帧持续伪装：vanilla GameTick 每帧�?currentOrder �?miningType/miningId�?        /// 单次赋值只能活 1~2 帧，持续模式�?MiaoPetPlugin.Update �?TickSim 每帧补写�?/summary>
private static int _simVeinId;
        private static int _simFramesLeft;

        internal static void TickSim()
        {
            if (_simFramesLeft <= 0) return;
            _simFramesLeft--;
            try
            {
                var player = GameMain.mainPlayer;
                if (player != null && player.controller != null && player.controller.actionMine != null)
                {
                    player.controller.actionMine.miningType = EObjectType.Vein;
                    player.controller.actionMine.miningId = _simVeinId;
                }
            }
            catch (Exception) { }
        }

        public static string PetAssistMineSim(int veinId)
        {
            try
            {
                var player = GameMain.mainPlayer;
                if (player == null || player.controller == null || player.controller.actionMine == null)
                    return "{\"ok\":false,\"err\":\"no actionMine\"}";
                var mine = player.controller.actionMine;
                _simVeinId = veinId;
                _simFramesLeft = 3600;
                mine.miningType = EObjectType.Vein;
                mine.miningId = veinId;
                mine.miningTick = 1000;
                return "{\"ok\":true,\"miningId\":" + mine.miningId + ",\"sustainFrames\":" + _simFramesLeft + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        private static int CountAllGhosts(PlanetFactory factory)
        {
            int c = 0;
            for (int i = 1; i < factory.prebuildPool.Length; i++)
                if (factory.prebuildPool[i].id == i && factory.prebuildPool[i].protoId > 0 && !factory.prebuildPool[i].isDestroyed) c++;
            return c;
        }

        /// <summary>对玩家脚下最近的矿脉强跑 N 帧协助采矿核，返�?{ok,veinId,productId,before,after,packageDelta,items}�?/summary>
public static string PetAssistMineTest(int ticks)
        {
            try
            {
                var player = GameMain.mainPlayer;
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (player == null || factory == null) return "{\"ok\":false,\"err\":\"no planet\"}";
                int best = 0; float bestDist = 500f;
                for (int i = 1; i < factory.veinPool.Length; i++)
                {
                    var v = factory.veinPool[i];
                    if (v.id != i || v.amount <= 0) continue;
                    float d = Vector3.Distance(v.pos * 0.01f, player.position);
                    if (d < bestDist) { bestDist = d; best = i; }
                }
                if (best <= 0) return "{\"ok\":false,\"err\":\"no vein\"}";
                var assist = UnityEngine.Object.FindObjectOfType<DSPBlueprintOffset.StrangeCubeAssist>();
                if (assist == null) return "{\"ok\":false,\"err\":\"no assist comp\"}";
                var vp = LDB.veins.Select((int)factory.veinPool[best].type);
                if (vp == null) return "{\"ok\":false,\"err\":\"no vein proto\"}";
                int itemId = vp.MiningItem;
                long before = factory.veinPool[best].amount;
                int packBefore = player.package.GetItemCount(itemId);
                assist.DebugMineTicks(best, ticks <= 0 ? 600 : ticks);
                int itemups = -1;
                try
                {
                    var f = typeof(UIItemup).GetField("itemups", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    var list = f != null ? f.GetValue(UIRoot.instance.uiGame.itemupTips) as System.Collections.IEnumerable : null;
                    if (list != null) { int n = 0; foreach (var _ in list) n++; itemups = n; }
                }
                catch (Exception) { }
                long after = best < factory.veinPool.Length && factory.veinPool[best].id == best ? factory.veinPool[best].amount : 0;
                int packAfter = player.package.GetItemCount(itemId);
                return "{\"ok\":true,\"veinId\":" + best + ",\"productId\":" + itemId + ",\"before\":" + before + ",\"after\":" + after
                    + ",\"packageDelta\":" + (packAfter - packBefore) + ",\"items\":" + StrangeCubeAssist.MineItems.ToString() + ",\"dist\":" + bestDist.ToString("0.0")
                    + ",\"itemups\":" + itemups + "}";
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>接手诊断：机甲建设模�?无人�?虚影可建造分�?当前协助目标 的真实字段快照（真机验证用）</summary>
public static string PetAssistDiag()
        {
            try
            {
                var player = GameMain.mainPlayer;
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                if (player == null || player.mecha == null || factory == null) return "{\"ok\":false,\"err\":\"no planet\"}";
                var mecha = player.mecha;
                var cm = mecha.constructionModule;
                var sb = new StringBuilder(1024);
                sb.Append("{\"ok\":true");
                sb.Append(",\"speed\":").Append(player.speed.ToString("0.00"));
                sb.Append(",\"buildArea\":").Append(mecha.buildArea.ToString("0.0"));
                sb.Append(",\"pArea\":").Append(player.mecha.buildArea.ToString("0.0"));
                sb.Append(",\"lastAstro\":").Append(mecha.buildLastSearchAstroId);
                sb.Append(",\"astro\":").Append(factory.planet.astroId);
                sb.Append(",\"lastPos\":[").Append(mecha.buildLastSearchPos.x.ToString("0.0")).Append(',').Append(mecha.buildLastSearchPos.y.ToString("0.0")).Append(',').Append(mecha.buildLastSearchPos.z.ToString("0.0")).Append(']');
                sb.Append(",\"movement\":").Append(factory.gameData != null && factory.gameData.history != null ? factory.gameData.history.constructionDroneMovement : -1);
                sb.Append(",\"mf\":{"); 
                sb.Append("\"enabled\":").Append(cm.droneEnabled ? "true" : "false");
                sb.Append(",\"construct\":").Append(cm.droneConstructEnabled ? "true" : "false");
                sb.Append(",\"repair\":").Append(cm.droneRepairEnabled ? "true" : "false");
                sb.Append(",\"count\":").Append(cm.droneCount);
                sb.Append(",\"alive\":").Append(cm.droneAliveCount);
                sb.Append(",\"idle\":").Append(cm.droneIdleCount);
                sb.Append(",\"total\":").Append(cm.buildTargetTotalCount);
                sb.Append(",\"priority\":").Append(cm.dronePriority);
                sb.Append(",\"autoRec\":").Append(cm.autoReconstruct ? "true" : "false");
                sb.Append('}');
                // buildTargets 明细
                sb.Append(",\"bt\":[");
                int btN = 0, btGroups = 0;
                if (cm.buildTargets != null)
                {
                    for (int i = 0; i < cm.buildTargets.Length; i++)
                    {
                        if (cm.buildTargets[i].objectId != 0) { btN++; if (i % 4 == 0) btGroups++; }
                        if (i < 12)
                        {
                            if (i > 0) sb.Append(',');
                            sb.Append("{\"oid\":").Append(cm.buildTargets[i].objectId).Append(",\"v\":").Append(cm.buildTargets[i].value.ToString("0.0")).Append('}');
                        }
                    }
                }
                sb.Append(']');
                sb.Append(",\"btN\":").Append(btN).Append(",\"btGroups\":").Append(btGroups);
                // 方块位置（无人机起飞点验证：无人机应从方块身体飞出）
                
                    Vector3 cubePos = Vector3.zero;
                var cube = Cube;
                if (cube != null) cubePos = cube.transform.position;
                // 无人机池
                int dN = 0, dMechaStage1 = 0, dMechaStage2 = 0, dMechaStage3 = 0, dMechaStage4 = 0, dMecha = 0, dOther = 0, dCubeNear = 0;
                int dCube = 0, dCubeIdle = 0, dCubeStage1 = 0, dCubeStage2 = 0, dCubeStage3 = 0, dCubeStage4 = 0, dBadOwner = 0;
                float dCubeMin = 1e9f; int dCubeMinStage = 0;
                int cubeOwner = StrangeCubeAssist.CubeOwnerId;
                try
                {
                    var pool = factory.constructionSystem.drones;
                    var modBuf = factory.constructionSystem.constructionModules != null ? factory.constructionSystem.constructionModules.buffer : null;
                    for (int i = 1; i < pool.cursor; i++)
                    {
                        var d = pool.buffer[i];
                        if (d.id != i) continue;
                        dN++;
                        if (d.owner == 0)
                        {
                            if (d.stage == 1) dMechaStage1++; else if (d.stage == 2) dMechaStage2++; else if (d.stage == 3) dMechaStage3++; else if (d.stage == 4) dMechaStage4++;
                            if (d.stage != 0)
                            {
                                dMecha++;
                                try
                                {
                                    var cp = factory.craftPool[d.craftId];
                                    Vector3 cpos = new Vector3((float)cp.pos.x, (float)cp.pos.y, (float)cp.pos.z);
                                    float dcube = Vector3.Distance(cpos, cubePos);
                                    if (dcube < dCubeMin) { dCubeMin = dcube; dCubeMinStage = d.stage; }
                                    if (dcube < 8f) dCubeNear++;
                                }
                                catch (Exception) { }
                            }
                        }
                        else if (cubeOwner > 0 && d.owner == cubeOwner)
                        {
                            if (d.stage == 0) dCubeIdle++;
                            else
                            {
                                dCube++;
                                if (d.stage == 1) dCubeStage1++; else if (d.stage == 2) dCubeStage2++; else if (d.stage == 3) dCubeStage3++; else if (d.stage == 4) dCubeStage4++;
                                try
                                {
                                    var cp = factory.craftPool[d.craftId];
                                    Vector3 cpos = new Vector3((float)cp.pos.x, (float)cp.pos.y, (float)cp.pos.z);
                                    float dcube = Vector3.Distance(cpos, cubePos);
                                    if (dcube < dCubeMin) { dCubeMin = dcube; dCubeMinStage = d.stage; }
                                    if (dcube < 8f) dCubeNear++;
                                }
                                catch (Exception) { }
                            }
                        }
                        else
                        {
                            dOther++;
                            try
                            {
                                var m = (modBuf != null && d.owner > 0 && d.owner < modBuf.Length) ? modBuf[d.owner] : null;
                                if (m == null || m.id != d.owner) dBadOwner++;
                            }
                            catch (Exception) { dBadOwner++; }
                        }
                    }
                }
                catch (Exception) { }
                sb.Append(",\"drones\":").Append(dN).Append(",\"dStage1\":").Append(dMechaStage1).Append(",\"dStage2\":").Append(dMechaStage2)
                  .Append(",\"dStage3\":").Append(dMechaStage3).Append(",\"dStage4\":").Append(dMechaStage4).Append(",\"dMecha\":").Append(dMecha)
                  .Append(",\"dCubeNear\":").Append(dCubeNear).Append(",\"dCubeMin\":").Append(dCubeMin > 1e8f ? -1f : dCubeMin).Append(",\"dCubeMinStage\":").Append(dCubeMinStage)
                  .Append(",\"dOther\":").Append(dOther).Append(",\"dBadOwner\":").Append(dBadOwner)
                  .Append(",\"dCube\":").Append(dCube).Append(",\"dCubeIdle\":").Append(dCubeIdle)
                  .Append(",\"dCube1\":").Append(dCubeStage1).Append(",\"dCube2\":").Append(dCubeStage2)
                  .Append(",\"dCube3\":").Append(dCubeStage3).Append(",\"dCube4\":").Append(dCubeStage4);
                // 虚影分类
                int nTotal = 0, nReq0Free = 0, nReq0Launched = 0, nReqPos = 0, nDestroyed = 0, nProtoBad = 0;
                int nearP = 0, nearC = 0; float nearPD = 1e9f, nearCD = 1e9f, nearPD0 = 1e9f;
                int cur = Mathf.Min(factory.prebuildCursor, factory.prebuildPool.Length);
                var pool2 = factory.prebuildPool;
                for (int i = 1; i < cur; i++)
                {
                    var pd = pool2[i];
                    if (pd.id != i) continue;
                    nTotal++;
                    if (pd.protoId <= 0) { nProtoBad++; continue; }
                    if (pd.isDestroyed) { nDestroyed++; continue; }
                    if (pd.itemRequired > 0) { nReqPos++; }
                    else if (pd.builderLaunched) { nReq0Launched++; }
                    else
                    {
                        nReq0Free++;
                        float dp = Vector3.Distance(pd.pos, player.position);
                        float dc = Vector3.Distance(pd.pos, cubePos);
                        if (dp < nearPD0) nearPD0 = dp;
                        if (dp < nearPD) { nearPD = dp; nearP = i; }
                        if (dc < nearCD) { nearCD = dc; nearC = i; }
                    }
                }
                sb.Append(",\"gh\":{\"total\":").Append(nTotal).Append(",\"free\":").Append(nReq0Free).Append(",\"launched\":").Append(nReq0Launched)
                  .Append(",\"reqPos\":").Append(nReqPos).Append(",\"destroyed\":").Append(nDestroyed).Append(",\"protoBad\":").Append(nProtoBad).Append('}');
                Func<int, string> pj = (int id) =>
                {
                    if (id <= 0 || id >= pool2.Length) return "null";
                    var pd = pool2[id];
                    if (pd.id != id) return "{\"oid\":" + id + ",\"valid\":false}";
                    return "{\"oid\":" + id + ",\"proto\":" + pd.protoId + ",\"req\":" + pd.itemRequired + ",\"bm\":" + pd.builderModuleId
                        + ",\"bv\":" + pd.builderValue.ToString("0.0") + ",\"bl\":" + (pd.builderLaunched ? "true" : "false")
                        + ",\"dP\":" + Vector3.Distance(pd.pos, player.position).ToString("0.0")
                        + ",\"dC\":" + Vector3.Distance(pd.pos, cubePos).ToString("0.0")
                        + ",\"pos\":[" + pd.pos.x.ToString("0.0") + "," + pd.pos.y.ToString("0.0") + "," + pd.pos.z.ToString("0.0") + "]}";
                };
                sb.Append(",\"nearP\":").Append(pj(nearP)).Append(",\"dP\":").Append(nearPD.ToString("0.0"));
                sb.Append(",\"nearC\":").Append(pj(nearC)).Append(",\"dC\":").Append(nearCD.ToString("0.0"));
                sb.Append(",\"cubeTgt\":").Append(pj(StrangeCubeAssist.BuildTargetId));
                sb.Append(",\"bt0\":").Append(cm.buildTargets != null && cm.buildTargets.Length > 0 ? pj(cm.buildTargets[0].objectId) : "null");
                sb.Append(",\"playerPos\":[").Append(player.position.x.ToString("0.0")).Append(',').Append(player.position.y.ToString("0.0")).Append(',').Append(player.position.z.ToString("0.0")).Append(']');
                sb.Append(",\"cubePos\":[").Append(cubePos.x.ToString("0.0")).Append(',').Append(cubePos.y.ToString("0.0")).Append(',').Append(cubePos.z.ToString("0.0")).Append(']');
                sb.Append(",\"cubeState\":\"").Append(cube != null ? Esc(cube.StateName) : "?").Append('"');
                sb.Append(",\"dMe\":").Append(Vector3.Distance(cubePos, player.position).ToString("0.0"));
                try
                {
                    var am = player.controller != null ? player.controller.actionMine : null;
                    if (am != null)
                    {
                        sb.Append(",\"am\":{\"type\":").Append((int)am.miningType).Append(",\"id\":").Append(am.miningId)
                          .Append(",\"tick\":").Append(am.miningTick).Append(",\"pct\":").Append(am.percent.ToString("0.000")).Append('}');
                    }
                    int mv = StrangeCubeAssist.MineVeinId;
                    if (mv > 0 && mv < factory.veinPool.Length && factory.veinPool[mv].id == mv)
                        sb.Append(",\"veinAmt\":").Append(factory.veinPool[mv].amount);
                    else
                        sb.Append(",\"veinAmt\":-1");
                    int mi = StrangeCubeAssist.MineItemId;
                    if (mi > 0) sb.Append(",\"packMine\":").Append(player.package.GetItemCount(mi));
                }
                catch (Exception) { }
                sb.Append(",\"lpTrans\":[").Append(GameMain.localPlanet != null && GameMain.localPlanet.gameObject != null ? GameMain.localPlanet.gameObject.transform.position.x.ToString("0.0") : "?").Append(',')
                  .Append(GameMain.localPlanet != null && GameMain.localPlanet.gameObject != null ? GameMain.localPlanet.gameObject.transform.position.y.ToString("0.0") : "?").Append(',')
                  .Append(GameMain.localPlanet != null && GameMain.localPlanet.gameObject != null ? GameMain.localPlanet.gameObject.transform.position.z.ToString("0.0") : "?").Append(']');
                // 背包里的建筑物品（前 6 种非零）
                sb.Append(",\"pack\":[");
                int pn = 0;
                try
                {
                    var pk = player.package;
                    for (int i = 0; i < pk.size && pn < 6; i++)
                    {
                        int iid = pk.grids[i].itemId; int cnt = pk.grids[i].count;
                        if (cnt > 0 && iid > 0 && ItemProto.constructableIdHash.Contains(iid))
                        {
                            if (pn > 0) sb.Append(',');
                            sb.Append("{\"id\":").Append(iid).Append(",\"n\":").Append(cnt).Append('}');
                            pn++;
                        }
                    }
                }
                catch (Exception) { }
                sb.Append(']');
                sb.Append(",\"assist\":").Append(StrangeCubeAssist.Snapshot());
                sb.Append('}');
                return sb.ToString();
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }

        /// <summary>方块当前建造悬停几何：方块与当前绿色虚影目标在切平面上的距离 tan 与径向差 radial（星球本地坐标）。
        /// 用于真实游戏断言：方块悬停于虚影旁 ~2m（tan≈2、radial≈小、不顶在正上方/建筑上）。</summary>
public static string PetAssistHoverInfo()
        {
            try
            {
                var factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                var cube = Cube;
                var lp = GameMain.localPlanet;
                if (factory == null || cube == null || lp == null || lp.gameObject == null)
                    return "{\"ok\":false,\"err\":\"no cube/planet\"}";
                Transform lpt = lp.gameObject.transform;
                Vector3 cubeLocal = lpt.InverseTransformPoint(cube.transform.position);
                int btId = StrangeCubeAssist.BuildTargetId;
                var sb = new StringBuilder(360);
                sb.Append("{\"ok\":true,\"cubeState\":\"").Append(Esc(cube.StateName)).Append('"');
                sb.Append(",\"btId\":").Append(btId);
                sb.Append(",\"buildArea\":").Append(GameMain.mainPlayer != null && GameMain.mainPlayer.mecha != null ? GameMain.mainPlayer.mecha.buildArea.ToString("0.0") : "-1");
                sb.Append(",\"cubeLocal\":[").Append(cubeLocal.x.ToString("0.00")).Append(',').Append(cubeLocal.y.ToString("0.00")).Append(',').Append(cubeLocal.z.ToString("0.00")).Append(']');
                sb.Append(",\"cubeAlt\":").Append(cubeLocal.magnitude.ToString("0.00"));
                sb.Append(",\"hasGhost\":false,\"tan\":-1,\"radial\":0,\"d3\":-1,\"ghostProto\":0,\"ghostReq\":0,\"ghostLaunch\":0,\"ghostBmid\":0");
                if (btId > 0 && factory.prebuildPool != null && btId < factory.prebuildPool.Length && btId < factory.prebuildCursor)
                {
                    PrebuildData pd = factory.prebuildPool[btId];
                    if (pd.id == btId)
                    {
                        Vector3 diff = pd.pos - cubeLocal;
                        Vector3 up = cubeLocal.sqrMagnitude > 1e-4f ? cubeLocal.normalized : Vector3.up;
                        float radial = Vector3.Dot(diff, up);
                        float tan = Mathf.Sqrt(Mathf.Max(0f, diff.sqrMagnitude - radial * radial));
                        sb.Append(",\"hasGhost\":true,\"tan\":").Append(tan.ToString("0.00"))
                          .Append(",\"radial\":").Append(radial.ToString("0.00"))
                          .Append(",\"d3\":").Append(diff.magnitude.ToString("0.00"))
                          .Append(",\"ghostProto\":").Append(pd.protoId)
                          .Append(",\"ghostReq\":").Append(pd.itemRequired)
                          .Append(",\"ghostLaunch\":").Append(pd.builderLaunched ? 1 : 0)
                          .Append(",\"ghostBmid\":").Append(pd.builderModuleId)
                          .Append(",\"ghostPos\":[").Append(pd.pos.x.ToString("0.00")).Append(',').Append(pd.pos.y.ToString("0.00")).Append(',').Append(pd.pos.z.ToString("0.00")).Append(']');
                    }
                }
                sb.Append('}');
                return sb.ToString();
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"err\":\"" + Esc(ex.Message) + "\"}";
            }
        }
    }
}
        #endregion
