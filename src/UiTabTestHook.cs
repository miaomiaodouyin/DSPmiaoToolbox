using System;
using System.Text;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>无人值守仿真验证钩子（FangZhenqi 命令通道 reflect-invoke 调用；不参与任何正常游玩逻辑）。
    /// 4.7.0 双列布局验证：打开工具箱、切页签、读窗口/屏幕几何判断是否溢出。</summary>
    public static class UiTabTestHook
    {
        /// <summary>打开工具箱并切到指定页签（tab=2 即「快捷键和功能开关」）。</summary>
        public static string Open(int tab)
        {
            try
            {
                BlueprintOffsetPlugin p = BlueprintOffsetPlugin.Instance;
                if (p == null) return "{\"error\":\"no-instance\"}";
                p._showWindow = true;
                p._uiTab = tab;
                return "{\"ok\":true,\"tab\":" + p._uiTab + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }

        /// <summary>测试专用：强制窗口化分辨率（批处理模式下 -screen-width 会被游戏忽略，用 API 真降）。
        /// arg = w*10000 + h（1920x1080 → 19201080）。</summary>
        public static string SetRes(int arg)
        {
            try
            {
                int w = arg / 10000, h = arg % 10000;
                Screen.SetResolution(w, h, false);
                return "{\"ok\":true,\"w\":" + Screen.width + ",\"h\":" + Screen.height + "}";
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }

        /// <summary>采集页签 2 布局指标：屏幕尺寸、窗口高度、列内容高度、开关/热键行数、上下溢出。</summary>
        public static string Metrics()
        {
            try
            {
                BlueprintOffsetPlugin p = BlueprintOffsetPlugin.Instance;
                if (p == null) return "{\"error\":\"no-instance\"}";
                StringBuilder sb = new StringBuilder(320);
                sb.Append("{\"screenW\":").Append(Screen.width).Append(",\"screenH\":").Append(Screen.height);
                sb.Append(",\"show\":").Append(p._showWindow ? "true" : "false");
                sb.Append(",\"uiTab\":").Append(p._uiTab);
                sb.Append(",\"ugui\":").Append(UguiHost.UseUgui(UguiHost.FMainToolbox) ? "true" : "false");
                System.Reflection.BindingFlags F = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                System.Reflection.FieldInfo fi = typeof(BlueprintOffsetPlugin).GetField("_ugTab1H", F);
                sb.Append(",\"tab1H\":").Append(fi != null ? Convert.ToSingle(fi.GetValue(null)).ToString("0.#") : "-1");
                System.Reflection.FieldInfo fr = typeof(BlueprintOffsetPlugin).GetField("_ugRoot", F);
                RectTransform root = fr != null ? fr.GetValue(null) as RectTransform : null;
                if (root != null)
                {
                    sb.Append(",\"winW\":").Append(root.sizeDelta.x.ToString("0.#"));
                    sb.Append(",\"winH\":").Append(root.sizeDelta.y.ToString("0.#"));
                    Vector3[] cs = new Vector3[4];
                    root.GetWorldCorners(cs);
                    sb.Append(",\"winTop\":").Append(cs[1].y.ToString("0.#")).Append(",\"winBottom\":").Append(cs[0].y.ToString("0.#"));
                    sb.Append(",\"overTop\":").Append(cs[1].y > Screen.height ? "true" : "false");
                    sb.Append(",\"overBottom\":").Append(cs[0].y < 0f ? "true" : "false");
                }
                System.Reflection.FieldInfo ft = typeof(BlueprintOffsetPlugin).GetField("_ugToggles", F);
                System.Collections.Generic.List<UnityEngine.UI.Toggle> tgs = ft != null ? ft.GetValue(null) as System.Collections.Generic.List<UnityEngine.UI.Toggle> : null;
                sb.Append(",\"toggles\":").Append(tgs != null ? tgs.Count : -1);
                System.Reflection.FieldInfo fh = typeof(BlueprintOffsetPlugin).GetField("_ugHkTexts", F);
                UnityEngine.UI.Text[] hks = fh != null ? fh.GetValue(null) as UnityEngine.UI.Text[] : null;
                sb.Append(",\"hotkeyRows\":").Append(hks != null ? hks.Length : -1);
                sb.Append("}");
                return sb.ToString();
            }
            catch (Exception e) { return "{\"error\":\"" + e.GetType().Name + ": " + e.Message.Replace("\"", "'") + "\"}"; }
        }
    }
}
