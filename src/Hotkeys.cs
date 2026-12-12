using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using UnityEngine;

namespace TropicBeltSpacing
{
    /// <summary>
    /// 游戏内只保留一个快捷键：开关本模组功能（默认 F9，可在 cfg 里改）。
    ///
    /// 实现（v1.5.9 起）：**不再使用 UnityEngine.Input**。
    /// 部分环境（Unity 2018.4 + 特定 Managed 组合）下，模组程序集里对
    /// UnityEngine.Input 的编译期引用会在运行时抛出
    /// TypeLoadException（Could not resolve type with token ... expected class
    /// 'UnityEngine.Input'），且每帧刷屏、F9 失效。
    /// 改用 Win32 GetAsyncKeyState 直接读取键盘：
    ///  * 编译产物里没有任何对 UnityEngine.Input 的引用，问题绝不复发；
    ///  * 每帧只有 1 次 P/Invoke 调用 + 几次整数比较，无堆分配；
    ///  * 游戏窗口不在前台时自动忽略按键（切出去按 F9 不会误触发）。
    /// 所有可调项仍然只在 BepInEx\config\TropicBeltSpacing.cfg 里。
    /// </summary>
    internal static class Hotkeys
    {
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private static KeyboardShortcut _lastShortcut;
        private static int _mainVk = -2;          // -2 = 尚未解析；-1 = 该按键无法映射为虚拟键
        private static int[] _modVks;
        private static float _parsedAt = -99f;
        private static bool _wasDown;
        private static bool _vkFailLogged;
        private static bool _modFailLogged;
        private static IntPtr _gameWindow;
        private static float _windowAt = -99f;

        /// <summary>开关本模组功能的快捷键这一帧是否刚被按下（默认 F9）。</summary>
        public static bool TogglePressed()
        {
            EnsureParsed();
            if (_mainVk < 0) { return false; }            // 未初始化或按键无法映射为虚拟键

            // 3.3.2 起顺序无关：主键与修饰键不分先后，组合「凑齐」（全部按住）的上升沿触发一次；
            // 之后需整体松开才能再次触发。仍用 GetAsyncKeyState，不引入 UnityEngine.Input。
            bool allDown = (GetAsyncKeyState(_mainVk) & 0x8000) != 0;
            if (allDown && _modVks != null)
            {
                for (int i = 0; i < _modVks.Length; i++)
                {
                    if ((GetAsyncKeyState(_modVks[i]) & 0x8000) == 0) { allDown = false; break; }
                }
            }
            bool pressed = allDown && !_wasDown;          // 上升沿：这一帧刚好凑齐整个组合
            _wasDown = allDown;
            if (!pressed) { return false; }

            try
            {
                if (GameMain.data == null) { return false; }  // 主菜单/加载中不触发，防止误开关并写盘
            }
            catch { }

            // 正在游戏内的文本框/输入法里打字时不响应（一次按键既被输入框吃掉、又误开关间距并写盘）
            try { if (VFInput.inputing) { return false; } } catch { }

            if (GameWindowUnfocused()) { return false; }  // 后台时不响应，避免切出去误触发

            // 修饰键必须全部按住（cfg 里写了修饰键时）
            if (_modVks != null)
            {
                for (int i = 0; i < _modVks.Length; i++)
                {
                    if ((GetAsyncKeyState(_modVks[i]) & 0x8000) == 0) { return false; }
                }
            }
            return true;
        }

        private static void EnsureParsed()
        {
            KeyboardShortcut k = ModConfig.ToggleHotKey.Value;
            float now = Time.realtimeSinceStartup;
            KeyCode mainKey = k.MainKey;
            if (mainKey == _lastShortcut.MainKey && (now - _parsedAt) <= 1f) { return; }

            _parsedAt = now;
            _lastShortcut = k;
            _mainVk = VkFromKeyCode(mainKey);
            _modVks = ReadModifierVks(k);
            if (_mainVk < 0 && !_vkFailLogged)
            {
                _vkFailLogged = true;
                Plugin.LogInfo("[TropicBeltSpacing] 开关热键 " + mainKey +
                               " 无法映射为 Windows 虚拟键，请改用 F1~F12 / 字母 / 数字键（cfg 的 ToggleHotKey）");
            }
        }

