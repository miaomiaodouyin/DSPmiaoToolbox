using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;
using DSPBlueprintOffset; // UguiHost/UguiKit 为 internal，需同程序集 + 命名空间引用

namespace HoverCoord
{
    /// <summary>
    /// HoverCoord - shows the latitude/longitude and blueprint-style grid coordinates
    /// (X/Y in grid cells, Z in height layers) of the building under the mouse cursor,
    /// plus the model size (length/width/height) and the nearest-building distances.
    ///
    /// Author: 妙妙在路上 (抖音 @妙妙在路上)
    ///
    /// v1.8.2 notes (基于 v1.8.1 的算法状态):
    ///   - 恢复 v1.8.1 的碰撞盒边缘距离算法（ObbDistance，60 单位内的角点-表面最小距离）;
    ///   - "碰撞" → "模型体积"，"最近建筑" → "最近模型碰撞距离"；
    ///   - 最近建筑只保留边缘数据，中心距离不再显示；
    ///   - 保留高塔「最小间距 + 最近同类中心」数据。
    /// v1.8.3 notes:
    ///   - 移除提示框中的经纬度行；
    ///   - "最近模型碰撞距离 边缘" → "最近模型碰撞距离"。
    /// v1.8.4 notes:
    ///   - 新增配置文件 BepInEx/config/dsh.hovercoord.cfg：可修改快捷键与默认开关状态；
    ///   - 默认状态改为【默认关闭】。
    /// v1.8.5 notes:
    ///   - 补回风力涡轮机的独立高塔分类与专属最小间距（10.5 单位 = 8.3534格）。
    /// v1.8.7 notes（诊断版）:
    ///   - 悬停建筑时向 BepInEx 日志输出碰撞盒原始数据（[debug] 行），用于核对边缘距离。
    /// v1.8.8 notes（正式版）:
    ///   - 移除 [debug] 诊断日志；边缘距离算法维持 1.8.7 验证过的水平分量口径
    ///     （实测 0.6505格，与实际 0.655 一致）。
    /// v1.8.9 notes:
    ///   - 修复边缘距离多开一次平方根的 bug：bestEdge 本身已是距离，
    ///     之前又 Mathf.Sqrt 了一次，导致显示 0.7195 而非 0.6505。
    /// v1.9.0 notes:
    ///   - 边缘距离改为"面向面间隙"：沿两模型中心连线，减去两碰撞盒在该方向的投影宽度。
    ///     修正角点采样法在相邻建筑存在微小朝向差（星球曲率约 0.5°）时低估间隙的问题。
    /// v1.9.1 notes:
    ///   - 恢复经纬度显示；
    ///   - 计算算法完整恢复到 v1.8.1 原版（ObbDistance 角点-表面 3D 距离，
    ///     无水平修正、无面向面投影、无多余开方）；
    ///   - 保留当前显示文本（当前模型体积 / 最近模型碰撞距离）与高塔数据。
    /// v1.9.2 notes:
    ///   - 传送带与分拣器（爪子）不再参与最近模型碰撞距离探测，建筑之间只考虑建筑；
    ///   - 传送带与爪子的模型体积显示不受影响。
    /// v1.9.3 notes:
    ///   - 「最近模型碰撞距离」分轴显示：分别显示 X轴 与 Y轴 方向上的
    ///     碰撞盒表面间隙（沿该轴的中心距减去双方碰撞盒在该轴的宽度）。
    /// v1.9.4 notes:
    ///   - 修复分轴间隙全部显示 0.0000 的问题：垂直方向对齐的建筑
    ///     （如正北方向的邻居）会把另一轴的间隙错误地清零；
    ///     现在每个轴只统计位于该方向延长带内的建筑（横向投影与本体重叠），
    ///     该方向没有正对建筑时显示「无」。
    /// v1.10.1 notes:
    ///   - 分轴间隙改为精确线性计算：把对方锚点位置变换到自身建筑坐标系
    ///     （x = 经度向，z = 纬度向），消除球面弧长近似与建筑高度差带来的
    ///     厘米级偏差；对任意朝向（含 45° 旋转碰撞盒）的邻居均精确。
    /// v1.10.2 notes:
    ///   - 修复 v1.10.1 的算法错误：之前用"建筑锚点"距离减去"碰撞盒"半宽，
    ///     而碰撞盒中心相对锚点有约 2 厘米偏移（两栋朝向不同的建筑之间不抵消），
    ///     导致对齐后仍有残差。现在全部使用碰撞盒中心与碰撞盒坐标系。
    /// v1.10.3 notes:
    ///   - 距离算法确定为：**建筑锚点中心距 + 碰撞盒投影宽度**（即 v1.10.1 的线性算法）。
    ///     X 实测 0.6246格（3 格间距）与引擎数据一致；
    ///     v1.10.2 的"碰撞盒中心"版本会因盒中心 1.6 米高度偏移 + 相邻格子 1.5° 朝向差，
    ///     在 Y 轴多算 3~4 厘米（0.7191 vs 正确 0.6892），已回退。
    ///   - 对齐后仍显示约 0.014 格的原因：可见模型比碰撞盒宽约 1.8 厘米，
    ///     按模型贴住对齐时碰撞盒确实还差 0.018 米——这是模型与碰撞盒的固有差，不是计算误差。
    /// v1.10.4 notes:
    ///   - 试用模型包围盒宽度（已回退：desc.mesh.bounds 对电弧熔炉只有 2.0×1.0 米，
    ///     不是整栋模型，导致数值严重偏大）。
    /// v1.10.5 notes:
    ///   - 回退到 v1.10.3 的口径：锚点中心距 + 碰撞盒投影宽度
    ///     （X 轴 3 格间距 = 0.6246格，与用户确认的参考值一致）。
    /// v1.10.6 notes:
    ///   - 改为**纯网格口径**：中心距 = 网格格数差 × 本纬度圈格宽（名义半径 realRadius），
    ///     再减碰撞盒宽度；数值与手算一致，不受地形高度影响。
    /// v1.10.7 notes:
    ///   - X/Y 轴距离统一扣除 0.005 格冗余量（0.6923 → 0.6873），最低显示 0.0000。
    /// v1.10.8 notes:
    ///   - 修复大型建筑（如量子化工厂 6.5格宽）探测失效全部显示 0.0000 的问题：
    ///     同行带 / 同列带判定改用**自身半宽**，只统计中心点确实在本体行带内、
    ///     真正正对的建筑，不再被斜对角邻居的投影重叠把间隙截断成 0。
    /// v1.10.11 notes:
    ///   - 行带 / 列带判定改回**双方半宽之和**（大型建筑的正列邻居能正确计入）；
    ///   - 碰撞盒重叠时显示**负值**（如 -0.30格 表示两碰撞盒重叠），不再粗暴截成 0.0000；
    ///   - 移除全部 [dbg] 诊断日志。
    /// </summary>
    [BepInPlugin(Guid, "HoverCoord", "1.10.11")]
    public class HoverCoordPlugin : BaseUnityPlugin
    {
        public const string Guid = "dsh.hovercoord";

