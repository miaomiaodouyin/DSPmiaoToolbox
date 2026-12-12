using System;
using System.Collections.Generic;
using UnityEngine;

namespace DSPMiaoToolbox
{
    /// <summary>
    /// 各功能的快捷键统一出入口（合并模组专用）。
    ///
    /// 蓝图工具窗口底部的「快捷键设置」区通过这里读取/修改每个功能的快捷键：
    /// 修改时调用各插件自己的 ConfigEntry 赋值（并按其原有逻辑保存），因此会自动
    /// 同步写进各模组的 cfg 文件，且游戏内立即生效：
    ///   1. 蓝图工具窗口      → DSPBlueprintOffset.cfg（Hotkey/快捷键，字符串）
    ///   2. 回归线传送带间距   → BepInEx/config/TropicBeltSpacing.cfg（KeyboardShortcut）
    ///   3. 悬停坐标          → BepInEx/config/dsh.hovercoord.cfg（KeyboardShortcut）
    ///   4. 碰撞盒对齐        → DSPBPColliderSnap.cfg（快捷键/Hotkey，字符串）
    ///   5. 回归线自由摆放     → BepInEx/config/BPTropicFree.cfg（KeyboardShortcut）
    ///
    /// 解析规则与各插件原逻辑保持一致：按「+」分隔，键名用 UnityEngine.KeyCode
    /// 枚举名（忽略大小写），修饰键与主键顺序随意；必须能解析出一个主键
    /// （非修饰键）；只写修饰键时把最后一个修饰键当主键。
    ///
    /// 触发规则（ComboPressed，3.3.2 起全模组统一）：主键与修饰键不分先后——
    /// 先按修饰键再按主键、或先按主键再按修饰键，组合「凑齐」的当帧都触发一次；
    /// 需整体松开后才能再次触发（按住连发不再发生）。
    /// </summary>
    internal static class HotkeyHub
    {
        public sealed class Entry
        {
            /// <summary>UI 里显示的功能名（中文）。</summary>
            public string Label;
            /// <summary>UI 里显示的功能名（英文；游戏语言非中文时显示）。</summary>
            public string LabelEn;
            /// <summary>读取当前快捷键（可读文本）。</summary>
            public Func<string> GetText;
            /// <summary>写回快捷键：成功返回规范化文本，失败返回 null。</summary>
            public Func<KeyCode, KeyCode[], string> TrySet;
            /// <summary>出厂默认快捷键文本（「重置所有快捷键」按钮用）。</summary>
            public string Default;
        }

        private static Entry[] _entries;

