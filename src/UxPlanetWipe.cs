// ---------------------------------------------------------------------------
// UxPlanetWipe.cs —— 2.3.0 全拆星球执行核心（UXAssist "初始化本行星" RecreatePlanet 同款）
// IL 依据：dump\ux_recreate_il.txt（RecreatePlanet 全流程）、dump\dump2x_helpers.txt
// （RemoveEntityWithComponents）、dump\tb_il.txt（原版 TakeBack 链）。
// 所有成员可见性经 dump\check2x_ctors.txt / check2x_more.txt / check2x_last.txt /
// check2x_pools.txt / check2x_final2.txt 核实（Unity 2022.3.62f1c1 Assembly-CSharp）。
// UXAssist 以 publicizer 编译访问私有成员；我们保持普通插件形态，私有成员一律反射。
//
// 四阶段（由 FilterWindow 泵驱动，0/2 受每帧时间预算控制）：
//   0 聚合：entityPool 全遍历——本体(protoId,1,0) + 组件内容（只读池字段聚合）
//   1 皮带+物流站：CargoPath 原始字节扫描全部皮带货物 + 物流站库存/无人机/舰船/曲率
//     + 星系注销（stationPool[gid]=null→recycle→私有一参 RemoveStation2StationRoute
//     （反射，UXAssist 同款）→RefreshTraffic→station.Reset()）→OnStellarStationRemoved
//   2 拆除：BeforeDismantleObject→组件视觉/碰撞/audio/GPU模型清理（照抄
//     RemoveEntityWithComponents 的非池分支，不调它本身——池在阶段3整体重置）
//     →OnDismantleObject→prebuild 清理
//   3 收尾（单帧）：关UI→机甲舰队→建造无人机→黑雾中继→敌人→成就→警告→
//     UnloadFactory→反射批量重置各池→platformSystem Export/Import→LoadFactory 同步等待
// 返还全部走 FdRefundAggregator 类型聚合，无逐对象弹字/背包调用；不销毁任何玩家物资。
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;

namespace DSPBlueprintOffset
{
    internal static class UxPlanetWipe
    {
        private const BindingFlags BF = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

        // ---- PlanetFactory 私有池管理成员（一次性反射调用，无需缓存性能优化）----
        private static readonly FieldInfo FiEntityRecycleCursor = typeof(PlanetFactory).GetField("entityRecycleCursor", BF);
        private static readonly FieldInfo FiEntityCapacity = typeof(PlanetFactory).GetField("entityCapacity", BF);
        private static readonly FieldInfo FiCraftRecycleCursor = typeof(PlanetFactory).GetField("craftRecycleCursor", BF);
        private static readonly FieldInfo FiCraftCapacity = typeof(PlanetFactory).GetField("craftCapacity", BF);
        private static readonly FieldInfo FiPrebuildRecycleCursor = typeof(PlanetFactory).GetField("prebuildRecycleCursor", BF);
        private static readonly FieldInfo FiPrebuildCapacity = typeof(PlanetFactory).GetField("prebuildCapacity", BF);
        private static readonly FieldInfo FiEnemyRecycleCursor = typeof(PlanetFactory).GetField("enemyRecycleCursor", BF);
        private static readonly FieldInfo FiEnemyCapacity = typeof(PlanetFactory).GetField("enemyCapacity", BF);
        private static readonly FieldInfo FiRuinRecycleCursor = typeof(PlanetFactory).GetField("ruinRecycleCursor", BF);
        private static readonly FieldInfo FiRuinCapacity = typeof(PlanetFactory).GetField("ruinCapacity", BF);
        private static readonly MethodInfo MiSetEntityCapacity = typeof(PlanetFactory).GetMethod("SetEntityCapacity", BF);
        private static readonly MethodInfo MiSetCraftCapacity = typeof(PlanetFactory).GetMethod("SetCraftCapacity", BF);
        private static readonly MethodInfo MiSetPrebuildCapacity = typeof(PlanetFactory).GetMethod("SetPrebuildCapacity", BF);
        private static readonly FieldInfo FiPathBufferLength = typeof(CargoPath).GetField("bufferLength", BF);
        /// <summary>CargoPath.bufferLength 编译委托（性能）：阶段 1 对 pathCursor 万级的 pathPool 逐路径读取，
        /// FiPathBufferLength.GetValue 每次装箱 + 反射栈在万级循环里开销显著；编译委托只构建一次，
        /// 之后零反射零装箱。构建失败（极端运行时）→ null → 回退 buffer.Length 旧兜底。</summary>
        private static readonly Func<CargoPath, int> GetPathBufferLength = BuildPathBufferLengthGetter();

        private static Func<CargoPath, int> BuildPathBufferLengthGetter()
        {
            try
            {
                if (FiPathBufferLength != null)
                {
                    ParameterExpression p = Expression.Parameter(typeof(CargoPath), "p");
                    return Expression.Lambda<Func<CargoPath, int>>(
                        Expression.Field(p, FiPathBufferLength), p).Compile();
                }
            }
            catch { }
            return null;
        }
        private static readonly MethodInfo MiRemoveRoute1 = typeof(GalacticTransport).GetMethod(
            "RemoveStation2StationRoute", BF, null, new Type[] { typeof(int) }, null);   // 私有一参版（UXAssist 同款）