        /// <summary>合并版（DSPMiaoToolbox）：本插件实例，供「快捷键设置」UI 读写快捷键。</summary>
        internal static HoverCoordPlugin Instance;

        private const float LayerHeight = 1.3333333f;
        private const float GroundOffset = 0.2f;
        private const float DetectInterval = 0.75f;
        private const float RebuildInterval = 0.1f;
        /// <summary>显示冗余量：X/Y 轴距离统一减去该值（格）。</summary>
        private const float OutputMargin = 0.005f;

        private bool active;

        private ConfigEntry<KeyboardShortcut> hotkeyConfig;
        private ConfigEntry<bool> startEnabledConfig;

        private static readonly StringBuilder builder = new StringBuilder(256);
        private static readonly Dictionary<int, string> nameCache = new Dictionary<int, string>(64);
        /// <summary>4.2.72：上一次观测到的游戏语言 LCID（用于语言切换即清空缓存；int.MinValue = 尚未初始化）。</summary>
        private static int _lastLangLcid = int.MinValue;

        private HoverCoordRenderer renderer;

        /// <summary>合并版（DSPMiaoToolbox）：UGUI 渲染层读取当前 IMGUI 渲染器的可见性与文本。</summary>
        internal HoverCoordRenderer RendererForUgui { get { return renderer; } }

        private PlanetData lastPlanet;
        private EntityData lastEntity;
        private bool visible;

        private float nextDetectTime;
        private float lastBuildTime;

        private bool toastActive;
        private float toastUntil;
        private bool errorLogged;

        private void Awake()
        {
            Instance = this;
            DSPBlueprintOffset.UguiHost.OnFontRebuilt(OnSharedFontRebuilt);   // 共享字体重建时重建 IMGUI 样式
            hotkeyConfig = Config.Bind(
                "General",
                "开关快捷键",
                new KeyboardShortcut(KeyCode.K, KeyCode.LeftControl, KeyCode.LeftShift),
                "切换指针坐标显示的快捷键（格式：主键+修饰键，如 K+LeftControl+LeftShift）");
            startEnabledConfig = Config.Bind(
                "General",
                "默认开启",
                false,
                "游戏启动后指针坐标显示是否默认开启（当前默认关闭）");

            active = startEnabledConfig.Value;

            renderer = CreateRenderer();
            renderer.Hide();

            var logGate = DSPBlueprintOffset.BlueprintOffsetPlugin.CfgEnableLog;
            if (logGate != null && logGate.Value)
                Logger.LogInfo("HoverCoord " + (Info != null && Info.Metadata != null ? Info.Metadata.Version.ToString() : "1.10.11") + " loaded. Author: 妙妙在路上 (抖音@妙妙在路上)");
        }

        private HoverCoordRenderer CreateRenderer()
        {
            GameObject go = new GameObject("HoverCoordRenderer");
            go.transform.SetParent(transform, false);
            return go.AddComponent<HoverCoordRenderer>();
        }

        /// <summary>UguiHost 共享字体重建广播：丢弃渲染器的 IMGUI 样式缓存，下次绘制用新字体重建。</summary>
        private static void OnSharedFontRebuilt()
        {
            // 4.2.72：语言切换走的就是字体重建主路径（BlueprintOffsetPlugin.OnGameLanguageChanged → RebuildFontAndTexts），
            // 这里同步清空名称/建筑缓存，保证切换语言后提示文本立刻按新语言重建（不依赖外部文件挂接）。
            ClearNameCache();
            HoverCoordPlugin self = Instance;
            if (self == null || self.renderer == null) return;
            self.renderer.ResetFontCache();
        }

        /// <summary>
        /// 4.2.72：每帧比较 Localization.CurrentLanguageLCID（单次 int 比较，无分配），
        /// 变化即清空名称/建筑缓存——字体重建未被触发时（如字体文件未变）也能兜住。
        /// </summary>
        private static void CheckLanguageChanged()
        {
            int lcid;
            try { lcid = Localization.CurrentLanguageLCID; }
            catch { return; }
            if (lcid == _lastLangLcid) return;
            if (_lastLangLcid != int.MinValue) ClearNameCache();
            _lastLangLcid = lcid;
        }

        // ---------------- 合并版（DSPMiaoToolbox）：快捷键统一设置入口 ----------------

        /// <summary>当前开关快捷键文本（合并版「快捷键设置」UI 读取用）。</summary>
        internal string GetHotkeyText()
        {
            try { return hotkeyConfig != null ? hotkeyConfig.Value.ToString() : "K + LeftControl + LeftShift"; }
            catch { return "K + LeftControl + LeftShift"; }
        }

