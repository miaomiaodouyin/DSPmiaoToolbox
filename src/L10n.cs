using System;
using System.Collections.Generic;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 游戏语言检测与 UI 中英文切换：
    ///   游戏语言为简体/繁体中文（LCID 2052/1028/3092/4100，兼容中文补丁新增语言）时显示中文，
    ///   其它语言默认显示英文。T(中文, English) 在 UI 字符串处调用即可。
    /// </summary>
    internal static class L10n
    {
        public static bool IsChinese
        {
            get
            {
                try
                {
                    int lcid = Localization.CurrentLanguageLCID;
                    return lcid == 2052 || lcid == 1028 || lcid == 3092 || lcid == 4100 || Localization.isZHCN;
                }
                catch
                {
                    return true;   // 本地化系统未就绪时保守显示中文
                }
            }
        }

        /// <summary>按当前游戏语言返回中文或英文文案。</summary>
        public static string T(string zh, string en)
        {
            return IsChinese ? zh : en;
        }
    }
}
