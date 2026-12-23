// =====================================================================================
// 奇异方块 —— 玩法功能：建设协助 + 协助采矿（StrangeCubeAssist）
// 与 StrangeCubePet 同挂在 Pet_StrangeCube 对象上；宠物切换/关闭时随对象销毁并自动还原状态。
//
// 功能1 建设协助（绿色可建造虚影 = prebuild.itemRequired==0 && !isDestroyed && protoId>0）：
//   ① 每 2 秒扫描全星球虚影：已有当前目标且仍可建造则保持（不抖动）；当前目标建完/失效后，
//      以方块当前位置为心选最近的绿色可建造虚影，方块自己飞过去悬在虚影旁 2m（切平面偏移，不顶在正上方）。
//   ② 方块拥有「独立的建设无人机」：在工厂 constructionModules 池注册墓碑占位对象（合法下标 K，id=-1）
//      防止 vanilla UpdateDrones 以 owner 下标越界；另持不入池模块实例按原版 EjectMechaDrone 参数派发
//      无人机（owner=墓碑下标 K）。CubeDronePatch 的 UpdateDrones Postfix 用原版 DroneComponent.InternalUpdate
//      驱动飞行/建造/返航，到达后由原版 ExecuteBuildTasks 真实建成；魔方与机甲的建设无人机互不占用、
//      互不屏蔽，且不修改 player.position / mecha.buildArea / 机甲无人机。
//      并发数跟随机甲建设无人机科技（constructionModule.droneCount）；cfg「建设无人机上限」
//      仅在设为 1~256 时作为上限（0 = 不限，纯跟随科技，v4.8.8 起默认）。
//   ③ 无人机起飞点与返航点 = 方块当前位置（墓碑 baseEjectPos 每帧更新），所以无人机从方块身体飞出、
//      建完一串后飞回方块身边回收；换厂/销毁/读档/航行时由本类与 CubeDronePatch 安全回收。
//   ④ 当前目标建完 → 下一次扫描选下一个最近绿色虚影，继续飞过去建造，循环往复；
//      全星球绿色可建造虚影全建完（含已被派出无人机正在建的）→ 方块 Enter(Return) 飞回机甲边上。
//   不修改 mecha.buildArea：无人机飞行/建造距离完全遵循原版。
//
// 功能2 协助采矿：
//   机甲手动采矿（PlayerAction_Mine，miningType==Vein 且 miningId>0，由真实挖矿订单触发）时，
//   方块以同口径复制 vanilla 产出路径：能耗、miningTick 增量、每产 1 个入机甲背包 + UIItemup.Up 气泡 +
//   矿脉位置同款特效、无限资源不扣矿否则扣 vein.amount/veinGroups.amount、枯竭 RemoveVeinWithComponents +
//   RecalculateVeinGroup。
//
// 安全：Update 全程 try/catch；任何异常记录 LastError 并停用本组件（不影响方块视觉体）。
// =====================================================================================
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal sealed class StrangeCubeAssist : MonoBehaviour
    {
        private static ConfigEntry<bool> _buildOn;
        private static ConfigEntry<int> _buildDrones;
        private static ConfigEntry<bool> _mineOn;
        private static ConfigEntry<float> _mineRate;
        internal static BepInEx.Logging.ManualLogSource Log;
        internal static string LastError = "ok";

        private static int CfgCapNow()
        {
            // 0 = 不限（纯跟随科技）；1~256 = 上限。测试钩子 >=0 时覆盖。
            int raw = TestCfgCap >= 0 ? TestCfgCap : (_buildDrones != null ? _buildDrones.Value : 0);
            return Mathf.Clamp(raw, 0, 256);
        }

        // ---- 诊断状态 ----
        internal static int GhostCount;          // 全星球剩余可建造虚影（绿色：req==0 且未毁，含已派无人机仍在建的）
        internal static int FreeGhostCount;      // 其中尚未指派无人机的绿色虚影数
        internal static int LaunchedGhostCount;  // 其中已被指派无人机、仍未建完的虚影数
        internal static int DispatchCount;       // 累计从方块派出的无人机架次（诊断）
        internal static bool AssistBuilding;     // 是否处于建设协助（还有绿色可建造虚影）
        internal static int DroneCount;          // 生效并发上限 = min(cfg 上限, 机甲建设无人机科技数)
        internal static int DroneTech;           // 机甲建设无人机科技数（constructionModule.droneCount）
        internal static int CubeActive;          // 当前在飞魔方无人机数
        internal static int CubeOwnerId;         // 墓碑在 constructionModules 池中的下标（0=未注册）
        internal static int OrigDroneCount = -1; // 兼容旧诊断字段（恒 -1）
        internal static long MineItems;          // 协助采矿累计产出（件）
        internal static int MineVeinId;          // 最近协助的矿脉 id（0=未协助）
        internal static int MineItemId;          // 最近协助产出的物品 id
        internal static long MineFrames;         // 协助采矿生效帧数（诊断）
        internal static long MinePulses;         // 协助产出累计次数（火花脉冲，方块视觉层消费）
        internal static int MineEffectId;        // 最近矿脉的 MiningEffect 特效 id（方块同款火花）
        internal static bool MiningNow;          // 本帧是否处于协助/机甲挖矿状态
        internal static string Dbg = "";         // CountGhosts 调试
        internal static int BuildTargetId;       // 当前方块追踪的虚影目标（0=当前无未建完目标）；建完后立即重扫
        internal static int BuildTargetProtoId;  // 目标虚影的建筑 protoId
        internal static Vector3 BuildTargetPos;  // 最近目标虚影位置（星球本地，米）；目标失联时留作悬停点
        internal static string BuildDbg = "";    // 建造扫描调试
        internal static bool TestSuppressVanilla; // 测试开关：协助期屏蔽 vanilla 机甲派无人机（仿真隔离用）
        internal static int TestCfgCap = -1;      // 测试钩子：>=0 时临时覆盖 cfg「建设无人机上限」（不写 cfg 文件）

        private ConstructionModuleComponent _cubeCm;      // 魔方不入池模块实例（id=墓碑下标 K，仅用于 CreateDrone 派发）
        private ConstructionModuleComponent _tombstone;   // 池内墓碑占位（id=-1，buffer[K] 占位防越界；vanilla 安全跳过）
        private PlanetFactory _cubeCmFactory;             // 注册时所在的工厂（读档/换星球后实例会变，需重新注册）
        private int _cubeOwnerId;                         // 墓碑下标 K（= 魔方无人机 owner）
        private ConstructionModuleComponent GetCubeCm(PlanetFactory factory)
        {
            var cs = factory != null ? factory.constructionSystem : null;
            var pool = cs != null ? cs.constructionModules : null;
            if (pool == null || pool.buffer == null) return null;
            bool valid = _cubeCm != null && _tombstone != null && _cubeCmFactory == factory && _cubeOwnerId > 0
                         && _cubeOwnerId < pool.buffer.Length
                         && object.ReferenceEquals(pool.buffer[_cubeOwnerId], _tombstone)
                         && _tombstone.id < 0 && _tombstone.entityId == 0
                         && _cubeCm.id == _cubeOwnerId;
            if (!valid)
            {
                CleanupCubeDrones();
                var tomb = pool.Add();            // Add() 自动写 id=池子下标（经 ID 属性）
                int k = tomb.id;
                tomb.id = -1;                     // 墓碑：id != 下标 → vanilla UpdateModules/DetermineLaunch/Export 全跳过
                tomb.entityId = 0;
                tomb.battleBaseId = 0;
                tomb.droneEnabled = true;
                tomb.droneConstructEnabled = true;
                tomb.droneRepairEnabled = false;
                tomb.droneCount = 0;
                tomb.droneAliveCount = 0;
                tomb.droneIdleCount = 0;
                tomb.autoReconstruct = false;
                tomb.baseEjectPos = Vector3.zero;
                tomb.autoReconstructTargetTotalCount = 0;
                tomb.buildTargetTotalCount = 0;
                tomb.repairTargetTotalCount = 0;
                var active = new ConstructionModuleComponent();
                active.id = k;                    // CreateDrone 用此 id 作为 craft.owner / drone.owner
                active.entityId = 0;
                active.battleBaseId = 0;
                active.droneEnabled = true;
                active.droneConstructEnabled = true;
                active.droneRepairEnabled = false;
                active.droneCount = 0;
                active.droneAliveCount = 0;
                active.droneIdleCount = 0;
                _tombstone = tomb;
                _cubeCm = active;
                _cubeOwnerId = k;
                _cubeCmFactory = factory;
                CubeOwnerId = k;
            }
            return _cubeCm;
        }

        /// <summary>回收当前工厂中属于魔方的全部在飞无人机，并清除墓碑引用（换厂/销毁时调用）。</summary>
        private void CleanupCubeDrones()
        {
            try
            {
                if (_cubeCmFactory != null && _cubeOwnerId > 0)
                {
                    var cs = _cubeCmFactory.constructionSystem;
                    var pool = cs != null ? cs.constructionModules : null;
                    // 只有槽位仍是我们的墓碑/空槽时才回收 owner=K 的无人机：
                    // 读档后槽位可能已被别的模块占用（K 被复用），绝不能误伤真实模块的无人机。
                    bool slotOurs = pool != null && pool.buffer != null && _cubeOwnerId < pool.buffer.Length
                        && (pool.buffer[_cubeOwnerId] == null || object.ReferenceEquals(pool.buffer[_cubeOwnerId], _tombstone));
                    if (slotOurs)
                    {
                        CubeDroneCore.RecycleAllOwned(_cubeCmFactory, _cubeOwnerId);
                        // 释放墓碑槽位（ObjectPool.Remove 仅处理 ID!=0 的项 → 回收下标，避免每次切换宠物泄漏一个槽位）
                        if (_tombstone != null && pool != null && pool.buffer != null && _cubeOwnerId < pool.buffer.Length
                            && object.ReferenceEquals(pool.buffer[_cubeOwnerId], _tombstone))
                        {
                            try { pool.Remove(_cubeOwnerId); } catch (Exception) { }
                        }
                    }
                }
            }
            catch (Exception) { }
            _tombstone = null;
            _cubeCm = null;
            _cubeOwnerId = 0;
            _cubeCmFactory = null;
            CubeOwnerId = 0;
            CubeActive = 0;
        }
        private float _scanT;             // 全星球扫描计时（每 2 秒）
        private double _acc;              // 采矿进度累加器（1 item = MiningTime*10000）
        private int _lastMiningTick = -1; // vanilla miningTick 上次快照（保留诊断）
        private System.Reflection.MethodInfo _addStat;
        // ---- v1.3.9 后台扫描状态（主线程私有）----
        private int _cacheRem, _cacheFree, _cacheLaunched; // 最近一次后台结果的计数缓存
        private int[] _sortedIds = new int[0];              // 最近一次后台结果的空闲虚影距离升序表
        private bool _hasResult;                            // 是否收到过任何扫描结果
        private float _scanStartT = -999f;                  // 上次启动后台扫描的时刻（节流 0.25s）
        private float _probeT = -999f;                      // remaining==0 时的 early-exit 探测节流（0.5s）

        /// <summary>产出脉冲回调（方块视觉层订阅：矿脉位置放同款火花 + 方块挖矿动画）。</summary>
        internal static Action<int> OnMinePulse;

        public static void Init(ConfigFile cfg)
        {
            _buildOn = cfg.Bind("奇异方块/StrangeCube", "协助建设", true, "有绿色可建造虚影时，方块每2秒扫描全星球、自己飞到虚影旁2m悬停，从身体放出建设无人机按原版规则协助建造（数量跟随建设无人机科技，受「建设无人机上限」限制）；全部建完后飞回机甲。");
            // v4.8.8：默认 0 = 纯跟随科技（旧行为默认 12 会把高科技玩家压回 12，判为 bug）。
            // 键名换为「建设无人机上限V2」：老配置文件里已保存的 12 不会残留在新键上。
            _buildDrones = cfg.Bind("奇异方块/StrangeCube", "建设无人机上限V2", 0, "魔方独立建设无人机数量：0 = 完全跟随机甲建设无人机科技（推荐）；1~256 = 额外设上限（并发 = min(本项, 科技数)）。与机甲的建设无人机完全独立、互不占用。");
            _mineOn = cfg.Bind("奇异方块/StrangeCube", "协助采矿", true, "机甲手动采集矿脉时，方块一起采集当前矿脉，产出直接进机甲背包并弹气泡。");
            _mineRate = cfg.Bind("奇异方块/StrangeCube", "协助采矿倍率", 1f, "协助采矿速率倍率（1 = 与机甲手采同速，0~5）。");
            CubeDronePatch.Apply();   // 独立魔方无人机驱动（UpdateDrones Postfix/守卫）+ 读档清理（Import Postfix）
        }

        private void Update()
        {
            try { Tick(); }
            catch (Exception ex)
            {
                enabled = false;
                LastError = "assist-" + ex.GetType().Name + ":" + ex.Message;
                if (Log != null) Log.LogError("[Pets] 奇异方块协助停用（异常）: " + ex);
                else UnityEngine.Debug.LogError("[Pets] 奇异方块协助停用（异常）: " + ex);
            }
        }

        private Vector3 CubeLocal()
        {
            var lp = GameMain.localPlanet;
            if (lp != null && lp.gameObject != null)
                return lp.gameObject.transform.InverseTransformPoint(transform.position);
            return transform.position;
        }

        private void Tick()
        {
            Player player = GameMain.mainPlayer;
            Mecha mecha = player != null ? player.mecha : null;
            PlanetFactory factory = null;
            try { factory = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null; }
            catch (Exception) { factory = null; }
            if (player == null || mecha == null || factory == null)
            {
                CleanupCubeDrones();
                ResetMine();
                ResetScanCache();
                BuildTargetId = 0;
                BuildTargetProtoId = 0;
                AssistBuilding = false;
                GhostCount = FreeGhostCount = LaunchedGhostCount = 0;
                CubeActive = 0;
                DroneCount = 0;
                DroneTech = 0;
                return;
            }

            // 联机安全门（v1.3.10）：非主机客户端不写任何权威状态（不派建/不扣矿脉），
            // 只保留视觉（StrangeCubePet 状态机读到 AssistBuilding=false 会回到跟随盘旋）。
            if (!MultiplayerGate.FeaturesEnabled)
            {
                CleanupCubeDrones();
                ResetMine();
                ResetScanCache();
                BuildTargetId = 0;
                BuildTargetProtoId = 0;
                AssistBuilding = false;
                GhostCount = FreeGhostCount = LaunchedGhostCount = 0;
                CubeActive = 0;
                DroneCount = 0;
                return;
            }

            // 换厂/换星：旧厂的在飞魔方无人机先回收（墓碑留在旧厂池内无副作用，工厂卸载时随之释放）
            if (_cubeCmFactory != null && _cubeCmFactory != factory)
            {
                CleanupCubeDrones();
                ResetScanCache(); // 旧厂缓存/在途结果作废（结果侧还有 factoryId 二次丢弃）
            }

            Vector3 cubeLocal = CubeLocal();
            // 墓碑的起飞点/返航点 = 方块当前位置（即便不在建设，也让返航中的魔方无人机追着方块回收）
            if (_tombstone != null && _cubeCmFactory == factory)
                _tombstone.baseEjectPos = cubeLocal;

            // ================= 功能1：建设协助 =================
            // v1.3.9 后台扫描：计数/选目标/距离排序 由 Task.Run 完成（CubeGhostScan），
            // 主线程每帧只做 O(1) 调度 + 结果应用（应用前逐项再验证）。
            ApplyScanResults(factory);
            MaybeStartScan(factory, cubeLocal, player);
            int remaining = _cacheRem;

            // 需求3：建设无人机数量跟随科技（机甲 constructionModule.droneCount），cfg 上限仅作上限（0=不限）
            int tech = 0;
            try { tech = mecha.constructionModule != null ? Mathf.Clamp(mecha.constructionModule.droneCount, 0, 256) : 0; }
            catch (Exception) { tech = 0; }
            int cfgCap = CfgCapNow();
            DroneTech = tech;
            bool sailingNow = false;
            try { sailingNow = player.sailing; } catch (Exception) { sailingNow = false; }
            DroneCount = cfgCap > 0 ? Mathf.Clamp(Mathf.Min(tech, cfgCap), 0, 256) : Mathf.Clamp(tech, 0, 256);

            bool active = _buildOn.Value && remaining > 0 && !sailingNow;
            if (active)
            {
                ConstructionModuleComponent cm = GetCubeCm(factory);
                if (cm != null)
                {
                    if (_tombstone != null)
                    {
                        _tombstone.baseEjectPos = cubeLocal;
                        _tombstone.droneEnabled = true;
                        _tombstone.droneConstructEnabled = true;
                        _tombstone.droneRepairEnabled = false;
                    }

                    AssistBuilding = true;
                    TryDispatchDrones(factory, player, cubeLocal);
                    CubeActive = CubeDroneCore.CountActive(factory, _cubeOwnerId);
                }
                else
                {
                    AssistBuilding = false;
                    BuildTargetId = 0;
                    BuildTargetProtoId = 0;
                    CubeActive = 0;
                }
            }
            else
            {
                AssistBuilding = false;
                BuildTargetId = 0;
                BuildTargetProtoId = 0;
                if (_tombstone != null && _cubeCmFactory == factory)
                {
                    // 不再派新机；已在飞的由 CubeDronePatch 按 droneEnabled=false 安全返航回收
                    _tombstone.droneEnabled = false;
                    _tombstone.baseEjectPos = cubeLocal;
                    CubeActive = CubeDroneCore.CountActive(factory, _cubeOwnerId);
                }
                else CubeActive = 0;
            }

            // ================= 功能2：协助采矿 =================
            AssistMine(player, mecha, factory);
        }

        /// <summary>应用后台扫描结果（主线程每帧调用）：工厂不匹配的丢弃；计数进缓存；
        /// 目标/排序列表应用前逐项再验证（后台读到的是主线程写进行中的数据，结果只作建议）。</summary>
        private void ApplyScanResults(PlanetFactory factory)
        {
            while (CubeGhostScan.TryGetResult(out CubeGhostScan.Result res))
            {
                if (res.factoryId != factory.planetId) continue; // 旧厂/读档前结果：丢弃
                CubeGhostScan.ScansDone++;
                CubeGhostScan.ScanMsSum += res.scanMs;
                if (res.scanMs > CubeGhostScan.ScanMsMax) CubeGhostScan.ScanMsMax = res.scanMs;

                _cacheRem = res.remaining;
                _cacheFree = res.free;
                _cacheLaunched = res.launched;
                GhostCount = res.remaining;
                FreeGhostCount = res.free;
                LaunchedGhostCount = res.launched;
                _sortedIds = res.sortedIds ?? new int[0];
                _hasResult = true;
                Dbg = "bg rem=" + res.remaining + " free=" + res.free + " launched=" + res.launched
                    + " ms=" + res.scanMs + " scans=" + CubeGhostScan.ScansDone;

                // 目标应用（保持/重选由后台判定，主线程用实时数据复核）
                if (res.targetId > 0 && IsFreeGhost(factory, res.targetId))
                {
                    BuildTargetId = res.targetId;
                    BuildTargetProtoId = res.targetProto;
                    BuildTargetPos = res.targetPos;
                    BuildDbg = (res.keep ? "bg keep" : "bg pick") + " tgt=" + res.targetId + "/" + res.targetProto
                        + " free=" + res.free + " ms=" + res.scanMs;
                }
                else
                {
                    BuildTargetId = 0;
                    BuildTargetProtoId = 0;
                    BuildDbg = res.targetId > 0 ? "bg tgt grabbed, free=" + res.free : "bg wait free=0 (launched=" + res.launched + ")";
                }
            }
        }

        /// <summary>调度后台扫描（主线程）：常规周期 2 秒；目标失效/尚无结果/缓存清零后出现新虚影 → 0.25s 节流快速重扫。</summary>
        private void MaybeStartScan(PlanetFactory factory, Vector3 cubeLocal, Player player)
        {
            if (!_buildOn.Value) return;
            bool sailing = false;
            try { sailing = player != null && player.sailing; } catch (Exception) { }
            if (sailing) return;

            // 目标失效快速重扫仅在上次结果还有空闲虚影时（可能是目标建完/被抢，尽快补位）；
            // free==0（全部在飞）时按 2 秒周期等待，避免 0.25s 任务风暴。
            bool targetValid = IsTargetValid(factory, BuildTargetId);
            bool need = !_hasResult || Time.time - _scanT >= 2f || (!targetValid && _cacheFree > 0);
            // 缓存说"没有虚影"时做廉价 early-exit 探测（找到第一个绿色虚影就触发重扫）
            if (!need && _cacheRem == 0 && Time.time - _probeT >= 0.5f)
            {
                _probeT = Time.time;
                int firstId;
                if (TryGetFirstGreenGhost(factory, out firstId))
                {
                    need = true;
                    // 新贴蓝图秒反应：探测命中且当前无目标 → 立即立标（主线程实时数据，已验证空闲）。
                    // 后台排序结果稍后到达会覆盖/复核（keep 判定按 BuildTargetId）。修复 v1.3.9 引入的
                    // 0.25~0.75s 异步延迟让机甲抢先认领全部近处虚影、方块不再飞往虚影的回归。
                    if (BuildTargetId == 0 && IsFreeGhost(factory, firstId))
                    {
                        BuildTargetId = firstId;
                        BuildTargetProtoId = factory.prebuildPool[firstId].protoId;
                        BuildTargetPos = factory.prebuildPool[firstId].pos;
                        BuildDbg = "probe tgt=" + firstId + " (fast claim, bg scan follows)";
                    }
                }
            }
            if (!need) return;
            if (Time.time - _scanStartT < 0.25f) return; // 快速触发也限 0.25s 一发，防止任务风暴

            var snap = new CubeGhostScan.Snapshot
            {
                buffer = factory.prebuildPool,
                cursor = factory.prebuildCursor,
                factoryId = factory.planetId,
                cubeLocal = cubeLocal,
                keepTargetId = BuildTargetId,
            };
            if (snap.buffer == null) return;
            if (CubeGhostScan.TryStart(ref snap))
            {
                _scanT = Time.time;
                _scanStartT = Time.time;
            }
        }

        /// <summary>廉价探测：全池找第一个绿色可建造虚影（找到即返回，O(直到第一个)）。
        /// 用于后台计数为 0 时快速发现新贴的蓝图，触发立即重扫；命中即返回其 id 供"秒立标"。</summary>
        private static bool TryGetFirstGreenGhost(PlanetFactory factory, out int firstId)
        {
            firstId = 0;
            var pool = factory.prebuildPool;
            if (pool == null) return false;
            int cur = Mathf.Min(factory.prebuildCursor, pool.Length);
            for (int i = 1; i < cur; i++)
            {
                PrebuildData pd = pool[i];
                if (pd.id == i && pd.protoId > 0 && !pd.isDestroyed && pd.itemRequired == 0) { firstId = i; return true; }
            }
            return false;
        }

        private static bool IsFreeGhost(PlanetFactory factory, int id)
        {
            if (id <= 0) return false;
            var pool = factory.prebuildPool;
            if (pool == null || id >= pool.Length || id >= factory.prebuildCursor) return false;
            PrebuildData pd = pool[id];
            return pd.id == id && pd.protoId > 0 && !pd.isDestroyed && pd.itemRequired == 0
                && !pd.builderLaunched && pd.builderModuleId != -1;
        }

        private static bool IsTargetValid(PlanetFactory factory, int id)
        {
            if (id <= 0) return false;
            var pool = factory.prebuildPool;
            if (pool == null || id >= pool.Length || id >= factory.prebuildCursor) return false;
            PrebuildData pd = pool[id];
            return pd.id == id && pd.protoId > 0 && !pd.isDestroyed && pd.itemRequired == 0;
        }

        /// <summary>
        /// 方块就位（距当前虚影切平面 &lt;= 4m）且当前目标仍空闲时，从方块身体放出无人机：
        /// 每架按原版 movement（1~4）领一串离方块最近的绿色虚影（首个=当前目标），
        /// 并发上限 = min(cfg 上限, 机甲建设无人机科技数)，与机甲无人机完全独立。
        /// </summary>
        private void TryDispatchDrones(PlanetFactory factory, Player player, Vector3 cubeLocal)
        {
            int tid = BuildTargetId;
            if (tid <= 0 || !IsFreeGhost(factory, tid)) return;
            var pool = factory.prebuildPool;
            if (pool == null || tid >= pool.Length) return;
            // 用切面（水平）距离判定就位——高地形/坡地上的虚影，3D 距离会因高度差虚大，
            // 导致方块明明就在虚影旁边却不派无人机（高建筑建不出来的真实原因）。
            Vector3 diff = pool[tid].pos - cubeLocal;
            float radial = Vector3.Dot(diff, cubeLocal.normalized);
            float dist = Mathf.Sqrt(Mathf.Max(0f, diff.sqrMagnitude - radial * radial));
            if (dist > 4.0f) return;   // 悬停点为虚影旁 2m（切平面距离）

            // 需求3：并发数跟随科技（机甲 constructionModule.droneCount），cfg 仅作上限（0=不限）
            int tech = 0;
            try { tech = player.mecha != null && player.mecha.constructionModule != null ? player.mecha.constructionModule.droneCount : 0; }
            catch (Exception) { tech = 0; }
            int cfgCap = CfgCapNow();
            int cap = cfgCap > 0 ? Mathf.Clamp(Mathf.Min(tech, cfgCap), 0, 256) : Mathf.Clamp(tech, 0, 256);
            if (cap <= 0) return;
            try { if (player.sailing) return; } catch (Exception) { }

            int movement = 1;
            try
            {
                if (factory.gameData != null && factory.gameData.history != null)
                    movement = Mathf.Clamp(factory.gameData.history.constructionDroneMovement, 1, 4);
            }
            catch (Exception) { movement = 1; }

            // 并发只看「魔方自己的在飞无人机数」（owner=墓碑下标 K、stage!=0），与机甲无人机零关联
            int owner = _cubeOwnerId;
            if (_cubeCm == null || owner <= 0) return;
            int active = CubeDroneCore.CountActive(factory, owner);
            CubeActive = active;
            int canLaunch = cap - active;
            if (canLaunch <= 0) return;

            // v1.3.9：候选列表来自后台扫描的排序列表（≤2s 旧），逐项 IsFreeGhost 实时复核；
            // 无人机起飞标记只写主线程（MarkLaunched），后台只读。
            int[] sorted = _sortedIds ?? new int[0];
            var order = new List<int>(sorted.Length + 1);
            order.Add(tid);            // 当前目标优先，第一架无人机第一站就是它
            for (int si = 0; si < sorted.Length; si++)
                if (sorted[si] != tid && IsFreeGhost(factory, sorted[si]))
                    order.Add(sorted[si]);

            var cs = factory.constructionSystem;
            if (cs == null) return;
            int idx = 0, launchedNow = 0;
            for (int n = 0; n < canLaunch && idx < order.Count; n++)
            {
                int g0 = 0, g1 = 0, g2 = 0, g3 = 0;
                while (idx < order.Count)
                {
                    int cand = order[idx++];
                    if (!IsFreeGhost(factory, cand)) continue;
                    if (g0 == 0) { g0 = cand; if (movement <= 1) break; }
                    else if (g1 == 0) { g1 = cand; if (movement <= 2) break; }
                    else if (g2 == 0) { g2 = cand; if (movement <= 3) break; }
                    else { g3 = cand; break; }
                }
                if (g0 <= 0) break;

                bool created = false;
                try
                {
                    Vector3 start = cubeLocal;
                    Vector3 h = cs._obj_hpos(-g0, ref start);
                    // 与 vanilla EjectMechaDrone 同样的起飞向量，只是起点=方块身体
                    Vector3 vec2 = start + start.normalized * 4.5f + ((h - start).normalized + UnityEngine.Random.insideUnitSphere) * 1.5f;
                    ref DroneComponent d = ref _cubeCm.CreateDrone(factory, start, Quaternion.LookRotation(vec2), Vector3.zero);
                    d.stage = 1;
                    d.priority = 0;
                    d.targetObjectId = -g0;
                    d.nextTarget1ObjectId = g1 > 0 ? -g1 : 0;
                    d.nextTarget2ObjectId = g2 > 0 ? -g2 : 0;
                    d.nextTarget3ObjectId = g3 > 0 ? -g3 : 0;
                    d.targetPos = h;
                    d.initialVector = vec2;
                    d.progress = 0f;
                    d.movement = movement;
                    created = true;
                }
                catch (Exception ex)
                {
                    BuildDbg += " dispatch-ex=" + ex.GetType().Name + ":" + ex.Message;
                }
                if (!created) break;
                MarkLaunched(pool, g0);
                MarkLaunched(pool, g1);
                MarkLaunched(pool, g2);
                MarkLaunched(pool, g3);
                launchedNow++;
            }
            if (launchedNow > 0)
            {
                DispatchCount += launchedNow;
                BuildDbg += " dispatch=" + launchedNow + " d=" + dist.ToString("0.0");
            }
        }

        private static void MarkLaunched(PrebuildData[] pool, int id)
        {
            if (id <= 0 || id >= pool.Length) return;
            pool[id].builderLaunched = true;
            pool[id].builderModuleId = 0;
            pool[id].builderValue = 0f;
        }

        /// <summary>机甲手动采矿时的协助产出（复刻 vanilla PlayerAction_Mine 的矿脉分支）。</summary>
        private void AssistMine(Player player, Mecha mecha, PlanetFactory factory)
        {
            var mine = player.controller != null ? player.controller.actionMine : null;
            if (!_mineOn.Value || mine == null)
            {
                ResetMine();
                return;
            }
            if (mine.miningType != EObjectType.Vein || mine.miningId <= 0)
            {
                ResetMine();
                return;
            }
            _lastMiningTick = mine.miningTick;
            MineFrames++;
            MineCore(player, mecha, factory, mine.miningId, Mathf.Min(Time.deltaTime, 0.1f));
        }

        /// <summary>
        /// 采矿产出核（一帧）：能耗 + 进度累加 + 产出入背包 + 扣矿量/枯竭处理。
        /// 返回本帧产出件数。运行路径与测试钩子（DebugMineTicks）共用。
        /// </summary>
        internal int MineCore(Player player, Mecha mecha, PlanetFactory factory, int veinId, float dt)
        {
            if (veinId <= 0 || veinId >= factory.veinPool.Length) { _acc = 0; return 0; }
            VeinData vein = factory.veinPool[veinId];
            if (vein.id != veinId || vein.amount <= 0) { _acc = 0; return 0; }
            VeinProto vp = LDB.veins.Select((int)vein.type);
            if (vp == null || vp.MiningItem <= 0) { _acc = 0; return 0; }

            MineVeinId = veinId;
            MineItemId = vp.MiningItem;
            MineEffectId = vp.MiningEffect;
            MiningNow = true;

            // ---- 能耗（每帧，与 vanilla 同口径）----
            double power = mecha.miningPower * mecha.reactorPowerConsRatio * dt * Mathf.Clamp(_mineRate.Value, 0f, 5f);
            double used;
            float ratio;
            mecha.QueryEnergy(power, out used, out ratio);
            mecha.coreEnergy -= used;
            mecha.MarkEnergyChange(Mecha.EC_MINE, -power);

            // ---- 进度与产出 ----
            _acc += (double)((int)(mecha.miningSpeed * ratio * 10000f * Mathf.Clamp(_mineRate.Value, 0f, 5f) + 0.49f));
            int threshold = vp.MiningTime * 10000;
            bool infinite = GameMain.data.gameDesc != null && GameMain.data.gameDesc.isInfiniteResource;
            int produced = 0;
            int guard = 0;
            while (_acc >= threshold && guard++ < 50)
            {
                _acc -= threshold;
                int got = player.TryAddItemToPackage(vp.MiningItem, 1, 0, true, 0, false);
                if (got > 0)
                {
                    MineItems += got; produced += got;
                    MinePulses++;
                    // 与机甲同款：每挖到 1 个就弹一次 +1 产出气泡
                    try { UIItemup.Up(vp.MiningItem, 1); } catch (Exception) { }
                    // 与 vanilla PlayerAction_Mine 同款火花：矿脉本体
                    try
                    {
                        var rot = Maths.SphericalRotation(vein.pos, 0f);
                        VFEffectEmitter.Emit(vp.MiningEffect, vein.pos, rot);
                    }
                    catch (Exception) { }
                    if (OnMinePulse != null) { try { OnMinePulse(vp.MiningEffect); } catch (Exception) { } }
                }
                try
                {
                    if (_addStat == null)
                        _addStat = typeof(PlayerAction_Mine).GetMethod("AddProductionStat",
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                            null, new Type[] { typeof(int), typeof(int), typeof(PlanetFactory) }, null);
                    var mineObj = player.controller != null ? player.controller.actionMine : null;
                    if (_addStat != null && mineObj != null) _addStat.Invoke(mineObj, new object[] { vp.MiningItem, 1, factory });
                }
                catch (Exception) { _addStat = null; }

                if (!infinite)
                {
                    factory.veinPool[veinId].amount -= 1;
                    if (vein.groupIndex >= 0 && vein.groupIndex < factory.veinGroups.Length)
                        factory.veinGroups[vein.groupIndex].amount -= 1L;
                }
                if (!infinite && factory.veinPool[veinId].amount <= 0)
                {
                    int gid = factory.veinPool[veinId].groupIndex;
                    factory.RemoveVeinWithComponents(veinId);
                    factory.RecalculateVeinGroup(gid);
                    _acc = 0;
                    break;
                }
            }
            return produced;
        }

        /// <summary>测试钩子：对指定矿脉强跑 N 帧（dt=1/60）协助采矿核，验证产出/扣量/背包路径。</summary>
        internal int DebugMineTicks(int veinId, int ticks)
        {
            var player = GameMain.mainPlayer;
            if (player == null || player.mecha == null || GameMain.data == null) return 0;
            int produced = 0;
            for (int i = 0; i < ticks; i++)
                produced += MineCore(player, player.mecha, GameMain.data.localLoadedPlanetFactory, veinId, 1f / 60f);
            return produced;
        }

        private void ResetMine()
        {
            _acc = 0;
            _lastMiningTick = -1;
            MineVeinId = 0;
            MineItemId = 0;
            MiningNow = false;
        }

        /// <summary>清空后台扫描缓存并丢弃在途结果（换厂/停用/销毁时调用，主线程）。</summary>
        private void ResetScanCache()
        {
            _cacheRem = _cacheFree = _cacheLaunched = 0;
            _sortedIds = new int[0];
            _hasResult = false;
            CubeGhostScan.Flush();
            BuildDbg = "reset";
        }

        private void OnDestroy()
        {
            try
            {
                AssistBuilding = false;
                CleanupCubeDrones();
                ResetScanCache();
                TestSuppressVanilla = false;
                BuildTargetId = 0;
                BuildTargetProtoId = 0;
                CubeActive = 0;
            }
            catch (Exception ex)
            {
                LastError = "destroy-" + ex.GetType().Name + ":" + ex.Message;
            }
        }

    /// <summary>协助功能诊断 JSON。</summary>
        internal static string Snapshot()
        {
            // 实时统计魔方在飞无人机（宠物根对象被航行隐藏时 Tick 不跑，不能用可能过期的 CubeActive 缓存）
            int liveActive = CubeActive;
            try
            {
                if (CubeOwnerId > 0)
                {
                    var fNow = GameMain.data != null ? GameMain.data.localLoadedPlanetFactory : null;
                    liveActive = CubeDroneCore.CountActive(fNow, CubeOwnerId);
                }
            }
            catch (Exception) { }
            return "{\"buildOn\":" + (_buildOn != null && _buildOn.Value ? "true" : "false")
                + ",\"mineOn\":" + (_mineOn != null && _mineOn.Value ? "true" : "false")
                + ",\"ghosts\":" + GhostCount
                + ",\"free\":" + FreeGhostCount
                + ",\"launched\":" + LaunchedGhostCount
                + ",\"dispatch\":" + DispatchCount
                + ",\"building\":" + (AssistBuilding ? "true" : "false")
                + ",\"drone\":" + DroneCount
                + ",\"techDrone\":" + DroneTech
                + ",\"cubeActive\":" + liveActive
                + ",\"cubeOwner\":" + CubeOwnerId
                + ",\"cubeStep\":" + CubeDroneCore.StepCalls
                + ",\"cubeRecycle\":" + CubeDroneCore.RecycleFrames
                + ",\"cubeErr\":\"" + (CubeDroneCore.LastError ?? "").Replace("\"", "'")
                + "\",\"droneOrig\":" + OrigDroneCount
                + ",\"boosted\":false"
                + ",\"tgt\":" + BuildTargetId
                + ",\"tgtProto\":" + BuildTargetProtoId
                + ",\"scanN\":" + CubeGhostScan.ScansDone
                + ",\"scanMs\":" + (CubeGhostScan.ScansDone > 0 ? (CubeGhostScan.ScanMsSum / CubeGhostScan.ScansDone) : 0.0).ToString("0.00")
                + ",\"scanMax\":" + CubeGhostScan.ScanMsMax.ToString("0.00")
                + ",\"scanQ\":" + CubeGhostScan.QueueDepth
                + ",\"scanRun\":" + (CubeGhostScan.Running ? "true" : "false")
                + ",\"suppress\":false"
                + ",\"tint\":\"" + StrangeCubePet.TintState + "\""
                + ",\"rdir\":false"
                + ",\"ejr\":0"
                + ",\"mineItems\":" + MineItems
                + ",\"mineVein\":" + MineVeinId
                + ",\"mineItem\":" + MineItemId
                + ",\"mineFrames\":" + MineFrames
                + ",\"minePulses\":" + MinePulses
                + ",\"mineEffect\":" + MineEffectId
                + ",\"miningNow\":" + (MiningNow ? "true" : "false")
                + ",\"infinite\":" + (GameMain.data != null && GameMain.data.gameDesc != null && GameMain.data.gameDesc.isInfiniteResource ? "true" : "false")
                + ",\"err\":\"" + (LastError ?? "").Replace("\"", "'")
                + "\",\"dbg\":\"" + (Dbg ?? "").Replace("\"", "'")
                + "\",\"bdbg\":\"" + (BuildDbg ?? "").Replace("\"", "'") + "\"}";
        }
    }
}
