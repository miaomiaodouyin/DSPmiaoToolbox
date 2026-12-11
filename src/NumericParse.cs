using System;
using System.Globalization;
using System.Text;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 数字输入的「容错归一化 + 严格解析」（独立文件：不依赖游戏程序集，可单独编译做单元测试）。
    ///
    /// 背景：玩家常用中文输入法，输入框里很容易混进全角数字/全角句号（。）、手滑多敲一个
    /// 小数点（0..25）、或从网页复制带零宽字符的文本——这些在屏幕上几乎看不出来，但
    /// float.TryParse 一律拒绝，玩家只会看到「格式错误」却找不到错在哪。
    /// 这里先归一化再解析（只做"看得见但写法不同"的等价转换，绝不静默改数值）：
    ///   1. 剔除零宽/不可见字符（U+200B~200F、U+2060~2064、U+FEFF、U+00AD 软连字符）；
    ///   2. 全角 ASCII（U+FF01~FF5E：全角数字、句号．、逗号，、正负号＋－等）→ 半角；
    ///   3. 中文句号（。U+3002）、省略号（…U+2026，部分输入法连按句号产生）→ '.'；
    ///      Unicode 减号（−U+2212）→ '-'；
    ///   4. 连续多个小数点折叠为一个（手滑 0..25 → 0.25）；注意：不相邻的多个小数点
    ///      （如 1.234.5）不折叠也不修，照常报错，避免把 1,234.5 这类误输入悄悄改值；
    ///   5. 首尾空白 Trim（含全角空格）。
    /// 归一化后仍不合法才报错；报错时可用 DescribeRaw 把不可见字符显式标出来。
    /// </summary>
    internal static class NumericParse
    {
        /// <summary>
        /// 解析窗口数字输入（最多 4 位小数、|v| ≤ 100 万，统一 Round4 输出）。
        /// 失败返回 false（空串/非数字/NaN/无穷/超量级）。
        /// </summary>
        public static bool TryParseFloat4(string text, out float value)
        {
            value = 0f;
            if (string.IsNullOrEmpty(text)) return false;
            string s = NormalizeInput(text);
            if (s.Length == 0) return false;
            if (!float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)) return false;
            if (float.IsNaN(parsed) || float.IsInfinity(parsed)) return false;
            if (Math.Abs(parsed) > 1000000f) return false;
            value = Round4(parsed);
            return true;
        }

        /// <summary>解析整数输入（不变文化），失败返回 false。</summary>
        public static bool TryParseInt(string text, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(text)) return false;
            string s = NormalizeInput(text);
            if (s.Length == 0) return false;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>把输入归一化成「标准半角写法」（规则见类注释）。</summary>
        public static string NormalizeInput(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            bool lastWasDot = false;
            foreach (char c in text)
            {
                char m = MapChar(c);
                if (m == InvisibleMark) continue;          // 不可见字符：剔除
                if (m == '.')
                {
                    if (lastWasDot) continue;              // 连续小数点折叠（0..25 → 0.25）
                    lastWasDot = true;
                }
                else
                {
                    lastWasDot = false;
                }
                sb.Append(m);
            }
            return sb.ToString().Trim();
        }

        /// <summary>
        /// 把原始输入变成可安全显示的文本：控制字符/不可见字符用 \uXXXX 转义显式标出，
        /// 用于报错信息里「你到底输进了什么」，玩家一眼就能看到问题字符。
        /// </summary>
        public static string DescribeRaw(string text)
        {
            if (string.IsNullOrEmpty(text)) return "(空)";
            var sb = new StringBuilder(text.Length + 12);
            foreach (char c in text)
            {
                if ((c >= 0x00 && c <= 0x1F) || (c >= 0x7F && c <= 0x9F) || IsInvisible(c))
                {
                    sb.Append("\\u").Append(((int)c).ToString("x4"));
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        /// <summary>蓝图坐标精度：四舍五入到小数点后 4 位（远离零取整）。</summary>
        public static float Round4(float v)
        {
            return (float)Math.Round((double)v, 4, MidpointRounding.AwayFromZero);
        }

        /// <summary>内部标记：表示该字符应被剔除。</summary>
        private const char InvisibleMark = '\0';

        private static char MapChar(char c)
        {
            if (c >= 0xFF01 && c <= 0xFF5E) return (char)(c - 0xFEE0);   // 全角 ASCII → 半角
            switch (c)
            {
                case '\u3002': return '.';      // 中文句号 。
                case '\u2026': return '.';      // 省略号 …（输入法连按句号）
                case '\u2212': return '-';      // Unicode 减号 −
                default:
                    if (c < 0x20 || (c >= 0x7F && c <= 0x9F)) return InvisibleMark;   // 控制字符
                    if (IsInvisible(c)) return InvisibleMark;                          // 零宽等不可见字符
                    return c;                   // 其余原样保留（含中点·等可见字符，交由严格解析把关）
            }
        }

        /// <summary>零宽/不可见格式字符（显示宽度为 0，数字里绝不合法，剔除不影响所见）。</summary>
        private static bool IsInvisible(char c)
        {
            return (c >= '\u200B' && c <= '\u200F')   // ZWSP/ZWNJ/ZWJ/LRM/RLM
                || (c >= '\u2060' && c <= '\u2064')   // 词连接符等
                || c == '\uFEFF'                      // BOM / 零宽不换行空格
                || c == '\u00AD';                     // 软连字符
        }
    }
}