        private static bool _rfWarned;

        private static void Warn(string msg)
        {
            FdPlugin.Warn(msg);
        }

        private static void SetFi(FieldInfo fi, object obj, int value, string name)
        {
            if (fi != null) { fi.SetValue(obj, value); return; }
            if (!_rfWarned) { _rfWarned = true; Warn("反射成员缺失（重置不完整）：" + name); }
        }

        private static void InvokeMi(MethodInfo mi, object obj, int value, string name)
        {
            if (mi != null) { mi.Invoke(obj, new object[] { value }); return; }
            if (!_rfWarned) { _rfWarned = true; Warn("反射方法缺失（重置不完整）：" + name); }
        }

        // ================= 阶段 0：聚合本体 + 组件内容 =================

        /// <summary>读取实体全部组件内容并聚合（纯读；池随后整体重置，无需清零）。
        /// 字段与分支顺序照抄 UXAssist RecreatePlanet 聚合 PASS 的 IL。</summary>
        internal static void CollectEntityContents(PlanetFactory f, EntityData ed, FdRefundAggregator agg)
        {
            if (agg == null || ed.id == 0) return;   // EntityData 是 struct，无 null 可言

            // 仓库（全格倒序；GRID 类型随池走，var 规避嵌套类型名）
            if (ed.storageId > 0 && f.factoryStorage != null && f.factoryStorage.storagePool != null &&
                ed.storageId < f.factoryStorage.storagePool.Length)
            {
                StorageComponent s = f.factoryStorage.storagePool[ed.storageId];
                if (s != null && s.grids != null)
                {
                    int gl = s.size > 0 && s.size <= s.grids.Length ? s.size : s.grids.Length;   // IL 按 size 遍历
                    for (int gi = gl - 1; gi >= 0; gi--)
                    {
                        var g = s.grids[gi];
                        if (g.itemId > 0 && g.count > 0) agg.Add(g.itemId, g.count, g.inc);
                    }
                }
            }

            // 储罐（液体）
            if (ed.tankId > 0 && f.factoryStorage != null && f.factoryStorage.tankPool != null &&
                ed.tankId < f.factoryStorage.tankPool.Length)
            {
                TankComponent t = f.factoryStorage.tankPool[ed.tankId];
                if (t.fluidId > 0 && t.fluidCount > 0) agg.Add(t.fluidId, t.fluidCount, t.fluidInc);
            }

            // 矿机产物
            if (ed.minerId > 0 && f.factorySystem != null && f.factorySystem.minerPool != null &&
                ed.minerId < f.factorySystem.minerPool.Length)
            {
                MinerComponent m = f.factorySystem.minerPool[ed.minerId];
                if (m.productId > 0 && m.productCount > 0) agg.Add(m.productId, m.productCount, 0);
            }

            // 分拣器抓取物
            if (ed.inserterId > 0 && f.factorySystem != null && f.factorySystem.inserterPool != null &&
                ed.inserterId < f.factorySystem.inserterPool.Length)
            {
                InserterComponent ins = f.factorySystem.inserterPool[ed.inserterId];
                if (ins.itemId > 0 && ins.itemCount > 0) agg.Add(ins.itemId, ins.itemCount, ins.itemInc);
            }

            // 组装机：产物 + 配方需求（served + replicating 补足 + 增益上限 = 数量×10）
            if (ed.assemblerId > 0 && f.factorySystem != null && f.factorySystem.assemblerPool != null &&
                ed.assemblerId < f.factorySystem.assemblerPool.Length)
            {
                AssemblerComponent a = f.factorySystem.assemblerPool[ed.assemblerId];
                if (a.recipeId > 0 && a.recipeExecuteData != null)
                {
                    RecipeExecuteData red = a.recipeExecuteData;
                    if (red.products != null)
                        for (int i = red.products.Length - 1; i >= 0; i--)
                            if (red.products[i] > 0 && a.produced != null && i < a.produced.Length && a.produced[i] > 0)
                                agg.Add(red.products[i], a.produced[i], 0);
                    if (red.requires != null)
                        for (int i = red.requires.Length - 1; i >= 0; i--)
                        {
                            if (red.requires[i] <= 0) continue;
                            int served = a.served != null && i < a.served.Length ? a.served[i] : 0;
                            int inc = a.incServed != null && i < a.incServed.Length ? a.incServed[i] : 0;
                            int cap = served * 10;
                            if (inc > cap) inc = cap;
                            if (a.replicating && red.requireCounts != null && i < red.requireCounts.Length)
                                served += red.requireCounts[i];
                            if (served > 0) agg.Add(red.requires[i], served, inc);
                        }
                }
            }

            // 分馏器：输入/输出流体 + 产物
            if (ed.fractionatorId > 0 && f.factorySystem != null && f.factorySystem.fractionatorPool != null &&
                ed.fractionatorId < f.factorySystem.fractionatorPool.Length)
            {
                FractionatorComponent fr = f.factorySystem.fractionatorPool[ed.fractionatorId];
                if (fr.fluidId > 0 && fr.fluidInputCount > 0) agg.Add(fr.fluidId, fr.fluidInputCount, fr.fluidInputInc);
                if (fr.fluidId > 0 && fr.fluidOutputCount > 0) agg.Add(fr.fluidId, fr.fluidOutputCount, fr.fluidOutputInc);
                if (fr.productId > 0 && fr.productOutputCount > 0) agg.Add(fr.productId, fr.productOutputCount, 0);
            }

            // 弹射器 / 发射井：太阳帆/火箭
            if (ed.ejectorId > 0 && f.factorySystem != null && f.factorySystem.ejectorPool != null &&
                ed.ejectorId < f.factorySystem.ejectorPool.Length)
            {
                EjectorComponent ej = f.factorySystem.ejectorPool[ed.ejectorId];
                if (ej.bulletId > 0 && ej.bulletCount > 0) agg.Add(ej.bulletId, ej.bulletCount, ej.bulletInc);
            }
            if (ed.siloId > 0 && f.factorySystem != null && f.factorySystem.siloPool != null &&
                ed.siloId < f.factorySystem.siloPool.Length)
            {
                SiloComponent si = f.factorySystem.siloPool[ed.siloId];
                if (si.bulletId > 0 && si.bulletCount > 0) agg.Add(si.bulletId, si.bulletCount, si.bulletInc);
            }

            // 实验室：产物 + 需求 + 科研模式的矩阵缓存（matrixIds 为静态表，/3600 换算）
            if (ed.labId > 0 && f.factorySystem != null && f.factorySystem.labPool != null &&
                ed.labId < f.factorySystem.labPool.Length)
            {
                LabComponent lb = f.factorySystem.labPool[ed.labId];
                if (lb.recipeId > 0 && lb.recipeExecuteData != null)
                {
                    RecipeExecuteData red = lb.recipeExecuteData;
                    if (red.products != null)
                        for (int i = red.products.Length - 1; i >= 0; i--)
                            if (red.products[i] > 0 && lb.produced != null && i < lb.produced.Length && lb.produced[i] > 0)
                                agg.Add(red.products[i], lb.produced[i], 0);
                    if (red.requires != null)
                        for (int i = red.requires.Length - 1; i >= 0; i--)
                        {
                            if (red.requires[i] <= 0) continue;
                            int served = lb.served != null && i < lb.served.Length ? lb.served[i] : 0;
                            int inc = lb.incServed != null && i < lb.incServed.Length ? lb.incServed[i] : 0;
                            int cap = served * 10;
                            if (inc > cap) inc = cap;
                            if (lb.replicating && red.requireCounts != null && i < red.requireCounts.Length)
                                served += red.requireCounts[i];
                            if (served > 0) agg.Add(red.requires[i], served, inc);
                        }
                }
                if (lb.researchMode && lb.matrixServed != null && LabComponent.matrixIds != null)
                {
                    for (int i = lb.matrixServed.Length - 1; i >= 0; i--)
                    {
                        if (i >= LabComponent.matrixIds.Length) break;
                        int cnt = lb.matrixServed[i] / 3600;
                        int inc = lb.matrixIncServed != null && i < lb.matrixIncServed.Length ? lb.matrixIncServed[i] / 3600 : 0;
                        if (LabComponent.matrixIds[i] > 0 && cnt > 0) agg.Add(LabComponent.matrixIds[i], cnt, inc);
                    }
                }
            }

            // 配送器：暂存包裹 + 快递无人机（5003）
            if (ed.dispenserId > 0 && f.transport != null && f.transport.dispenserPool != null &&
                ed.dispenserId < f.transport.dispenserPool.Length)
            {
                DispenserComponent d = f.transport.dispenserPool[ed.dispenserId];
                if (d != null)
                {
                    if (d.holdupPackage != null)
                        for (int i = d.holdupPackage.Length - 1; i >= 0; i--)
                        {
                            DispenserStore hs = d.holdupPackage[i];
                            if (hs.itemId > 0 && hs.count > 0) agg.Add(hs.itemId, hs.count, hs.inc);
                        }
                    int couriers = d.idleCourierCount + d.workCourierCount;
                    if (couriers > 0) agg.Add(5003, couriers, 0);
                }
            }

            // 炮塔：弹药
            if (ed.turretId > 0 && f.defenseSystem != null && f.defenseSystem.turrets != null &&
                f.defenseSystem.turrets.buffer != null && ed.turretId < f.defenseSystem.turrets.buffer.Length)
            {
                TurretComponent tu = f.defenseSystem.turrets.buffer[ed.turretId];
                if (tu.itemId > 0 && tu.itemCount > 0) agg.Add(tu.itemId, tu.itemCount, tu.itemInc);
            }

            // 战斗基地：未部署舰队的机甲（moduleFleets[0].fleetId==0 → fighters）
            if (ed.battleBaseId > 0 && f.defenseSystem != null && f.defenseSystem.battleBases != null &&
                f.defenseSystem.battleBases.buffer != null && ed.battleBaseId < f.defenseSystem.battleBases.buffer.Length)
            {
                BattleBaseComponent bb = f.defenseSystem.battleBases.buffer[ed.battleBaseId];
                if (bb != null && bb.combatModule != null && bb.combatModule.moduleFleets != null &&
                    bb.combatModule.moduleFleets.Length > 0)
                {
                    ModuleFleet fl = bb.combatModule.moduleFleets[0];
                    if (fl.fleetId == 0 && fl.fighters != null)   // ModuleFleet 是 struct
                        for (int i = fl.fighters.Length - 1; i >= 0; i--)
                        {
                            ModuleFighter mf = fl.fighters[i];
                            if (mf.itemId > 0 && mf.count > 0) agg.Add(mf.itemId, mf.count, 0);
                        }
                }
            }

            // 发电机：燃料 + 光子产物 + 催化剂
            if (ed.powerGenId > 0 && f.powerSystem != null && f.powerSystem.genPool != null &&
                ed.powerGenId < f.powerSystem.genPool.Length)
            {
                PowerGeneratorComponent g = f.powerSystem.genPool[ed.powerGenId];
                if (g.fuelId > 0 && g.fuelCount > 0) agg.Add(g.fuelId, g.fuelCount, g.fuelInc);
                if (g.gamma && g.productId > 0 && (int)g.productCount > 0) agg.Add(g.productId, (int)g.productCount, 0);
                if (g.catalystId > 0 && g.catalystCount > 0) agg.Add(g.catalystId, g.catalystCount, g.catalystInc);
            }

            // 蓄电池充能站：空电 + 满电
            if (ed.powerExcId > 0 && f.powerSystem != null && f.powerSystem.excPool != null &&
                ed.powerExcId < f.powerSystem.excPool.Length)
            {
                PowerExchangerComponent e = f.powerSystem.excPool[ed.powerExcId];
                if (e.emptyId > 0 && e.emptyCount > 0) agg.Add(e.emptyId, e.emptyCount, e.emptyInc);
                if (e.fullId > 0 && e.fullCount > 0) agg.Add(e.fullId, e.fullCount, e.fullInc);
            }

            // 喷涂机：增益剂（按 item.HpMax 换算喷涂次数）
            if (ed.spraycoaterId > 0 && f.cargoTraffic != null && f.cargoTraffic.spraycoaterPool != null &&
                ed.spraycoaterId < f.cargoTraffic.spraycoaterPool.Length)
            {
                SpraycoaterComponent sc2 = f.cargoTraffic.spraycoaterPool[ed.spraycoaterId];
                if (sc2.incItemId > 0 && sc2.incCount > 0)
                {
                    ItemProto ip = LDB.items.Select(sc2.incItemId);
                    int hp = ip != null ? ip.HpMax : 0;
                    if (hp > 0) agg.Add(sc2.incItemId, sc2.incCount / hp, 0);
                }
            }

            // 分拣堆叠机：两段缓存
            if (ed.pilerId > 0 && f.cargoTraffic != null && f.cargoTraffic.pilerPool != null &&
                ed.pilerId < f.cargoTraffic.pilerPool.Length)
            {
                PilerComponent pi = f.cargoTraffic.pilerPool[ed.pilerId];
                if (pi.cacheItemId1 > 0 && pi.cacheCargoStack1 > 0) agg.Add(pi.cacheItemId1, pi.cacheCargoStack1, pi.cacheCargoInc1);
                if (pi.cacheItemId2 > 0 && pi.cacheCargoStack2 > 0) agg.Add(pi.cacheItemId2, pi.cacheCargoStack2, pi.cacheCargoInc2);
            }
        }

