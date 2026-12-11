using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace TropicBeltSpacing
{
    /// <summary>
    /// 传送带节点间距的核心逻辑（v1.0.3：修正了 1 格的尺度，改成"按目标间距重采样"）。
    ///
    /// 关键事实（由本体 Assembly-CSharp 反编译 + 数据表核对）：
    ///   * PlanetGrid.segment = 200（大格数，绕赤道 200 × 1.8° = 360°）；一格(小格) = 2π/(segment*5) 弧度 = 0.36°
    ///     = 赤道 1.256637 m。PlanetData 的网格表：赤道 1000 小格 = 200 大格。
    ///   * PlanetGrid.CalcLocalGridSize() 返回的就是"一个当地小格的长度"（赤道约 1.2566 m），
    ///     不是 1/5 格 —— 之前乘了 5，导致目标间距放大 5 倍（截图里每节 7~8 格），这就是那个 bug。
    ///   * 原版 PlanetGrid.SnapLineNonAlloc 生成的节点间距就是 1 小格（≈1.2566 m），
    ///     所以"只抽稀"最多只能做到 1 格（2 格 = 2.51 m 会超过原版 √5.3 = 2.302172 m 上限）。
    ///     要做到 1.6~1.8 格，必须沿原版折线按目标弧长重新采样（节点可以不在网格点上，LongerBelts 也是这么做的）。
    ///
    /// 本模组：
    ///   * 目标间距 = 回归线分带的格数(1.6~1.8) × 当地小格长度，并钳制在 [0.4, √5.3−ε] m；
    ///   * 沿原版折线按目标弧长重采样，保留拐点(swerve)与首尾节点，走线形状与原版一致；
    ///   * 每节长度始终 ≤ √5.3 = 2.302172 m（原版 TooFar 上限），保证蓝图在原版里能重建；
    ///   * 前置补丁没跑到时（别的 mod 接管了节点生成），后置补丁对现有节点表做同样的重采样。
    /// </summary>
    internal static class BeltSpacingCore
    {
        /// <summary>原版单节传送带长度上限：sqrt(5.3)，超过会得到 EBuildCondition.TooFar(14)。</summary>
        public const float VanillaMaxSegmentMeters = 2.302172f;
        /// <summary>原版连接最近距离：0.4 m，小于会得到 EBuildCondition.TooClose(13)。</summary>
        public const float VanillaMinSegmentMeters = 0.4f;

        [ThreadStatic] private static bool _insideVanilla;
        [ThreadStatic] private static bool _prefixAppliedThisPath;
        [ThreadStatic] private static Vector3[] _fineBuffer;
        [ThreadStatic] private static Vector3[] _tempBuffer;

        // 统计/日志节流字段：_appliedCount/_lastInfo/_lastK 由主线程 UI 读取（面板显示），保持共享
        // （跨线程自增竞争对计数器无害，且能让工作线程的生效也计入）；日志节流时间戳按线程隔离
        // （[ThreadStatic]，未初始化线程读到 0 → 首条日志立即放行后正常节流），避免两线程互相吞日志。
        private static int _appliedCount;
        private static string _lastInfo = "尚未生效 / not applied yet";
        [ThreadStatic] private static float _lastLogTime;
        [ThreadStatic] private static float _lastRareLogTime;
        [ThreadStatic] private static float _lastVertLogTime;
        private static bool _fallbackWarned;

        /// <summary>别的模组接管了节点生成时的提示（面板里显示）。</summary>
        public static string FallbackStatus = "节点生成：本模组（原版网格折线 + 按分带重采样）";

        public static bool HasEverApplied { get { return _appliedCount > 0; } }

        public static string StatText()
        {
            if (_appliedCount == 0)
            {
                return "本模组重采样：还没生效。请拖一条传送带（本模组独立工作，不需要其它模组）。";
            }
            return "本模组重采样：已生效 " + _appliedCount + " 次\n最近一次 / last: " + _lastInfo;
        }

        // ---------------------------------------------------------------- 目标间距

        private static float LocalCellMeters(PlanetGrid grid, Vector3 mid, Vector3 dir)
        {
            // CalcLocalGridSize 返回的就是一个当地小格的长度（赤道 ≈ 1.2566 m）
            float cell = TropicBands.EquatorCellMeters;
            if (grid == null) { return cell; }
            if (dir.sqrMagnitude < 1e-8f) { dir = mid.normalized; } else { dir.Normalize(); }
            try
            {
                float local = grid.CalcLocalGridSize(mid, dir);
                if (local > 0.00001f && !float.IsNaN(local) && !float.IsInfinity(local)) { cell = local; }
            }
            catch
            {
                // 用默认的赤道格长
            }
            return cell;
        }

        private static void ComputeTarget(PlanetGrid grid, Vector3 begin, Vector3 end,
            out float target, out float cells, out float cellMeters, out float latDeg, out float minSeg, out float maxSeg)
        {
            Vector3 mid = (begin + end) * 0.5f;
            Vector3 dir = end - begin;
            cellMeters = LocalCellMeters(grid, mid, dir);
            latDeg = TropicBands.LatitudeOf(mid);
            cells = TropicBands.CellsForLatitude(latDeg);
            // 兜底上限：原版 TooFar 判定是 |Δ|² > 5.3，游戏在端点/连接处还会做少量调整，
            // 所以这里留 3 cm 余量；目标间距再留 2% 余量，避免正好贴在上限上被判“距离太远”。
            maxSeg = Mathf.Min(ModConfig.MaxSegmentMeters.Value, VanillaMaxSegmentMeters) - 0.03f;
            minSeg = Mathf.Max(ModConfig.MinSegmentMeters.Value, VanillaMinSegmentMeters);
            if (maxSeg < minSeg) { maxSeg = minSeg; }

            // 爬坡修正：原版判定用的是三维距离 |output.lpos - lpos|，高度差越大水平间距必须越小。
            // 2.22.x 修复：修正量改用【实际高度差 dRadius】。原实现固定按整层 1.3333m 且只在
            // 高度差 > 0.5 层（0.6667m）时才修正 —— 0~0.5 层的缓坡（如 0 层 → 0.37 层，Δh≈0.49m）
            // 既不修正、又带着爬升算 3D 节长 → 超过 √5.3 → 整条间距失效回退原版 1 格
            //（实测“自动最长间隔”在缓坡上失效）。
            float dRadius = Mathf.Abs(end.magnitude - begin.magnitude);
            if (dRadius > 0.0001f)
            {
                float flatLimit = Mathf.Sqrt(Mathf.Max(0.04f, maxSeg * maxSeg - dRadius * dRadius));
                if (flatLimit < maxSeg) { maxSeg = Mathf.Max(flatLimit, minSeg); }
            }

            // ★ 定高联动：传送带定高开启（且 Shift 未按住、确实会抬升）时，每个节点沿径向抬升
            //   lift 米，节的三维弦长按 (1 + lift/r) 放大（1 层≈+0.67%，10 层≈+6.7%）——
            //   不预缩的话，贴近 maxSeg 的节在定高后会超过 √5.3 → TooFar 拉带失败。
            //   这里把 maxSeg 预除以放大系数（target 的钳制在下方自然跟随），仅世界尺度半径适用。
            //   （Shift 状态读主线程每帧采样的共享标志——ComputeTarget 可能被非主线程调用，
            //    直接读 Input 会抛异常导致该联动/整个间距在该线程上失效。）
            if (DSPBlueprintOffset.BeltHeightInput.Armed &&
                !DSPBlueprintOffset.Patch_BeltKeepHeight.ShiftHeldLastFrame)
            {
                float liftH = DSPBlueprintOffset.BeltHeightInput.HeightMeters;
                float rNow = begin.magnitude;
                if (liftH > 0f && rNow > 2f)
                {
                    maxSeg /= (1f + liftH / rNow);
                    if (maxSeg < minSeg) { maxSeg = minSeg; }
                }
            }

            // 目标间距 = 分带格数 × 当地格长（蓝图安全模式下也一样；能不能达到由“整数格”本身决定：
            // 抽稀只在原版节点上取舍，所以实际间距天然是整数个当地格）。
            target = Mathf.Clamp(cells * cellMeters, minSeg, maxSeg * 0.98f);
            if (target > maxSeg) { target = maxSeg; }
            _lastK = 0;
            _lastCell = cellMeters;
        }

        private static int _lastK;
        private static float _lastCell = 1.2566371f;

        // ---------------------------------------------------------------- 严格 90° 折线（L 形）构造

        private static void GetLatLon(Vector3 npos, out float lat, out float lon)
        {
            Vector3 n = npos;
            float m = n.magnitude;
            if (m > 0.00001f) { n /= m; } else { n = Vector3.up; }
            lat = Mathf.Asin(Mathf.Clamp(n.y, -1f, 1f));
            lon = Mathf.Atan2(n.x, -n.z);      // 与 _snap_once 的 (cosφ·sinλ, sinφ, -cosφ·cosλ) 一致
        }

        private static Vector3 UnitOf(float lat, float lon)
        {
            float c = Mathf.Cos(lat);
            return new Vector3(c * Mathf.Sin(lon), Mathf.Sin(lat), -c * Mathf.Cos(lon));
        }

        private static float WrapDelta(float d)
        {
            while (d > Mathf.PI) { d -= 2f * Mathf.PI; }
            while (d < -Mathf.PI) { d += 2f * Mathf.PI; }
            return d;
        }

        /// <summary>该纬度上的经线列数（大格），与蓝图用的 BlueprintUtils.GetLongitudeSegmentCount 同源。</summary>
        private static float LonCountAt(PlanetGrid grid, float lat)
        {
            if (grid == null) { return 200f; }
            // ★ PlanetGrid.DetermineLongitudeSegmentCount(idx, segment) 里的 idx 是**大格行号**
            //   （lat / (2π/segment)，segment/4 = 每半球的 50 个大格行），不是小格行号。
            //   之前误用了小格行号（lat/(2π/(segment*5))），把经线列数算成 32 → 纬线方向每节 7.5 m！
            float majorRad = 2f * Mathf.PI / grid.segment;
            int idx = Mathf.FloorToInt(Mathf.Max(0f, Mathf.Abs(lat) / majorRad - 0.1f));
            int n;
            try { n = PlanetGrid.DetermineLongitudeSegmentCount(idx, grid.segment); }
            catch { n = 200; }
            if (n < 4) { n = 4; }
            return n;
        }

        /// <summary>
        /// 沿一条腿放点（只动纬度或只动经度，所以永远不会出现斜拉的节）。
        /// lattice=true（蓝图安全）时严格按整数个当地格步进；
        /// k 会自动微调，使腿末残差落在 [minSegU, step) 或 ≈0 的安全区间——
        /// 否则残差（可短至 ~0.16m）落在拐点时会形成 TooClose 的亚米级短节。
        /// </summary>
        private static int BuildLeg(Vector3[] dst, int n, int cap, PlanetGrid grid,
            float lat0, float lon0, float lat1, float lon1,
            bool isMeridian, bool lattice, float target, float limit, float minSegU)
        {
            float delta = isMeridian ? (lat1 - lat0) : WrapDelta(lon1 - lon0);
            float span = Mathf.Abs(delta);
            if (span < 1e-7f) { return n; }

            // 注意：PlanetGrid.SnapLineNonAlloc 的输出必须是**单位球坐标**（调用方再按半径缩放），
            // 所以这里一律用单位球长度计算（半径 1），target/limit 也已经是米÷半径。
            float factor = isMeridian ? 1f : Mathf.Max(0.02f, Mathf.Cos(0.5f * (lat0 + lat1)));
            float arcLen = span * factor;
            if (arcLen < 1e-7f) { return n; }

            if (lattice)
            {
                float unit = isMeridian
                    ? (2f * Mathf.PI / (grid.segment * 5f))
                    : (2f * Mathf.PI / (LonCountAt(grid, 0.5f * (lat0 + lat1)) * 5f));
                float stepArc = unit * factor;
                int k = Mathf.Max(1, Mathf.RoundToInt(target / Mathf.Max(0.0001f, stepArc)));
                while (k > 1 && k * stepArc > limit) { k--; }

                // 残差重选 k：residue = arcLen mod (k·stepArc)。
                //   residue ≈ 0（整除对齐）或 residue ≥ minSegU 的 k 才不会产生 TooClose 短节；
                //   从目标 k 向下找（更长节间距优先），找不到时保留残差最小的候选。
                float rBest = arcLen - Mathf.Floor(arcLen / Mathf.Max(1e-7f, k * stepArc)) * (k * stepArc);
                int kBest = k;
                for (int kc = k; kc >= 1; kc--)
                {
                    float stepK = kc * stepArc;
                    if (stepK > limit) { continue; }
                    float rr = arcLen - Mathf.Floor(arcLen / stepK) * stepK;
                    if (rr < 1e-4f || rr >= minSegU) { kBest = kc; rBest = rr; break; }
                    if (rr < rBest) { rBest = rr; kBest = kc; }
                }
                k = kBest;
                _lastK = k;

                float step = k * unit * Mathf.Sign(delta);
                float cur = 0f;
                // 常量三角外提（与 UnitOf 同式，逐位一致）：经线腿的 sin/cos(lon0)、纬线腿的 sin/cos(lat0) 不随节点变化
                float sLon0 = Mathf.Sin(lon0), cLon0 = Mathf.Cos(lon0);
                float sLat0 = Mathf.Sin(lat0), cLat0 = Mathf.Cos(lat0);
                while (n < cap - 1)                 // 留一个位置给腿末端
                {
                    float nxt = cur + step;
                    bool last = (Mathf.Abs(nxt) >= span - Mathf.Max(1e-5f, span * 1e-6f));
                    if (last) { nxt = delta; }
                    float la = isMeridian ? (lat0 + nxt) : lat0;
                    float lo = isMeridian ? lon0 : (lon0 + nxt);
                    if (isMeridian)
                    {
                        float c = Mathf.Cos(la);
                        dst[n++] = new Vector3(c * sLon0, Mathf.Sin(la), -c * cLon0);
                    }
                    else
                    {
                        dst[n++] = new Vector3(cLat0 * Mathf.Sin(lo), sLat0, -cLat0 * Mathf.Cos(lo));
                    }
                    if (last) { break; }
                    cur = nxt;
                }
                // 腿末端（拐点/终点）必写，保证能连上目标
                if (n > 0 && n < cap)
                {
                    Vector3 endNode = UnitOf(lat1, lon1);
                    if (Vector3.Distance(dst[n - 1], endNode) > 1e-6f) { dst[n++] = endNode; }
                }
                return n;
            }

            // 自由间距：把这条腿等分成若干节（首尾也保持同样的间距）
            int parts = Mathf.Max(1, Mathf.RoundToInt(arcLen / Mathf.Max(1e-5f, target)));
            if (arcLen / parts > limit) { parts = Mathf.CeilToInt(arcLen / limit); }
            // 关键：给端点留一个位置，保证腿末端（拐点/终点）一定被写进数组，
            // 否则长腿会把数组填满却到不了端点 → 连接失败（"无法拉传送带"）。
            int room = cap - n;
            if (parts >= room) { parts = room - 1; }
            if (parts < 1) { parts = 1; }
            _lastK = 0;
            // 常量三角外提（与 UnitOf 同式，逐位一致）
            float fsLat0 = Mathf.Sin(lat0), fcLat0 = Mathf.Cos(lat0);
            float fsLon0 = Mathf.Sin(lon0), fcLon0 = Mathf.Cos(lon0);
            for (int i = 1; i < parts; i++)
            {
                float t = i / (float)parts;
                if (isMeridian)
                {
                    float c = Mathf.Cos(lat0 + delta * t);
                    dst[n++] = new Vector3(c * fsLon0, Mathf.Sin(lat0 + delta * t), -c * fcLon0);
                }
                else
                {
                    dst[n++] = new Vector3(fcLat0 * Mathf.Sin(lon0 + delta * t), fsLat0, -fcLat0 * Mathf.Cos(lon0 + delta * t));
                }
            }
            if (n < cap) { dst[n++] = UnitOf(lat1, lon1); }   // 端点必写
            return n;
        }

        /// <summary>
        /// 用“严格 90° 的 L 形折线”替换原版节点表：先沿一条腿走到拐点，再沿另一条腿到终点。
        /// cornerIdx = 拐点下标；拐点必是节点，所以永远不会出现斜拉的节。
        /// latB/lonB/latE/lonE 由调用方预算（前缀里本来就要用，避免这里重复 asin/atan2）。
        /// </summary>
        private static int BuildLPath(PlanetGrid grid, Vector3 begin, Vector3 end,
            float latB, float lonB, float latE, float lonE, float minSegU,
            bool legAIsMeridian, bool lattice, float target, float limit,
            Vector3[] dst, int cap, out int cornerIdx)
        {
            cornerIdx = 0;

            float cLat = legAIsMeridian ? latE : latB;
            float cLon = legAIsMeridian ? lonB : lonE;

            int n = 0;
            dst[n++] = UnitOf(latB, lonB);          // 单位球坐标（与本体一致）
            n = BuildLeg(dst, n, cap, grid, latB, lonB, cLat, cLon, legAIsMeridian, lattice, target, limit, minSegU);
            cornerIdx = n - 1;
            n = BuildLeg(dst, n, cap, grid, cLat, cLon, latE, lonE, !legAIsMeridian, lattice, target, limit, minSegU);
            return n;
        }

        /// <summary>面板显示当前的间距模式与实际生效的“当地格数”。</summary>
        public static string ModeText()
        {
            if (!ModConfig.BlueprintSafe.Value)
            {
                return DSPBlueprintOffset.L10n.T(
                    "间距模式：自由间距 1.6~1.8 当地格（省料优先，每节≤2.272m，蓝图可保存）",
                    "Spacing mode: free spacing 1.6\u20131.8 local cells (material-saving, \u22642.272 m per segment, blueprint saveable)");
            }
            if (_lastK <= 0)
            {
                return DSPBlueprintOffset.L10n.T("间距模式：蓝图安全（只使用原版整数格节点）",
                    "Spacing mode: blueprint-safe (vanilla whole-cell nodes only)");
            }
            return DSPBlueprintOffset.L10n.T("间距模式：蓝图安全 = ", "Spacing mode: blueprint-safe = ") + _lastK +
                   DSPBlueprintOffset.L10n.T(" 当地格", " local cell(s)") +
                   (_lastK >= 2
                       ? DSPBlueprintOffset.L10n.T("（已放大，且 2 格 ≤ √5.3）", " (upscaled; 2 cells \u2264 \u221A5.3)")
                       : DSPBlueprintOffset.L10n.T("（该纬度 2 格会超过 √5.3，只能保持原版间距）",
                           " (2 cells would exceed \u221A5.3 at this latitude — vanilla spacing kept)"));
        }

        private static void NoteApplied(float latDeg, float cells, float target, int inCount, int outCount,
            float avgMeters, float cellMeters, float longestMeters)
        {
            _appliedCount++;

            // 性能：只在“真的要写日志（已节流）”或“面板正打开”时才拼字符串。
            // 拖带子时这段每帧都会跑，之前无条件 string.Format 会持续产生垃圾。
            float now = Time.realtimeSinceStartup;
            bool wantLog = ModConfig.LogSpacing.Value && Plugin.Instance != null && (now - _lastLogTime >= 1f);
            if (!wantLog) { return; }

            float save = (inCount > 1 && outCount > 1)
                ? Mathf.Clamp01(1f - (outCount - 1) / (float)(inCount - 1)) : 0f;
            _lastInfo = string.Format(CultureInfo.InvariantCulture,
                "[{0}] lat={1:0.0}° band={2} cells={3:0.000} 格长={4:0.000}m 目标={5:0.000}m 节点 {6}->{7}(省{8:0}%) 实测均长={9:0.000}m({10:0.000}格) 最长={11:0.000}m(上限{12:0.000}m)",
                ModConfig.BlueprintSafe.Value ? "整数格" : "自由",
                latDeg, TropicBands.BandIndex(latDeg), cells, cellMeters, target, inCount, outCount, save * 100f,
                avgMeters, cellMeters > 0.0001f ? avgMeters / cellMeters : 0f, longestMeters, VanillaMaxSegmentMeters);

            _lastLogTime = now;
            Plugin.LogInfo("[TropicBeltSpacing] " + _lastInfo);
        }

        /// <summary>异常情况下的日志：同样节流（每秒最多一条），避免刷屏与额外开销。</summary>
        internal static void LogRare(string message)
        {
            if (Plugin.Instance == null) { return; }
            Plugin.LogInfo(message);
        }

        /// <summary>节流判断：到下一条罕见日志的时间了才返回 true（**先判断再格式化**，避免每帧拼字符串）。</summary>
        internal static bool RareLogDue()
        {
            if (Plugin.Instance == null) { return false; }
            float now = Time.realtimeSinceStartup;
            if (now - _lastRareLogTime < 1f) { return false; }
            _lastRareLogTime = now;
            return true;
        }

        /// <summary>垂直抽稀的独立日志节流（与 LogRare 互不挤占）。</summary>
        private static void LogVert(string message)
        {
            if (Plugin.Instance == null) { return; }
            Plugin.LogInfo(message);
        }

        /// <summary>节流判断：到下一条垂直抽稀日志的时间了才返回 true（先判断再格式化）。</summary>
        private static bool VertLogDue()
        {
            if (Plugin.Instance == null) { return false; }
            float now = Time.realtimeSinceStartup;
            if (now - _lastVertLogTime < 1f) { return false; }
            _lastVertLogTime = now;
            return true;
        }

        /// <summary>
        /// 垂直抽稀（斜坡 + 垂直通用）：
        ///  · 斜坡：沿原版细路径折线**按弧长均分**取 n+1 个点；游戏按「节点序号/弧长比例」
        ///    线性插值高度，弧长均分 ⇒ 高度同比例均分 ⇒ 每节 3D 长度完全相等。
        ///  · 纯竖直（弧长≈0，X/Y 相同只有 Z 不同）：给路径加入 **±5cm 等步长蛇形微偏移**
        ///    （端点偏移为 0、仍精确落在原列；n 取偶数使末端自然回到 0），
        ///    让网格路径“非退化”（count≥2，绕过游戏 count==1 丢弃节点表的分支），
        ///    每步弧长相等 → 高度仍按 i/n 均分 → **强制抽稀**，每节 3D = √(蛇形² + (H/n)²)。
        ///  · cornerIdx ≥ 0 时（原版路径的拐角节点，应需求跨层拐弯保持 90° 角）：
        ///    均分采样后把拐角原点强制插回——弧长均分不会正好落在拐角上，缺了它
        ///    拐角处会切出斜边（拐弯不是 90°）。
        /// </summary>
        private static int BuildClimbEven(Vector3[] src, int srcCount, Vector3 begin, Vector3 end,
            Vector3[] dst, int cap, float targetMeters, float minSegMeters, float maxSegMeters,
            int cornerIdx, out int forcedOut, out float segLenMeters)
        {
            forcedOut = 0;
            segLenMeters = 0f;
            if (srcCount < 2 || cap < 4) { return 0; }

            float radius = begin.magnitude > 0.001f ? begin.magnitude : 1f;

            // 细路径总弧长（换算成米）与 3D 路径长度
            float arcU = 0f;
            for (int i = 1; i < srcCount; i++) { arcU += Vector3.Distance(src[i - 1], src[i]); }
            float dr = Mathf.Abs(end.magnitude - begin.magnitude);
            float arcM = arcU * radius;
            bool pureVert = arcM < 0.25f;                       // 弧长 < 25cm 视为纯竖直
            float len3D = pureVert ? dr : Mathf.Sqrt(arcM * arcM + dr * dr);
            if (len3D < 0.0001f) { return 0; }

            int n = Mathf.RoundToInt(len3D / Mathf.Max(0.0001f, targetMeters));
            if (n < 1) { n = 1; }
            if (len3D / n > maxSegMeters) { n = Mathf.CeilToInt(len3D / maxSegMeters); }   // 每节 ≤ √5.3−3cm
            if (len3D / n < minSegMeters) { n = Mathf.FloorToInt(len3D / minSegMeters); }  // 每节 ≥ 0.4m（TooClose）
            if (n < 1) { n = 1; }
            if (n + 1 > cap) { n = cap - 1; }

            if (pureVert)
            {
                // ---- 纯竖直抽稀：X/Y 完全不变，只按 i/n 均分节点数量 ----
                // 游戏对 Z 轴连接是「直接连接」机制（原版 count==1 分支就是直接输出
                // begin/end 两个节点直接相连，不插中间层、不做网格行走）；
                // 相邻节点之间同样会被直接连成竖直段 → 节距 = H/n（等距），
                // 所以这里不需要（也不能有）任何横向偏移 —— X/Y 保持绝对不变。
                Vector3 bUnit = begin.normalized;
                Vector3 eUnit = end.normalized;
                bool sameDir = Vector3.Dot(bUnit, eUnit) > 0.9999995f;
                segLenMeters = dr / n;
                for (int i = 0; i <= n; i++)
                {
                    dst[i] = sameDir ? bUnit : Vector3.Slerp(bUnit, eUnit, i / (float)n).normalized;
                }
                return n + 1;
            }

            // ---- 斜坡/跨层（2.22.x 重写）：保留方向变化节点 + 平直段按最长间隔均分 ----
            //   原实现的“整条弧长均分”在楼梯式跨层下降上会把采样点落得参差不齐
            //（台阶每层 = 横移 1 格 + 垂直 1 层，均分步长与层步长不同步 → 有的层密有的疏，
            //  即“红框内没有自动最长间隔”）。
            //   现改为：先收集必须保留的原版节点（首/末/方向变化 >25° 的台阶与拐角/
            //  swerve 拐角），再把相邻保留点之间的平直段按最长间隔均分。跨层下降
            //  由此恢复原版“每层一节”的均匀楼梯，平直段拉满最长间隔。
            float minSegU = minSegMeters / Mathf.Max(1f, radius);
            float maxSegU = maxSegMeters / Mathf.Max(1f, radius);
            float targetU = targetMeters / Mathf.Max(1f, radius);

            List<int> keep = new List<int>();
            keep.Add(0);
            for (int i = 1; i < srcCount - 1; i++)
            {
                Vector3 d0 = src[i] - src[i - 1];
                Vector3 d1 = src[i + 1] - src[i];
                if (d0.sqrMagnitude > 1e-12f && d1.sqrMagnitude > 1e-12f &&
                    Vector3.Angle(d0, d1) > 25f)
                {
                    keep.Add(i);   // 方向变化点：台阶边界/拐角/跨层转折
                }
            }
            if (cornerIdx > 0 && cornerIdx < srcCount - 1 && !keep.Contains(cornerIdx)) { keep.Add(cornerIdx); }
            keep.Sort();
            if (keep[keep.Count - 1] != srcCount - 1) { keep.Add(srcCount - 1); }

            int oc = 0;
            dst[oc++] = src[0].normalized;
            for (int k = 1; k < keep.Count; k++)
            {
                int i0 = keep[k - 1], i1 = keep[k];
                float runU = 0f;
                for (int i = i0 + 1; i <= i1; i++) { runU += Vector3.Distance(src[i - 1], src[i]); }
                int nSeg = Mathf.Max(1, Mathf.RoundToInt(runU / Mathf.Max(1e-6f, targetU)));
                while (nSeg > 1 && runU / nSeg < minSegU) { nSeg--; }
                while (runU / nSeg > maxSegU) { nSeg++; }
                if (oc + nSeg > cap) { nSeg = cap - oc; }
                if (nSeg <= 0) { break; }
                Vector3 a = src[i0].normalized;
                Vector3 b = src[i1].normalized;
                for (int j = 1; j <= nSeg; j++)
                {
                    dst[oc++] = Vector3.Slerp(a, b, j / (float)nSeg).normalized;
                }
            }
            dst[oc - 1] = end.normalized;      // 末节点 = 终点方向（防御性；与上一采样重合）
            segLenMeters = len3D / Mathf.Max(1, oc - 1);
            return oc;
        }

        private static float LongestSegment(Vector3[] nodes, int count)
        {
            float worst = 0f;
            for (int i = 1; i < count; i++)
            {
                float d = Vector3.Distance(nodes[i - 1], nodes[i]);
                if (d > worst) { worst = d; }
            }
            return worst;
        }

        private static float AverageSegment(Vector3[] nodes, int count)
        {
            if (count < 2) { return 0f; }
            float sum = 0f;
            for (int i = 1; i < count; i++) { sum += Vector3.Distance(nodes[i - 1], nodes[i]); }
            return sum / (count - 1);
        }

        // ---------------------------------------------------------------- 重采样

        /// <summary>
        /// 蓝图安全模式：只保留原版网格节点（整数格上的点），按目标间距抽稀。
        /// 与自由重采样不同，这里**不生成任何新位置**，所以保存蓝图时游戏的四舍五入不会改变间距。
        /// 规则：首节点、原版拐点、末节点必留；距上一个保留点 ≥ 目标就留；
        /// 另外“如果留着下一个节点会超过上限”也必须留（保证永远不触发 TooFar）。
        /// </summary>
        /// <summary>
        /// 沿 src 折线按 target 弧长重采样到 dst：每节长度 ~ target，并保证 ≤ maxSeg。
        /// forceIndex 指定的原节点（原版拐点）一定会被保留，首尾也保留。
        /// </summary>
        private static int Resample(Vector3[] src, int srcCount, Vector3[] dst, int cap,
            float target, float minSeg, float maxSeg, int forceIndex, out int forcedOut)
        {
            forcedOut = 0;
            if (srcCount < 2 || cap < 2) { return 0; }

            int outCount = 0;
            dst[outCount++] = src[0];
            float need = target;          // 距离下一个采样点还需要累计的弧长

            for (int i = 1; i < srcCount; i++)
            {
                Vector3 a = src[i - 1];
                Vector3 b = src[i];
                float segLen = Vector3.Distance(a, b);
                float consumed = 0f;

                if (segLen > 1e-6f)
                {
                    // 段级预计算：同一段 (a,b) 的归一化方向与模长不随采样点变化，
                    // 提出循环外避免每个采样点重复 4 次三角/开方（数值逐位一致）
                    Vector3 dirA = a.normalized;
                    Vector3 dirB = b.normalized;
                    float magA = a.magnitude;
                    float magB = b.magnitude;
                    while (segLen - consumed >= need && outCount < cap)
                    {
                        consumed += need;
                        Vector3 p = Interp(dirA, dirB, magA, magB, consumed / segLen);
                        float d = Vector3.Distance(dst[outCount - 1], p);
                        if (d >= minSeg)
                        {
                            dst[outCount++] = p;
                            need = target;
                        }
                        else
                        {
                            need += target;     // 太近，往后挪一点，避免碎节
                        }
                    }
                    need -= (segLen - consumed);
                    if (need < 0.0001f) { need = 0.0001f; }
                }

                bool isCorner = (i == forceIndex);
                bool isLast = (i == srcCount - 1);
                if ((isCorner || isLast) && outCount < cap)
                {
                    // 原版相邻节点偶尔会跨 2 格（tropic 跳变）等超过上限，这里补点劈开
                    float d = Vector3.Distance(dst[outCount - 1], b);
                    if (d > maxSeg)
                    {
                        int parts = Mathf.CeilToInt(d / maxSeg);
                        if (parts < 2) { parts = 2; }
                        for (int k = 1; k < parts && outCount < cap; k++)
                        {
                            Vector3 q = Interp(dst[outCount - 1], b, k / (float)parts);
                            if (Vector3.Distance(dst[outCount - 1], q) >= minSeg) { dst[outCount++] = q; }
                        }
                        d = outCount > 0 ? Vector3.Distance(dst[outCount - 1], b) : 0f;
                    }
                    if ((d >= minSeg || isCorner) && outCount < cap)
                    {
                        dst[outCount++] = b;
                        if (isCorner) { forcedOut = outCount - 1; }
                        need = target;
                    }
                }
                if (outCount >= cap) { break; }
            }

            // 末节过短就与前一节合并
            while (outCount >= 3 && Vector3.Distance(dst[outCount - 2], dst[outCount - 1]) < minSeg)
            {
                dst[outCount - 2] = dst[outCount - 1];
                outCount--;
                if (forcedOut >= outCount) { forcedOut = outCount - 1; }
            }

            if (outCount < 2) { return 0; }
            return outCount;
        }

        private static Vector3 Interp(Vector3 a, Vector3 b, float t)
        {
            return Interp(a.normalized, b.normalized, a.magnitude, b.magnitude, t);
        }

        /// <summary>Interp 的段级预计算重载：同一段 (a,b) 上多次采样时避免重复 normalized/magnitude。</summary>
        private static Vector3 Interp(Vector3 dirA, Vector3 dirB, float magA, float magB, float t)
        {
            Vector3 dir;
            if (Vector3.Dot(dirA, dirB) > 0.9999995f) { dir = dirA; }
            else { dir = Vector3.Slerp(dirA, dirB, t).normalized; }
            float r = Mathf.Lerp(magA, magB, t);
            return dir * r;
        }

        /// <summary>在 index 与 index+1 之间插入一个中点（球面插值），用于把过长的首/末节劈开。</summary>
        private static bool InsertMidpoint(Vector3[] arr, ref int count, int index, int cap, ref int forcedOut)
        {
            if (index < 0 || index + 1 >= count || count >= cap) { return false; }
            Vector3 a = arr[index];
            Vector3 b = arr[index + 1];
            if (Vector3.Distance(a, b) < 1e-6f) { return false; }   // 两种尺度（单位球 / 世界）都适用
            Vector3 mid = Interp(a, b, 0.5f);
            // ★ 网格对齐：仅在【蓝图安全(整数格)】模式下把中点吸附到行星网格（该模式下所有节点
            //   本来就在整数格上，吸附是恒等/补齐操作）；自由间距模式的节点是刻意离格的小数位置，
            //   吸附会把中点拉到最近的整数格顶点、破坏等分间距（2.23.14 修复，同 SnapIntermediates）。
            if (ModConfig.BlueprintSafe.Value && _snapGrid != null)
            {
                try
                {
                    Vector3 snapped = _snapGrid.SnapTo(mid);
                    if (Vector3.Distance(snapped, a) > 1e-6f && Vector3.Distance(snapped, b) > 1e-6f) { mid = snapped; }
                }
                catch (Exception) { }
            }
            for (int j = count; j > index + 1; j--) { arr[j] = arr[j - 1]; }
            arr[index + 1] = mid;
            count++;
            if (forcedOut > index) { forcedOut++; }
            return true;
        }

        /// <summary>
        /// 兜底：扫描整条路径，任何超过原版上限的节都用中点劈开（反复进行直到全部合法）。
        /// 这样无论重采样/强制节点/端点替换怎么组合，最终每一节都 ≤ sqrt(5.3)。
        /// </summary>
        private static void EnforceMaxSegment(Vector3[] snaps, ref int outCount, int cap,
            float maxSeg, ref int forcedOut)
        {
            int guard = 0;
            int i = 1;
            // 上限收紧到 64：每插入一个中点都要搬移数组尾部（O(n)），病态情况下 512 次会明显卡顿。
            // ★ 2.23.14 修复：guard 只统计【真正插入的中点】次数 —— 旧实现连普通扫描也消耗 guard，
            //   长路径（>63 格）正常扫完就把配额用光，真需要劈分的节反而没机会处理（TooFar 残留）。
            while (i < outCount && outCount < cap && guard < 64)
            {
                if (Vector3.Distance(snaps[i - 1], snaps[i]) <= maxSeg) { i++; continue; }
                if (InsertMidpoint(snaps, ref outCount, i - 1, cap, ref forcedOut)) { guard++; }
                else { i++; }
            }
        }

        /// <summary>
        /// 首尾保护：BuildTool_Path.DeterminePreviews 会把 pathPoints[0] / pathPoints[last] 替换成
        /// 精确的鼠标端点（可能偏离我们采样的网格点约半格），因此要用精确端点复核首/末节长度，
        /// 一旦会超过原版 sqrt(5.3) 上限，就在中间插点把这一节劈成两半。
        /// </summary>
        private static void ProtectEnds(Vector3[] snaps, ref int outCount, int cap,
            Vector3 begin, Vector3 end, float maxSeg, ref int forcedOut)
        {
            int guard = 0;
            while (outCount >= 2 && outCount < cap && guard++ < 16 &&
                   Vector3.Distance(snaps[outCount - 2], end) > maxSeg)
            {
                if (!InsertMidpoint(snaps, ref outCount, outCount - 2, cap, ref forcedOut)) { break; }
            }
            guard = 0;
            while (outCount >= 2 && outCount < cap && guard++ < 16 &&
                   Vector3.Distance(begin, snaps[1]) > maxSeg)
            {
                if (!InsertMidpoint(snaps, ref outCount, 0, cap, ref forcedOut)) { break; }
            }
        }

        // ---------------------------------------------------------------- 前置补丁：PlanetGrid.SnapLineNonAlloc

        /// <summary>当前行星网格（Prefix 每次调用时刷新；供 InsertMidpoint 在蓝图安全模式下吸附中点用）。
        /// [ThreadStatic]：ComputeTarget/EnforceMaxSegment 可能被工作线程调用——
        /// 共享静态会让工作线程吸附到主线程最后一次 Prefix 留下的（别的星球）网格；
        /// 按线程隔离后，没有走过本线程 Prefix 的工作线程读到 null → 直接跳过吸附（安全降级）。</summary>
        [ThreadStatic] private static PlanetGrid _snapGrid;

        // ★ SnapIntermediates（中间节点吸附网格）已在 2.23.14 移除：
        //   游戏的 PlanetGrid.SnapTo 是「吸附到最近的整数小格顶点」，而自由间距的节点本来就是
        //   刻意离格的小数位置（1.6~1.8 格）——逐点吸附会把节距量化成 1 格/2 格交替，
        //   2 格节被 EnforceMaxSegment 劈开后中点又恰好落回被跳过的格点，最终输出与原版
        //   1 格路径逐点一致（功能整体失效）。离格节点按 float 保存，蓝图在原版可正常重建。

        public static bool Prefix(PlanetGrid __instance, Vector3 begin, Vector3 end, int path,
            Vector3[] snaps, ref int swerveIndex, ref int __result)
        {
            _prefixAppliedThisPath = false;   // 每次进入先复位握手标志：早退分支不再残留 true 影响下一次无关的后置补丁
            if (!ModConfig.EnableSpacing.Value) { return true; }
            if (__instance == null || snaps == null || snaps.Length <= 12) { return true; }
            _snapGrid = __instance;           // 网格对齐用（InsertMidpoint 吸附中点）
            if (_insideVanilla) { return true; }

            // ★ Shift 保持高度（合并版功能）：起点与终点海拔不同时，下面的 SkipClimb 判定会把
            //   整条路径交给原版（1 格间距）——这正是“按住 Shift 时节点不是最长间隔”的原因。
            //   保持高度的语义本来就是“整条带保持在起点海拔”，所以这里先把终点拉平到起点半径
            //   （方向不变），再走正常的最长间距生成；末端连接行为与保持高度后置压平完全一致。
            bool keepHeightNow = false;
            try { keepHeightNow = DSPBlueprintOffset.Patch_BeltKeepHeight.KeepHeightActive; }
            catch (Exception) { }
            if (keepHeightNow)
            {
                float r0 = begin.magnitude;
                float r1 = end.magnitude;
                if (Mathf.Abs(r1 - r0) > 0.01f && r0 > 0.001f)
                {
                    end = end.normalized * r0;
                }
                // ★ 诊断（1 秒节流）：保持高度路径的关键数值。若 Shift 保持高度时段距
                //   仍异常，把这几行日志发出来即可定位（正常应显示“已拉平”且后续按平地间距）。
                if (RareLogDue())
                {
                    DSPBlueprintOffset.BlueprintOffsetPlugin.LogToolbox(string.Format(
                        "[TropicBeltSpacing] 保持高度诊断：beginR={0:0.000} endR(原始)={1:0.000} 已拉平到 beginR；水平距={2:0.000}m",
                        r0, r1, Vector3.Distance(begin, end)));
                }
            }

            // ★ 垂直抽稀传送带（VerticalThin，默认开）：**斜坡带和垂直带都生效**。
            //   判定：两端高度差 ≥ VerticalMinHeightCells 层（0.5 层）。
            //   · 斜坡带（有水平分量）：取原版细路径，沿它**按弧长均分**取点；
            //     游戏按「节点序号/弧长比例」线性插值高度，弧长均分 ⇒ 高度同比例均分
            //     ⇒ 每节 3D 长度完全相等（带面倾角一致 → 不扭曲），
            //     节长钳制在 VerticalThinMinCells~MaxCells 当地格并 ≤ √5.3−3cm（蓝图合法）。
            //   · 纯竖直/近竖直（弧长 <25cm，X/Y 几乎相同只有 Z 不同）：**放行原版** ——
            //     游戏内部会按「每层 1 节」重算并直接连接（原版对 ≤1.5 格高度差直接连接）；
            //     随后由【后置补丁】把游戏结果改写为「X/Y 不变、Z 均分 ≤1.45 格」的抽稀版
            //     （利用游戏的直接连接机制，每一段都被直接连接 → Z 轴抽稀生效）。
            if (ModConfig.VerticalThin.Value)
            {
                float climbLv = Mathf.Abs(end.magnitude - begin.magnitude) / PlanetGrid.kAltGrid;
                // 2.22.x 修复：接管阈值 0.5 层 → 0.05 层。原阈值把 0~0.5 层的缓坡
                //（如 0 层 → 0.37 层）漏给普通间距路径，而普通路径的爬坡修正在该区间
                // 同样不生效（dRadius>0.6667 才修正）→ 最长节距按平地计算 → 末段/跨沿段
                // 3D 超过 √5.3 → 整条间距失效回退原版 1 格（“自动最长间隔失效”）。
                // 0.05 层（≈6.7cm）以下的噪声级高差仍交回原路径，行为不变。
                if (climbLv >= 0.05f)
                {
                    int capV = snaps.Length - 10;
                    if (capV >= 4)
                    {
                        // 细路径缓冲（纯竖直与斜坡都要用）；grow-only：不同调用点长度交替时不再反复重分配
                        Vector3[] bufV = _fineBuffer;
                        if (bufV == null || bufV.Length < snaps.Length)
                        {
                            bufV = new Vector3[snaps.Length];
                            _fineBuffer = bufV;
                        }

                        float deltaVPre = (begin.normalized - end.normalized).magnitude;
                        if (deltaVPre <= 0.006f)
                        {
                            // ★ 纯竖直/近竖直（含 X 差不足 1 格的亚格距情况）：
                            //   用 **path=2 变体**（= R 键按两次切到的走线）跑原版 ——
                            //   该变体对竖直连接生成「直接连接」路径；默认变体 0 只会逐层楼梯无法连接。
                            //   输出不设 flag → 后置补丁继续做 Z 轴抽稀（≤1.45 格/节）→ 默认无需按 R。
                            //   变体也退化（fine<2）时才完全放行原版默认。
                            int fine2, swerve2;
                            _insideVanilla = true;
                            try { fine2 = __instance.SnapLineNonAlloc(begin, end, 2, bufV, out swerve2); }
                            finally { _insideVanilla = false; }
                            if (fine2 < 2) { return true; }
                            for (int i = 0; i < fine2; i++) { snaps[i] = bufV[i]; }
                            swerveIndex = swerve2;
                            __result = fine2;
                            return false;
                        }

                        // 斜坡：需要原版细路径的形状（网格行走）做弧长均分
                        int fineV, swerveV;
                        _insideVanilla = true;
                        try { fineV = __instance.SnapLineNonAlloc(begin, end, path, bufV, out swerveV); }
                        finally { _insideVanilla = false; }
                        if (fineV < 2)
                        {
                            // 退化兜底：交给原版（后置补丁的 Z 轴抽稀仍会接管同列情况）
                            return true;
                        }

                        float tV, cellsV, cellV, latV, minV, maxV;
                        ComputeTarget(__instance, begin, end,
                            out tV, out cellsV, out cellV, out latV, out minV, out maxV);

                        float vCells = Mathf.Clamp(cellsV,
                            Mathf.Max(1f, ModConfig.VerticalThinMinCells.Value),
                            Mathf.Max(1f, ModConfig.VerticalThinMaxCells.Value));
                        float vTarget = vCells * cellV;
                        // 不用 ComputeTarget 里“按爬升修正过的上限”，否则 1.5~1.8 格的节会被劈开；
                        // 用原版 TooFar 上限（√5.3）留 3cm 余量，保证蓝图合法。
                        float vMaxSeg = Mathf.Min(ModConfig.MaxSegmentMeters.Value, VanillaMaxSegmentMeters) - 0.03f;

                        int vForced;
                        float vSegLen;
                        // 原版路径的拐角节点索引（跨层拐弯保持 90° 角用）；越界视为无拐角
                        int cornerV = (swerveV > 0 && swerveV < fineV - 1) ? swerveV : -1;
                        int vCount = BuildClimbEven(bufV, fineV, begin, end, snaps, capV,
                            vTarget, minV, vMaxSeg, cornerV, out vForced, out vSegLen);
                        if (vCount >= 2)
                        {
                            float radiusV = begin.magnitude > 0.001f ? begin.magnitude : 1f;
                            float vMaxSegU = vMaxSeg / radiusV;
                            // 2.23.14：斜坡分支同样移除 SnapIntermediates（吸附会把 1.45 格小数节距
                            // 量化成 1/2 格交替 → 斜坡带间距同样失效回原版）。
                            EnforceMaxSegment(snaps, ref vCount, capV, vMaxSegU, ref vForced);

                            swerveIndex = Mathf.Clamp(vForced, 0, vCount - 1);
                            __result = vCount;
                            _prefixAppliedThisPath = true;

                            // vSegLen 是几何上的真实每节长度（含爬升），比单位球测量更准确
                            if (cellV > 0.0001f) { _lastK = Mathf.RoundToInt(vSegLen / cellV); }
                            if (VertLogDue())
                            {
                                LogVert(string.Format(
                                    "[TropicBeltSpacing] 垂直抽稀传送带生效：爬升{0:0.##}层 → {1}节 每节约{2:0.000}m({3:0.00}格)",
                                    climbLv, vCount - 1, vSegLen, cellV > 0.0001f ? vSegLen / cellV : 0f));
                            }
                            if (ModConfig.LogSpacing.Value)
                            {
                                NoteApplied(latV, vCells, vTarget, fineV, vCount,
                                    vSegLen, cellV, Mathf.Max(vSegLen, LongestSegment(snaps, vCount) * radiusV));
                            }
                            return false;
                        }
                        // 构造失败（极少）：落到下方 SkipVertical / SkipClimb → 交给原版兜底
                    }
                }
            }

            // ★ 有爬升的路径到这里只剩两种情况：VerticalThin = false，或上面垂直抽稀构造失败。
            //   此时整条交给原版（垂直抽稀正常时不经过这里）。
            if (ModConfig.SkipClimb.Value)
            {
                float climbLevels = Mathf.Abs(end.magnitude - begin.magnitude) / PlanetGrid.kAltGrid;
                if (climbLevels >= ModConfig.ClimbSkipLevels.Value)
                {
                    _prefixAppliedThisPath = true;   // 交给原版 → 后置补丁也不要动
                    return true;
                }
            }

            // ★ 竖直方向（两端几乎同一列、只是高度不同）也可以整条交给原版
            if (ModConfig.SkipVertical.Value)
            {
                float vAngle = Vector3.Angle(begin, end);
                float vLevels = Mathf.Abs(end.magnitude - begin.magnitude) / PlanetGrid.kAltGrid;
                if (vAngle <= ModConfig.VerticalAngleTolerance.Value &&
                    vLevels >= ModConfig.VerticalMinHeightCells.Value)
                {
                    _prefixAppliedThisPath = true;   // 本次已决定交给原版 → 后置补丁也不要动
                    return true;
                }
            }

            _prefixAppliedThisPath = false;
            int cap = snaps.Length - 10;
            if (cap < 2) { return true; }

            // 原版节点（间距约 1 小格 ≈ 1.2566 m）；用同尺寸缓冲，节点数量/路径长度与原版一致
            // （grow-only：不同调用点传入的数组长度交替时不再反复重分配）
            Vector3[] buf = _fineBuffer;
            if (buf == null || buf.Length < snaps.Length)
            {
                buf = new Vector3[snaps.Length];
                _fineBuffer = buf;
            }

            int fineCount;
            int fineSwerve;
            _insideVanilla = true;
            try
            {
                fineCount = __instance.SnapLineNonAlloc(begin, end, path, buf, out fineSwerve);
            }
            finally
            {
                _insideVanilla = false;
            }

            if (fineCount < 2)
            {
                int copy = Mathf.Min(fineCount, cap);
                for (int i = 0; i < copy; i++) { snaps[i] = buf[i]; }
                swerveIndex = fineSwerve;
                __result = copy;
                _prefixAppliedThisPath = true;      // 本次已由前置补丁接管 → 不要再让后置补丁重采样
                return false;
            }

            float target, cells, cellMeters, latDeg, minSeg, maxSeg;
            ComputeTarget(__instance, begin, end,
                out target, out cells, out cellMeters, out latDeg, out minSeg, out maxSeg);

            // ★ 关键：PlanetGrid.SnapLineNonAlloc 的**输出是单位球坐标**
            //   （_snap_once 构造的是 (cosφ·sinλ, sinφ, -cosφ·cosλ)，半径 1），只有输入 begin/end 是世界坐标。
            //   所以米制目标必须换算到单位球尺度再比较；否则尺度差 ~200 倍，节点会被并成 3 个
            //   （这正是日志里 “节点 24->3 实测均长=0.048” 的原因）。
            float radius = begin.magnitude;
            if (radius < 0.001f) { radius = 1f; }
            float targetU = target / radius;
            float minSegU = minSeg / radius;
            float maxSegU = maxSeg / radius;

            // ---------- 严格 90° 的 L 形走线 ----------
            // 原版节点表只用来判断“R 键变体里哪条腿在前”；走线由本模组按两条腿重新构造，
            // 所以拐点必定是节点、永远不会有斜拉的节；两条腿各自把间距等分（首尾同间距）。
            float latB, lonB, latE, lonE, latS, lonS;
            GetLatLon(begin, out latB, out lonB);
            GetLatLon(end, out latE, out lonE);
            int nSwerve = Mathf.Clamp(fineSwerve, 1, Mathf.Max(1, fineCount - 2));
            GetLatLon(buf[nSwerve], out latS, out lonS);
            bool legAIsMeridian = Mathf.Abs(latS - latB) >= Mathf.Abs(WrapDelta(lonS - lonB));

            int cornerIdx;
            int outCount = BuildLPath(__instance, begin, end, latB, lonB, latE, lonE, minSegU,
                legAIsMeridian, ModConfig.BlueprintSafe.Value, targetU, maxSegU, snaps, cap, out cornerIdx);

            // 兜底：某条腿退化时退回原版节点表
            if (outCount < 2 || cornerIdx < 1)
            {
                int copy = Mathf.Min(fineCount, cap);
                for (int i = 0; i < copy; i++) { snaps[i] = buf[i]; }
                swerveIndex = fineSwerve;
                __result = copy;
                _prefixAppliedThisPath = true;      // 已接管（选了原版节点）→ 后置补丁不要再动
                return false;
            }

            // 安全网：间距永远 ≥ 原版间距（1 小格），所以输出节点数正常情况下一定 ≤ 原版节点数。
            // 一旦明显多于原版（或已经顶到数组容量），说明这次的尺度/几何算出界了 ——
            // 这种情况会把数组写满、腿末端（连接点）写不进去，表现就是“拉不出传送带/连不上”。
            // 直接退回原版节点，保证一定能连上。
            if (outCount > fineCount * 2 + 4 || outCount >= cap - 1)
            {
                int copy = Mathf.Min(fineCount, cap);
                for (int i = 0; i < copy; i++) { snaps[i] = buf[i]; }
                swerveIndex = fineSwerve;
                __result = copy;
                _prefixAppliedThisPath = true;      // 已接管（回退成原版节点）→ 后置补丁不要再动
                if (RareLogDue())
                {
                    LogRare(string.Format(
                        "[TropicBeltSpacing] 几何异常已回退原版节点：latB={0:0.000} lonB={1:0.000} latE={2:0.000} lonE={3:0.000} " +
                        "腿序(经线在前)={4} 目标={5:0.000}m 原版节点={6} 本模组节点={7}",
                        latB, lonB, latE, lonE, legAIsMeridian, target, fineCount, outCount));
                }
                return false;
            }

            // ★ 2.23.14 修复「间距失效回原版」：移除 SnapIntermediates（中间节点吸附到行星网格）。
            //   原因：本模组自由间距的节点本来就是【离格的小数位置】（1.6~1.8 格），这是功能的核心；
            //   而游戏 PlanetGrid.SnapTo 会把节点逐个吸附到最近的【整数小格顶点】——
            //   1.77 格的节距吸附后变成 1 格 / 2 格交替：2 格(2.51m)超过 √5.3 的节被 EnforceMaxSegment
            //   从中点劈开，中点再次吸附恰好落回被跳过的整数格点 → 最终输出与原版 1 格逐点一致，
            //   表现为「开启间距也完全不生效」（2.23.x 回归，独立版无此问题）。
            //   吸附当时想解决的「保存蓝图后断带」应交给粘贴/保存链路处理，不能吸附实时路径节点。

            // 合并过短的节（< minSeg）——★ 全路径版（2.23.x）：
            // 旧实现只合并尾部残差；实测“高于 2 层 + Shift 保持高度 + 90° 拐弯”时，
            // 腿交界/拐角附近也会产生 <0.4m 的节（游戏判 TooClose 拒建，靠强制连接
            // 硬放行 → 表现为“部分传送带间隔太近”）。现在从头到尾扫描：与前一保留点
            // 距离 < minSegU 的节点丢弃；首、末、拐角三个节点永不丢弃。丢弃产生的
            // 较长节由下方 EnforceMaxSegment 兜底劈开（劈开的节 ≥ maxSeg/2 > minSeg）。
            int cornerWork = cornerIdx;
            int w = 1;
            for (int i = 1; i < outCount; i++)
            {
                if (i != cornerWork && i != outCount - 1 &&
                    Vector3.Distance(snaps[w - 1], snaps[i]) < minSegU)
                {
                    if (i < cornerWork) { cornerWork--; }   // 丢弃的节点在拐角之前 → 拐角索引左移
                    continue;
                }
                snaps[w++] = snaps[i];
            }
            outCount = w;
            cornerIdx = cornerWork;

            // 最后一道保险：任何超过 √5.3 的节都劈开（合并出的长节在这里兜底）
            int forcedOut = cornerIdx;
            EnforceMaxSegment(snaps, ref outCount, cap, maxSegU, ref forcedOut);
            cornerIdx = forcedOut;   // 劈开可能再次移动拐角索引，以更新后的为准

            swerveIndex = Mathf.Clamp(cornerIdx, 0, outCount - 1);
            __result = outCount;
            _prefixAppliedThisPath = true;

            // 统计只算一遍（原来平均/最长各算两次）
            float avgU = AverageSegment(snaps, outCount);

            // 记录实际生效的“当地格数”（面板显示用）
            if (cellMeters > 0.0001f)
            {
                _lastK = Mathf.RoundToInt(avgU * radius / cellMeters);
            }

            // 只有开启日志时才做统计与拼串（NoteApplied 内部再按 1 秒节流）
            if (ModConfig.LogSpacing.Value)
            {
                NoteApplied(latDeg, cells, target, fineCount, outCount,
                    avgU * radius, cellMeters,
                    LongestSegment(snaps, outCount) * radius);
            }
            return false;
        }

        // ---------------------------------------------------------------- 后置补丁：PlanetAuxData.SnapLineNonAlloc

        /// <summary>
        /// 前置补丁没跑到时（别的 mod 接管了节点生成）的兜底：把现有节点表按目标间距重采样。
        /// 节点过密会被抽稀、过稀会被加密，始终不依赖任何其它模组。
        /// </summary>
        public static void Postfix(PlanetAuxData __instance, Vector3 begin, Vector3 end, int path, bool geodesic,
            bool begin_flat, Vector3[] snaps, bool forceVertical, ref float maxGridSlope, bool useOldPath,
            ref int __result)
        {
            if (!ModConfig.EnableSpacing.Value) { return; }

            if (_prefixAppliedThisPath)
            {
                _prefixAppliedThisPath = false;
                return;
            }
            if (__instance == null || snaps == null) { return; }

            // ★ 亚格距强制连接：两端传送带接口落在**同一个网格单元内**（间隔 <1 格）时，
            //   原版网格行走退化成 1 个点（count==1）—— 游戏没有任何格子可以放置连接带，
            //   所以无论怎么判「太近」都无法连接（X 差 0.86 格就是这种情况）。
            //   对称于游戏自带的「竖直 count==1 → 直接输出 [begin,end] 直接连接」机制：
            //   这里检测到 count==1 且两端距离 ≥0.25m 时，直接输出 [begin,end] 两个世界节点，
            //   强迫游戏按直接连接机制建成这节短带（X/Y 比例保持不变，距离多短都连）。
            if (ModConfig.VerticalThin.Value && __result == 1)
            {
                float gap = Vector3.Distance(begin, end);
                if (gap >= 0.25f)
                {
                    snaps[0] = begin;
                    snaps[1] = end;
                    __result = 2;
                    if (RareLogDue())
                    {
                        LogRare("[TropicBeltSpacing] 强制连接(亚格距)：两端相距 " + gap.ToString("0.000") +
                                "m（<1 格）→ 直接连接");
                    }
                    return;
                }
            }

            // ★ 垂直抽稀（Z 轴直接连接机制）：X/Y 不变，只把高度差均分成 ≤ VerticalThinMaxCells 格的节。
            //   原版机制：Z 轴高度差 ≤1.5 格时两端「直接连接」（count==1 专门分支只输出 begin/end）；
            //   超过才会按「每层 1 节」重算。这里对同列爬升的**任意节点数结果**统一改写：
            //   X/Y 线性插值（同列 → 完全不变），只有 Z（半径）线性分布，
            //   每节高度 = 高度差/n ≤ 1.45 格 < 1.5 格阈值 → 每一段都走「直接连接」→ 抽稀生效。
            if (ModConfig.VerticalThin.Value)
            {
                float drV = Mathf.Abs(end.magnitude - begin.magnitude);
                float deltaV = (begin.normalized - end.normalized).magnitude;
                if (deltaV <= 0.006f && drV / PlanetGrid.kAltGrid >= ModConfig.VerticalMinHeightCells.Value &&
                    __result >= 2)
                {
                    float tV2, cellsV2, cellV2, latV2, minV2, maxV2;
                    ComputeTarget(__instance.activeGrid, begin, end,
                        out tV2, out cellsV2, out cellV2, out latV2, out minV2, out maxV2);
                    float maxHeight = Mathf.Clamp(ModConfig.VerticalThinMaxCells.Value, 0.5f, 3f) * cellV2;
                    int nV = Mathf.CeilToInt(drV / Mathf.Max(0.001f, maxHeight));
                    if (nV < 1) { nV = 1; }
                    int capV = snaps.Length - 10;
                    if (nV + 1 > capV) { nV = capV - 1; }
                    if (nV < 1) { return; }   // 容量异常（snaps 过小）：钳出非正 nV 会产生 NaN/负节点数，直接放弃
                    for (int i = 0; i <= nV; i++)
                    {
                        float t = i / (float)nV;
                        snaps[i] = begin + (end - begin) * t;   // X/Y 不变，只有 Z（半径）线性变化
                    }
                    __result = nV + 1;
                    if (VertLogDue())
                    {
                        LogVert(string.Format(
                            "[TropicBeltSpacing] 垂直抽稀传送带生效(Z轴)：爬升{0:0.##}层 → {1}节 每节约{2:0.000}m({3:0.00}格)",
                            drV / PlanetGrid.kAltGrid, nV, drV / nV, cellV2 > 0.0001f ? (drV / nV) / cellV2 : 0f));
                    }
                    return;
                }
            }

            // 走到这里说明 PlanetGrid.SnapLineNonAlloc 没被本模组的前置补丁处理过
            // （通常是别的模组接管了节点生成），提示用户
            if (!_fallbackWarned)
            {
                _fallbackWarned = true;
                FallbackStatus = "节点生成：本次不是本模组前置补丁生成的（常见于原版测地线模式的 R 变体），已由兜底重采样处理";
                Plugin.LogInfo("[TropicBeltSpacing] " + FallbackStatus +
                               " —— 建议关掉那个模组的路径功能，或保持 Spacing/UseVanillaGridPath = true 让本模组接管。");
            }

            int count = __result;
            if (count < 2 || count > snaps.Length) { return; }

            float target, cells, cellMeters, latDeg, minSeg, maxSeg;
            ComputeTarget(__instance.activeGrid, begin, end,
                out target, out cells, out cellMeters, out latDeg, out minSeg, out maxSeg);

            // 自动识别节点表尺度：节点模长 ≈ 1 而星球半径远大于 1 → 单位球坐标
            float mag = 0f;
            for (int i = 0; i < count; i++) { mag += snaps[i].magnitude; }
            mag /= count;
            float worldRadius = begin.magnitude;
            float scale = 1f;
            if (worldRadius > 2f && mag < 2f) { scale = worldRadius; }
            float targetS = target / scale;
            float minSegS = minSeg / scale;
            float maxSegS = maxSeg / scale;
            Vector3 beginS = scale > 1.0001f ? begin.normalized : begin;
            Vector3 endS = scale > 1.0001f ? end.normalized : end;

            // ★ 远距离延伸（ExtendReach，默认开）：原版网格行走最多 256 点，
            //   1 格间距下约 322m 就到顶 —— 更远的传送带拖不到、连不上。
            //   这里从已行走路径的末端沿大圆**按当前分带间距**继续延伸，
            //   直到接近终点或点数用完（可达 ≈ 256 × 1.6~1.8 格 ≈ 580m），
            //   末端节点精确落在终点上 → 两端有传送带就能直接连上。
            //   ★ 每一节都保证 ≤ maxSeg（√5.3−3cm）：步数不足时按上限加密；
            //     容量裁剪后仍放不下合法间距时放弃延伸（绝不允许输出 TooFar 的节）。
            if (ModConfig.ExtendReach.Value && !ModConfig.BlueprintSafe.Value && count >= 2 && count < snaps.Length - 10)
            {
                float radiusNow = snaps[count - 1].magnitude;
                Vector3 lastDir = snaps[count - 1].normalized;
                Vector3 endDir = end.normalized;
                float remainRad = Vector3.Angle(lastDir, endDir) * Mathf.Deg2Rad;
                // ★ 单位球模式修正：snaps 表可能是单位球坐标（radiusNow≈1，此时 remainRad 只是弧度），
                //   而 target/maxSeg/cellMeters 是世界米——必须乘回 scale 换算成世界米再比较，
                //   否则单位球模式下剩余弧长（≤π）被当成米，步数/上限判定全错（巨节或静默失效）。
                float remainM = remainRad * radiusNow * scale;
                if (remainM > cellMeters * 1.2f)
                {
                    int capE = snaps.Length - 10;
                    int steps = Mathf.FloorToInt(remainM / Mathf.Max(0.001f, target));
                    if (steps > 0)
                    {
                        // 按上限加密：floor 一步可能在剩余 (target, 2×target) 区间里生成一条超限长节
                        int minSteps = Mathf.CeilToInt(remainM / Mathf.Max(0.001f, maxSeg));
                        if (steps < minSteps) { steps = minSteps; }
                        if (count + steps > capE) { steps = capE - count; }
                        // 裁剪后若每节仍会超过 maxSeg，说明剩余容量不足以合法走到终点 → 放弃延伸，
                        // 保持原样（与“未启用延伸”一致），绝不输出必然 TooFar 的路径。
                        if (steps > 0 && remainM / steps <= maxSeg)
                        {
                            for (int i = 1; i <= steps; i++)
                            {
                                float t = (float)i / steps;
                                Vector3 dir = Vector3.Slerp(lastDir, endDir, t).normalized;
                                snaps[count] = dir * radiusNow;   // 维持当前高度，末端由连接判定吸附
                                count++;
                            }
                            // 末端节点 = 游戏给出的精确连接点（目标传送带的接口），保证能连上
                            snaps[count - 1] = (scale > 1.0001f ? end.normalized : end);
                            __result = count;
                            if (VertLogDue())
                            {
                                LogVert("[TropicBeltSpacing] 远距离延伸：路径向终点延长 " + remainM.ToString("0") +
                                        "m → 共 " + (count - 1) + "节（原版上限约 322m）");
                            }
                            return;   // 已按分带间距均分，无需再重采样
                        }
                    }
                }
            }

            if (ModConfig.BlueprintSafe.Value)
            {
                // 蓝图安全模式：不改动间距，只在必要时把超过原版上限的节劈开（避免 TooFar）
                int capS = snaps.Length - 10;
                if (capS < 2) { return; }
                int cnt2 = count;
                int forced3 = 0;
                EnforceMaxSegment(snaps, ref cnt2, capS, maxSegS, ref forced3);
                if (cnt2 != count)
                {
                    __result = cnt2;
                    // 统计/拼串实参只在日志开启时求值（其余调用点同款门控；
                    // NoteApplied 内部仍会 _appliedCount++，关闭日志时 0 实参只影响日志文本）
                    NoteApplied(latDeg, cells, target, count, cnt2,
                        ModConfig.LogSpacing.Value ? AverageSegment(snaps, cnt2) * scale : 0f, cellMeters,
                        ModConfig.LogSpacing.Value ? LongestSegment(snaps, cnt2) * scale : 0f);
                }
                return;
            }

            float avg = AverageSegment(snaps, count);
            if (avg >= targetS * 0.9f && avg <= targetS * 1.1f) { return; }   // 已经在目标附近，不动

            int cap = snaps.Length - 10;
            if (cap < 2) { return; }

            Vector3[] tmp = _tempBuffer;
            if (tmp == null || tmp.Length < snaps.Length)
            {
                tmp = new Vector3[snaps.Length];
                _tempBuffer = tmp;
            }

            int forcedOut;
            int n = Resample(snaps, count, tmp, cap, targetS, minSegS, maxSegS, -1, out forcedOut);
            if (n < 2) { return; }

            // 安全网：正常重采样只会让节点变少或略增；一旦暴涨（说明尺度/几何算错），保持原样不动
            if (n > count * 2 + 8 || n >= cap - 1)
            {
                if (RareLogDue())
                {
                    LogRare(string.Format(
                        "[TropicBeltSpacing] 后置重采样异常已跳过：节点 {0}->{1} 目标={2:0.000}m scale={3:0.0}",
                        count, n, target, scale));
                }
                return;
            }

            for (int i = 0; i < n; i++) { snaps[i] = tmp[i]; }
            int forced2 = 0;
            EnforceMaxSegment(snaps, ref n, cap, maxSegS, ref forced2);
            ProtectEnds(snaps, ref n, cap, beginS, endS, maxSegS, ref forced2);
            __result = n;

            // 只有开启日志时才做统计与拼串（NoteApplied 内部再按 1 秒节流）
            if (ModConfig.LogSpacing.Value)
            {
                NoteApplied(latDeg, cells, target, count, n, AverageSegment(snaps, n) * scale, cellMeters,
                    LongestSegment(snaps, n) * scale);
            }
        }
    }
}
