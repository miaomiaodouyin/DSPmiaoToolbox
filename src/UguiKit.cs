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
using System.Collections.Generic;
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

        // ================= 滑条（拷自气体模组同款，久经验证） =================

        public static Slider NewSlider(Transform parent, string name, float x, float y, float w, float h,
                                       float min, float max, float value, bool wholeNumbers,
                                       Color trackColor, Color fillColor, Color handleColor,
                                       Action<float> onChanged)
        {
            RectTransform rt = NewRect(parent, name, x, y, w, h);
            // 整行透明命中区：点在轨道/手柄之外也能拖动（事件冒泡到根上的 Slider）。
            Image hit = rt.gameObject.AddComponent<Image>();
            hit.sprite = null;
            hit.color = new Color(0f, 0f, 0f, 0f);
            hit.raycastTarget = true;

            float barH = Mathf.Min(8f, h);
            float barY = (h - barH) * 0.5f;
            NewImage(rt, "track", 0f, barY, w, barH, null, trackColor, Image.Type.Simple, true);

            // 填充区与轨道同高；fill 的锚点由 Slider 驱动（左→右拉伸）。
            RectTransform fillArea = NewRect(rt, "fillArea", 0f, barY, w, barH);
            Image fill = NewImage(fillArea, "fill", 0f, 0f, w, barH, null, fillColor, Image.Type.Simple, false);
            RectTransform fillRt = (RectTransform)fill.transform;
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;

            // 手柄滑动区左右各缩半个手柄宽，保证手柄中心不越出轨道两端。
            float handleW = Mathf.Min(14f, h);
            RectTransform handleArea = FullRect(rt, "handleArea");
            handleArea.offsetMin = new Vector2(handleW * 0.5f, 0f);
            handleArea.offsetMax = new Vector2(-handleW * 0.5f, 0f);
            RectTransform handle = NewRect(handleArea, "handle", 0f, 0f, handleW, h);
            handle.anchorMin = new Vector2(0f, 0.5f);
            handle.anchorMax = new Vector2(0f, 0.5f);
            handle.pivot = new Vector2(0.5f, 0.5f);
            handle.anchoredPosition = Vector2.zero;
            handle.sizeDelta = new Vector2(handleW, h);
            Image handleImg = handle.gameObject.AddComponent<Image>();
            float r = handleW * 0.5f;
            handleImg.sprite = SpriteFrom(GenRounded((int)handleW, (int)h, r, Color.white, Color.white, 0f),
                                          new Vector4(r, r, r, r));
            handleImg.type = Image.Type.Sliced;
            handleImg.pixelsPerUnitMultiplier = 1f;
            handleImg.color = handleColor;
            handleImg.raycastTarget = true;

            Slider s = rt.gameObject.AddComponent<Slider>();
            s.fillRect = fillRt;
            s.handleRect = handle;
            s.targetGraphic = handleImg;
            s.transition = Selectable.Transition.None;   // 自管颜色，别让 Unity 覆盖
            s.direction = Slider.Direction.LeftToRight;
            s.minValue = min;
            s.maxValue = max;
            s.wholeNumbers = wholeNumbers;
            s.SetValueWithoutNotify(Mathf.Clamp(value, min, max));
            if (onChanged != null) s.onValueChanged.AddListener(v => onChanged(v));
            return s;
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
                // 4.2.72：窗口被 SetOn(root,false) → SetActive(false) 隐藏时，Unity 不会再派发 PointerUp/PointerExit，
                // held 会永久停在 true —— 按钮下次显示时就卡在 88% 缩放下不来。这里用激活状态兜底复位。
                // （BounceState 是结构体，改完必须写回 _bounce[i]；rt.gameObject 判空防 Unity 假 null）
                if (s.held && s.rt.gameObject != null && !s.rt.gameObject.activeInHierarchy)
                {
                    s.held = false;
                    s.cur = 1f;
                    s.vel = 0f;
                    s.rt.localScale = Vector3.one;
                    _bounce[i] = s;
                    continue;
                }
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

        // ================= 纹理缓存（4.2.72） =================

        // 背景：GenRounded/GenBlueprint 原来每次调用都 new Texture2D，而全项目从不销毁它们 ——
        // 每开一次窗口（乃至每次重建窗口）就漏一张（GenBlueprint 还是 480×h 全尺寸 RGBA32，几百 KB 起）。
        // 方案：按 (生成器 | 尺寸 | 半径 | 颜色 | 描边宽) 做键复用同一张纹理，命中即直接返回。
        // 键字符串只在“未命中、真要生成”时构造（生成频率低，不是每帧路径）；命中路径只有一次字典查找。
        // ★ 约定（重要）：返回的纹理归缓存所有。调用方只拿它包 Sprite，绝不 UnityEngine.Object.Destroy；
        //   要整批回收请调 ClearTextureCache()（插件 OnDestroy 调一次）。
        private static readonly Dictionary<string, Texture2D> _texCache = new Dictionary<string, Texture2D>(16);
        private static readonly Queue<string> _texCacheOrder = new Queue<string>(16);   // 键的入队顺序（Dictionary 本身无序），超限时淘汰最旧的
        private static readonly HashSet<string> _texOrdered = new HashSet<string>();    // 与 _texCacheOrder 同步；保证同一键只入队一次，防误淘汰新纹理
        private const int TexCacheMax = 64;                                            // 本项目实际参数组合 < 20，64 只是安全阀

        /// <summary>4.2.72：缓存键里的浮点统一用不变文化格式（避免不同区域设置下 ToString 产出 "0,5" 之类的键差异）。</summary>
        private static string Fmt(float v) { return v.ToString("F4", System.Globalization.CultureInfo.InvariantCulture); }
        private static string Fmt(Color c) { return Fmt(c.r) + "," + Fmt(c.g) + "," + Fmt(c.b) + "," + Fmt(c.a); }

        private static Texture2D TexCacheGet(string key)
        {
            Texture2D t;
            if (!_texCache.TryGetValue(key, out t)) return null;
            if (t != null) return t;
            _texCache.Remove(key);   // 缓存项被外部销毁（Unity 假 null）：移除后原地重建；键序仍由队列里那条旧记录负责淘汰
            return null;
        }

        private static void TexCachePut(string key, Texture2D tex)
        {
            _texCache[key] = tex;
            if (_texOrdered.Add(key)) _texCacheOrder.Enqueue(key);   // 键已在队列里（覆盖重建）就不重复入队
            while (_texCache.Count > TexCacheMax && _texCacheOrder.Count > 0)
            {
                string old = _texCacheOrder.Dequeue();
                _texOrdered.Remove(old);
                if (old == key) { _texCacheOrder.Enqueue(old); _texOrdered.Add(old); continue; }   // 刚放进去的那张不淘汰自己
                Texture2D dead;
                if (!_texCache.TryGetValue(old, out dead)) continue;
                _texCache.Remove(old);
                if (dead != null) UnityEngine.Object.Destroy(dead);
            }
        }

        /// <summary>4.2.72：清空纹理缓存并销毁全部缓存纹理（供插件 OnDestroy 调用，防模组重载后显存残留）。
        /// 注意：调用后此前发出的 Sprite 会失去底图，只在卸载/退出时调。</summary>
        public static void ClearTextureCache()
        {
            if (_texCache.Count > 0)
            {
                List<Texture2D> tmp = new List<Texture2D>(_texCache.Values);
                _texCache.Clear();
                for (int i = 0; i < tmp.Count; i++) if (tmp[i] != null) UnityEngine.Object.Destroy(tmp[i]);
                tmp.Clear();
            }
            _texCacheOrder.Clear();
            _texOrdered.Clear();
        }

        public static Sprite SpriteFrom(Texture2D tex, Vector4 border)
        {
            if (tex == null) return null;
            return Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height),
                                 new Vector2(0.5f, 0.5f), PPU, 0, SpriteMeshType.FullRect, border);
        }

        /// <summary>圆角矩形纹理（白模，用 Image.color 上色）。radius 为像素半径，outlineWidth=0 表示无描边。
        /// 4.2.72：改为静态纹理缓存——同参数复用同一张（原来每次都 new 且全项目不销毁 → 每开/重建一次窗口漏一张）。
        /// 键 = R|宽×高|半径|填充色|描边色|描边宽。返回的纹理归缓存所有：调用方只包 Sprite，不 Destroy。</summary>
        public static Texture2D GenRounded(int w, int h, float radius, Color fill, Color outline, float outlineWidth)
        {
            string key = "R|" + w + "x" + h + "|r" + Fmt(radius) + "|f" + Fmt(fill) + "|o" + Fmt(outline) + "|ow" + Fmt(outlineWidth);
            Texture2D cached = TexCacheGet(key);
            if (cached != null) return cached;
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
            TexCachePut(key, t);   // 4.2.72：生成一次后入缓存，后续同参数调用直接复用
            return t;
        }

        /// <summary>蓝图风格背景纹理（m19401 用户：工具箱窗口背景改成 R2 图标同款蓝图风）。
        /// 深藏青底 + 32px 网格线 + 圆角；整张按窗口实际尺寸烘焙，Simple 拉伸零失真。
        /// m19444（用户）：虚线框去掉——圆角处虚线穿角外露，只留网格。
        /// 4.2.72：同 GenRounded 走静态纹理缓存（键 = B|宽×高|半径）；窗口高度一变就会新生成一张，
        /// 缓存复用可避免来回拉伸窗口时反复烘焙整张 RGBA32。返回的纹理归缓存所有，调用方不 Destroy。</summary>
        public static Texture2D GenBlueprint(int w, int h, float radius)
        {
            string key = "B|" + w + "x" + h + "|r" + Fmt(radius);
            Texture2D cached = TexCacheGet(key);
            if (cached != null) return cached;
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
            TexCachePut(key, t);   // 4.2.72：入缓存（同尺寸高度再次请求直接复用）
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
