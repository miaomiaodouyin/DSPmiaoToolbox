using System;
using System.Text;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 射线接收器效率扫描（spec: gamma-receiver-calc）：
    /// 对 720 个采样时刻逐点计算 strength = clamp01(6·dot + 0.5)
    /// （规格全式 (dot + 0.8×云覆盖 + 透镜增益)×6 + 0.5 在"无云、无透镜"规划假设下的退化式），
    /// 太阳方向量取自 PlanetData.PredictUPose + runtimeRotation；强度权重为连续评分，而非硬阈值。
    /// m19886：采样窗口 = 自转周期（当前季节单日平均）——快自转行星全年平均时昼夜对所有纬度
    /// 均分（全带≈50%，用户新存档复现），只有单日窗口能给出纬度梯度；潮汐锁定行星两种窗口一致。
    /// 输出：全行星最优点位、Top5、最优纬度带（带内均值）、赤道/极区均值对比。
    /// </summary>
    public class GammaScanner : SteppedGridScanner
    {
        /// <summary>扫描的行星（建模为无云覆盖、无引力透镜，距离衰减与云层遮蔽不建模，规格已注明假设）。</summary>
        public PlanetData planet;

        /// <summary>戴森球尺寸因子（IL 取证 dump\gamma-strength-il.txt L213–241 / L17–32）：
        /// RequestDysonSpherePower 在球存在时传 grossRadius/(sunDistance×40000)，EnergyCap_Gamma_Req IL_0042 把它
        /// 直接加到 dot 上再 ×6+0.5 截断——全包后全球饱和到 100%（用户 m01190 指正）。无球时为 0。</summary>
        public float sphereFactor;

        /// <summary>扫描目标行星（m18922 用户：星系评分逐行星扫描时注入；此前 Start 写死 GameMain.localPlanet，
        /// 评分榜所有行星都用了本地行星的 sunDistance——距恒星近的行星本应因球半径/sunDistance≥1/12 饱和 100%，
        /// 却被算成 ~71%）。null = 本地行星（CalcGamma 页签行为不变）。</summary>
        public PlanetData target;

        public override void Start(ScanSamples s)
        {
            base.Start(s);
            this.planet = target != null ? target : GameMain.localPlanet;
            sphereFactor = 0f;
            DysonSphere sphere = planet != null && planet.factory != null ? planet.factory.dysonSphere : null;
            if (sphere == null && GameMain.data != null && planet != null && planet.star != null)
                sphere = GameMain.data.dysonSpheres[planet.star.index];
            if (sphere != null && planet != null && planet.sunDistance > 0.0)
                sphereFactor = (float)(sphere.grossRadius / (planet.sunDistance * 40000.0));
        }

        /// <summary>单点评分 = 射线接收器瞬时强度（0~1，乘数开/关无关——只评几何效率）。</summary>
        protected override float SamplePoint(int i, Vector3 zenith, float lon)
        {
            float dot = Vector3.Dot(samples.sunLocal[i].normalized, zenith.normalized);
            // m07713：斜率跟随滑条倍率（6×rate）——与 OrbitMath.GammaStrength 同口径
            return OrbitMath.Clamp01((dot + sphereFactor) * GammaAngleRateFeature.EffectiveSlope() + OrbitMath.StrengthOffset);
        }

        protected override void FinishScan()
        {
            StringBuilder sb = new StringBuilder();
            // m19886（用户新存档全 50% 复现）：obliquity 生成端单位就是度（gen：(rand-0.5)×39.9/80/60，
            // 奇点 ±70/±30），不再乘 Rad2Deg（旧代码把 4.0° 显示成 228°）
            float declination = planet != null ? planet.obliquity : 0f;
            ScanOutput o = Output;
            sb.AppendFormat(L10n.T("最优点位：纬度 {0:F1}°，经度 {1:F1}°（平均效率 {2:P1}）",
                "Best spot: lat {0:F1}°, lon {1:F1}° (avg efficiency {2:P1})"), o.best.latDeg, o.best.lonDeg, o.best.score);
            sb.AppendLine();
            sb.AppendFormat(L10n.T("最优纬度带：{0}{1:F0}°~{2:F0}°（带内平均 {3:P1}）；赤道均值 {4:P1}；极区均值 {5:P1}",
                "Best latitude band: {0}{1:F0}°~{2:F0}° (band avg {3:P1}); equator avg {4:P1}; polar avg {5:P1}"),
                o.bestBandBot < -0.01f ? L10n.T("南纬 ", "S ") : L10n.T("北纬 ", "N "), Mathf.Abs(o.bestBandBot), Mathf.Abs(o.bestBandTop),
                o.bestBandScore, o.equatorScore, o.polarScore);
            sb.AppendLine();
            // m19886：按自转/公转比分流解释——快自转行星（窗口=单日）梯度来自季节偏差；
            // 慢自转/潮汐锁定（窗口≈全年）保留极点最优的原解释
            double spinPerYear = planet != null && planet.rotationPeriod > 1.0 && planet.orbitalPeriod > 1.0
                ? planet.orbitalPeriod / planet.rotationPeriod : 1.0;
            if (spinPerYear >= 1.5)
            {
                sb.AppendFormat(L10n.T(
                    "快自转行星（自转 {0:F1} 圈/公转）：全年视角各纬度日照均分（≈50%）；本图按单个自转周期（当前季节）计算，" +
                    "差异来自地轴倾角 {1:F1}° + 轨道倾角的季节偏差，偏夏季的半球略高。这类行星纬度影响小，按上图微差选点即可；" +
                    "半年后季节反转，最优半球随之对调。",
                    "Fast rotator ({0:F1} spins/orbit): over a full year every latitude gets an equal share of daylight (~50%). " +
                    "This chart averages one rotation period (current season): the spread comes from the seasonal bias of axial tilt {1:F1}° + orbit inclination — the summer hemisphere scores slightly higher. Latitude matters little here; follow the chart's small differences. Half a year later the seasons flip and the best hemisphere swaps."),
                    spinPerYear, Mathf.Abs(declination));
            }
            else
            {
                sb.AppendFormat(L10n.T("行星地轴倾角 {0:F1}°：按规则星球，太阳能板/接收器常设于纬度 ±{0:F0}° 附近收益最高；极点云覆盖建模未计入，结果供参考。",
                    "Planet axial tilt {0:F1}°: on regular planets, solar panels/receivers pay best near ±{0:F0}° latitude; polar cloud coverage is not modeled — results are indicative."),
                    Mathf.Abs(declination));
                sb.AppendLine();
                sb.AppendLine(L10n.T("极点为何最高：本体 IL（EnergyCap_Gamma_Req）为 clamp01((dot+云+增益)×6+0.5)，太阳仰角仅 >4.8° 即满功率；" +
                    "极点全天连续受光，赤道却有黑夜（约 50%）。两极不对称来自回归线摆动偏南（地轴倾角+轨道倾角叠加）。",
                    "Why the pole wins: the game's IL (EnergyCap_Gamma_Req) is clamp01((dot+cloud+lens)×6+0.5) — full power as soon as sun elevation exceeds 4.8°; " +
                    "the pole gets continuous daylight while the equator has nights (~50%). Polar asymmetry comes from the tropics swinging south (axial tilt + orbital inclination combined)."));
            }
            sb.AppendLine();
            // 潮汐锁定提示（用户 m01214/m01222）：太阳方向在行星本地系恒定；
            // 但若戴森球已全包饱和（sphereFactor≥1/12），按全包计算——全球满效率，锁定几何不再影响效率
            bool locked = planet != null &&
                Mathf.Abs((float)(planet.rotationPeriod - planet.orbitalPeriod)) < 1f &&
                planet.rotationPeriod > 1.0;
            if (locked && samples.count > 0)
            {
                Vector3 sun = samples.sunLocal[samples.count / 2].normalized; // 全时刻相同
                float sLat, sLon;
                OrbitMath.DirToLatLon(sun, out sLat, out sLon);
                float halfBand = Mathf.Acos(1f / 12f) * Mathf.Rad2Deg;
                if (sphereFactor >= 1f / 12f)
                {
                    sb.AppendFormat(L10n.T("潮汐锁定 + 戴森球全包：按全包计算（加法项 {0:F3}≥1/12）——全球满效率 100%，" +
                        "直射点（纬度 {1:F1}°，经度 {2:F1}°）与昼夜面不影响效率，任意经纬度可建。",
                        "Tidal lock + complete sphere: computed as fully wrapped (additive term {0:F3}≥1/12) — global 100%; " +
                        "the subsolar point (lat {1:F1}°, lon {2:F1}°) and the day/night split don't matter — build anywhere."),
                        sphereFactor, sLat, sLon);
                }
                else
                {
                    float top = Mathf.Min(90f, sLat + halfBand);
                    float bot = Mathf.Max(-90f, sLat - halfBand);
                    sb.AppendFormat(L10n.T("潮汐锁定：太阳恒定于直射点（纬度 {0:F1}°，经度 {1:F1}°）。" +
                        "向阳面纬度 {2:F1}~{3:F1}°（直射点 ±{4:F1}°，dot≥1/12 即满功率 100%）；" +
                        "背阳面（经度 {5:F1}±90° 的另一半球）效率 0，勿建。柱状图已按此恒定几何计算。",
                        "Tidal lock: the sun sits fixed at the subsolar point (lat {0:F1}°, lon {1:F1}°). " +
                        "Day side latitudes {2:F1}~{3:F1}° (subsolar ±{4:F1}°, dot≥1/12 means full 100%); " +
                        "night side (the hemisphere at lon {5:F1}±90°) has 0 efficiency — don't build there. The histogram already uses this fixed geometry."),
                        sLat, sLon, bot, top, halfBand, sLon);
                }
                sb.AppendLine();
            }
            if (sphereFactor >= 1f / 12f)
            {
                sb.AppendFormat(L10n.T("⚠ 戴森球已生效：本体在 dot 上叠加 grossRadius/(sunDistance×40000)={0:F3} ≥ 1/12，全球饱和 100%" +
                    "（全包机制，RequestDysonSpherePower IL_0027–0042 实证）——任何经纬度满效率，无需挑纬度。",
                    "⚠ Dyson sphere in effect: the game adds grossRadius/(sunDistance×40000)={0:F3} ≥ 1/12 to dot, saturating the whole globe at 100% " +
                    "(complete-sphere mechanic, proven by RequestDysonSpherePower IL_0027–0042) — any latitude works, no need to pick one."), sphereFactor);
            }
            else if (sphereFactor > 0f)
            {
                sb.AppendFormat(L10n.T("戴森球已生效：叠加因子 {0:F3}（<1/12，未饱和），纬度差异仍存在；球体扩大会抬升全部纬度。",
                    "Dyson sphere in effect: additive factor {0:F3} (<1/12, not saturated) — latitude differences remain; a bigger sphere lifts all latitudes."), sphereFactor);
            }
            else
            {
                sb.Append(L10n.T("尚无戴森球：强度只由太阳方向 dot 决定，按柱状图挑纬度。",
                    "No Dyson sphere yet: strength depends only on the sun-direction dot — pick latitudes from the histogram."));
            }
            o.advice = sb.ToString();
        }
    }
}
