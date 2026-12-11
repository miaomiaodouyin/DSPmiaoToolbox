using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 分拣器伸入（Inserter Advance）—— 拉爪子（分拣器）连接到建筑（非传送带）时，
    /// 按住快捷键使整个爪子（底座+臂+头）沿“从底座指向建筑”的方向向建筑滑动一段距离
    /// （默认 0.27 格，臂长不变），让爪子头充分伸进建筑的端口：
    ///   - 头与端口的连接视觉到位，不再停在建筑表面外；
    ///   - 碰撞判定随整体平移同步，便于贴近摆放。
    ///
    /// 实现：DeterminePreviews 后置。原版每帧都会用槽位姿态重算预览端点
    /// （bp.lpos / bp.lpos2），因此本后置每帧在新鲜数据上做一次整体平移即可，
    /// 不会累积偏移；松开快捷键后下一帧自动恢复原版位置。
    ///
    /// 连接数据（inputObjId/outputObjId 与槽位号）保持不变，仅位置整体平移，
    /// 蓝图保存后在原版游戏里粘贴时由 MatchInserter 按邻近槽位重新吸附，依然可用。
    /// </summary>
    internal static class InserterAdvance
    {
        internal static ConfigEntry<bool> Enable;
        internal static ConfigEntry<string> Hotkey;
        internal static ConfigEntry<float> Distance;
        private static ConfigEntry<bool> _hkMigrated337;   // v3.3.7 快捷键迁移标记（只跑一次，用户之后改回 LeftControl 不再打扰）

        private static KeyCode _mainKey = KeyCode.LeftAlt;             // v3.3.7：默认 = LeftAlt + LeftControl
        private static KeyCode[] _modKeys = new KeyCode[] { KeyCode.LeftControl };
        private static MethodInfo _isBeltM;
        private static bool _isBeltInit;

        /// <summary>功能总开关。</summary>
        internal static bool FeatureOn
        {
            get { return Enable != null && Enable.Value; }
        }

        /// <summary>功能开启且快捷键按住。</summary>
        internal static bool Active
        {
            get { return FeatureOn && KeyHeld(); }
        }

        internal static void Init(ConfigFile cfg)
        {
            Enable = cfg.Bind("分拣器伸入/InserterAdvance", "启用分拣器伸入", true,
                "开启后，拉爪子（分拣器）连接到建筑（非传送带）时按住快捷键：整个爪子（底座+臂+头）向建筑滑动" +
                "（默认 0.27 格，可改），头充分伸进建筑端口。松开快捷键恢复原版位置。" +
                "可在工具窗口「快捷键修改」页开关。");
            Hotkey = cfg.Bind("分拣器伸入/InserterAdvance", "快捷键", "LeftAlt + LeftControl",
                "按住该键时伸入生效。键名用 KeyCode 枚举名、+ 分隔，例如 LeftControl 或 LeftAlt + LeftControl。修改后立即生效。" +
                "v3.3.7 起默认改为 LeftAlt + LeftControl：裸 LeftControl 会与官方“Ctrl+C 复制设置/Ctrl+V 粘贴”起手键重叠" +
                "（按 Ctrl+C 时模组会误判为伸入激活），红线要求不碰官方默认快捷键。");
            // v3.3.7 红线整改：老配置里还是旧默认值“LeftControl”的，一次性迁移到新默认
            //（迁移只跑一次：之后用户若刻意改回 LeftControl 也不再被覆盖）
            _hkMigrated337 = cfg.Bind("分拣器伸入/InserterAdvance", "快捷键已迁移3.3.7", false,
                "内部使用：记录 v3.3.7 快捷键默认值迁移是否已执行，请勿手动修改。");
            if (!_hkMigrated337.Value)
            {
                if (Hotkey.Value == "LeftControl")
                {
                    Hotkey.Value = "LeftAlt + LeftControl";
                }
                _hkMigrated337.Value = true;
            }
            Distance = cfg.Bind("分拣器伸入/InserterAdvance", "伸入距离（格）", 0.27f,
                "整体向建筑滑动的距离，单位：格（1 格 = 1 米，与分拣器 1/2/3 级臂长同单位）。" +
                "正值 = 向建筑伸入（头伸进模型）；负值 = 反向退出；0 = 关闭效果。");
            Hotkey.SettingChanged += OnHotkeyChanged;
            ParseHotkey();
        }

        private static void OnHotkeyChanged(object sender, EventArgs e)
        {
            ParseHotkey();
        }

        /// <summary>解析快捷键（非法时退回默认 LeftAlt + LeftControl）。</summary>
        internal static void ParseHotkey()
        {
            if (DSPMiaoToolbox.HotkeyHub.TryParse(Hotkey != null ? Hotkey.Value : null, out var main, out var mods))
            {
                _mainKey = main;
                _modKeys = mods ?? new KeyCode[0];
            }
            else
            {
                _mainKey = KeyCode.LeftAlt;    // v3.3.7：默认/fallback 不再是裸 LeftControl（官方 Ctrl+C/V 起手键）
                _modKeys = new KeyCode[] { KeyCode.LeftControl };
            }
        }

        private static bool KeyHeld()
        {
            try
            {
                if (!Input.GetKey(_mainKey)) { return false; }
                for (int i = 0; i < _modKeys.Length; i++)
                {
                    if (!Input.GetKey(_modKeys[i])) { return false; }
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 双端缩进（建筑↔建筑直连）：以传入的 lpos/lpos2（端口槽位坐标）为基准，两端沿爪臂轴向
        /// 各自向外推 ind 格——头伸进 output 建筑模型、尾伸进 input 建筑模型——并按原版
        /// “建筑↔建筑”合法上限收敛：总长 ≤ 7.35（原版 TooFar=7.5 留余量）、跨格数 ≤ 3.7
        /// （原版 TooFar=3.799 留余量）。
        /// 跨格数收敛用线性求解：先量基准跨格数 seg0 与满缩进跨格数 S，解出 seg=3.7 对应的
        /// 缩进量；基准本身就超限（seg0 ≥ 3.7）时不施加（基础跨度已非法，缩进只会更糟）。
        /// 幂等：每次都以传入基准位重算，重复调用不会累积外推（蓝图粘贴每帧重算端口位后调用）。
        /// 返回实际缩进量；无法施加时返回 -1（基准位保持不变）。
        /// </summary>
        internal static float ApplyBothEndIndent(BuildPreview bp, PlanetGrid mainGrid, float ind)
        {
            Vector3 axis = bp.lpos2 - bp.lpos;
            float l0 = axis.magnitude;
            if (l0 < 0.001f) { return -1f; }
            Vector3 dirOut = axis / l0;   // 指向 output（头）建筑
            ind = Mathf.Min(ind, (7.35f - l0) * 0.5f);
            if (ind <= 0.02f) { return -1f; }
            if (mainGrid != null)
            {
                try
                {
                    Vector3 mid = (bp.lpos + bp.lpos2) * 0.5f;
                    float seg0 = mainGrid.CalcSegmentsAcross(mid, bp.lpos, bp.lpos2);
                    if (seg0 > 3.7f) { return -1f; }   // 基础跨度已超上限：不缩进（不把非法跨度变得更糟）
                    float sFull = mainGrid.CalcSegmentsAcross(mid, bp.lpos - dirOut * ind, bp.lpos2 + dirOut * ind);
                    if (sFull > 3.7f)
                    {
                        // 跨格数随缩进近似线性增长：解 seg(ind)=3.7
                        float denom = sFull - seg0;
                        if (denom <= 0.0001f) { return -1f; }
                        ind = ind * (3.7f - seg0) / denom;
                        if (ind <= 0.02f) { return -1f; }
                    }
                }
                catch
                {
                    // 网格计算异常时按长度上限 alone 收敛（上面已处理）
                }
            }
            bp.lpos -= dirOut * ind;
            bp.lpos2 += dirOut * ind;
            return ind;
        }

        private static Func<BuildTool, int, bool> _isBeltDelegate;   // 缓存的开放实例委托（避免每帧 Invoke 的 object[] 分配与装箱）

        private static void InitIsBelt()
        {
            if (_isBeltInit) { return; }
            _isBeltInit = true;
            try
            {
                _isBeltM = AccessTools.Method(typeof(BuildTool), "ObjectIsBelt");
                if (_isBeltM != null)
                {
                    _isBeltDelegate = (Func<BuildTool, int, bool>)Delegate.CreateDelegate(
                        typeof(Func<BuildTool, int, bool>), _isBeltM);
                }
            }
            catch { }
        }

        internal static bool IsBelt(BuildTool tool, int objId)
        {
            try
            {
                InitIsBelt();
                return _isBeltDelegate != null && objId > 0 && _isBeltDelegate(tool, objId);
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// 分拣器伸入：DeterminePreviews 后置 —— 原版每帧用槽位姿态重算预览端点后，
    /// 若功能开启且快捷键按住，把整个爪子沿“从底座指向建筑”的方向整体平移。
    /// 平移后 CheckBuildConditions 会基于新端点重新做距离/碰撞判定（位置与碰撞一次生效）。
    /// </summary>
    [HarmonyPatch(typeof(BuildTool_Inserter), "DeterminePreviews")]
    internal static class Patch_InserterAdvance
    {        [HarmonyPostfix]
        public static void Postfix(BuildTool_Inserter __instance)
        {
            try
            {
                if (!InserterAdvance.Active) { return; }
                List<BuildPreview> bps = __instance.buildPreviews;
                if (bps == null || bps.Count != 1) { return; }
                BuildPreview bp = bps[0];
                if (bp == null) { return; }

                float off = InserterAdvance.Distance != null ? InserterAdvance.Distance.Value : 0.27f;
                if (Mathf.Abs(off) < 1e-4f) { return; }   // 0 = 关闭效果；负值 = 反向（退出）

                // 整体平移：把连接到建筑（非传送带）的那一端记为“建筑方向”，
                // 整个爪子沿“从底座指向建筑”的方向前进 off，臂长保持不变。
                bool inB = bp.inputObjId > 0 && !InserterAdvance.IsBelt(__instance, bp.inputObjId);
                bool outB = bp.outputObjId > 0 && !InserterAdvance.IsBelt(__instance, bp.outputObjId);

                // ★ 两端都连建筑（建筑↔建筑直连）：整爪平移会相互抵消（旧版因此失效）。
                //   改为两端各自向所属建筑缩进 0.4 格——头伸进 output 建筑模型、尾伸进 input
                //   建筑模型，长度/跨格数按原版判定上限收敛（见 ApplyBothEndIndent）。
                if (inB && outB)
                {
                    PlanetGrid mainGrid = null;
                    try { mainGrid = __instance.actionBuild.planetAux.mainGrid; } catch { }
                    InserterAdvance.ApplyBothEndIndent(bp, mainGrid, 0.4f);
                    return;
                }

                Vector3 shift = Vector3.zero;
                int n = 0;
                if (outB)
                {
                    Vector3 d = bp.lpos2 - bp.lpos;
                    if (d.sqrMagnitude > 1e-8f) { shift += d.normalized; n++; }
                }
                if (inB)
                {
                    Vector3 d = bp.lpos - bp.lpos2;
                    if (d.sqrMagnitude > 1e-8f) { shift += d.normalized; n++; }
                }
                if (n == 0) { return; }
                shift = shift / n;
                if (shift.sqrMagnitude < 1e-8f) { return; }
                shift = shift.normalized * off;
                bp.lpos += shift;
                bp.lpos2 += shift;
            }
            catch
            {
                // 不允许影响建造流程
            }
        }
    }

    /// <summary>
    /// 蓝图粘贴缩进保持：游戏蓝图对分拣器只存“端口槽位引用”，粘贴时两端按槽位重算，
    /// 双端缩进会丢失。本后置在粘贴检查完成后，对所有已匹配到建筑端口的分拣器：
    /// 以匹配槽位坐标为基准重算两端 → 施加双端 0.4 缩进（ApplyBothEndIndent，按原版
    /// 上限收敛、幂等）→ 清除因缩进残留的“太近”判定。粘贴成功且缩进效果保留。
    /// </summary>
    [HarmonyPatch(typeof(BuildTool_BlueprintPaste), "CheckBuildConditions")]
    internal static class Patch_InserterPasteFix
    {
        private static void Postfix(BuildTool_BlueprintPaste __instance, ref bool __result)
        {
            try
            {
                if (!InserterAdvance.FeatureOn) { return; }
                PlanetFactory factory = __instance.factory;
                if (factory == null || factory.entityPool == null) { return; }
                var pool = __instance.bpPool;
                if (pool == null) { return; }
                int cursor = __instance.bpCursor;
                if (cursor > pool.Length) { cursor = pool.Length; }

                PlanetGrid mainGrid = null;
                try { mainGrid = __instance.actionBuild.planetAux.mainGrid; } catch { }

                bool anyFixed = false;
                for (int i = 0; i < cursor; i++)
                {
                    BuildPreview bp = pool[i];
                    if (bp == null || bp.desc == null || !bp.desc.isInserter) { continue; }
                    if (bp.inputObjId <= 0 || bp.outputObjId <= 0) { continue; }
                    if (bp.inputFromSlot < 0 || bp.outputToSlot < 0) { continue; }

                    EntityData eIn = factory.entityPool[bp.inputObjId];
                    EntityData eOut = factory.entityPool[bp.outputObjId];
                    if (eIn.id != bp.inputObjId || eOut.id != bp.outputObjId) { continue; }
                    if (eIn.modelIndex < 0 || eOut.modelIndex < 0) { continue; }
                    if (eIn.modelIndex >= PlanetFactory.PrefabDescByModelIndex.Length ||
                        eOut.modelIndex >= PlanetFactory.PrefabDescByModelIndex.Length) { continue; }
                    PrefabDesc descIn = PlanetFactory.PrefabDescByModelIndex[eIn.modelIndex];
                    PrefabDesc descOut = PlanetFactory.PrefabDescByModelIndex[eOut.modelIndex];
                    if (descIn == null || descOut == null || descIn.slotPoses == null || descOut.slotPoses == null) { continue; }
                    if (bp.inputFromSlot >= descIn.slotPoses.Length || bp.outputToSlot >= descOut.slotPoses.Length) { continue; }

                    // 1) 以匹配端口的槽位坐标为基准重算两端（幂等：每帧基准一致，重复调用不会累积外推）
                    Pose pin = __instance.GetObjectPose(bp.inputObjId);
                    Pose pout = __instance.GetObjectPose(bp.outputObjId);
                    Pose sIn = descIn.slotPoses[bp.inputFromSlot];
                    Pose sOut = descOut.slotPoses[bp.outputToSlot];
                    bp.lpos = pin.position + pin.rotation * sIn.position;
                    bp.lrot = pin.rotation * sIn.rotation;
                    bp.lpos2 = pout.position + pout.rotation * sOut.position;
                    bp.lrot2 = pout.rotation * sOut.rotation;

                    // 2) 施加双端缩进（按原版上限收敛）。原版检查在本方法内部已对“重算前的端口
                    //    坐标”通过；缩进在检查之后施加，因此不会触发任何红字。
                    float applied = InserterAdvance.ApplyBothEndIndent(bp, mainGrid, 0.4f);

                    // 3) 若本帧仍残留“太近”判定（例如槽位重算前被其它逻辑标记），缩进后几何
                    //    已合法，予以清除
                    if (applied > 0f && bp.condition == EBuildCondition.TooClose)
                    {
                        bp.condition = EBuildCondition.Ok;
                        anyFixed = true;
                    }
                }

                if (anyFixed)
                {
                    // 所有预览都无其它错误时才整体放行。
                    // 【0.10.35 IL 核验】原版 CheckBuildConditions 返回 false 的唯一路径是
                    // "某预览 condition==NeedConn 且 output.condition != NotEnoughItem"——
                    // 此时必有 condition != Ok 的预览，allOk 必为 false。因此当前版本
                    // __result = true 不可达（无害死代码）；保留它是为了在未来游戏版本
                    // 若出现"因 TooClose 返回 false"的路径时修复仍能生效，且 allOk 门
                    // 保证绝不会把"尚有其它错误的蓝图"误放行。
                    bool allOk = true;
                    for (int i = 0; i < cursor; i++)
                    {
                        BuildPreview bp = pool[i];
                        if (bp != null && bp.condition != EBuildCondition.Ok) { allOk = false; break; }
                    }
                    if (allOk) { __result = true; }
                }
            }
            catch
            {
                // 不允许影响粘贴流程
            }
        }
    }
}