        // ================= 阶段 1：皮带货物 + 物流站 =================

        /// <summary>CargoPath 原始字节扫描（UXAssist 同款字节布局：246-250 为占用标记，
        /// 250-marker 为前置垫字节，货物 id 用 100 进制 4 字节编码）。带边界防御。</summary>
        internal static void CollectBeltPathCargo(CargoTraffic ct, CargoPath path, FdRefundAggregator agg)
        {
            if (ct == null || path == null || agg == null) return;
            byte[] buffer = path.buffer;
            if (buffer == null || buffer.Length < 6) return;
            int len = GetPathBufferLength != null ? GetPathBufferLength(path) : buffer.Length;
            if (len <= 5 || len > buffer.Length) len = buffer.Length;
            int end = len - 5;
            CargoContainer cc = path.cargoContainer;
            Cargo[] cargoPool = cc != null ? cc.cargoPool : null;
            if (cargoPool == null) return;

            int i = 0;
            while (i <= end)
            {
                byte marker = buffer[i];
                if (marker < 246)
                {
                    i += 5;
                    if (i > end && i < end + 5) i = end;   // 收尾重探最后一段
                    continue;
                }
                int pad = 250 - marker;
                if (pad > 0) i += pad;
                if (i + 4 < len)
                {
                    int cargoId = (buffer[i + 1] - 1) + (buffer[i + 2] - 1) * 100
                                + (buffer[i + 3] - 1) * 10000 + (buffer[i + 4] - 1) * 1000000;
                    if (cargoId > 0 && cargoId < cargoPool.Length)
                    {
                        Cargo cargo = cargoPool[cargoId];   // Cargo 是 struct，空槽 stack==0
                        if (cargo.stack > 0 && cargo.item > 0)
                            agg.Add(cargo.item, cargo.stack, cargo.inc);
                    }
                }
                i += 10;
            }
        }

