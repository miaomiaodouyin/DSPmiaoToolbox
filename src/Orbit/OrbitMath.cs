using System;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 纯几何核心：全部常量与公式均以游戏本体 IL 取证为准（spec: gamma-receiver-calc / ejector-launch-window）。
    ///  - 经纬度换算与游戏 Maths.GetPosByLatitudeAndLongitude 约定一致：dir = (cosLat·sinLon, sinLat, -cosLat·cosLon)
    ///  - 射线接收器强度：strength = clamp01((dot(单位太阳方向, 天顶) + 0.8×云覆盖 + 透镜增益)×6 + 0.5)
    ///    （PowerSystem::RequestDysonSpherePower / GameLogic::_power_gen_gamma_parallel IL 实证；本工具按无云无透镜规划）
    ///  - 弹射器发射窗口：目标方向折算到弹射器局部坐标后的 up 分量 ∈ [0.08715574, 0.8660254]（仰角 5°~60°，闭区间）
    ///    （EjectorComponent::InternalUpdate IL 实证）；目标帆位 = 星心 + normalize(cross(orbit.up, 星心-炮口)) × orbit.radius
    ///  - 行星/天体姿态：调用游戏自带 PlanetData.PredictUPose（自然包含轨道倾角、地轴倾角、偏心率、自转/潮汐锁定、双星）
    /// </summary>
    public static class OrbitMath
    {
        /// <summary>采样时刻数：12 个月 × 60 = 720，覆盖一个完整公转周期（规格固定值）。</summary>
        public const int SampleCount = 720;

        /// <summary>
        /// 联合周期：公转×自转的最小公共周期（近似 LCM），不可通约时退化为会合周期。
        /// 弹射器窗口采样用：发射窗口同时受公转位置与自转相位影响（EjectorElevSin 依赖 rot[i]），
        /// 窗口必须铺满两者的最小公共周期，否则评分随点击时刻漂移（离线复刻实证：r=3.17 躺平行星
        /// 单点位差 6.5%、相位平移偏差 15%）。射线接收器不用此窗口（单日窗口保留纬度梯度，m19886）。
        /// 算法：兜底清洗 → 潮汐锁定短路（容差同 GammaScanner.cs 锁定判定）→ 连分数近似 LCM
        /// （分母≤64，容差 1e-3）→ 会合周期钳 64·max。
        /// 离线判据：repro-ejector 判据 A 覆盖性/B 相位无关 ≤0.5%、D 锁定零退化，全 PASS。
        /// </summary>
        public static double JointPeriod(double pOrb, double pRot)
        {
            if (pOrb <= 1.0) pOrb = 3600.0;
            if (pRot <= 1.0) pRot = pOrb;                   // 自转缺失≈不自转：退化为公转窗口
            if (Math.Abs(pOrb - pRot) < 1.0) return pOrb;   // 潮汐锁定短路
            double mn = Math.Min(pOrb, pRot), mx = Math.Max(pOrb, pRot);
            double r = mx / mn, h0 = 0, h1 = 1, k0 = 1, k1 = 0, x = r;
            for (int it = 0; it < 64; it++)
            {
                double a = Math.Floor(x);
                double h2 = a * h1 + h0, k2 = a * k1 + k0;
                if (k2 > 64) break;
                double T = mn * h2;                          // 近似 LCM：T/min=h2、T/max≈k2
                if (Math.Abs(T / mn - h2) <= 1e-3 * h2 && Math.Abs(T / mx - k2) <= 1e-3 * k2)
                    return T;
                h0 = h1; h1 = h2; k0 = k1; k1 = k2;
                double f = x - a;
                if (f < 1e-12) break;
                x = 1.0 / f;
            }
            double S = pOrb * pRot / Math.Abs(pOrb - pRot);  // 会合周期兜底
            return Math.Min(S, 64.0 * mx);
        }

        /// <summary>sin(5°) —— 弹射器发射窗口仰角下界的正弦（游戏本体常量，闭区间含端点）。</summary>
        public const float SinMinElev = 0.08715574f;

        /// <summary>sin(60°) —— 弹射器发射窗口仰角上界的正弦（游戏本体常量，闭区间含端点）。</summary>
        public const float SinMaxElev = 0.8660254f;

        /// <summary>强度公式斜率（(dot + …)×6 + 0.5）。</summary>
        public const float StrengthSlope = 6f;

        /// <summary>强度公式截距（+0.5）。</summary>
        public const float StrengthOffset = 0.5f;

        /// <summary>行星遮挡包络：行星半径 + 120 m（EjectorComponent::InternalUpdate IL 实证）。</summary>
        public const double OcclusionEnvelope = 120.0;

        /// <summary>经纬度（度）→ 单位方向向量，约定与游戏本体一致。</summary>
        public static Vector3 LatLonToDir(double latDeg, double lonDeg)
        {
            double lat = latDeg * Math.PI / 180.0;
            double lon = lonDeg * Math.PI / 180.0;
            float x = (float)(Math.Cos(lat) * Math.Sin(lon));
            float y = (float)Math.Sin(lat);
            float z = (float)(-Math.Cos(lat) * Math.Cos(lon));
            return new Vector3(x, y, z).normalized;
        }

        /// <summary>单位方向向量 → 经纬度（度），LatLonToDir 的精确逆。</summary>
        public static void DirToLatLon(Vector3 d, out float latDeg, out float lonDeg)
        {
            Vector3 n = d.normalized;
            latDeg = Mathf.Asin(Mathf.Clamp(n.y, -1f, 1f)) * Mathf.Rad2Deg;
            lonDeg = Mathf.Atan2(n.x, -n.z) * Mathf.Rad2Deg;
        }

        public static float Clamp01(float v)
        {
            return v < 0f ? 0f : (v > 1f ? 1f : v);
        }

        /// <summary>
        /// 射线接收器瞬时强度（规划用几何部分）：
        /// strength = clamp01((dot(太阳方向, 天顶) + 0.8×云覆盖 + 透镜增益)×slope + 0.5)。
        /// slope 跟随「射线角度计算倍率」滑条（6×倍率，m07713）：滑条改倍率，本计算器/纬度带/评分榜同步按新斜率计算。
        /// 本工具不做云/透镜建模（cloud=0, lens=0，即与无云无透镜的游戏公式退化一致），距离衰减不建模。
        /// </summary>
        public static float GammaStrength(Vector3 sunLocalDir, Vector3 zenith, float cloudCover, float lensGain)
        {
            float dot = Vector3.Dot(sunLocalDir.normalized, zenith.normalized);
            return Clamp01((dot + 0.8f * cloudCover + lensGain) * GammaAngleRateFeature.EffectiveSlope() + StrengthOffset);
        }

        /// <summary>无云无透镜的便捷重载（规划主路径）。</summary>
        public static float GammaStrength(Vector3 sunLocalDir, Vector3 zenith)
        {
            return GammaStrength(sunLocalDir, zenith, 0f, 0f);
        }

        /// <summary>
        /// 弹射器目标帆位（世界坐标），照抄 EjectorComponent::InternalUpdate：
        /// target = 星心 + normalize(cross(orbit.up, 星心 − muzzle)) × orbit.radius。
        /// </summary>
        public static VectorLF3 SailTargetPoint(VectorLF3 starPos, Vector3 orbitUp, float orbitRadius, VectorLF3 muzzleWorld)
        {
            VectorLF3 v = starPos - muzzleWorld;
            VectorLF3 cross = VectorLF3.Cross((VectorLF3)orbitUp, v).normalized;
            return starPos + cross * (double)orbitRadius;
        }

        /// <summary>
        /// 发射窗口仰角正弦：目标方向与炮口世界天顶的夹角余弦（= 站点仰角正弦）。
        /// 3.6.41（用户 m18572 根因修正）：游戏 IL 的 uRot×localRot 中 localRot 是"天顶→+y"的
        /// 逆旋转，窗口分量等价于 dot(世界方向, 世界天顶)——不是行星系 y 分量（那是赤纬，
        /// 与测点无关；此前误用导致 21 条 diverse 轨道的并集恒 100%，离线复现 repro-ejector 实证）。
        /// 规划姿态：弹射器本体朝向天顶（真实弹射器自转跟随只影响 yaw，不影响仰角）。
        /// </summary>
        public static float EjectorElevSin(Quaternion planetRot, VectorLF3 targetWorld, VectorLF3 muzzleWorld, Vector3 zenithLocal)
        {
            VectorLF3 d = targetWorld - muzzleWorld;
            double mag = d.magnitude;
            if (mag < 1.0) return -1f;
            Vector3 dirW = new Vector3((float)(d.x / mag), (float)(d.y / mag), (float)(d.z / mag));
            Vector3 zenW = planetRot * zenithLocal;
            return Vector3.Dot(dirW, zenW);
        }

        /// <summary>
        /// 行星遮挡判定，照抄 EjectorComponent::InternalUpdate：
        /// 其它天体（半径 &gt; 1）若"天体中心 − muzzle"与目标方向同向（点积 &gt; 0）
        /// 且视线到天体中心的垂距平方 &lt; (半径 + 120 m)²，则被遮挡。
        /// </summary>
        public static bool Occluded(VectorLF3 muzzleWorld, Vector3 dirToTarget, VectorLF3 bodyPos, double bodyRadius)
        {
            if (bodyRadius <= 1.0) return false;
            VectorLF3 toBody = bodyPos - muzzleWorld;
            double proj = toBody.x * dirToTarget.x + toBody.y * dirToTarget.y + toBody.z * dirToTarget.z;
            if (proj <= 0.0) return false;
            double len2 = toBody.x * toBody.x + toBody.y * toBody.y + toBody.z * toBody.z;
            double r = bodyRadius + OcclusionEnvelope;
            return len2 - proj * proj < r * r;
        }
    }
}