        public static Entry[] Entries
        {
            get
            {
                if (_entries == null)
                {
                    _entries = new Entry[]
                    {
                        new Entry
                        {
                            Label = "蓝图工具窗口",
                            LabelEn = "Blueprint toolbox window",
                            GetText = () => DSPBlueprintOffset.BlueprintOffsetPlugin.Instance != null
                                ? DSPBlueprintOffset.BlueprintOffsetPlugin.Instance.GetHotkeyText()
                                : "LeftAlt + Alpha5",
                            TrySet = (m, ms) => DSPBlueprintOffset.BlueprintOffsetPlugin.Instance != null
                                ? DSPBlueprintOffset.BlueprintOffsetPlugin.Instance.TrySetHotkey(m, ms)
                                : null,
                            Default = "LeftAlt + Alpha5",
                        },
                        new Entry
                        {
                            Label = "回归线传送带间距",
                            LabelEn = "Tropic belt spacing",
                            GetText = () => TropicBeltSpacing.Plugin.GetToggleHotkeyText(),
                            Default = "F9",
                            TrySet = (m, ms) => TropicBeltSpacing.Plugin.TrySetToggleHotkey(m, ms),
                        },
                        new Entry
                        {
                            Label = "悬停坐标",
                            LabelEn = "Hover coordinates",
                            GetText = () => HoverCoord.HoverCoordPlugin.Instance != null
                                ? HoverCoord.HoverCoordPlugin.Instance.GetHotkeyText()
                                : "K + LeftControl + LeftShift",
                            TrySet = (m, ms) => HoverCoord.HoverCoordPlugin.Instance != null
                                ? HoverCoord.HoverCoordPlugin.Instance.TrySetHotkey(m, ms)
                                : null,
                            Default = "K + LeftControl + LeftShift",
                        },
                        new Entry
                        {
                            Label = "蓝图拖拽最小间隔",
                            LabelEn = "BP drag min spacing",
                            GetText = () => DSPBPColliderSnap.BPColliderSnapPlugin.Instance != null
                                ? DSPBPColliderSnap.BPColliderSnapPlugin.Instance.GetHotkeyText()
                                : "LeftControl + LeftShift + N",
                            TrySet = (m, ms) => DSPBPColliderSnap.BPColliderSnapPlugin.Instance != null
                                ? DSPBPColliderSnap.BPColliderSnapPlugin.Instance.TrySetHotkey(m, ms)
                                : null,
                            Default = "LeftControl + LeftShift + N",
                        },
                        new Entry
                        {
                            Label = "无碰撞摆放",
                            LabelEn = "No-collision placement",
                            GetText = () => DSPBlueprintOffset.BuildFeatures.GetHotkeyText(0),
                            Default = "LeftAlt + W",
                            TrySet = (m, ms) => DSPBlueprintOffset.BuildFeatures.TrySetHotkey(0, m, ms),
                        },
                        new Entry
                        {
                            Label = "隐藏建筑模型",
                            LabelEn = "Hide building models",
                            GetText = () => DSPBlueprintOffset.BuildFeatures.GetHotkeyText(1),
                            Default = "LeftAlt + A",
                            TrySet = (m, ms) => DSPBlueprintOffset.BuildFeatures.TrySetHotkey(1, m, ms),
                        },
                        new Entry
                        {
                            Label = "指北针开关快捷键",
                            LabelEn = "Compass toggle hotkey",
                            GetText = () => DSPBlueprintOffset.BuildFeatures.GetHotkeyText(2),
                            Default = "LeftAlt + N",
                            TrySet = (m, ms) => DSPBlueprintOffset.BuildFeatures.TrySetHotkey(2, m, ms),
                        },
                        new Entry
                        {
                            Label = "统计信息开关快捷键",
                            LabelEn = "Stats overlay toggle hotkey",
                            GetText = () => DSPBlueprintOffset.BuildFeatures.GetHotkeyText(6),
                            Default = "LeftAlt + M",
                            TrySet = (m, ms) => DSPBlueprintOffset.BuildFeatures.TrySetHotkey(6, m, ms),
                        },
                        new Entry
                        {
                            Label = "传送带切割",
                            LabelEn = "Belt cutter",
                            GetText = () => DSPBlueprintOffset.BuildFeatures.GetHotkeyText(3),
                            Default = "LeftAlt + X",
                            TrySet = (m, ms) => DSPBlueprintOffset.BuildFeatures.TrySetHotkey(3, m, ms),
                        },
                        new Entry
                        {
                            Label = "一键填埋矿脉",
                            LabelEn = "Vein burier",
                            GetText = () => DSPBlueprintOffset.BuildFeatures.GetHotkeyText(4),
                            Default = "LeftControl + LeftShift + M",
                            TrySet = (m, ms) => DSPBlueprintOffset.BuildFeatures.TrySetHotkey(4, m, ms),
                        },
                        new Entry
                        {
Label = "建造秒完成",
                            LabelEn = "Instant build",
                            GetText = () => DSPBlueprintOffset.InstantBuildFeature.GetToggleHotkeyText(),
                            Default = "LeftAlt + B",
                            TrySet = (m, ms) => DSPBlueprintOffset.InstantBuildFeature.TrySetToggleHotkey(m, ms),
                        },
                        new Entry
                        {
                            Label = "传送带定高",
                            LabelEn = "Belt height",
                            GetText = () => DSPBlueprintOffset.BeltHeightInput.GetHotkeyText(),
                            Default = "LeftAlt + C",
                            TrySet = (m, ms) => DSPBlueprintOffset.BeltHeightInput.TrySetHotkey(m, ms),
                        },
                        new Entry
                        {
                            Label = "悬浮传送带",
                            LabelEn = "Hover belt",
                            GetText = () => DSPBlueprintOffset.BuildFeatures.GetHotkeyText(5),
                            Default = "LeftAlt + V",
                            TrySet = (m, ms) => DSPBlueprintOffset.BuildFeatures.TrySetHotkey(5, m, ms),
                        },
                        new Entry
                        {
                            Label = "蓝图偏移输出（框选后）",
                            LabelEn = "Blueprint offset & use (after select)",
                            GetText = () => DSPBlueprintOffset.BpQuickOffsetUse.GetHotkeyText(),
                            Default = "LeftAlt + V",
                            TrySet = (m, ms) => DSPBlueprintOffset.BpQuickOffsetUse.TrySetHotkey(m, ms),
                        },
                        new Entry
                        {
                            Label = "星球透视开关",
                            LabelEn = "Planet x-ray toggle",
                            GetText = () => DSPBlueprintOffset.HideSurfaceFeature.GetHotkeyText(0),
                            Default = "LeftControl + LeftShift + X",
                            TrySet = (m, ms) => DSPBlueprintOffset.HideSurfaceFeature.TrySetHotkey(0, m, ms),
                        },
                        new Entry
                        {
                            Label = "地下建筑清理（按住）",
                            LabelEn = "Underground cleaner (hold)",
                            GetText = () => DSPBlueprintOffset.HideSurfaceFeature.GetHotkeyText(1),
                            Default = "LeftAlt + Y",
                            TrySet = (m, ms) => DSPBlueprintOffset.HideSurfaceFeature.TrySetHotkey(1, m, ms),
                        },
                        new Entry
                        {
                            Label = "蓝图回归线自由摆放",
                            LabelEn = "Free placement across tropics",
                            GetText = () => BPTropicFree.TropicFreeFeature.GetToggleHotkeyText(),
                            Default = "U + LeftAlt",
                            TrySet = (m, ms) => BPTropicFree.TropicFreeFeature.TrySetToggleHotkey(m, ms),
                        },
                        new Entry
                        {
                            Label = "大矿机全球自动摆放",
                            LabelEn = "Giant miner global placer",
                            GetText = () => DSPBlueprintOffset.GiantMinerPlacerFeature.GetHotkeyText(),
                            Default = "LeftControl + LeftShift + T",
                            TrySet = (m, ms) => DSPBlueprintOffset.GiantMinerPlacerFeature.TrySetHotkey(m, ms),
                        },
                        new Entry
                        {
                            Label = "自动研究队列开关",
                            LabelEn = "Auto research queue toggle",
                            GetText = () => DSPBlueprintOffset.AutoResearchQueueFeature.GetHotkeyText(),
                            Default = "H + LeftShift + LeftControl",
                            TrySet = (m, ms) => DSPBlueprintOffset.AutoResearchQueueFeature.TrySetHotkey(m, ms),
                        },
                        new Entry
                        {
                            Label = "自动圈养黑雾（一键圈养阵）",
                            LabelEn = "Dark-fog ranch builder",
                            GetText = () => DSPBlueprintOffset.AutoFogPenFeature.GetHotkeyText(),
                            Default = "LeftControl + LeftShift + Y",
                            TrySet = (m, ms) => DSPBlueprintOffset.AutoFogPenFeature.TrySetHotkey(m, ms),
                        },
                    };
                }
                return _entries;
            }
        }

