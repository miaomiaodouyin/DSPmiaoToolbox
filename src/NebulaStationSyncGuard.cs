// Nebula 联机守卫（4.7.3）：修复 Nebula StationUIInitialSyncRequestProcessor 的 storage 空引用。
// 触发场景：房主侧刚拆除/回收的站（stationComponent 非 null 但 storage==null），客户端请求 UI 初始同步 →
// Nebula 源码第 38~40 行 new int[storage.Length] 抛 NullReferenceException（v0.9.27 已核实，master 同样未修）。
// 守卫策略：prefix 里复刻 Nebula 的查找链，只拦截 storage==null 这一种 Nebula 漏判的情况，其余原样放行；
// 未装 Nebula / 类型找不到 / 未来 Nebula 自己修了（storage 判空后永不进入守卫分支）时本补丁零副作用。
using System;
using System.Reflection;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    public static class NebulaStationSyncGuard
    {
        private static bool _applied;

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;
            try
            {
                Type procType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    procType = asm.GetType("NebulaNetwork.PacketProcessors.Logistics.StationUIInitialSyncRequestProcessor", false);
                    if (procType != null) break;
                }
                if (procType == null) return; // 未装 Nebula：不挂
                var method = AccessTools.Method(procType, "ProcessPacket");
                if (method == null) return;
                var prefix = typeof(NebulaStationSyncGuard).GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static);
                harmony.Patch(method, prefix: new HarmonyMethod(prefix));
                LogToolboxInfoMsg("NebulaStationSyncGuard 已挂载（站点 UI 同步空引用守卫）");
            }
            catch (Exception ex)
            {
                LogToolboxWarning("NebulaStationSyncGuard 挂载失败（不影响其它功能）: " + ex.Message);
            }
        }

        // 返回 false = 跳过 Nebula 原方法。仅拦截原实现会 NRE 的 storage==null 情形。
        private static bool Prefix(object packet, ref bool __state)
        {
            __state = false;
            try
            {
                if (GameMain.data?.galaxy == null) return true; // 房主数据未就绪：交给原方法（其判空会处理）
                var planetId = (int)AccessTools.Field(packet.GetType(), "PlanetId").GetValue(packet);
                var stationId = (int)AccessTools.Field(packet.GetType(), "StationId").GetValue(packet);
                var stationPool = GameMain.data.galaxy.PlanetById(planetId)?.factory?.transport?.stationPool;
                var station = stationPool != null && stationId >= 0 && stationId < stationPool.Length ? stationPool[stationId] : null;
                if (station == null) return true; // Nebula 自己已判空，原样走原方法记警告
                if (station.storage != null) return true; // 正常站：放行
                __state = true;
                LogToolboxWarning($"NebulaStationSyncGuard: 拦截对已拆除站点的 UI 同步请求（planet {planetId}, station {stationId}），跳过以避免 Nebula NRE");
                return false; // storage==null：原方法必炸，吞掉
            }
            catch
            {
                return true; // 守卫自身出错时不越权，交还原方法
            }
        }

        private static void LogToolboxInfoMsg(string message) { BlueprintOffsetPlugin.LogToolbox(message); }
        private static void LogToolboxWarning(string message) { BlueprintOffsetPlugin.LogToolboxWarning(message); }
    }
}
