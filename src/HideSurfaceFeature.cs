using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 星球透视 + 地下建筑清理（原独立模组 DSPHideSurface 1.2.0 合并进工具箱）。
    ///
    /// 星球透视：按快捷键（默认 LeftControl + LeftShift + X）开关“星球透视”——隐藏星球的
    ///   1) 地表地形网格（PlanetSimulator.surfaceRenderer，"Surface" 分块）
    ///   2) 地基改造层（reformRenderer，"Terrain Reform"，可选）
    ///   3) 水面 / 大气层 / 云层（可选）
    /// 隐藏后可以直接看到/点到地表下面的矿脉、地基与建筑（透视时 Harmony Transpiler
    /// 把实体拾取射线从原版硬编码 480 延长到 6000，整星视角也能点击；关闭恢复原版）。
    /// 只切换渲染器显隐，不修改地形数据；地表碰撞器保持原样（可选禁用），玩家不会掉穿星球。
    ///
    /// 地下建筑清理：透视开启时【按住】地下清理快捷键（默认 LeftAlt + Y）左键点击屏幕 →
    ///   弹出原版确认框 → 确认后删除“地面以下”的全部建筑。
    ///   判定口径：地表高度（QueryModifiedHeight，含地基改造）− 实体半径 ≥ 判定深度。
    ///   判定层数默认 -2.1 层（即深度 2.1 × 1.333333 ≈ 2.8 米，原独立版默认 -1 层/1 米），
    ///   负数表示地面以下，可在工具箱「快捷键修改」页输入框调节。
    ///   删除走原版拆除管线 RemoveEntityWithComponents，自动清理传送带/分拣器/电力等引用。
    ///
    /// 若检测到独立版 DSPHideSurface 仍在运行（GUID dsphidesurface），本功能自动休眠，
    /// 避免双重快捷键与渲染器互相覆盖。
    /// </summary>
    internal static class HideSurfaceFeature
    {
        internal static ConfigEntry<string> XrayHotkey;        // 透视开关快捷键（字符串，UI 可改）
        internal static ConfigEntry<string> CleanHotkey;       // 地下清理按住键（字符串，UI 可改）
        internal static ConfigEntry<float> CleanLayers;        // 地下清理判定层数（负数 = 地面以下；默认 -2.1）
        internal static ConfigEntry<bool> ReturnItems;         // 删除时返还物品
        internal static ConfigEntry<bool> HideReform;          // 透视时隐藏地基改造层
        internal static ConfigEntry<bool> HideOcean;           // 透视时隐藏水面
        internal static ConfigEntry<bool> HideAtmosphere;      // 透视时隐藏大气层
        internal static ConfigEntry<bool> HideClouds;          // 透视时隐藏云层
        internal static ConfigEntry<bool> DisableColliders;    // 透视时禁用地表碰撞（实验性）

        internal static KeyCode xrayMain = KeyCode.X;
        internal static KeyCode[] xrayMods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };
        internal static KeyCode cleanMain = KeyCode.Y;
        internal static KeyCode[] cleanMods = new KeyCode[] { KeyCode.LeftAlt };

        private static bool _xray;                // 透视是否开启
        private static bool _applyRequested;      // 关闭透视后下一帧做一次恢复
        private static bool _sleep;               // 检测到独立版 DSPHideSurface 时休眠
        private static bool _sleepLogged;
        private static bool _logOnce;
        private static bool _errLogged;

        /// <summary>
        /// 被本功能禁用掉地表/水面碰撞器的行星 id（仅「透视时禁用地表碰撞」开启时写入）。
        /// 2.23.25 修复：关闭透视时必须把【所有被我们禁用过的行星】恢复——原先只恢复
        /// 当前所在行星，造访过 A→飞到 B→关透视，A 的碰撞永久失效（可穿地/掉出星球）。
        /// 只恢复自己动过的，不去碰游戏自身管理的远处行星碰撞器。
        /// </summary>
        private static readonly HashSet<int> ColliderDisabledPlanets = new HashSet<int>();

        /// <summary>本插件版本号（启动日志用）。</summary>
        internal static readonly string VersionText =
            typeof(HideSurfaceFeature).Assembly.GetName().Version.ToString(3);

        /// <summary>透视当前是否开启（供其它模块查询，例如生成埋地带子后想透视检查）。</summary>
        internal static bool XrayOn { get { return _xray; } }

        /// <summary>独立版 DSPHideSurface 在运行时为 true（本功能自动休眠）。</summary>
        internal static bool Asleep { get { return _sleep; } }

        /// <summary>绑定 cfg（由 BlueprintOffsetPlugin.Awake 调用，config = DSPBlueprintOffset.cfg）。</summary>
        internal static void Init(ConfigFile cfg)
        {
            try
            {
                _sleep = Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey("dsphidesurface");
            }
            catch { _sleep = false; }

            XrayHotkey = cfg.Bind("星球透视/HideSurface", "透视开关快捷键", "LeftControl + LeftShift + X",
                "开关“星球透视”（隐藏地表/地基/水面，可看到地下建筑与矿脉）。格式：键名用 KeyCode 枚举名、+ 分隔，例如 LeftControl + LeftShift + X。");
            CleanHotkey = cfg.Bind("星球透视/HideSurface", "地下清理快捷键（按住）", "LeftAlt + Y",
                "透视开启时按住该键并左键点击屏幕，弹出确认框删除地面以下的建筑。格式同上。");
            CleanLayers = cfg.Bind("星球透视/HideSurface", "地下清理判定层数", -2.1f,
                "目标层数（负数 = 地面以下，1 层 = 1.333333 米）：实体低于地基面超过该层数的绝对值才会被判定为地下建筑。" +
                "默认 -2.1 层（约 2.8 米，即原独立版 -1 层/1 米判定的加深版，避免误删贴地建筑）。" +
                "可在工具箱「快捷键修改」页输入框调节，也可改本 cfg。");
            ReturnItems = cfg.Bind("星球透视/HideSurface", "删除时返还物品", false,
                "开启后删除的建筑会返还到背包（原版拆除返还逻辑）；关闭则直接移除。");
            HideReform = cfg.Bind("星球透视/HideSurface", "隐藏地基改造层", true,
                "透视时是否隐藏 Terrain Reform 地基改造层（铺装的地基/平台）。");
            HideOcean = cfg.Bind("星球透视/HideSurface", "隐藏水面", true,
                "透视时是否隐藏海洋球水面（可看到海底地形）。");
            HideAtmosphere = cfg.Bind("星球透视/HideSurface", "隐藏大气层", false,
                "透视时是否同时隐藏大气光晕。");
            HideClouds = cfg.Bind("星球透视/HideSurface", "隐藏云层", false,
                "透视时是否同时隐藏云层（Nephogram 卫星云图层）。");
            DisableColliders = cfg.Bind("星球透视/HideSurface", "透视时禁用地表碰撞", false,
                "实验性：透视状态下同时禁用地表/水面碰撞器，可以飞进地表之下行走（小心掉到行星中心！）。");

            ParseHotkeys();
        }

        /// <summary>解析两条快捷键文本 → 主键/修饰键（解析失败回退默认，保证功能可用）。</summary>
        internal static void ParseHotkeys()
        {
            KeyCode main; KeyCode[] mods;
            if (XrayHotkey != null && DSPMiaoToolbox.HotkeyHub.TryParse(XrayHotkey.Value, out main, out mods))
            {
                xrayMain = main; xrayMods = mods ?? new KeyCode[0];
            }
            else
            {
                xrayMain = KeyCode.X; xrayMods = new KeyCode[] { KeyCode.LeftControl, KeyCode.LeftShift };
            }
            if (CleanHotkey != null && DSPMiaoToolbox.HotkeyHub.TryParse(CleanHotkey.Value, out main, out mods))
            {
                cleanMain = main; cleanMods = mods ?? new KeyCode[0];
            }
            else
            {
                cleanMain = KeyCode.Y; cleanMods = new KeyCode[] { KeyCode.LeftAlt };
            }
        }

        /// <summary>UI「快捷键修改」用：读快捷键原文。which: 0 = 透视开关，1 = 地下清理按住键。</summary>
        internal static string GetHotkeyText(int which)
        {
            try
            {
                if (which == 0) { return XrayHotkey != null ? XrayHotkey.Value : "LeftControl + LeftShift + X"; }
                return CleanHotkey != null ? CleanHotkey.Value : "LeftAlt + Y";
            }
            catch { return which == 0 ? "LeftControl + LeftShift + X" : "LeftAlt + Y"; }
        }

        /// <summary>UI「快捷键修改」用：写快捷键并立即生效、写盘。成功返回规范化文本。</summary>
        internal static string TrySetHotkey(int which, KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, modifiers);
                ConfigEntry<string> entry = which == 0 ? XrayHotkey : CleanHotkey;
                if (entry == null) { return null; }
                if (!string.Equals(entry.Value, text, StringComparison.Ordinal))
                {
                    entry.Value = text;
                    ParseHotkeys();
                    BuildFeatures.SaveQuiet();
                }
                return text;
            }
            catch { return null; }
        }

        /// <summary>判定深度（米）：层数为负，向下取 |层数| × 1.333333 米。</summary>
        private static float DepthMeters()
        {
            float layers = CleanLayers != null ? CleanLayers.Value : -2.1f;
            if (layers > -0.05f) { layers = -0.05f; }
            return -layers * BeltHeightInput.LayerMeters;
        }

        /// <summary>地下判定层数的展示文本（cfg 值；取不到时显示默认 -2.1）。</summary>
        private static string LayersDisplay()
        {
            try { return CleanLayers != null ? CleanLayers.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "-2.1"; }
            catch { return "-2.1"; }
        }

        /// <summary>每帧：透视开关 + 地下清理检测（由 BlueprintOffsetPlugin.Update 调用）。</summary>
        internal static void Tick()
        {
            if (_sleep)
            {
                if (!_sleepLogged)
                {
                    _sleepLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[星球透视] 检测到独立版 DSPHideSurface 已安装，工具箱内置功能自动休眠（二者留一即可）。");
                }
                return;
            }

            // 2.23.25 修复：退出到主菜单（GameMain.data 卸载）时自动复位透视状态。
            // _xray/XrayOn 原本只在 Toggle 写入、无场景重置——透视开着退主菜单再载入
            // 另一个存档，新星球开局就是"地表隐形 + 拾取射线 6000 + 地下清理武装"，
            // 玩家毫不知情。旧 galaxy 的对象随读档销毁，复位标志即可，无需恢复场景。
            try
            {
                if (GameMain.data == null && (_xray || Patch_HideSurfaceXray.XrayOn))
                {
                    _xray = false;
                    Patch_HideSurfaceXray.XrayOn = false;
                    _applyRequested = false;
                    ColliderDisabledPlanets.Clear();
                    BlueprintOffsetPlugin.LogToolbox("[星球透视] 已退出游戏会话，透视状态自动复位。");
                }
            }
            catch { }

            if (!_logOnce)
            {
                _logOnce = true;
                BlueprintOffsetPlugin.LogToolbox("[星球透视] 快捷键监听已启动 v" + VersionText +
                    "（透视=" + DSPMiaoToolbox.HotkeyHub.Format(xrayMain, xrayMods) + "，地下清理=按住 " + DSPMiaoToolbox.HotkeyHub.Format(cleanMain, cleanMods) +
                    " + 左键；判定层数 " + LayersDisplay() + "）");
            }

            try
            {
                // 透视开关（打字时不响应）；3.3.2 起顺序无关：主键/修饰键不分先后
                if (!VFInput.inputing && DSPMiaoToolbox.HotkeyHub.ComboPressed(xrayMain, xrayMods))
                {
                    Toggle();
                }
                // 地下清理：透视开启时按住快捷键 + 左键 → 确认框
                if (_xray)
                {
                    if (!Input.GetKey(cleanMain)) { return; }
                    bool cOk = true;
                    for (int i = 0; i < cleanMods.Length; i++) { if (!Input.GetKey(cleanMods[i])) { cOk = false; break; } }
                    if (!cOk) { return; }
                    if (!Input.GetMouseButtonDown(0)) { return; }
                    if (VFInput.onGUI) { return; }                    // 鼠标在游戏 UI 上时不触发
                    if (UIMessageBox.activeCount > 0) { return; }     // 已有弹窗，避免叠加
                    TryClean();
                }
            }
            catch (Exception e)
            {
                if (!_errLogged)
                {
                    _errLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[星球透视] 运行异常（仅报告一次）：" + e.Message);
                }
            }
        }

        /// <summary>LateUpdate：透视期间每帧自愈（新建模星球/改造重建立即隐藏），关闭后下一帧恢复（由插件 LateUpdate 调用）。</summary>
        internal static void LateTick()
        {
            if (_sleep) { return; }
            try
            {
                if (_applyRequested || _xray)
                {
                    _applyRequested = false;
                    ApplyAll();
                }
            }
            catch (Exception e)
            {
                if (!_errLogged)
                {
                    _errLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[星球透视] 应用异常（仅报告一次）：" + e.Message);
                }
            }
        }

        // ==================================================================
        // 开关与状态应用（移植自 DSPHideSurface.HideSurfacePlugin）
        // ==================================================================

        private static void Toggle()
        {
            if (GameMain.data == null || GameMain.data.galaxy == null)
            {
                Notify("进入游戏（加载存档）后才能使用星球透视");
                return;
            }

            _xray = !_xray;
            Patch_HideSurfaceXray.XrayOn = _xray;   // 同步给 Harmony 补丁：透视时延长拾取射线
            _applyRequested = true;                 // 关闭时下一帧立即恢复；开启时立即隐藏

            if (_xray)
            {
                Notify("星球透视：开（隐藏地表，可看到/点到地表下面的建筑）｜按 " + DSPMiaoToolbox.HotkeyHub.Format(xrayMain, xrayMods) + " 关闭");
            }
            else
            {
                Notify("星球透视：关（星球地表恢复显示）");
            }
        }

        private static void ApplyAll()
        {
            var galaxy = GameMain.data != null && GameMain.data.galaxy != null ? GameMain.data.galaxy : null;
            if (galaxy == null || galaxy.stars == null) { return; }
            for (int i = 0; i < galaxy.stars.Length; i++)
            {
                var star = galaxy.stars[i];
                if (star == null || star.planets == null) { continue; }
                for (int j = 0; j < star.planets.Length; j++)
                {
                    var planet = star.planets[j];
                    if (planet == null || planet.gameObject == null) { continue; }
                    ApplyPlanet(planet);
                }
            }
        }

        private static void ApplyPlanet(PlanetData planet)
        {
            PlanetSimulator sim = planet.gameObject.GetComponent<PlanetSimulator>();
            if (sim == null) { return; }

            // 1) 地表地形网格（"Surface" 分块，透视的核心目标）
            Renderer[] surface = sim.surfaceRenderer;
            if (surface != null)
            {
                bool want = !_xray;
                for (int k = 0; k < surface.Length; k++)
                {
                    var r = surface[k];
                    if (r != null && r.enabled != want) { r.enabled = want; }
                }
            }

            // 2) 地基改造层（"Terrain Reform"）
            if (sim.reformRenderer != null)
            {
                bool want = !_xray || !HideReform.Value;
                if (sim.reformRenderer.enabled != want) { sim.reformRenderer.enabled = want; }
            }

            // 3) 水面（"Ocean Sphere"）。恢复目标遵循游戏建模规则：无水材质则渲染器保持关闭
            if (sim.oceanCollider != null)
            {
                Renderer ocean = sim.oceanCollider.GetComponent<Renderer>();
                if (ocean != null)
                {
                    bool want = (!_xray || !HideOcean.Value) && planet.oceanMaterial != null;
                    if (ocean.enabled != want) { ocean.enabled = want; }
                }
            }

            // 4) 大气层（"Atmosphere" 原型球）
            if (sim.atmoTrans1 != null)
            {
                Renderer atmo = sim.atmoTrans1.GetComponent<Renderer>();
                if (atmo != null)
                {
                    bool want = !_xray || !HideAtmosphere.Value;
                    if (atmo.enabled != want) { atmo.enabled = want; }
                }
            }

            // 5) 云层（"Nephogram"，SetActive 整层开关，游戏不会自动再开）
            if (sim.cloudSimulator != null && sim.cloudSimulator.gameObject != null)
            {
                bool want = !_xray || !HideClouds.Value;
                if (sim.cloudSimulator.gameObject.activeSelf != want)
                {
                    sim.cloudSimulator.gameObject.SetActive(want);
                }
            }

            // 6) 进阶：透视时禁用地表/水面碰撞器（可穿行地下）
            bool disableColliders = _xray && DisableColliders.Value;
            Collider[] surfaceCols = sim.surfaceCollider;
            if (disableColliders)
            {
                if (surfaceCols != null)
                {
                    for (int k = 0; k < surfaceCols.Length; k++)
                    {
                        var c = surfaceCols[k];
                        if (c != null && c.enabled) { c.enabled = false; }
                    }
                }
                if (sim.oceanCollider != null && sim.oceanCollider.enabled) { sim.oceanCollider.enabled = false; }
                if (planet != null) { ColliderDisabledPlanets.Add(planet.id); }   // 记账：恢复时只动这些
            }
            else if (surfaceCols != null && planet != null && ColliderDisabledPlanets.Remove(planet.id))
            {
                // 恢复碰撞：只恢复【被本功能禁用过的行星】（2.23.25 修复，原实现只恢复
                // 当前所在行星，其余星球在关闭透视后碰撞永久失效）。
                for (int k = 0; k < surfaceCols.Length; k++)
                {
                    var c = surfaceCols[k];
                    if (c != null && !c.enabled) { c.enabled = true; }
                }
                if (sim.oceanCollider != null && !sim.oceanCollider.enabled) { sim.oceanCollider.enabled = true; }
            }
        }

        private static void Notify(string message)
        {
            BlueprintOffsetPlugin.LogToolbox("[星球透视] " + message);
            try { UIRealtimeTip.Popup(message, false, 0); } catch { }
        }

        // ==================================================================
        // 地下建筑清理（移植自 DSPHideSurface.UndergroundCleaner）
        // ==================================================================

        private static void TryClean()
        {
            if (GameMain.data == null || GameMain.localPlanet == null) { return; }
            PlanetFactory factory = GameMain.localPlanet.factory;
            if (factory == null) { return; }

            float depthMin = DepthMeters();
            string summary;
            List<int> ids = Scan(factory, GameMain.localPlanet, depthMin, out summary);
            if (ids.Count == 0)
            {
                Notify("当前行星未发现地面以下的建筑（判定 " + F4(CleanLayers != null ? CleanLayers.Value : -2.1f) + " 层，≥ " + F4(depthMin) + " 米）");
                return;
            }

            string message =
                "即将删除 " + GameMain.localPlanet.displayName + " 地面以下（判定 " +
                F4(CleanLayers != null ? CleanLayers.Value : -2.1f) + " 层及更深）的全部建筑：\n\n" +
                summary + "\n" +
                "共 " + ids.Count + " 个建筑，删除后无法恢复。\n\n是否继续？";

            UIMessageBox.Show(
                "删除地面以下建筑",
                message,
                "确认删除", "取消",
                UIMessageBox.WARNING,
                new UIMessageBox.Response(() => Execute(factory, ids)),
                new UIMessageBox.Response(() => { }));
        }

        private static List<int> Scan(PlanetFactory factory, PlanetData planet, float depthMin, out string summary)
        {
            var ids = new List<int>(64);
            var byProto = new Dictionary<short, int>();

            // 多线程扫描：entityPool 只读 + QueryModifiedHeight 纯数组查表（IL 验证 = PositionHash→indexMap→
            // vertices/heightData/GetModLevel，无主线程限定 API），各 id 完全独立，按 id 区间分块并行统计，
            // 块序合并保持 id 升序；任何异常整体回退串行重扫（结果以串行为准）。
            bool parallelDone = false;
            int cursor = factory.entityCursor;
            if (cursor >= 8192 && Environment.ProcessorCount > 1)
            {
                try
                {
                    int workers = Math.Min(8, Environment.ProcessorCount);
                    int chunk = (cursor - 1 + workers - 1) / workers;
                    var partIds = new List<int>[workers];
                    var partByProto = new Dictionary<short, int>[workers];
                    System.Threading.Tasks.Parallel.For(0, workers, w =>
                    {
                        var localIds = new List<int>(256);
                        var localBy = new Dictionary<short, int>();
                        int from = 1 + w * chunk;
                        int to = Math.Min(cursor, 1 + (w + 1) * chunk);
                        for (int id = from; id < to; id++)
                        {
                            EntityData e = factory.entityPool[id];
                            if (e.id == 0) { continue; }
                            Vector3 pos = e.pos;
                            float mag = pos.magnitude;
                            if (mag < 0.001f) { continue; }
                            float ground = planet.data.QueryModifiedHeight(pos / mag);   // 当前地表高度（含地基改造，与透视所见一致）
                            float depth = ground - mag;                          // >0 表示被埋在地下
                            if (depth < depthMin) { continue; }
                            localIds.Add(id);
                            if (!localBy.ContainsKey(e.protoId)) { localBy[e.protoId] = 0; }
                            localBy[e.protoId]++;
                        }
                        partIds[w] = localIds;
                        partByProto[w] = localBy;
                    });

                    for (int w = 0; w < workers; w++)
                    {
                        if (partIds[w] != null) { ids.AddRange(partIds[w]); }
                        if (partByProto[w] == null) { continue; }
                        foreach (KeyValuePair<short, int> kv in partByProto[w])
                        {
                            int c;
                            byProto.TryGetValue(kv.Key, out c);
                            byProto[kv.Key] = c + kv.Value;
                        }
                    }
                    parallelDone = true;
                }
                catch
                {
                    ids.Clear();
                    byProto.Clear();
                }
            }

            if (!parallelDone)
            {
                for (int id = 1; id < factory.entityCursor; id++)
                {
                    EntityData e = factory.entityPool[id];
                    if (e.id == 0) { continue; }
                    Vector3 pos = e.pos;
                    float mag = pos.magnitude;
                    if (mag < 0.001f) { continue; }
                    float ground = planet.data.QueryModifiedHeight(pos / mag);   // 当前地表高度（含地基改造，与透视所见一致）
                    float depth = ground - mag;                          // >0 表示被埋在地下
                    if (depth < depthMin) { continue; }
                    ids.Add(id);
                    if (!byProto.ContainsKey(e.protoId)) { byProto[e.protoId] = 0; }
                    byProto[e.protoId]++;
                }
            }

            var lines = new List<string>();
            int shown = 0;
            foreach (var kv in byProto)
            {
                if (shown >= 10) { break; }
                ItemProto proto = LDB.items.Select((int)kv.Key);
                string name = proto != null ? proto.name : ("Proto#" + kv.Key);
                lines.Add("  " + name + " ×" + kv.Value);
                shown++;
            }
            if (byProto.Count > shown) { lines.Add("  ……及其他 " + (byProto.Count - shown) + " 类"); }
            summary = string.Join("\n", lines.ToArray());
            return ids;
        }

        private static void Execute(PlanetFactory factory, List<int> ids)
        {
            // 2.23.25 修复：确认框不阻塞玩家操作——弹出后可能已经离开星球/退出读档。
            // factory 必须仍是"当前所在行星的工厂"，否则放弃执行（对已卸载工厂调
            // RemoveEntityWithComponents 会把刷新作用在未激活的渲染/物理组件上）。
            PlanetFactory current = null;
            try { current = GameMain.localPlanet != null ? GameMain.localPlanet.factory : null; } catch { }
            if (current == null || !ReferenceEquals(current, factory))
            {
                Notify("已取消删除：当前不在扫描时的行星上（确认前离开了该星球或重新读档）");
                return;
            }

            bool returnItems = ReturnItems != null && ReturnItems.Value;
            int ok = 0;
            foreach (int id in ids)
            {
                if (id <= 0 || id >= factory.entityCursor) { continue; }
                if (factory.entityPool[id].id == 0) { continue; }   // 可能已被连锁删除
                factory.RemoveEntityWithComponents(id, returnItems);
                ok++;
            }
            Notify("已删除地面以下建筑 " + ok + " 个（" + GameMain.localPlanet.displayName + "）");
        }

        private static string F4(float v)
        {
            return v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>Harmony Transpiler：透视开启时把 RaycastLogic.GameTick 的拾取射线 480 → 6000（移植自 XrayPatches）。</summary>
        [HarmonyPatch]
        internal static class Patch_HideSurfaceXray
        {
            internal static volatile bool XrayOn;
            internal const float XrayPickRayLength = 6000f;

            internal static float PickRayLength()
            {
                return XrayOn ? XrayPickRayLength : 480f;
            }

            [HarmonyPatch(typeof(RaycastLogic), nameof(RaycastLogic.GameTick))]
            [HarmonyTranspiler]
            private static IEnumerable<CodeInstruction> RaycastLogic_GameTick_Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var helper = AccessTools.Method(typeof(Patch_HideSurfaceXray), nameof(PickRayLength));
                bool patched = false;
                foreach (var ins in instructions)
                {
                    if (!patched && ins.opcode == OpCodes.Ldc_R4 && ins.operand is float f && f == 480f)
                    {
                        var ci = new CodeInstruction(OpCodes.Call, helper);
                        ci.blocks = ins.blocks;
                        foreach (var label in ins.labels) { ci.labels.Add(label); }
                        yield return ci;
                        patched = true;
                    }
                    else
                    {
                        yield return ins;
                    }
                }
                if (!patched)
                {
                    BlueprintOffsetPlugin.LogToolbox("[星球透视] RaycastLogic.GameTick 中未找到 ldc.r4 480，拾取射线延长补丁未生效（游戏版本可能已更新）。");
                }
                else
                {
                    BlueprintOffsetPlugin.LogToolbox("[星球透视] 拾取射线延长补丁应用成功（透视时 480 → 6000）。");
                }
            }
        }
    }
}
