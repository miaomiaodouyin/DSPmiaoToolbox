using System;
using System.IO;
using BepInEx;

namespace DSPMiaoToolbox
{
    /// <summary>
    /// 合并模组的配置迁移 / 防丢助手。
    ///
    /// 背景一（旧模组迁移）：本 DLL 合并了四个原模组（TropicBeltSpacing /
    /// DSPBlueprintOffset / HoverCoord / DSPBPColliderSnap）。其中 DSPBlueprintOffset 和
    /// DSPBPColliderSnap 把配置文件放在“插件自己的目录”里（BepInEx/plugins/&lt;模组目录&gt;/xxx.cfg）。
    /// 合并后 DLL 所在目录变了，旧目录里的玩家自定义设置不会被自动读到。
    ///
    /// 背景二（r2modman 更新会清空插件目录）：r2modman 安装/更新模组时是
    /// 删掉整个 BepInEx/plugins/&lt;模组目录&gt; 再解压新包，插件目录里的 cfg 会一起消失，
    /// 于是玩家自己的设置全被打回默认值。BepInEx/config/ 不在该删除范围内。
    ///
    /// 因此这里做两件事：
    ///   1) 镜像备份：配置一旦变化就复制一份到 BepInEx/config/&lt;cfg文件名&gt;.bak；
    ///   2) 自动恢复：插件目录里的 cfg 缺失（被 r2modman 删了）时，用最新的一份恢复回来。
    /// 所有操作都是尽力而为，任何异常静默忽略 —— 绝不影响插件加载。
    /// </summary>
    internal static class CfgMigrator
    {
        private const string BackupSuffix = ".bak";
        private const int BackupMinIntervalMs = 1500;

        private static readonly System.Collections.Generic.Dictionary<string, long> _stamps =
            new System.Collections.Generic.Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Generic.Dictionary<string, int> _checks =
            new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>镜像备份文件路径：BepInEx/config/&lt;cfgFileName&gt;.bak（不会被 BepInEx 当作配置加载）。</summary>
        public static string BackupPathFor(string cfgFileName)
        {
            try
            {
                if (string.IsNullOrEmpty(cfgFileName)) { return null; }
                return Path.Combine(Paths.ConfigPath, cfgFileName + BackupSuffix);
            }
            catch { return null; }
        }

        /// <summary>
        /// 目标 cfg 不存在时，用最新的副本恢复：
        ///   A) BepInEx/config/&lt;cfgFileName&gt;.bak（本模组自己的镜像备份，最可信）
        ///   B) BepInEx/plugins 其它子目录里的同名 cfg（旧模组目录 / 合并前目录）
        /// 只复制一次，绝不覆盖已存在的文件。
        /// </summary>
        public static void RestorePluginCfg(string targetPath, string cfgFileName)
        {
            try
            {
                if (string.IsNullOrEmpty(targetPath) || string.IsNullOrEmpty(cfgFileName)) { return; }
                if (File.Exists(targetPath)) { return; }   // 已有配置：绝不覆盖

                string dir = Path.GetDirectoryName(targetPath);
                if (string.IsNullOrEmpty(dir)) { return; }
                try { Directory.CreateDirectory(dir); } catch { }

                string best = null;
                DateTime bestTime = DateTime.MinValue;

                // A) 镜像备份
                string bak = BackupPathFor(cfgFileName);
                if (!string.IsNullOrEmpty(bak) && File.Exists(bak))
                {
                    try { best = bak; bestTime = File.GetLastWriteTimeUtc(bak); } catch { }
                }

                // B) 旧模组目录里的同名 cfg
                string pluginsRoot = Path.GetDirectoryName(
                    dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrEmpty(pluginsRoot) && Directory.Exists(pluginsRoot))
                {
                    foreach (string sub in Directory.GetDirectories(pluginsRoot))
                    {
                        if (string.Equals(sub, dir, StringComparison.OrdinalIgnoreCase)) { continue; }
                        string leaf = Path.GetFileName(sub) ?? string.Empty;
                        // 跳过可疑目录：备份/缓存/禁用目录里的同名 cfg 可能是陈旧副本
                        if (leaf.Length == 0 || leaf.StartsWith(".") || leaf.StartsWith("_")) { continue; }
                        string cand = Path.Combine(sub, cfgFileName);
                        if (!File.Exists(cand)) { continue; }
                        DateTime t;
                        try { t = File.GetLastWriteTimeUtc(cand); } catch { continue; }
                        if (t > bestTime) { bestTime = t; best = cand; }
                    }
                }

                if (best != null)
                {
                    File.Copy(best, targetPath, false);
                    LogInfo("[DSPMiaoToolbox] 已从 " + best + " 恢复配置到 " + targetPath +
                            "（r2modman 更新模组会清空插件目录，镜像备份在 BepInEx/config）。");
                }
            }
            catch (Exception ex)
            {
                LogInfo("[DSPMiaoToolbox] 配置迁移失败（忽略）：" + ex.Message);
            }
        }

        /// <summary>把插件目录里的 cfg 立刻镜像到 BepInEx/config。source 不存在时什么都不做。</summary>
        public static bool BackupPluginCfg(string sourcePath, string cfgFileName)
        {
            try
            {
                if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath)) { return false; }
                string bak = BackupPathFor(cfgFileName);
                if (string.IsNullOrEmpty(bak)) { return false; }

                string bakDir = Path.GetDirectoryName(bak);
                if (!string.IsNullOrEmpty(bakDir)) { try { Directory.CreateDirectory(bakDir); } catch { } }

                // 已是最新就不重复写盘。用修改时间判定（不能用长度：改一个值常常长度不变）
                if (File.Exists(bak))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(bak) >= File.GetLastWriteTimeUtc(sourcePath))
                        {
                            _stamps[sourcePath] = Stamp(sourcePath);
                            return true;
                        }
                    }
                    catch { }
                }
                File.Copy(sourcePath, bak, true);
                _stamps[sourcePath] = Stamp(sourcePath);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 节流的自动镜像：由插件 Update 每帧调用即可（内部限频 ~1.5 秒一次）。
        /// cfg 一旦被写入（改设置、改界面缩放等），1.5 秒内落到 BepInEx/config 备份。
        /// </summary>
        public static void TickBackup(string sourcePath, string cfgFileName)
        {
            try
            {
                if (string.IsNullOrEmpty(sourcePath)) { return; }
                int now = Environment.TickCount;
                int last;
                if (_checks.TryGetValue(sourcePath, out last))
                {
                    int dt = unchecked(now - last);
                    if (dt >= 0 && dt < BackupMinIntervalMs) { return; }
                }
                _checks[sourcePath] = now;

                if (!File.Exists(sourcePath)) { return; }
                long st = Stamp(sourcePath);
                long prev;
                if (_stamps.TryGetValue(sourcePath, out prev) && prev == st) { return; }
                BackupPluginCfg(sourcePath, cfgFileName);
            }
            catch { }
        }

        private static long Stamp(string path)
        {
            try
            {
                FileInfo fi = new FileInfo(path);
                return fi.Length ^ fi.LastWriteTimeUtc.ToBinary();
            }
            catch { return 0; }
        }

        private static void LogInfo(string msg)
        {
            try { TropicBeltSpacing.Plugin.LogInfo(msg); } catch { }
        }
    }
}