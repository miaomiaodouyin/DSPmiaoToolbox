using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 批量拿取传送带货物（新功能）：
    /// 按住 LeftShift + LeftControl，鼠标左键点击一条传送带——
    /// 一次性拿取被点击传送带上的全部货物，并沿传送带的输入连接
    /// （backInputId / leftInputId / rightInputId）递归找出全部上游传送带，
    /// 把它们载有的货物也一并拿取（直接进背包，带原版 UIItemup 计数弹窗）。
    ///
    /// 实现与保护：
    ///   · 使用原版 CargoTraffic.PickupBeltItems(player, beltId, all:true)——与原版
    ///     「点击拿取整条带货物」同一条管线，每条带只拿自己覆盖段上的货物；
    ///   · 只在空闲手（player.inhandItemId == 0，未手持建造物品）时触发，避免与
    ///     放置建筑/拉带的左键冲突；打字（VFInput.inputing）与鼠标在 UI 上
    ///     （VFInput.onGUI）时不触发；
    ///   · 上游遍历带 visited 集合与条数上限（默认 2000 条），防环形/超长链死循环；
    ///   · 修饰键可在 cfg 改（默认 LeftShift + LeftControl）。
    /// </summary>
    internal static class BeltGrabFeature
    {
        internal static ConfigEntry<bool> Enable;
        internal static ConfigEntry<KeyCode> Modifier1;      // 默认 LeftShift
        internal static ConfigEntry<KeyCode> Modifier2;      // 默认 LeftControl
        internal static ConfigEntry<bool> IncludeUpstream;   // 是否连同上游带一起拿
        internal static ConfigEntry<int> MaxBelts;           // 上游遍历条数上限
        internal static ConfigEntry<bool> IncludeInserterCargo; // 是否连同爪子上夹着的在途货物一起拿

        private static bool _logOnce;
        private static bool _errLogged;

        // —— 拓扑索引缓存（性能）：此前每次点击成功都全量重扫 beltPool + inserterPool 建两张索引
        // （大工厂每次点击 10-30ms 卡顿），但索引只随建造/拆除变化。失效信号（都是整数比较）：
        // factory/traffic 引用（换星/重载）、beltCursor/inserterCursor（新建）、
        // factory.entityRecycleCursor（拆除与槽位复用；字段私有，反射一次缓存，UxPlanetWipe 同款）。
        // 兜底正确性：消费处对缓存条目二次验证（带 entityId 匹配 / 爪 id+insertTarget 匹配），
        // 极端时序下最多漏一条上游边到下次重建，绝不会拿错网络。
        private static PlanetFactory _idxFactory;
        private static CargoTraffic _idxTraffic;
        private static int _idxBeltCursor = -1;
        private static int _idxInsCursor = -1;
        private static int _idxEntityRecycle = int.MinValue; // int.MinValue = 从未有效（含反射不可用 → 每次点击重建，退回旧行为）
        private static readonly Dictionary<int, int> EntityToBelt = new Dictionary<int, int>();      // 实体 id → 传送带 id
        private static readonly Dictionary<int, List<int>> ClawsByTarget = new Dictionary<int, List<int>>(); // 插入目标实体 id → 爪子下标列表
        private static readonly HashSet<int> _visited = new HashSet<int>();  // 洪填工作集复用（免每次点击新建）
        private static readonly Queue<int> _queue = new Queue<int>();
        private static FieldInfo _fiEntityRecycleCursor;

        /// <summary>本插件版本号（启动日志用）。</summary>
        internal static readonly string VersionText =
            typeof(BeltGrabFeature).Assembly.GetName().Version.ToString(3);

        /// <summary>绑定 cfg（由 BlueprintOffsetPlugin.Awake 调用，config = DSPBlueprintOffset.cfg）。</summary>
        internal static void Init(ConfigFile cfg)
        {            Enable = cfg.Bind("拿取传送带货物/BeltGrab", "启用", true,
                "按住修饰键 + 鼠标左键点击传送带时，一次性拿取该带及上游传送带上的全部货物（直接进背包）。");
            Modifier1 = cfg.Bind("拿取传送带货物/BeltGrab", "修饰键1", KeyCode.LeftShift,
                "拿取货物的修饰键 1（需按住）。默认 LeftShift。");
            Modifier2 = cfg.Bind("拿取传送带货物/BeltGrab", "修饰键2", KeyCode.LeftControl,
                "拿取货物的修饰键 2（需按住）。默认 LeftControl。");
            IncludeUpstream = cfg.Bind("拿取传送带货物/BeltGrab", "包含上游传送带", true,
                "开启后除被点击的传送带外，还会沿输入连接递归拿取全部上游传送带上的货物。");
            MaxBelts = cfg.Bind("拿取传送带货物/BeltGrab", "上游遍历上限", 2000,
                "上游链遍历的最大传送带条数（防环形/超长链死循环的安全上限，一般不用改）。");
            IncludeInserterCargo = cfg.Bind("拿取传送带货物/BeltGrab", "包含爪子上货物", true,
                "开启后，正被分拣器（爪子）送入这些传送带的在途货物（夹爪上夹着的那个）也会一并拿取。");
        }

        /// <summary>每帧检测（由 BlueprintOffsetPlugin.Update 调用）。</summary>
        internal static void Tick()
        {
            if (!_logOnce)
            {
                _logOnce = true;
                BlueprintOffsetPlugin.LogToolbox("[拿取货物] 监听已启动 v" + VersionText +
                    "（按住 " + Modifier1.Value + " + " + Modifier2.Value + " + 左键点击传送带拿取全部货物" +
                    (IncludeUpstream != null && IncludeUpstream.Value ? "，含上游" : "") + "）");
            }

            try
            {
                if (!GetEnable()) { return; }
                if (VFInput.inputing || VFInput.onGUI) { return; }          // 打字/鼠标在 UI 上不触发
                if (!Input.GetMouseButtonDown(0)) { return; }
                if (Modifier1 != null && !Input.GetKey(Modifier1.Value)) { return; }
                if (Modifier2 != null && !Input.GetKey(Modifier2.Value)) { return; }

                PlanetData planet = GameMain.localPlanet;
                if (planet == null || !planet.factoryLoaded) { return; }
                PlanetFactory factory = planet.factory;
                if (factory == null || factory.cargoTraffic == null) { return; }
                PlanetPhysics physics = planet.physics;
                if (physics == null || physics.raycastLogic == null || !physics.raycastLogic.castSucceed) { return; }

                EntityData ent = physics.raycastLogic.castEntity;
                if (ent.id <= 0) { return; }
                int beltId = ent.beltId;
                if (beltId <= 0 || beltId >= factory.cargoTraffic.beltPool.Length) { return; }
                if (factory.cargoTraffic.beltPool[beltId].id == 0) { return; }

                Player player = GameMain.mainPlayer;
                if (player == null) { return; }
                try { if (player.inhandItemId != 0) { return; } }           // 手持建造物品时不抢点击
                catch { }

                CargoTraffic traffic = factory.cargoTraffic;
                FactorySystem fs = factory.factorySystem;
                InserterComponent[] insPool = (fs != null) ? fs.inserterPool : null;

                // 索引 1/2（带缓存）：实体 id → 传送带 id；插入目标实体 id → 爪子下标列表。
                // 仅失效时全量重建（见字段区注释），点击帧常路径只剩整数比较。
                // recycleNow == int.MinValue 表示反射不可用 → 强制每次重建（退回旧行为）。
                int recycleNow = GetEntityRecycleCursor(factory);
                if (!ReferenceEquals(_idxFactory, factory) || !ReferenceEquals(_idxTraffic, traffic)
                    || _idxBeltCursor != traffic.beltCursor
                    || _idxInsCursor != (fs != null ? fs.inserterCursor : -1)
                    || recycleNow == int.MinValue || _idxEntityRecycle != recycleNow)
                {
                    RebuildGrabIndexes(factory, traffic, fs);
                }

                int cap = MaxBelts != null && MaxBelts.Value > 0 ? MaxBelts.Value : 2000;
                _visited.Clear();
                _queue.Clear();
                HashSet<int> visited = _visited;
                Queue<int> queue = _queue;
                visited.Add(beltId);
                queue.Enqueue(beltId);
                int belts = 0;
                int clawItems = 0;
                int pickedClaws = 0;

                // 运输图洪填：传送带（带带输入连接）+ 爪子（拾取端→插入端）两条上游边都递归
                while (queue.Count > 0 && belts < cap)
                {
                    int bid = queue.Dequeue();
                    if (bid <= 0 || bid >= traffic.beltPool.Length) { continue; }
                    BeltComponent belt = traffic.beltPool[bid];
                    if (belt.id == 0 || belt.id != bid) { continue; }

                    traffic.PickupBeltItems(player, bid, true);     // 本带全部货物入背包
                    belts++;

                    int beltEntity = belt.entityId;

                    // (1) 传送带输入连接（back/left/right）
                    if (IncludeUpstream == null || IncludeUpstream.Value)
                    {
                        EnqueueInputs(traffic, bid, visited, queue);
                    }

                    // (2) 插入本带的爪子：夹着的在途货入背包 + 顺爪子拾取端递归上游带
                    if (insPool != null && ClawsByTarget.TryGetValue(beltEntity, out List<int> claws))
                    {
                        foreach (int ii in claws)
                        {
                            InserterComponent ins = insPool[ii];
                            if (ins.id == 0 || ins.insertTarget != beltEntity) { continue; } // 缓存条目已失效（拆除/槽位复用）→ 跳过

                            // 2.23.25 修复：上游递归不再依赖"爪上有货"——空爪/待机爪仍是
                            // "带 A→带 B"的合法上游边（纯"带→爪→带"拓扑时 B 的带口输入
                            // 不含 A，全靠爪子连接）。原先 continue 会把恰好无货的整条
                            // 上游链漏掉，行为取决于爪上是否恰有货。
                            if ((IncludeUpstream == null || IncludeUpstream.Value) &&
                                EntityToBelt.TryGetValue(ins.pickTarget, out int pickBeltId))
                            {
                                // 消费端二次验证：该实体 id 现在必须仍是这条带（防缓存过期拿错上游）
                                BeltComponent pb = traffic.beltPool[pickBeltId];
                                if (pb.id == pickBeltId && pb.entityId == ins.pickTarget &&
                                    visited.Add(pickBeltId))
                                {
                                    queue.Enqueue(pickBeltId);
                                }
                            }

                            if ((IncludeInserterCargo == null || IncludeInserterCargo.Value) &&
                                ins.itemId > 0 && ins.itemCount > 0)
                            {
                                // 2.23.25 修复（刷物品 bug）：改走原版 EntityFastTakeOut 同款
                                // SendItemToPlayer(ref…)——装进背包多少、剩余多少由引用写回，
                                // 剩余真实留在爪上。原先 TryAddItemToPackage 把 count 当
                                // 全量消耗：throwTrash=false 时装不下的剩余被游戏塞进配送包/
                                // 玩家手里，而旧代码又把 (itemCount−added) 留在爪上——
                                // 同一批货物两处都有，可反复拿取。
                                int refId = ins.itemId;
                                int refCount = ins.itemCount;
                                int refInc = ins.itemInc;
                                player.SendItemToPlayer(ref refId, ref refCount, ref refInc, true, null);

                                int takenId = ins.itemId;
                                int taken = ins.itemCount - refCount;   // 本次实际进背包的数量
                                if (refId <= 0 || refCount <= 0)
                                {
                                    // 全部拿走：清空爪子（与原版退料路径一致）
                                    ins.itemId = 0;
                                    ins.stackCount = 0;
                                    ins.itemCount = 0;
                                    ins.itemInc = 0;
                                }
                                else
                                {
                                    // 部分拿取：剩余写回爪子，并维持原版不变式 stackCount ≤ itemCount
                                    ins.itemCount = (short)refCount;
                                    ins.itemInc = (short)refInc;
                                    if (ins.stackCount > ins.itemCount) { ins.stackCount = ins.itemCount; }
                                }
                                insPool[ii] = ins;              // 结构体写回
                                if (taken > 0)
                                {
                                    UIItemup.Up(takenId, taken);    // 原版同款 +N 弹窗
                                    clawItems += taken;
                                    pickedClaws++;
                                }
                            }
                        }
                    }
                }

                if (clawItems > 0)
                {
                    Notify("已拿取传送带货物入背包（含爪子上在途 " + clawItems + " 件 / " + pickedClaws + " 个爪）");
                }
                else
                {
                    Notify("已拿取当前传送带全部货物入背包");
                }
            }
            catch (Exception e)
            {
                if (!_errLogged)
                {
                    _errLogged = true;
                    BlueprintOffsetPlugin.LogToolbox("[拿取货物] 运行异常（仅报告一次）：" + e.Message);
                }
            }
        }

        /// <summary>重建两张拓扑索引（低频：仅游标/回收信号变化时；每次点击的大头开销全在这里）。</summary>
        private static void RebuildGrabIndexes(PlanetFactory factory, CargoTraffic traffic, FactorySystem fs)
        {
            EntityToBelt.Clear();
            BeltComponent[] beltPool = traffic.beltPool;
            for (int id = 1; id < beltPool.Length; id++)
            {
                BeltComponent b = beltPool[id];
                if (b.id != 0 && b.id == id) { EntityToBelt[b.entityId] = id; }
            }

            ClawsByTarget.Clear();
            InserterComponent[] insPool = (fs != null) ? fs.inserterPool : null;
            if (insPool != null)
            {
                for (int i = 1; i < insPool.Length; i++)
                {
                    InserterComponent ins = insPool[i];
                    if (ins.id == 0) { continue; }
                    if (!ClawsByTarget.TryGetValue(ins.insertTarget, out List<int> list))
                    {
                        list = new List<int>();
                        ClawsByTarget[ins.insertTarget] = list;
                    }
                    list.Add(i);
                }
            }

            _idxFactory = factory;
            _idxTraffic = traffic;
            _idxBeltCursor = traffic.beltCursor;
            _idxInsCursor = fs != null ? fs.inserterCursor : -1;
            _idxEntityRecycle = GetEntityRecycleCursor(factory);
        }

        /// <summary>PlanetFactory.entityRecycleCursor（私有字段，反射一次缓存）：任何实体拆除/复用都会使其变化，是索引缓存的可靠失效信号。</summary>
        private static int GetEntityRecycleCursor(PlanetFactory f)
        {
            try
            {
                if (_fiEntityRecycleCursor == null)
                {
                    _fiEntityRecycleCursor = typeof(PlanetFactory).GetField("entityRecycleCursor",
                        BindingFlags.NonPublic | BindingFlags.Instance);
                }
                if (_fiEntityRecycleCursor != null) { return (int)_fiEntityRecycleCursor.GetValue(f); }
            }
            catch { }
            return int.MinValue; // 反射不可用 → 缓存永不命中（每次点击重建，与旧行为等价）
        }

        /// <summary>把 beltId 的三条输入连接（back/left/right，都是上游传送带 id）入队。</summary>
        private static void EnqueueInputs(CargoTraffic traffic, int beltId, HashSet<int> visited, Queue<int> queue)
        {
            BeltComponent b = traffic.beltPool[beltId];
            TryEnqueue(traffic, b.backInputId, visited, queue);
            TryEnqueue(traffic, b.leftInputId, visited, queue);
            TryEnqueue(traffic, b.rightInputId, visited, queue);
        }

        /// <summary>功能是否启用（UI 开关与 Tick 共用读取；cfg 缺失视为关闭）。</summary>
        internal static bool GetEnable()
        {
            try { return Enable != null && Enable.Value; } catch { return false; }
        }

        /// <summary>UI 开关：写开关状态并落盘。</summary>
        internal static void SetEnable(bool value)
        {
            try
            {
                if (Enable != null)
                {
                    Enable.Value = value;
                    BuildFeatures.SaveQuiet();
                }
                BlueprintOffsetPlugin.LogToolbox("[拿取货物] 功能已" + (value ? "开启" : "关闭") + "（UI 开关，已写 cfg）");
            }
            catch { }
        }

        private static void TryEnqueue(CargoTraffic traffic, int upId, HashSet<int> visited, Queue<int> queue)
        {
            if (upId <= 0 || upId >= traffic.beltPool.Length) { return; }
            if (traffic.beltPool[upId].id == 0) { return; }
            if (!visited.Add(upId)) { return; }
            queue.Enqueue(upId);
        }

        private static void Notify(string message)
        {
            try { UIRealtimeTip.Popup(message, true, 0); } catch { }
        }
    }
}
