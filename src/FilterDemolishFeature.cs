// ---------------------------------------------------------------------------
// FilterDemolishFeature.cs —— 筛选删除功能并入工具箱的宿主（原独立模组 FilterDemolish）
//   - 独立版 GUID com.lantu.filterdemolish 在则自动休眠（与 HideSurface/GiantMiner 同款）
//   - Init：绑定 7 个配置项（原 FdPlugin.Awake 的 cfg 段落）
//   - Tick：每帧驱动 FilterWindow.TickStatic（原 FdPlugin.Update，连续异常自动停用）
//   - Harmony 注册（FdPatches：UIBuildMenu 三个 Postfix）由 BlueprintOffsetPlugin.Awake 门控执行
//   - 代码文件（FdPatches/FdHover/FdRefundAggregator/DemolishEngine/FilterButtonController/
//     FilterWindow/UxPlanetWipe/SpriteGen）保持原类名原逻辑，仅命名空间并入 DSPBlueprintOffset；
//     UguiKit 复用工具箱版本（两份实现同源、方法签名完全一致）。
// ---------------------------------------------------------------------------
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using System;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 筛选删除（FilterDemolish）：拆除模式下的漏斗按钮 + 按类型批量拆除窗口。
    /// 若检测到独立版 FilterDemolish（GUID com.lantu.filterdemolish）仍在运行，本功能自动休眠。
    /// </summary>
    internal static class FilterDemolishFeature
    {
        private const string StandaloneGuid = "com.lantu.filterdemolish";

        private static bool _sleep;
        internal static bool Asleep { get { return _sleep; } }

        private static int _tickFails;
        private static bool _unloaded;

        /// <summary>绑定 cfg（由 BlueprintOffsetPlugin.Awake 调用，config = DSPBlueprintOffset.cfg）。</summary>
        internal static void Init(ConfigFile cfg)
        {
            try
            {
                _sleep = Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey(StandaloneGuid);
            }
            catch (Exception) { _sleep = false; }

            FdPlugin.CfgBatchPerFrame = cfg.Bind("筛选删除/FilterDemolish", "单帧最多拆除数", 1000,
                "拆除泵每帧最多执行的 DoDismantleObject 次数（安全上限，真正限速看时间预算）。");
            FdPlugin.CfgMsPerFrame = cfg.Bind("筛选删除/FilterDemolish", "拆除每帧耗时预算(ms)", 6f,
                "批量拆除阶段每帧允许消耗的毫秒数。到时即停，下一帧继续——保证不卡顿。宁可调大，卡顿调小。");
            FdPlugin.CfgParallelScan = cfg.Bind("筛选删除/FilterDemolish", "多线程扫描", true,
                "扫描当前星球建筑统计/收集拆除目标时使用多核并行（实体数 < 4096 自动退回串行）。");
            FdPlugin.CfgAggregateRefund = cfg.Bind("筛选删除/FilterDemolish", "聚合返还", true,
                "批量拆除时物资按类型合并入包（1000 次→几次），弹字也按类型汇总。物资 100% 返还，只省调用次数。" +
                "关闭后走原版逐对象返还路径。");
            FdPlugin.CfgTurbo = cfg.Bind("筛选删除/FilterDemolish", "极速模式", true,
                "批量拆除期间用大时间预算换速度——帧率会掉（可能明显卡顿），拆完自动恢复。" +
                "十万级建筑必备；少量拆除不受影响（预算用不满）。");
            FdPlugin.CfgTurboBudget = cfg.Bind("筛选删除/FilterDemolish", "极速每帧耗时预算(ms)", 45f,
                "极速模式下每帧允许用于拆除的毫秒数。45≈帧率降到20；追求极限可调到100+（接近幻灯片，但最快）。");
            FdPlugin.CfgTurboBatch = cfg.Bind("筛选删除/FilterDemolish", "极速单帧上限", 4000,
                "极速模式下每帧最多拆的建筑数（安全上限，真正限速看极速时间预算）。");

            if (_sleep)
            {
                BlueprintOffsetPlugin.LogToolbox("[筛选删除] 检测到独立版 FilterDemolish 已安装，工具箱内置功能自动休眠（二者留一即可）。");
            }
        }

        /// <summary>每帧驱动（由 BlueprintOffsetPlugin.Update 调用；原 FdPlugin.Update 逻辑）。</summary>
        internal static void Tick()
        {
            if (_sleep || _unloaded) return;
            try
            {
                FilterWindow.TickStatic();
                _tickFails = 0;
            }
            catch (Exception ex)
            {
                if (++_tickFails == 10)   // 连续失败升级为停用+报错一次，绝不每帧刷屏
                {
                    _unloaded = true;
                    BlueprintOffsetPlugin.LogToolboxWarning("[筛选删除] 插件每帧驱动连续异常，已自动停用：" + ex);
                }
            }
        }
    }

    /// <summary>
    /// 独立版插件入口（FdPlugin）并入工具箱后的兼容壳：
    /// 只保留静态配置容器与日志转发——原 Harmony 补丁/每帧驱动移入 FilterDemolishFeature。
    /// 这样 8 个移植文件里的 FdPlugin.Cfg*/Info/Warn/Error 调用点零改动。
    /// </summary>
    internal static class FdPlugin
    {
        internal static ConfigEntry<int> CfgBatchPerFrame;
        internal static ConfigEntry<float> CfgMsPerFrame;
        internal static ConfigEntry<bool> CfgParallelScan;
        internal static ConfigEntry<bool> CfgAggregateRefund;
        internal static ConfigEntry<bool> CfgTurbo;
        internal static ConfigEntry<float> CfgTurboBudget;
        internal static ConfigEntry<int> CfgTurboBatch;

        internal static void Info(string msg) { BlueprintOffsetPlugin.LogToolbox(msg); }
        internal static void Warn(string msg) { BlueprintOffsetPlugin.LogToolboxWarning(msg); }
        internal static void Error(string msg) { BlueprintOffsetPlugin.LogToolboxWarning(msg); }
    }
}
