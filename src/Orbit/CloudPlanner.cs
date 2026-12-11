using System;
using System.Collections.Generic;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 太阳帆轨道规划器（spec: swarm-orbit-planner；用户 m01860：改为规划全部 20 条，含官方槽位 1）：
    ///  - 规划 1..DysonSwarm.kMaxOrbit 共 20 条；槽位 1 官方不允许删除，但允许编辑/新建；
    ///    若 #1 已有帆则照旧跳过，绝不覆盖清空；
    ///  - 每条半径统一取当前星系最大轨道半径 sphere.maxOrbitRadius
    ///    （用户需求 m00678；QuerySwarmRadius 会把传入半径钳制到 [minOrbitRadius, maxOrbitRadius] 并避开行星轨道 ±2200 m）；
    ///  - 法向按斐波那契球面均匀分布（黄金角），涵盖极向与赤向；已有帆的轨道跳过并记日志。
    /// </summary>
    public class CloudPlanner
    {
        /// <summary>当前恒星的戴森球数据（含云）：gameData.dysonSpheres[gameData.localStar.index]。</summary>
        public static DysonSphere LocalSphere()
        {
            GameData data = GameMain.data;
            if (data == null || data.dysonSpheres == null || data.localStar == null) return null;
            DysonSphere sphere = data.dysonSpheres[data.localStar.index];
            return (sphere != null && sphere.starData != null) ? sphere : null;
        }

        /// <summary>
        /// 取当前恒星戴森球数据；不存在则按需创建（用户 m17622：跨星系迁移后按钮失灵——
        /// 新恒星 data.dysonSpheres[index] 为 null，官方 API CreateDysonSphere 幂等
        /// （IL 取证：已有则直接返回；Init 内 new DysonSwarm+Init，空球入库无害）。
        /// </summary>
        public static DysonSphere EnsureLocalSphere()
        {
            DysonSphere s = LocalSphere();
            if (s != null) return s;
            GameData data = GameMain.data;
            if (data == null || data.dysonSpheres == null || data.localStar == null) return null;
            return data.CreateDysonSphere(data.localStar.index);
        }

        /// <summary>创建缺失的规划轨道（只建空槽位 / 抬升空的过小轨道）；返回日志行。不启用轨道。</summary>
        public List<string> CreateMissingOrbits(DysonSphere sphere)
        {
            List<string> log = new List<string>();
            DysonSwarm swarm = sphere != null ? sphere.swarm : null;
            if (swarm == null) { log.Add(L10n.T("戴森云不存在", "Dyson swarm does not exist")); return log; }

            float minRadius = 0f;
            sphere.QuerySwarmRadius(ref minRadius);
            // 用户需求（m00678）：全部轨道统一取当前星系最大轨道半径（QuerySwarmRadius 的钳制上限）
            float planRadius = sphere.maxOrbitRadius;
            int created = 0, skippedBusy = 0, adjusted = 0;
            // m01692（审查 P2）：半径不足时提前整体中止（planRadius/minRadius 循环内不变），
            // 不再在循环内 break 后又输出矛盾的汇总行
            if (planRadius < minRadius)
            {
                log.Add(string.Format(L10n.T("规划半径 {0:F0} m 低于最小活动半径 {1:F0} m，中止规划",
                    "Planned radius {0:F0} m is below the minimum activity radius {1:F0} m — planning aborted"), planRadius, minRadius));
                return log;
            }

            for (int slot = 1; slot <= DysonSwarm.kMaxOrbit; slot++) // m01860：含官方槽位 1，共 20 条
            {
                SailOrbit orbit = default(SailOrbit);
                bool exists = swarm.OrbitExist(slot);
                if (exists)
                {
                    bool found = false;
                    for (int i = 0; i < swarm.orbitCursor; i++)
                    {
                        if (swarm.orbits[i].id == slot) { orbit = swarm.orbits[i]; found = true; break; }
                    }
                    if (!found) exists = false; // m01692（审查 P2）：存在性判定与数组不一致时按不存在处理，绝不用 default 值编辑
                }

                Quaternion rot = Quaternion.FromToRotation(Vector3.up, FibonacciNormal(slot));

                if (exists && orbit.count > 0) { skippedBusy++; continue; }              // 已有帆：绝不覆盖（唯一守卫）
                // m18769（用户："第一条没改轨道半径和角度"）：旧守卫"已启用：不动"导致 #1 永远停在
                // 旧版遗留的 R33400+官方角度；官方 UI 本就允许编辑 0 帆轨道（含 #1），
                // 故空轨道一律校准到规划半径+斐波那契角度，enabled 状态由 EditOrbit 保持不变
                if (!exists)
                {
                    swarm.NewOrbitAtIndex(slot, planRadius, rot);
                    created++;
                }
                else
                {
                    swarm.EditOrbit(slot, planRadius, rot);                              // 空轨道（含已启用）：校准半径+角度
                    adjusted++;
                }
            }

            if (created > 0)
            {
                // 官方机制（IL 取证 DysonBlueprintData::Import）：NewOrbitAtIndex 只写 orbits[id] 数组，
                // 不推进 orbitCursor；OrbitExist/OrbitEnabled/SetOrbitEdit 要求 id < orbitCursor，
                // 必须调用 CalibrateOrbitCursor()（扫描全部轨道取 max(id)+1）后新轨道才可见/可编辑/可启用。
                swarm.CalibrateOrbitCursor();
            }

            if (created + adjusted + skippedBusy > 0)
            {
                log.Add(string.Format(L10n.T("轨道规划：新建 {0} 条，校准 {1} 条（半径+角度，含已启用空轨道），跳过已有帆 {2} 条（统一半径 {3:F0} m）",
                    "Orbit planning: {0} created, {1} calibrated (radius+angle, incl. enabled empty orbits), {2} skipped for having sails (uniform radius {3:F0} m)"),
                    created, adjusted, skippedBusy, planRadius));
            }
            return log;
        }

        /// <summary>启用规划的所有空轨道（ApplyEdit 前调用；禁用帆轨道属破坏性操作，不在此做）。</summary>
        public int EnablePlannedOrbits(DysonSwarm swarm)
        {
            int enabled = 0;
            if (swarm == null) return 0;
            for (int slot = 1; slot <= DysonSwarm.kMaxOrbit; slot++)
            {
                if (swarm.OrbitExist(slot) && !swarm.OrbitEnabled(slot) && swarm.SailCountOnOrbit(slot) == 0)
                {
                    swarm.SetOrbitEnable(slot, true);
                    enabled++;
                }
            }
            return enabled;
        }

        /// <summary>
        /// 轨道数清理到官方上限（用户 m18699：轨道最多只有 20 条）。旧版规划器（m01860 前）
        /// 一键生成过"官方#1 半径 + 20 条 diverse"，存档里会留下 21 条启用轨道；
        /// 游戏数据模型允许 orbitCapacity 增长所以 21 条能存在，但官方逻辑上限
        /// DysonSwarm.kMaxOrbit = 20（编译期常量，本模组 IL 实证 ldc.i4.s 20）。
        /// 只移除"启用且 0 帆"的轨道（RemoveOrbit = orbits[id].SetEmpty()，IL 实证无副作用），
        /// 优先清 id 最大的（= 最可能是旧版多建的）；绝不碰有帆轨道。返回移除条数。
        /// </summary>
        public int TrimExcessOrbits(DysonSwarm swarm)
        {
            if (swarm == null || swarm.orbits == null) return 0;
            int removed = 0;
            while (true)
            {
                int enabledCount = 0;
                int victim = -1;
                for (int i = 0; i < swarm.orbits.Length; i++)
                {
                    SailOrbit o = swarm.orbits[i];
                    if (o.id <= 0 || !o.enabled) continue;
                    enabledCount++;
                    if (swarm.SailCountOnOrbit(o.id) == 0 && (victim < 0 || o.id > swarm.orbits[victim].id))
                        victim = i;   // 取 id 最大的空启用轨道作为候选
                }
                if (enabledCount <= DysonSwarm.kMaxOrbit || victim < 0) break;
                swarm.RemoveOrbit(swarm.orbits[victim].id);
                removed++;
            }
            return removed;
        }

        /// <summary>规划清单（供 UI 预览）：槽位、半径、法向、状态。含官方槽位 1（m01860）。</summary>
        public List<PlanRow> Preview(DysonSphere sphere)
        {
            List<PlanRow> rows = new List<PlanRow>();
            DysonSwarm swarm = sphere != null ? sphere.swarm : null;
            if (swarm == null) return rows;
            float minRadius = 0f;
            sphere.QuerySwarmRadius(ref minRadius);
            float planRadius = sphere.maxOrbitRadius;   // 与 CreateMissingOrbits 一致：统一最大半径（m00678）
            if (planRadius < minRadius) return rows;
            for (int slot = 1; slot <= DysonSwarm.kMaxOrbit; slot++)
            {
                PlanRow r = new PlanRow();
                r.slot = slot;
                r.radius = planRadius;
                r.normal = FibonacciNormal(slot);
                r.hasSails = swarm.OrbitExist(slot) && swarm.SailCountOnOrbit(slot) > 0;
                r.enabled = swarm.OrbitExist(slot) && swarm.OrbitEnabled(slot);
                rows.Add(r);
            }
            return rows;
        }

        /// <summary>斐波那契球面法向：第 slot 条轨道取 (2k-1)/N 高度，黄金角自旋；k=slot，N=20（m01860 含槽位 1）。</summary>
        public static Vector3 FibonacciNormal(int slot)
        {
            double goldenAngle = 2.399963229728653; // π(3-√5)
            double k = slot;                        // 槽位1 → 序号1
            double n = DysonSwarm.kMaxOrbit;        // 共 20 条
            double z = 1.0 - (2.0 * k - 1.0) / n;
            double r = Math.Sqrt(Math.Max(0.0, 1.0 - z * z));
            double theta = goldenAngle * k;
            return new Vector3((float)(r * Math.Cos(theta)), (float)z, (float)(r * Math.Sin(theta)));
        }
    }

    public class PlanRow
    {
        public int slot;
        public float radius;
        public Vector3 normal;
        public bool hasSails;
        public bool enabled;
    }
}