        /// <summary>
        /// 修改开关快捷键并写回 dsh.hovercoord.cfg。注意：本 BepInEx 版本的插件 Config
        /// 是 SaveOnConfigSet=false，赋值后必须显式 Config.Save() 才落盘；
        /// Update 里每帧读 hotkeyConfig.Value，赋值后立即生效。
        /// 成功返回规范化文本，失败返回 null。
        /// </summary>
        internal string TrySetHotkey(KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                if (hotkeyConfig == null) { return null; }
                hotkeyConfig.Value = new KeyboardShortcut(main, modifiers ?? new KeyCode[0]);
                try { Config.Save(); } catch { }   // Config 为 SaveOnConfigSet=false，必须显式保存
                return hotkeyConfig.Value.ToString();
            }
            catch { return null; }
        }

        // 顺序无关触发（3.3.2）：KeyboardShortcut 拆成 主键+修饰键 后走 HotkeyHub 统一状态机；
        // 配置值只在变化时重新拆解（KeyboardShortcut.Equals 按值比较）
        private KeyboardShortcut _lastKs = KeyboardShortcut.Empty;
        private KeyCode _ksMain = KeyCode.None;
        private KeyCode[] _ksMods = new KeyCode[0];

        private bool HotkeyPressedOrderFree()
        {
            try
            {
                KeyboardShortcut k = hotkeyConfig.Value;
                if (k.MainKey == KeyCode.None) { return false; }
                if (!k.Equals(_lastKs))
                {
                    _lastKs = k;
                    _ksMain = k.MainKey;
                    List<KeyCode> ms = new List<KeyCode>();
                    IEnumerable<KeyCode> src = k.Modifiers;
                    if (src != null) { foreach (KeyCode m in src) { ms.Add(m); } }
                    _ksMods = ms.ToArray();
                }
                return DSPMiaoToolbox.HotkeyHub.ComboPressed(_ksMain, _ksMods);
            }
            catch { return false; }
        }

        private void Update()
        {
            // 4.2.72：语言切换检测放在最前（不受打字/关闭状态影响），变化即失效名称与建筑缓存
            CheckLanguageChanged();

            // 游戏文本框打字期间不响应开关热键（与合并版其余热键路径的守卫对齐）
            if (VFInput.inputing) { return; }

            if (renderer == null)
            {
                renderer = CreateRenderer();
                renderer.Hide();
                visible = false;
            }

            if (HotkeyPressedOrderFree())
            {
                active = !active;
                ShowToast(DSPBlueprintOffset.L10n.T(active ? "指针坐标：开" : "指针坐标：关",
                    active ? "Pointer coords: ON" : "Pointer coords: OFF"));
                nextDetectTime = 0f;
            }

            if (toastActive)
            {
                if (Time.unscaledTime < toastUntil) return;

                toastActive = false;
                HideTip();
                nextDetectTime = 0f;
            }

            if (!active)
            {
                if (visible) HideTip();
                return;
            }

            if (Time.unscaledTime >= nextDetectTime)
            {
                nextDetectTime = Time.unscaledTime + DetectInterval;
                try
                {
                    UpdateHover();
                }
                catch (Exception e)
                {
                    HideTip();
                    if (!errorLogged)
                    {
                        errorLogged = true;
                        Logger.LogWarning("HoverCoord: " + e);
                    }
                }
            }
        }

        private void UpdateHover()
        {
            if (!Application.isFocused || VFInput.onGUI || VFInput.inFullscreenGUI || !VFInput.inScreen ||
                GameMain.instance == null || GameMain.isPaused || !GameMain.isRunning)
            {
                HideTip();
                return;
            }

            PlanetData planet = GameMain.localPlanet;
            if (planet == null || !planet.factoryLoaded)
            {
                HideTip();
                return;
            }

            PlanetPhysics physics = planet.physics;
            if (physics == null)
            {
                HideTip();
                return;
            }

            RaycastLogic raycast = physics.raycastLogic;
            if (raycast == null || !raycast.castSucceed)
            {
                HideTip();
                return;
            }

            EntityData entity = raycast.castEntity;
            if (entity.id <= 0)
            {
                HideTip();
                return;
            }

            // 同一建筑悬停期间也允许周期性重建（仅由下方 RebuildInterval 节流）：
            // 之前“entity.pos 未变就提前返回”会让周期刷新永远轮不到 —— 悬停不动时
            // 周边“最近碰撞距离/最近同类中心”一直显示旧值（含一直“无”）。
            // 2.23.25：巨型工厂（数万实体）上重建要全量遍历 entityPool，0.1s 一次的
            // 开销可观——按工厂规模自适应拉长周期（大厂 0.5s 一次，小厂维持跟手刷新）。
            float rebuildInterval = RebuildInterval;
            try
            {
                PlanetFactory hoverFactory = planet != null ? planet.factory : null;
                if (hoverFactory != null && hoverFactory.entityCursor > 15000) { rebuildInterval = 0.5f; }
            }
            catch { }
            if (visible && Time.unscaledTime - lastBuildTime < rebuildInterval)
            {
                return;
            }

            if (!BuildTip(planet, entity))
            {
                HideTip();
                return;
            }

            lastBuildTime = Time.unscaledTime;
            lastPlanet = planet;
            lastEntity = entity;
        }

