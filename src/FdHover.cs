// ---------------------------------------------------------------------------
// FdHover.cs —— 悬停/按压反馈组件（自管，配合 Button.transition=None）
// 悬停变亮、按下变暗、可选轻微放大。Base 可被外部随时改写（选中态变色后仍正确）。
// ---------------------------------------------------------------------------
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    internal class FdHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
                             IPointerDownHandler, IPointerUpHandler
    {
        public Image Bg;
        public Color Base = Color.white;
        public float Scale = 1f;                 // 1 = 不缩放；1.12 = 悬停轻微放大

        private bool _hover, _press;

        private void OnEnable() { Apply(); }

        private void OnDisable() { _hover = false; _press = false; Apply(); }   // 按压中途失活：复位，别残留变暗态

        public void Refresh() { Apply(); }

        private void Apply()
        {
            if (Bg != null)
            {
                Color c = Base;
                if (_press) { c.r *= 0.82f; c.g *= 0.82f; c.b *= 0.82f; }
                else if (_hover) { c.r = Mathf.Min(1f, c.r * 1.18f); c.g = Mathf.Min(1f, c.g * 1.18f); c.b = Mathf.Min(1f, c.b * 1.18f); }
                Bg.color = c;
            }
            if (Scale > 1f)
            {
                float s = _hover ? Scale : 1f;
                transform.localScale = new Vector3(s, s, 1f);
            }
        }

        public void OnPointerEnter(PointerEventData d) { _hover = true; Apply(); }
        public void OnPointerExit(PointerEventData d) { _hover = false; _press = false; Apply(); }
        public void OnPointerDown(PointerEventData d) { _press = true; Apply(); }
        public void OnPointerUp(PointerEventData d) { _press = false; Apply(); }
    }
}
