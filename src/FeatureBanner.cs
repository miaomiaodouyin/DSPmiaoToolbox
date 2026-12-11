using System;
using UnityEngine;
using UnityEngine.UI;
using DSPBlueprintOffset;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 功能状态常驻横幅（参照原版「核心能量即将耗尽」警告横幅 UIGeneralTips.warningCanvas 的做法）：
    /// - 屏幕顶部居中一条半透明底 + 富文本，替代原来一次性气泡（UIRealtimeTip.Popup）。
    /// - 无碰撞摆放开启 → 第一行白色「无碰撞开启　按 {快捷键} 关闭」（快捷键改了就跟着显示新键）。
    /// - 隐藏建筑开启（非「显示全部」档）→ 第二行黄色「隐藏建筑：{当前档}　按 {快捷键} 切换」。
    /// - 永不发声（没有音频组件，纯视觉；与原版 energy-warning 无任何关联）。
    /// 状态变化即时刷新；两个功能都关时整条横幅隐藏。
    /// </summary>
    internal static class FeatureBanner
    {
        private static RectTransform _root;      // 横幅容器（顶中锚点）
        private static Text _text;               // 富文本主体
        private static Image _bg;                // 半透明底
        private static bool _visible;            // 上帧可见性（去抖）
        private static string _lastContent;      // 上帧文本（去抖）
        private static bool _warned;

        private static readonly Color ColWhite = new Color(1f, 1f, 1f, 0.92f);
        private static readonly Color ColYellow = new Color(1f, 0.85f, 0.25f, 0.95f);
        private static readonly Color ColBg = new Color(0.06f, 0.10f, 0.14f, 0.62f);

        /// <summary>由 BuildFeatures.TickKeys 每帧调用（GameMain.data 判空之后）。</summary>
        internal static void Tick()
        {
            try
            {
                bool nc = BuildFeatures.NoCollideEnable != null && BuildFeatures.NoCollideEnable.Value;
                int hideMode = BuildFeatures.HideModeIndex();   // 0=隐藏建筑 1=隐藏爪子 2=显示全部
                bool hb = hideMode != 2;

                if (!nc && !hb)
                {
                    if (_visible) { SetVisible(false); }
                    return;
                }

                EnsureUi();
                if (_root == null) { return; }

                string ncKey = PrettyKey(BuildFeatures.GetHotkeyText(0));
                string hbKey = PrettyKey(BuildFeatures.GetHotkeyText(1));
                string content;
                if (L10n.IsChinese)
                {
                    content = nc ? "无碰撞开启　按 " + ncKey + " 关闭" : null;
                    if (hb)
                    {
                        string mode = BuildFeatures.HideModeLabels[ClampMode(hideMode)];
                        string hbLine = "隐藏建筑：" + mode + "　按 " + hbKey + " 切换";
                        content = string.IsNullOrEmpty(content) ? hbLine : content + "\n" + hbLine;
                    }
                }
                else
                {
                    content = nc ? "No collision ON　press " + ncKey + " to disable" : null;
                    if (hb)
                    {
                        string mode = BuildFeatures.HideModeLabels[ClampMode(hideMode)];
                        string hbLine = "Hide buildings: " + mode + "　press " + hbKey + " to cycle";
                        content = string.IsNullOrEmpty(content) ? hbLine : content + "\n" + hbLine;
                    }
                }

                if (content == _lastContent && _visible) { return; }
                _lastContent = content;

                // 行高撑开：按行数调整高度（单行 40px，两行 76px），宽度固定居中。
                // 文本框必须同步拉高——NewText 创建时固定 32px 且 verticalOverflow=Truncate，
                // 不同步的话两行时第二行会被裁掉（只显示第一行的“丢文本”bug）。
                int lines = content.IndexOf('\n') >= 0 ? 2 : 1;
                float h = lines == 1 ? 40f : 76f;
                UgSetSize(_root, 560f, h);
                UgSetSize((RectTransform)_text.rectTransform, 540f, h - 8f);
                _text.text = content;

                if (!_visible) { SetVisible(true); }
            }
            catch (Exception ex)
            {
                if (!_warned) { _warned = true; BlueprintOffsetPlugin.LogToolbox("[Banner] 功能横幅异常：" + ex.Message); }
            }
        }

        /// <summary>状态突变（快捷键循环/外部 cfg 改动）时立即刷新一帧，不等下一 Tick。</summary>
        internal static void RefreshNow()
        {
            _lastContent = null;
            Tick();
        }

        private static int ClampMode(int m)
        {
            if (m < 0 || m >= BuildFeatures.HideModeLabels.Length) { return 0; }
            return m;
        }

        /// <summary>快捷键原文 → 可读文本（LeftAlt + W → Alt+W）。</summary>
        private static string PrettyKey(string raw)
        {
            if (string.IsNullOrEmpty(raw)) { return raw; }
            return raw
                .Replace("LeftControl", "Ctrl").Replace("RightControl", "Ctrl")
                .Replace("LeftAlt", "Alt").Replace("RightAlt", "Alt")
                .Replace("LeftShift", "Shift").Replace("RightShift", "Shift")
                .Replace("LeftApple", "Cmd").Replace("LeftCommand", "Cmd")
                .Replace("Alpha", "").Replace("KeypadEnter", "小键盘Enter").Replace("Keypad", "小键盘")
                .Replace(" ", "").Replace("+", "+");
        }

        private static void EnsureUi()
        {
            if (_root != null) { return; }
            RectTransform canvas = UguiHost.EnsureCanvas();
            if (canvas == null) { return; }

            // 底中锚点：挂在共享 Canvas（覆盖层，sortingOrder 30000）下，y-up 坐标。
            // 位置=屏幕底部快捷栏上方（用户指定：横幅显示在底部快捷栏上沿附近）
            GameObject go = new GameObject("MiaoFeatureBanner", typeof(RectTransform));
            _root = (RectTransform)go.transform;
            _root.SetParent(canvas, false);
            _root.anchorMin = new Vector2(0.5f, 0f);
            _root.anchorMax = new Vector2(0.5f, 0f);
            _root.pivot = new Vector2(0.5f, 0f);
            _root.anchoredPosition = new Vector2(0f, 290f);   // 再上移：完全越过沙盒工具条图标行
            _root.sizeDelta = new Vector2(560f, 40f);

            _bg = _root.gameObject.AddComponent<Image>();
            _bg.color = ColBg;
            _bg.raycastTarget = false;

            Font font = UguiHost.Font;
            _text = UguiKit.NewText(_root, "text", 10f, 4f, 540f, 32f, 17, ColWhite, TextAnchor.MiddleCenter, false, font, false, true);
            _text.text = "";
            UguiHost.OnFontRebuilt(OnFontRebuilt);

            SetVisible(false);
        }

        private static void OnFontRebuilt()
        {
            try
            {
                if (_text != null) { _text.font = UguiHost.Font; }
            }
            catch { }
        }

        private static void SetVisible(bool v)
        {
            _visible = v;
            if (_root != null) { _root.gameObject.SetActive(v); }
        }

        private static void UgSetSize(RectTransform rt, float w, float h)
        {
            if (rt == null) { return; }
            Vector2 s = rt.sizeDelta;
            if (Mathf.Abs(s.x - w) > 0.5f || Mathf.Abs(s.y - h) > 0.5f) { rt.sizeDelta = new Vector2(w, h); }
        }
    }
}
