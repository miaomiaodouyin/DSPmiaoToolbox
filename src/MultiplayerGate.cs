// MultiplayerGate.cs —— 联机安全门（v1.3.10）
// 语义：联机（Nebula 检测到活动会话）时，仅主机保留全部玩法功能（协助建造/采矿/战斗还击）；
//       非主机客户端只保留宠物视觉（跟随/动画/变色），不写任何游戏权威状态（工厂/矿脉/SpaceSector）。
// 检测：软反射 NebulaWorld 程序集（无硬依赖，未装 Nebula = 单机，一切照旧）；
//       活跃但无法判定主机身份时按客户端处理（宁可少干活，不可写脏数据）。
// 失效安全：任何反射异常 → 返回"单机"以外的保守值不会发生——异常时视为单机（保持旧行为），
//       但若已确认联机活跃而身份未知，则一律按客户端（功能关）。
using BepInEx.Configuration;
using System;
using System.Reflection;

namespace DSPBlueprintOffset
{
    internal static class MultiplayerGate
    {
        private static ConfigEntry<bool> _cfgGate;

        // 测试注入（仅仿真构建）：0=自动探测（默认），1=强制单机，2=强制主机，3=强制客户端
#if SIMHOOK
        internal static int TestForceMode;
#endif

        private static bool _mpActive;      // Nebula 会话活跃
        private static bool _hostKnown;     // 主机身份是否成功判定
        private static bool _isHost;
        private static bool _resolved;      // 类型解析是否已尝试
        private static PropertyInfo _piIsActive;
        private static PropertyInfo _piSession;
        private static PropertyInfo _piLocalPlayer;
        private static PropertyInfo _piIsHost;
        private static PropertyInfo _piIsMasterClient;
        private static float _nextCheck;    // Time.time，主线程调用
        private const float CheckInterval = 0.5f;

        internal static void Init(ConfigFile cfg)
        {
            _cfgGate = cfg.Bind("奇异方块/StrangeCube", "联机安全门", true,
                "联机（Nebula）时仅主机保留协助建造/采矿/战斗功能，其它玩家只显示宠物不写任何共享数据。检测失败时按客户端保守处理。关闭本项 = 联机也全功能（可能造成数据不同步，自担风险）。");
        }

        /// <summary>当前是否允许玩法功能（建造派遣/采矿/战斗）。调用方均在主线程。</summary>
        internal static bool FeaturesEnabled
        {
            get
            {
#if SIMHOOK
                if (TestForceMode == 1) return true;   // 强制单机
                if (TestForceMode == 2) return true;   // 强制主机
                if (TestForceMode == 3) return false;  // 强制客户端
#endif
                if (_cfgGate != null && !_cfgGate.Value) return true; // 用户显式关闭安全门
                Refresh();
                return !_mpActive || (_hostKnown && _isHost);
            }
        }

        /// <summary>状态串（诊断/测试/UI）：single / host / client。</summary>
        internal static string Status()
        {
#if SIMHOOK
            if (TestForceMode == 1) return "single";
            if (TestForceMode == 2) return "host";
            if (TestForceMode == 3) return "client";
#endif
            Refresh();
            if (!_mpActive) return "single";
            if (_hostKnown) return _isHost ? "host" : "client";
            return "client"; // 活跃但身份未知：保守按客户端
        }

        private static void Refresh()
        {
            if (_resolved && TimeNow() < _nextCheck) return;
            _nextCheck = TimeNow() + CheckInterval;
            ResolveTypes();
            try
            {
                if (_piIsActive == null) { _mpActive = false; _hostKnown = true; _isHost = true; return; }
                object activeVal = _piIsActive.GetValue(null);
                _mpActive = activeVal is bool b && b;
                if (!_mpActive) { _hostKnown = true; _isHost = true; return; }
                // 联机活跃：判主机身份
                _isHost = false; _hostKnown = false;
                if (_piSession != null)
                {
                    object session = _piSession.GetValue(null);
                    if (session != null && _piLocalPlayer != null)
                    {
                        object lp = _piLocalPlayer.GetValue(session);
                        if (lp != null)
                        {
                            if (_piIsHost != null && _piIsHost.GetValue(lp) is bool h) { _isHost = h; _hostKnown = true; }
                            else if (_piIsMasterClient != null && _piIsMasterClient.GetValue(lp) is bool m) { _isHost = m; _hostKnown = true; }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 探测异常：保持上次结论（上次未知且活跃 → 保守客户端）
            }
        }

        private static void ResolveTypes()
        {
            if (_resolved) return;
            _resolved = true;
            try
            {
                // NebulaWorld.Multiplayer.IsActive（静态）
                Assembly asm = FindAssembly("NebulaWorld") ?? FindAssembly("Nebula");
                if (asm == null) return;
                Type mpType = asm.GetType("NebulaWorld.Multiplayer");
                if (mpType == null) return;
                _piIsActive = FindProp(mpType, "IsActive", "Active");
                _piSession = FindProp(mpType, "Session");
                if (_piSession != null)
                {
                    Type sessionType = _piSession.PropertyType;
                    _piLocalPlayer = FindProp(sessionType, "LocalPlayer");
                    if (_piLocalPlayer != null)
                    {
                        Type lpType = _piLocalPlayer.PropertyType;
                        _piIsHost = FindProp(lpType, "IsHost", "IsMaster", "IsMasterClient", "IsServer");
                        _piIsMasterClient = FindProp(lpType, "IsMasterClient", "IsMaster", "IsHost");
                    }
                }
            }
            catch (Exception) { }
        }

        private static PropertyInfo FindProp(Type t, params string[] names)
        {
            if (t == null) return null;
            foreach (var n in names)
            {
                var p = t.GetProperty(n, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
                if (p != null) return p;
            }
            return null;
        }

        private static Assembly FindAssembly(params string[] names)
        {
            var loaded = AppDomain.CurrentDomain.GetAssemblies();
            foreach (var n in names)
            {
                foreach (var a in loaded)
                {
                    string an = a.GetName().Name;
                    if (string.Equals(an, n, StringComparison.OrdinalIgnoreCase)) return a;
                }
            }
            return null;
        }

        private static float TimeNow()
        {
            try { return UnityEngine.Time.time; }
            catch (Exception) { return 0f; }
        }
    }
}