        private bool BuildTip(PlanetData planet, EntityData entity)
        {
            Vector3 pos = entity.pos;
            float radius = pos.magnitude;
            if (radius < 0.001f) return false;

            Vector3 dir = pos / radius;

            int segment = 200;
            PlanetAuxData aux = planet.aux;
            if (aux != null && aux.mainGrid != null && aux.mainGrid.segment > 0)
            {
                segment = aux.mainGrid.segment;
            }

            float latitudeRad = BlueprintUtils.GetLatitudeRad(dir);
            float longitudeRad = BlueprintUtils.GetLongitudeRad(dir);
            float latitudeGrid = BlueprintUtils.GetLatitudeGridIdx(dir, segment);
            float longitudeGrid = BlueprintUtils.GetLongitudeGridIdx(dir, segment);
            float layer = (radius - planet.realRadius - GroundOffset) / LayerHeight;
            float cellSize = 2f * Mathf.PI * planet.realRadius / (segment * 5f);

            Vector3 boxSize;
            bool hasSize = TryGetCollisionSize(entity, out boxSize);

            string name = GetItemName(entity.protoId);
            // 4.2.72：分类改由 protoId + PrefabDesc 判定（语言无关），name 只用于提示文本显示
            string towerCategory = GetTowerCategory(entity.protoId, GetPrefabDesc(entity));
            float towerSpacingUnits = 0f;
            if (towerCategory != null)
            {
                TryGetTowerSpacing(name, entity, towerCategory, out towerSpacingUnits);
            }

            builder.Length = 0;
            if (!string.IsNullOrEmpty(name)) builder.Append(name);
            builder.Append(" #").Append(entity.id).Append('\n');
            // 悬停读数标签：中文游戏显示中文，其它语言显示英文
            bool zh = DSPBlueprintOffset.L10n.IsChinese;
            builder.Append(zh ? "经度 " : "Lng ").Append(F4(longitudeRad * Mathf.Rad2Deg)).Append("°");
            builder.Append(zh ? "    纬度 " : "    Lat ").Append(F4(latitudeRad * Mathf.Rad2Deg)).Append("°\n");
            builder.Append("X ").Append(F4(longitudeGrid));
            builder.Append("    Y ").Append(F4(latitudeGrid));
            builder.Append("    Z ").Append(F4(layer));
            if (hasSize)
            {
                builder.Append('\n');
                builder.Append(zh ? "当前模型体积 长 " : "Model size L ").Append(F4(boxSize.z / cellSize)).Append(zh ? "格" : "");
                builder.Append(zh ? "    宽 " : "    W ").Append(F4(boxSize.x / cellSize)).Append(zh ? "格" : "");
                builder.Append(zh ? "    高 " : "    H ").Append(F4(boxSize.y / LayerHeight)).Append(zh ? "层" : "");
            }

            NearbyScanResult scan = ScanNearby(planet, entity, longitudeGrid, latitudeGrid, segment, cellSize, towerCategory);
            if (scan.hasGapX || scan.hasGapZ)
            {
                builder.Append('\n').Append(zh ? "最近模型碰撞距离 " : "Nearest collider dist ");
                builder.Append(zh ? "X轴 " : "X-axis ").Append(scan.hasGapX ? F4(scan.gapXCells) + (zh ? "格" : "") : (zh ? "无" : "n/a"));
                builder.Append(zh ? "    Y轴 " : "    Y-axis ").Append(scan.hasGapZ ? F4(scan.gapZCells) + (zh ? "格" : "") : (zh ? "无" : "n/a"));
            }

            if (towerCategory != null)
            {
                builder.Append('\n').Append(towerCategory).Append(zh ? " 最小间距 " : " min spacing ").Append(F4(towerSpacingUnits / cellSize)).Append(zh ? "格" : "");
                if (scan.hasSameTower)
                {
                    builder.Append(zh ? "    最近同类中心 " : "    nearest same-type ").Append(F4(scan.towerCenterCells)).Append(zh ? "格" : "");
                    if (scan.towerCenterCells < towerSpacingUnits / cellSize)
                    {
                        builder.Append(zh ? " (相隔太近)" : " (too close)");
                    }
                }
            }

            ShowTip(builder.ToString());
            return true;
        }

        private static bool TryGetCollisionSize(EntityData entity, out Vector3 size)
        {
            size = Vector3.zero;

            PrefabDesc desc = GetPrefabDesc(entity);
            if (desc == null) return false;

            if (desc.buildCollider.ext != Vector3.zero)
            {
                size = desc.buildCollider.ext * 2f;
                return size.sqrMagnitude > 0f;
            }

            if (desc.mesh != null)
            {
                size = desc.mesh.bounds.size;
                if (size.sqrMagnitude > 0f) return true;
            }

            if (desc.meshes != null)
            {
                bool any = false;
                Bounds bounds = default(Bounds);
                for (int i = 0; i < desc.meshes.Length; i++)
                {
                    Mesh mesh = desc.meshes[i];
                    if (mesh == null) continue;
                    if (!any)
                    {
                        bounds = mesh.bounds;
                        any = true;
                    }
                    else
                    {
                        bounds.Encapsulate(mesh.bounds);
                    }
                }

                if (any)
                {
                    size = bounds.size;
                    return size.sqrMagnitude > 0f;
                }
            }

            if (desc.roughWidth > 0f)
            {
                size = new Vector3(desc.roughWidth, Mathf.Max(1f, desc.roughHeight), desc.roughWidth);
                return true;
            }

            return false;
        }

        private static PrefabDesc GetPrefabDesc(EntityData entity)
        {
            PrefabDesc[] descs = PlanetFactory.PrefabDescByModelIndex;
            int modelIndex = entity.modelIndex;
            if (descs == null || modelIndex < 0 || modelIndex >= descs.Length) return null;
            return descs[modelIndex];
        }

        private struct NearbyScanResult
        {
            public bool anyNearby;
            public bool hasGapX;
            public float gapXCells;
            public bool hasGapZ;
            public float gapZCells;
            public bool hasSameTower;
            public float towerCenterCells;
        }

        private struct CachedBuilding
        {
            public Vector3 pos;
            public int protoId;
            public float lonGrid;
            public float latGrid;
            public string towerCategory;
        }

        private static PlanetData cachedScanPlanet;
        private static readonly Dictionary<int, CachedBuilding> buildingCache = new Dictionary<int, CachedBuilding>(4096);