        /// <summary>
        /// Unity KeyCode → Windows 虚拟键。映射表与 Unity 实际枚举值逐项核对：
        /// 数字行 Alpha0~9=48~57、小键盘 Keypad0~9=256~265、字母 A~Z=97~122、
        /// F1~F15=282~296、修饰键 LeftShift=304/LeftControl=306/LeftAlt=308 等、
        /// 方向键 Up/Down/Right/Left=273~276、Backspace=8、Tab=9、PageUp/PageDown=280/281、
        /// End=279、Home=278、Insert=277、Delete=127。
        /// 无法映射的键一律返回 -1（由调用方告警），不做任何猜测性映射。
        /// </summary>
        private static int VkFromKeyCode(KeyCode k)
        {
            int v = (int)k;
            if (v >= 282 && v <= 296) { return v - 170; }   // F1~F15   → VK_F1(112)~VK_F15(126)
            if (v >= 48 && v <= 57) { return v; }           // Alpha0~9（数字行）→ '0'(48)~'9'(57)
            if (v >= 256 && v <= 265) { return v - 160; }   // Keypad0~9 → VK_NUMPAD0(96)~VK_NUMPAD9(105)
            if (v >= 97 && v <= 122) { return v - 32; }     // A~Z      → 'A'(65)~'Z'(90)
            if (v == 9 || v == 13 || v == 27 || v == 32) { return v; } // Tab / Enter / Esc / Space 与 VK 同值
            if (v == 8) { return 8; }                       // Backspace → VK_BACK
            if (v == 127) { return 46; }                    // Delete → VK_DELETE
            if (v >= 273 && v <= 281)
            {
                // 与本游戏 Unity 枚举逐项核对：Insert=277, Home=278, End=279, PageUp=280, PageDown=281
                switch (v)
                {
                    case 273: return 38;  // UpArrow    → VK_UP
                    case 274: return 40;  // DownArrow  → VK_DOWN
                    case 275: return 39;  // RightArrow → VK_RIGHT
                    case 276: return 37;  // LeftArrow  → VK_LEFT
                    case 277: return 45;  // Insert     → VK_INSERT
                    case 278: return 36;  // Home       → VK_HOME
                    case 279: return 35;  // End        → VK_END
                    case 280: return 33;  // PageUp     → VK_PRIOR
                    default: return 34;   // PageDown   → VK_NEXT
                }
            }
            switch (v)
            {
                case 303: return 161;  // RightShift   → VK_RSHIFT
                case 304: return 160;  // LeftShift    → VK_LSHIFT
                case 305: return 163;  // RightControl → VK_RCONTROL
                case 306: return 162;  // LeftControl  → VK_LCONTROL
                case 307: return 165;  // RightAlt     → VK_RMENU
                case 308: return 164;  // LeftAlt      → VK_LMENU
                // 4.2.72：Command/Win 映射原先与 Unity 枚举对调（309/310 反了、311/312 落到 -1），
                // 导致 Command 键完全失效、Windows 键映射到错误的一侧；按枚举逐项校正如下。
                case 309: return 92;   // 4.2.72 RightMeta/RightCommand → VK_RWIN(92)
                case 310: return 91;   // 4.2.72 LeftMeta/LeftCommand   → VK_LWIN(91)
                case 311: return 91;   // 4.2.72 LeftWindows  → VK_LWIN(91)（原落在 -1）
                case 312: return 92;   // 4.2.72 RightWindows → VK_RWIN(92)（原落在 -1）
                // 313 = AltGr：Windows 无独立虚拟键（实际由 Ctrl+Alt 合成），此处不支持，返回 -1 由调用方告警
            }
            return -1;                                      // 其它键不支持
        }

        private static int[] ReadModifierVks(KeyboardShortcut k)
        {
            try
            {
                IEnumerable<KeyCode> ms = k.Modifiers;      // 只在缓存失效时才枚举（会分配一次）
                if (ms == null) { return null; }
                List<int> list = new List<int>(4);
                foreach (KeyCode m in ms)
                {
                    int vk = VkFromKeyCode(m);
                    if (vk < 0)
                    {
                        if (!_modFailLogged)
                        {
                            _modFailLogged = true;
                            Plugin.LogInfo("[TropicBeltSpacing] 快捷键修饰键 " + m +
                                           " 无法映射为 Windows 虚拟键，已忽略该修饰键（组合键会退化为主键单独触发，请更换修饰键）");
                        }
                        continue;
                    }
                    list.Add(vk);
                    if (list.Count >= 4) { break; }
                }
                return list.Count > 0 ? list.ToArray() : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>游戏窗口不在前台时忽略按键（防止切出去时按 F9 误触发）。</summary>
        private static bool GameWindowUnfocused()
        {
            float now = Time.realtimeSinceStartup;
            if (now - _windowAt > 5f)
            {
                _windowAt = now;
                try { _gameWindow = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle; }
                catch { _gameWindow = IntPtr.Zero; }
            }
            if (_gameWindow == IntPtr.Zero) { return false; }   // 拿不到句柄就不做前台过滤
            return GetForegroundWindow() != _gameWindow;
        }
    }
}
