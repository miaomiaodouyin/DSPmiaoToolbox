using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 自动研究队列无人值守仿真验证钩子（FangZhenqi 命令通道 reflect-invoke 调用；不参与任何正常游玩逻辑）。
    /// 与 AutoFogPenTestHook 同约定：public static、()/(int)/(string) 签名、返回 JSON 字符串。
    /// 场景布置会先清空研究队列；RqSetLevel 把 hashNeeded 放大 1000 倍冻结自然研究进度，
    /// 保证命令间隙游戏自身的哈希上传不会污染测试场景（RqFinishLevel 走官方 AddTechHash 精确完成一级）。
    /// </summary>
    public static class AutoResearchQueueTestHook
    {
        private static GameHistoryData H
        {
            get { return GameMain.data != null ? GameMain.data.history : null; }
        }

        private static string NoSave() { return "{\"status\":\"no-save\"}"; }

        private static void Esc(StringBuilder sb, string s)
        {
            if (s == null) return;
            foreach (char c in s)
            {
                if (c == '\\' || c == '"') { sb.Append('\\'); sb.Append(c); }
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else sb.Append(c);
            }
        }

        private static string QueueJson(GameHistoryData h)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < h.techQueueLength; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(h.techQueue[i]);
            }
            sb.Append(']');
            return sb.ToString();
        }

        private static string TechJson(GameHistoryData h, int id)
        {
            TechProto p = LDB.techs != null ? LDB.techs.Select(id) : null;
            TechState s = h.TechState(id);
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"id\":").Append(id);
            sb.Append(",\"protoLevel\":").Append(p != null ? p.Level : -1);
            sb.Append(",\"protoMaxLevel\":").Append(p != null ? p.MaxLevel : -1);
            sb.Append(",\"curLevel\":").Append(s.curLevel);
            sb.Append(",\"maxLevel\":").Append(s.maxLevel);
            sb.Append(",\"unlocked\":").Append(s.unlocked ? "true" : "false");
            sb.Append(",\"queued\":").Append(h.TechQueuedCount(id));
            sb.Append(",\"canEnqueue\":").Append(h.CanEnqueueTech(id) ? "true" : "false");
            sb.Append(",\"hashUploaded\":").Append(s.hashUploaded);
            sb.Append(",\"hashNeeded\":").Append(s.hashNeeded);
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>总状态：开关/队列/1523 详情/模组实际 need 值与正确公式对照/卡在最后一级未满级的多级科技清单。</summary>
        public static string RqState()
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"status\":\"ok\"");
            sb.Append(",\"enable\":").Append(AutoResearchQueueFeature.GetEnable() ? "true" : "false");
            sb.Append(",\"asleep\":").Append(AutoResearchQueueFeature.Asleep ? "true" : "false");
            sb.Append(",\"currentTech\":").Append(h.currentTech);
            sb.Append(",\"queueLen\":").Append(h.techQueueLength);
            sb.Append(",\"maxQueue\":").Append(h.MaxTechQueueCount());
            sb.Append(",\"queue\":").Append(QueueJson(h));
            sb.Append(",\"stress\":").Append(TechJson(h, 1523));
            sb.Append(",\"stressHold\":").Append(CallStaticBool("StressHold", h) ? "true" : "false");
            int needMod = CallStaticInt("StressLevelsNeeded", h);
            TechProto stress = LDB.techs.Select(1523);
            TechState ss = h.TechState(1523);
            int needCorrect = stress == null || h.TechUnlocked(1523)
                ? 0
                : Math.Max(0, stress.MaxLevel - ss.curLevel + 1 - h.TechQueuedCount(1523));
            sb.Append(",\"needMod\":").Append(needMod);
            sb.Append(",\"needCorrect\":").Append(needCorrect);
            // 卡在「最后一级」的多级科技：curLevel==maxLevel 且 unlocked=false（官方语义=还差最后一级）
            sb.Append(",\"lastLevelIdle\":[");
            bool first = true;
            if (LDB.techs != null && LDB.techs.dataArray != null)
            {
                foreach (TechProto t in LDB.techs.dataArray)
                {
                    if (t == null || t.MaxLevel <= 1) continue;
                    if (!h.techStates.ContainsKey(t.ID)) continue;
                    TechState ts = h.techStates[t.ID];
                    if (ts.unlocked || ts.curLevel < ts.maxLevel) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"id\":").Append(t.ID)
                      .Append(",\"curLevel\":").Append(ts.curLevel)
                      .Append(",\"maxLevel\":").Append(ts.maxLevel)
                      .Append(",\"queued\":").Append(h.TechQueuedCount(t.ID)).Append('}');
                }
            }
            sb.Append(']');
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>
        /// 场景布置："techId:curLevel[:pres]"。先清空队列；设 curLevel（unlocked=false）、
        /// maxLevel 刷新为当前版本 proto.MaxLevel、hashNeeded 放大 1000 倍冻结自然进度；
        /// 带 pres 后缀时把直接前置（PreTechs+PreTechsImplicit）全部满级解锁，隔离前置因素。
        /// </summary>
        public static string RqSetLevel(string arg)
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            if (string.IsNullOrEmpty(arg)) return "{\"status\":\"fail\",\"reason\":\"arg required: techId:curLevel[:pres]\"}";
            string[] parts = arg.Split(':');
            int id, level;
            if (parts.Length < 2 || !int.TryParse(parts[0], out id) || !int.TryParse(parts[1], out level))
                return "{\"status\":\"fail\",\"reason\":\"bad arg\"}";
            bool pres = parts.Length > 2 && parts[2] == "pres";
            TechProto p = LDB.techs.Select(id);
            if (p == null) return "{\"status\":\"fail\",\"reason\":\"no proto " + id + "\"}";

            ClearQueueInternal(h);

            if (pres)
            {
                UnlockPres(h, p.PreTechs);
                UnlockPres(h, p.PreTechsImplicit);
            }

            TechState s = h.techStates.ContainsKey(id)
                ? h.techStates[id]
                : new TechState(false, p.Level, p.MaxLevel, 0L, p.GetHashNeeded(p.Level), 0);
            s.curLevel = level;
            s.maxLevel = p.MaxLevel;
            s.unlocked = false;
            s.hashUploaded = 0L;
            s.hashNeeded = p.GetHashNeeded(level) * 1000L; // 冻结自然研究进度
            h.techStates[id] = s;
            h.VerifyTechQueue();
            h.VerifyCurrentTech();
            return "{\"status\":\"ok\",\"set\":" + TechJson(h, id) + ",\"queue\":" + QueueJson(h) + "}";
        }

        private static void UnlockPres(GameHistoryData h, int[] pres)
        {
            if (pres == null) return;
            foreach (int pid in pres)
            {
                TechProto pp = LDB.techs.Select(pid);
                if (pp == null) continue;
                TechState ps = h.techStates.ContainsKey(pid)
                    ? h.techStates[pid]
                    : new TechState(false, pp.Level, pp.MaxLevel, 0L, pp.GetHashNeeded(pp.Level), 0);
                ps.unlocked = true;
                ps.maxLevel = pp.MaxLevel;
                if (pp.MaxLevel > 0) ps.curLevel = pp.MaxLevel;
                h.techStates[pid] = ps;
            }
        }

        private static void ClearQueueInternal(GameHistoryData h)
        {
            int guard = 0;
            while (h.techQueueLength > 0 && guard++ < 32) h.DequeueTech();
            h.VerifyTechQueue();
            h.VerifyCurrentTech();
        }

        /// <summary>清空研究队列（官方 DequeueTech 循环 + Verify）。</summary>
        public static string RqClearQueue()
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            ClearQueueInternal(h);
            return "{\"status\":\"ok\",\"queueLen\":" + h.techQueueLength + ",\"currentTech\":" + h.currentTech + "}";
        }

        /// <summary>触发引擎一轮 Tick。respectHold：1=尊重应力独占闸门（正常自动路径），0=忽略（一键重排路径）。</summary>
        public static string RqTick(int respectHold)
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            int before = h.techQueueLength;
            object engine = GetEngine();
            if (engine == null) return "{\"status\":\"fail\",\"reason\":\"engine field not found\"}";
            MethodInfo tick = engine.GetType().GetMethod("Tick", new Type[] { typeof(bool) });
            if (tick == null) return "{\"status\":\"fail\",\"reason\":\"Tick(bool) not found\"}";
            tick.Invoke(engine, new object[] { respectHold != 0 });
            return "{\"status\":\"ok\",\"added\":" + (h.techQueueLength - before) +
                   ",\"queueLen\":" + h.techQueueLength +
                   ",\"currentTech\":" + h.currentTech +
                   ",\"queue\":" + QueueJson(h) +
                   ",\"stressQueued\":" + h.TechQueuedCount(1523) +
                   ",\"needMod\":" + CallStaticInt("StressLevelsNeeded", h) + "}";
        }

        /// <summary>直接触发一次「升级补位」兜底（绕过常规路径与糖层屏障，隔离验证兜底过滤器）。</summary>
        public static string RqUpgradeFill()
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            object engine = GetEngine();
            if (engine == null) return "{\"status\":\"fail\",\"reason\":\"engine field not found\"}";
            MethodInfo fill = engine.GetType().GetMethod("TryEnqueueUpgradeFill", BindingFlags.NonPublic | BindingFlags.Instance);
            if (fill == null) return "{\"status\":\"fail\",\"reason\":\"TryEnqueueUpgradeFill not found\"}";
            int before = h.techQueueLength;
            bool ok = (bool)fill.Invoke(engine, new object[] { h });
            FieldInfo statusField = engine.GetType().GetField("_lastStatus", BindingFlags.NonPublic | BindingFlags.Instance);
            string status = statusField != null ? (string)statusField.GetValue(engine) : "";
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"status\":\"ok\",\"returned\":").Append(ok ? "true" : "false");
            sb.Append(",\"added\":").Append(h.techQueueLength - before);
            sb.Append(",\"queue\":").Append(QueueJson(h));
            sb.Append(",\"lastStatus\":\""); Esc(sb, status); sb.Append("\"}");
            return sb.ToString();
        }

        /// <summary>直接触发应力补排 TopUpStressLevels（绕过常规路径/糖层屏障，隔离验证 need 公式与补排循环）。</summary>
        public static string RqTopUp()
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            MethodInfo m = typeof(AutoResearchEngine).GetMethod("TopUpStressLevels", BindingFlags.NonPublic | BindingFlags.Static);
            if (m == null) return "{\"status\":\"fail\",\"reason\":\"TopUpStressLevels not found\"}";
            int before = h.techQueueLength;
            int needBefore = CallStaticInt("StressLevelsNeeded", h);
            m.Invoke(null, new object[] { h });
            return "{\"status\":\"ok\",\"added\":" + (h.techQueueLength - before) +
                   ",\"needBefore\":" + needBefore +
                   ",\"needAfter\":" + CallStaticInt("StressLevelsNeeded", h) +
                   ",\"stressQueued\":" + h.TechQueuedCount(1523) +
                   ",\"queue\":" + QueueJson(h) +
                   ",\"currentTech\":" + h.currentTech + "}";
        }

        /// <summary>任意科技详情（含官方 canEnqueue 判定，用于断言前置/等级状态）。</summary>
        public static string RqTech(int id)
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            return "{\"status\":\"ok\",\"tech\":" + TechJson(h, id) + "}";
        }

        /// <summary>排除竞争项：清空队列并把所有无限科技（MaxLevel==0）置满级解锁，
        /// 使升级补位不再被它们占位（隔离验证「最后一级」过滤器本身）。</summary>
        public static string RqUnlockInfinite()
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            ClearQueueInternal(h);
            int n = 0;
            if (LDB.techs != null && LDB.techs.dataArray != null)
            {
                foreach (TechProto t in LDB.techs.dataArray)
                {
                    if (t == null || t.MaxLevel != 0) continue;
                    TechState s = h.techStates.ContainsKey(t.ID)
                        ? h.techStates[t.ID]
                        : new TechState(false, t.Level, t.MaxLevel, 0L, t.GetHashNeeded(t.Level), 0);
                    if (s.unlocked) continue;
                    s.unlocked = true;
                    h.techStates[t.ID] = s;
                    n++;
                }
            }
            h.VerifyTechQueue();
            h.VerifyCurrentTech();
            return "{\"status\":\"ok\",\"newlyUnlocked\":" + n + ",\"queue\":" + QueueJson(h) + "}";
        }

        /// <summary>完全隔离：清空队列并把除 keepId 外的所有科技置满级解锁，
        /// 使升级补位/重排的唯一候选就是 keepId（确定性验证过滤器与 need 公式）。</summary>
        public static string RqIsolate(int keepId)
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            ClearQueueInternal(h);
            int n = 0;
            if (LDB.techs != null && LDB.techs.dataArray != null)
            {
                foreach (TechProto t in LDB.techs.dataArray)
                {
                    if (t == null || t.ID == keepId) continue;
                    TechState s = h.techStates.ContainsKey(t.ID)
                        ? h.techStates[t.ID]
                        : new TechState(false, t.Level, t.MaxLevel, 0L, t.GetHashNeeded(t.Level), 0);
                    if (s.unlocked) continue;
                    s.unlocked = true;
                    if (t.MaxLevel > 0) s.curLevel = t.MaxLevel;
                    h.techStates[t.ID] = s;
                    n++;
                }
            }
            h.VerifyTechQueue();
            h.VerifyCurrentTech();
            return "{\"status\":\"ok\",\"keep\":" + keepId + ",\"newlyUnlocked\":" + n + ",\"queue\":" + QueueJson(h) + "}";
        }

        /// <summary>官方路径精确完成当前在研的一级（AddTechHash 补满剩余哈希）；完成后若仍在研同一科技则重新冻结进度。</summary>
        public static string RqFinishLevel()
        {
            GameHistoryData h = H;
            if (h == null) return NoSave();
            int tech = h.currentTech;
            if (tech == 0) return "{\"status\":\"idle\",\"queue\":" + QueueJson(h) + "}";
            TechState s = h.TechState(tech);
            long remain = s.hashNeeded - s.hashUploaded;
            if (remain <= 0) return "{\"status\":\"fail\",\"reason\":\"no remaining hash\"}";
            h.AddTechHash(remain);
            // 重新冻结：防止命令间隙自然进度污染下一步断言
            if (h.currentTech == tech && h.techStates.ContainsKey(tech) && !h.techStates[tech].unlocked)
            {
                TechState ns = h.techStates[tech];
                ns.hashNeeded *= 1000L;
                h.techStates[tech] = ns;
            }
            return "{\"status\":\"ok\",\"finishedTech\":" + tech +
                   ",\"state\":" + TechJson(h, tech) +
                   ",\"currentTech\":" + h.currentTech +
                   ",\"queue\":" + QueueJson(h) + "}";
        }

        /// <summary>总开关（1=开 0=关；测试时先关，避免定时 Tick 与手动场景互相干扰）。</summary>
        public static string RqEnable(int v)
        {
            AutoResearchQueueFeature.SetEnable(v != 0);
            return "{\"status\":\"ok\",\"enable\":" + (AutoResearchQueueFeature.GetEnable() ? "true" : "false") + "}";
        }

        /// <summary>一键重排（ResortAll，忽略应力闸门）。</summary>
        public static string RqResort()
        {
            int n = AutoResearchQueueFeature.ResortAll();
            GameHistoryData h = H;
            return "{\"status\":\"ok\",\"added\":" + n +
                   (h != null ? ",\"queue\":" + QueueJson(h) + ",\"stressQueued\":" + h.TechQueuedCount(1523) : "") + "}";
        }

        // ---- 反射辅助（Engine 为私有静态字段；StressHold/StressLevelsNeeded 为私有静态方法）----

        private static object GetEngine()
        {
            FieldInfo f = typeof(AutoResearchQueueFeature).GetField("Engine", BindingFlags.NonPublic | BindingFlags.Static);
            return f != null ? f.GetValue(null) : null;
        }

        private static int CallStaticInt(string name, GameHistoryData h)
        {
            try
            {
                MethodInfo m = typeof(AutoResearchEngine).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
                if (m == null) return -999;
                return (int)m.Invoke(null, new object[] { h });
            }
            catch { return -998; }
        }

        private static bool CallStaticBool(string name, GameHistoryData h)
        {
            try
            {
                MethodInfo m = typeof(AutoResearchEngine).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
                if (m == null) return false;
                return (bool)m.Invoke(null, new object[] { h });
            }
            catch { return false; }
        }
    }
}