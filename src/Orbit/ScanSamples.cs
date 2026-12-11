using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 一次扫描的时间采样（预计算）：720 时刻均匀铺满指定周期（默认公转周期；
    /// 射线接收器传自转周期 = 当前季节单日平均，m19886）。
    /// 位姿全部由 PlanetData.PredictUPose + runtimeRotation 给出，自然包含轨道倾角、
    /// 地轴倾角、偏心率、潮汐锁定（rotationPeriod == orbitalPeriod 不退化）与双星几何；
    /// 恒星光度取自当前恒星自身属性（lumino），双星系统不崩溃。
    /// </summary>
    public class ScanSamples
    {
        public int count;
        public VectorLF3[] planetPos;     // 当前行星位置（世界，恒星系坐标）
        public Quaternion[] rot;          // 行星运行时姿态（世界←本地，m18641 弹射器站点仰角需要正向旋转）
        public Quaternion[] invRot;       // 行星运行时姿态的逆四元数
        public Vector3[] sunLocal;        // 本地（行星坐标系）单位太阳方向
        public VectorLF3[] otherPos;      // 其它行星位置（世界），用于遮挡判定
        public double[] otherRadius;
        public int othersPerSample;       // 每时刻的遮挡天体数（0 = 未启用遮挡）
        public VectorLF3 starPos;         // 星心位置（恒星视为静止）

        /// <summary>构建采样；withOcclusion=false 时不收集其它行星（接收器扫描不需要）。
        /// periodOverride &gt; 1 时用它替代公转周期（昼夜采样铺满自转周期，m18521）。</summary>
        public static ScanSamples Build(PlanetData planet, int sampleCount, bool withOcclusion, double periodOverride = 0.0)
        {
            ScanSamples s = new ScanSamples();
            s.count = sampleCount;
            s.planetPos = new VectorLF3[sampleCount];
            s.rot = new Quaternion[sampleCount];
            s.invRot = new Quaternion[sampleCount];
            s.sunLocal = new Vector3[sampleCount];
            s.starPos = planet.star.uPosition;

            StarData star = planet.star;
            bool collect = withOcclusion && star != null && star.planets != null;
            // 遮挡天体集合与时刻无关（只取决于行星属性），先确定性地收集一次，
            // 使每时刻的写入区间固定为 [i*n, i*n+n) —— 天然并行安全（用户 m01353 性能优化①）
            List<PlanetData> otherPlanets = new List<PlanetData>();
            if (collect)
                for (int p = 0; p < star.planetCount; p++)
                {
                    PlanetData op = star.planets[p];
                    if (op != null && op.id != planet.id && op.radius > 1f) otherPlanets.Add(op);
                }
            int nOthers = otherPlanets.Count;
            s.otherPos = new VectorLF3[nOthers * sampleCount];
            s.otherRadius = new double[nOthers * sampleCount];

            double t0 = GameMain.gameTime;
            // 公转周期兜底：异常小值按 1 小时处理，避免 720 个时刻挤在同一瞬间；
            // periodOverride > 1 时铺满指定周期（昼夜模式 = 自转周期）
            double period = periodOverride > 1.0 ? periodOverride
                : (planet.orbitalPeriod > 1.0 ? planet.orbitalPeriod : 3600.0);
            Parallel.For(0, sampleCount, i =>
            {
                double t = t0 + period * i / sampleCount;
                VectorLF3 pos; Quaternion rot;
                planet.PredictUPose(t, out pos, out rot);
                s.planetPos[i] = pos;
                s.rot[i] = rot;
                Quaternion inv = Quaternion.Inverse(rot);
                s.invRot[i] = inv;
                VectorLF3 sunW = s.starPos - pos;
                double m = sunW.magnitude;
                if (m > 1.0) sunW = sunW / m;
                Vector3 sunLocal = inv * new Vector3((float)sunW.x, (float)sunW.y, (float)sunW.z);
                s.sunLocal[i] = sunLocal.normalized;

                int baseIdx = i * nOthers;
                for (int p = 0; p < nOthers; p++)
                {
                    VectorLF3 opos; Quaternion orot;
                    otherPlanets[p].PredictUPose(t, out opos, out orot);
                    s.otherPos[baseIdx + p] = opos;
                    s.otherRadius[baseIdx + p] = otherPlanets[p].radius;
                }
            });
            s.othersPerSample = nOthers;
            return s;
        }

        /// <summary>采样窗口类型：Orbital=公转周期（默认），RotationDay=单自转周期（射线接收器单日平均，m19886），Joint=公转×自转联合周期（弹射器发射窗口）。</summary>
        public enum SampleWindowMode
        {
            Orbital = 0,
            RotationDay = 1,
            Joint = 2,
        }

        /// <summary>
        /// 带缓存的采样构建（性能优化②）：同行星 + 同遮挡开关 + 同窗口类型 + 距上次构建不足 1 个采样步
        /// 时直接复用——连续点"计算"或切页签不重复预测 720 时刻位姿。
        /// RotationDay 时采样铺满自转周期（当前季节单日平均，射线接收器用，m19886）：
        /// 快自转行星全年平均所有纬度≈50%（昼夜对每纬度一视同仁），只有单日窗口能给出纬度梯度；
        /// 潮汐锁定行星 rotationPeriod == orbitalPeriod，与 Orbital 窗口结果一致。
        /// Joint 时采样铺满 OrbitMath.JointPeriod（公转×自转最小公共周期，不可通约退化为会合周期）：
        /// 发射窗口同时受公转位置与自转相位影响（EjectorElevSin 依赖 rot[i]），必须铺满两者，
        /// 否则评分随点击时刻漂移（离线实证：r=3.17 躺平行星单点位差 6.5%、相位平移偏差 15%）。
        /// Orbital（默认）铺满公转周期（旧行为，仅用于未迁移调用点）。
        /// </summary>
        public static class SampleCache
        {
            private static int _planetId = -1;
            private static bool _occ;
            private static int _n;
            private static SampleWindowMode _mode;
            private static double _cadence;
            private static double _t0;
            private static ScanSamples _cached;

            public static ScanSamples Get(PlanetData planet, int sampleCount, bool withOcclusion, SampleWindowMode mode = SampleWindowMode.Orbital)
            {
                double pOrb = planet.orbitalPeriod > 1.0 ? planet.orbitalPeriod : 3600.0;
                double cadence;
                switch (mode)
                {
                    case SampleWindowMode.RotationDay:   // m19886 单日窗口（射线接收器）
                        cadence = planet.rotationPeriod > 1.0 ? planet.rotationPeriod : pOrb;
                        break;
                    case SampleWindowMode.Joint:         // 公转×自转联合周期（弹射器发射窗口）
                        cadence = OrbitMath.JointPeriod(planet.orbitalPeriod, planet.rotationPeriod);
                        break;
                    default:                             // Orbital
                        cadence = pOrb;
                        break;
                }
                if (_cached != null && _planetId == planet.id && _occ == withOcclusion && _mode == mode &&
                    _n == sampleCount && Math.Abs(GameMain.gameTime - _t0) < cadence / sampleCount &&
                    Math.Abs(_cadence - cadence) < 1.0)   // 同行星周期变化（如季相推进）时强制重建
                    return _cached;
                ScanSamples s = Build(planet, sampleCount, withOcclusion,
                    mode != SampleWindowMode.Orbital ? cadence : 0.0);
                _cached = s; _planetId = planet.id; _occ = withOcclusion; _mode = mode; _cadence = cadence;
                _n = sampleCount; _t0 = GameMain.gameTime;
                return s;
            }
        }

        /// <summary>样本 sampleIndex 的其它天体数据起始下标（连续 othersPerSample 个）。</summary>
        public int OtherStart(int sampleIndex)
        {
            return sampleIndex * othersPerSample;
        }
    }

    /// <summary>网格上单个点位（经纬度 + 平均评分）。</summary>
    public class GridResult
    {
        public float latDeg;
        public float lonDeg;
        public float score;       // 0~1：接收器为平均效率，弹射器为窗口占比
    }

    /// <summary>一次扫描的最终输出（最优纬度带 + Top 点位 + 带内统计）。</summary>
    public class ScanOutput
    {
        public GridResult best;
        public List<GridResult> top = new List<GridResult>();
        public float bestBandLat;       // 最优 15° 纬度带中心
        public float bestBandTop;       // 最优纬度带上边界（如 90）
        public float bestBandBot;       // 最优纬度带下边界（如 75）→ "北纬 75°~90°"
        public float bestBandScore;     // 带内平均评分
        public float equatorScore;
        public float polarScore;
        public float[] bandAvg;           // 15° 纬度带均值，索引 0=+90~75° … 11=−75~−90°（用户 m01099 柱状图）
        public bool done;
        public string advice = "";
    }

    /// <summary>
    /// 分帧网格扫描基类：纬度 -90..90 每 3° 一行 × 经度每 3° 一列，逐点对 720 时刻求均值。
    /// 每帧最多推进 latRowsPerFrame 行（UI 层传 4，规格要求每帧 ≤4 纬度步），游戏不冻结。
    /// </summary>
    public abstract class SteppedGridScanner
    {
        public const int LatStepDeg = 3;
        public const int LonStepDeg = 3;
        public const int LatRows = 61;   // -90..90 每 3°
        public const int LonCols = 120;  // 0..357 每 3°

        public ScanSamples samples;
        protected int _lat;              // 当前行（-90..90），&gt;90 表示完成
        protected ScanOutput _out;
        protected float[,] _grid;

        public ScanOutput Output { get { return _out; } }
        public bool Finished { get { return _lat > 90; } }
        public int CurrentLat { get { return Math.Min(_lat, 90); } } // m01692：末步 _lat 会冲到 93，显示钳制

        public virtual void Start(ScanSamples s)
        {
            samples = s;
            _lat = -90;
            _out = new ScanOutput();
            _grid = new float[LatRows, LonCols];
        }

        /// <summary>每帧推进若干纬度行；返回 true 表示扫描完成。</summary>
        public bool Step(int latRowsPerFrame)
        {
            for (int r = 0; r < latRowsPerFrame && _lat <= 90; r++, _lat += LatStepDeg)
            {
                int li = (_lat + 90) / LatStepDeg;
                int lat = _lat; // 本行纬度（_lat 在 for 尾部才自增，闭包内读到的是当前值）
                // 经度列间无共享写（_grid 每格独立），按列并行；SamplePoint 只读 samples（性能优化①）
                Parallel.For(0, LonCols, lj =>
                {
                    float lon = lj * LonStepDeg;
                    Vector3 zenith = OrbitMath.LatLonToDir(lat, lon);
                    float sum = 0f;
                    for (int i = 0; i < samples.count; i++)
                        sum += SamplePoint(i, zenith, lon);
                    _grid[li, lj] = samples.count > 0 ? sum / samples.count : 0f;
                });
            }
            if (_lat > 90)
            {
                FinalizeScan();
                return true;
            }
            return false;
        }

        /// <summary>单个（时刻, 天顶方向）的评分：接收器为强度，弹射器为 0/1。</summary>
        protected abstract float SamplePoint(int i, Vector3 zenith, float lon);

        protected void FinalizeScan()
        {
            var all = new List<GridResult>(LatRows * LonCols);
            for (int li = 0; li < LatRows; li++)
            {
                float lat = li * LatStepDeg - 90;
                for (int lj = 0; lj < LonCols; lj++)
                {
                    GridResult g = new GridResult();
                    g.latDeg = lat;
                    g.lonDeg = lj * LonStepDeg;
                    g.score = _grid[li, lj];
                    all.Add(g);
                }
            }
            all.Sort(delegate (GridResult a, GridResult b) { return b.score.CompareTo(a.score); });
            _out.best = all[0];
            _out.top.Clear();
            for (int i = 0; i < all.Count && _out.top.Count < 5; i++)
            {
                GridResult g = all[i];
                // 与已收录 Top 点球面距离 ≥15° 才收录，避免同一片区域连排占满 Top5
                bool dup = false;
                for (int t = 0; t < _out.top.Count; t++)
                {
                    float ang = Vector3.Angle(
                        OrbitMath.LatLonToDir(_out.top[t].latDeg, _out.top[t].lonDeg),
                        OrbitMath.LatLonToDir(g.latDeg, g.lonDeg));
                    if (ang < 15f) { dup = true; break; }
                }
                if (!dup) _out.top.Add(g);
            }

            // 最优纬度带：按 15° 纬度带聚合的带内平均评分，取最高（用户 m01437：直接给出"从哪到哪"）
            const int bandDeg = 15;
            float bestBand = -1f;
            int bestB = 180 / bandDeg / 2;
            float eqSum = 0f, eqN = 0f, poSum = 0f, poN = 0f;
            float[] bandSum = new float[180 / bandDeg];
            int[] bandN = new int[180 / bandDeg];
            for (int li = 0; li < LatRows; li++)
            {
                float rowSum = 0f;
                for (int lj = 0; lj < LonCols; lj++) rowSum += _grid[li, lj];
                float rowAvg = rowSum / LonCols;
                float lat = li * LatStepDeg - 90;
                if (Mathf.Abs(lat) <= LatStepDeg) { eqSum += rowAvg; eqN++; }
                if (Mathf.Abs(lat) >= 60f) { poSum += rowAvg; poN++; }
                int b = Mathf.Clamp((int)((90f - lat) / bandDeg), 0, bandSum.Length - 1);
                bandSum[b] += rowAvg; bandN[b]++;
            }
            for (int b = 0; b < bandSum.Length; b++)
            {
                float avg = bandN[b] > 0 ? bandSum[b] / bandN[b] : 0f;
                if (avg > bestBand) { bestBand = avg; bestB = b; }
            }
            _out.bandAvg = new float[bandSum.Length];
            for (int b = 0; b < bandSum.Length; b++) _out.bandAvg[b] = bandN[b] > 0 ? bandSum[b] / bandN[b] : 0f;
            _out.bestBandTop = 90 - bestB * bandDeg;
            _out.bestBandBot = _out.bestBandTop - bandDeg;
            _out.bestBandLat = (_out.bestBandTop + _out.bestBandBot) * 0.5f;
            _out.bestBandScore = bestBand;
            _out.equatorScore = eqN > 0 ? eqSum / eqN : 0f;
            _out.polarScore = poN > 0 ? poSum / poN : 0f;
            _out.done = true;
            FinishScan();
        }

        protected virtual void FinishScan() { }
    }
}
