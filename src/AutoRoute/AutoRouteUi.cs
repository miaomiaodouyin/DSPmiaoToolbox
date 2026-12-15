// 自动航路页签（工具箱第 5 页，_uiTab == 4）的 UGUI 内容与每帧同步。
// 版式沿用工具箱：分节标题 + 胶囊按钮 + 勾选行 + 说明小字 + 滚动列表；
// 控件只用工具箱已有的 UguiKit 原语（NewPill / NewToggle / NewText / NewRect / GenRounded）。
// 「轮询倍率」用自绘拖动条（AutoRouteSlider）而不是 UnityEngine.UI.Slider——
// 后者的 handle 锚点驱动会把左上枢轴的控件拉歪，自绘可以直接把进度条与手柄摆正。
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    internal static class AutoRouteUi
    {
        private const float X = 8f;          // 与工具箱 UgX 一致
        private const float W = 464f;        // 与工具箱 UgW 一致（480 - 8×2）
        private const float RowH = 16f;      // 航路列表行高
        private const float ListH = 580f;    // 航路列表可见高：36 行（4.3.8 比原来 +20 行 = +320px）

        private static RectTransform _page;
        private static Font _font;
        private static Button _assignBtn;
        private static Text _assignText;
        private static Button _restoreBtn;
        private static AutoRouteSlider _mult;
        private static Text _multValue;
        private static AutoRouteSlider _queue;
        private static Text _queueValue;
        private static Text _status;
        private static Text _listHeader;
        private static ScrollRect _scroll;
        private static RectTransform _content;
        private static Text[] _rows;
        private static readonly List<Toggle> _tgs = new List<Toggle>(4);
        private static readonly List<Func<bool>> _tgGets = new List<Func<bool>>(4);
        private static int _lastVersion = -1;
        private static float _pageH;

        internal static bool Built { get { return _page != null; } }
        internal static float PageHeight { get { return _pageH; } }
        internal static Button AssignButton { get { return _assignBtn; } }
        internal static Button RestoreButton { get { return _restoreBtn; } }
        internal static AutoRouteSlider MultSlider { get { return _mult; } }
        internal static bool RouteListBuilt { get { return _scroll != null; } }
        internal static int RouteRowCount { get { return _rows != null ? _rows.Length : 0; } }
        internal static int ToggleCount { get { return _tgs.Count; } }
        internal static int CaptionCount { get; private set; }

        /// <summary>构建页签内容（调用方保证容器是新建的空容器）。返回容器高度。</summary>
        internal static float BuildPage(RectTransform c, Font f, UnityEngine.Sprite pill)
        {
            _page = c;
            _font = f;
            _tgs.Clear();
            _tgGets.Clear();
            _lastVersion = -1;
            CaptionCount = 0;

            float y = 0f;

            // 独立版共存提示（此时本页只读）
            if (AutoRouteFeature.StandalonePresent)
                y = Caption(c, y, L10n.T("检测到独立版 DSPAutoRoute，本页只做只读展示（不再挂补丁，避免两份逻辑各自增删航路）",
                         "Standalone DSPAutoRoute detected — this page is read-only (no patches, so routes aren't maintained twice)"), f, 32f);

            y = BlueprintOffsetPlugin.UgHeader(c, y,
                "── 自动航路（就近配发 · 只动自有航路）──",
                "── Auto route (nearest-first · own routes only) ──", f);

            // 两个动作按钮
            _assignBtn = UguiKit.NewPill(c, "arAssign", X, y, 228f, 26f,
                L10n.T("立即配发", "Assign now"), 13, pill, BlueprintOffsetPlugin.ApplyGreen, f, OnAssign);
            _assignText = UguiKit.PillLabel(_assignBtn);
            _restoreBtn = UguiKit.NewPill(c, "arRestore", X + 236f, y, 228f, 26f,
                L10n.T("恢复官方默认", "Restore vanilla"), 13, pill, new Color(0.62f, 0.45f, 0.20f, 0.96f), f, OnRestore);
            y += 30f;
            y = Caption(c, y, L10n.T("左：立即配发（按当前供需、只增删自有 [auto] 航路）  右：一键回官方（不碰手动航路）",
                     "Left: assign now (own [auto] routes only)  Right: restore vanilla (manual routes untouched)"), f, 16f);

            // 自动配发开关
            ToggleRow(c, ref y, f, L10n.T("自动配发（每 30 秒）", "Auto-assign (every 30 s)"),
                () => AutoRouteFeature.AutoEnabled, v => AutoRouteFeature.SetAuto(v));
            y = Caption(c, y, L10n.T("每 30 秒自动增删一次，只动自有航路；玩家手动航路永不被删",
                     "Adds/removes every 30 s, own routes only; manual routes are never removed"), f, 16f);

            // 忽略采集站开关
            ToggleRow(c, ref y, f, L10n.T("忽略气态采集站", "Ignore gas collectors"),
                () => AutoRouteFeature.IgnoreCollectors, v => AutoRouteFeature.SetIgnoreCollectors(v));
            y = Caption(c, y, L10n.T("只是不当供应源，≠ 不去气态拿货（需求侧点满照样有航路）",
                     "Only excludes them as supply sources — demand still gets routes"), f, 16f);

            // 轮询倍率
            UguiKit.NewText(c, "arMultLabel", X, y + 1f, 72f, 22f, 13, Color.white,
                TextAnchor.MiddleLeft, false, f).text = L10n.T("轮询倍率", "Dispatch mult");
            UnityEngine.Sprite track = UguiKit.SpriteFrom(UguiKit.GenRounded(300, 12, 6f, Color.white, Color.white, 0f),
                                                           new Vector4(6f, 6f, 6f, 6f));
            UnityEngine.Sprite knob = UguiKit.SpriteFrom(UguiKit.GenRounded(14, 14, 7f, Color.white, Color.white, 0f),
                                                          new Vector4(7f, 7f, 7f, 7f));
            _mult = AutoRouteSlider.Create(c, "arMultSlider", X + 76f, y, 288f, 22f, track, knob,
                AutoRouteFeature.MinMult, AutoRouteFeature.MaxMult, AutoRouteFeature.Mult, OnMultChanged);
            _multValue = UguiKit.NewText(c, "arMultValue", X + 370f, y + 1f, 94f, 22f, 13, Color.white,
                TextAnchor.MiddleRight, false, f);
            y += 26f;
            y = Caption(c, y, L10n.T("1 = 原生；越大派船轮询越慢、越省 CPU；只慢派船，不改航线本身",
                     "1 = vanilla; higher = slower dispatch polling and less CPU; routes themselves unchanged"), f, 16f);

            // 最近优先队列长度（4.5.1）：每个需求按距离升序连前 N 个最近供应星球，最近的在队首。
            UguiKit.NewText(c, "arQueueLabel", X, y + 1f, 72f, 22f, 13, Color.white,
                TextAnchor.MiddleLeft, false, f).text = L10n.T("最近优先", "Nearest N");
            _queue = AutoRouteSlider.Create(c, "arQueueSlider", X + 76f, y, 288f, 22f, track, knob,
                1, 5, AutoRouteFeature.NearestQueueLen, OnQueueChanged);
            _queueValue = UguiKit.NewText(c, "arQueueValue", X + 370f, y + 1f, 94f, 22f, 13, Color.white,
                TextAnchor.MiddleRight, false, f);
            y += 26f;
            y = Caption(c, y, L10n.T("每个需求连前 N 个最近供应星球（1=只最近）；最近的在队首，缺货由次近补。大存档自动并行算距离",
                     "Each demand links its N nearest supply planets (1 = nearest only); nearest first, next-nearest covers shortages. Distance computed in parallel on big saves"), f, 16f);

            // 状态行（两行：开关态 + 上次配发结果）
            _status = UguiKit.NewText(c, "arStatus", X, y, W, 36f, 13, new Color(0.8f, 0.88f, 0.96f),
                TextAnchor.UpperLeft, false, f, true);
            y += 40f;

            // 自有航路列表
            _listHeader = UguiKit.NewText(c, "arListHeader", X, y, W, 20f, 13, new Color(0.9f, 0.9f, 0.9f),
                TextAnchor.MiddleLeft, false, f);
            y += 22f;

            // 4.3.8：列表加长 20 行后整体更高，矮屏（<1080p 或放大缩放）时按可用高度收窄，保证窗口不出屏
            float listH = ListH;
            float scale = BlueprintOffsetPlugin.UgScaleNow;
            if (scale < 0.4f) scale = 0.4f;
            float upperPx = (Screen.height - 16f) / scale - 112f - y - 8f - 18f;
            if (upperPx < listH) listH = Mathf.Max(RowH * 6f, upperPx);

            RectTransform viewport = UguiKit.NewRect(c, "arListView", X, y, W, listH);
            viewport.gameObject.AddComponent<RectMask2D>();
            Image vpBg = viewport.gameObject.AddComponent<Image>();
            vpBg.sprite = null;
            vpBg.color = new Color(0.06f, 0.10f, 0.16f, 0.85f);
            vpBg.raycastTarget = true;

            _content = UguiKit.NewRect(viewport, "arListContent", 0f, 0f, W, RowH);
            _content.anchorMin = new Vector2(0f, 1f);
            _content.anchorMax = new Vector2(1f, 1f);
            _content.pivot = new Vector2(0f, 1f);
            _content.anchoredPosition = Vector2.zero;

            _rows = new Text[AutoRouteLogic.MaxRouteLines];
            for (int i = 0; i < _rows.Length; i++) AddRow(_content, f, i);

            _scroll = viewport.gameObject.AddComponent<ScrollRect>();
            _scroll.content = _content;
            _scroll.viewport = viewport;
            _scroll.horizontal = false;
            _scroll.vertical = true;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 26f;

            y += listH;
            _pageH = y + 6f;
            Sync();
            return _pageH;
        }

        /// <summary>每帧同步（仅当本页签可见时由 UguiTickMain 调用）。</summary>
        internal static void Sync()
        {
            if (_page == null) return;
            if (_assignText != null)
            {
                UguiKit.SetText(_assignText, AutoRouteLogic.Running
                    ? L10n.T("配发中…", "Assigning…")
                    : L10n.T("立即配发", "Assign now"));
                UguiKit.SetPillColor(_assignBtn, AutoRouteLogic.Running
                    ? new Color(0.55f, 0.45f, 0.20f, 0.96f)
                    : BlueprintOffsetPlugin.ApplyGreen);
            }
            for (int i = 0; i < _tgs.Count && i < _tgGets.Count; i++)
                if (_tgs[i] != null) _tgs[i].SetIsOnWithoutNotify(_tgGets[i]());
            if (_mult != null && _mult.IntValue != AutoRouteFeature.Mult)
                _mult.SetValueWithoutNotify(AutoRouteFeature.Mult);
            UguiKit.SetText(_multValue, "x" + AutoRouteFeature.Mult);
            if (_queue != null && _queue.IntValue != AutoRouteFeature.NearestQueueLen)
                _queue.SetValueWithoutNotify(AutoRouteFeature.NearestQueueLen);
            UguiKit.SetText(_queueValue, "N=" + AutoRouteFeature.NearestQueueLen);
            if (_status != null)
            {
                string s = L10n.T("自动:", "Auto:") + (AutoRouteFeature.AutoEnabled ? L10n.T("开", "ON") : L10n.T("关", "OFF"))
                         + " · " + L10n.T("忽略采集站:", "Ignore collectors:")
                         + (AutoRouteFeature.IgnoreCollectors ? L10n.T("开", "ON") : L10n.T("关", "OFF"))
                         + " · " + L10n.T("自有航路 ", "Own routes ") + AutoRouteLogic.OwnRouteCount + "\n"
                         + AutoRouteLogic.LastResult;
                UguiKit.SetText(_status, s);
            }
            SyncList();
        }

        private static void SyncList()
        {
            if (_scroll == null || _rows == null) return;
            int ver = AutoRouteLogic.RouteListVersion;
            if (ver == _lastVersion) return;
            _lastVersion = ver;
            string[] lines = AutoRouteLogic.RouteLines;
            int shown = lines != null ? lines.Length : 0;
            EnsureRows(shown, _font);   // 4.3.8：行数不够就按需补行 → 全部航路都能滚动看到，不再截图 70 条
            for (int i = 0; i < _rows.Length; i++)
                UguiKit.SetText(_rows[i], i < shown ? lines[i] : "");
            _content.sizeDelta = new Vector2(0f, Mathf.Max(1, shown) * RowH);
            if (_listHeader != null)
            {
                int total = AutoRouteLogic.RouteLineTotal;
                UguiKit.SetText(_listHeader, shown >= total
                    ? L10n.T("自有航路（共 " + total + " 条）", "Own routes (" + total + " total)")
                    : L10n.T("自有航路（" + shown + " / " + total + "，可滚动）", "Own routes (" + shown + " / " + total + ", scrollable)"));
            }
        }

        /// <summary>按需补建行：默认 70 行，航路更多时动态加到 shown（硬上限 MaxRouteLinesHard）。</summary>
        private static void EnsureRows(int need, Font f)
        {
            if (_content == null || f == null) return;
            if (need > AutoRouteLogic.MaxRouteLinesHard) need = AutoRouteLogic.MaxRouteLinesHard;
            if (need <= _rows.Length) return;
            System.Array.Resize(ref _rows, need);
            for (int i = 0; i < need; i++)
                if (_rows[i] == null) AddRow(_content, f, i);
        }

        private static void AddRow(RectTransform content, Font f, int index)
        {
            _rows[index] = UguiKit.NewText(content, "arRow" + index, 4f, index * RowH, W - 8f, RowH, 12,
                new Color(0.82f, 0.88f, 0.95f), TextAnchor.MiddleLeft, false, f);
            _rows[index].text = "";
        }

        private static void OnAssign() { AutoRouteLogic.RequestManual(); }
        private static void OnRestore() { AutoRouteFeature.RestoreDefaults(); }

        private static void OnMultChanged(int v)
        {
            if (AutoRouteFeature.StandalonePresent) return;
            AutoRouteFeature.SetMult(v);
        }

        private static void OnQueueChanged(int v)
        {
            if (AutoRouteFeature.StandalonePresent) return;
            AutoRouteFeature.SetNearestQueueLen(v);
        }

        private static Toggle ToggleRow(RectTransform c, ref float y, Font f, string label,
            Func<bool> get, Action<bool> set)
        {
            Toggle tg = UguiKit.NewToggle(c, "arTg" + y, X, y, 16f, label, W - 26f, 13,
                new Color(0.9f, 0.9f, 0.9f), f, get(), v => set(v));
            _tgs.Add(tg);
            _tgGets.Add(get);
            y += 24f;
            return tg;
        }

        private static float Caption(RectTransform c, float y, string text, Font f, float h)
        {
            UguiKit.NewText(c, "arCap" + y, X, y, W, h, 12, new Color(0.72f, 0.78f, 0.85f),
                TextAnchor.UpperLeft, false, f, true).text = text;
            CaptionCount++;
            return y + h + 2f;
        }

        /// <summary>页签重建/窗口销毁时调用：丢掉指向已销毁控件的引用。</summary>
        internal static void Forget()
        {
            _page = null;
            _assignBtn = null;
            _assignText = null;
            _restoreBtn = null;
            _mult = null;
            _multValue = null;
            _queue = null;
            _queueValue = null;
            _status = null;
            _listHeader = null;
            _scroll = null;
            _content = null;
            _rows = null;
            _tgs.Clear();
            _tgGets.Clear();
            _lastVersion = -1;
            _pageH = 0f;
        }
    }

    /// <summary>自绘拖动条（整数值）：轨道 + 进度 + 居中手柄；点击/拖动都按 X 位置换算取值。
    /// 左键按下与拖动都在 OnPointerDown/OnDrag 里处理，取值变化才回调。</summary>
    internal sealed class AutoRouteSlider : MonoBehaviour, IPointerDownHandler, IDragHandler
    {
        internal float Min = 1f;
        internal float Max = 10f;
        internal Action<int> OnChanged;

        private RectTransform _track;
        private RectTransform _fill;
        private RectTransform _handle;

        internal int IntValue { get { return Mathf.RoundToInt(Current); } }
        internal float Current { get; private set; }

        internal static AutoRouteSlider Create(RectTransform parent, string name, float x, float y, float w, float h,
            UnityEngine.Sprite trackSpr, UnityEngine.Sprite knobSpr,
            int min, int max, int value, Action<int> onChanged)
        {
            RectTransform rt = UguiKit.NewRect(parent, name, x, y, w, h);
            Image hit = rt.gameObject.AddComponent<Image>();   // 透明点击区（覆盖整条）
            hit.color = new Color(0f, 0f, 0f, 0f);
            hit.raycastTarget = true;

            RectTransform track = UguiKit.NewRect(rt, "track", 0f, (h - 10f) * 0.5f, w, 10f);
            Image trackImg = track.gameObject.AddComponent<Image>();
            trackImg.sprite = trackSpr;
            trackImg.type = Image.Type.Sliced;
            trackImg.pixelsPerUnitMultiplier = 1f;
            trackImg.color = new Color(1f, 1f, 1f, 0.22f);
            trackImg.raycastTarget = false;

            RectTransform fill = UguiKit.NewRect(rt, "fill", 0f, (h - 10f) * 0.5f, w * 0.1f, 10f);
            Image fillImg = fill.gameObject.AddComponent<Image>();
            fillImg.sprite = trackSpr;
            fillImg.type = Image.Type.Sliced;
            fillImg.pixelsPerUnitMultiplier = 1f;
            fillImg.color = BlueprintOffsetPlugin.ApplyGreen;
            fillImg.raycastTarget = false;

            RectTransform handle = UguiKit.NewRect(rt, "handle", 0f, (h - 14f) * 0.5f, 14f, 14f);
            Image knob = handle.gameObject.AddComponent<Image>();
            knob.sprite = knobSpr;
            knob.type = Image.Type.Sliced;
            knob.pixelsPerUnitMultiplier = 1f;
            knob.color = Color.white;
            knob.raycastTarget = false;

            AutoRouteSlider s = rt.gameObject.AddComponent<AutoRouteSlider>();
            s.Min = min;
            s.Max = max;
            s.OnChanged = onChanged;
            s._track = track;
            s._fill = fill;
            s._handle = handle;
            s.SetValueWithoutNotify(value);
            return s;
        }

        internal void SetValueWithoutNotify(int v)
        {
            Current = Mathf.Clamp(v, Min, Max);
            Apply();
        }

        private void Apply()
        {
            float t = Max > Min ? (Current - Min) / (Max - Min) : 0f;
            if (_track == null || _fill == null || _handle == null) return;
            float w = _track.sizeDelta.x;
            _fill.sizeDelta = new Vector2(Mathf.Max(1f, w * t), _fill.sizeDelta.y);
            _handle.anchoredPosition = new Vector2(Mathf.Clamp(w * t - 7f, 0f, Mathf.Max(0f, w - 14f)), _handle.anchoredPosition.y);
        }

        public void OnPointerDown(PointerEventData e) { Drag(e); }
        public void OnDrag(PointerEventData e) { Drag(e); }

        private void Drag(PointerEventData e)
        {
            RectTransform rt = (RectTransform)transform;
            Vector2 local;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, e.position, e.pressEventCamera, out local)) return;
            float w = Mathf.Max(1f, rt.rect.width);
            float t = Mathf.Clamp01((local.x - rt.rect.xMin) / w);
            float v = Mathf.Round(Mathf.Lerp(Min, Max, t));
            if (Mathf.Approximately(v, Current)) return;
            Current = v;
            Apply();
            if (OnChanged != null) OnChanged(Mathf.RoundToInt(Current));
        }
    }
}