        /// <summary>按皮带实体的 segPathId 扫描（筛选模式用；seen 去重同一路径多段皮带）。</summary>
        internal static bool CollectBeltEntityCargo(PlanetFactory f, EntityData ed, FdRefundAggregator agg, HashSet<int> seen)
        {
            if (ed.beltId <= 0 || f.cargoTraffic == null || f.cargoTraffic.beltPool == null) return false;
            if (ed.beltId >= f.cargoTraffic.beltPool.Length) return false;
            BeltComponent belt = f.cargoTraffic.beltPool[ed.beltId];
            int pathId = belt.segPathId;
            if (pathId <= 0 || seen == null || !seen.Add(pathId)) return false;
            if (f.cargoTraffic.pathPool == null || pathId >= f.cargoTraffic.pathPool.Length) return false;
            CollectBeltPathCargo(f.cargoTraffic, f.cargoTraffic.pathPool[pathId], agg);
            return true;
        }

        /// <summary>全星球皮带货物扫描（pathPool 全表，pathPool[0] 为保留位跳过）。</summary>
        internal static void CollectPlanetBeltCargo(PlanetFactory f, FdRefundAggregator agg)
        {
            if (f.cargoTraffic == null || f.cargoTraffic.pathPool == null || agg == null) return;
            int limit = Math.Min(f.cargoTraffic.pathCursor, f.cargoTraffic.pathPool.Length);
            for (int p2 = limit - 1; p2 >= 1; p2--)
                CollectBeltPathCargo(f.cargoTraffic, f.cargoTraffic.pathPool[p2], agg);
        }