        /// <summary>
        /// 归一化的水平方向向量。
        /// </summary>
        private static Vector3 HorizontalDir(Vector3 v)
        {
            v.y = 0f;
            float len = v.magnitude;
            return len < 1e-5f ? Vector3.zero : v / len;
        }

        private static CachedBuilding GetCachedBuilding(PlanetData planet, EntityData entity, int segment)
        {
            if (!ReferenceEquals(cachedScanPlanet, planet))
            {
                buildingCache.Clear();
                cachedScanPlanet = planet;
            }

            CachedBuilding cached;
            if (buildingCache.TryGetValue(entity.id, out cached) &&
                cached.protoId == entity.protoId && cached.pos == entity.pos)
            {
                return cached;
            }

            cached = new CachedBuilding();
            cached.pos = entity.pos;
            cached.protoId = entity.protoId;
            Vector3 dir = entity.pos.sqrMagnitude > 0f ? entity.pos.normalized : Vector3.zero;
            cached.lonGrid = BlueprintUtils.GetLongitudeGridIdx(dir, segment);
            cached.latGrid = BlueprintUtils.GetLatitudeGridIdx(dir, segment);
            // 4.2.72：与 BuildTip 同一套语言无关判定（protoId + PrefabDesc，不再依赖本地化名称）
            cached.towerCategory = GetTowerCategory(entity.protoId, GetPrefabDesc(entity));
            buildingCache[entity.id] = cached;
            return cached;
        }

        /// <summary>
        /// 传送带（2001-2003）与分拣器/爪子（2011-2013）不参与最近距离探测。
        /// </summary>
        private static bool IsBeltOrSorter(int protoId)
        {
            return (protoId >= 2001 && protoId <= 2003) || (protoId >= 2011 && protoId <= 2013);
        }

        /// <summary>
        /// 分轴最近距离（**纯网格口径**，与手算一致）：
        ///   中心距 = 网格格数差 × 本纬度圈格宽（名义半径 realRadius，不含地形高度）；
        ///   X 轴间隙 = |经度格差| × 经度格宽 − 双方碰撞盒经度向宽度，再除以名义格宽换算成格；
        ///   Y 轴间隙 = |纬度格差| × 纬度格宽 − 双方碰撞盒纬度向宽度，再除以名义格宽。
        ///   只统计同一行带 / 同列带内正对的建筑。
        /// </summary>
        private static NearbyScanResult ScanNearby(PlanetData planet, EntityData entity,
                                                   float selfLonGrid, float selfLatGrid,
                                                   int segment, float cellSize, string towerCategory)
        {
            NearbyScanResult result = default(NearbyScanResult);

            PlanetFactory factory = planet.factory;
            if (factory == null) return result;

            EntityData[] pool = factory.entityPool;
            if (pool == null) return result;

            int cursor = factory.entityCursor;
            if (cursor > pool.Length) cursor = pool.Length;

            Vector3 selfDir = entity.pos.sqrMagnitude > 0f ? entity.pos.normalized : Vector3.zero;
            float cosLat = Mathf.Sqrt(Mathf.Max(0f, 1f - selfDir.y * selfDir.y));
            int lonCount = BlueprintUtils.GetLongitudeSegmentCount(selfDir, segment);
            if (lonCount <= 0) lonCount = segment;

            // 本纬度圈经度格宽（米）与纬度格宽（米），使用名义半径 realRadius
            float cellXm = cellSize * ((float)segment / lonCount) * cosLat;
            float cellYm = cellSize;

            // 自身两个水平轴方向（经度向 / 纬度向）
            Vector3 axisX = HorizontalDir(entity.rot * Vector3.right);
            Vector3 axisZ = HorizontalDir(entity.rot * Vector3.forward);

            // 自身碰撞盒半宽（经度向 / 纬度向）
            Vector3 extA = Vector3.zero;
            PrefabDesc descA = GetPrefabDesc(entity);
            if (descA != null) extA = descA.buildCollider.ext;

            float bestGapX = float.MaxValue;
            float bestGapZ = float.MaxValue;
            float bestTowerSqr = float.MaxValue;
            bool anyNearby = false;

            for (int i = 1; i < cursor; i++)
            {
                EntityData other = pool[i];
                if (other.id <= 0 || other.id == entity.id) continue;
                if (IsBeltOrSorter(other.protoId)) continue; // 传送带与爪子不参与最近距离探测

                Vector3 delta = other.pos - entity.pos;
                float distanceSqr = delta.sqrMagnitude;
                if (distanceSqr > 3600f) continue; // 只统计 60 单位内的近邻

                anyNearby = true;

                CachedBuilding cached = GetCachedBuilding(planet, other, segment);
                // 经度格号基于 Atan2 ∈ (-π,π]，在行星缝合经线两侧会从 +N 跳到 -N
                // （赤道 ±lonCount*2.5）。差值先做环绕归一，否则跨线邻居的 X 间隙
                // 会被算成 ~999.8 格的荒谬值、甚至漏报真实的同列邻居。
                float dLon = cached.lonGrid - selfLonGrid;
                float lonHalfSpan = lonCount * 1.25f;
                if (dLon > lonHalfSpan) { dLon -= lonCount * 2.5f; }
                else if (dLon < -lonHalfSpan) { dLon += lonCount * 2.5f; }
                float dXcells = Mathf.Abs(dLon);
                float dYcells = Mathf.Abs(cached.latGrid - selfLatGrid);

                // 对方碰撞盒半宽（经度向 / 纬度向）
                Vector3 extB = Vector3.zero;
                PrefabDesc descB = GetPrefabDesc(other);
                if (descB != null) extB = descB.buildCollider.ext;

                Vector3 ax2 = HorizontalDir(other.rot * Vector3.right);
                Vector3 az2 = HorizontalDir(other.rot * Vector3.forward);
                float otherHalfX = extB.x * Mathf.Abs(Vector3.Dot(ax2, axisX))
                                 + extB.z * Mathf.Abs(Vector3.Dot(az2, axisX));
                float otherHalfZ = extB.x * Mathf.Abs(Vector3.Dot(ax2, axisZ))
                                 + extB.z * Mathf.Abs(Vector3.Dot(az2, axisZ));

                // X 轴：中心点在"双方半深之和"行带内的建筑（同行正对，含大型建筑的斜列邻居）
                bool inBandX = dYcells * cellYm <= extA.z + otherHalfZ;
                float rawGapX = dXcells * cellXm - extA.x - otherHalfX;
                if (inBandX)
                {
                    // v1.10.11：不再截断为 0，保留负值（表示碰撞盒重叠量）
                    if (rawGapX < bestGapX) bestGapX = rawGapX;
                }

                // Y 轴：中心点在"双方半宽之和"列带内的建筑（同列正对）
                bool inBandY = dXcells * cellXm <= extA.x + otherHalfX;
                float rawGapY = dYcells * cellYm - extA.z - otherHalfZ;
                if (inBandY)
                {
                    if (rawGapY < bestGapZ) bestGapZ = rawGapY;
                }

                // v1.10.11 已移除诊断输出

                if (towerCategory == null) continue;

                if (cached.towerCategory != towerCategory) continue;

                if (distanceSqr < bestTowerSqr) bestTowerSqr = distanceSqr;
            }

            result.anyNearby = anyNearby;
            if (bestGapX != float.MaxValue)
            {
                result.hasGapX = true;
                // v1.10.11：可显示负值（碰撞盒重叠），并统一扣除 0.005 格冗余量
                result.gapXCells = bestGapX / cellSize - OutputMargin;
            }
            if (bestGapZ != float.MaxValue)
            {
                result.hasGapZ = true;
                result.gapZCells = bestGapZ / cellSize - OutputMargin;
            }
            if (bestTowerSqr != float.MaxValue)
            {
                result.hasSameTower = true;
                result.towerCenterCells = Mathf.Sqrt(bestTowerSqr) / cellSize;
            }
            return result;
        }

