using System;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace TropicBeltSpacing
{
    /// <summary>
    /// 回归线传送带间距 / Tropic Belt Spacing
    ///
    /// 1) 按戴森球计划的"回归线"(tropic line) 把星球按纬度分带，每个带使用 1.8 格 -> 1.6 格 的
    ///    传送带节点间距（可在 cfg 中修改），并始终把每节带子的长度钳制在原版合法范围内
    ///    （0.4 m <= 长度 <= sqrt(5.3) = 2.302172 m），保证蓝图在原版里能正常重建。
    /// 2) 斜拉传送带时按原版逻辑构造严格 90° 的 L 形折线；爬坡/竖直方向默认交回原版，
    ///    避免带面轮廓扭曲。
    /// 3) **没有任何游戏内 UI**：游戏里只保留一个开关快捷键（默认 F9），
    ///    其余全部设置都在 BepInEx\config\TropicBeltSpacing.cfg 里修改。
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "TropicBeltSpacing";
        public const string Name = "Tropic Belt Spacing";
        public const string Version = "1.7.0";

        internal static Plugin Instance;
        internal static Harmony HarmonyInstance;

        private void Awake()
        {
            Instance = this;

            try
            {
                ModConfig.Init(Config);
                TropicBands.Reload(ModConfig.BandLatitudes.Value, ModConfig.SpacingPerBand.Value,
                    ModConfig.EquatorBandCells.Value, ModConfig.PolarBandCells.Value);
            }
            catch (Exception e)
            {
                Logger.LogError("配置初始化失败 / config init failed: " + e);
                return;
            }

            HarmonyInstance = new Harmony(Guid);
            PatchSafe(typeof(PatchGridSnap), "PlanetGrid.SnapLineNonAlloc (间距核心)");
            PatchSafe(typeof(PatchAuxThin), "PlanetAuxData.SnapLineNonAlloc (兜底重采样)");
            PatchSafe(typeof(PatchAuxKeepHeight), "PlanetAuxData.SnapLineNonAlloc (保持高度入口拉平)");
            PatchSafe(typeof(PatchFlatten), "BuildTool_Path.DeterminePreviews (自动拉平)");
            PatchSafe(typeof(PatchForceConnect), "BuildTool_Path.CheckBuildConditions (强制连接/无视太近)");
            Compat.Install(HarmonyInstance);

            LogInfo(Name + " " + Version + " 已加载 / loaded.");
            LogInfo("  开关快捷键 / toggle hotkey = " + ModConfig.ToggleHotKey.Value +
                           "   (默认 F9；本模组没有游戏内 UI，全部设置都在 BepInEx\\config\\TropicBeltSpacing.cfg)");
            LogInfo("  当前状态 / spacing = " + (ModConfig.EnableSpacing.Value ? "开启（省料间距）" : "关闭（原版间距）"));
        }

        private void PatchSafe(Type patchType, string label)
        {
            try
            {
                HarmonyInstance.PatchAll(patchType);
                LogInfo("  补丁成功 / patch OK: " + label);
            }
            catch (Exception e)
            {
                // 输出完整异常（含堆栈与目标方法名），只打 Message 很难定位是哪个签名没对上
                Logger.LogError("  补丁失败 / patch FAILED: " + label + " -> " + e);
            }
        }

        private static bool _updateBroken;

        /// <summary>「间距已关闭」提示的上次弹出时间（拉带时若间距关闭，最多每 10 分钟提醒一次）。</summary>
        private static float _offTipAt = -1e9f;

        private void Update()
        {
            if (_updateBroken) { return; }   // 任何异常只报一次并停用本方法，避免每帧刷屏
            try
            {
                // 拉传送带时若间距处于关闭状态，给出低频提醒（本次会话每 10 分钟最多一条）。
                // 背景：间距开关只存在于 cfg + F9 弹窗，误关后没有任何可见状态，
                // 表现就是「传送带间距功能失效」却查不到原因 —— 这里把关闭状态变成可见的。
                if (!ModConfig.EnableSpacing.Value)
                {
                    try
                    {
                        float nowOff = Time.realtimeSinceStartup;
                        if (nowOff - _offTipAt >= 600f &&
                            DSPBlueprintOffset.BeltHeightInput.ActiveBeltTool() != null)
                        {
                            _offTipAt = nowOff;
                            try
                            {
                                UIRealtimeTip.Popup(
                                    DSPBlueprintOffset.L10n.T(
                                        "回归线传送带间距当前已关闭（原版 1 格间距）——按 F9 或在工具箱中开启",
                                        "Belt spacing is OFF (vanilla 1-grid) — press F9 or enable it in the toolbox"),
                                    true, 0);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }

                // 游戏内唯一的快捷键：开关本模组功能（默认 F9，可在 cfg 里改）。
                // 没有任何 UI 绘制 —— 所有设置都在 cfg 文件里。
                if (!Hotkeys.TogglePressed()) { return; }

                bool next = !ModConfig.EnableSpacing.Value;
                ModConfig.EnableSpacing.Value = next;
                try { ModConfig.Save(); }
                catch (Exception saveEx)
                {
                    // 落盘失败只记录，不让异常冒泡 —— 之前任何 Update 异常都会置 _updateBroken
                    // 把 F9 整个会话停用（表现为“按 F9 没反应”），比一次写盘失败严重得多。
                    Logger.LogError("[TropicBeltSpacing] 配置落盘失败（不影响本次开关）: " + saveEx.Message);
                }

                // 屏幕提示：用游戏自带的实时提示（UIRealtimeTip），不引入任何 IMGUI 开销
                string msg = next
                    ? DSPBlueprintOffset.L10n.T("回归线传送带间距：已开启（省料间距）", "Tropic belt spacing: ON (material saving)")
                    : DSPBlueprintOffset.L10n.T("回归线传送带间距：已关闭（原版间距）", "Tropic belt spacing: OFF (vanilla spacing)");
                try { UIRealtimeTip.Popup(msg, true, 0); }
                catch { }

                LogInfo("[TropicBeltSpacing] " + msg);
            }
            catch (Exception e)
            {
                _updateBroken = true;
                Logger.LogError("[TropicBeltSpacing] Update 已停用以免刷屏（更新模组后重进游戏恢复）：" + e);
            }
        }

        private void OnDestroy()
        {
            try
            {
                if (HarmonyInstance != null)
                {
                    HarmonyInstance.UnpatchSelf();
                }
                ModConfig.Save();
            }
            catch (Exception e)
            {
                Logger.LogError(e);
            }
        }

        /// <summary>其它类里输出日志用（BaseUnityPlugin.Logger 是 protected）。正式版默认不写（走工具箱「写日志」闸门）。</summary>
        internal static void LogInfo(string message)
        {
            var gate = DSPBlueprintOffset.BlueprintOffsetPlugin.CfgEnableLog;
            if (gate == null || !gate.Value) { return; }   // 默认不写日志（cfg 可开）
            if (Instance != null)
            {
                Instance.Logger.LogInfo(message);
            }
        }

        internal static void LogError(string message)
        {
            if (Instance != null)
            {
                Instance.Logger.LogError(message);
            }
        }

        // ---------------- 合并版（DSPMiaoToolbox）：快捷键统一设置入口 ----------------

        /// <summary>当前开关快捷键文本（合并版「快捷键设置」UI 读取用）。</summary>
        internal static string GetToggleHotkeyText()
        {
            try { return ModConfig.ToggleHotKey != null ? ModConfig.ToggleHotKey.Value.ToString() : "F9"; }
            catch { return "F9"; }
        }

        /// <summary>
        /// 修改开关快捷键并写回 TropicBeltSpacing.cfg（KeyboardShortcut 条目，Save 后落盘）。
        /// 成功返回规范化文本，失败返回 null。Hotkeys.EnsureParsed 会在主键变化后自动重新解析。
        /// </summary>
        internal static string TrySetToggleHotkey(KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                if (ModConfig.ToggleHotKey == null) { return null; }
                ModConfig.ToggleHotKey.Value = new KeyboardShortcut(main, modifiers ?? new KeyCode[0]);
                ModConfig.Save();
                return ModConfig.ToggleHotKey.Value.ToString();
            }
            catch
            {
                return null;
            }
        }
    }
}