        /// <summary>物流站星系注销（UXAssist 同款）：星系池置空→回收栈→移除站点间路径
        /// （私有一参版，反射）→刷新物流→本地站重置。</summary>
        internal static void DeregisterStationGalactic(PlanetFactory f, StationComponent sc)
        {
            if (sc == null) return;
            GalacticTransport gt = GameMain.data != null ? GameMain.data.galacticTransport : null;
            if (gt != null)
            {
                int gid = sc.gid;
                if (gid > 0 && gt.stationPool != null && gid < gt.stationPool.Length && gt.stationPool[gid] != null)
                {
                    gt.stationPool[gid] = null;
                    if (gt.stationRecycle != null)
                    {
                        int c = gt.stationRecycleCursor;
                        if (c >= 0 && c < gt.stationRecycle.Length)
                        {
                            gt.stationRecycle[c] = gid;
                            gt.stationRecycleCursor = c + 1;
                        }
                    }
                    if (MiRemoveRoute1 != null) MiRemoveRoute1.Invoke(gt, new object[] { gid });
                    else if (!_rfWarned) { _rfWarned = true; Warn("反射方法缺失：GalacticTransport.RemoveStation2StationRoute(int)"); }
                    gt.RefreshTraffic(gid);
                }
            }
            sc.Reset();
        }

        // ================= 阶段 2：实体拆除（视觉/碰撞/音频/GPU） =================

        /// <summary>拆除单实体（照抄 RemoveEntityWithComponents 的非池清理分支 +
        /// Before/On 模组钩子；不调 RemoveEntityWithComponents——池在阶段3整体重置）。
        /// 注意：当前未被泵调用——RemoveEntityWithComponents 已含这些清理，本方法仅保留作参考。</summary>
        internal static void TeardownEntityVisuals(PlanetFactory f, EntityData ed)
        {
            if (ed.id == 0) return;   // EntityData 是 struct
            f.BeforeDismantleObject(ed.id);

            if (ed.markerId > 0 && f.digitalSystem != null)
            {
                f.digitalSystem.RemoveMarkerComponent(ed.markerId);
                ed.markerId = 0;
            }
            if (ed.colliderId > 0 && f.planet != null && f.planet.physics != null)
            {
                f.planet.physics.RemoveLinkedColliderData(ed.colliderId);
                f.planet.physics.NotifyObjectRemove((EObjectType)0, ed.id);
                ed.colliderId = 0;
            }
            if (ed.modelId > 0 && GameMain.gpuiManager != null && GameMain.gpuiManager.activeFactory == f)
            {
                GameMain.gpuiManager.RemoveModel(ed.modelIndex, ed.modelId, true);
                ed.modelId = 0;
            }
            if (ed.mmblockId > 0 && f.blockContainer != null)
            {
                f.blockContainer.RemoveMiniBlock(ed.mmblockId);
                ed.mmblockId = 0;
            }
            if (ed.audioId > 0 && f.planet != null && f.planet.audio != null)
            {
                f.planet.audio.RemoveAudioData(ed.audioId);
                ed.audioId = 0;
            }

            f.OnDismantleObject(ed.id);
        }

