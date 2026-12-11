// ---------------------------------------------------------------------------
// FdPatches.cs —— Harmony 补丁（全部 Postfix，不改游戏原逻辑）
//   - UIBuildMenu._OnUpdate  : 每帧驱动按钮显隐同步（兜底，防显隐漏帧）
//   - UIBuildMenu.UpdateUXPanel : UX 面板状态变化后立即同步按钮显隐/位置
//   - UIBuildMenu._OnClose   : 建设面板关闭时收起筛选窗口
// 显隐依据（b1 汇总核实）：UIBuildMenu.isDismantleMode 是公有属性；
// UpdateUXPanel 在 IL 中拆除模式下 uxLevelButton.SetActive(false)，本插件按钮
// 参照同一行为：只在自己的"拆除模式"下显示。
// ---------------------------------------------------------------------------
using HarmonyLib;

namespace DSPBlueprintOffset
{
    internal static class FdPatches
    {
        // 每帧补丁路径的异常告警限频（秒）：异常持续时每 5 秒提醒一次，避免日志刷屏。
        private const float WarnInterval = 5f;
        private static float _onUpdateNextWarnAt;
        private static float _uxPanelNextWarnAt;
        private static int _onUpdateErrCount;
        private static int _uxPanelErrCount;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UIBuildMenu), "_OnUpdate")]
        internal static void UIBuildMenu_OnUpdate_Postfix(UIBuildMenu __instance)
        {
            // 内联 try/catch 代替 Safe(lambda)：每帧路径不再分配闭包+Action 委托（GC 零增量）
            try { FilterButtonController.OnBuildMenuTick(__instance); }
            catch (System.Exception ex)
            {
                _onUpdateErrCount++;
                float now = UnityEngine.Time.unscaledTime;
                if (now >= _onUpdateNextWarnAt)
                {
                    _onUpdateNextWarnAt = now + WarnInterval;
                    FdPlugin.Warn("补丁异常（_OnUpdate 累计第 " + _onUpdateErrCount + " 次）：" + ex);
                }
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UIBuildMenu), "UpdateUXPanel")]
        internal static void UIBuildMenu_UpdateUXPanel_Postfix(UIBuildMenu __instance)
        {
            // 同上：内联 try/catch，避免每帧闭包分配
            try { FilterButtonController.OnBuildMenuTick(__instance); }
            catch (System.Exception ex)
            {
                _uxPanelErrCount++;
                float now = UnityEngine.Time.unscaledTime;
                if (now >= _uxPanelNextWarnAt)
                {
                    _uxPanelNextWarnAt = now + WarnInterval;
                    FdPlugin.Warn("补丁异常（UpdateUXPanel 累计第 " + _uxPanelErrCount + " 次）：" + ex);
                }
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UIBuildMenu), "_OnClose")]
        internal static void UIBuildMenu_OnClose_Postfix()
        {
            Safe(() => FilterWindow.OnBuildMenuClosed());
        }

        /// <summary>一次性回调（如 _OnClose）仍走委托包装；每帧路径不走这里（见上方内联版）。</summary>
        private static void Safe(System.Action a)
        {
            try { a(); }
            catch (System.Exception ex) { FdPlugin.Warn("补丁异常：" + ex); }
        }
    }
}
