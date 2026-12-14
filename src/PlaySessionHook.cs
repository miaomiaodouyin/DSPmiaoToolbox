// 代打游玩会话钩子（FangZhenqi 命令通道 invoke 调用；不参与正常游玩逻辑）。
// 所有方法 public static，返回 JSON 字符串；签名 ()/(int)/(string)。
// PlayStart：大矿机全球摆放（全部矿脉类型 + 油井蓝图）+ 自动研究队列 + 建造秒完成（按背包判定）。
// PlayStatus：会话进度快照。PlaySave：原生存档到当前存档名。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace DSPBlueprintOffset
{
    public static class PlaySessionHook
    {
        private static string NoSave() { return "{\"status\":\"no-save\"}"; }

        private static void Esc(StringBuilder sb, string s)
        {
            if (s == null) { sb.Append("null"); return; }
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
        private static string Q(string s) { var sb = new StringBuilder(); Esc(sb, s); return sb.ToString(); }

        private static PlanetFactory F()
        {
            if (!GameMain.isRunning || GameMain.data == null) return null;
            PlanetData p = GameMain.localPlanet;
            return p != null ? p.factory : null;
        }

        private static object GmJob()
        {
            FieldInfo fi = typeof(GiantMinerPlacerFeature).GetField("_job", BindingFlags.NonPublic | BindingFlags.Static);
            return fi != null ? fi.GetValue(null) : null;
        }

        /// <summary>开局：大矿机（全类型）+ 油井蓝图 + 自动研究 + 建造秒完成。</summary>
        public static string PlayStart()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            var sb = new StringBuilder();
            sb.Append("{\"status\":\"ok\"");
            // 大矿机筛选窗口确认路径同款入口：StartJob(null) = 全部矿脉类型（内部同时启动油井蓝图 job）
            bool gmStarted = false; string gmErr = null;
            try
            {
                MethodInfo mi = typeof(GiantMinerPlacerFeature).GetMethod("StartJob", BindingFlags.NonPublic | BindingFlags.Static);
                if (mi != null) { mi.Invoke(null, new object[] { null }); gmStarted = GmJob() != null || OilBlueprintPlacerFeature.IsRunning; }
                else gmErr = "StartJob not found";
            }
            catch (Exception e) { gmErr = e.InnerException != null ? e.InnerException.Message : e.Message; }
            sb.Append(",\"gmStarted\":").Append(gmStarted ? "true" : "false");
            if (gmErr != null) sb.Append(",\"gmError\":").Append(Q(gmErr));
            sb.Append(",\"oilRunning\":").Append(OilBlueprintPlacerFeature.IsRunning ? "true" : "false");
            // 自动研究队列
            bool rq = false;
            try { AutoResearchQueueFeature.SetEnable(true); rq = AutoResearchQueueFeature.GetEnable(); } catch { }
            sb.Append(",\"research\":").Append(rq ? "true" : "false");
            // 建造秒完成（按背包判定：背包有料立即完工，没料保持白影）
            bool ib = false;
            try { InstantBuildFeature.SetEnable(true); ib = InstantBuildFeature.Enabled; } catch { }
            sb.Append(",\"instantBuild\":").Append(ib ? "true" : "false");
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>会话进度快照：星球 / 任务状态 / 虚影与实体普查 / 研究队列。</summary>
        public static string PlayStatus()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            PlanetData lp = GameMain.localPlanet;
            PlanetFactory f = F();
            var sb = new StringBuilder();
            sb.Append("{\"status\":\"ok\"");
            sb.Append(",\"planet\":").Append(lp != null ? Q(lp.displayName) : "null");
            sb.Append(",\"gmRunning\":").Append(GmJob() != null ? "true" : "false");
            sb.Append(",\"oilRunning\":").Append(OilBlueprintPlacerFeature.IsRunning ? "true" : "false");
            sb.Append(",\"oilPlaced\":").Append(OilBlueprintPlacerFeature.LastPlaced);
            sb.Append(",\"oilSubstations\":").Append(OilBlueprintPlacerFeature.LastSubstations);
            sb.Append(",\"oilRelay\":").Append(OilBlueprintPlacerFeature.LastRelay);
            sb.Append(",\"oilSkippedUnderwater\":").Append(OilBlueprintPlacerFeature.LastSkippedUnderwater);
            // 普查：大矿机 / 萃取器 / 卫星配电站 的虚影与实体
            int gmId = 0;
            try { ItemProto it = GiantMinerResolver.Find(); if (it != null) gmId = it.ID; } catch { }
            int preTotal = 0, entTotal = 0, gmPre = 0, gmEnt = 0, extPre = 0, extEnt = 0, subPre = 0, subEnt = 0;
            if (f != null)
            {
                for (int i = 1; i < f.prebuildCursor && i < f.prebuildPool.Length; i++)
                {
                    var pd = f.prebuildPool[i];
                    if (pd.id != i || pd.isDestroyed) continue;
                    preTotal++;
                    if (gmId > 0 && pd.protoId == gmId) gmPre++;
                    if (pd.protoId == 2307) extPre++;
                    if (pd.protoId == 2212) subPre++;
                }
                for (int i = 1; i < f.entityCursor && i < f.entityPool.Length; i++)
                {
                    var e = f.entityPool[i];
                    if (e.id != i) continue;
                    entTotal++;
                    if (gmId > 0 && e.protoId == gmId) gmEnt++;
                    if (e.protoId == 2307) extEnt++;
                    if (e.protoId == 2212) subEnt++;
                }
            }
            sb.Append(",\"gmItem\":").Append(gmId);
            sb.Append(",\"preTotal\":").Append(preTotal).Append(",\"entTotal\":").Append(entTotal);
            sb.Append(",\"gmPre\":").Append(gmPre).Append(",\"gmEnt\":").Append(gmEnt);
            sb.Append(",\"extPre\":").Append(extPre).Append(",\"extEnt\":").Append(extEnt);
            sb.Append(",\"subPre\":").Append(subPre).Append(",\"subEnt\":").Append(subEnt);
            // 研究
            GameHistoryData h = GameMain.data.history;
            if (h != null)
            {
                sb.Append(",\"rqEnable\":").Append(AutoResearchQueueFeature.GetEnable() ? "true" : "false");
                sb.Append(",\"currentTech\":").Append(h.currentTech);
                sb.Append(",\"queueLen\":").Append(h.techQueueLength);
            }
            sb.Append(",\"instantBuild\":").Append(InstantBuildFeature.Enabled ? "true" : "false");
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>原生存档到当前存档名（继续游玩的 _lastexit_ 或用户选中的存档）。</summary>
        public static string PlaySave()
        {
            if (!GameMain.isRunning || GameMain.data == null) return NoSave();
            string name = DSPGame.LoadFile;
            bool ok = false; string err = null;
            try { ok = GameSave.SaveCurrentGame(name); }
            catch (Exception e) { err = e.Message; }
            return "{\"status\":\"" + (ok ? "ok" : "fail") + "\",\"saveName\":" + Q(name) +
                   (err != null ? ",\"error\":" + Q(err) : "") + "}";
        }
    }
}