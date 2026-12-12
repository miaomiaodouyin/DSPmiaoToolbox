// ---------------------------------------------------------------------------
// UguiHost.cs —— 工具箱 UGUI 渲染层的总开关与共享资源
// 架构见 docs\DSP-IMGUI-to-UGUI-经验.md：
//   - UI/Mode 配置（UGUI / IMGUI）决定各界面走哪条渲染路径；
//   - 每个界面独立回退标志：UGUI 绘制异常时自动回退 IMGUI 并记日志，不影响其它界面；
//   - 共享 OS 动态字体（雅黑族），全部 UGUI 界面共用一个 Canvas（sortingOrder 30000）。
// 由 BlueprintOffsetPlugin.Update 调 Tick()（UGUI 每帧同步入口），
// BlueprintOffsetPlugin.OnGUI 里的各界面入口先问 UseUgui(feature) 再决定是否跳过 IMGUI。
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace DSPBlueprintOffset
{
    internal static class UguiHost
    {
        // ---- 功能编号（回退标志按界面隔离）----
        internal const int FCompass = 0;        // 指北针
        internal const int FPowerDisplay = 1;   // 统计覆盖层
        internal const int FMinerFilter = 2;    // 大矿机筛选窗口
        internal const int FQuickOffset = 3;    // 快速偏移窗口
        internal const int FBeltHeight = 4;     // 传送带定高输入框
        internal const int FHoverBuild = 5;     // 悬浮传送带输入框
        internal const int FHoverCoord = 6;     // 悬停坐标
        internal const int FMainToolbox = 7;    // 工具箱主窗口
        internal const int FAutoFogCollect = 8; // 自动圈养黑雾 · 收集模式选择窗口
        internal const int FeatureCount = 9;

        private static ConfigEntry<string> _mode;          // UI/Mode：UGUI（默认）/ IMGUI
        private static ConfigEntry<float> _uiScale;        // UI/界面缩放：窗口内容全局缩放系数（默认 0.9）
        private static readonly bool[] _fallback = new bool[FeatureCount];
        private static Font _font;
        private static int _lastLcid = int.MinValue;       // 游戏语言切换检测（上一次 LCID）
        private static int _healFrame;                     // 字体存活自检节拍（每 60 帧一次）
        private static int _fontAttempts;                  // 4.2.72：字体创建连续失败次数（成功清零）
        private static int _fontFailWait;                  // 4.2.72：失败退避剩余帧数（>0 = 本拍不试，防无字体环境日志刷屏）
        private static int _fontCbErrReports;              // 4.2.72：字体重建回调异常已报条数（最多 3 条）
        private static readonly List<Action> _fontRebuiltCbs = new List<Action>(4);   // 字体重建后的各界面回调

        internal static Font Font { get { return _font; } }

        private static RectTransform _canvasRoot;
        private static CanvasScaler _scaler;
        private static int _lastSw, _lastSh;

        /// <summary>Init（Awake 里调用一次）：绑定 UI/Mode 配置。默认 UGUI；配置为 IMGUI 时全部走旧路径。</summary>
        internal static void Init(ConfigFile cfg)
        {
            try
            {
                _mode = cfg.Bind(
                    BlueprintOffsetPlugin.UiSection,
                    "界面渲染层",
                    "UGUI",
                    "界面渲染方式：UGUI = Canvas 常驻 UI（性能更好，推荐）；IMGUI = 旧版即时模式 GUI。" +
                    "任一界面在 UGUI 模式下绘制异常会自动回退 IMGUI 并写日志；改配置需重启游戏生效。");
                string m = (_mode.Value ?? "").Trim();
                if (string.Equals(m, "IMGUI", StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; i < FeatureCount; i++) _fallback[i] = true; // 全局 IMGUI = 每个功能都走旧路径
                }

                // 3.6.21：全部 UGUI 窗口内容整体缩放（默认 0.9 = 缩小 10%，用户要求）
                _uiScale = cfg.Bind(
                    BlueprintOffsetPlugin.UiSection,
                    "界面缩放/UiScale",
                    0.9f,
                    "全部 UGUI 窗口内容的整体缩放系数（1 = 原大小；0.9 = 整体缩小 10%）。" +
                    "只缩窗口本体，不改屏幕定位/拖拽/点击判定（这些保持像素 1:1）。" +
                    "指北针与统计覆盖层是屏幕定位覆盖层，不参与此缩放。改配置后即时生效（每帧重应用）。");
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolbox("[UGUI] 配置初始化失败，全部回退 IMGUI：" + ex.Message);
                for (int i = 0; i < FeatureCount; i++) _fallback[i] = true;
            }
        }

        /// <summary>某功能当前是否走 UGUI（模式允许 且 该功能未回退）。</summary>
        internal static bool UseUgui(int feature)
        {
            return !_fallback[feature];
        }

        /// <summary>某功能 UGUI 绘制异常：置回退 + 销毁其面板（Canvas 留给其它功能）。</summary>
        internal static void FallBack(int feature, string where, Exception ex)
        {
            _fallback[feature] = true;
            BlueprintOffsetPlugin.LogToolbox("[UGUI] " + where + " UGUI 渲染异常，已回退 IMGUI：" + ex.Message);
        }

        /// <summary>窗口内容全局缩放系数（UI/界面缩放，clamp 0.5~2；cfg 未就绪时 1）。</summary>
        internal static float UiScale
        {
            get
            {
                try { return _uiScale != null ? Mathf.Clamp(_uiScale.Value, 0.5f, 2f) : 1f; }
                catch (Exception) { return 1f; }
            }
        }

        private static readonly List<RectTransform> _scaledWindows = new List<RectTransform>(8);

        /// <summary>
        /// 窗口根统一缩放（UI/界面缩放，默认 0.9 = 整体缩小 10%）。
        /// 刻意用根节点 localScale 而不是 CanvasScaler.scaleFactor：后者会把全部
        /// “屏幕像素↔canvas 单位”1:1 约定（ScreenToCanvas/拖拽 delta/覆盖层定位）
        /// 拉进 ÷s 换算；localScale 只缩窗口本体内容，根节点 anchoredPosition
        /// 语义不变，所有定位/拖拽/点击数学零改动。
        /// 注意：指北针/统计覆盖层这类“全屏容器 + 每帧绝对屏幕坐标”的覆盖层禁止调用本方法。
        /// </summary>
        internal static void ApplyWindowScale(RectTransform root)
        {
            if (root == null) return;
            if (!_scaledWindows.Contains(root)) _scaledWindows.Add(root);
            float s = UiScale;
            if (Mathf.Abs(root.localScale.x - s) > 0.0005f) { root.localScale = new Vector3(s, s, 1f); }
        }

        /// <summary>每帧重应用窗口缩放（cfg 改动即时生效；顺带清理已销毁窗口的登记）。</summary>
        private static void TickWindowScale()
        {
            if (_scaledWindows.Count == 0) return;
            float s = UiScale;
            for (int i = _scaledWindows.Count - 1; i >= 0; i--)
            {
                RectTransform rt = _scaledWindows[i];
                if (rt == null) { _scaledWindows.RemoveAt(i); continue; }   // Unity 假 null：窗口已销毁
                if (Mathf.Abs(rt.localScale.x - s) > 0.0005f) { rt.localScale = new Vector3(s, s, 1f); }
            }
        }

        /// <summary>拿共享 Canvas 根（首次调用创建；EventSystem 兜底）。失败返回 null（调用方回退 IMGUI）。</summary>
        internal static RectTransform EnsureCanvas()
        {
            try
            {
                if (_canvasRoot != null) return _canvasRoot;
                if (_font == null && !TryCreateFont()) return null;   // 4.2.72：统一尝试入口（含失败退避，防逐帧重试刷日志）
                _canvasRoot = UguiKit.EnsureCanvas("DSPMiaoToolbox_Ugui", 30000, out _scaler);
                return _canvasRoot;
            }
            catch (Exception ex)
            {
                BlueprintOffsetPlugin.LogToolbox("[UGUI] Canvas 创建失败：" + ex.Message);
                _canvasRoot = null;
                return null;
            }
        }

        /// <summary>每帧：语言切换检测 + 字体存活自愈（共享前置）→ 只跟踪分辨率（缩放恒为 1——覆盖层按屏幕像素定位，各自在布局数学里处理缩放）；EventSystem 所有权守卫。</summary>
        internal static void Tick()
        {
            UguiKit.EnsureEventSystemOwner();   // 自建 ES 存在时保持 current（未接管时为空操作）
            TrackLanguageAndFontHealth();
            TickWindowScale();                  // 窗口缩放每帧重应用（cfg 改动即时生效）
            if (_canvasRoot == null || _scaler == null) return;
            if (Screen.width != _lastSw || Screen.height != _lastSh)
            {
                _lastSw = Screen.width;
                _lastSh = Screen.height;
                _scaler.scaleFactor = 1f; // 像素级 1:1：屏幕坐标 → canvas 单位零换算（y 翻转除外）
            }
        }

        /// <summary>
        /// 游戏语言切换检测（LCID 变化 → 回调 BlueprintOffsetPlugin.OnGameLanguageChanged 重建窗口文本）
        /// + 字体存活自愈：动态 OS 字体存在但出不了字形时 UGUI 文本会**静默空白**（无任何报错），
        /// 所以每 60 帧做一次真栅格化探针，失败就重建字体并把新字体重挂到共享 Canvas 下全部 Text。
        /// </summary>
        private static void TrackLanguageAndFontHealth()
        {
            try
            {
                int lcid = Localization.CurrentLanguageLCID;
                if (_lastLcid != int.MinValue && lcid != _lastLcid)
                {
                    BlueprintOffsetPlugin.LogToolbox("[UGUI] 检测到游戏语言切换 LCID " + _lastLcid + " → " + lcid);
                    BlueprintOffsetPlugin.OnGameLanguageChanged();
                }
                _lastLcid = lcid;
            }
            catch (Exception) { }   // 本地化系统未就绪：跳过检测，不影响渲染
            if (++_healFrame < 60) return;
            _healFrame = 0;
            if (_font == null)
            {
                // 4.2.72：原来是「无条件每 60 帧重试」——字体全灭环境（如没装雅黑族的精简系统）下
                // 每 2 秒重跑一轮三层降级并刷若干条日志。改为失败退避：前 5 次每 60 帧（约 2s）试一次，
                // 之后降到每 1800 帧（约 30s）试一次；成功即清零（用户中途装好字体照样能自愈）。
                if (_fontFailWait > 0) { _fontFailWait -= 60; if (_fontFailWait > 0) return; }
                if (!TryCreateFont()) return;   // 仍全灭：日志由 EnsureFont 各层自己记，这里不重复刷
                ReassignAllTexts();
                RaiseFontRebuilt();
                return;
            }
            if (!GlyphsOk(_font, false))
            {
                BlueprintOffsetPlugin.LogToolbox("[UGUI] 字体存活自检失败（'A' 栅格化探针 False），重建字体并重挂全部 Text");
                RebuildFontAndTexts();
                if (_font == null) MarkFontAttemptFailed();   // 4.2.72：重建也全灭 → 计入连续失败，进入退避
                else { _fontAttempts = 0; _fontFailWait = 0; }   // 4.2.72：重建成功 → 失败计数清零
            }
        }

        /// <summary>屏幕坐标（y 向下）→ canvas 中心锚点子物体的 anchoredPosition（y 向上）。缩放恒为 1 时像素 1:1。</summary>
        internal static Vector2 ScreenToCanvas(float screenX, float screenY)
        {
            return new Vector2(screenX - Screen.width * 0.5f, Screen.height * 0.5f - screenY);
        }

        /// <summary>字形探针：真栅格化一个字符并回读（比 HasCharacter 更强——字体引擎 Face 加载失败时两者都为 False，能拦住“字体对象存在但一个字形都出不来”的死字体）。needCjk=false 时只测 'A'（内置字体无中文但英文可读，仍算可用）。</summary>
        private static bool GlyphsOk(Font f, bool needCjk)
        {
            try
            {
                if (f == null) return false;
                CharacterInfo ci;
                f.RequestCharactersInTexture("A", 15, FontStyle.Normal);
                if (!f.GetCharacterInfo('A', out ci, 15)) return false;
                if (!f.HasCharacter('A')) return false;
                if (needCjk)
                {
                    f.RequestCharactersInTexture("妙", 15, FontStyle.Normal);
                    if (!f.GetCharacterInfo('妙', out ci, 15)) return false;
                    if (!f.HasCharacter('妙')) return false;
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>三层降级创建共享字体：层1 OS 字体名（Unity 名字解析是已知薄弱点）→ 层2 OS 字体文件路径 new Font(path) → 层3 Unity 内置字体（LegacyRuntime.ttf / Arial.ttf，无中文但保底英文）。全灭时枚举系统字体表写日志帮助诊断。</summary>
        private static void EnsureFont()
        {
            if (_font != null) return;
            // 层1：OS 字体名（雅黑族——中文界面历史上一直走这层，正常环境最优）
            // 4.2.72：候选 Font 提到 try 外，探针失败 / 抛异常两条路径都要销毁它
            //（原来失败就只把局部变量丢掉 → Font + 已请求的字形纹理一直泄漏，重试越多次漏越多）
            Font f1 = null;
            try
            {
                f1 = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "SimSun", "Arial" }, 15);
                if (f1 != null && GlyphsOk(f1, true))
                {
                    _font = f1;
                    BlueprintOffsetPlugin.LogToolbox("[UGUI] 字体就绪: 层1 OS字体名（雅黑族，中英文 OK）");
                    return;
                }
                BlueprintOffsetPlugin.LogToolbox("[UGUI] 层1 OS字体名字形探针失败，降级 OS 字体路径");
            }
            catch (Exception ex) { BlueprintOffsetPlugin.LogToolbox("[UGUI] 层1 OS字体名异常：" + ex.Message); }
            if (f1 != null && !ReferenceEquals(f1, _font)) UnityEngine.Object.Destroy(f1);   // 4.2.72：已赋给 _font 的不销毁
            // 层2：OS 字体文件路径（绕过 FontEngine 按名字解析：msyh=微软雅黑 simhei=黑体 simsun=宋体）
            Font f2 = null;   // 4.2.72：同上，层2 候选也要在失败分支销毁
            try
            {
                string[] paths = Font.GetPathsToOSFonts();
                if (paths != null && paths.Length > 0)
                {
                    string pick = null;
                    string[] prefs = { "msyh", "simhei", "simsun", "arial" };
                    for (int p = 0; p < prefs.Length && pick == null; p++)
                        for (int i = 0; i < paths.Length; i++)
                        {
                            string pl = paths[i] != null ? paths[i].ToLowerInvariant() : null;
                            if (pl != null && pl.Contains(prefs[p])) { pick = paths[i]; break; }
                        }
                    if (pick == null) pick = paths[0];
                    f2 = new Font(pick);
                    if (f2 != null && GlyphsOk(f2, true))
                    {
                        _font = f2;
                        BlueprintOffsetPlugin.LogToolbox("[UGUI] 字体就绪: 层2 OS字体路径 " + pick);
                        return;
                    }
                }
                BlueprintOffsetPlugin.LogToolbox("[UGUI] 层2 OS字体路径字形探针失败，降级内置字体");
            }
            catch (Exception ex) { BlueprintOffsetPlugin.LogToolbox("[UGUI] 层2 OS字体路径异常：" + ex.Message); }
            if (f2 != null && !ReferenceEquals(f2, _font)) UnityEngine.Object.Destroy(f2);   // 4.2.72：已赋给 _font 的不销毁
            // 层3：Unity 内置（2022 起叫 LegacyRuntime.ttf；老版本叫 Arial.ttf）——共享内置资源，永不可销毁
            try
            {
                Font f = null;
                try { f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch (Exception) { f = null; }
                if (f == null) { try { f = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch (Exception) { f = null; } }
                if (f != null && GlyphsOk(f, false))
                {
                    _font = f;
                    BlueprintOffsetPlugin.LogToolbox("[UGUI] 字体就绪: 层3 内置字体（无中文字形，系统字体全灭时的保底）");
                    return;
                }
                BlueprintOffsetPlugin.LogToolbox("[UGUI] 层3 内置字体字形探针失败");
            }
            catch (Exception ex) { BlueprintOffsetPlugin.LogToolbox("[UGUI] 层3 内置字体异常：" + ex.Message); }
            try
            {
                string[] names = Font.GetOSInstalledFontNames();
                int n = names != null ? Mathf.Min(names.Length, 12) : 0;
                System.Text.StringBuilder sb = new System.Text.StringBuilder("[UGUI] 三层字体全部失败！系统字体表前 12 个: ");
                for (int i = 0; i < n; i++) sb.Append(names[i]).Append("; ");
                BlueprintOffsetPlugin.LogToolbox(sb.ToString());
            }
            catch (Exception) { }
            _font = null;
        }

        // 4.2.72：字体创建的统一入口——所有外部（每帧 Tick / 逐帧 EnsureCanvas / SharedFont）都走这里，
        // 这样“字体全灭”时既不会逐帧重跑一轮三层降级，也不会重复刷日志。
        private static bool TryCreateFont()
        {
            if (_fontFailWait > 0) return false;   // 退避期：直接放弃本次（不建对象、不写日志）
            EnsureFont();
            if (_font != null) { _fontAttempts = 0; _fontFailWait = 0; return true; }   // 成功清零
            MarkFontAttemptFailed();
            return false;
        }

        /// <summary>记一次字体创建失败：前 5 次仍按 60 帧（约 2s）重试，之后降到每 1800 帧（约 30s）一次。</summary>
        private static void MarkFontAttemptFailed()
        {
            _fontAttempts++;
            if (_fontAttempts < 5) return;
            _fontFailWait = 1800;   // 每拍扣 60 帧 → 约 30s 后再试一次
            if (_fontAttempts == 5)
                BlueprintOffsetPlugin.LogToolboxWarning("[UGUI] 字体连续 5 次创建失败，重试间隔降到约 30 秒（仍会自愈，用户中途装好字体会自动恢复）");
        }

        /// <summary>不需要 Canvas 的场景拿共享字体（IMGUI 样式等）：保证字体已创建（可能为 null，调用方自行兜底）。</summary>
        internal static Font SharedFont()
        {
            if (_font == null) TryCreateFont();   // 4.2.72：走统一入口（含失败退避），防每帧重试刷日志
            return _font;
        }

        /// <summary>字体被重建后的回调（其它界面把自己的 Text/样式重挂新字体）。重复注册安全。</summary>
        internal static void OnFontRebuilt(Action cb)
        {
            if (cb != null && !_fontRebuiltCbs.Contains(cb)) _fontRebuiltCbs.Add(cb);
        }

        private static void RaiseFontRebuilt()
        {
            for (int i = 0; i < _fontRebuiltCbs.Count; i++)
            {
                try { _fontRebuiltCbs[i](); }
                catch (Exception ex)
                {
                    // 4.2.72：原来是空 catch——回调里把窗口建崩了也完全无痕，界面静默空白/停在旧文本上查不出来。
                    // 补日志并去抖（最多 3 条）：字体全灭时 _font==null 分支每 60 帧广播一次，不去抖会刷屏。
                    if (_fontCbErrReports >= 3) continue;
                    _fontCbErrReports++;
                    BlueprintOffsetPlugin.LogToolboxWarning(
                        "[UGUI] 字体重建回调异常 " + i + "：" + ex.GetType().Name + " " + ex.Message);
                }
            }
        }

        /// <summary>强制重建共享字体，并把新字体重挂到共享 Canvas 下所有 Text（含已建窗口），再广播给各界面回调。</summary>
        internal static void RebuildFontAndTexts()
        {
            _font = null;
            EnsureFont();
            ReassignAllTexts();
            RaiseFontRebuilt();
        }

        /// <summary>把当前共享字体重挂到共享 Canvas 下全部 Text（UGUI 换字体后必须显式重挂，不会自动跟随）。</summary>
        private static void ReassignAllTexts()
        {
            if (_canvasRoot == null || _font == null) return;
            try
            {
                Text[] ts = _canvasRoot.GetComponentsInChildren<Text>(true);
                for (int i = 0; i < ts.Length; i++) ts[i].font = _font;
            }
            catch (Exception ex) { BlueprintOffsetPlugin.LogToolbox("[UGUI] 重挂字体失败：" + ex.Message); }
        }
    }
}
