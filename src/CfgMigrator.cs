using System;
using System.IO;

namespace DSPMiaoToolbox
{
    /// <summary>
    /// 合并模组的配置迁移助手。
    ///
    /// 背景：本 DLL 合并了四个原模组（TropicBeltSpacing / DSPBlueprintOffset /
    /// HoverCoord / DSPBPColliderSnap）。其中 DSPBlueprintOffset 和 DSPBPColliderSnap
    /// 把配置文件放在“插件自己的目录”里（BepInEx/plugins/&lt;模组目录&gt;/xxx.cfg）。
    /// 合并后 DLL 所在目录变成了 BepInEx/plugins/DSPMiaoToolbox/，旧目录里的玩家
    /// 自定义设置（快捷键、界面缩放、磁吸半径等）不会被自动读到。
    ///
    /// 这里做的迁移：当目标 cfg 不存在时，在 BepInEx/plugins 的其它子目录里找同名
    /// cfg，把修改时间最新的那份复制过来（只复制一次，绝不覆盖已有文件）。
    /// 任何异常都静默忽略 —— 迁移失败只影响“保留旧设置”，绝不影响插件加载。
    /// </summary>
    internal static class CfgMigrator
    {
        public static void RestorePluginCfg(string targetPath, string cfgFileName)
        {
            try
            {
                if (string.IsNullOrEmpty(targetPath) || string.IsNullOrEmpty(cfgFileName)) { return; }
                if (File.Exists(targetPath)) { return; }   // 已有配置：绝不覆盖

                string dir = Path.GetDirectoryName(targetPath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { return; }

                string pluginsRoot = Path.GetDirectoryName(
                    dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrEmpty(pluginsRoot) || !Directory.Exists(pluginsRoot)) { return; }

                string best = null;
                DateTime bestTime = DateTime.MinValue;

                foreach (string sub in Directory.GetDirectories(pluginsRoot))
                {
                    if (string.Equals(sub, dir, StringComparison.OrdinalIgnoreCase)) { continue; }
                    // 跳过可疑目录：备份/缓存/禁用目录里的同名 cfg 可能是陈旧副本
                    string leaf = Path.GetFileName(sub) ?? string.Empty;
                    if (leaf.Length == 0 || leaf.StartsWith(".") || leaf.StartsWith("_")) { continue; }
                    string cand = Path.Combine(sub, cfgFileName);
                    if (!File.Exists(cand)) { continue; }
                    DateTime t;
                    try { t = File.GetLastWriteTimeUtc(cand); } catch { continue; }
                    if (t > bestTime) { bestTime = t; best = cand; }
                }

                if (best != null)
                {
                    File.Copy(best, targetPath, false);
                    TropicBeltSpacing.Plugin.LogInfo("[DSPMiaoToolbox] 已从 " + best +
                                                     " 迁移配置到 " + targetPath);
                }
            }
            catch (Exception ex)
            {
                // 迁移是尽力而为：失败就用默认配置，不影响游戏（留一条日志便于排查）
                try { TropicBeltSpacing.Plugin.LogInfo("[DSPMiaoToolbox] 配置迁移失败（忽略）：" + ex.Message); } catch { }
            }
        }
    }
}