        /// <summary>prebuild 清理（碰撞体 + GPU 模型）。</summary>
        internal static void TeardownPrebuilds(PlanetFactory f)
        {
            if (f.prebuildPool == null) return;
            int limit = Math.Min(f.prebuildCursor, f.prebuildPool.Length);
            for (int i = limit - 1; i >= 0; i--)
            {
                PrebuildData pd = f.prebuildPool[i];
                if (pd.id != i) continue;   // 死槽过滤（IL_0F0F 同款）
                if (pd.colliderId > 0 && f.planet != null && f.planet.physics != null)
                    f.planet.physics.RemoveLinkedColliderData(pd.colliderId);
                if (pd.modelId > 0 && GameMain.gpuiManager != null)
                    GameMain.gpuiManager.RemovePrebuildModel(pd.modelIndex, pd.modelId, true);
            }
        }

        // ================= 阶段 3：收尾（单帧） =================

        /// <summary>星球工厂整体重置 + 重载（UXAssist Finalize 同款）。
        /// 私有成员反射；失败时逐段捕获，尽量完成重置。</summary>
        internal static void FinalizePlanetWipe(PlanetFactory f, PlanetData p)
        {
            // 关闭游戏 UI（功能窗/全屏界面）与建造模式
            try
            {
                UIRoot ir = UIRoot.instance;
                if (ir != null && ir.uiGame != null)
                {
                    ir.uiGame.ShutAllFunctionWindow();
                    ir.uiGame.ShutAllFullScreens();
                }
            }
            catch (Exception ex) { Warn("关闭UI异常：" + ex.Message); }
            try
            {
                Player pl = GameMain.mainPlayer;
                PlayerAction_Build ab = pl != null && pl.controller != null ? pl.controller.actionBuild : null;
                if (ab != null) ab.Close();
            }
            catch (Exception ex) { Warn("关闭建造模式异常：" + ex.Message); }

            // 机甲战斗舰队回收
            try
            {
                Mecha mecha = GameMain.mainPlayer != null ? GameMain.mainPlayer.mecha : null;
                if (mecha != null && mecha.groundCombatModule != null && mecha.groundCombatModule.moduleFleets != null)
                {
                    ModuleFleet[] fleets = mecha.groundCombatModule.moduleFleets;
                    for (int i = fleets.Length - 1; i >= 0; i--)
                    {
                        ModuleFleet fl = fleets[i];
                        if (fl.fleetId > 0 && fl.fleetEnabled)   // ModuleFleet 是 struct
                        {
                            fl.fleetEnabled = false;
                            mecha.groundCombatModule.RemoveFleetDirectly(i);   // IL 传循环索引（与 UXAssist 严格一致）
                        }
                    }
                }
            }
            catch (Exception ex) { Warn("机甲舰队回收异常：" + ex.Message); }

            // 建造无人机归位/移除 + 施工统计清空 + 我方建造模块目标清空
            // （UXAssist 还会把黑雾基地的无人机挪回基地喷口——基地本身也在本次清空，故略）
            try
            {
                ConstructionSystem cs = f.constructionSystem;
                Mecha mecha = GameMain.mainPlayer != null ? GameMain.mainPlayer.mecha : null;
                GameHistoryData hist = mecha != null ? mecha.history : null;
                if (cs != null && cs.drones != null && cs.drones.buffer != null)
                {
                    for (int i = cs.drones.cursor - 1; i >= 1; i--)   // IL 对齐：槽0 是默认值恒 owner==0，会幻影 +1
                    {
                        cs.ResetDroneTargets(ref cs.drones.buffer[i]);
                        DroneComponent dc = cs.drones.buffer[i];
                        if (dc.id <= 0) continue;   // 死槽（IL_00EC 同款前置检查）
                        if (dc.owner == 0)
                        {
                            if (dc.craftId > 0) f.RemoveCraftWithComponents(dc.craftId);
                            if (mecha != null && mecha.constructionModule != null)
                                mecha.constructionModule.droneIdleCount++;
                        }
                        else
                        {
                            dc.movement = hist != null ? hist.constructionDroneMovement : 0;
                            cs.drones.buffer[i] = dc;
                        }
                    }
                }
                if (cs != null && cs.constructStats != null && cs.constructStats.buffer != null)
                {
                    for (int i = cs.constructStats.cursor - 1; i >= 0; i--)
                    {
                        ConstructStat st = cs.constructStats.buffer[i];
                        if (st.id > 0) cs.RemoveConstructStat(st.id);
                    }
                }
                if (mecha != null && mecha.constructionModule != null)
                {
                    mecha.constructionModule.autoReconstructTargetTotalCount = 0;
                    mecha.constructionModule.buildTargetTotalCount = 0;
                    mecha.constructionModule.repairTargetTotalCount = 0;
                    mecha.constructionModule.autoReconstructTargets = null;
                    mecha.constructionModule.buildTargets = null;
                    mecha.constructionModule.repairTargets = null;
                    mecha.constructionModule.tmpTargets = null;
                    mecha.constructionModule.tmpTargetsHash = null;
                    mecha.constructionModule.checkItemCursor = 0;
                }
            }
            catch (Exception ex) { Warn("建造无人机清理异常：" + ex.Message); }

            // 黑雾中继站解绑 + 地面敌人清剿 + 战斗系统释放
            try
            {
                SpaceSector sector = GameMain.spaceSector;
                EnemyDFHiveSystem hive = sector != null && sector.dfHives != null && p.star != null &&
                                         p.star.index >= 0 && p.star.index < sector.dfHives.Length
                                             ? sector.dfHives[p.star.index] : null;
                if (hive != null && hive.relays != null && hive.relays.buffer != null)
                {
                    // DFRelayComponent 是 class（程序集实证）：全长扫描 + 元素级 null/id 守卫
                    // （IL_0F59 同款 ldelem.ref+brfalse+id==i），杜绝 NRE 吞掉整个敌人清理块
                    for (int i = hive.relays.buffer.Length - 1; i >= 0; i--)
                    {
                        DFRelayComponent relay = hive.relays.buffer[i];
                        if (relay == null || relay.id != i) continue;
                        if (relay.targetAstroId == p.astroId || relay.searchAstroId == p.astroId)
                        {
                            relay.targetAstroId = 0;
                            relay.searchAstroId = 0;
                            if (relay.baseId > 0) hive.relayNeutralizedCounter++;
                            relay.LeaveBase();
                        }
                    }
                }
                if (f.enemyPool != null)
                {
                    int eLimit = Math.Min(f.enemyCursor, f.enemyPool.Length);
                    for (int i = eLimit - 1; i >= 1; i--)
                    {
                        EnemyData en = f.enemyPool[i];
                        if (en.id != i) continue;   // 严格 id==i（IL 同款）
                        int csId = en.combatStatId;
                        if (csId > 0 && f.skillSystem != null && f.skillSystem.combatStats != null &&
                            f.skillSystem.combatStats.buffer != null && csId < f.skillSystem.combatStats.buffer.Length)
                        {
                            CombatStat cst = f.skillSystem.combatStats.buffer[csId];
                            f.skillSystem.OnRemovingSkillTarget(csId, cst.originAstroId, ETargetType.CombatStat);
                            f.skillSystem.combatStats.Remove(csId);
                        }
                        CombatStat empty = CombatStat.empty;
                        f.KillEnemyFinally(i, ref empty);
                    }
                }
                if (f.enemySystem != null) f.enemySystem.Free();
                UIRoot ir2 = UIRoot.instance;
                if (ir2 != null && ir2.uiGame != null && ir2.uiGame.dfAssaultTip != null)
                    ir2.uiGame.dfAssaultTip.ClearAllSpots();
            }
            catch (Exception ex) { Warn("黑雾清理异常：" + ex.Message); }

            // 成就：发电机逐台通知（成就系统按发电机组数判定，需逐台撤销）
            try
            {
                GameScenarioLogic scenario = GameMain.gameScenario;
                if (scenario != null && scenario.achievementLogic != null && f.powerSystem != null &&
                    f.powerSystem.genPool != null && f.entityPool != null)
                {
                    PowerGeneratorComponent[] gens = f.powerSystem.genPool;
                    for (int i = 0; i < gens.Length; i++)
                    {
                        PowerGeneratorComponent g = gens[i];
                        if (g.id > 0 && g.entityId > 0 && g.entityId < f.entityPool.Length)
                        {
                            int pid = f.entityPool[g.entityId].protoId;
                            if (pid > 0)
                            {
                                scenario.achievementLogic.NotifyBeforeDismantleEntity(p.id, pid, g.entityId);
                                scenario.achievementLogic.NotifyOnDismantleEntity(p.id, pid, g.entityId);   // IL_1131 连调两个
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { Warn("成就通知异常：" + ex.Message); }

            // 卸载工厂 → 警告清理（IL_116C 顺序：先卸载再清警告，卸载中新产生的警告也能清到）
            // → 反射批量重置 → 重载（同步等待）
            p.UnloadFactory();

            try
            {
                WarningSystem ws = GameMain.data != null ? GameMain.data.warningSystem : null;
                if (ws != null && ws.warningPool != null)
                {
                    int fIdx = f.index;
                    int wLimit = Math.Min(ws.warningCursor, ws.warningPool.Length);
                    for (int i = wLimit - 1; i >= 0; i--)
                    {
                        WarningData wd = ws.warningPool[i];
                        if (wd.id == i &&
                            (wd.factoryId == fIdx ||
                             (wd.factoryId < 0 && wd.factoryId == -4 && wd.astroId == p.id)))
                            ws.RemoveWarningData(wd.id);
                    }
                }
            }
            catch (Exception ex) { Warn("警告清理异常：" + ex.Message); }

            bool combat = GameMain.data != null && GameMain.data.gameDesc != null && GameMain.data.gameDesc.isCombatMode;
            int combatCap = combat ? 1024 : 32;

            f.entityCursor = 1;
            SetFi(FiEntityRecycleCursor, f, 0, "entityRecycleCursor");
            SetFi(FiEntityCapacity, f, 0, "entityCapacity");
            InvokeMi(MiSetEntityCapacity, f, 1024, "SetEntityCapacity");

            f.craftCursor = 1;
            SetFi(FiCraftRecycleCursor, f, 0, "craftRecycleCursor");
            SetFi(FiCraftCapacity, f, 0, "craftCapacity");
            InvokeMi(MiSetCraftCapacity, f, 128, "SetCraftCapacity");

            f.prebuildCursor = 1;
            SetFi(FiPrebuildRecycleCursor, f, 0, "prebuildRecycleCursor");
            SetFi(FiPrebuildCapacity, f, 0, "prebuildCapacity");
            InvokeMi(MiSetPrebuildCapacity, f, 256, "SetPrebuildCapacity");

            f.enemyCursor = 1;
            SetFi(FiEnemyRecycleCursor, f, 0, "enemyRecycleCursor");
            SetFi(FiEnemyCapacity, f, 0, "enemyCapacity");
            f.SetEnemyCapacity(combatCap);

            f.hashSystemDynamic = new HashSystem();
            f.hashSystemStatic = new HashSystem();
            f.cargoContainer = new CargoContainer();
            f.cargoTraffic = new CargoTraffic(p);
            f.blockContainer = new MiniBlockContainer();
            f.factoryStorage = new FactoryStorage(p);
            f.powerSystem = new PowerSystem(p);
            f.constructionSystem = new ConstructionSystem(p);

            if (f.veinPool != null)
                for (int i = f.veinPool.Length - 1; i >= 1; i--)
                {
                    f.veinPool[i].minerCount = 0;
                    f.veinPool[i].minerId0 = 0;
                    f.veinPool[i].minerId1 = 0;
                    f.veinPool[i].minerId2 = 0;
                    f.veinPool[i].minerId3 = 0;
                }
            f.InitVeinHashAddress();
            f.RecalculateAllVeinGroups();
            f.InitVegeHashAddress();

            f.ruinCursor = 1;
            SetFi(FiRuinRecycleCursor, f, 0, "ruinRecycleCursor");
            SetFi(FiRuinCapacity, f, 0, "ruinCapacity");
            f.SetRuinCapacity(combatCap);

            f.factorySystem = new FactorySystem(p);
            f.enemySystem = new EnemyDFGroundSystem(p);
            f.combatGroundSystem = new CombatGroundSystem(p);
            f.defenseSystem = new DefenseSystem(p);
            f.planetATField = new PlanetATField(p);

            GameData gd = GameMain.data;
            f.transport = new PlanetTransport(gd, p);
            f.transport.Init();
            f.RefreshHashSystems();

            // 平台系统：导出旧数据 → 换新 → 导入（保留平台外置的建筑数据结构）
            try
            {
                PlatformSystem oldPlat = f.platformSystem;
                MemoryStream ms = new MemoryStream();
                if (oldPlat != null)
                {
                    BinaryWriter bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true);
                    oldPlat.Export(bw);
                    bw.Close();
                }
                f.platformSystem = new PlatformSystem(p, true);
                if (oldPlat != null)
                {
                    ms.Position = 0;
                    BinaryReader br = new BinaryReader(ms);
                    f.platformSystem.Import(br);
                    br.Close();
                }
                ms.Close();
            }
            catch (Exception ex) { Warn("平台系统重置异常：" + ex.Message); }

            f.digitalSystem = new DigitalSystem(p);

            p.LoadFactory();
            int wait = 0;
            while (!p.factoryLoaded && wait < 200000)
            {
                PlanetModelingManager.Update();
                Thread.Sleep(0);
                wait++;
            }
            if (!p.factoryLoaded) Warn("工厂重载等待超时（200000 帧自旋）。");

            // IL 在站点循环结束后统一触发一次星系站点移除事件（刷新星际物流 UI/计数）
            try
            {
                GameData gd2 = GameMain.data;
                System.Action ev = gd2 != null && gd2.galacticTransport != null
                    ? gd2.galacticTransport.OnStellarStationRemoved : null;
                if (ev != null) ev();
            }
            catch (Exception ex) { Warn("星系站点事件异常：" + ex.Message); }
        }
    }
}
