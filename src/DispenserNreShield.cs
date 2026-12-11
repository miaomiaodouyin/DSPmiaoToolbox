// ---------------------------------------------------------------------------
// DispenserNreShield.cs —— 补货器空引用护盾（3.6.19 新增）
//
// 背景（用户实际崩溃栈，游戏 0.10.35）：
//   SampleAndHoldSim 0.7.7 的并行运输 tick 前缀把 PlanetTransport.GameTick 搬到
//   GameLogic 工作线程上跑，其中 DispenserComponent.InternalTick 又被 Nebula
//   0.9.26.5 的联机转译器（DispenserComponent_Transpiler）改写，组合后在
//   InternalTick IL_00B2 处偶发 NullReferenceException，直接打死工作线程
//   （游戏报错弹窗、该帧物流逻辑中断）。
//
// 本模组不在这条链上做任何业务改动——只在「SampleAndHoldSim 与 Nebula 同时在场」时，
// 给 DispenserComponent.InternalTick 挂一个 Finalizer 兜底：
//   * 只吞 NullReferenceException：效果 = 跳过出事补货器的这一次 tick，线程不崩；
//   * 其它异常照常抛出（返回 false 重抛，不掩盖真正的 bug）；
//   * 节流写日志（首见必报，之后每 30 秒最多一条），方便把日志反馈给对应模组作者；
//   * cfg 可关（兼容护盾/补货器空引用护盾，默认开）。
// 没有这两个模组的用户：完全不挂补丁，行为与原版一致。
// ---------------------------------------------------------------------------
using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace DSPBlueprintOffset
{
    internal static class DispenserNreShield
    {
        private const string ShieldSection = "兼容护盾/Compatibility Shield";
        private const string ShieldKey = "补货器空引用护盾/Dispenser NRE Shield";

        private static ConfigEntry<bool> _enabled;
        private static int _hitCount;
        private static int _lastLogMs = int.MinValue;
        private const int LogCooldownMs = 30000;

        /// <summary>检测「SampleAndHoldSim + Nebula」组合是否在场（按程序集名，大小写不敏感）。</summary>
        private static bool ComboPresent()
        {
            bool sah = false, nebula = false;
            try
            {
                Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < all.Length; i++)
                {
                    string n;
                    try { n = all[i].GetName().Name; } catch { continue; }
                    if (string.IsNullOrEmpty(n)) continue;
                    if (!sah && n.IndexOf("SampleAndHold", StringComparison.OrdinalIgnoreCase) >= 0) sah = true;
                    if (!nebula && n.IndexOf("NebulaMultiplayerMod", StringComparison.OrdinalIgnoreCase) >= 0) nebula = true;
                    if (sah && nebula) return true;
                }
            }
            catch { }
            return sah && nebula;
        }

        /// <summary>Awake 里调用：组合在场且 cfg 开启时挂 Finalizer。任何失败都不影响主功能。</summary>
        internal static void TryInstall(Harmony harmony, ConfigFile cfg)
        {
            try
            {
                if (harmony == null) return;
                _enabled = cfg == null ? null : cfg.Bind(ShieldSection, ShieldKey, true,
                    "当同时安装 SampleAndHoldSim 与 Nebula 时，拦截补货器（DispenserComponent）tick 中的空引用崩溃：" +
                    "跳过出事补货器本次 tick 而不是打死物流工作线程。只吞 NullReferenceException，其它异常照常抛出。" +
                    "未装这两个模组时本护盾不挂任何补丁。");
                if (_enabled != null && !_enabled.Value)
                {
                    LogToolboxSafe("[护盾] 已在 cfg 中关闭（兼容护盾/补货器空引用护盾），未挂载。");
                    return;
                }
                if (!ComboPresent())
                {
                    LogToolboxSafe("[护盾] 未检测到 SampleAndHoldSim + Nebula 组合，不挂载补货器空引用护盾。");
                    return;
                }
                MethodInfo target = AccessTools.Method(typeof(DispenserComponent), "InternalTick");
                if (target == null)
                {
                    LogToolboxSafe("[护盾] 找不到 DispenserComponent.InternalTick，护盾未挂载。");
                    return;
                }
                MethodInfo fin = AccessTools.Method(typeof(DispenserNreShield), nameof(Finalizer));
                harmony.Patch(target, finalizer: new HarmonyMethod(fin));
                LogToolboxSafe("[护盾] 补货器空引用护盾已挂载：DispenserComponent.InternalTick 只吞 NRE（SampleAndHoldSim×Nebula 组合检测命中）。");
            }
            catch (Exception ex)
            {
                LogToolboxSafe("[护盾] 挂载失败（不影响其它功能）：" + ex);
            }
        }

        /// <summary>
        /// Finalizer：NRE → 吞掉（返回 true，该补货器本次 tick 跳过）；其它异常 → 返回 false 照常重抛。
        /// Harmony 对 bool 返回的 finalizer 约定：true = 异常已处理（不再上抛）。
        /// 崩溃发生在物流工作线程，这里全程不用 Unity 主线程 API，只用 Interlocked + Environment.TickCount。
        /// </summary>
        internal static bool Finalizer(Exception __exception)
        {
            if (__exception == null) return true;
            if (!(__exception is NullReferenceException)) return false;   // 其它异常不掩盖
            int n = System.Threading.Interlocked.Increment(ref _hitCount);
            int nowMs = Environment.TickCount;
            int prev = System.Threading.Interlocked.CompareExchange(ref _lastLogMs, 0, 0);
            if (n == 1 || nowMs < prev || nowMs - prev > LogCooldownMs)
            {
                System.Threading.Interlocked.Exchange(ref _lastLogMs, nowMs);
                LogToolboxSafe("[护盾] 已拦截补货器 tick 空引用 ×" + n + "（跳过该补货器本次 tick；SampleAndHoldSim×Nebula 组合已知问题，建议把日志反馈给对应模组作者）。");
            }
            return true;
        }

        private static void LogToolboxSafe(string msg)
        {
            try { BlueprintOffsetPlugin.LogToolbox(msg); } catch { }
        }
    }
}