        private void ShowTip(string text)
        {
            visible = true;
            lastBuildTime = Time.unscaledTime;
            renderer.Show(text);
        }

        private void ShowToast(string text)
        {
            toastActive = true;
            toastUntil = Time.unscaledTime + 1.2f;
            ShowTip(text);
        }

        private void HideTip()
        {
            if (!visible) return;
            visible = false;
            lastPlanet = null;
            lastEntity = default(EntityData);
            renderer.Hide();
        }

        private static string GetItemName(short protoId)
        {
            int key = protoId;
            string cached;
            if (nameCache.TryGetValue(key, out cached)) return cached;

            string name = null;
            try
            {
                ItemProto proto = LDB.items.Select(key);
                if (proto != null) name = proto.name;
            }
            catch
            {
                // ignore, show coordinates only
            }

            // 4.2.72：只在拿到名称时写缓存——原实现无条件写，上面 catch 分支留下的 null 会被永久缓存（负缓存）
            if (name != null) nameCache[key] = name;
            return name;
        }

        /// <summary>
        /// 4.2.72：清空名称缓存与建筑扫描缓存（语言切换后 ItemProto.name / 提示文本需按新语言重建）。
        /// 由 OnSharedFontRebuilt（字体重建=语言切换主路径）与每帧 LCID 变化检测调用。
        /// </summary>
        public static void ClearNameCache()
        {
            nameCache.Clear();
            buildingCache.Clear();
            cachedScanPlanet = null;   // 与 buildingCache 同步失效，避免残留旧行星的缓存判定
        }

        // 4.2.72：塔类分类判定改为「语言无关」——原先匹配 ItemProto.name 的中文子串，而 name 随
        // 游戏语言变化，非中文界面下整块最小间距提示（含「相隔太近」）会整体消失。
        // 路线：优先 prefab 标志（跨语言、跨版本最稳），PrefabDesc 取不到时退回已核实 protoId 白名单。
        private static string GetTowerCategory(int protoId, PrefabDesc desc)
        {
            if (desc != null)
            {
                // 垂直发射井同属「弹射类」预制体，用 isSilo 排除，避免被当成轨道弹射器算 7.2 间距
                if (desc.isEjector && !desc.isSilo) { return "弹射器"; }   // 电磁轨道弹射器（2311）

                if (desc.windForcedPower) { return "风力涡轮机"; }   // 仅风力涡轮机为 true（太阳能板走 photovoltaic）

                // 物流站：排除轨道采集器（isVeinCollector）与采集站（isCollectStation），星际/行星由 isStellarStation 区分
                if (desc.isStation && !desc.isVeinCollector && !desc.isCollectStation)
                {
                    return desc.isStellarStation ? "星际物流" : "行星物流";
                }

                // 电力设施（感应塔 / 无线输电塔 / 卫星配电站）：PrefabDesc 没有 isPowerFacility 这类标志，
                // 而 isPowerNode 会把风力涡轮机等节点建筑一并算进来（分类语义不等价），故交给下方 ID 白名单判定。
            }

            // protoId 白名单（已逐条核实游戏资源里名称与 ID 的对应关系；desc 为 null 时同样是兜底）：
            //   2311 电磁轨道弹射器 / 2203 风力涡轮机 / 2104 星际物流运输站 / 2103 物流运输站
            //   2201 电力感应塔 / 2202 无线输电塔 / 2212 卫星配电站
            switch (protoId)
            {
                case 2311: { return "弹射器"; }
                case 2203: { return "风力涡轮机"; }
                case 2104: { return "星际物流"; }
                case 2103: { return "行星物流"; }
                case 2201:
                case 2202:
                case 2212: { return "电力设施"; }
                default: { return null; }
            }
        }

