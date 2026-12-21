// =====================================================================================
// 奇异方块 —— 玩法功能：战斗还击（StrangeCubeCombat，v1.3.8 多目标版）
// 需求：黑雾攻击机甲时，方块自动还击；机制参考精准无人机的机甲激光 skill shot 路径；
//       攻击期间方块变色为红色。火力可同时攻击最多 24 个目标（cfg「同时攻击目标数」）。
//
// 触发：Harmony Postfix 挂 SkillSystem.AddMechaHatred(casterAstroId, casterId, damage)
//       —— 机甲被黑雾击中时 vanilla 唯一入口（地面 112275 传 factory.planetId + enemy.id，
//       太空 111779/112543 传 caster.astroId + caster.id）。攻击者进目标表（刷新/新增/挤掉最旧），
//       追击窗口 20s。每个目标独立过期时间与射击节流，互不打断。
// 射击：引用「精准无人机」（proto 5102，docs\游戏资产ID-DSP.csv L162）的攻击弹药与火力 ——
//       地面：factory.skillSystem.fighterPlasmas（RunBehavior_Engage_AttackPlasma_Ground 同参数：
//       LocalGeneralProjectile hitIndex=15、speed=2.7、提前量 lead=dist/(2.7*60)、life=18、
//       damageIncoming 预计算 + CombatStat 统计）；太空：skillSystem.warshipTypeFPlasmas
//       （太空战斗机 5112 同参数：hitIndex=26、5 倍距离速度+提前量、damageIncoming 预计算、life=120）。
//       伤害/射速取 proto 的 craftUnitAttackDamage0 / craftUnitRoundInterval0 并套用机甲战斗科技加成
//       （combatDroneDamageRatio × energyDamageScale），与真实无人机同款公式。
// v1.3.8b 嘲讽转移：地面/太空弹 caster=Player/1 —— 命中伤害归属机甲，vanilla 仇恨管线
//       （AddGroundEnemyHatred/AddSpaceEnemyHatred）会把黑雾仇恨与进化威胁记到玩家头上，
//       作为方块本体无敌的平衡代价（开火=拉仇恨，黑雾会更集中地攻击机甲）。
//       （精准无人机=5102 等离子弹；5103 是「攻击无人机」激光版 —— v1.3.8d 已纠正。）
// 变色：StrangeCubePet.UpdateTint 检查 Firing → TintState="red"（hue 0），优先于挖矿黄/建造绿。
// 航行门控：PetCatalog 航行隐藏时（activeInHierarchy=false）不发射（方块收起）；落地恢复。
// 安全：Tick 全程 try/catch，异常记录 LastError 并停用本帧逻辑（不影响方块本体）。
// =====================================================================================
using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal static class StrangeCubeCombat
    {
        internal const int MaxSlots = 24;   // 目标槽位硬上限

        private static ConfigEntry<bool> _combatOn;
        private static ConfigEntry<int> _damage;
        private static ConfigEntry<float> _interval;
        private static ConfigEntry<float> _duration;
        private static ConfigEntry<float> _range;
        private static ConfigEntry<int> _maxTargets;
        private static bool _patched;

        internal const int DroneProtoId = 5102; // 精准无人机（Precision Drone，等离子战斗无人机；5103=攻击无人机）
        private static PrefabDesc _dronePdesc;  // 无人机武器参数（伤害/射速），懒加载
        internal static string Wpn = "init";    // 武器解析诊断（drone-5102 / fallback）

        internal static BepInEx.Logging.ManualLogSource Log;
        internal static string LastError = "ok";

        // ---- 战斗状态（StrangeCubePet 变色消费）----
        internal static bool Firing;          // 任一目标在追击窗口内且有效（方块保持红色）
        internal static int ShotsFired;       // 累计发射的激光数
        internal static int TargetId;         // 首个活跃目标敌 id（0=无，兼容旧诊断）
        internal static int TargetAstroId;    // 首个活跃目标 astroId（地面=planetId）
        internal static int TargetCount;      // 当前活跃目标数（0~24）
        internal static string Dbg = "init";  // 最近一帧决策（诊断）
        internal static int HatredCalls;      // AddMechaHatred 补丁命中次数（含被过滤掉的）
        internal static int HatredAdds;       // 实际入表的攻击事件数
        internal static int FireGroundShots;  // 地面等离子弹发射计数（诊断：路径确认）
        internal static int FireSpaceShots;   // 太空弹发射计数（诊断：路径确认）
        internal static int MaxCursor;        // 诊断：fighterPlasmas.cursor 峰值（每帧采样）
        internal static int MinLife;          // 诊断：我方等离子弹出现过的最小 life
        internal static int LastLife;         // 诊断：最近一帧存活我方弹的 life（-1=无）

        private struct Tgt
        {
            public int astroId;
            public int id;
            public double expireAt;   // GameMain.gameTime 追击截止
            public float nextShotAt;  // Time.time 该槽下次允许发射
        }
        private static readonly Tgt[] _tgts = new Tgt[MaxSlots];

        /// <summary>注册配置 + 挂 Harmony 钩子（StrangeCube.Register 调用，幂等）。</summary>
        internal static void Init(ConfigFile cfg, BepInEx.Logging.ManualLogSource log)
        {
            if (_combatOn != null) return;
            Log = log;
            _combatOn = cfg.Bind("奇异方块/StrangeCube", "战斗还击", true, "黑雾攻击机甲时，方块自动用激光还击攻击者（发射点=方块当前位置，机甲被谁打就打谁），追击一段时间后收火。");
            _damage = cfg.Bind("奇异方块/StrangeCube", "攻击伤害", 150, "每发激光伤害（1~100000）。");
            _interval = cfg.Bind("奇异方块/StrangeCube", "攻击间隔秒", 0.4f, "两发激光之间的间隔（0.05~5 秒，每个目标独立计时）。");
            _duration = cfg.Bind("奇异方块/StrangeCube", "追击时长秒", 20f, "被击中后持续还击的时长（1~300 秒，期间方块保持红色）。");
            _range = cfg.Bind("奇异方块/StrangeCube", "攻击射程米", 100f, "地面目标与方块的距离上限（5~2000 米，超程等对方靠近再打）。");
            _maxTargets = cfg.Bind("奇异方块/StrangeCube", "同时攻击目标数", 24, "同时还击的目标数上限（1~24）：被打时按攻击者入表，表满挤掉追击剩余时间最少的槽。");
            ApplyPatch();
        }

        private static void ApplyPatch()
        {
            if (_patched) return;
            try
            {
                var h = new Harmony("DSPMiaoPet.cubeCombat");
                h.PatchAll(typeof(CubeCombatHatredPatch));
                _patched = true;
            }
            catch (Exception ex)
            {
                LastError = "apply-" + ex.GetType().Name + ":" + ex.Message;
                UnityEngine.Debug.LogError("[Pets] CubeCombatPatch 失败: " + ex);
            }
        }

        private static int Cap()
        {
            int raw = _maxTargets != null ? _maxTargets.Value : MaxSlots;
            return Mathf.Clamp(raw, 1, MaxSlots);
        }

        // ---- 武器参数：引用精准无人机（proto 5102）的攻击弹药与火力 ----
        private static PrefabDesc DronePdesc
        {
            get
            {
                if (_dronePdesc == null)
                {
                    try
                    {
                        var proto = LDB.items != null ? LDB.items.Select(DroneProtoId) : null;
                        _dronePdesc = proto != null ? proto.prefabDesc : null;
                        Wpn = _dronePdesc != null ? "drone-5102" : "fallback";
                    }
                    catch (Exception) { Wpn = "fallback"; }
                }
                return _dronePdesc;
            }
        }

        /// <summary>每发伤害：精准无人机 craftUnitAttackDamage0 × 机甲战斗科技加成（与真实无人机同款公式）；原型缺失时退回 cfg。</summary>
        private static int Damage(Player player)
        {
            var pdesc = DronePdesc;
            if (pdesc != null)
            {
                float ratio = 1f, energy = 1f;
                try
                {
                    if (player != null && player.mecha != null && player.mecha.history != null)
                    {
                        var cud = default(CombatUpgradeData);
                        player.mecha.history.GetCombatUpgradeData(ref cud);
                        ratio = cud.combatDroneDamageRatio;
                        energy = cud.energyDamageScale;
                    }
                }
                catch (Exception) { }
                return (int)((float)pdesc.craftUnitAttackDamage0 * ratio * energy + 0.5f);
            }
            return _damage != null ? _damage.Value : 150;
        }

        /// <summary>射击间隔（秒）：精准无人机同款 —— fire0 每 tick 减 craftUnitROF0（×机甲战斗射速科技），
        /// 归零后发射并加 craftUnitRoundInterval0，故实际间隔 = roundInterval / (ROF×60×ratio)；原型缺失退回 cfg。</summary>
        private static float Interval()
        {
            var pdesc = DronePdesc;
            if (pdesc != null && pdesc.craftUnitRoundInterval0 > 0)
            {
                float rof = pdesc.craftUnitROF0 > 0 ? pdesc.craftUnitROF0 : 1f;
                try
                {
                    var player = GameMain.mainPlayer;
                    if (player != null && player.mecha != null && player.mecha.history != null)
                    {
                        var cud = default(CombatUpgradeData);
                        player.mecha.history.GetCombatUpgradeData(ref cud);
                        rof *= Mathf.Max(0.05f, cud.combatDroneROFRatio);
                    }
                }
                catch (Exception) { }
                float ivl = pdesc.craftUnitRoundInterval0 / (rof * 60f);
                return Mathf.Clamp(ivl, 0.05f, 10f);
            }
            return _interval != null ? _interval.Value : 0.4f;
        }

        // ---- 仇恨钩子：机甲被黑雾击中（SkillSystem.AddMechaHatred）→ 攻击者入目标表 ----
        // v1.3.9 线程安全：vanilla 黑雾攻击结算可能跑在 worker 线程上调用本补丁。
        // RecordAttack 只做无锁入队（ConcurrentQueue），主线程 Tick 开头 drain 后才写 _tgts 表。
        private static readonly System.Collections.Concurrent.ConcurrentQueue<(int astro, int id)> _hatredQ
            = new System.Collections.Concurrent.ConcurrentQueue<(int astro, int id)>();

        internal static void RecordAttack(int casterAstroId, int casterId)
        {
            try
            {
                System.Threading.Interlocked.Increment(ref HatredCalls);
                if (_combatOn == null || !_combatOn.Value) return;
                if (casterId <= 0) return;
                if (PetCatalog.ActiveId != StrangeCube.Id) return; // 只有奇异方块在岗才还击
                _hatredQ.Enqueue((casterAstroId, casterId));
            }
            catch (Exception) { }
        }

        /// <summary>主线程消费仇恨队列（Tick 开头 / InvokeHatred 后同步调用）。返回本批入表数。</summary>
        private static int DrainHatred()
        {
            // 联机安全门：客户端不落表，队列就地丢弃（防无界增长），返回 0
            if (!MultiplayerGate.FeaturesEnabled)
            {
                while (_hatredQ.TryDequeue(out _)) { }
                return 0;
            }
            int n = 0;
            while (_hatredQ.TryDequeue(out var t))
            {
                HatredAdds++;
                AddTarget(t.astro, t.id);
                n++;
            }
            return n;
        }


        /// <summary>攻击者入表：已有槽刷新窗口；空槽新增；表满且新窗口比某槽剩余时间长则挤掉剩余最短的槽。</summary>
        private static void AddTarget(int astroId, int id)
        {
            double expire = GameMain.gameTime + (_duration != null ? _duration.Value : 20f);
            int empty = -1, oldest = -1;
            double oldestExpire = double.MaxValue;
            int cap = Cap();
            int live = 0;
            for (int i = 0; i < _tgts.Length; i++)
            {
                if (_tgts[i].id == 0) { if (empty < 0) empty = i; continue; }
                if (_tgts[i].id == id && _tgts[i].astroId == astroId)
                {
                    _tgts[i].expireAt = expire;   // 同一攻击者：刷新窗口即可
                    return;
                }
                live++;
                if (_tgts[i].expireAt < oldestExpire) { oldestExpire = _tgts[i].expireAt; oldest = i; }
            }
            if (empty >= 0) { WriteSlot(empty, astroId, id, expire); return; }
            if (live >= cap && oldest >= 0 && oldestExpire < expire)
                WriteSlot(oldest, astroId, id, expire); // 表满：挤掉追击剩余时间最少的
        }

        private static void WriteSlot(int i, int astroId, int id, double expire)
        {
            _tgts[i].astroId = astroId;
            _tgts[i].id = id;
            _tgts[i].expireAt = expire;
            _tgts[i].nextShotAt = 0f; // 新仇立即开火
        }

        /// <summary>主循环（MiaoPetPlugin.Update 每帧调用）：逐槽追击窗口内按间隔发射激光（多目标并行）。</summary>
        internal static void Tick()
        {
            try
            {
                if (_combatOn == null || !_combatOn.Value) { Firing = false; TargetCount = 0; return; }
                // 联机安全门（v1.3.10）：非主机客户端不开火（one-shot 伤害写 SpaceSector 权威数据），
                // 仇恨队列就地丢弃（防无界增长），目标表清空。
                if (!MultiplayerGate.FeaturesEnabled)
                {
                    Firing = false; TargetCount = 0;
                    while (_hatredQ.TryDequeue(out _)) { }
                    for (int i = 0; i < _tgts.Length; i++) _tgts[i].id = 0;
                    return;
                }
                DrainHatred(); // 仇恨队列：worker 线程入队，这里（主线程）落表
                var data = GameMain.data;
                var player = GameMain.mainPlayer;
                if (data == null || player == null || player.mecha == null) { Firing = false; TargetCount = 0; return; }

                GameObject cubeGo = PetCatalog.ActiveObject;
                bool cubeVisible = cubeGo != null && cubeGo.activeInHierarchy;

                PlanetData lp = GameMain.localPlanet;
                PlanetFactory lf = null;
                try { lf = data.localLoadedPlanetFactory; } catch (Exception) { }
                SpaceSector sector = data.spaceSector;
                var spacePool = sector != null ? sector.enemyPool : null;
                Transform lpTr = lp != null && lp.gameObject != null ? lp.gameObject.transform : null;

                // ---- 发射点（方块身体；方块不可得退回机甲炮位）----
                Mecha mecha = player.mecha;
                var pet = cubeGo != null ? cubeGo.GetComponent<StrangeCubePet>() : null;
                bool fromCube = pet != null && pet.VisualExists && lpTr != null;
                Vector3 muzzleL = fromCube ? lpTr.InverseTransformPoint(cubeGo.transform.position) : mecha.skillCastRightL;
                float range = _range != null ? _range.Value : 100f;

                bool any = false, fired = false, waitHidden = false, waitRange = false, cooldown = false;
                TargetId = 0; TargetAstroId = 0; TargetCount = 0;
                string deadDbg = null;

                for (int i = 0; i < _tgts.Length; i++)
                {
                    int id = _tgts[i].id;
                    if (id == 0) continue;
                    if (GameMain.gameTime > _tgts[i].expireAt) { _tgts[i].id = 0; continue; } // 到期收火

                    int astro = _tgts[i].astroId;
                    EnemyData enemy = default(EnemyData);
                    bool valid = false;
                    bool ground = lp != null && lf != null && astro == lp.id;
                    if (ground)
                    {
                        var pool = lf.enemyPool;
                        valid = pool != null && id > 0 && id < pool.Length && pool[id].id == id;
                        if (valid) enemy = pool[id];
                    }
                    else
                    {
                        valid = spacePool != null && id > 0 && id < spacePool.Length && spacePool[id].id == id
                                && spacePool[id].astroId == astro;
                        if (valid) enemy = spacePool[id];
                    }
                    if (!valid) { _tgts[i].id = 0; deadDbg = "dead"; continue; } // 目标死了让位

                    any = true;
                    TargetCount++;
                    if (TargetId == 0) { TargetId = id; TargetAstroId = astro; }

                    if (!cubeVisible) { waitHidden = true; continue; }

                    if (ground && lpTr != null)
                    {
                        Vector3 enemyWorld = lpTr.TransformPoint(enemy.pos);
                        if (cubeGo != null && Vector3.Distance(cubeGo.transform.position, enemyWorld) > range)
                        { waitRange = true; continue; }
                    }

                    if (Time.time < _tgts[i].nextShotAt) { cooldown = true; continue; }
                    _tgts[i].nextShotAt = Time.time + Interval();

                    if (ground) FireLocal(lf, player, enemy, muzzleL);
                    else FireSpace(data, player, enemy, pet, cubeGo);
                    ShotsFired++;
                    fired = true;
                }

                Firing = any;
                if (fired) Dbg = TargetCount > 1 ? "fire-multi" : "fire-ground";
                else if (any && waitHidden) Dbg = "wait-hidden";
                else if (any && waitRange) Dbg = "wait-range";
                else if (any && cooldown) Dbg = "cooldown";
                else if (deadDbg != null && !any) Dbg = deadDbg;
                else if (!any && TargetCount == 0 && deadDbg != null) Dbg = deadDbg;
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ":" + ex.Message;
                Firing = false;
                try { if (Log != null) Log.LogError("[Pets] 方块战斗异常停用: " + ex); } catch (Exception) { }
                Clear("error");
            }
        }

        private static void Clear(string why)
        {
            for (int i = 0; i < _tgts.Length; i++) _tgts[i].id = 0;
            TargetId = 0;
            TargetAstroId = 0;
            TargetCount = 0;
            Firing = false;
            Dbg = why;
        }

        /// <summary>地面等离子弹：与精准无人机（proto 5102）同款 —— factory.skillSystem.fighterPlasmas 池
        /// （RunBehavior_Engage_AttackPlasma_Ground 同参数复制：LocalGeneralProjectile hitIndex=15、
        /// speed=2.7、提前量 lead=dist/(2.7×60)、life=18、damageIncoming 预计算 + CombatStat 统计），
        /// 发射点=方块身体本地坐标（弹体 pos/dir 不随 caster 改写，起点恒为方块）。
        /// 嘲讽转移：caster=Player/1 —— 命中时 DamageGroundObjectByLocalCaster 走 vanilla
        /// AddGroundEnemyHatred(玩家)，被打的黑雾会更集中地攻击机甲（平衡代价）。</summary>
        private static void FireLocal(PlanetFactory factory, Player player, EnemyData enemy, Vector3 beginLocal)
        {
            var skillSystem = factory.skillSystem;

            SkillTargetLocal tgt = default(SkillTargetLocal);
            tgt.type = ETargetType.Enemy;
            tgt.id = enemy.id;

            // 提前量（vanilla @124226：lead = dist / (speed×60)，enemy.vel×lead）
            Vector3 toTarget = (Vector3)enemy.pos - beginLocal;
            float lead = toTarget.magnitude / (2.7f * 60f);
            Vector3 dir = toTarget + enemy.vel * lead;
            if (dir.sqrMagnitude < 1e-6f) dir = toTarget; // 零向量兜底

            ref LocalGeneralProjectile r = ref skillSystem.fighterPlasmas.Add();
            FireGroundShots++;
            r.astroId = factory.planet.astroId;
            r.hitIndex = 15;
            r.pos = beginLocal;
            r.target = tgt;
            r.dir = dir.normalized;
            r.speed = 2.7f;
            r.damage = Damage(player);
            r.mask = ETargetTypeMask.Enemy;
            r.caster.type = ETargetType.Player; // 嘲讽转移：伤害归属机甲 → 黑雾仇恨记到玩家头上
            r.caster.id = 1;
            r.life = 18;
            r.lifemax = 18;

            SkillTarget t2 = default(SkillTarget);
            t2.id = tgt.id;
            t2.astroId = r.astroId;
            t2.type = tgt.type;
            r.damageIncoming = skillSystem.CalculateDamageIncoming(ref t2, r.damage);
            r.targetCombatStatId = skillSystem.AddCombatStatHPIncoming(ref t2, -r.damageIncoming);
        }

        /// <summary>太空弹：与太空战斗机（5112）同款 —— skillSystem.warshipTypeFPlasmas 通用弹
        /// （RunBehavior_Engage_SAttackLaser_Large 同参数复制：hitIndex=26、5 倍距离速度+提前量、
        /// damageIncoming 预计算 + CombatStat 统计、life=120），发射点=方块 U 位置。
        /// v1.3.8b 嘲讽转移：caster=Player/1 —— 命中时 AddSpaceEnemyHatred(玩家)，蜂巢仇恨记到机甲头上
        /// （太空弹 uPos 不随 caster 改写，起点仍为方块）。</summary>
        private static void FireSpace(GameData data, Player player, EnemyData enemy, StrangeCubePet pet, GameObject cubeGo)
        {
            SpaceSector sector = data.spaceSector;
            var skillSystem = sector.skillSystem;
            VectorLF3 beginU;
            if (pet != null && cubeGo != null)
                beginU = player.uPosition + Maths.QRotateLF(player.uRotation, (VectorLF3)(cubeGo.transform.position - player.position));
            else
                beginU = player.mecha.skillCastRightU;

            SkillTarget target = default(SkillTarget);
            target.type = ETargetType.Enemy;
            target.id = enemy.id;
            target.astroId = enemy.originAstroId;
            skillSystem.GetObjectUPositionAndVelocity(ref target, out VectorLF3 endU, out Vector3 uvel);

            VectorLF3 toTarget = endU - beginU;
            double dist = toTarget.magnitude;
            double speed = dist * 5.0;
            if (speed < 200.0) speed = 200.0;
            else if (speed > 20000.0) speed = 20000.0;
            double lead = dist / speed;
            Vector3 uVel = (Vector3)(toTarget / speed) + uvel * (float)lead;

            int astroId = data.localStar != null ? data.localStar.astroId : 0;
            ref GeneralProjectile r = ref skillSystem.warshipTypeFPlasmas.Add();
            r.astroId = astroId;
            r.hitIndex = 26;
            r.target = target;
            r.caster.type = ETargetType.Player; // 嘲讽转移：伤害归属机甲 → 蜂巢仇恨/威胁记到玩家头上
            r.caster.id = 1;
            r.caster.astroId = astroId;
            r.uPos = beginU;
            r.uVel = uVel;
            r.uVelObj = uVel - uvel;
            r.damage = Damage(player);
            r.mask = ETargetTypeMask.Enemy;
            r.life = 120;
            r.lifemax = 120;
            r.damageIncoming = skillSystem.CalculateDamageIncoming(ref r.target, r.damage);
            r.targetCombatStatId = skillSystem.AddCombatStatHPIncoming(ref r.target, -r.damageIncoming);
            FireSpaceShots++;
        }

    }

    [HarmonyPatch(typeof(SkillSystem), "AddMechaHatred")]
    internal static class CubeCombatHatredPatch
    {
        [HarmonyPostfix]
        private static void Postfix(int casterAstroId, int casterId)
        {
            StrangeCubeCombat.RecordAttack(casterAstroId, casterId);
        }
    }
}
