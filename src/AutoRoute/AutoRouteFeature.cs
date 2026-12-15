// 自动航路（DSPAutoRoute 合并版）：配置 + 开关入口。
// 逻辑本身在 AutoRouteLogic（逻辑线程，由 GalacticTransport.GameTick 后缀驱动）与
// AutoRoutePatches（两条 Harmony 补丁）；界面在 AutoRouteUi（工具箱第 5 页签）。
// 合并版刻意不带任何快捷键、不带独立浮窗：入口只有工具箱页签上的两个按钮与两个开关。
using System;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>自动航路配置与状态门面（主线程写入，逻辑线程读镜像）。</summary>
    internal static class AutoRouteFeature
    {
        /// <summary>独立版 DSPAutoRoute 的 GUID：同时装了独立版就让位（避免两份逻辑各自增删航路）。</summary>
        internal const string StandaloneGuid = "com.miao.dspautoroute";

        internal const int MinMult = 1;
        internal const int MaxMult = 10;

        private static ConfigFile _cfg;
        private static ConfigEntry<bool> _auto;
        private static ConfigEntry<bool> _ignore;
        private static ConfigEntry<int> _mult;
        private static ConfigEntry<int> _queue;

        /// <summary>检测到独立版并已让位（不挂补丁、不跑逻辑，界面上给出提示）。</summary>
        internal static bool StandalonePresent;
        /// <summary>Init 是否成功（挂补丁前判断）。</summary>
        internal static bool Ready;

        internal static bool AutoEnabled { get { return _auto != null && _auto.Value; } }
        internal static bool IgnoreCollectors { get { return _ignore == null || _ignore.Value; } }
        internal static int Mult
        {
            get { return Mathf.Clamp(_mult != null ? _mult.Value : 1, MinMult, MaxMult); }
        }
        /// <summary>最近优先队列长度：每个（需求,物品）保留前 N 个最近供应星球的航路（1=只最近，保持旧行为）。</summary>
        internal static int NearestQueueLen
        {
            get { return Mathf.Clamp(_queue != null ? _queue.Value : 1, 1, 5); }
        }

        internal static void Init(ConfigFile cfg)
        {
            _cfg = cfg;
            StandalonePresent = DetectStandalone();

            _auto = cfg.Bind("自动航路/AutoRoute", "自动配发",
                false, "自动配发：开启后每 30 秒按当前供需自动增删星际航路（默认关）。只增删本功能自己创建的 [auto] 航路，玩家手动航路一律不动。");
            _ignore = cfg.Bind("自动航路/AutoRoute", "忽略气态采集站",
                true, "忽略气态/轨道采集站：自动配发不把它们当供应源（默认开）。注意它只是不当供应源，不等于不去气态拿货。");
            _mult = cfg.Bind("自动航路/AutoRoute", "轮询倍率",
                1, "物流塔轮询间隔倍率：1 = 原生，越大调度越慢越省 CPU（1~10）。只放慢派船轮询，不改航线本身。");
            _queue = cfg.Bind("自动航路/AutoRoute", "最近优先队列",
                1, "最近优先队列长度（1~5）：每个需求按距离升序保留前 N 个最近供应星球的航路，最近的在队首。1=只连最近（旧行为）；>1=最近的几个供应都连， nearest 缺货时由次近补上。大存档自动并行计算距离。");

            SyncMirrors();
            Ready = true;

            if (StandalonePresent)
                Log("检测到独立版 DSPAutoRoute（" + StandaloneGuid + "），本页签只做只读展示，不挂补丁。");
            else
                Log("已加载：自动=" + AutoEnabled + " 忽略采集站=" + IgnoreCollectors + " 倍率=" + Mult);
        }

        /// <summary>把配置写进逻辑线程可见的静态镜像（逻辑线程每 tick 只读这些字段）。</summary>
        internal static void SyncMirrors()
        {
            AutoRouteLogic.AutoEnabled = AutoEnabled;
            AutoRouteLogic.IgnoreCollectors = IgnoreCollectors;
            AutoRouteLogic.NearestQueueLen = NearestQueueLen;
            AutoRoutePatches.DispatchMult = Mult;
        }

        internal static void SetAuto(bool v)
        {
            if (_auto != null && _auto.Value != v) { _auto.Value = v; Save(); }
            AutoRouteLogic.AutoEnabled = v;
            // 打开自动时立刻跑一次，别让玩家等满一个周期（1800 tick）
            if (v && !StandalonePresent) AutoRouteLogic.RequestManual();
        }

        /// <summary>忽略气态采集站开关。切换后立刻重算一次——否则要等下一个自动周期（最长 30 秒）
        /// 才看得到航路增减，玩家会以为开关没反应。</summary>
        internal static void SetIgnoreCollectors(bool v)
        {
            if (_ignore != null && _ignore.Value != v) { _ignore.Value = v; Save(); }
            AutoRouteLogic.IgnoreCollectors = v;
            if (!StandalonePresent) AutoRouteLogic.RequestManual();
        }

        internal static void SetMult(int v)
        {
            v = Mathf.Clamp(v, MinMult, MaxMult);
            if (_mult != null && _mult.Value != v) { _mult.Value = v; Save(); }
            AutoRoutePatches.DispatchMult = v;
        }

        /// <summary>最近优先队列长度。切换后立刻重算一次（缓存按队列长度失效）。</summary>
        internal static void SetNearestQueueLen(int v)
        {
            v = Mathf.Clamp(v, 1, 5);
            if (_queue != null && _queue.Value != v) { _queue.Value = v; Save(); }
            AutoRouteLogic.NearestQueueLen = v;
            if (!StandalonePresent) AutoRouteLogic.RequestManual();
        }

        /// <summary>一键恢复官方默认（兜底）：倍率=1、自动关、忽略采集站回默认开，
        /// 并在逻辑线程清除本功能创建的全部 [auto] 航路（玩家手动航路不受影响）。</summary>
        internal static void RestoreDefaults()
        {
            SetMult(1);
            SetAuto(false);
            SetIgnoreCollectors(true);
            SyncMirrors();
            AutoRouteLogic.RequestRestore();
            Log("已请求恢复官方默认（清除全部 [auto] 航路）");
        }

        private static void Save()
        {
            if (_cfg == null) return;
            try { _cfg.Save(); } catch (Exception ex) { Log("保存配置异常：" + ex.Message); }
        }

        private static bool DetectStandalone()
        {
            try
            {
                foreach (System.Collections.Generic.KeyValuePair<string, BepInEx.PluginInfo> kv in Chainloader.PluginInfos)
                {
                    if (kv.Key == null) continue;
                    if (kv.Key.Equals(StandaloneGuid, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch { }
            return false;
        }

        internal static void Log(string msg)
        {
            try { BlueprintOffsetPlugin.LogToolbox("[自动航路] " + msg); } catch { }
        }
    }
}