        /// <summary>
        /// 把全部功能快捷键恢复为出厂默认（逐项 TrySet 写回各自 cfg）。
        /// 返回成功恢复的项数（解析失败或目标模块未加载的项跳过）。
        /// </summary>
        public static int ResetAll()
        {
            int ok = 0;
            Entry[] es = Entries;
            for (int i = 0; i < es.Length; i++)
            {
                if (es[i] == null || string.IsNullOrEmpty(es[i].Default)) { continue; }
                KeyCode main;
                KeyCode[] mods;
                if (!TryParse(es[i].Default, out main, out mods)) { continue; }
                string normalized = null;
                try { normalized = es[i].TrySet != null ? es[i].TrySet(main, mods) : null; } catch { }
                if (!string.IsNullOrEmpty(normalized)) { ok++; }
            }
            return ok;
        }

        // ==================== 顺序无关的组合键触发 ====================
        //
        // 旧行为：GetKeyDown(主键) 且修饰键已按住 → 必须先按住修饰键、最后按主键才触发。
        // 新行为：主键与修饰键不分先后，任意一键把组合「凑齐」的当帧触发一次；
        //         之后需把组合整体松开（或松开一部分再重新凑齐）才能再次触发。

        private struct ComboState { public bool Down; public bool Edge; public int Frame; }
        // 键用整数指纹（不再每帧拼 string）：main 12 位 + 修饰键个数 4 位 + 最多 4 个修饰键各 12 位 = 64 位，
        // KeyCode 实测最大 ~512 < 4096，故编码是单射，不会与别的组合撞键。
        private static readonly Dictionary<ulong, ComboState> _combos = new Dictionary<ulong, ComboState>();

        // ComboTick 缓存：Entry 序号 → (上次文本, 是否解析失败, 主键, 修饰键, 组合指纹)；文本没变不重新解析
        private static string[] _tickTexts;
        private static bool[] _tickBad;
        private static KeyCode[] _tickMains;
        private static KeyCode[][] _tickMods;
        private static ulong[] _tickHashes;