        private static bool TryGetTowerSpacing(string name, EntityData entity, string category, out float spacingUnits)
        {
            spacingUnits = 0f;
            if (category == "弹射器")
            {
                ColliderData collider = default(ColliderData);
                PrefabDesc desc = GetPrefabDesc(entity);
                if (desc != null) collider = desc.buildCollider;
                float horizontalRadius = Mathf.Sqrt(collider.ext.x * collider.ext.x + collider.ext.z * collider.ext.z);
                spacingUnits = 7.2f + horizontalRadius;
                return true;
            }

            if (category == "风力涡轮机") { spacingUnits = 10.5f; return true; }
            if (category == "星际物流") { spacingUnits = 29f; return true; }
            if (category == "行星物流") { spacingUnits = 15f; return true; }
            if (category == "电力设施") { spacingUnits = 3.5f; return true; }
            return false;
        }

        private static string F4(float value)
        {
            return value.ToString("0.0000", CultureInfo.InvariantCulture);
        }

        private static string F3(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// IMGUI renderer for the tooltip. Disabled while nothing is hovered, so the game
    /// does not process IMGUI events for this mod when the tooltip is hidden.
    /// </summary>
    public sealed class HoverCoordRenderer : MonoBehaviour
    {
        private const int FontSize = 14;

        private readonly GUIContent content = new GUIContent();
        private Vector2 contentSize;
        private int textVersion;
        private int measuredVersion = -1;

        private GUIStyle style;
        private Texture2D background;
        private bool fontFailed;
        private bool visible;

        /// <summary>UGUI 渲染层读取：当前是否处于显示状态（与 IMGUI 可见性判断完全一致）。</summary>
        internal bool UguiVisible { get { return visible; } }

        /// <summary>UGUI 渲染层读取：当前提示文本（与 IMGUI 显示内容完全一致）。</summary>
        internal string UguiText { get { return content != null ? content.text : null; } }

        public void Show(string text)
        {
            content.text = text;
            textVersion++;
            visible = true;
            if (!enabled) enabled = true;
        }

        public void Hide()
        {
            visible = false;
            if (enabled) enabled = false;
        }

        private void OnDestroy()
        {
            if (background != null) Destroy(background);
        }

        private void OnGUI()
        {
            // UGUI 渲染层接管期间彻底不跑 IMGUI（也保证 GUI.skin 相关初始化不会在 Update 路径执行）
            if (DSPBlueprintOffset.UguiHost.UseUgui(DSPBlueprintOffset.UguiHost.FHoverCoord)) return;
            if (!visible) return;
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            if (!EnsureStyle()) return;

            if (measuredVersion != textVersion)
            {
                contentSize = style.CalcSize(content);
                measuredVersion = textVersion;
            }

            float mouseX = Input.mousePosition.x;
            float mouseY = Screen.height - Input.mousePosition.y;

            float width = contentSize.x + 14f;
            float height = contentSize.y + 10f;

            float x = mouseX + 22f;
            float y = mouseY - 18f - height;

            if (x + width > Screen.width) x = mouseX - 22f - width;
            if (y < 0f) y = mouseY + 18f;

            x = Mathf.Clamp(x, 0f, Mathf.Max(0f, Screen.width - width));
            y = Mathf.Clamp(y, 0f, Mathf.Max(0f, Screen.height - height));

            GUI.DrawTexture(new Rect(x, y, width, height), background);
            GUI.Label(new Rect(x + 7f, y + 5f, contentSize.x + 1f, contentSize.y), content, style);
        }

        private bool EnsureStyle()
        {
            if (style != null) return true;
            if (fontFailed) return false;

            Font font = CreateFont();
            if (font == null)
            {
                fontFailed = true;
                return false;
            }

            style = new GUIStyle(GUI.skin.label);
            style.font = font;
            style.fontSize = FontSize;
            style.alignment = TextAnchor.UpperLeft;
            style.wordWrap = false;
            style.richText = false;
            style.padding = new RectOffset(0, 0, 0, 0);
            style.margin = new RectOffset(0, 0, 0, 0);
            style.normal.textColor = new Color(1f, 0.93f, 0.55f, 1f);

            background = new Texture2D(1, 1, TextureFormat.ARGB32, false);
            background.SetPixel(0, 0, new Color(0f, 0f, 0f, 158f / 255f));
            background.Apply();

            return true;
        }

        private static Font CreateFont()
        {
            Font shared = DSPBlueprintOffset.UguiHost.SharedFont();   // 三层降级 + 字形探针统一处理（与其它界面同一字体对象）
            if (shared != null) return shared;

            try
            {
                Font f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (f != null) return f;
            }
            catch
            {
                // fall through
            }

            try
            {
                return Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
            catch
            {
                return null;
            }
        }

        /// <summary>共享字体重建（UguiHost 广播 → HoverCoordPlugin 转发）：丢弃缓存的 IMGUI 样式与失败标记，下次绘制用新字体重建。</summary>
        internal void ResetFontCache()
        {
            // 4.2.72：EnsureStyle 重建时会重新 new Texture2D 赋给 background，旧对象若不销毁就泄漏
            // （非 play-mode 结束路径不会回收；OnDestroy 只销毁最后一次的那个）。Destroy 仅在主线程可调，判空即可。
            if (background != null)
            {
                Destroy(background);
                background = null;
            }

            style = null;
            fontFailed = false;
        }
    }

    #region 悬停坐标 UGUI 渲染层

    /// <summary>
    /// 悬停坐标 UGUI 渲染层：半透明背景 pill + 多行 Text，raycastTarget=false，
    /// 位置与排版完全沿用 IMGUI 版 HoverCoordRenderer.OnGUI 的跟随鼠标数学
    /// （鼠标右偏 22 / 上移 18，出屏翻转，边缘钳制）。
    /// 接线（主会话统一做）：BlueprintOffsetPlugin.Update 里 UguiHost.Tick() 之后
    /// 调 HoverCoordUgui.UguiTickCoord()，函数签名为 internal static void UguiTickCoord()。
    /// </summary>
    internal static class HoverCoordUgui
    {
        private const int FontSize = 14;        // 与 IMGUI 版 HoverCoordRenderer.FontSize 一致
        private const float PadX = 7f;          // 文本在 pill 内的左/右内边距（与 IMGUI 相同）
        private const float PadY = 5f;          // 上/下内边距
        private const float MarginX = 14f;      // pill 总宽 = 文本宽 + 14
        private const float MarginY = 10f;      // pill 总高 = 文本高 + 10
        private const float OffsetX = 22f;      // 提示框相对鼠标的偏移
        private const float OffsetY = 18f;

        private static RectTransform root;      // pill 背景
        private static Image bg;
        private static Text text;
        private static float lastW = -1f, lastH = -1f;

        /// <summary>构建（或复用）UGUI 提示对象；挂共享 Canvas，y 向下坐标与 IMGUI 一致。</summary>
        private static void Ensure()
        {
            if (root != null) return;
            RectTransform canvasRoot = DSPBlueprintOffset.UguiHost.EnsureCanvas();
            if (canvasRoot == null) throw new InvalidOperationException("共享 Canvas 不可用");
            Font font = DSPBlueprintOffset.UguiHost.Font;
            if (font == null) throw new InvalidOperationException("共享字体未就绪");

            // 先放到屏外，首帧同步时再摆到正确位置（NewRect 为左上锚点，y 向下）
            root = UguiKit.NewRect(canvasRoot, "HoverCoord_Ugui", -9999f, -9999f, 10f, 10f);
            // 4.2.72：原此处调 UguiHost.ApplyWindowScale(root) 违反 UguiHost.cs 的明文禁止条款
            // （「指北针/统计覆盖层这类『全屏容器 + 每帧绝对屏幕坐标』的覆盖层禁止调用本方法」，
            //  见 UguiHost.ApplyWindowScale 注释）：本提示按屏幕像素绝对定位，UiScale>1 时 localScale
            // 会让 pill 实际尺寸放大而下方钳制/翻转仍按未缩放 w/h 计算，越出屏幕。
            // 覆盖层按像素 1:1 绘制（与 IMGUI 版 HoverCoordRenderer.OnGUI 完全一致），故不再缩放。
            // 下方 sizeDelta / preferredWidth / 钳制均以 canvas 单位(1:1 像素)计算，不依赖这里曾设的 localScale。
            bg = root.gameObject.AddComponent<Image>();
            bg.sprite = null;
            bg.color = new Color(0f, 0f, 0f, 158f / 255f);   // 与 IMGUI 版背景色一致
            bg.raycastTarget = false;                        // 纯提示，不挡点击
            text = UguiKit.NewText(root, "text", PadX, PadY, 10f, 10f, FontSize,
                new Color(1f, 0.93f, 0.55f, 1f), TextAnchor.UpperLeft, false, font, false);
            lastW = lastH = -1f;
        }

        /// <summary>销毁 UGUI 提示对象（回退时调用，Canvas 留给其它功能）。</summary>
        private static void DestroyRoot()
        {
            if (root != null) UnityEngine.Object.Destroy(root.gameObject);
            root = null;
            bg = null;
            text = null;
            lastW = lastH = -1f;
        }

        /// <summary>
        /// 每帧入口（接线点：BlueprintOffsetPlugin.Update 的 UguiHost.Tick() 之后）。
        /// 显示条件与 IMGUI 版完全一致：渲染器处于可见状态且有文本。
        /// 文本与尺寸均带去抖，内容不变不重设。
        /// </summary>
        internal static void UguiTickCoord()
        {
            // 总开关关闭或本功能已回退：隐藏 UGUI 提示，IMGUI 路径自行接管
            if (!DSPBlueprintOffset.UguiHost.UseUgui(DSPBlueprintOffset.UguiHost.FHoverCoord))
            {
                UguiKit.SetOn(root, false);
                return;
            }

            try
            {
                Ensure();

                HoverCoordRenderer r = HoverCoordPlugin.Instance != null
                    ? HoverCoordPlugin.Instance.RendererForUgui
                    : null;
                string content = r != null ? r.UguiText : null;
                bool show = r != null && r.UguiVisible && !string.IsNullOrEmpty(content);
                if (!show)
                {
                    UguiKit.SetOn(root, false);
                    return;
                }

                UguiKit.SetText(text, content);
                UguiKit.SetOn(root, true);

                // 尺寸：按文本实际排版（与 IMGUI style.CalcSize 的口径一致：文本尺寸 + 边距）
                float w = text.preferredWidth + MarginX;
                float h = text.preferredHeight + MarginY;
                if (w != lastW || h != lastH)
                {
                    root.sizeDelta = new Vector2(w, h);
                    text.rectTransform.sizeDelta = new Vector2(w - MarginX, h - MarginY);
                    lastW = w;
                    lastH = h;
                }

                // 位置：与 IMGUI OnGUI 相同的跟随鼠标 + 出屏翻转 + 边缘钳制
                float mouseX = Input.mousePosition.x;
                float mouseY = Screen.height - Input.mousePosition.y;
                float x = mouseX + OffsetX;
                float y = mouseY - OffsetY - h;
                if (x + w > Screen.width) x = mouseX - OffsetX - w;
                if (y < 0f) y = mouseY + OffsetY;
                x = Mathf.Clamp(x, 0f, Mathf.Max(0f, Screen.width - w));
                y = Mathf.Clamp(y, 0f, Mathf.Max(0f, Screen.height - h));
                UguiKit.SetPos(root, x, y);
            }
            catch (Exception ex)
            {
                // UGUI 路径异常：销毁本功能面板并整体回退 IMGUI（Canvas 留给其它功能）
                DestroyRoot();
                DSPBlueprintOffset.UguiHost.FallBack(DSPBlueprintOffset.UguiHost.FHoverCoord, "悬停坐标", ex);
            }
        }
    }

    #endregion
}
