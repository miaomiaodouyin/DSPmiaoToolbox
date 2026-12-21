// =====================================================================================
// 魔方独立建设无人机（CubeDronePatch）
// 需求：魔方与机甲同时各自拥有建设无人机（互不占用、互不屏蔽）；魔方无人机从方块身体起飞/返航。
//
// 机制（不改 player.position、不碰机甲无人机、不关闭机甲无人机）：
//   1) 魔方在 constructionModules 池里注册一个「墓碑」占位对象（合法下标 K，id 置 -1）：
//      vanilla UpdateDrones 对 owner=K 的无人机取 buffer[K] 后检查 module.id != owner → continue，
//      既不会数组越界（旧版 id=-1 崩溃根因），也不会走非 flag 分支的 battleBase 供能（entityId=0 → NRE）。
//   2) 魔方另持一个不入池的 ConstructionModuleComponent 实例（id=K, entityId=0）只用于 CreateDrone 派发；
//      派发字段与 vanilla EjectMechaDrone 一致（stage=1 / targetObjectId / targetPos / initialVector / progress）。
//   3) UpdateDrones Postfix 用 DroneComponent.InternalUpdate 非 flag 重载驱动 owner=K 的无人机：
//      起飞/返航点 = 墓碑 baseEjectPos（由 StrangeCubeAssist 每帧写成方块当前位置），
//      能量用虚拟无限能量（魔方不受机甲能量限制），到达后由 vanilla ExecuteBuildTasks 的 stage==3
//      逻辑真实建成（BuildFinally）；建完按原版规则领下一串目标或 stage=4 返航，回到方块身边回收。
//   4) UpdateDrones Prefix 兜底：任何 stage!=0 但 owner 指向空槽/越界/错位模块、或 craftId 失效的残留
//      无人机先回收/移除，避免 vanilla 访问 constructionModules.buffer[owner] 或 craftAnimPool[craftId] 越界/空引用。
//   5) Import Postfix 清理读档后残留的魔方在飞无人机与魔方虚影占用标记（墓碑不入档，读档后由魔方重新注册）。
//   6) 墓碑池对象 id<0 且不会被 ObjectPool.Export 写出（只导出 id==下标 的项）。
// =====================================================================================
using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal static class CubeDroneCore
    {
        internal static string LastError = "ok";
        internal static long StepCalls;      // 诊断：postfix 实际运行的帧数
        internal static int RecycleFrames;   // 诊断：回收的魔方无人机数
        private const long VirtualEnergy = 1000000000000L;   // 魔方无人机虚拟能量（不会耗尽）

        internal static void LogErr(Exception ex)
        {
            LastError = ex.GetType().Name + ":" + ex.Message;
            try
            {
                if (StrangeCubeAssist.Log != null) StrangeCubeAssist.Log.LogError("[Pets] 魔方无人机异常: " + ex);
                else UnityEngine.Debug.LogError("[Pets] 魔方无人机异常: " + ex);
            }
            catch (Exception) { }
        }

        internal static bool IsOurTombstone(ConstructionModuleComponent m)
        {
            return m != null && m.id < 0 && m.entityId == 0;
        }

        private static bool PrebuildIdValid(PlanetFactory f, int negativeId)
        {
            if (f == null) return false;
            var pp = f.prebuildPool;
            int pid = -negativeId;
            return pp != null && pid > 0 && pid < pp.Length && pp[pid].id == pid;
        }

        private static bool EntityIdValid(PlanetFactory f, int positiveId)
        {
            if (f == null) return false;
            var ep = f.entityPool;
            return ep != null && positiveId > 0 && positiveId < ep.Length && ep[positiveId].id == positiveId;
        }

        private static bool CraftValid(PlanetFactory f, int craftId)
        {
            return f != null && f.craftPool != null && f.craftAnimPool != null
                && craftId > 0 && craftId < f.craftPool.Length && craftId < f.craftAnimPool.Length
                && f.craftPool[craftId].id == craftId;
        }

        /// <summary>把越界/失效的目标 id 先置 0，避免 vanilla ResetDroneTargets 直接下标越界。</summary>
        private static void SanitizeIds(PlanetFactory f, ref DroneComponent d)
        {
            if (d.targetObjectId < 0 ? !PrebuildIdValid(f, d.targetObjectId) : (d.targetObjectId > 0 && !EntityIdValid(f, d.targetObjectId)))
                d.targetObjectId = 0;
            if (d.nextTarget1ObjectId < 0 ? !PrebuildIdValid(f, d.nextTarget1ObjectId) : (d.nextTarget1ObjectId > 0 && !EntityIdValid(f, d.nextTarget1ObjectId)))
                d.nextTarget1ObjectId = 0;
            if (d.nextTarget2ObjectId < 0 ? !PrebuildIdValid(f, d.nextTarget2ObjectId) : (d.nextTarget2ObjectId > 0 && !EntityIdValid(f, d.nextTarget2ObjectId)))
                d.nextTarget2ObjectId = 0;
            if (d.nextTarget3ObjectId < 0 ? !PrebuildIdValid(f, d.nextTarget3ObjectId) : (d.nextTarget3ObjectId > 0 && !EntityIdValid(f, d.nextTarget3ObjectId)))
                d.nextTarget3ObjectId = 0;
        }

        /// <summary>兜底清除魔方留在虚影上的占用标记（只清 builderModuleId==0 的魔方标记，不碰机甲 -1）。</summary>
        private static void ClearCubeMarker(PlanetFactory f, int objectId)
        {
            if (f == null || objectId >= 0) return;
            int pid = -objectId;
            var pp = f.prebuildPool;
            if (pp == null || pid <= 0 || pid >= pp.Length || pp[pid].id != pid) return;
            if (pp[pid].builderLaunched && pp[pid].builderModuleId == 0)
            {
                pp[pid].builderLaunched = false;
                pp[pid].builderModuleId = 0;
                pp[pid].builderValue = 0f;
            }
        }

        /// <summary>释放无人机全部目标占用标记（先做边界校验，异常时仍有兜底清理）。</summary>
        private static void RecycleTargets(ConstructionSystem cs, PlanetFactory f, ref DroneComponent d)
        {
            int t0 = d.targetObjectId;
            int n1 = d.nextTarget1ObjectId;
            int n2 = d.nextTarget2ObjectId;
            int n3 = d.nextTarget3ObjectId;
            if (f != null) SanitizeIds(f, ref d);
            try { cs.ResetDroneTargets(ref d); }
            catch (Exception) { }
            // 兜底：若 ResetDroneTargets 中途抛异常/未清理，仍确保魔方标记的虚影恢复可建造
            ClearCubeMarker(f, t0);
            ClearCubeMarker(f, n1);
            ClearCubeMarker(f, n2);
            ClearCubeMarker(f, n3);
            d.targetObjectId = 0;
            d.nextTarget1ObjectId = 0;
            d.nextTarget2ObjectId = 0;
            d.nextTarget3ObjectId = 0;
        }

        /// <summary>释放无人机全部目标标记并把 stage 归零、延迟移除对应 Craft（回收/清理共用）。</summary>
        internal static void SafeRecycle(ConstructionSystem cs, ref DroneComponent d)
        {
            if (cs == null) return;
            PlanetFactory f = cs.factory;
            RecycleTargets(cs, f, ref d);
            d.stage = 0;
            d.progress = 0f;
            d.movement = 0;
            try
            {
                if (CraftValid(f, d.craftId))
                    f.RemoveCraftDeferred(d.craftId);
            }
            catch (Exception) { }
            RecycleFrames++;
        }

        /// <summary>统计某 owner（魔方墓碑下标）的在飞无人机数（stage!=0）。</summary>
        internal static int CountActive(PlanetFactory factory, int ownerId)
        {
            if (factory == null || ownerId <= 0) return 0;
            try
            {
                var cs = factory.constructionSystem;
                if (cs == null || cs.drones == null || cs.drones.buffer == null) return 0;
                DroneComponent[] buf = cs.drones.buffer;
                int cur = Mathf.Min(cs.drones.cursor, buf.Length);
                int n = 0;
                for (int i = 1; i < cur; i++)
                {
                    if (buf[i].id == i && buf[i].owner == ownerId && buf[i].stage != 0) n++;
                }
                return n;
            }
            catch (Exception) { return 0; }
        }

        /// <summary>回收某 owner（魔方墓碑下标）全部在飞无人机（换厂/销毁/航行时调用）。</summary>
        internal static int RecycleAllOwned(PlanetFactory factory, int ownerId)
        {
            if (factory == null || ownerId <= 0) return 0;
            int n = 0;
            try
            {
                var cs = factory.constructionSystem;
                if (cs == null || cs.drones == null || cs.drones.buffer == null) return 0;
                DroneComponent[] buf = cs.drones.buffer;
                int cur = Mathf.Min(cs.drones.cursor, buf.Length);
                for (int i = 1; i < cur; i++)
                {
                    if (buf[i].id != i || buf[i].owner != ownerId || buf[i].stage == 0) continue;
                    SafeRecycle(cs, ref buf[i]);
                    n++;
                }
            }
            catch (Exception ex) { LogErr(ex); }
            return n;
        }

        /// <summary>目标（虚影/实体）是否仍可被魔方无人机飞往。</summary>
        private static bool IsTargetValid(PlanetFactory factory, int targetId)
        {
            if (factory == null || targetId == 0) return false;
            if (targetId < 0)
            {
                int id = -targetId;
                var pp = factory.prebuildPool;
                if (pp == null || id <= 0 || id >= pp.Length) return false;
                var pd = pp[id];
                return pd.id == id && pd.protoId > 0 && !pd.isDestroyed && pd.itemRequired == 0;
            }
            var ep = factory.entityPool;
            if (ep == null || targetId >= ep.Length) return false;
            return ep[targetId].id == targetId && ep[targetId].constructStatId > 0;
        }

        /// <summary>按 vanilla UpdateDrones 的 num13!=0 分支切到下一个有效的串列目标；返回 false 表示该返航。</summary>
        private static bool TakeNextTarget(ConstructionSystem cs, PlanetFactory factory, ref DroneComponent d)
        {
            for (int k = 0; k < 3; k++)
            {
                int nid = k == 0 ? d.nextTarget1ObjectId : (k == 1 ? d.nextTarget2ObjectId : d.nextTarget3ObjectId);
                if (nid == 0) continue;
                if (k == 0) d.nextTarget1ObjectId = 0;
                else if (k == 1) d.nextTarget2ObjectId = 0;
                else d.nextTarget3ObjectId = 0;
                if (!IsTargetValid(factory, nid)) continue;
                Vector3 p;
                try { p = cs._obj_hpos(nid); }
                catch (Exception) { continue; }
                d.stage = 2;
                d.targetObjectId = nid;
                d.targetPos = p;
                return true;
            }
            return false;
        }

        /// <summary>UpdateDrones Prefix 兜底：清掉 owner 指向空槽/越界/错位模块、或 craftId 失效的残留无人机。</summary>
        internal static void GuardBeforeUpdate(ConstructionSystem cs)
        {
            if (cs == null) return;
            List<int> remove = null;
            try
            {
                var drones = cs.drones;
                var mods = cs.constructionModules;
                if (drones == null || drones.buffer == null) return;
                DroneComponent[] dbuf = drones.buffer;
                ConstructionModuleComponent[] mbuf = mods != null ? mods.buffer : null;
                PlanetFactory f = cs.factory;
                int cur = Mathf.Min(drones.cursor, dbuf.Length);
                for (int i = 1; i < cur; i++)
                {
                    ref DroneComponent d = ref dbuf[i];
                    if (d.id != i) continue;
                    if (!CraftValid(f, d.craftId))
                    {
                        // Craft 已不存在：vanilla 会对该 craftId 直接索引 craftAnimPool 崩溃 → 清目标并移除槽位
                        if (d.stage != 0 || d.owner != 0) SafeRecycle(cs, ref d);
                        if (remove == null) remove = new List<int>();
                        remove.Add(i);
                        continue;
                    }
                    if (d.stage == 0) continue;
                    int owner = d.owner;
                    if (owner == 0) continue;
                    bool bad;
                    if (mbuf == null || owner < 0 || owner >= mbuf.Length) bad = true;
                    else
                    {
                        ConstructionModuleComponent m = mbuf[owner];
                        if (m == null) bad = true;
                        else if (m.id < 0) bad = false;      // 魔方墓碑：vanilla 自己会安全 continue，由 Postfix 驱动
                        else bad = (m.id != owner);          // 错位/悬空 owner
                    }
                    if (bad) SafeRecycle(cs, ref d);
                }
            }
            catch (Exception ex) { LogErr(ex); }
            if (remove != null)
            {
                for (int k = remove.Count - 1; k >= 0; k--)
                {
                    try { cs.drones.Remove(remove[k]); } catch (Exception) { }
                }
            }
        }

        /// <summary>UpdateDrones Postfix：驱动所有带「墓碑」owner（id&lt;0）的魔方无人机。</summary>
        internal static void StepAll(ConstructionSystem cs, ObjectRenderer[] renderers, bool sync_gpu_inst, float dt, long time)
        {
            if (cs == null) return;
            List<int> remove = null;
            try
            {
                var drones = cs.drones;
                if (drones == null || drones.buffer == null || drones.count <= 0) return;
                var factory = cs.factory;
                if (factory == null || factory.craftPool == null || factory.craftAnimPool == null) return;
                var mods = cs.constructionModules;
                if (mods == null || mods.buffer == null) return;
                StepCalls++;

                DroneComponent[] dbuf = drones.buffer;
                CraftData[] craftPool = factory.craftPool;
                AnimData[] animPool = factory.craftAnimPool;
                ConstructionModuleComponent[] modBuf = mods.buffer;
                int droneCur = Mathf.Min(drones.cursor, dbuf.Length);

                bool isLocal = factory.gameData != null && factory.gameData.localLoadedPlanetFactory == factory;
                Player player = cs.player != null ? cs.player : (factory.gameData != null ? factory.gameData.mainPlayer : null);
                bool sailing = false;
                try { sailing = player != null && player.sailing; } catch (Exception) { }
                bool stopAll = sailing || !isLocal;

                float droneSpeed = 4f;
                try { if (factory.gameData != null && factory.gameData.history != null) droneSpeed = factory.gameData.history.constructionDroneSpeed; }
                catch (Exception) { }
                double energyPerMeter = Configs.freeMode.droneEnergyPerMeter;
                double repairEnergyCost = Configs.freeMode.droneRepairHpPerTick * Configs.freeMode.droneRepairEnergyCostPerHP;

                for (int i = 1; i < droneCur; i++)
                {
                    ref DroneComponent d = ref dbuf[i];
                    if (d.id != i || d.stage == 0) continue;
                    int owner = d.owner;
                    if (owner <= 0 || owner >= modBuf.Length) continue;
                    ConstructionModuleComponent tomb = modBuf[owner];
                    if (!IsOurTombstone(tomb)) continue;   // 只认魔方墓碑

                    if (!CraftValid(factory, d.craftId))
                    {
                        // Craft 失效：回收目标占用并移除槽位（否则下一帧 vanilla 索引 craftAnimPool 越界）
                        SafeRecycle(cs, ref d);
                        if (remove == null) remove = new List<int>();
                        remove.Add(i);
                        continue;
                    }

                    if (stopAll)
                    {
                        // 航行/非当前星球：魔方在飞无人机全部就地回收（不留悬空 owner 的僵尸无人机）
                        SafeRecycle(cs, ref d);
                        continue;
                    }

                    ref CraftData craft = ref craftPool[d.craftId];
                    ref AnimData anim = ref animPool[d.craftId];

                    Vector3 ejectPos = tomb.baseEjectPos;
                    bool droneEnabled = tomb.droneEnabled;
                    if (!droneEnabled && (d.stage == 2 || d.stage == 3))
                    {
                        RecycleTargets(cs, factory, ref d);
                        d.stage = 4;
                    }

                    long energy = VirtualEnergy;
                    float energyRatio = 1f;
                    int ret = 0;
                    try
                    {
                        ret = d.InternalUpdate(ref craft, factory, ejectPos, droneSpeed, dt, ref energy, energyPerMeter, repairEnergyCost, out energyRatio);
                    }
                    catch (Exception ex)
                    {
                        LogErr(ex);
                        SafeRecycle(cs, ref d);
                        continue;
                    }
                    anim.power = (energy > 500 ? 1f : 0f) * energyRatio;

                    // 魔方无人机只建造不修补：若意外出现实体修补目标，直接放弃该目标（按完成推进）
                    if (d.stage == 3 && d.targetObjectId > 0)
                    {
                        d.targetObjectId = 0;
                        ret = 1;
                    }

                    if (ret == 1 && d.stage == 4)
                    {
                        SafeRecycle(cs, ref d);
                    }
                    else if (ret != 0 && (d.stage == 2 || d.stage == 3 || d.stage == 4))
                    {
                        d.movement--;
                        if (d.movement <= 0)
                        {
                            d.movement = 0;
                            d.stage = 4;
                            d.targetObjectId = 0;
                        }
                        else if (!TakeNextTarget(cs, factory, ref d))
                        {
                            d.nextTarget1ObjectId = 0;
                            d.nextTarget2ObjectId = 0;
                            d.nextTarget3ObjectId = 0;
                            d.stage = 4;
                            d.targetObjectId = 0;
                        }
                    }
                    anim.state = (uint)d.stage;

                    if (sync_gpu_inst && renderers != null)
                    {
                        int mi = craft.modelIndex;
                        int mid = craft.modelId;
                        if (mi >= 0 && mi < renderers.Length && renderers[mi] is DynamicRenderer dyn
                            && dyn.instPool != null && dyn.extraPool != null
                            && mid >= 0 && mid < dyn.instPool.Length && mid < dyn.extraPool.Length)
                        {
                            ref GPUOBJECT g = ref dyn.instPool[mid];
                            g.posx = (float)craft.pos.x;
                            g.posy = (float)craft.pos.y;
                            g.posz = (float)craft.pos.z;
                            g.rotx = craft.rot.x;
                            g.roty = craft.rot.y;
                            g.rotz = craft.rot.z;
                            g.rotw = craft.rot.w;
                            dyn.extraPool[mid].x = d.stage;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogErr(ex);
            }
            if (remove != null)
            {
                for (int k = remove.Count - 1; k >= 0; k--)
                {
                    try { cs.drones.Remove(remove[k]); } catch (Exception) { }
                }
            }
        }

        /// <summary>ConstructionSystem.Import Postfix：清理读档后 owner 悬空/指向墓碑的残留魔方无人机与遗留虚影标记。</summary>
        internal static void CleanupAfterImport(ConstructionSystem cs)
        {
            if (cs == null) return;
            List<int> remove = null;
            try
            {
                var drones = cs.drones;
                var mods = cs.constructionModules;
                var factory = cs.factory;
                if (drones == null || drones.buffer == null || factory == null) return;
                DroneComponent[] dbuf = drones.buffer;
                int curve = Mathf.Min(drones.cursor, dbuf.Length);
                for (int i = 1; i < curve; i++)
                {
                    ref DroneComponent d = ref dbuf[i];
                    if (d.id != i || d.owner == 0) continue;
                    int owner = d.owner;
                    bool orphan;
                    if (mods == null || mods.buffer == null || owner < 1 || owner >= mods.buffer.Length) orphan = true;
                    else
                    {
                        var m = mods.buffer[owner];
                        // 正常模块导入后必有 id==下标；墓碑(id=-1) 不入档 → 读档后为空槽；两者都不是有效 owner
                        orphan = m == null || m.id != owner;
                    }
                    if (!orphan) continue;
                    bool craftOk = CraftValid(factory, d.craftId);
                    SafeRecycle(cs, ref d);
                    if (!craftOk)
                    {
                        // Craft 已不存在：直接移除该无人机槽，避免残留悬空 craftId 触发 vanilla 数组越界
                        if (remove == null) remove = new List<int>();
                        remove.Add(i);
                    }
                }
                // 清理存档里遗留的「魔方占用」虚影（builderLaunched && builderModuleId==0 只会由本模组写入）：
                // 否则读档后这些虚影既不会被原版机甲建（moduleId<=0 被跳过）也不会被魔方再派（builderLaunched=true）。
                var pp = factory.prebuildPool;
                if (pp != null)
                {
                    int cur = Mathf.Min(factory.prebuildCursor, pp.Length);
                    for (int i = 1; i < cur; i++)
                    {
                        ref PrebuildData pd = ref pp[i];
                        if (pd.id == i && pd.builderLaunched && pd.builderModuleId == 0)
                        {
                            pd.builderLaunched = false;
                            pd.builderModuleId = 0;
                            pd.builderValue = 0f;
                        }
                    }
                }
            }
            catch (Exception ex) { LogErr(ex); }
            if (remove != null)
            {
                for (int k = remove.Count - 1; k >= 0; k--)
                {
                    try { cs.drones.Remove(remove[k]); } catch (Exception) { }
                }
            }
        }
    }

    [HarmonyPatch(typeof(ConstructionSystem), "UpdateDrones")]
    internal static class CubeDronesUpdatePatch
    {
        [HarmonyPrefix]
        private static void Prefix(ConstructionSystem __instance)
        {
            CubeDroneCore.GuardBeforeUpdate(__instance);
        }

        [HarmonyPostfix]
        private static void Postfix(ConstructionSystem __instance, ObjectRenderer[] renderers, bool sync_gpu_inst, float dt, long time)
        {
            CubeDroneCore.StepAll(__instance, renderers, sync_gpu_inst, dt, time);
        }
    }

    [HarmonyPatch(typeof(ConstructionSystem), "Import")]
    internal static class CubeDronesImportPatch
    {
        [HarmonyPostfix]
        private static void Postfix(ConstructionSystem __instance)
        {
            CubeDroneCore.CleanupAfterImport(__instance);
        }
    }

    internal static class CubeDronePatch
    {
        private static bool _applied;

        public static void Apply()
        {
            if (_applied) return;
            try
            {
                var h = new Harmony("DSPMiaoPet.cubeDrone");
                h.PatchAll(typeof(CubeDronesUpdatePatch));
                h.PatchAll(typeof(CubeDronesImportPatch));
                _applied = true;
            }
            catch (Exception ex)
            {
                CubeDroneCore.LastError = "apply-" + ex.GetType().Name + ":" + ex.Message;
                UnityEngine.Debug.LogError("[Pets] CubeDronePatch 失败: " + ex);
            }
        }
    }
}