        private static ulong ComboHash(KeyCode main, KeyCode[] mods)
        {
            ulong h = (ulong)((int)main & 0xFFF);
            int n = mods == null ? 0 : mods.Length;
            if (n > 4) { n = 4; }
            h |= (ulong)(n & 0xF) << 12;
            for (int i = 0; i < n; i++)
            {
                h |= ((ulong)((int)mods[i] & 0xFFF)) << (16 + 12 * i);
            }
            return h;
        }

        /// <summary>
        /// 顺序无关的组合键触发：主键与修饰键不分先后，任意一键把组合「凑齐」的当帧返回 true。
        /// 每个组合每帧只采样一次，同帧多处询问返回同一结果，同一组合被多个功能复用也不会重复触发。
        /// </summary>
        public static bool ComboPressed(KeyCode main, KeyCode[] mods)
        {
            return ComboPressed(main, mods, ComboHash(main, mods));
        }

        /// <summary>同上，但组合指纹由调用方预缓存（热路径零字符串分配）。</summary>
        public static bool ComboPressed(KeyCode main, KeyCode[] mods, ulong hash)
        {
            ComboState st;
            if (!_combos.TryGetValue(hash, out st)) { st = default(ComboState); }
            if (st.Frame != Time.frameCount)
            {
                bool down = Input.GetKey(main);
                if (down && mods != null)
                {
                    for (int i = 0; i < mods.Length; i++)
                    {
                        if (!Input.GetKey(mods[i])) { down = false; break; }
                    }
                }
                st.Edge = down && !st.Down;   // 从「未凑齐」→「凑齐」的上升沿
                st.Down = down;
                st.Frame = Time.frameCount;
                _combos[hash] = st;
            }
            return st.Edge;
        }

        /// <summary>
        /// 每帧刷新全部注册快捷键的「凑齐」状态。由 BlueprintOffsetPlugin.Update 最前面调用：
        /// 即使某功能这一帧被 UI 门控（打字中、窗口关闭）没有轮询，它的状态也已刷新，
        /// 不会把旧按下状态带到几十帧之后造成漏触发或迟触发。
        /// </summary>
        public static void ComboTick()
        {
            Entry[] es = Entries;
            if (_tickTexts == null || _tickTexts.Length != es.Length)
            {
                _tickTexts = new string[es.Length];
                _tickBad = new bool[es.Length];
                _tickMains = new KeyCode[es.Length];
                _tickMods = new KeyCode[es.Length][];
                _tickHashes = new ulong[es.Length];
            }
            for (int i = 0; i < es.Length; i++)
            {
                string text = null;
                try { text = es[i].GetText != null ? es[i].GetText() : null; } catch { continue; }
                if (string.IsNullOrEmpty(text)) { continue; }
                if (text != _tickTexts[i])
                {
                    KeyCode m; KeyCode[] ms;
                    if (!TryParse(text, out m, out ms))
                    {
                        // 失败也要缓存，否则每帧重解析并每帧刷一条 Warning（日志爆盘 + 每帧分配）。
                        // 注意：缓存的是原文本身，另用 _tickBad 标记“这段文本已解析失败”，
                        // 不能用哨兵前缀（写成 "\0"+text 会让上面的 != 比较恒真，缓存永远不命中）。
                        _tickTexts[i] = text;
                        _tickBad[i] = true;
                        try { UnityEngine.Debug.LogWarning("[DSPMiaoToolbox] 快捷键解析失败：" + (es[i].Label ?? "?") + " 原文=\"" + text + "\"（合法格式如 \"LeftAlt + W\"）"); } catch { }
                        continue;
                    }
                    _tickTexts[i] = text;
                    _tickBad[i] = false;
                    _tickMains[i] = m;
                    _tickMods[i] = ms;
                    _tickHashes[i] = ComboHash(m, ms);
                }
                if (_tickBad[i]) { continue; }
                ComboPressed(_tickMains[i], _tickMods[i], _tickHashes[i]);
            }
        }

