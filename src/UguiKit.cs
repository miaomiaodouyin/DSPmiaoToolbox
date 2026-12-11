// ---------------------------------------------------------------------------
// UguiKit.cs —— 戴森球计划 / BepInEx 模组通用 UGUI 工具箱
// 来源：docs\UguiKit.cs（DSPDouDizhu v2.9.7 实战抽出），namespace 改为 DSPBlueprintOffset。
// 配套经验文档：docs\DSP-IMGUI-to-UGUI-经验.md（坐标翻译/PPU/裁剪/回退等坑速查表）。
//
// 用法：
//   1. UguiHost.EnsureCanvas(...) 拿到根 Canvas 与缩放器。
//   2. 用 NewRect/NewImage/NewText/NewPill 拼布局（坐标直接沿用 IMGUI 的 x,y,w,h，y 向下）。
//   3. 每帧调 Set*/SetOn/SetPos 同步（内置去抖，只有变化才写）。
//   4. 异常时销毁 Canvas 并回退到 IMGUI（见 UguiHost）。
//
// 依赖：UnityEngine, UnityEngine.UI, UnityEngine.EventSystems（游戏 Managed 自带）
// 目标：.NET Framework 4.7.2 / C# 7.3（离线 csc 可编译）
// ---------------------------------------------------------------------------
using System;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace DSPBlueprintOffset
{
    internal static class UguiKit
    {
        // ================= 基础布局 =================

        /// <summary>左上锚点+左上枢轴，y 向下（与 IMGUI 坐标一致）。</summary>
        public static RectTransform NewRect(Transform parent, string name, float x, float y, float w, float h)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        /// <summary>全屏拉伸（遮罩/容器用）。</summary>
        public static RectTransform FullRect(Transform parent, string name)
        {
            RectTransform rt = NewRect(parent, name, 0f, 0f, 0f, 0f);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            return rt;
        }

        public static Image NewImage(Transform parent, string name, float x, float y, float w, float h,
                                     Sprite spr, Color color, Image.Type type = Image.Type.Simple, bool raycast = false)
        {
            RectTransform rt = NewRect(parent, name, x, y, w, h);
            Image img = rt.gameObject.AddComponent<Image>();
            if (spr != null)
            {
                img.sprite = spr;
                img.type = type;
                if (type == Image.Type.Sliced) img.pixelsPerUnitMultiplier = 1f;
            }
            img.color = color;
            img.raycastTarget = raycast;
            return img;
        }

        public static Text NewText(Transform parent, string name, float x, float y, float w, float h,
                                   int size, Color color, TextAnchor anchor, bool bold,
                                   Font font, bool wrap = false, bool rich = false)
        {
            RectTransform rt = NewRect(parent, name, x, y, w, h);
            Text t = rt.gameObject.AddComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.color = color;
            t.alignment = anchor;
            t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            t.raycastTarget = false;                       // 文本永远不参与点击
            t.supportRichText = rich;                      // m19469：仅显式要 rich 的标签开启（纬度带表头 <color> 标签）
            t.horizontalOverflow = wrap ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            return t;
        }

        /// <summary>按钮悬停/按压着色：主窗口同款视觉反馈（悬停变亮、按下变暗），离开还原。</summary>
        private class PillHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
                                   IPointerDownHandler, IPointerUpHandler
        {
            internal Graphic Bg;
            internal Color Base;
            private bool _hover, _press;
            private void Apply()
            {
                if (Bg == null) return;
                Color c = Base;
                if (_press) { c.r *= 0.82f; c.g *= 0.82f; c.b *= 0.82f; }
                else if (_hover) { c.r = Mathf.Min(1f, c.r * 1.18f); c.g = Mathf.Min(1f, c.g * 1.18f); c.b = Mathf.Min(1f, c.b * 1.18f); }
                Bg.color = c;
            }
            public void OnPointerEnter(PointerEventData d) { _hover = true; Apply(); }
            public void OnPointerExit(PointerEventData d) { _hover = false; _press = false; Apply(); }
            public void OnPointerDown(PointerEventData d) { _press = true; Apply(); }
            public void OnPointerUp(PointerEventData d) { _press = false; Apply(); }
            internal void Refresh() { Apply(); }
        }

        /// <summary>胶囊按钮（圆角底 + 居中文字）。返回 Button，文字用 PillLabel() 取。</summary>
        public static Button NewPill(Transform parent, string name, float x, float y, float w, float h,
                                     string label, int size, Sprite pillSprite, Color bgColor,
                                     Font font, Action onClick)
        {
            RectTransform rt = NewRect(parent, name, x, y, w, h);
            Image bg = rt.gameObject.AddComponent<Image>();
            bg.sprite = pillSprite;
            bg.type = Image.Type.Sliced;
            bg.pixelsPerUnitMultiplier = 1f;
            bg.color = bgColor;
            bg.raycastTarget = true;                       // 背景必须可点
            Button b = rt.gameObject.AddComponent<Button>();
            b.targetGraphic = bg;
            b.transition = Selectable.Transition.None;     // 自管颜色（PillHover），别让 Unity 覆盖
            Text lt = NewText(rt, "label", 0f, 0f, w, h, size, Color.white, TextAnchor.MiddleCenter, false, font, true);
            lt.text = label ?? string.Empty;               // ← 曾经的 bug：label 忘了赋值
            if (onClick != null) b.onClick.AddListener(() => onClick());
            AttachBounce(b);                               // 按压回弹（统一交互反馈）
            PillHover ph = rt.gameObject.GetComponent<PillHover>();
            if (ph == null) ph = rt.gameObject.AddComponent<PillHover>();
            ph.Bg = bg; ph.Base = bgColor;                 // 悬停变亮/按下变暗（主窗口同款）
            return b;
        }

        public static Text PillLabel(Button b)
        {
            if (b == null) return null;
            Transform t = b.transform.Find("label");
            return t != null ? t.GetComponent<Text>() : null;
        }

        /// <summary>勾选框（小方底 + 勾选标记 Text + 右侧标签）。背景即点击区。</summary>
        public static Toggle NewToggle(Transform parent, string name, float x, float y, float size,
                                       string label, float labelW, int fontSize, Color labelColor,
                                       Font font, bool value, Action<bool> onChanged)
        {
            float h = Mathf.Max(size, fontSize + 4f);
            RectTransform rt = NewRect(parent, name, x, y, size + 8f + labelW, h);
            Image bg = rt.gameObject.AddComponent<Image>();
            bg.sprite = null;
            bg.color = new Color(0f, 0f, 0f, 0f);          // 透明点击区（勾选框本体另画，避免挡住背景）
            bg.raycastTarget = true;
            Toggle tg = rt.gameObject.AddComponent<Toggle>();
            tg.targetGraphic = bg;
            tg.transition = Selectable.Transition.None;
            // 勾选框本体（小方框）：选中=绿色实心；未选=半透明白框（空框，与选中态明显区分）
            Image box = NewImage(rt, "box", 0f, (h - size) * 0.5f, size, size, null, new Color(1f, 1f, 1f, 0.28f));
            box.raycastTarget = false;
            // 勾选标记（√ 用 ASCII 兼容字符，避免雅黑字形缺失显示空白；白色粗字压在绿底上）
            Text mark = NewText(box.transform, "mark", 0f, 0f, size, size, (int)(size * 0.9f), Color.white, TextAnchor.MiddleCenter, false, font);
            mark.text = "v";
            mark.fontStyle = FontStyle.Bold;
            // 右侧标签（best-fit：列宽不够时自动缩小字号，而不是溢出叠压到相邻控件上）
            Text lb = NewText(rt, "label", size + 8f, 0f, labelW, h, fontSize, labelColor, TextAnchor.MiddleLeft, false, font);
            lb.text = label ?? string.Empty;
            lb.resizeTextForBestFit = true;
            lb.resizeTextMinSize = 8;
            lb.resizeTextMaxSize = fontSize;
            // 勾选态统一应用（绿框 + 白√ / 空白框），onValueChanged 与初始值都走它
            Action<bool> apply = v =>
            {
                box.color = v ? new Color(0.2f, 0.8f, 0.3f, 0.95f) : new Color(1f, 1f, 1f, 0.28f);
                SetOn(mark, v);
            };
            tg.onValueChanged.AddListener(v =>
            {
                apply(v);
                if (onChanged != null) onChanged(v);
            });
            tg.SetIsOnWithoutNotify(value);
            apply(value);
            return tg;
        }

        // ================= 带去抖的写入 =================

        public static void SetText(Text t, string s) { if (t != null && t.text != s) t.text = s; }
        public static void SetColor(Text t, Color c) { if (t != null && t.color != c) t.color = c; }
        public static void SetBg(Image img, Color c) { if (img != null && img.color != c) img.color = c; }
        public static void SetOn(GameObject go, bool on)
        {
            if (go == null || go.activeSelf == on) return;
            if (!on) DeselectIfInside(go);   // ★ 关窗时若焦点在我们的输入框上，先主动取消 EventSystem 选中：
                                             //   游戏每帧按“选中对象是否带 InputField”重算 VFInput.inputing，
                                             //   残留选中 = 官方 Ctrl+C/V 一直失效（红线）。InputField.OnDisable
                                             //   本会自动取消，这里显式做一道，双保险。
            go.SetActive(on);
        }

        public static void SetOn(Component c, bool on) { if (c != null) SetOn(c.gameObject, on); }

        /// <summary>若 EventSystem 当前选中对象位于 root 之内，则取消选中（防 inputing 残留）。</summary>
        public static void DeselectIfInside(GameObject root)
        {
            try
            {
                if (root == null || root.transform == null) return;
                EventSystem es = EventSystem.current;
                GameObject sel = es != null ? es.currentSelectedGameObject : null;
                if (sel != null && sel.transform != null && sel.transform.IsChildOf(root.transform))
                {
                    es.SetSelectedGameObject(null);
                }
            }
            catch
            {
                // 事件系统异常不影响显隐
            }
        }

        public static void SetPos(RectTransform rt, float x, float y)
        {
            if (rt == null) return;
            Vector2 p = new Vector2(x, -y);
            if (rt.anchoredPosition != p) rt.anchoredPosition = p;
        }

        // ================= 按压回弹（所有按钮统一的"按下缩小、松开弹回"效果） =================

        private struct BounceState { public RectTransform rt; public float cur; public float vel; public bool held; }
        private static readonly System.Collections.Generic.List<BounceState> _bounce =
            new System.Collections.Generic.List<BounceState>();
        private const float BouncePressScale = 0.88f;   // 按下时缩到 88%

        /// <summary>给按钮挂按压回弹：按下缩小到 88%，松开/移出后弹簧式弹回（带轻微过冲）。重复挂安全。</summary>
        public static void AttachBounce(Button b)
        {
            if (b == null) return;
            RectTransform rt = b.transform as RectTransform;
            if (rt == null) return;
            for (int i = 0; i < _bounce.Count; i++)
                if (ReferenceEquals(_bounce[i].rt, rt)) return;   // 已挂过
            EventTrigger et = b.gameObject.GetComponent<EventTrigger>();
            if (et == null) et = b.gameObject.AddComponent<EventTrigger>();
            EventTrigger.Entry down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
            down.callback.AddListener(delegate { SetBounceHeld(rt, true); });
            et.triggers.Add(down);
            EventTrigger.Entry up = new EventTrigger.Entry { eventID = EventTriggerType.PointerUp };
            up.callback.AddListener(delegate { SetBounceHeld(rt, false); });
            et.triggers.Add(up);
            EventTrigger.Entry exit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
            exit.callback.AddListener(delegate { SetBounceHeld(rt, false); });
            et.triggers.Add(exit);
            _bounce.Add(new BounceState { rt = rt, cur = 1f, vel = 0f, held = false });
        }

        private static void SetBounceHeld(RectTransform rt, bool held)
        {
            for (int i = 0; i < _bounce.Count; i++)
            {
                if (!ReferenceEquals(_bounce[i].rt, rt)) continue;
                BounceState s = _bounce[i];
                if (s.held == held) return;
                s.held = held;
                _bounce[i] = s;
                return;
            }
        }

        /// <summary>回弹动画推进：每帧从插件的 Update 调一次（弹簧衰减，约 0.15s 弹回并轻微过冲）。</summary>
        public static void TickBounce()
        {
            if (_bounce.Count == 0) return;
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) return;
            for (int i = _bounce.Count - 1; i >= 0; i--)
            {
                BounceState s = _bounce[i];
                if (s.rt == null) { _bounce.RemoveAt(i); continue; }   // 窗口销毁：清登记
                float target = s.held ? BouncePressScale : 1f;
                // 弹簧：加速度 ∝ 偏差，阻尼固定；held 时直接跟随（快速下沉）
                if (s.held)
                {
                    s.cur = Mathf.Lerp(s.cur, target, Mathf.Min(1f, dt * 20f));
                    s.vel = 0f;
                }
                else
                {
                    s.vel += (target - s.cur) * 260f * dt;
                    s.vel *= Mathf.Clamp01(1f - 14f * dt);
                    s.cur += s.vel * dt;
                    if (Mathf.Abs(s.cur - target) < 0.003f && Mathf.Abs(s.vel) < 0.02f)
                    {   // 收敛：落位并停帧
                        s.cur = target; s.vel = 0f;
                        s.rt.localScale = Vector3.one;
                        _bounce[i] = s;
                        continue;
                    }
                }
                s.rt.localScale = new Vector3(s.cur, s.cur, 1f);
                _bounce[i] = s;
            }
        }

        // ================= 输入框聚焦高亮（点击输入框时明显变色 + 光标加亮） =================

        /// <summary>聚焦高亮载体：EventSystem 把 Select/Deselect 派发给 raycast 命中物体上的全部接口组件，
        /// 所以在本体上挂一个实现 ISelectHandler/IDeselectHandler 的小组件即可（旧版 InputField 无 onSelect 事件）。</summary>
        private class FocusGlow : MonoBehaviour, ISelectHandler, IDeselectHandler
        {
            internal Image Bg;
            internal InputField Inp;
            internal Color Idle, Focus;
            public void OnSelect(BaseEventData eventData)
            {
                Apply(true);
                if (Inp == null || !Inp.interactable) return;
                // 点击进入已有内容的框：光标跳到末尾并立即显示（旧版 InputField 光标要等首次输入才刷新）
                int end = (Inp.text ?? string.Empty).Length;
                Inp.caretPosition = end;
                Inp.selectionAnchorPosition = end;
                Inp.selectionFocusPosition = end;
                Inp.ForceLabelUpdate();
            }
            public void OnDeselect(BaseEventData eventData) { Apply(false); }
            private void Apply(bool on)
            {
                if (Bg == null) return;
                Color w = on ? Focus : Idle;
                Color c = Bg.color;
                if (Mathf.Abs(c.r - w.r) > 0.003f || Mathf.Abs(c.g - w.g) > 0.003f ||
                    Mathf.Abs(c.b - w.b) > 0.003f || Mathf.Abs(c.a - w.a) > 0.003f) Bg.color = w;
            }
        }

        /// <summary>给输入框挂聚焦高亮：获得焦点背景变亮蓝、失焦还原；同时加亮光标与选区。重复挂安全。</summary>
        public static void AttachFocusGlow(InputField inp)
        {
            if (inp == null) return;
            Image bg = inp.targetGraphic as Image;
            if (bg == null) return;
            FocusGlow g = inp.gameObject.GetComponent<FocusGlow>();
            if (g == null) g = inp.gameObject.AddComponent<FocusGlow>();
            g.Bg = bg;
            g.Inp = inp;
            g.Idle = bg.color;
            g.Focus = new Color(0.16f, 0.42f, 0.62f, Mathf.Max(bg.color.a, 0.95f));   // 亮蓝底
            inp.caretColor = new Color(1f, 0.95f, 0.6f, 1f);                          // 亮黄光标（暗底上明显）
            inp.selectionColor = new Color(0.3f, 0.6f, 1f, 0.35f);                    // 蓝色半透明选区
            inp.caretBlinkRate = 0.85f;                                               // 光标闪烁（默认太快看不清就调标准值）
        }

        // ================= Sprite =================

        public const float PPU = 100f;   // 必须与 CanvasScaler.referencePixelsPerUnit 一致，否则九宫格边框失效

        public static Sprite SpriteFrom(Texture2D tex, Vector4 border)
        {
            if (tex == null) return null;
            return Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height),
                                 new Vector2(0.5f, 0.5f), PPU, 0, SpriteMeshType.FullRect, border);
        }

        /// <summary>圆角矩形纹理（白模，用 Image.color 上色）。radius 为像素半径，outlineWidth=0 表示无描边。</summary>
        public static Texture2D GenRounded(int w, int h, float radius, Color fill, Color outline, float outlineWidth)
        {
            Texture2D t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color[] px = new Color[w * h];
            float r = Mathf.Min(radius, Mathf.Min(w, h) * 0.5f);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float dx = 0f, dy = 0f;
                    if (x < r) dx = r - x - 0.5f;
                    else if (x > w - r - 1) dx = x - (w - r) + 0.5f;
                    if (y < r) dy = r - y - 0.5f;
                    else if (y > h - r - 1) dy = y - (h - r) + 0.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(r - d + 0.5f);          // 抗锯齿边缘
                    Color c = fill;
                    if (outlineWidth > 0f)
                    {
                        float inner = Mathf.Clamp01(d - (r - outlineWidth) + 0.5f);
                        c = Color.Lerp(outline, fill, inner);           // 外圈描边
                    }
                    c.a *= alpha;
                    px[y * w + x] = c;
                }
            }
            t.SetPixels(px);
            t.Apply();
            return t;
        }

        /// <summary>蓝图风格背景纹理（m19401 用户：工具箱窗口背景改成 R2 图标同款蓝图风）。
        /// 深藏青底 + 32px 网格线 + 圆角；整张按窗口实际尺寸烘焙，Simple 拉伸零失真。
        /// m19444（用户）：虚线框去掉——圆角处虚线穿角外露，只留网格。</summary>
        public static Texture2D GenBlueprint(int w, int h, float radius)
        {
            Color baseC = new Color32(10, 30, 57, 255);      // 藏青底（与 icon 一致）
            Color gridC = new Color32(24, 51, 84, 255);      // 网格线（亮一档）
            Texture2D t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            t.name = "miao-blueprint";
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color[] px = new Color[w * h];
            float r = Mathf.Min(radius, Mathf.Min(w, h) * 0.5f);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float dx = 0f, dy = 0f;
                    if (x < r) dx = r - x - 0.5f;
                    else if (x > w - r - 1) dx = x - (w - r) + 0.5f;
                    if (y < r) dy = r - y - 0.5f;
                    else if (y > h - r - 1) dy = y - (h - r) + 0.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(r - d + 0.5f);           // 圆角抗锯齿（同 GenRounded）
                    Color c = alpha > 0.9f && (x % 32 == 0 || y % 32 == 0) ? gridC : baseC;
                    c.a *= alpha;
                    px[y * w + x] = c;
                }
            }
            t.SetPixels(px);
            t.Apply();
            return t;
        }

        // ================= Canvas / 遮罩 / 拖动 =================

        /// <summary>创建根 Canvas（每次调用都 new 一个；调用方负责缓存复用与销毁）。返回 canvas 根 RectTransform。</summary>
        public static RectTransform EnsureCanvas(string name, int sortingOrder, out CanvasScaler scaler)
        {
            GameObject go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            Canvas c = go.GetComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.overrideSorting = true;
            c.sortingOrder = sortingOrder;      // 30000 压过游戏 UI
            scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            scaler.scaleFactor = 1f;

            // EventSystem 兜底：游戏自己的 EventSystem 若存在但 BaseInputModule 为空/停用，
            // 画布渲染一切正常、所有按钮点击静默失效。判定链：无 ES | 无模块 | 模块停用 → 自建。
            // 另外 Unity 多 EventSystem 时只有 EventSystem.current 这一个在处理输入——
            // 自建后必须把 current 抢过来（OriginalEs 记住原值，ReleaseEventSystem 时还原）。
            EventSystem es = EventSystem.current;
            BaseInputModule mod = es != null ? es.currentInputModule : null;
            bool esDead = es == null || mod == null || !es.gameObject.activeInHierarchy || !mod.enabled;
            if (esDead)
            {
                GameObject esGo = new GameObject(name + "_EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
                OriginalEs = es;
                OwnEs = esGo.GetComponent<EventSystem>();
                EventSystem.current = OwnEs;   // 抢占 current：多 ES 时只有 current 在处理点击
            }
            try
            {
                // 诊断走 BepInEx logger（Debug.LogWarning 走 Unity 转发，用户日志文件里收不到）
                var all = UnityEngine.Object.FindObjectsOfType<EventSystem>();
                var sb = new System.Text.StringBuilder("[UGUI] ES诊断: current=").Append(es == null ? "null" : es.name)
                    .Append(" 共").Append(all.Length).Append("个:");
                for (int i = 0; i < all.Length; i++)
                {
                    EventSystem x = all[i];
                    BaseInputModule xm = x.currentInputModule;
                    sb.Append(' ').Append(x.name).Append('(')
                      .Append(xm == null ? "无模块" : xm.GetType().Name + (xm.enabled ? "" : ":停用"))
                      .Append(x == EventSystem.current ? ",current" : "").Append(')');
                }
                Canvas[] canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
                int shown = 0;
                for (int i = 0; i < canvases.Length && shown < 6; i++)
                {
                    Canvas cv = canvases[i];
                    if (cv.transform.parent != null) continue;   // 只看根画布
                    sb.Append(" | C:").Append(cv.name).Append('@').Append(cv.sortingOrder);
                    shown++;
                }
                BlueprintOffsetPlugin.LogToolbox(sb.ToString());
            }
            catch (Exception dex)
            {
                BlueprintOffsetPlugin.LogToolbox("[UGUI] ES诊断输出失败：" + dex.Message);
            }

            return (RectTransform)go.transform;
        }

        /// <summary>自建的 EventSystem（OwnEs 生效期间 current 被抢占）。</summary>
        internal static EventSystem OwnEs;
        /// <summary>抢占前游戏原来的 EventSystem（关窗还原用）。</summary>
        internal static EventSystem OriginalEs;

        /// <summary>每帧守卫：自建 ES 存在时保持 current 所有权（游戏侧 ES 已判定死亡，接管持续整场）。</summary>
        internal static void EnsureEventSystemOwner()
        {
            if (OwnEs != null && EventSystem.current != OwnEs)
                EventSystem.current = OwnEs;
        }

        /// <summary>全屏透明遮挡板：吃掉所有鼠标点击（打开界面的输入屏蔽）。</summary>
        public static Image MakeBlocker(Transform canvasRoot)
        {
            RectTransform rt = FullRect(canvasRoot, "blocker");
            Image img = rt.gameObject.AddComponent<Image>();
            img.color = new Color(0f, 0f, 0f, 0f);
            img.raycastTarget = true;
            return img;
        }

        /// <summary>让 target 可以被 handle 拖动（标题栏拖动窗口）。重复调用同一 handle 不会叠加监听。</summary>
        public static void MakeDraggable(RectTransform handle, RectTransform target)
        {
            if (handle == null || target == null) return;
            EventTrigger et = handle.gameObject.GetComponent<EventTrigger>();
            if (et == null)
            {
                et = handle.gameObject.AddComponent<EventTrigger>();
                EventTrigger.Entry entry = new EventTrigger.Entry { eventID = EventTriggerType.Drag };
                entry.callback.AddListener(d =>
                {
                    var ped = (PointerEventData)d;
                    target.anchoredPosition += ped.delta;
                });
                et.triggers.Add(entry);
            }
        }

        /// <summary>把胶囊按钮恢复为其 hover 组基准色（UguiKit.Pill 形态按钮用；OrbitCalcUI 页签胶囊三态染色）。</summary>
        public static void SetPillColor(UnityEngine.UI.Button btn, Color c)
        {
            if (btn == null) return;
            if (btn.targetGraphic != null) btn.targetGraphic.color = c;
            PillHover ph = btn.targetGraphic != null ? btn.targetGraphic.GetComponent<PillHover>() : null;
            if (ph != null) ph.Base = c;
        }

        /// <summary>给任意对象补一个 PointerClick 回调（重复调用会叠加多个监听，注意只调一次）。</summary>
        public static void AddPointerClick(GameObject go, Action onClick)
        {
            if (go == null || onClick == null) return;
            EventTrigger et = go.GetComponent<EventTrigger>();
            if (et == null) et = go.AddComponent<EventTrigger>();
            EventTrigger.Entry e = new EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
            e.callback.AddListener(_ => onClick());
            et.triggers.Add(e);
        }
    }
}
