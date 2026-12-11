using System;
using System.Text;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 弹射器发射窗口扫描（spec: ejector-launch-window）：
    /// 720 时刻逐点判定发射方向是否落在闭区间窗口内，评分 = 开启时刻占比（0~1）。
    /// 窗口常量与判定全部照抄 EjectorComponent::InternalUpdate IL：
    ///  - 弹射器规划姿态：本体竖直安装（指向天顶），炮口相对行星表面高度
    ///    localAlt = PrefabDesc.ejectorPivotY + ejectorMuzzleY（IL 实证字段）
    ///  - 目标帆位 = 星心 + normalize(cross(orbit.up, 星心 − muzzle)) × orbit.radius
    ///  - 窗口：方向折算行星局部坐标后的 up 分量 ∈ [0.08715574, 0.8660254]（仰角 5°~60°，闭区间）
    ///  - 遮挡：其它天体（半径&gt;1）与目标方向同向且视线垂距² &lt; (半径+120)²
    /// </summary>
    public class EjectorScanner : SteppedGridScanner
    {
        public PlanetData planet;
        public DysonSwarm swarm;
        public int orbitId;            // 目标帆轨道 id（0 = 用云默认轨道）
        public Vector3 orbitUp;
        public float orbitRadius;
        public float localAlt;         // 炮口相对行星表面的高度
        public bool occlusionOn = true;
        // 综合模式（用户 m01386 提出、m18420 修正为“任一轨道开窗”）：非空时按已规划全部轨道
        // （≤20 层自动轨道）逐时刻判定，任一条轨道开窗即可发射（=1）。
        // 依据 EjectorComponent::InternalUpdate IL_049E-0553：autoOrbit 弹射器每 0.5s 轮询
        // 下一条启用轨道（findingOrbitId+1 起环扫），当前轨道关窗则继续轮询下一环——
        // 实际可发射占比 = 全部轨道窗口的“并集”，而非逐层均值（均值会显著低估）。
        public Vector3[] multiUps;
        public float[] multiRadii;

        /// <summary>玩家当前纬度（度，北正南负）；999 = 未知（不在行星上时不标注）。</summary>
        public float currentLatDeg = 999f;

        public bool OcclusionEnabled { get { return occlusionOn; } }

        public override void Start(ScanSamples s)
        {
            base.Start(s);
            this.planet = GameMain.localPlanet;
            // m01692（审查 P1）：无戴森球的恒星槽位 dysonSpheres[index] 为 null（同文件 GammaScanner 有检查，此处补齐）
            var sphere = GameMain.data.dysonSpheres[GameMain.data.localStar.index];
            this.swarm = sphere != null ? sphere.swarm : null;
            float pivotY = 0f, muzzleY = 0f;
            ItemProto proto = LDB.items.Select(2208); // 2208 = 弹射器（EM Rail Ejector）
            if (proto != null && proto.prefabDesc != null)
            {
                pivotY = proto.prefabDesc.ejectorPivotY;
                muzzleY = proto.prefabDesc.ejectorMuzzleY;
            }
            this.localAlt = planet.realRadius + pivotY + muzzleY;
        }

        /// <summary>炮口世界坐标（天顶方向 localAlt 处）。</summary>
        public VectorLF3 MuzzleWorld(VectorLF3 planetPos, Vector3 zenith)
        {
            return planetPos + (VectorLF3)(zenith * localAlt);
        }

        /// <summary>单点评分：综合模式 = 任一已规划轨道开窗即计 1（并集，与游戏 autoOrbit 轮询一致）；单轨道 = 该轨道占比。</summary>
        protected override float SamplePoint(int i, Vector3 zenith, float lon)
        {
            return SamplePointOn(samples, i, zenith, lon);
        }

        /// <summary>指定采样集的单点评分（全年 samples 或昼夜 daySamples 复用同一判定）。</summary>
        private float SamplePointOn(ScanSamples snap, int i, Vector3 zenith, float lon)
        {
            if (multiUps != null && multiUps.Length > 0 && multiRadii != null && multiRadii.Length == multiUps.Length)
            {
                for (int m = 0; m < multiUps.Length; m++)
                    if (WindowScore(snap, multiUps[m], multiRadii[m], i, zenith) > 0f) return 1f;
                return 0f;
            }
            float radius = orbitRadius > 0f ? orbitRadius : 40000f;
            return WindowScore(snap, orbitUp, radius, i, zenith);
        }

        /// <summary>给定纬度（度）的弹射器工作时间占比：联合周期 720 时刻平均（= 每昼夜平均占比，m18551）。</summary>
        private float LatScore(float latDeg, float lonDeg)
        {
            Vector3 z = OrbitMath.LatLonToDir(latDeg, lonDeg);
            float sum = 0f;
            for (int i = 0; i < samples.count; i++)
                sum += SamplePointOn(samples, i, z, lonDeg);
            return samples.count > 0 ? sum / samples.count : 0f;
        }

        /// <summary>单一时刻评分：窗口开启且未被遮挡 = 1，否则 0。</summary>
        private float WindowScore(ScanSamples snap, Vector3 up, float radius, int i, Vector3 zenith)
        {
            VectorLF3 muzzle = MuzzleWorld(snap.planetPos[i], zenith);
            VectorLF3 target = OrbitMath.SailTargetPoint(snap.starPos, up, radius, muzzle);
            float elevSin = OrbitMath.EjectorElevSin(snap.rot[i], target, muzzle, zenith);
            if (elevSin < OrbitMath.SinMinElev || elevSin > OrbitMath.SinMaxElev) return 0f;
            if (!occlusionOn || snap.othersPerSample == 0) return 1f;

            VectorLF3 d = target - muzzle;
            double mag = d.magnitude;
            if (mag < 1.0) return 1f;
            Vector3 dir = new Vector3((float)(d.x / mag), (float)(d.y / mag), (float)(d.z / mag));
            int start = snap.OtherStart(i);
            for (int k = 0; k < snap.othersPerSample; k++)
            {
                if (OrbitMath.Occluded(muzzle, dir, snap.otherPos[start + k], snap.otherRadius[start + k]))
                    return 0f;
            }
            return 1f;
        }

        protected override void FinishScan()
        {
            StringBuilder sb = new StringBuilder();
            ScanOutput o = Output;
            // m01692（审查 P1）：multi 判定必须与 SamplePoint 四条件一致，否则采样走单轨、
            // FinishScan 走 multi 分支在 multiRadii[0] 处崩溃
            bool multi = multiUps != null && multiUps.Length > 0 && multiRadii != null && multiRadii.Length == multiUps.Length;
            float radius = multi ? multiRadii[0] : (orbitRadius > 0f ? orbitRadius : 40000f);
            if (multi)
            {
                sb.AppendFormat(L10n.T("综合 {0} 条已规划轨道（任一轨道开窗即可发射，与游戏自动换轨一致）：纬度 {1:F1}°，经度 {2:F2}°（期望可发射 {3:P1} 的联合周期时间）",
                    "Combining {0} planned orbits (launch whenever any orbit's window opens, like the game's auto-switching): lat {1:F1}°, lon {2:F2}° (expect launchable {3:P1} of the joint period)"),
                    multiUps.Length, o.best.latDeg, o.best.lonDeg, o.best.score);
            }
            else
            {
                sb.AppendFormat(L10n.T("发射窗口占比最优：纬度 {0:F1}°，经度 {1:F1}°（窗口开启 {2:P1} 的联合周期时间）",
                    "Best launch-window share: lat {0:F1}°, lon {1:F1}° (windows open {2:P1} of the joint period)"),
                    o.best.latDeg, o.best.lonDeg, o.best.score);
            }
            sb.AppendLine();
            sb.AppendFormat(L10n.T("最优纬度带：{0}{1:F0}°~{2:F0}°（带内平均 {3:P1}）；赤道均值 {4:P1}；极区均值 {5:P1}",
                "Best latitude band: {0}{1:F0}°~{2:F0}° (band avg {3:P1}); equator avg {4:P1}; polar avg {5:P1}"),
                o.bestBandBot < -0.01f ? L10n.T("南纬 ", "S ") : L10n.T("北纬 ", "N "), Mathf.Abs(o.bestBandBot), Mathf.Abs(o.bestBandTop),
                o.bestBandScore, o.equatorScore, o.polarScore);
            sb.AppendLine();
            // 纬度收益表（用户 m18469/m18498/m18551）：按当前戴森云实际轨道，赤道 0° 起每 5° 一档直到极点；
            // 口径 = 联合周期（公转×自转最小公共周期）720 时刻平均的每昼夜弹射器工作时间占比；经度固定 0°（全周期均值与经度基本无关）。
            sb.AppendLine();
            sb.Append(L10n.T("纬度可弹射收益表（按当前戴森云 ", "Latitude launch-yield table (for the current swarm "));
            sb.Append(multi ? multiUps.Length + L10n.T(" 条轨道", " orbits") : L10n.T("选定 1 条轨道", "the selected 1 orbit"));
            sb.Append(L10n.T("，联合周期 720 时刻平均的每昼夜工作时间占比）：",
                ", share of working time per day-night cycle averaged over all 720 samples of the joint period):"));
            sb.AppendLine();
            float eqRef = LatScore(0f, 0f);
            float bestLat = 0f, bestGain = float.NegativeInfinity, worstGain = float.PositiveInfinity;
            bool hasCur = currentLatDeg <= 90f;
            for (int hemi = 0; hemi < 2; hemi++)
            {
                sb.Append(hemi == 0 ? L10n.T("北纬 ", "N ") : L10n.T("南纬 ", "S "));
                for (int lat = 0; lat <= 90; lat += 5)
                {
                    float sign = hemi == 0 ? 1f : -1f;
                    float s = LatScore(sign * lat, 0f);
                    bool cur = hasCur && Mathf.Abs(currentLatDeg) >= lat - 2.5f && Mathf.Abs(currentLatDeg) < lat + 2.5f;
                    if (cur) sb.Append('【');
                    sb.AppendFormat("{0}°:{1:P0}", lat, s);
                    if (cur) sb.Append('】');
                    else if (lat < 90) sb.Append(' ');
                    if (lat > 0 && eqRef > 0.0001f)
                    {
                        float g = s / eqRef - 1f;
                        if (g > bestGain) { bestGain = g; bestLat = sign * lat; }
                        if (g < worstGain) worstGain = g;
                    }
                    if (lat == 15 || lat == 35 || lat == 55 || lat == 75) sb.AppendLine();
                }
            }
            sb.AppendLine();
            if (hasCur)
            {
                float curScore = LatScore(currentLatDeg, 0f);
                float curGain = eqRef > 0.0001f ? curScore / eqRef - 1f : 0f;
                sb.AppendFormat(L10n.T("当前位置（{0}纬 {1:F1}°）全周期可弹射 {2:P0}，相对赤道 {3:+0.0%;-0.0%}；表中【】为当前纬度档。",
                    "Current position ({0} lat {1:F1}°) launches {2:P0} of the year, {3:+0.0%;-0.0%} vs the equator; 【】 in the table marks the current latitude band."),
                    currentLatDeg >= 0f ? L10n.T("北", "N") : L10n.T("南", "S"), Mathf.Abs(currentLatDeg), curScore, curGain);
                sb.AppendLine();
            }
            sb.AppendFormat(L10n.T("相对赤道收益：最高 {0:+0.0%;-0.0%}（纬度 {1:F0}°），最低 {2:+0.0%;-0.0%}；",
                "Gain vs equator: best {0:+0.0%;-0.0%} (lat {1:F0}°), worst {2:+0.0%;-0.0%};"), bestGain, bestLat, worstGain);
            // 回归线 = 全年最大太阳赤纬（太阳直射点能到达的最远纬度）
            float maxDec = 0f;
            for (int i = 0; i < OrbitMath.SampleCount; i++)
            {
                Vector3 sunW = (Vector3)(samples.starPos - samples.planetPos[i]).normalized;
                float dec = Mathf.Abs(Mathf.Asin(Mathf.Clamp((samples.invRot[i] * sunW).y, -1f, 1f)) * Mathf.Rad2Deg);
                if (dec > maxDec) maxDec = dec;
            }
            sb.AppendFormat(L10n.T("回归线 ≈ ±{0:F1}°；", "Tropic ≈ ±{0:F1}°;"), maxDec);
            sb.AppendLine();
            // 背阳说明（用户 m18469）：目标帆位 = 星心 + ⊥(星心−炮口) 方向 × 轨道半径，
            // 从炮口看目标方向偏离太阳方向 ≈ atan(轨道半径 / 日距)；太阳低于该角+5° 后全夜无窗口。
            VectorLF3 dv = samples.starPos - samples.planetPos[OrbitMath.SampleCount / 2];
            float dStar = (float)Math.Sqrt(dv.x * dv.x + dv.y * dv.y + dv.z * dv.z);
            float ringDeg = (float)(Math.Atan2((double)radius, (double)dStar) * 180.0 / Math.PI);
            sb.AppendFormat(L10n.T("背阳说明：目标帆位偏离太阳方向约 {0:F0}°（云轨道半径 {1:F0} m ÷ 日距 {2:F0} m）；太阳低于地平线超过该角+5° 的时段全夜无窗口——背向阳光位置不能弹射，与游戏一致。",
                "Anti-sun note: the target sail position deviates from the sun direction by about {0:F0}° (swarm orbit radius {1:F0} m ÷ star distance {2:F0} m); while the sun sits more than that angle + 5° below the horizon there is no window all night — positions facing away from the sun cannot launch, same as the game."),
                ringDeg, radius, dStar);
            sb.AppendLine();
            sb.AppendFormat(L10n.T("评估基准：{0}帆轨道半径 {1:F0} m，窗口仰角 5°~60°（闭区间，与游戏本体一致）；遮挡判定含其它行星（包络 半径+120 m）。",
                "Evaluation basis: {0}sail orbit radius {1:F0} m, window elevation 5°~60° (closed interval, matching the game); occlusion checks include other planets (envelope radius+120 m)."),
                multi ? string.Format(L10n.T("已规划云轨道（首条 R{0:F0}），任一开窗即计（并集，非均值）；",
                    "planned swarm orbits (first R{0:F0}), counted if any window opens (union, not average); "), multiRadii[0]) : "",
                radius);
            sb.AppendLine();
            o.advice = sb.ToString();
        }
    }
}