        /// <summary>修饰键判断（与各插件原逻辑一致；注意 Unity 里 Command/Apple 同值）。</summary>
        public static bool IsModifierKey(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.LeftControl:
                case KeyCode.RightControl:
                case KeyCode.LeftShift:
                case KeyCode.RightShift:
                case KeyCode.LeftAlt:
                case KeyCode.RightAlt:
                case KeyCode.AltGr:
                case KeyCode.LeftCommand:
                case KeyCode.RightCommand:
                case KeyCode.LeftWindows:
                case KeyCode.RightWindows:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 解析快捷键文本。成功返回 true 并输出主键 + 修饰键；
        /// 失败（键名无法识别 / 没有主键 / 出现多个主键 / 修饰键超过 4 个）返回 false。
        /// </summary>
        public static bool TryParse(string text, out KeyCode main, out KeyCode[] modifiers)
        {
            main = KeyCode.None;
            modifiers = new KeyCode[0];
            if (string.IsNullOrEmpty(text)) { return false; }

            KeyCode mainKey = KeyCode.None;
            List<KeyCode> mods = new List<KeyCode>();

            string[] parts = text.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string token = parts[i] != null ? parts[i].Trim() : "";
                if (token.Length == 0) { continue; }
                if (string.Equals(token, "None", StringComparison.OrdinalIgnoreCase)) { continue; }

                // 常用简写容错（手打 ALT/CTRL/SHIFT 等也能解析；与 Unity KeyCode 名等价映射）
                switch (token.ToUpperInvariant())
                {
                    case "ALT": case "LALT": token = "LeftAlt"; break;
                    case "CTRL": case "LCTRL": case "CONTROL": token = "LeftControl"; break;
                    case "SHIFT": case "LSHIFT": token = "LeftShift"; break;
                    case "WIN": case "LWIN": case "WINDOWS": case "META": case "CMD": case "COMMAND":
                        token = "LeftWindows"; break;
                    case "ESC": token = "Escape"; break;
                    case "DEL": token = "Delete"; break;
                    case "INS": token = "Insert"; break;
                    case "PGUP": case "PAGEUP": token = "PageUp"; break;
                    case "PGDN": case "PAGEDOWN": token = "PageDown"; break;
                    case "SPACE": case "空格": token = "Space"; break;
                    case "TAB": token = "Tab"; break;
                    case "ENTER": case "RETURN": token = "Return"; break;
                    case "CAPSLOCK": case "CAPS": token = "CapsLock"; break;
                    case "BKSP": case "BACKSPACE": token = "Backspace"; break;
                    default:
                        // 单个数字 → 主键盘数字行（"5" = Alpha5）
                        if (token.Length == 1 && token[0] >= '0' && token[0] <= '9') { token = "Alpha" + token; }
                        break;
                }

                KeyCode code;
                if (!Enum.TryParse<KeyCode>(token, true, out code)) { return false; }
                if (!Enum.IsDefined(typeof(KeyCode), code)) { return false; }

                if (IsModifierKey(code))
                {
                    if (!mods.Contains(code)) { mods.Add(code); }
                }
                else if (mainKey == KeyCode.None)
                {
                    mainKey = code;
                }
                else
                {
                    return false;   // 多个主键：视为无效，避免歧义
                }
            }

            // 只写了修饰键：把最后一个修饰键提升为主键（与各插件原逻辑一致）
            if (mainKey == KeyCode.None && mods.Count > 0)
            {
                mainKey = mods[mods.Count - 1];
                mods.RemoveAt(mods.Count - 1);
            }
            if (mainKey == KeyCode.None) { return false; }

            // 4.3.5：ComboHash 的指纹只编码前 4 个修饰键（见该方法注释）：超过 4 个会与
            // 「同主键 + 前 4 修饰键」的组合撞指纹、共享按压状态（按 4 键组合连带触发 5 键功能）。
            // 与「多个主键」同风格直接判无效，ComboTick 会记一次解析失败告警。
            if (mods.Count > 4) { return false; }

            main = mainKey;
            modifiers = mods.ToArray();
            return true;
        }

        /// <summary>规范化显示文本：主键在前、修饰键在后（各插件的解析都与顺序无关）；主键盘数字 Alpha1~Alpha9 显示为 1~9。</summary>
        public static string Format(KeyCode main, KeyCode[] modifiers)
        {
            string s = Prettify(main.ToString());
            if (modifiers != null)
            {
                for (int i = 0; i < modifiers.Length; i++) { s += " + " + Prettify(modifiers[i].ToString()); }
            }
            return s;
        }

        /// <summary>显示美化：Alpha1 → 1（解析端有单数字容错，来回无损）。</summary>
        private static string Prettify(string code)
        {
            if (code.Length == 6 && code[0] == 'A' && code[1] == 'l' && code[2] == 'p' && code[3] == 'h' && code[4] == 'a')
            {
                char d = code[5];
                if (d >= '0' && d <= '9') { return d.ToString(); }
            }
            return code;
        }
    }
}
