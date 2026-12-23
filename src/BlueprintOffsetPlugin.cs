using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;   // UGUI 渲染层（Text/Image/Toggle/InputField/Button）——主窗口 UGUI region 需要

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 戴森球计划 蓝图工具（作者：妙妙在路上）。
    ///
    /// 功能：
    ///   1. 从游戏内剪贴板读取蓝图代码；
    ///   2. 坐标偏移：X / Y / Z 正负偏移，精确到小数点后 4 位，可反复累加；
    ///   3. 垂直叠加：按“叠加层数 + 每层间隔”沿 Z 轴复制多层，自动检查 15000 建筑上限；
    ///   4. 线性变换：三轴缩放 + 绕竖直轴旋转；
    ///   5. 所有处理只改内存，必须手动点击“写回剪贴板”才覆盖剪贴板。
    ///
    /// 配置文件位置说明（重要）：
    ///   r2modman 的 “Config editor” 只会扫描 BepInEx/plugins/&lt;模组目录&gt;/ 下的配置文件
    ///   （它支持的扩展名是 .cfg/.txt/.json/.yml/.yaml/.ini），不会扫描 BepInEx/config/。
    ///   所以本模组把配置文件放在自己的插件目录里，这样玩家才能在 r2modman 里直接改快捷键。
    /// </summary>
    [BepInPlugin(GUID, NAME, VERSION)]
    public class BlueprintOffsetPlugin : BaseUnityPlugin
    {
        public const string GUID = "dsp.blueprintoffset";
        public const string NAME = "DSPBlueprintOffset";
        public const string VERSION = "4.7.6";

        /// <summary>模组作者（显示在窗口顶部的署名行里）。</summary>
        public const string AUTHOR = "妙妙在路上";

        /// <summary>「应用」按钮统一绿色（快捷键页每行的应用、复制上限的应用、传送带定高的应用）。</summary>
        internal static readonly Color ApplyGreen = new Color(0.41f, 0.75f, 0.47f);

        /// <summary>
        /// 顶部署名行：模组作者 + 抖音号，两段之间用空格拉开距离。
        /// IMGUI 的 Label 不合并连续空格、会原样渲染，所以直接写字面空格即可。
        /// </summary>
        private const string AuthorLine = "模组作者：妙妙在路上      抖音@妙妙在路上";

        /// <summary>游戏原版单张蓝图建筑数上限。</summary>
        private const int MaxBlueprintBuildings = 15000;

        private const int WindowId = 0x4250; // 任意固定值，避免与其它窗口冲突

        private const string HotkeySection = "Hotkey/快捷键";
        private const string HotkeyKey = "快捷键";
        internal const string UiSection = "UI/界面";
        private const string DefaultHotkey = "LeftAlt + Alpha5";

        // ---------------- 界面尺寸 ----------------
        // 窗口按下面的“基准尺寸”排版，再整体乘上“界面缩放”，所以改缩放不会打乱版式。
        private const float BaseWindowWidth = 480f;
        private const float DefaultWindowHeight = 1168f; // 默认高度：在原始 1000 基础上加长 7 格（1 格 ≈ 24 像素），容纳纬度输入与快捷键设置等新增 UI
        private const float MinWindowHeight = 420f;
        private const float MaxWindowHeight = 1600f;
        private const float FieldWidth = 250f;   // 输入框锁定宽度（基准单位）
        private const float MinUiScale = 0.6f;
        private const float MaxUiScale = 2.0f;

        // ---------------- 配置 ----------------
        private ConfigFile _pluginConfig;   // 放在插件目录里的配置文件（r2modman 可编辑）
        private ConfigEntry<string> _hotkeyEntry;
        private ConfigEntry<float> _uiScaleEntry;
        private ConfigEntry<float> _uiHeightEntry;
        private ConfigEntry<bool> _allowResizeEntry;
        private string _configPath = "";
        /// <summary>主配置文件路径（BepInEx/config/DSPBlueprintOffset.cfg）：宠物测试钩子等透出用。</summary>
        internal string ConfigPath { get { return _configPath; } }

        // ---------------- 快捷键 ----------------
        private KeyCode _mainKey = KeyCode.Alpha5;
        private KeyCode[] _modifierKeys = new KeyCode[] { KeyCode.LeftAlt };
        private string _hotkeyText = DefaultHotkey;

        // ---------------- 界面状态 ----------------
        internal bool _showWindow;   // 3.6.23：internal——OrbitCalcUI.Update 判断主窗口是否可见（扫描分帧门控）
        private Rect _winRect = new Rect(120f, 70f, BaseWindowWidth, DefaultWindowHeight);
        private Vector2 _scroll;
        private string _status = "";   // 结果提示（空闲为空：界面上不显示任何提示行）
        internal int _uiTab;           // 窗口页签：0 = 蓝图工具，1 = 戴森球设置，2 = 快捷键修改（internal 同上）

        /// <summary>页签名（按游戏语言返回中/英文）。</summary>
        private static string[] _tabNamesCache;               // 名称数组缓存（按语言重建）：属性每事件调用，避免每次 new
        private static int _tabNamesLang = -1;
        private static string[] TabNames
        {
            get
            {
                int lang = L10n.IsChinese ? 1 : 0;
                if (_tabNamesCache == null || _tabNamesLang != lang)
                {
                    _tabNamesCache = lang == 1
                        ? new string[] { "偏移工具", "戴森球设置", "快捷键和功能开关" }
                        : new string[] { "Tools", "Dyson Sphere", "Hotkeys & Toggles" };
                    _tabNamesLang = lang;
                }
                return _tabNamesCache;
            }
        }

        /// <summary>作者行（按游戏语言返回中/英文）。</summary>
        private static string AuthorLineText
        {
            get
            {
                return L10n.IsChinese
                    ? "模组作者：妙妙在路上      抖音@妙妙在路上"
                    : "Author: MiaoMiaoOnTheRoad   Douyin@MiaoMiaoOnTheRoad";
            }
        }
        private float _uiScale = 1f;                          // 实际生效的缩放（已做安全收敛）
        private float _fitScale = 1f;                         // 分辨率驱动缩放：= 屏幕可用高度 ÷ 内容基准高度（0.45~1.6，分辨率越高内容越大）
        private readonly float[] _tabBaseH = new float[] { 0f, 0f, 0f }; // 每个页签实测的基准内容高度（首次显示前用 0 = 未测量，回退配置值）

        /// <summary>内容生效缩放 = 用户设置的界面缩放 × 自适应缩放（字体/按钮/间距/实测内容高度都用它）。</summary>
        private float EffScale
        {
            get { return _uiScale * _fitScale; }
        }

        /// <summary>外框缩放 = 内容生效缩放（窗口大小与标题栏同源，尺寸固定不随内容抖动）。</summary>
        private float FrameScale
        {
            get { return _uiScale * _fitScale; }
        }
        private float _uiHeight = DefaultWindowHeight;        // 实际生效的基准高度
        private bool _allowResize;                            // 是否允许拖动窗口右下角改变大小
        private GUIStyle _windowStyle;                        // 按缩放调整过标题字号的窗口样式（在 OnGUI 里创建）
        private GUIStyle _noScrollbarStyle;                   // 宽高为 0 的样式：传入滚动视图后滚动条不再显示
        private RectOffset _skinBoxPadCompact;                // 皮肤压紧内边距（缓存，避免每个 GUI 事件分配）
        private RectOffset _skinLabelMarginCompact;           // label 压紧外边距（缓存）
        private RectOffset _skinMarginCompact;                // box/button/textField 压紧外边距（缓存）
        private RectOffset _skinBoxPadBackup;                 // box.padding 原值备份（值恒定：每帧 finally 还原）
        private RectOffset _skinLabelMarginBackup;            // label.margin 原值备份
        private RectOffset _skinBoxMarginBackup;              // box.margin 原值备份
        private RectOffset _skinBtnMarginBackup;              // button.margin 原值备份
        private RectOffset _skinFieldMarginBackup;            // textField.margin 原值备份
        private float _styleScale = -1f;                      // 界面样式是按哪个缩放建的（缩放变了才重建）
        private float _measuredContent;                       // Layout 阶段量到的内容高度（基准单位），用于自动撑高窗口
        private float _titleHeight;
        private string _title;                                // 窗口标题（缓存，避免每次 OnGUI 事件拼接字符串）
        private string _titleEn;                              // 窗口标题（英文缓存）
        private bool _stylesReady;                            // 样式是否已构建（skin 为空时也不再每帧重建）
        private GUIStyle _toggleWrapStyle;                    // 自动换行的勾选框样式（快捷键修改页长文本说明）
        private int _baseFontLabel = 14, _baseFontBox = 14, _baseFontBtn = 14, _baseFontField = 14;                           // 标题栏高度（未缩放像素），用于缩放时的内容起点补偿
        private string _offsetSummary = DSPBlueprintOffset.L10n.T("已偏移 0 次，累计净偏移：(0.0000, 0.0000, 0.0000)", "Applied 0 times, net offset: (0.0000, 0.0000, 0.0000)");
        private float _nextClampTime;                         // 窗口尺寸收敛的时间节流

        // 复用的排版参数：避免每帧分配新的 GUILayoutOption（性能）
        private static readonly GUILayoutOption[] NoOpt = Array.Empty<GUILayoutOption>();
        private GUILayoutOption[] _optH26, _optH30, _optW150H24, _optW100H24, _optW48H24, _optW90, _optWField;
        private GUILayoutOption[] _optWLabel32, _optWField92, _optWLabel64, _optWField120, _optWLabel130, _optWLabelWide;
        private GUILayoutOption[] _optW456H188, _optW456H26;   // 农场页：缩略图 456×188、模式按钮 456×26（随界面缩放）

        // 农场页（页签 3）的事件期缓存：IMGUI 每次事件（重绘 + 每帧多次 Layout/Repaint）都会重走
        // OnGUI，旧实现在这里 new GUIStyle + new string[4] + new Color[4]，滚轮/鼠标移动一次就
        // 产生 4 个 L10n.T 拼接串 + 一套 GUIStyle，是主窗口最大的常驻 GC 源之一（4.2.72）。
        private static GUIStyle _farmWarnStyle;
        private static int _farmWarnStyleKey = -1;
        private static string[] _farmLabels;
        private static bool _farmLabelsZh = true;
        private static readonly Color[] FarmModeColors =
        {
            new Color(0.55f, 0.55f, 0.60f), new Color(0.34f, 0.60f, 0.85f),
            new Color(0.41f, 0.75f, 0.47f), new Color(0.85f, 0.62f, 0.38f)
        };

        // 戴森球页「层」选择网格的文案缓存（4.2.72）：层数 + 占用位图变化才重建
        private static string[] _orbitLayerNames;
        private static int _orbitLayerMax = -1;
        private static float _gammaRateSlider;          // m07572：射线角度倍率 IMGUI 滑块值（1~30）
        private static bool _gammaRateSliderInit;       // 开窗懒初始化：跟随 cfg
        private static uint _orbitLayerMask;

        // UGUI 复用的 Sprite 包装（4.2.72）：底图归 UguiKit 纹理缓存 / AutoFogPenFeature 缩略图缓存，
        // 这里只持有 Sprite 包装并在 OnDestroy 一次性销毁，避免每次重建窗口都漏一批 Sprite。
        private static UnityEngine.Sprite _ugPillSpr;
        private static UnityEngine.Sprite[] _ugThumbSprs;

        // ---------------- 蓝图状态 ----------------
        private BlueprintData _bp;          // 当前工作蓝图（已带处理结果）
        private BlueprintData _bpOriginal;  // 读取时的原始快照，用于“还原”
        private string _bpDesc = DSPBlueprintOffset.L10n.T("(未载入蓝图)", "(no blueprint loaded)");
        private int _appliedSteps;          // 已点击“应用偏移”的次数
        private float _sumX, _sumY, _sumZ;  // 累计净偏移

        // ---------------- 输入框 ----------------
        private string _ox = "0.0";
        private string _oy = "0.0";
        private string _oz = "0.0";
        private string _layers = "2";
        private string _layerHeight = "10.0000";
        private string _sx = "1.0";
        private string _sy = "1.0";
        private string _sz = "1.0";
        private string _rotDeg = "0";
        private int _anchorMode;                              // Y 缩放/旋转的固定点：0=包围盒中心，1=左侧中点，2=右侧中点，3=原点，4..7=四角
        private int _xAnchorMode;                             // X 缩放的固定点：0=最左边(默认)，1=中心，2=最右边
        private int _rotateSense;                             // 坐标旋转方向：0=逆时针(默认)，1=顺时针
        private int _targetShare = -1;                        // 整行自动变换选中的目标占地档位：-1=未选，0..4=TargetShareNames 下标（IL 恢复）
        private bool _autoAnchorRight;                        // 自动变换锚点：false = 整图最西边缘（默认），true = 整图最东边缘（所有阶梯共用同一锚点）
        private static readonly string[] AutoAnchorNames = { "最左锚点", "最右锚点" };

        private string _autoStepText = "5";                   // 自动变换：阶梯行数（每 N 行一个阶梯，默认 5）

        private string _autoCalibText = "-0.3";               // 自动变换：占地微调（格，默认 -0.3 = 结果比表算值小 0.3；正 = 更大、负 = 更小；纬度自动部分已内置：0°→1.8、28.8°→1.7）

        /// <summary>整行自动变换的目标档位显示名（IL 恢复；按游戏语言中/英文，数组按语言缓存）。</summary>
        private static string[] _targetShareNamesCache;
        private static int _targetShareNamesLang = -1;
        private static string[] TargetShareNames
        {
            get
            {
                int lang = L10n.IsChinese ? 1 : 0;
                if (_targetShareNamesCache == null || _targetShareNamesLang != lang)
                {
                    _targetShareNamesCache = lang == 1
                        ? new string[] { "1/50 球", "1/40 球", "1/20 球", "1/10 球", "1/8 球" }
                        : new string[] { "1/50 sphere", "1/40 sphere", "1/20 sphere", "1/10 sphere", "1/8 sphere" };
                    _targetShareNamesLang = lang;
                }
                return _targetShareNamesCache;
            }
        }

        /// <summary>整行自动变换各档位对应的 1/N 球分母（IL 恢复）。</summary>
        private static readonly int[] TargetShareDenoms = new int[] { 50, 40, 20, 10, 8 };

        private int _yawFollow;                               // 朝向是否跟随坐标同向：0=同向(默认)，1=反向
        /// <summary>旋转方向 × 建筑朝向 的四种组合（下标 = _rotateSense*2 + _yawFollow；按游戏语言中/英文，数组按语言缓存）。</summary>
        private static string[] _rotateComboNamesCache;
        private static int _rotateComboNamesLang = -1;
        private static string[] RotateComboNames
        {
            get
            {
                int lang = L10n.IsChinese ? 1 : 0;
                if (_rotateComboNamesCache == null || _rotateComboNamesLang != lang)
                {
                    _rotateComboNamesCache = lang == 1
                        ? new string[] { "逆时针 · 朝向同向", "逆时针 · 朝向反向", "顺时针 · 朝向同向", "顺时针 · 朝向反向" }
                        : new string[] { "CCW · facing same", "CCW · facing opposite", "CW · facing same", "CW · facing opposite" };
                    _rotateComboNamesLang = lang;
                }
                return _rotateComboNamesCache;
            }
        }

        /// <summary>X 缩放基准点选项（顺序与 PickXAnchor 的 mode 对应；按游戏语言中/英文，数组按语言缓存）。</summary>
        private static string[] _xAnchorNamesCache;
        private static int _xAnchorNamesLang = -1;
        private static string[] XAnchorNames
        {
            get
            {
                int lang = L10n.IsChinese ? 1 : 0;
                if (_xAnchorNamesCache == null || _xAnchorNamesLang != lang)
                {
                    _xAnchorNamesCache = lang == 1
                        ? new string[] { "往西收敛（左）", "往中间收敛", "往东收敛（右）" }
                        : new string[] { "Converge west (left)", "Converge to middle", "Converge east (right)" };
                    _xAnchorNamesLang = lang;
                }
                return _xAnchorNamesCache;
            }
        }
        private string _lastBoundsText = LastBoundsPlaceholder;

        /// <summary>基准点选项（顺序与 PickAnchor 的 mode 对应；按游戏语言中/英文，数组按语言缓存）。</summary>
        private static string[] _anchorNamesCache;
        private static int _anchorNamesLang = -1;
        private static string[] AnchorNames
        {
            get
            {
                int lang = L10n.IsChinese ? 1 : 0;
                if (_anchorNamesCache == null || _anchorNamesLang != lang)
                {
                    _anchorNamesCache = lang == 1
                        ? new string[] { "包围盒中心", "左侧中点", "右侧中点", "原点", "左下角", "左上角", "右下角", "右上角" }
                        : new string[] { "Bounds center", "Left midpoint", "Right midpoint", "Origin", "Bottom-left", "Top-left", "Bottom-right", "Top-right" };
                    _anchorNamesLang = lang;
                }
                return _anchorNamesCache;
            }
        }

        /// <summary>包围盒提示初值（按游戏语言中/英文）。</summary>
        private static string LastBoundsPlaceholder
        {
            get { return L10n.T("(尚未变换：这里会显示包围盒与基准点)", "(no transform yet: bounds & anchors show here)"); }
        }

        private void Awake()
        {
            try
            {
                _pluginConfig = CreatePluginConfig(out _configPath);

                // 日志开关（默认关）：正式版默认不写任何 Info/Warning 日志，LogOutput.log 保持干净；
                // 排障时在 cfg 把「写日志」改 true 即恢复。Error（致命失败）不受闸门影响仍会写。
                // 必须在所有启动日志之前绑定，启动期的「补丁已挂载/已加载」日志也走同一闸门。
                CfgEnableLog = _pluginConfig.Bind(
                    UiSection,
                    "写日志",
                    false,
                    "false（默认）= 工具箱不写日志（LogOutput.log 保持干净）；true = 恢复写 Info/Warning 日志（排障时打开）。");

                _hotkeyEntry = _pluginConfig.Bind(
                    HotkeySection,
                    HotkeyKey,
                    ResolveDefaultHotkey(),
                    "打开/关闭工具窗口的快捷键。格式：键名之间用 + 分隔，键名使用 UnityEngine.KeyCode 枚举名。" +
                    "修饰键与主键的书写顺序随意，例如下面两种写法等价：LeftAlt + Alpha5、Alpha5 + LeftAlt；" +
                    "也支持 None + F9（无修饰键）、F9（同上）、LeftControl + LeftShift + F8（多个修饰键）。");

                _hotkeyEntry.SettingChanged += OnHotkeyChanged;
                ParseHotkey();

                // 点击穿透防护：补在游戏 VFInput.UpdateGameStates 之后（鼠标停在窗口上时不穿透到设施）
                Instance = this;
                // 戴森球设置（轨道计算器，3.6.22 合并自 DSPOrbitCalc；3.6.23 起内嵌进主窗口页签，不再有独立小窗）：
                // 挂独立 MonoBehaviour 只为 Update() 分帧扫描步进，无快捷键
                try { gameObject.AddComponent<OrbitCalcUI>(); }
                catch (Exception ex) { LogToolboxWarning("OrbitCalcUI 挂载失败（戴森球设置页不可用）: " + ex.Message); }
                // 4.7.2：机甲猫宠物拆分为独立模组 DSPMiaoPet（工具箱保持纯净工具集，猫功能移至 miaomiaodouyin-DSPMiaoPet）
                try
                {
                    _harmony = new Harmony("dsp.blueprintoffset");
                    System.Reflection.MethodInfo mStates = AccessTools.Method(typeof(VFInput), "UpdateGameStates");
                    if (mStates != null)
                    {
                        _harmony.Patch(mStates, postfix: new HarmonyMethod(
                            AccessTools.Method(typeof(BlueprintOffsetPlugin), nameof(OnVFInputUpdateGameStates))));
                        LogToolbox("已挂载“防止点击穿透”补丁：VFInput.UpdateGameStates（鼠标停在窗口上时不穿透到设施）。");
                    }
                    else
                    {
                        LogToolboxWarning("找不到 VFInput.UpdateGameStates，点击穿透防护未启用。");
                    }
                }
                catch (Exception ex)
                {
                    LogToolboxWarning("点击穿透防护挂载失败（不影响其它功能）：" + ex.Message);
                }
                // 4.7.3：Nebula 联机守卫——修复站拆除后客户端请求 UI 同步时 Nebula 的 storage 空引用（前缀守卫，未装 Nebula 自动跳过）
                try { NebulaStationSyncGuard.Apply(_harmony); }
                catch (Exception ex) { LogToolboxWarning("NebulaStationSyncGuard 接线失败（不影响其它功能）: " + ex.Message); }
                // 4.7.4：UXAssist 联机守卫——修复客户端工厂 cargoTraffic 未就绪时 BeltSignalPatch 帧首 postfix 的空引用（前缀守卫，未装 UXAssist 自动跳过）
                try { UXAssistBeltSignalGuard.Apply(_harmony); }
                catch (Exception ex) { LogToolboxWarning("UXAssistBeltSignalGuard 接线失败（不影响其它功能）: " + ex.Message); }

                // —— 合并版新增功能：无碰撞摆放 / 隐藏建筑模型 ——
                // 独立 try：即便这一步失败也不影响其它功能，且日志会明确指出是哪一步出了问题
                try
                {
                    BuildFeatures.SaveRequested = SaveQuiet;
                    BuildFeatures.DstCompatHarmony = _harmony;   // 供 DeliverySlotsTweaks 兼容补丁延迟挂载用
                    BuildFeatures.Init(_pluginConfig);
                    BeltHeightInput.Init(_pluginConfig);
                    BpQuickOffsetUse.Init(_pluginConfig);     // 蓝图快速偏移输出（蓝图框选模式 Alt+V）
                    HideSurfaceFeature.Init(_pluginConfig);   // 星球透视 + 地下建筑清理（原独立模组 DSPHideSurface 合并）
                    UguiHost.Init(_pluginConfig);             // UGUI 渲染层总开关（UI/Mode 配置；异常自动回退 IMGUI）
                    BeltGrabFeature.Init(_pluginConfig);      // 批量拿取传送带货物（Shift+Ctrl+左键，含上游）
                    GiantMinerPlacerFeature.Init(_pluginConfig); // 大矿机全球自动摆放（原独立模组 DSPGiantMinerPlacer 合并，Ctrl+Shift+T）
                    OilBlueprintPlacerFeature.Init(_pluginConfig); // 油井自动摆放（内嵌「14k双出口抽油 小塔」蓝图，筛选窗口「油井」入口）
                    GasCollectorPlacerFeature.Init(_pluginConfig); // 气态采集站全球自动摆放（原独立模组 DSPGasCollectorPlacer 1.0.0 合并；无快捷键，控件并入快捷键设置页）
                    FilterDemolishFeature.Init(_pluginConfig);   // 筛选删除（原独立模组 FilterDemolish 合并，拆除模式漏斗按钮）
                    AutoResearchQueueFeature.Init(_pluginConfig); // 自动研究队列（重制版 DSPAutoResearchQueue 1.0.0 合并，Ctrl+Shift+H，取代旧 AutoTechQueueFeature）
                    CosmicMsgGuideFeature.Init(_pluginConfig); // 宇宙讯息功能（冷却立即完成/星图常亮/全部标记已找到）
                    AutoFogPenFeature.Init(_pluginConfig);    // 自动圈养黑雾（原独立模组 AutoFogPen 1.1.6 合并，Ctrl+Shift+Y 一键圈养阵）
                    InvincibleFeature.Init(_pluginConfig);    // 无敌开关（机甲无敌 + 玩家建筑无敌，仅 UI 开关）
            AutoRouteFeature.Init(_pluginConfig);     // 自动航路（原独立模组 DSPAutoRoute 合并，第 5 页签；无快捷键，见下方补丁挂载）
            PetFeature.Init(_pluginConfig, Logger);   // 宠物系统（原独立模组 DSPMiaoPet 1.3.8 合并，第 6 页签；无独立浮窗/F8 热键，检测到独立版整体休眠让位）
                    if (_harmony != null)
                    {
                        try
                        {
                            _harmony.PatchAll(typeof(CosmicMsgGuideFeature.Patch_StarmapAlwaysShow));
                            LogToolbox("宇宙讯息引导：星图常亮补丁已挂载（DoodadManager.IsDoodadObjVisibleInStarmap 后置放行，仅 cosmicMsgProtoId>0 且引导完成后生效，cfg 可关）。");
                        }
                        catch (Exception exCmg)
                        {
                            LogToolboxWarning("宇宙讯息引导：星图常亮补丁挂载失败：" + exCmg);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(InvincibleFeature.Patch_Invincible));
                            LogToolbox("无敌开关：建筑无敌补丁已挂载（SkillSystem 四入口前置，仅拦 Entity 目标；机甲无敌走原生 invincibleTicks 无补丁）。");
                        }
                        catch (Exception exInv)
                        {
                            LogToolboxWarning("无敌开关：建筑无敌补丁挂载失败：" + exInv);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_TickSkillNreGuard));
                            LogToolbox("原版崩溃修复：TickSkillLogic 判空补丁已挂载（IL_1992 空引用，原 DSPFixTickSkillNRE 0.1.1 并入）。");
                        }
                        catch (Exception exTsk)
                        {
                            LogToolboxWarning("原版崩溃修复：TickSkillLogic 判空补丁挂载失败：" + exTsk);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_CalculateDamageIncomingNreGuard));
                            LogToolbox("原版崩溃修复：CalculateDamageIncoming 判空补丁已挂载（IL_00FA 地面基地空引用，等离子攻击路径）。");
                        }
                        catch (Exception exCdi)
                        {
                            LogToolboxWarning("原版崩溃修复：CalculateDamageIncoming 判空补丁挂载失败：" + exCdi);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_RunBehaviorDefenseGroundBoundsGuard));
                            LogToolbox("联机崩溃兜底：RunBehavior_Defense_Ground 弹丸池越界守卫已挂载（Nebula 地面敌人战斗第一帧索引越界，索引合法时恒不触发）。");
                        }
                        catch (Exception exRbd)
                        {
                            LogToolboxWarning("联机崩溃兜底：RunBehavior_Defense_Ground 越界守卫挂载失败：" + exRbd);
                        }
                        try
                        {
                            GammaAngleRateFeature.Init(_pluginConfig);   // 射线接收角度倍率（cfg 先绑好，UI/补丁随时可读）
                            _harmony.PatchAll(typeof(Patch_GammaAngleRate));
                            LogToolbox("射线接收角度倍率补丁已挂载（斜率 6→6×倍率，默认 1=原版）。");
                        }
                        catch (Exception exGamma)
                        {
                            LogToolboxWarning("射线接收角度倍率补丁挂载失败：" + exGamma);
                        }
                    }
                    DispenserNreShield.TryInstall(_harmony, _pluginConfig);   // 补货器空引用护盾（SampleAndHoldSim×Nebula 组合兜底，3.6.19）
                    NebulaWreckageRespawnShield.TryInstall(_harmony, _pluginConfig);   // Nebula 死亡重生空引用护盾（Nebula 0.9.x 重生 prefix 不判空兜底，3.6.20）
                    LogToolbox("BuildFeatures：配置绑定完成（无碰撞摆放快捷键=" + BuildFeatures.GetHotkeyText(0) +
                                   "，隐藏建筑模型快捷键=" + BuildFeatures.GetHotkeyText(1) + "）。");
                    if (_harmony != null)
                    {
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_BuildFeatureNoCollide));
                            LogToolbox("BuildFeatures：无碰撞摆放补丁已挂载（5 个建造工具的 CheckBuildConditions 后置；2.20.1 起蓝图粘贴不再前置短路，物流运输站相隔太近判定保留）。");
                        }
                        catch (Exception ex1)
                        {
                            LogToolboxWarning("BuildFeatures：无碰撞摆放补丁挂载失败：" + ex1);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_BuildFeatureHideBuildings));
                            LogToolbox("BuildFeatures：隐藏建筑模型补丁已挂载（ObjectRenderer/InserterRenderer/LabRenderer/DynamicRenderer/VegeRenderer Render 前置）。");
                        }
                        catch (Exception exHide)
                        {
                            LogToolboxWarning("BuildFeatures：隐藏建筑模型补丁挂载失败：" + exHide);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_HideBuildingsUnpickable));
                            LogToolbox("BuildFeatures：隐藏对象不可选定补丁已挂载（RaycastLogic.GameTick 转译器，隐藏的建筑/爪子不再被拾取）。");
                        }
                        catch (Exception exUnpick)
                        {
                            LogToolboxWarning("BuildFeatures：隐藏对象不可选定补丁挂载失败：" + exUnpick);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_BeltKeepHeight));
                            LogToolbox("BuildFeatures：保持传送带高度补丁已挂载（BuildTool_Path.DeterminePreviews 后置）。");
                        }
                        catch (Exception ex3)
                        {
                            LogToolboxWarning("BuildFeatures：保持传送带高度补丁挂载失败：" + ex3);
                        }

                        try
                        {
                            _harmony.PatchAll(typeof(Patch_BeltHeightAltitude));
                            _harmony.PatchAll(typeof(Patch_BeltHeightEscGuard));
                            LogToolbox("BuildFeatures：传送带定高补丁已挂载（BuildTool_Path.DeterminePreviews 后置 + EscLogic 前置）。");
                        }
                        catch (Exception exBH)
                        {
                            LogToolboxWarning("BuildFeatures：传送带定高补丁挂载失败：" + exBH);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_InserterAdvance));
                            LogToolbox("BuildFeatures：分拣器伸入补丁已挂载（BuildTool_Inserter.DeterminePreviews 后置；连接建筑时按住快捷键使爪子整体向建筑滑入）。");
                        }
                        catch (Exception exIB2)
                        {
                            LogToolboxWarning("BuildFeatures：分拣器伸入补丁挂载失败：" + exIB2);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_InserterPasteFix));
                            LogToolbox("BuildFeatures：分拣器蓝图粘贴修正补丁已挂载（双端缩进的分拣器粘贴被判“太近”时，两端还原到匹配端口槽位）。");
                        }
                        catch (Exception exIPF)
                        {
                            LogToolboxWarning("BuildFeatures：分拣器蓝图粘贴修正补丁挂载失败：" + exIPF);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_InstantBuildGameTick));
                            _harmony.PatchAll(typeof(Patch_InstantBuildCreatePrebuilds));
                            _harmony.PatchAll(typeof(Patch_InstantBuildFactoryLoaded));
                            _harmony.PatchAll(typeof(Patch_InstantBuildCargoAlterBelt));
                            _harmony.PatchAll(typeof(Patch_InstantBuildCargoAlterPath));
                            _harmony.PatchAll(typeof(Patch_InstantBuildCargoRefreshUV));
                            _harmony.PatchAll(typeof(Patch_InstantBuildCargoRefreshBatches));
                            LogToolbox("BuildFeatures：建造秒完成补丁已挂载（GameTick 前置分片扫描 + CreatePrebuilds/NotifyFactoryLoaded 后置 + CargoTraffic 渲染合批）。");
                        }
                        catch (Exception exIBF)
                        {
                            LogToolboxWarning("BuildFeatures：建造秒完成补丁挂载失败：" + exIBF);
                        }
                        try
                        {
                            VeinBurierFeature.Mount(_harmony);
                        }
                        catch (Exception exVein)
                        {
                            LogToolboxWarning("BuildFeatures：一键填埋矿脉挂载失败（不影响其它功能）：" + exVein);
                        }
                        try
                        {
                            // 自动航路：两条补丁（GameTick 后缀驱动配发 + DetermineFramingDispatchTime 前缀控轮询倍率）。
                            // 同时装了独立版 DSPAutoRoute 就让位（AutoRouteFeature.StandalonePresent），避免两份逻辑各自增删航路。
                            if (!AutoRouteFeature.StandalonePresent) AutoRoutePatches.Attach(_harmony);
                        }
                        catch (Exception exAR)
                        {
                            LogToolboxWarning("自动航路：补丁挂载失败（不影响其它功能）：" + exAR);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_BuilderMode));
                            _harmony.PatchAll(typeof(Patch_BuilderModeBuildBarCount));
                            _harmony.PatchAll(typeof(Patch_BuilderModeItemCount));
                            _harmony.PatchAll(typeof(Patch_BuilderModeItemCountInc));
                            _harmony.PatchAll(typeof(Patch_BuilderModePpuItemCount));
                            _harmony.PatchAll(typeof(Patch_BuilderModeTakeTailItems));
                            _harmony.PatchAll(typeof(Patch_BuilderModeTakeItem));
                            _harmony.PatchAll(typeof(Patch_BuilderModeNoItemCheck));
                            // 注：1.7.23 起不再挂载 Patch_HideHoverOutline（悬停虚影抑制）——
                            // 该补丁会连悬停轮廓一起抑制，导致被隐藏的建筑完全无法选定；
                            // 现在隐藏模型后悬停仍显示白色轮廓，可正常选中、打开与拆除。
                            LogToolbox("BuildFeatures：建造师模式补丁已挂载（UseHandItems 免扣修正 + 背包数量接管(两重载) + 合并背包查询接管 + 玩家背包免拿 TakeTailItems/TakeItem + 摆放预览材料位清除(tmpPackage) + 建造栏数量 UI 覆盖）。DeliverySlotsTweaks 兼容补丁由 BuildFeatures 延迟挂载。");
                        }
                        catch (Exception ex4)
                        {
                            LogToolboxWarning("BuildFeatures：建造类补丁挂载失败：" + ex4);
                        }
                        try
                        {
                            _harmony.PatchAll(typeof(Patch_VegeRendererAddInstGuard));
                            LogToolbox("BuildFeatures：VegeRenderer.AddInst 防护补丁已挂载（activeFactory 为空时跳过，修复联机地形还原 NRE）。");
                        }
                        catch (Exception ex5)
                        {
                            LogToolboxWarning("BuildFeatures：VegeRenderer.AddInst 防护补丁挂载失败：" + ex5);
                        }
                        try
                        {
                            if (!HideSurfaceFeature.Asleep)
                            {
                                _harmony.PatchAll(typeof(HideSurfaceFeature.Patch_HideSurfaceXray));
                                LogToolbox("HideSurfaceFeature：星球透视拾取射线补丁已挂载（透视时 RaycastLogic.GameTick 射线 480 → 6000）。");
                            }
                            else
                            {
                                LogToolbox("HideSurfaceFeature：检测到独立版 DSPHideSurface，拾取射线补丁跳过挂载（避免双重转译）。");
                            }
                        }
                        catch (Exception exHS)
                        {
                            LogToolboxWarning("HideSurfaceFeature：星球透视拾取射线补丁挂载失败：" + exHS);
                        }
                        try
                        {
                            if (!FilterDemolishFeature.Asleep)
                            {
                                _harmony.PatchAll(typeof(FdPatches));
                                LogToolbox("FilterDemolishFeature：筛选删除补丁已挂载（UIBuildMenu._OnUpdate/UpdateUXPanel/_OnClose 三个后置——拆除模式漏斗按钮显隐 + 面板关闭收窗）。");
                            }
                            else
                            {
                                LogToolbox("FilterDemolishFeature：检测到独立版 FilterDemolish，筛选删除补丁跳过挂载（避免双重按钮/双窗口）。");
                            }
                        }
                        catch (Exception exFD)
                        {
                            LogToolboxWarning("FilterDemolishFeature：筛选删除补丁挂载失败：" + exFD);
                        }
                    }
                    else
                    {
                        LogToolboxWarning("BuildFeatures：Harmony 实例为空，两组补丁未挂载（快捷键气泡仍可用）。");
                    }
                }
                catch (Exception exBF)
                {
                    Logger.LogError("BuildFeatures：新增功能初始化失败（无碰撞摆放/隐藏建筑不可用）：" + exBF);
                }

                // —— 合并版新增功能：蓝图回归线自由摆放（原独立模组 BPTropicFree 1.4.0）——
                // 配置在 BepInEx/config/BPTropicFree.cfg（节名/键名与独立版一致，老设置自动沿用）；
                // 独立 try：即便这一步失败也不影响其它功能。
                try
                {
                    BPTropicFree.TropicFreeFeature.Init();
                    LogToolbox("TropicFree：配置绑定完成（开关快捷键=" + BPTropicFree.TropicFreeFeature.GetToggleHotkeyText() +
                                   "，当前" + (BPTropicFree.TropicFreeFeature.Enabled ? "开启" : "关闭") +
                                   "；无视回归线=" + (BPTropicFree.TropicFreeFeature.IgnoreLimits ? "开" : "关") +
                                   "，锁死蓝图大小=" + (BPTropicFree.TropicFreeFeature.UniformGrid ? "开" : "关") + "）。");
                    if (_harmony != null)
                    {
                        _harmony.PatchAll(typeof(BPTropicFree.TropicFreePatch));
                        LogToolbox("TropicFree：蓝图回归线自由摆放补丁已挂载（BlueprintUtils.SnapTropic 前置跳过吸附 +" +
                                       " RefreshBuildPreview 后置刚性重摆/放行 45~48 判定）。");
                    }
                    else
                    {
                        LogToolboxWarning("TropicFree：Harmony 实例为空，补丁未挂载（快捷键仍可用）。");
                    }
                }
                catch (Exception exTF)
                {
                    LogToolboxWarning("TropicFree：蓝图回归线自由摆放初始化失败（不影响其它功能）：" + exTF);
                }

                // 界面缩放：不用 AcceptableValueRange，避免 BepInEx 往 cfg 里写 “# Acceptable values:”
                // 那行注释（r2modman 会因此把这一项渲染成下拉框而不是可自由输入的文本框），
                // 所以范围在代码里收敛，说明写在描述里。
                _uiScaleEntry = _pluginConfig.Bind(
                    UiSection,
                    "界面缩放",
                    1f,
                    "工具窗口的整体缩放比例（1 = 原始大小，可填 0.6 ~ 2.0，超出会自动收敛到该范围内）。" +
                    "窗口大小会随它锁定，保存后即时生效。");
                _uiHeightEntry = _pluginConfig.Bind(
                    UiSection,
                    "界面高度",
                    DefaultWindowHeight,
                    "内容基准高度参考值（缩放前的像素值，可填 420 ~ 1600）。两个页签实测出各自内容高度前，" +
                    "用这个值参与「屏幕可用高度 ÷ 基准高度」的分辨率适配计算；实测完成后以实测为准。" +
                    "界面缩放由分辨率驱动（分辨率越高内容越大、越低越小），本值不再直接决定窗口高度。");
                _allowResizeEntry = _pluginConfig.Bind(
                    UiSection,
                    "允许拖动改变窗口大小",
                    false,
                    "false（默认）= 窗口大小锁定，只由“界面缩放 / 界面高度”决定；true = 可以用鼠标拖窗口右下角自由调整大小。");

                // 整行自动变换：把每档“目标宽度”绑到 cfg（键名如 目标宽度_1_50_球），cfg 可覆盖默认参考宽度
                // （IL 恢复；6.0.0 改为 float，支持 4 位小数）
                string[] codes = new string[] { "1_50", "1_40", "1_20", "1_10", "1_8" };
                for (int i = 0; i < TargetRefWidths.Length; i++)
                {
                    try
                    {
                        TargetRefWidthEntries[i] = _pluginConfig.Bind<float>(
                            "功能/Feature",
                            "目标宽度_" + codes[i] + "_球",
                            TargetRefWidths[i],
                            "自动线性变换：选这档时把蓝图 X 宽度缩放到该值（格，支持 4 位小数，如 100.8000）。改完重启或重新读取蓝图后生效。");
                    }
                    catch (Exception ex)
                    {
                        LogToolboxWarning("目标宽度配置绑定失败：" + ex.Message);
                    }
                }

                // 整行自动变换的手动微调值也做成 cfg（6.0.0 新增，默认 1.5）
                try
                {
                    AutoScaleCalib = _pluginConfig.Bind<float>(
                        "功能/Feature",
                        "自动变换占地微调偏移",
                        -0.3f,
                        "整行自动变换的占地微调（格，默认 -0.3 = 结果比表算值小 0.3；加法口径：正 = 更大、负 = 更小）：纬度自动部分已内置——0° 自动 1.8、28.8° 自动 1.7（带内线性、带外保持），改完重新执行变换生效。");
                }
                catch (Exception ex)
                {
                    LogToolboxWarning("自动变换校准配置绑定失败：" + ex.Message);
                }

                // 自动变换锚点（6.0.0 新增）：最左 / 最右
                try
                {
                    AutoAnchorRight = _pluginConfig.Bind<bool>(
                        "功能/Feature",
                        "自动变换右锚点",
                        false,
                        "整行自动变换的缩放锚点：false = 最左锚点（整图从整体最西边缘向右缩放，默认），true = 最右锚点（整图从整体最东边缘向左缩放）。6.1.0 起阶梯内统一比例刚体缩放，上下相邻建筑的相对位置保持不变。");
                }
                catch (Exception ex)
                {
                    LogToolboxWarning("自动变换锚点配置绑定失败：" + ex.Message);
                }

                // 自动变换阶梯行数（6.0.0 新增）
                try
                {
                    AutoStepRows = _pluginConfig.Bind<int>(
                        "功能/Feature",
                        "自动变换阶梯行数",
                        5,
                        "整行自动变换的阶梯高度（行，默认 5）：每 N 行为一个阶梯，阶梯内所有行共用同一目标宽。整行相同建筑情况下：熔炉X2≈5，制造台X2≈7，化工厂X2≈7，精炼厂X2≈12，对撞机X2≈17。");
                }
                catch (Exception ex)
                {
                    LogToolboxWarning("自动变换阶梯配置绑定失败：" + ex.Message);
                }

                // 纬度带选档与逐行球面修正开关（6.0.0 新增）
                try
                {
                    _autoCalibText = (AutoScaleCalib != null)
                        ? AutoScaleCalib.Value.ToString("0.####", CultureInfo.InvariantCulture)
                        : "-0.3";
                }
                catch (Exception ex)
                {
                    LogToolboxWarning("自动变换纬度配置绑定失败：" + ex.Message);
                }

                _autoAnchorRight = AutoAnchorRight != null && AutoAnchorRight.Value;

                _autoStepText = (AutoStepRows != null)
                    ? AutoStepRows.Value.ToString(CultureInfo.InvariantCulture)
                    : "5";

                SaveQuiet();

                _uiScaleEntry.SettingChanged += OnUiSettingChanged;
                _uiHeightEntry.SettingChanged += OnUiSettingChanged;
                _allowResizeEntry.SettingChanged += OnUiSettingChanged;
                ApplyUiSettings();

                // 旧默认值迁移：cfg 里若仍是历史默认高度（说明用户没自己改过），更新为当前默认值
                if (_uiHeightEntry != null && IsLegacyDefaultHeight(_uiHeightEntry.Value))
                {
                    _uiHeightEntry.Value = DefaultWindowHeight;
                    SaveQuiet();
                    ApplyUiSettings();
                    LogToolbox(string.Format(
                        CultureInfo.InvariantCulture,
                        "界面高度已从旧默认值更新为新默认 {0:F0}（如需其它值，请在配置文件里改“界面高度”；1 格 ≈ 24 像素）。",
                        DefaultWindowHeight));
                }

                LogToolbox(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} v{1}（作者：{2}）已加载，快捷键：{3}；界面缩放：{4:F2}，界面高度：{5:F0}{6}；配置文件：{7}",
                    NAME, VERSION, AUTHOR, _hotkeyText, _uiScale, _uiHeight,
                    _allowResize ? "（可拖动改变大小）" : "（大小已锁定）", _configPath));
            }
            catch (Exception ex)
            {
                // 配置目录不可写 / 绑定失败等：退化为“用默认值运行”，绝不让异常逃出 Awake 使整个模组失效
                Logger.LogError("初始化配置失败，将以默认值运行（配置不会保存）：" + ex);
            }
        }

        /// <summary>供 BuildFeatures 等内部类写日志用（BaseUnityPlugin.Logger 是 protected）。</summary>
        internal static void LogToolbox(string message)
        {
            if (CfgEnableLog == null || !CfgEnableLog.Value) { return; }   // 默认不写日志（cfg 可开）
            try { if (Instance != null) { Instance.Logger.LogInfo(message); } } catch { }
        }

        /// <summary>供 BuildFeatures 等内部类写警告日志用。</summary>
        internal static void LogToolboxWarning(string message)
        {
            if (CfgEnableLog == null || !CfgEnableLog.Value) { return; }   // 默认不写日志（cfg 可开）
            try { if (Instance != null) { Instance.Logger.LogWarning(message); } } catch { }
        }

        /// <summary>
        /// 错误日志：不受 cfg「写日志」闸门影响（Error 必写，否则致命失败会静默无痕，
        /// 例如筛选删除窗口创建失败 → 窗口永远打不开，日志里却什么都没有）。
        /// </summary>
        internal static void LogToolboxError(string message)
        {
            try { if (Instance != null) { Instance.Logger.LogError(message); } } catch { }
        }

        /// <summary>日志开关（cfg「界面 写日志」，默认关；Error 不受此开关影响）。</summary>
        internal static ConfigEntry<bool> CfgEnableLog;

        // ---------------- 防止点击穿透 ----------------
        internal static BlueprintOffsetPlugin Instance;
        private Harmony _harmony;

        /// <summary>开关工具箱主窗口（星球卡片右下角「妙」字按钮，与 Alt+5 等效）。</summary>
        internal static void ToggleToolboxWindow()
        {
            try
            {
                if (Instance == null) { return; }
                Instance._showWindow = !Instance._showWindow;
                Instance._status = "";   // 每次开关窗口都清空提示，避免旧提示留在界面上
            }
            catch { }
        }

        // ---------------- 整行自动变换：各档位参考宽度（cfg 可覆盖，支持 4 位小数） ----------------
        /// <summary>各档位“目标宽度”的 cfg 绑定（null = 未绑定，回退 TargetRefWidths 默认值）。（IL 恢复；6.0.0 改为 float 支持 4 位小数）</summary>
        private static ConfigEntry<float>[] TargetRefWidthEntries = new ConfigEntry<float>[5];

        /// <summary>各档位默认参考宽度（格），来自 1/N 球地基蓝图的实测值。（IL 恢复；6.0.0 改为 float 支持 4 位小数）</summary>
        private static float[] TargetRefWidths = new float[] { 41f, 51f, 101f, 201f, 251f };

        /// <summary>整行自动变换的手动微调宽度（格）：底座宽已自动推算，此项默认 1.5 仅作个别蓝图的兜底（6.0.0）。</summary>
        private static ConfigEntry<float> AutoScaleCalib;

        /// <summary>整行自动变换的缩放锚点：false = 最左（默认），true = 最右（6.0.0）。</summary>
        private static ConfigEntry<bool> AutoAnchorRight;

        /// <summary>整行自动变换的阶梯行数（默认 5，6.0.0）。</summary>
        private static ConfigEntry<int> AutoStepRows;


        /// <summary>
        /// 游戏 PlanetGrid 的经线段数量化表（逆向自 Assembly-CSharp）：
        /// 原始格数 raw = ceil(2000 × cos(纬度))，<500 时查本表取游戏实际使用的段数，
        /// ≥500 时按 (raw+49)/100*100 取整百。赤道格数 2000 与参考宽 2000/N + 1 一致。
        /// </summary>
        private static readonly int[] PlanetSegmentTable = new int[]
        {
            1, 4, 4, 4, 4, 4, 4, 4, 8, 8, 8, 8, 8, 8, 8, 8, 16, 16, 16, 16, 20, 20, 20, 20, 20, 20, 20, 20, 32, 32, 32, 32,
            32, 32, 32, 32, 32, 32, 32, 32, 40, 40, 40, 40, 40, 40, 40, 40, 40, 40, 40, 40, 40, 40, 60, 60, 60, 60, 60, 60, 60, 60, 60, 60,
            60, 60, 60, 60, 60, 60, 60, 60, 60, 80, 80, 80, 80, 80, 80, 80, 80, 80, 80, 80, 80, 80, 80, 80, 80, 80, 80, 100, 100, 100, 100, 100,
            100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 100, 120, 120, 120, 120, 120, 120, 120, 120, 120, 120, 120, 120, 120, 120,
            120, 120, 120, 120, 120, 120, 120, 120, 120, 120, 120, 120, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160,
            160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 160, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200,
            200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 200, 240, 240, 240,
            240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240,
            240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 240, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300,
            300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300,
            300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 400,
            400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400,
            400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400,
            400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400, 400,
            400, 400, 400, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500,
            500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500
        };

        /// <summary>读取机甲当前站位的纬度（度；北正南负）。不在行星表面返回 NaN。
        /// Player.position 即行星本地坐标（游戏内 get_position = transform.localPosition，+Y = 北极）。</summary>
        private static double ReadMechaLatitude()
        {
            if (GameMain.mainPlayer == null || GameMain.localPlanet == null) return double.NaN;
            Vector3 pos = GameMain.mainPlayer.position;
            double m = Math.Sqrt(pos.x * pos.x + pos.y * pos.y + pos.z * pos.z);
            if (m < 1.0) return double.NaN;
            return Math.Asin(Math.Max(-1.0, Math.Min(1.0, pos.y / m))) * 180.0 / Math.PI;
        }

        /// <summary>
        /// 补在游戏 VFInput.UpdateGameStates 之后：鼠标停在我们窗口上时，把游戏自己的“鼠标在 UI 上”标志补上。
        /// VFInput.onGUI 被 63 处世界交互代码读取（拾取 / 建造 / 查看），这样点击就不会穿透到设施上；
        /// 而且该标志每帧由游戏重算，不会残留成“永久屏蔽”。
        /// </summary>
        internal static void OnVFInputUpdateGameStates()
        {
            try
            {
                BeltHeightInput.ApplyInputBlock();   // 传送带定高输入框打开时屏蔽游戏键位/点击穿透
                BeltHoverBuild.ApplyInputBlock();    // 悬浮传送带输入框打开时屏蔽游戏键位/点击穿透
                BpQuickOffsetUse.ApplyInputBlock();  // 蓝图偏移输出输入框打开时屏蔽游戏键位/点击穿透

                BlueprintOffsetPlugin self = Instance;
                if (self == null || !self._showWindow) return;

                // ★ UGUI 主窗口模式：_winRect 不再被 GUI.Window 更新（陈旧值可能盖住 UGUI 窗口），
                //   且 ResetInputAxes 会清掉当帧鼠标/键盘 → UGUI 按钮/输入框全失灵。
                //   UGUI 路径完全不碰原始输入，直接返回（不穿透问题由 VFInput 标志在各窗口自身处理）。
                if (UguiHost.UseUgui(UguiHost.FMainToolbox)) return;

                Vector2 mp = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                if (!self._winRect.Contains(mp)) return;

                VFInput.onGUI = true;
                VFInput.onGUIOperate = true;

                // 双保险：本帧输入直接清空（游戏若在我们之后读输入，也读不到这次点击）
                // 仅 IMGUI 模式：IMGUI OnGUI 在本后置之前已消费点击，清零只影响游戏侧；UGUI 无此顺序保证。
                if (Input.GetMouseButton(0) || Input.GetMouseButtonDown(0) || Input.GetMouseButtonUp(0) ||
                    Input.GetMouseButton(1) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonUp(1))
                {
                    Input.ResetInputAxes();
                }
            }
            catch
            {
                // 任何异常都不允许影响游戏输入系统
            }
        }

        void OnDestroy()
        {
            try { SaveQuiet(); } catch { }   // 4.3.4：退出时刷盘并镜像备份，防止未落盘的设置丢失
            try { BPTropicFree.ModConfig.Save(); } catch { }
            try { if (_harmony != null) _harmony.UnpatchSelf(); } catch { }
            try { if (_opaqueBg != null) UnityEngine.Object.Destroy(_opaqueBg); } catch { }
            try { if (_titleBandTex != null) UnityEngine.Object.Destroy(_titleBandTex); } catch { }
            try { if (_headerTex != null) UnityEngine.Object.Destroy(_headerTex); } catch { }
            try { if (_ugRoot != null) { UnityEngine.Object.Destroy(_ugRoot.gameObject); _ugRoot = null; } } catch { } // UGUI 窗口随插件销毁，防重载模组后残留空 Canvas
            // 4.2.72：先放掉本插件持有的 Sprite 包装，再回收 UguiKit 纹理缓存 / 农场缩略图纹理。
            // 顺序要求：底图由缓存持有，Sprite 必须先销毁，否则 Destroy(纹理) 会留下指向已销毁
            // 对象的 Sprite（Unity 会在下一次访问时报 "object has been destroyed"）。
            try
            {
                foreach (KeyValuePair<int, UnityEngine.Sprite> kv in _ugBpBgs)
                    if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);   // 底图归 UguiKit 缓存所有
                _ugBpBgs.Clear();
            }
            catch { }
            try { if (_ugPillSpr != null) { UnityEngine.Object.Destroy(_ugPillSpr); _ugPillSpr = null; } } catch { }
            try
            {
                if (_ugThumbSprs != null)
                {
                    for (int i = 0; i < _ugThumbSprs.Length; i++)
                        if (_ugThumbSprs[i] != null) UnityEngine.Object.Destroy(_ugThumbSprs[i]);
                    _ugThumbSprs = null;
                }
            }
            catch { }
            try { UguiKit.ClearTextureCache(); } catch { }
            try { AutoFogPenFeature.DestroyFarmThumbs(); } catch { }
            _orbitLayerNames = null; _orbitLayerMax = -1; _orbitLayerMask = 0u;
            _farmLabels = null; _farmWarnStyle = null; _farmWarnStyleKey = -1;
        }

        /// <summary>历史默认高度（1000 / 1200 / 1104 / 1288 / 1048 / 1096）：只用于把用户没改过的旧默认值平滑升级到当前默认值。</summary>
        private static bool IsLegacyDefaultHeight(float h)
        {
            return Mathf.Abs(h - 1000f) < 0.5f || Mathf.Abs(h - 1104f) < 0.5f || Mathf.Abs(h - 480f) < 0.5f
                || Mathf.Abs(h - 1288f) < 0.5f || Mathf.Abs(h - 1048f) < 0.5f || Mathf.Abs(h - 1096f) < 0.5f;
        }


        private void SaveQuiet()
        {
            try
            {
                if (_pluginConfig != null) _pluginConfig.Save();
                // 4.3.4：保存后立刻镜像备份，避免刚改完就更新模组导致设置丢失
                DSPMiaoToolbox.CfgMigrator.BackupPluginCfg(_configPath, NAME + ".cfg");
            }
            catch (Exception ex)
            {
                LogToolboxWarning("保存配置失败（不影响本次使用）：" + ex.Message);
            }
        }

        /// <summary>
        /// 建配置文件：优先放在模组自己的插件目录里（r2modman 的 Config editor 只认这里）；
        /// 插件目录不可写时退回 BepInEx/config。
        /// </summary>
        private ConfigFile CreatePluginConfig(out string path)
        {
            string preferred = ResolvePluginLocalConfigPath();
            DSPMiaoToolbox.CfgMigrator.RestorePluginCfg(preferred, NAME + ".cfg"); // 合并版：从旧模组目录迁移玩家已有设置（尽力而为）
            try
            {
                ConfigFile file = new ConfigFile(preferred, true);
                file.SaveOnConfigSet = false;   // Bind 时不立刻写盘：写盘失败会抛异常，导致模组整体不加载
                path = preferred;
                // 4.3.4：立刻镜像一份到 BepInEx/config/<NAME>.cfg.bak
                //        —— r2modman 更新/重装模组会删掉整个插件目录（配置跟着消失），
                //        BepInEx/config 不在删除范围内，所以用那里的 .bak 做重启恢复。
                DSPMiaoToolbox.CfgMigrator.BackupPluginCfg(preferred, NAME + ".cfg");
                return file;
            }
            catch (Exception ex)
            {
                LogToolboxWarning("插件目录无法写入配置（" + ex.Message + "），改用 BepInEx/config。");
                path = Path.Combine(Paths.ConfigPath, GUID + ".cfg");
                // 合并版：fallback 路径同样尝试从旧模组目录迁移玩家已有设置
                DSPMiaoToolbox.CfgMigrator.RestorePluginCfg(path, NAME + ".cfg");
                try { return new ConfigFile(path, true); } catch (Exception ex2) { LogToolboxWarning("BepInEx/config 也无法写入（" + ex2.Message + "），本次以默认值运行。"); throw; }
            }
        }

        /// <summary>
        /// 计算“插件目录里的配置文件”路径。
        /// 注意 r2modman 是遍历 BepInEx/plugins 的各个**子目录**，所以当 DLL 被直接放在
        /// BepInEx/plugins 根目录时，要再退一层到 plugins/&lt;模组名&gt;/，否则 r2modman 看不到。
        /// </summary>
        private string ResolvePluginLocalConfigPath()
        {
            string dir = null;
            try
            {
                if (Info != null && !string.IsNullOrEmpty(Info.Location))
                {
                    dir = Path.GetDirectoryName(Info.Location);
                }
            }
            catch
            {
                // Info.Location 取不到就退到 plugins 目录
            }

            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                dir = Path.Combine(Paths.PluginPath, NAME);
            }

            string trimmed = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(Path.GetFileName(trimmed), "plugins", StringComparison.OrdinalIgnoreCase))
            {
                dir = Path.Combine(trimmed, NAME);
            }

            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                LogToolboxWarning("创建配置目录失败：" + ex.Message);
            }

            return Path.Combine(dir, NAME + ".cfg");
        }

        /// <summary>
        /// 首次生成新位置配置时的默认值：如果 1.2.0 及更早在 BepInEx/config 下写过快捷键，
        /// 就把玩家的设置迁移过来（旧文件不再被读取）。
        /// </summary>
        private string ResolveDefaultHotkey()
        {
            string fallback = DefaultHotkey;
            try
            {
                string legacy = Path.Combine(Paths.ConfigPath, GUID + ".cfg");
                if (!File.Exists(legacy)) return fallback;

                foreach (string line in File.ReadAllLines(legacy))
                {
                    string s = line.Trim();
                    if (s.Length == 0 || s.StartsWith("#")) continue;

                    int eq = s.IndexOf('=');
                    if (eq <= 0) continue;
                    if (s.Substring(0, eq).Trim() != HotkeyKey) continue;

                    string value = s.Substring(eq + 1).Trim();
                    if (value.Length > 0)
                    {
                        Logger.LogDebug("检测到旧位置配置 " + legacy + "，已把快捷键设置迁移到新配置文件。旧文件不再生效，可自行删除。");
                        return value;
                    }
                }
            }
            catch (Exception ex)
            {
                LogToolboxWarning("读取旧配置失败：" + ex.Message);
            }
            return fallback;
        }

        /// <summary>把当前快捷键还原成可读文本。</summary>
        private string DescribeHotkey()
        {
            if (_modifierKeys.Length == 0) return _mainKey.ToString();
            List<string> parts = new List<string>();
            parts.Add(_mainKey.ToString());
            for (int i = 0; i < _modifierKeys.Length; i++) parts.Add(_modifierKeys[i].ToString());
            return string.Join(" + ", parts.ToArray());
        }

        private void OnHotkeyChanged(object sender, EventArgs e)
        {
            ParseHotkey();

        }

        private void OnUiSettingChanged(object sender, EventArgs e)
        {
            ApplyUiSettings();

        }

        /// <summary>读取并收敛界面相关配置（缩放/高度范围都在代码里收敛，cfg 里只写说明）。</summary>
        private void ApplyUiSettings()
        {
            float scale = _uiScaleEntry != null ? _uiScaleEntry.Value : 1f;
            if (float.IsNaN(scale) || float.IsInfinity(scale)) scale = 1f;
            if (scale < MinUiScale) scale = MinUiScale;
            if (scale > MaxUiScale) scale = MaxUiScale;

            // 应需求（低分辨率完整显示）：整个 UI（字体/按钮/行高/窗口）整体缩小到原来的 5/6
            //（= 1 × 5/6，相对原版缩小约 17%，比 2.23.3 版再放大 25%）。
            // 「界面缩放」cfg 仍可在此基准上继续调节（1 = 当前标准大小）；
            // 自适应系数会在此基准上进一步保证内容放得下屏幕。
            scale *= 5f / 6f;

            float height = _uiHeightEntry != null ? _uiHeightEntry.Value : DefaultWindowHeight;
            if (float.IsNaN(height) || float.IsInfinity(height)) height = DefaultWindowHeight;
            if (height < MinWindowHeight) height = MinWindowHeight;
            if (height > MaxWindowHeight) height = MaxWindowHeight;

            _uiScale = scale;
            _uiHeight = height;
            _fitScale = 1f;          // 用户改了缩放/高度设置 → 自适应系数先归一，让 OnGUI 重新收敛
            _allowResize = _allowResizeEntry != null && _allowResizeEntry.Value;
            _windowStyle = null;     // 标题字号要跟着缩放重建；GUI.skin 只能在 OnGUI 里访问
            _noScrollbarStyle = null;
            _stylesReady = false;    // 运行期改了「界面高度/允许拖动」而缩放值未变时，也要触发样式重建

            ClampWindowRect(true);
        }

        /// <summary>
        /// 按缩放重建界面样式：
        ///   _windowStyle      —— 标题栏字号跟着放大，不会“框大了字还很小”；
        ///   _noScrollbarStyle —— 宽高都为 0 的样式，传给滚动视图后右侧/底部都不再显示滚动条
        ///                        （内容放得下时本来也不需要它，放不下仍可用滚轮查看）。
        /// </summary>
        private void BuildGuiStyles()
        {
            GUIStyle baseStyle = GUI.skin != null ? GUI.skin.window : null;
            if (baseStyle == null)
            {
                _windowStyle = null;
            }
            else
            {
                GUIStyle style = new GUIStyle(baseStyle);
                style.fontSize = ScaledFontFrame(baseStyle, 14);   // 标题栏字号跟随缩放（窗口固定尺寸，与内容同源）
                // 窗口背景改成不透明：皮肤自带窗口底图带透明通道（能透出后面的游戏画面），
                // 这里给所有状态换成同一张不透明纯色纹理；边框/文字样式沿用皮肤，观感不变。
                Texture2D bg = GetOpaqueBgTexture();
                if (bg != null)
                {
                    style.normal.background = bg;
                    style.onNormal.background = bg;
                    style.hover.background = bg;
                    style.onHover.background = bg;
                    style.active.background = bg;
                    style.onActive.background = bg;
                    style.focused.background = bg;
                    style.onFocused.background = bg;
                }
                _windowStyle = style;
            }

            // 分区标题条样式：浅灰纯色底 + 深色文字（字号/边距口径跟随 skin.box，每帧再同步）
            try
            {
                GUIStyle hs = new GUIStyle(GUI.skin.box);
                Texture2D htex = GetHeaderTexture();
                if (htex != null)
                {
                    hs.normal.background = htex;
                    hs.hover.background = htex;
                    hs.active.background = htex;
                    hs.focused.background = htex;
                    hs.onNormal.background = htex;
                    hs.onHover.background = htex;
                    hs.onActive.background = htex;
                    hs.onFocused.background = htex;
                }
                Color32 hc = new Color32(255, 235, 80, 255);   // 亮黄文字（浅灰底上辨识度最高，用户要求）
                hs.normal.textColor = hc;
                hs.hover.textColor = hc;
                hs.active.textColor = hc;
                hs.focused.textColor = hc;
                hs.fontSize = ScaledFont(BaseFont(GUI.skin.box, 14));
                _headerStyle = hs;
            }
            catch { _headerStyle = null; }

            GUIStyle hidden = new GUIStyle();
            hidden.fixedWidth = 0f;
            hidden.fixedHeight = 0f;
            _noScrollbarStyle = hidden;
            // 字号基准只取一次：避免"用被自己改写过的字号当基准"逐帧复利
            _baseFontLabel = BaseFont(GUI.skin != null ? GUI.skin.label : null, 14);
            _baseFontBox = BaseFont(GUI.skin != null ? GUI.skin.box : null, 14);
            _baseFontBtn = BaseFont(GUI.skin != null ? GUI.skin.button : null, 14);
            _baseFontField = BaseFont(GUI.skin != null ? GUI.skin.textField : null, 14);
            _stylesReady = true;
            _styleScale = EffScale;
            _titleHeight = 0f;   // 字号变了，标题栏高度需要重算
            _measuredContent = 0f; // 缩放变了，内容高度必须重新实测（否则窗口会按旧比例的高度撑住）
            _tbOff = float.NaN;    // 缩放/样式变了，标题栏实测偏移与样式必须重算
            _tbH = 0f;
            _titleStyle = null;
            BuildScaledOptions();   // 字号/尺寸一起按缩放重建
        }

        /// <summary>不透明窗口背景纹理（4×4 纯色，懒创建一次；OnDestroy 时销毁）。</summary>
        private Texture2D _opaqueBg;

        /// <summary>生成/取得不透明的窗口底色纹理（纯黑，用户要求；带 alpha=255）。</summary>
        private Texture2D GetOpaqueBgTexture()
        {
            if (_opaqueBg != null) { return _opaqueBg; }
            try
            {
                Texture2D tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
                tex.name = "DSPMiaoToolbox.OpaqueWindowBg";
                tex.hideFlags = HideFlags.HideAndDontSave;
                Color32 c = new Color32(0, 0, 0, 255);   // 纯黑（不透明；IMGUI 主窗口底色）
                Color32[] px = new Color32[16];
                for (int i = 0; i < px.Length; i++) { px[i] = c; }
                tex.SetPixels32(px);
                tex.Apply(false, false);
                _opaqueBg = tex;
            }
            catch
            {
                _opaqueBg = null;   // 创建失败就维持原皮肤（半透明），不影响使用
            }
            return _opaqueBg;
        }

        /// <summary>分区标题条背景纹理（4×4 纯色浅灰，懒创建一次；OnDestroy 时销毁）。</summary>
        private Texture2D _headerTex;

        /// <summary>分区标题条样式（GUI.skin.box 复制 + 浅灰纯色底 + 深色文字；BuildGuiStyles 重建）。</summary>
        private GUIStyle _headerStyle;

        /// <summary>
        /// 生成/取得分区标题条浅灰纹理（#8A8A92，比旧皮肤 box 明显浅）。
        /// 注意：GUI.backgroundColor 对样式底图是乘法染色，只能压暗不能提亮——
        /// 想要“更浅的灰”必须自绘纯色纹理，这就是单独建样式的原因。
        /// </summary>
        private Texture2D GetHeaderTexture()
        {
            if (_headerTex != null) { return _headerTex; }
            try
            {
                Texture2D tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
                tex.name = "DSPMiaoToolbox.HeaderBand";
                tex.hideFlags = HideFlags.HideAndDontSave;
                Color32 c = new Color32(138, 138, 146, 255);
                Color32[] px = new Color32[16];
                for (int i = 0; i < px.Length; i++) { px[i] = c; }
                tex.SetPixels32(px);
                tex.Apply(false, false);
                _headerTex = tex;
            }
            catch
            {
                _headerTex = null;   // 创建失败就回退皮肤 box，不影响使用
            }
            return _headerTex;
        }

        /// <summary>分区标题样式（浅灰底、深色字）；构建失败时回退皮肤 box。</summary>
        private GUIStyle HeaderBoxStyle()
        {
            return _headerStyle != null ? _headerStyle : (GUI.skin != null ? GUI.skin.box : null);
        }

        /// <summary>
        /// IMGUI 回退版纬度带柱状图（15° 一带，+90°→−90°，条长=带均分）。
        /// 与 OrbitCalcUI 内嵌 UGUI 的 LatBands 同数据同语义（3.6.23 内嵌改造：回退模式不再有独立窗口）。
        /// </summary>
        private static GUIStyle _hdrRichStyle;   // m19208：表头富文本（纬度带三字红色 <color> 标签）
        private static void DrawLatBandsImGUI(ScanOutput o, string header)
        {
            if (_hdrRichStyle == null) { _hdrRichStyle = new GUIStyle(GUI.skin.label); _hdrRichStyle.richText = true; }
            GUILayout.Label(header, _hdrRichStyle, Array.Empty<GUILayoutOption>());
            float best = 0f;
            for (int b = 0; b < o.bandAvg.Length; b++) if (o.bandAvg[b] > best) best = o.bandAvg[b];
            Color bc = GUI.backgroundColor;
            for (int b = 0; b < 12 && b < o.bandAvg.Length; b++)
            {
                int topLat = 90 - b * 15, botLat = topLat - 15;
                GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
                GUILayout.Label(string.Format("{0,3}~{1,3}", topLat, botLat), GUI.skin.label, GUILayout.Width(52f));
                GUI.backgroundColor = new Color(0.08f, 0.10f, 0.13f, 0.8f);
                Rect bar = GUILayoutUtility.GetRect(220f, 14f, GUILayout.Width(220f));
                GUI.Box(bar, GUIContent.none);
                float w = best > 0f ? 10f + 210f * o.bandAvg[b] / best : 10f;
                GUI.backgroundColor = new Color(0.85f, 0.45f, 0.10f);
                GUI.Box(new Rect(bar.x, bar.y, w, bar.height), GUIContent.none);
                GUILayout.Label(OrbitCalcUI.Pct(o.bandAvg[b]), GUI.skin.label, GUILayout.Width(56f));
                GUILayout.EndHorizontal();
            }
            GUI.backgroundColor = bc;
        }

        /// <summary>建设进度单行条（IMGUI 兜底版）：标签 + 底条 + 橙色填充 + 百分比，配色与 UGUI 版一致。</summary>
        private static void DrawProgressImGUI(string label, float pct)
        {
            Color bc = GUI.backgroundColor;
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUILayout.Label(label, GUI.skin.label, GUILayout.Width(80f));
            GUI.backgroundColor = new Color(0.08f, 0.10f, 0.13f, 0.8f);
            Rect bar = GUILayoutUtility.GetRect(220f, 14f, GUILayout.Width(220f));
            GUI.Box(bar, GUIContent.none);
            GUI.backgroundColor = new Color(0.85f, 0.45f, 0.10f);
            GUI.Box(new Rect(bar.x, bar.y, 10f + 210f * Mathf.Clamp01(pct), bar.height), GUIContent.none);
            GUILayout.Label(OrbitCalcUI.Pct(pct), GUI.skin.label, GUILayout.Width(56f));
            GUILayout.EndHorizontal();
            GUI.backgroundColor = bc;
        }

        // ---------------- 标题栏：实测位置 + 浅色带 + 拖拽 ----------------

        /// <summary>标题栏顶端在窗口内容坐标系里的 y（通常为负；NaN = 尚未实测）。</summary>
        private float _tbOff = float.NaN;
        /// <summary>实测/估算的标题栏高度（像素）。</summary>
        private float _tbH;
        /// <summary>标题文字样式（居中，随窗口字号缩放）。</summary>
        private GUIStyle _titleStyle;
        /// <summary>标题栏浅色带纹理（懒创建一次）。</summary>
        private Texture2D _titleBandTex;
        /// <summary>上次实测标题栏偏移的时间（节流）。</summary>
        private float _tbMeasuredAt = -99f;

        /// <summary>
        /// 实测标题栏在内容坐标系里的位置与高度：
        /// 用 GUIToScreenPoint(0,0) 与窗口顶边 y 的差值求内容原点偏移，
        /// 不依赖 CalcHeight 估算，任何缩放/样式下色带和拖拽区都能精确覆盖标题栏。
        /// </summary>
        private void EnsureTitleBarMetrics()
        {
            if (!float.IsNaN(_tbOff) && _tbH > 0f) { return; }
            float estimate = GetTitleBarHeight();
            float measured = -1f;
            try { measured = GUIUtility.GUIToScreenPoint(Vector2.zero).y - _winRect.y; } catch { }

            if (measured > 8f && measured < 160f && !float.IsNaN(measured))
            {
                // 内容原点在标题栏之下：标题栏位于内容原点上方（负 y）
                _tbOff = -measured;
                _tbH = measured;
            }
            else if (measured >= 0f && measured <= 8f)
            {
                // 内容原点就是窗口顶边：标题栏是内容区顶部的 estimate 像素
                _tbOff = 0f;
                _tbH = estimate;
            }
            else
            {
                // 实测失败（异常/越界）：退回估算值
                _tbOff = -estimate;
                _tbH = estimate;
            }
            _tbMeasuredAt = Time.unscaledTime;
        }

        /// <summary>标题栏浅色带纹理（4×4 纯色；比窗口底色 #50505C 稍浅的 #61616E）。</summary>
        private Texture2D TitleBandTexture()
        {
            if (_titleBandTex != null) { return _titleBandTex; }
            try
            {
                Texture2D tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
                tex.name = "DSPMiaoToolbox.TitleBand";
                tex.hideFlags = HideFlags.HideAndDontSave;
                Color32 c = new Color32(97, 97, 110, 255);
                Color32[] px = new Color32[16];
                for (int i = 0; i < px.Length; i++) { px[i] = c; }
                tex.SetPixels32(px);
                tex.Apply(false, false);
                _titleBandTex = tex;
            }
            catch
            {
                _titleBandTex = null;   // 失败就保持窗口原底色，不影响使用
            }
            return _titleBandTex;
        }

        /// <summary>字号 = 皮肤基准字号 × 界面缩放（这就是"字体不跟着缩放"的修法）。</summary>
        /// <summary>取皮肤基准字号（只在 BuildGuiStyles 里调用一次）。</summary>
        private static int BaseFont(GUIStyle style, int fallback)
        {
            return (style != null && style.fontSize > 0) ? style.fontSize : fallback;
        }

        /// <summary>按缓存的基准字号 × 缩放得到字号（不依赖实时皮肤状态）。</summary>
        private int ScaledFont(int baseSize)
        {
            return Mathf.Clamp(Mathf.RoundToInt(baseSize * EffScale), 8, 48);
        }

        private int ScaledFont(GUIStyle baseStyle, int fallback)
        {
            int baseSize = (baseStyle != null && baseStyle.fontSize > 0) ? baseStyle.fontSize : fallback;
            return Mathf.Clamp(Mathf.RoundToInt(baseSize * EffScale), 8, 48);
        }

        /// <summary>窗口外框部件（标题栏）字号 = 基准字号 × 外框缩放（窗口固定尺寸，拖动区稳定）。</summary>
        private int ScaledFontFrame(GUIStyle baseStyle, int fallback)
        {
            int baseSize = (baseStyle != null && baseStyle.fontSize > 0) ? baseStyle.fontSize : fallback;
            return Mathf.Clamp(Mathf.RoundToInt(baseSize * FrameScale), 8, 48);
        }

        /// <summary>按界面缩放重建所有固定尺寸（不用 GUI.matrix，所以标题栏/拖动位置始终正确）。</summary>
        private void BuildScaledOptions()
        {
            float s = EffScale;
            _optH26 = new GUILayoutOption[] { GUILayout.Height(26f * s) };
            _optH30 = new GUILayoutOption[] { GUILayout.Height(30f * s) };
            _optW150H24 = new GUILayoutOption[] { GUILayout.Width(150f * s), GUILayout.Height(24f * s) };
            _optW100H24 = new GUILayoutOption[] { GUILayout.Width(100f * s), GUILayout.Height(24f * s) };
        _optW48H24 = new GUILayoutOption[] { GUILayout.Width(48f * s), GUILayout.Height(24f * s) };
            _optW90 = new GUILayoutOption[] { GUILayout.Width(90f * s) };
            _optWField = new GUILayoutOption[] { GUILayout.Width(FieldWidth * s) };
            _optWLabel32 = new GUILayoutOption[] { GUILayout.Width(32f * s) };
            _optWField92 = new GUILayoutOption[] { GUILayout.Width(92f * s) };
            _optWLabel64 = new GUILayoutOption[] { GUILayout.Width(64f * s) };
            _optWField120 = new GUILayoutOption[] { GUILayout.Width(120f * s) };
            _optWLabel130 = new GUILayoutOption[] { GUILayout.Width(130f * s) };
            _optWLabelWide = new GUILayoutOption[] { GUILayout.Width(215f * s) };   // 长标签（如「指北针和当前星球实时耗电开关」）
            // 4.2.72：农场页缩略图/按钮尺寸也随界面缩放（旧版 456×188 写死，小分辨率 + 大缩放时溢出窗口）
            _optW456H188 = new GUILayoutOption[] { GUILayout.Width(456f * s), GUILayout.Height(188f * s) };
            _optW456H26 = new GUILayoutOption[] { GUILayout.Width(456f * s), GUILayout.Height(26f * s) };
        }

        /// <summary>
        /// 窗口尺寸锁定 + 位置收敛。
        /// 3.2.4 起窗口高度贴合当前页签内容（实测内容高 + 边框余量）；
        /// 内容超过屏幕可用高度时仍占满屏幕（窗口内滚动视图兜底）。
        /// 内容缩放（分辨率驱动）模型不变：缩放系数 = 屏幕可用高度 ÷ 两页基准高度的较大者，
        /// 切页只改窗口高度、不改字号（字号稳定，不跳动）。
        /// 关闭“允许拖动改变窗口大小”时，每帧都把尺寸强制回目标值，拖右下角也改不动；
        /// 位置保证不会整块飞出屏幕。
        /// </summary>
        private void ClampWindowRect(bool forceSize)
        {
            float frame = FrameScale;
            // 宽度 = 基准宽度 × 缩放，限制在屏幕内；高度 = 屏幕可用高度（内容缩放与之联动）
            float wantWidth = Mathf.Min(BaseWindowWidth * frame, Mathf.Max(200f, Screen.width - 20f));
            float wantHeight = Mathf.Max(160f, Screen.height - 40f);
            // 3.2.4 贴合当前页签内容：实测内容高（渲染单位，含缩放）+ 标题栏/边框余量；
            // 首帧未量到（_measuredContent=0）或内容超屏时回退占满屏幕。
            if (_measuredContent > 100f)
            {
                float contentH = _measuredContent + 70f;   // 标题栏 28 + 页签行 + 上下边距余量
                wantHeight = Mathf.Clamp(contentH, 160f, Mathf.Max(160f, Screen.height - 40f));
            }
            float maxWidth = Mathf.Max(200f, Screen.width - 20f);
            float maxHeight = wantHeight;

            if (forceSize || !_allowResize)
            {
                _winRect.width = Mathf.Min(wantWidth, maxWidth);
                _winRect.height = Mathf.Min(wantHeight, maxHeight);
            }
            else
            {
                if (_winRect.width < 200f) _winRect.width = Mathf.Min(wantWidth, maxWidth);
                if (_winRect.height < 160f) _winRect.height = Mathf.Min(wantHeight, maxHeight);
            }

            float minX = 80f - _winRect.width;
            float maxX = Mathf.Max(minX, Screen.width - 80f);
            _winRect.x = Mathf.Clamp(_winRect.x, minX, maxX);
            _winRect.y = Mathf.Clamp(_winRect.y, 0f, Mathf.Max(0f, Screen.height - 30f));
        }

        /// <summary>修饰键判断：用于让快捷键配置不依赖书写顺序。</summary>
        private static bool IsModifierKey(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.LeftControl:
                case KeyCode.RightControl:
                case KeyCode.LeftShift:
                case KeyCode.RightShift:
                case KeyCode.LeftAlt:
                case KeyCode.RightAlt:
                case KeyCode.AltGr:
                    // 注意：Unity 里 LeftCommand == LeftApple(310)、RightCommand == RightApple(309)，
                    // 同一数值不能写两个 case，这里只保留 Command 系列。
                case KeyCode.LeftCommand:
                case KeyCode.RightCommand:
                case KeyCode.LeftWindows:
                case KeyCode.RightWindows:
                    return true;
                default:
                    return false;
            }
        }

        private void ParseHotkey()
        {
            string raw0 = _hotkeyEntry != null ? _hotkeyEntry.Value : null;

            // 3.3.3：先走 HotkeyHub.TryParse——与快捷键修改页同一套容错（数字 1~9/0=AlphaN、
            // ALT/CTRL/SHIFT/ESC 等简写、顺序随意）。修复：修改页写「1 + LeftAlt」后，老解析器
            // 不认「1」把它丢掉、只剩修饰键 → 触发“最后一个修饰键当主键” → 只按 Alt 就开窗。
            if (!string.IsNullOrEmpty(raw0))
            {
                KeyCode hubMain;
                KeyCode[] hubMods;
                if (DSPMiaoToolbox.HotkeyHub.TryParse(raw0, out hubMain, out hubMods))
                {
                    _mainKey = hubMain;
                    _modifierKeys = hubMods ?? new KeyCode[0];
                    _hotkeyText = DescribeHotkey();
                    return;
                }
            }

            List<KeyCode> parsed = new List<KeyCode>();
            string invalid = "";

            string raw = _hotkeyEntry != null ? _hotkeyEntry.Value : null;
            if (!string.IsNullOrEmpty(raw))
            {
                string[] parts = raw.Split('+');
                for (int i = 0; i < parts.Length; i++)
                {
                    string token = parts[i].Trim();
                    if (token.Length == 0) continue;
                    if (string.Equals(token, "None", StringComparison.OrdinalIgnoreCase)) continue;

                    KeyCode code;
                    if (!Enum.TryParse<KeyCode>(token, true, out code) || !Enum.IsDefined(typeof(KeyCode), code))
                    {
                        if (invalid.Length > 0) invalid += "、";
                        invalid += token;
                        continue;
                    }
                    if (!parsed.Contains(code)) parsed.Add(code);
                }
            }

            // 归类：修饰键进修饰键列表，其余作为主键；因此 “LeftAlt + Alpha5” 与 “Alpha5 + LeftAlt” 等价
            List<KeyCode> modifiers = new List<KeyCode>();
            KeyCode main = KeyCode.None;
            string ignoredExtras = "";
            for (int i = 0; i < parsed.Count; i++)
            {
                KeyCode code = parsed[i];
                if (IsModifierKey(code))
                {
                    modifiers.Add(code);
                }
                else if (main == KeyCode.None)
                {
                    main = code;
                }
                else
                {
                    if (ignoredExtras.Length > 0) ignoredExtras += "、";
                    ignoredExtras += code.ToString();
                }
            }

            // 只写了修饰键：把最后一个修饰键当主键（例如想用单独一个 LeftShift 开窗）
            if (main == KeyCode.None && modifiers.Count > 0)
            {
                main = modifiers[modifiers.Count - 1];
                modifiers.RemoveAt(modifiers.Count - 1);
            }

            bool fallback = main == KeyCode.None;
            if (fallback) main = KeyCode.Alpha5;

            _mainKey = main;
            _modifierKeys = modifiers.ToArray();
            _hotkeyText = DescribeHotkey();

            if (fallback || invalid.Length > 0 || ignoredExtras.Length > 0)
            {
                LogToolboxWarning(string.Format(
                    CultureInfo.InvariantCulture,
                    "快捷键配置有问题（当前配置值：\"{0}\"）：{1}{2}{3}。实际生效：{4}。键名必须是 UnityEngine.KeyCode 枚举名，" +
                    "例如 LeftAlt + Alpha5、Alpha5 + LeftAlt、LeftControl + F8、None + F9。",
                    raw,
                    invalid.Length > 0 ? "无法识别的键名：" + invalid + "；" : "",
                    ignoredExtras.Length > 0 ? "多余的按键（已忽略）：" + ignoredExtras + "；" : "",
                    fallback ? "没有解析出主键；" : "",
                    _hotkeyText));
            }
        }

        // ---------------- 合并版（DSPMiaoToolbox）：快捷键统一设置入口 ----------------

        /// <summary>当前窗口开关快捷键文本（合并版「快捷键设置」UI 读取用，即 cfg 原文）。</summary>
        internal string GetHotkeyText()
        {
            try { return _hotkeyEntry != null ? _hotkeyEntry.Value : DefaultHotkey; }
            catch { return DefaultHotkey; }
        }

        /// <summary>
        /// 修改窗口开关快捷键并写回 DSPBlueprintOffset.cfg。字符串条目（SaveOnConfigSet=false），
        /// 赋值触发 SettingChanged → OnHotkeyChanged → ParseHotkey() 立即生效，再显式 Save 落盘。
        /// 成功返回规范化文本，失败返回 null。
        /// </summary>
        internal string TrySetHotkey(KeyCode main, KeyCode[] modifiers)
        {
            try
            {
                if (_hotkeyEntry == null) { return null; }
                string text = DSPMiaoToolbox.HotkeyHub.Format(main, modifiers);
                if (!string.Equals(_hotkeyEntry.Value, text, StringComparison.Ordinal))
                {
                    _hotkeyEntry.Value = text;
                    SaveQuiet();
                }
                return text;
            }
            catch
            {
                return null;
            }
        }

        private void Update()
        {
            // 配置镜像（4.3.4）：插件目录 cfg 一变就抄一份到 BepInEx/config/<NAME>.cfg.bak，
            // 这样即使 r2modman 更新模组清空插件目录，下次启动也能从备份把设置恢复回来。
            DSPMiaoToolbox.CfgMigrator.TickBackup(_configPath, NAME + ".cfg");

            // 组合键顺序无关：每帧最先刷新全部注册快捷键的「凑齐」状态（功能侧轮询只读缓存边沿），
            // 这样打字门控/窗口关闭的功能也不会把旧状态带到几十帧后造成漏触发
            DSPMiaoToolbox.HotkeyHub.ComboTick();

            // 传送带定高：快捷键与窗口生命周期必须早于 inputing 早退处理（打字时也要检测“松键关窗”）
            BeltHeightInput.TickKeys();

            // 星球卡片「妙」字快捷按钮：每秒一次确保存在/状态正确（原生 UGUI，克隆游戏按钮）
            BuildFeatures.TickToolboxButton();

            // 悬浮传送带快速生成：Alt+V 悬停传送带触发（锁定 XY、输入格数、直接生成一格）
            BeltHoverBuild.Tick();

            // UGUI 渲染层：分辨率自适应 + 各界面 UGUI 每帧同步入口
            UguiHost.Tick();

            // UGUI 指北针：FCompass 模式时渲染 UGUI 版（IMGUI 模式自动隐藏 UGUI 物体）
            BuildFeatures.UguiTickCompass();

            // UGUI 统计覆盖层：FPowerDisplay 模式时渲染 UGUI 版（IMGUI 模式自动隐藏 UGUI 物体）
            BuildFeatures.UguiTickPower();
            BeltHeightInput.UguiTickBeltHeight();   // 传送带定高输入框 UGUI 每帧同步
            BeltHoverBuild.UguiTickHoverBuild();    // 悬浮传送带输入框 UGUI 每帧同步
            HoverCoord.HoverCoordUgui.UguiTickCoord(); // 悬停坐标 UGUI 每帧同步
            UguiTickMain();                            // 工具箱主窗口 UGUI 每帧同步（UI/Mode=IMGUI 时自动空转）
            AutoFogPenFeature.UguiTickCollect();       // 自动圈养黑雾 · 收集模式窗口 UGUI 每帧同步（IMGUI 模式自动空转）
            UguiKit.TickBounce();                      // 全部按钮的按压回弹动画推进

            // 星球透视 + 地下建筑清理（原 DSPHideSurface 合并）：透视开关 + 按住清理键左键
            HideSurfaceFeature.Tick();

            // 批量拿取传送带货物：按住 Shift+Ctrl 左键点击，拿取该带及上游全部货物
            BeltGrabFeature.Tick();

            // 大矿机全球自动摆放（原 DSPGiantMinerPlacer 合并）：快捷键 Ctrl+Shift+T 开始/取消
            GiantMinerPlacerFeature.Tick();
            GiantMinerPlacerFeature.UguiTickFilter(); // 筛选窗口 UGUI 每帧同步（UI/Mode=IMGUI 时自动空转）

            // 气态采集站全球自动摆放（原 DSPGasCollectorPlacer 合并）：无快捷键，由快捷键设置页按钮触发，每帧推进摆放任务
            GasCollectorPlacerFeature.Tick();

            // 筛选删除（原 FilterDemolish 合并）：每帧驱动拆除窗口泵（扫描/批量拆除/聚合返还）
            FilterDemolishFeature.Tick();

            // 自动研究队列（重制版 DSPAutoResearchQueue 合并）：快捷键 Ctrl+Shift+H 开关 + 每 3 秒自动补队列
            AutoResearchQueueFeature.Tick();

            // 宇宙讯息引导（0.10.35.29642 官方宇宙讯息系统辅助）：快捷键 Ctrl+Shift+G 开关 + 每秒指最近未找到讯息
            CosmicMsgGuideFeature.Tick();

            // 自动圈养黑雾（原 AutoFogPen 合并）：快捷键 Ctrl+Shift+Y 在机甲脚下一键摆放圈养阵
            AutoFogPenFeature.Tick();

            // 无敌开关（机甲无敌 + 玩家建筑无敌）：每帧补机甲原生 invincibleTicks；建筑无敌由补丁承接
            InvincibleFeature.Tick();

            // 蓝图快速偏移输出：蓝图框选模式 Alt+V 弹出 X/Y/Z 偏移框（回车=偏移+立即使用）
            BpQuickOffsetUse.Tick();
            BpQuickOffsetUse.UguiTickOffset(); // 偏移窗口 UGUI 每帧同步（UI/Mode=IMGUI 时自动空转）

            // 宠物系统（4.8.0 合并自 DSPMiaoPet）：航行隐藏/方块战斗还击
            // （调用序沿用独立版 MiaoPetPlugin.Update；浮窗与 F8 热键已丢弃，页面在工具箱「宠物」页签）
            PetFeature.Tick();

            // 正在游戏内的文本框里打字时不响应快捷键（否则一次按键既开关窗口、又落进输入框）
            if (VFInput.inputing) return;

            // 组合键顺序无关（3.3.2）：主键/修饰键不分先后，凑齐当帧触发一次
            if (DSPMiaoToolbox.HotkeyHub.ComboPressed(_mainKey, _modifierKeys))
            {
                _showWindow = !_showWindow;
                _status = "";   // 每次开关窗口都清空提示，避免旧提示留在界面上
            }

            // 合并版新增功能：无碰撞摆放（Alt+W）/ 隐藏建筑模型（Alt+A）的切换键
            BuildFeatures.TickKeys();
            InstantBuildFeature.TickToggle();

            // 合并版新增功能：蓝图回归线自由摆放（BPTropicFree）开关键（默认 Alt+U）
            BPTropicFree.TropicFreeFeature.TickKey();
        }

        /// <summary>
        /// 星球透视的渲染器显隐要晚于游戏本体 Update（UniverseSimulator.UpdateUniversalPosition
        /// 会在其中管理碰撞器开关），放 LateUpdate 保证最终状态由本模组决定、避免同帧抖动。
        /// </summary>
        private void LateUpdate()
        {
            HideSurfaceFeature.LateTick();

            // 大矿机全球自动摆放：分帧推进（每帧预算约 6ms，会话守卫防跨档残留）
            GiantMinerPlacerFeature.LateTick();
            OilBlueprintPlacerFeature.LateTick(); // 油井抽油蓝图逐井盖章（与大矿机并行）
            GlobalPowerGrid.LateTick(); // 4.4.9 全部摆放结束后统一算全局最少配电站电网（须在两个摆放 LateTick 之后）
            PetFeature.LateTick(); // 宠物：帧尾再刷一次强制航行（同独立版 LateUpdate）
        }

        private void OnGUI()
        {
            BuildFeatures.OnGUICompass();   // 星球缩略图指北针（独立于工具窗口，随时可显示）
            BuildFeatures.OnGUIPowerDisplay();   // 星球电力实时显示（小地图左下角 发电/耗电，独立于工具窗口）
            BeltHeightInput.OnGUIWindow();  // 传送带定高输入框（拉传送带时按快捷键弹出）
            BeltHoverBuild.OnGUIWindow();   // 悬浮传送带输入框（Alt+V 悬停传送带弹出）
            BpQuickOffsetUse.OnGUIWindow(); // 蓝图偏移输出对话框（蓝图框选模式 Alt+V 弹出）
            GiantMinerPlacerFeature.OnGUIWindow(); // 大矿机摆放 · 矿脉类型筛选窗口（Alt+T 弹出）
            AutoFogPenFeature.OnGUIWindow(); // 自动圈养黑雾 · 收集模式选择窗口（Shift+Ctrl+Y 弹出）

            // ★ 工具箱主窗口 UGUI 模式：渲染交给 Update 里的 UguiTickMain()，
            //   本方法后续全是 IMGUI（GUILayout.Window / BuildGuiStyles / GUI.skin），
            //   UGUI 模式下必须在这里就返回，绝不触碰 GUI.skin（Update 驱动的 UGUI 路径碰它必抛异常）。
            if (UguiHost.UseUgui(UguiHost.FMainToolbox)) return;

            if (!_showWindow) return;

            // 缩放变化时重建样式（每帧只做一次比较，不再重复分配 GUIStyle）
            if (!_stylesReady || !Mathf.Approximately(_styleScale, EffScale))
                BuildGuiStyles();

            if (_windowStyle != null)
            {
                _winRect = GUILayout.Window(
                    WindowId, _winRect, DrawWindow, TitleText,
                    _windowStyle, Array.Empty<GUILayoutOption>());
            }
            else
            {
                _winRect = GUILayout.Window(
                    WindowId, _winRect, DrawWindow, TitleText,
                    Array.Empty<GUILayoutOption>());
            }

            // 尺寸锁定 / 位置收敛：不必每帧都算，按时间节流（性能）
            if (Time.unscaledTime >= _nextClampTime)
            {
                _nextClampTime = Time.unscaledTime + 0.25f;
                ClampWindowRect(false);
            }
        }

        /// <summary>
        /// 标题栏高度（未缩放的屏幕像素）。
        /// GUI.matrix 是从窗口左上角整体缩放的，而标题栏不缩放：缩放 &lt; 1 时内容会整体上移、
        /// 压到标题栏上（拖动区域也跟着错位，于是“窗口拖不动”），所以要按 标题栏高度×(1−缩放) 补偿。
        /// </summary>
        private float GetTitleBarHeight()
        {
            if (_titleHeight > 1f) return _titleHeight;
            // 只能在 OnGUI 里访问 GUI.skin（Awake/Update 里调用会抛
            // “You can only call GUI functions from inside OnGUI”，曾导致配置初始化中断）。
            // 非 OnGUI 环境返回估算值且不缓存；进入 OnGUI 后（DrawWindow 的 Layout 事件）
            // 会用真实样式重新测量并缓存。
            bool inOnGui = false;
            try { inOnGui = Event.current != null; } catch { inOnGui = false; }
            if (inOnGui)
            {
                try
                {
                    GUIStyle st = _windowStyle != null ? _windowStyle : GUI.skin.window;
                    if (st != null)
                    {
                        float h = st.CalcHeight(new GUIContent(TitleText), 400f);
                        _titleHeight = Mathf.Clamp(h + 6f, 18f, 96f);
                        return _titleHeight;
                    }
                }
                catch { }
            }
            return 24f;
        }

        /// <summary>窗口标题（缓存一次）。合并版品牌：妙妙蓝图工具箱 + 合并版本号。</summary>
        private string TitleText
        {
            get
            {
                // 语言切换后标题要跟着变：按当前语言缓存（不同语言各存一份）
                bool zh = L10n.IsChinese;
                string cached = zh ? _title : _titleEn;
                if (cached != null) { return cached; }
                // 版本号读程序集版本（由 build.ps1 从 manifest.json 生成）→ 与发布号永远同步
                string ver = "?";
                try { ver = typeof(BlueprintOffsetPlugin).Assembly.GetName().Version.ToString(3); } catch { }
                if (zh)
                {
                    _title = "妙妙蓝图工具箱 v" + ver;
                    return _title;
                }
                _titleEn = "Miao Blueprint Toolbox v" + ver;
                return _titleEn;
            }
        }

        private void DrawWindow(int id)
        {
            // 周期性重测标题栏偏移（拖拽进行中跳过：那一帧 GUIToScreenPoint 与缓存的窗口矩形会错位）
            if (Event.current != null && Event.current.type == EventType.Layout
                && !Input.GetMouseButton(0) && Time.unscaledTime - _tbMeasuredAt > 2f)
            {
                _tbMeasuredAt = Time.unscaledTime;
                _tbOff = float.NaN;
            }
            EnsureTitleBarMetrics();

            // 拖拽区域：实测出的整条标题栏（含其下 4px 空隙；那里没有任何可点击控件）
            GUI.DragWindow(new Rect(0f, _tbOff, 10000f, _tbH + 4f));

            // 标题栏色带（比窗口底色浅）+ 重绘标题文字（色带会盖住窗口样式自带的标题文字）
            if (Event.current.type == EventType.Repaint)
            {
                Rect band = new Rect(0f, _tbOff, _winRect.width, _tbH);
                Texture2D bandTex = TitleBandTexture();
                if (bandTex != null)
                {
                    GUI.DrawTexture(band, bandTex, ScaleMode.StretchToFill);
                }
                if (_titleStyle == null)
                {
                    // 纯文字样式：不带任何背景图（若复制窗口样式，其不透明底图会把浅色带盖掉）
                    GUIStyle ts = new GUIStyle();
                    GUIStyle winStyle = _windowStyle != null ? _windowStyle : GUI.skin.window;
                    ts.fontSize = winStyle != null ? winStyle.fontSize : ScaledFont(14);
                    ts.alignment = TextAnchor.MiddleCenter;
                    ts.normal.textColor = (winStyle != null && winStyle.normal != null)
                        ? winStyle.normal.textColor
                        : Color.white;
                    _titleStyle = ts;
                }
                GUI.Label(band, TitleText, _titleStyle);
            }

            // 缩放方式：不改 GUI.matrix，而是把窗口尺寸 / 字号 / 控件宽高全部按 _uiScale 显式计算，

            // 字体也跟着界面缩放一起放大/缩小：临时改当前皮肤的字号，画完还原（不影响游戏自己的界面）
            // 行高压紧说明：GUIStyle.lineHeight 在当前 Unity 版本是只读的，无法直接改；
            // 行距通过“字号本身缩小（×2/3）+ 边距/内边距压紧”来实现，行与行自然靠近。
            int oldLabelFont = GUI.skin.label.fontSize;
            int oldBoxFont = GUI.skin.box.fontSize;
            int oldBtnFont = GUI.skin.button.fontSize;
            int oldFieldFont = GUI.skin.textField.fontSize;
            // RectOffset 全部缓存复用（每个 GUI 事件 new 10 个 RectOffset 会产生稳定 GC 压力）：
            // 备份值在首帧捕获一次即可——finally 保证每帧还原，皮肤原值恒定不变
            if (_skinBoxPadBackup == null)
            {
                _skinBoxPadBackup = new RectOffset(GUI.skin.box.padding.left, GUI.skin.box.padding.right, GUI.skin.box.padding.top, GUI.skin.box.padding.bottom);
                _skinLabelMarginBackup = new RectOffset(GUI.skin.label.margin.left, GUI.skin.label.margin.right, GUI.skin.label.margin.top, GUI.skin.label.margin.bottom);
                _skinBoxMarginBackup = new RectOffset(GUI.skin.box.margin.left, GUI.skin.box.margin.right, GUI.skin.box.margin.top, GUI.skin.box.margin.bottom);
                _skinBtnMarginBackup = new RectOffset(GUI.skin.button.margin.left, GUI.skin.button.margin.right, GUI.skin.button.margin.top, GUI.skin.button.margin.bottom);
                _skinFieldMarginBackup = new RectOffset(GUI.skin.textField.margin.left, GUI.skin.textField.margin.right, GUI.skin.textField.margin.top, GUI.skin.textField.margin.bottom);
                _skinBoxPadCompact = new RectOffset(3, 3, 1, 1);
                _skinLabelMarginCompact = new RectOffset(1, 1, 0, 1);
                _skinMarginCompact = new RectOffset(2, 2, 1, 2);
            }
            GUI.skin.label.fontSize = ScaledFont(_baseFontLabel);
            GUI.skin.box.fontSize = ScaledFont(_baseFontBox);
            GUI.skin.button.fontSize = ScaledFont(_baseFontBtn);
            GUI.skin.textField.fontSize = ScaledFont(_baseFontField);
            GUI.skin.box.padding = _skinBoxPadCompact;

            // 字体改的是共享 GUI.skin：包一层 try/finally，中途异常（外部回调抛出等）也能还原，
            // 避免同一帧里其它 IMGUI 界面以缩放字号渲染
            // 压紧排版：临时清小皮肤默认边距（finally 里按值还原），让各行更紧凑
            GUI.skin.label.margin = _skinLabelMarginCompact;
            GUI.skin.box.margin = _skinMarginCompact;
            GUI.skin.button.margin = _skinMarginCompact;
            GUI.skin.textField.margin = _skinMarginCompact;
            if (_headerStyle != null)
            {
                _headerStyle.fontSize = ScaledFont(_baseFontBox);   // 字号随缩放，与 skin.box 同源
                _headerStyle.padding = _skinBoxPadCompact;
                _headerStyle.margin = _skinMarginCompact;
            }
            try
            {
            GUILayout.BeginVertical(Array.Empty<GUILayoutOption>());
            // 传入宽高为 0 的样式 + 明确不强制显示 => 右侧/底部都不显示滚动条；内容放得下时本来也用不到它
            _scroll = GUILayout.BeginScrollView(
                _scroll, false, false, _noScrollbarStyle, _noScrollbarStyle, Array.Empty<GUILayoutOption>());

            // 顶部：模组署名（按需求已去掉“当前快捷键”那一行；快捷键仍在日志里打印）
            GUILayout.Space(16f * EffScale);   // 与标题栏之间的少量间隙
            GUILayout.Label(AuthorLineText, GUI.skin.label, Array.Empty<GUILayoutOption>());

            // 页签：蓝图工具 / 自动农场(第4页) / 戴森球设置 / 快捷键修改（4.2.53：自动农场升级为真页签 _uiTab==3）
            //       4.3.9：新增第 5 页「自动航路」（_uiTab==4，合并自 DSPAutoRoute），胶囊排成两行
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            int tabSel = GUILayout.SelectionGrid(_uiTab >= 0 && _uiTab < 3 ? _uiTab : -1, TabNames, 3, Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = _uiTab == 3 ? new Color(0.41f, 0.75f, 0.47f) : new Color(0.75f, 0.55f, 0.75f);   // 选中绿 / 未选中紫
            if (GUILayout.Button(L10n.T("自动农场", "Fog Farm"), new GUILayoutOption[] { _optH26[0], GUILayout.Width(88f) }))
            {
                _uiTab = _uiTab == 3 ? 0 : 3;   // 再点一次切回偏移工具页
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = _uiTab == 5 ? new Color(0.41f, 0.75f, 0.47f) : new Color(0.75f, 0.55f, 0.75f);
            if (GUILayout.Button(L10n.T("宠物", "Pets"), new GUILayoutOption[] { _optH26[0], GUILayout.Width(88f) }))
            {
                _uiTab = _uiTab == 5 ? 0 : 5;   // 4.8.0：宠物页签（合并自 DSPMiaoPet；再点一次切回偏移工具页）
            }
            GUI.backgroundColor = _uiTab == 4 ? new Color(0.41f, 0.75f, 0.47f) : new Color(0.75f, 0.55f, 0.75f);
            if (GUILayout.Button(L10n.T("自动航路", "Auto Route"), new GUILayoutOption[] { _optH26[0], GUILayout.Width(88f) }))
            {
                _uiTab = _uiTab == 4 ? 0 : 4;   // 再点一次切回偏移工具页
            }
            GUI.backgroundColor = Color.white;
            GUILayout.EndHorizontal();
            if (tabSel >= 0 && tabSel != _uiTab)
            {
                _uiTab = tabSel;   // 3.6.23：轨道计算器已内嵌进页签 1，无需再开独立窗口
            }

            if (_uiTab == 0)
            {
            // ---------- 1. 导入 ----------
            GUI.backgroundColor = Color.white;   // 标题条定色：浅灰底不被前面控件残留色染花
            GUILayout.Label(L10n.T("── 1. 导入蓝图（从游戏剪贴板读取）──",
                "── 1. Import blueprint (from game clipboard) ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.Label(_bpDesc, Array.Empty<GUILayoutOption>());
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = new Color(0.75f, 0.74f, 0.41f);          // 深黄（亮黄×0.75）
            if (GUILayout.Button(L10n.T("从剪贴板读取蓝图", "Read from clipboard"), _optH26))
            {
                ReadFromClipboard();
            }
            GUI.backgroundColor = new Color(0.75f, 0.34f, 0.34f);          // 深红（亮红×0.75）
            if (GUILayout.Button(L10n.T("还原到读取时的状态", "Restore to loaded state"), _optH26))
            {
                RestoreOriginal();
            }
            GUI.backgroundColor = new Color(0.34f, 0.56f, 0.75f);   // 深蓝（亮蓝×0.75）
            GUILayout.EndHorizontal();

            // ---------- 2. 坐标偏移 ----------
            GUI.backgroundColor = Color.white;   // 标题条定色：浅灰底不被前面控件残留色染花
            GUILayout.Label(L10n.T("── 2. 坐标偏移（X/Y 水平、Z 高度；可正负，4 位小数）──",
                "── 2. Offset (X/Y planar, Z height; ±, 4 decimals) ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            DrawThreeFields("X", ref _ox, "Y", ref _oy, "Z", ref _oz);
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = new Color(0.41f, 0.75f, 0.47f);          // 深绿（亮绿×0.75；「应用」按钮同色）
            if (GUILayout.Button(L10n.T("2·应用偏移", "2·Apply offset"), _optW150H24))
            {
                ApplyOffset();
            }
            GUI.backgroundColor = new Color(0.34f, 0.56f, 0.75f);   // 深蓝（亮蓝×0.75）
            if (GUILayout.Button(L10n.T("输入清零", "Clear inputs"), _optW100H24))
            {
                _ox = "0.0"; _oy = "0.0"; _oz = "0.0";
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            // 只有偏移次数变化时才重新格式化字符串（性能）
            if (_summarySteps != _appliedSteps)
            {
                _summarySteps = _appliedSteps;
                RefreshOffsetSummary();
            }
            GUILayout.Label(_offsetSummary, Array.Empty<GUILayoutOption>());

            // ---------- 3. 垂直叠加 ----------
            GUI.backgroundColor = Color.white;   // 标题条定色：浅灰底不被前面控件残留色染花
            GUILayout.Label(L10n.T("── 3. 垂直叠加（沿 Z 轴复制多层）──",
                "── 3. Stack copies along Z ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            DrawTwoFields(L10n.T("叠加层数", "Layers"), ref _layers, L10n.T("每层间隔", "Layer gap"), ref _layerHeight);
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = new Color(0.41f, 0.75f, 0.47f);          // 深绿（亮绿×0.75；「应用」按钮同色）
            if (GUILayout.Button(L10n.T("3·垂直叠加", "3·Stack"), _optW150H24))
            {
                ApplyStack();
            }
            GUI.backgroundColor = new Color(0.34f, 0.56f, 0.75f);   // 深蓝（亮蓝×0.75）
            if (GUILayout.Button(L10n.T("恢复为 2 层", "Reset to 2 layers"), _optW100H24))
            {
                _layers = "2"; _layerHeight = "10.0000";
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Label(L10n.T(
                "第 1 层保持原位，第 N 层高度 = 原高度 + 每层间隔 × (N-1)；层内连线保留，层与层之间不互连。",
                "Layer 1 stays in place; layer N height = original + gap × (N-1); connections kept within a layer, layers are not interconnected."),
                GUI.skin.label, Array.Empty<GUILayoutOption>());

            // ---------- 4. 线性变换 ----------
            GUI.backgroundColor = Color.white;   // 标题条定色：浅灰底不被前面控件残留色染花
            GUILayout.Label(L10n.T("── 4. 线性变换（缩放 X/Y/Z，Z 为高度；绕竖直轴旋转）──",
                "── 4. Linear transform (scale X/Y/Z, rotate around vertical axis) ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            DrawThreeFields("X", ref _sx, "Y", ref _sy, "Z", ref _sz);
            DrawFieldRow(L10n.T("旋转角度(度)", "Rotation (deg)"), ref _rotDeg);
            GUILayout.Label(L10n.T("X 缩放基准点（先按N键确定星球南北极）",
                "X-scale anchor (press N in game to mark planet poles)"), GUI.skin.label, Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = Color.white;
            _xAnchorMode = GUILayout.SelectionGrid(_xAnchorMode, XAnchorNames, 3, Array.Empty<GUILayoutOption>());
            GUILayout.Label(L10n.T("旋转方向 · 建筑朝向（分拣器指向不对时改这里）",
                "Rotation dir · building facing (change if sorters point wrong)"), GUI.skin.label, Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = Color.white;
            int rotateCombo = _rotateSense * 2 + _yawFollow;
            rotateCombo = GUILayout.SelectionGrid(rotateCombo, RotateComboNames, 2, Array.Empty<GUILayoutOption>());
            _rotateSense = rotateCombo / 2;   // 0=逆时针，1=顺时针
            _yawFollow = rotateCombo % 2;     // 0=朝向同向，1=朝向反向
            GUILayout.Label(L10n.T("Y 缩放与旋转的基准点", "Y-scale & rotation anchor"), GUI.skin.label, Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = Color.white;
            _anchorMode = GUILayout.SelectionGrid(_anchorMode, AnchorNames, 4, Array.Empty<GUILayoutOption>());
            GUILayout.Label(_lastBoundsText, GUI.skin.label, Array.Empty<GUILayoutOption>());
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = new Color(0.41f, 0.75f, 0.47f);          // 深绿（亮绿×0.75；「应用」按钮同色）
            if (GUILayout.Button(L10n.T("4·应用线性变换", "4·Apply transform"), _optW150H24))
            {
                ApplyLinearTransform();
            }
            GUI.backgroundColor = new Color(0.34f, 0.56f, 0.75f);   // 深蓝（亮蓝×0.75）
            if (GUILayout.Button(L10n.T("恢复默认", "Reset"), _optW100H24))
            {
                _sx = "1.0"; _sy = "1.0"; _sz = "1.0"; _rotDeg = "0";
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            // ---------- 5. 整行自动线性变换（IL 恢复） ----------
            GUI.backgroundColor = Color.white;   // 标题条定色：浅灰底不被前面控件残留色染花
            GUILayout.Label(L10n.T("── 5. 按机甲当前纬度坐标自动线性变换整行（测试）──",
                "── 5. Auto-transform a whole row by mecha latitude (test) ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = Color.white;
            _targetShare = GUILayout.SelectionGrid(_targetShare < 0 ? -1 : _targetShare, TargetShareNames, 5, Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = Color.white;
            _autoAnchorRight = GUILayout.SelectionGrid(_autoAnchorRight ? 1 : 0, AutoAnchorNames, 2, Array.Empty<GUILayoutOption>()) == 1;
            DrawFieldRow(L10n.T("阶梯行数", "Tier rows"), ref _autoStepText);
            GUILayout.Label(L10n.T(
                "整行相同建筑情况下：熔炉X2≈5，制造台X2≈7，化工厂X2≈7，精炼厂X2≈12，对撞机X2≈17",
                "For identical buildings per row: Arc furnace ×2 ≈ 5, Assembler ×2 ≈ 7, Chemical plant ×2 ≈ 7, Refinery ×2 ≈ 12, Collider ×2 ≈ 17"),
                GUI.skin.label, Array.Empty<GUILayoutOption>());
            DrawFieldRow(L10n.T("占地微调", "Footprint tweak"), ref _autoCalibText);
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = new Color(0.41f, 0.75f, 0.47f);          // 深绿（亮绿×0.75；「应用」按钮同色）
            if (GUILayout.Button(L10n.T("5·应用自动线性变换", "5·Apply auto transform"), _optW150H24))
            {
                if (_targetShare >= 0)
                {
                    ApplyAutoScale(_targetShare);
                }
                else
                {
                    _status = L10n.T("自动变换：请先选择目标占比", "Auto transform: pick a target size first");
                }
            }
            GUI.backgroundColor = new Color(0.34f, 0.56f, 0.75f);   // 深蓝（亮蓝×0.75）
            if (GUILayout.Button(L10n.T("恢复默认数值", "Reset values"), _optW100H24))
            {
                _targetShare = -1;
                _autoCalibText = "-0.3";
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            // 5b. 等比纬线自动宽度（免选档位，6.5.0）
            GUI.backgroundColor = new Color(0.41f, 0.75f, 0.47f);
            if (GUILayout.Button(L10n.T("5b·应用等比宽度阶梯（免选档位，宽度随纬线自动收窄）",
                "5b·Apply proportional-width ladder (auto width by latitude)"), _optH30))
            {
                ApplyAutoScaleProportional();
            }
            GUILayout.Label(L10n.T(
                "等比模式：宽度 = 当前拖放宽 × 各阶纬线圈 ÷ 机甲纬线圈，占纬线比例恒定；向两极自动收窄、向赤道放宽（封顶一圈）。",
                "Proportional mode: width = current drag width × target ring ÷ mecha ring; constant angular share, auto narrow toward poles, capped at one ring."),
                GUI.skin.label, Array.Empty<GUILayoutOption>());

            // ---------- 6. 去掉物流塔材料锁定（沙盒库存锁定） ----------
            GUI.backgroundColor = Color.white;   // 标题条定色：浅灰底不被前面控件残留色染花
            GUILayout.Label(L10n.T("── 6. 去掉物流塔材料锁定（沙盒库存锁定）──",
                "── 6. Remove station material lock (sandbox stock lock) ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = new Color(0.75f, 0.45f, 0.30f);          // 暗橙（亮橙×0.75）
            if (GUILayout.Button(L10n.T("6·去掉物流塔材料锁定", "6·Remove station material lock"), _optH30))
            {
                ApplyRemoveStationLock();
            }
            GUILayout.Label(L10n.T("去掉蓝图里物流塔的沙盒「材料锁定」（库存保持 keepMode 清零），去锁后再写回剪贴板。",
                "Removes the sandbox material lock from stations in the blueprint (keepMode cleared). Write back afterwards."),

                GUI.skin.label, Array.Empty<GUILayoutOption>());

            // ---------- 7. 手动写回剪贴板 ----------
            GUI.backgroundColor = Color.white;   // 标题条定色：浅灰底不被前面控件残留色染花
            GUILayout.Label(L10n.T("── 7. 写回剪贴板（必须手动点击）──",
                "── 7. Write back to clipboard (manual) ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            // 按钮不加 FlexibleSpace：在水平布局里自动拉伸到与 UI 同宽，文字居中
            GUI.backgroundColor = new Color(0.60f, 0.45f, 0.75f);          // 深紫（亮紫×0.75）
            if (GUILayout.Button(L10n.T("★★★ 7·写回剪贴板 ★★★", "★★★ 7·Write to clipboard ★★★"), _optH30))
            {
                WriteToClipboard();
            }
            GUILayout.Label(L10n.T("以上所有处理都只改内存，点击此按钮才会覆盖剪贴板。",
                "All edits are in-memory only — nothing touches the clipboard until you click this."),
                GUI.skin.label, Array.Empty<GUILayoutOption>());

            }
            else if (_uiTab == 3)
            {
            // ---------- 自动农场页（4.2.53c：红色警示 + 单列模式卡片，缩略图同宽 UI；m10884） ----------
            GUI.backgroundColor = Color.white;
            // 4.2.72：warnStyle / 四个模式标签原来每事件（每次 Layout/Repaint）new 一遍，
            // 滚个滚轮就产出一套 GUIStyle + 8 次 L10n 检查，现改为静态缓存（字号/语言变化才重建）。
            int warnKey = ScaledFont(GUI.skin.label, 14);
            if (_farmWarnStyle == null || _farmWarnStyleKey != warnKey)
            {
                _farmWarnStyle = new GUIStyle(GUI.skin.label);
                _farmWarnStyle.normal.textColor = new Color(0.95f, 0.25f, 0.25f, 1f);
                _farmWarnStyle.fontSize = 14;
                _farmWarnStyle.fontStyle = FontStyle.Bold;
                _farmWarnStyle.alignment = TextAnchor.MiddleCenter;
                _farmWarnStyleKey = warnKey;
            }
            // 语言热切换由 L10n.IsChinese 变化触发重建（每次一次 int 比较，无分配）
            bool farmZh = L10n.IsChinese;
            if (_farmLabels == null || _farmLabelsZh != farmZh)
            {
                _farmLabelsZh = farmZh;
                _farmLabels = new string[]
                {
                    L10n.T("① 无收集（只摆防御环）", "① None (defense ring only)"),
                    L10n.T("② 配送器全物品收集", "② Distributor: collect all items"),
                    L10n.T("③ 小塔全物品收集", "③ Small tower: collect all items"),
                    L10n.T("④ 小塔只收集黑雾6材料", "④ Small tower: fog materials only (6)")
                };
            }
            GUILayout.Label(L10n.T("根据机甲站位生成自动黑雾农场，注意机甲站位！",
                "Farm is generated at YOUR MECH position — mind where you stand!"), _farmWarnStyle, Array.Empty<GUILayoutOption>());
            // 单列：从上往下 ①→④，缩略图与按钮同宽并随界面缩放（旧版 456×188 写死）
            for (int mode = 0; mode < 4; mode++)
            {
                GUILayout.BeginVertical(Array.Empty<GUILayoutOption>());
                GUILayout.Label(AutoFogPenFeature.FarmThumbTex(mode), _optW456H188);
                GUI.backgroundColor = FarmModeColors[mode];
                if (GUILayout.Button(_farmLabels[mode], _optW456H26))
                {
                    AutoFogPenFeature.ExecuteCollectMode(mode);
                }
                GUILayout.Space(6f);
                GUILayout.EndVertical();
            }
            GUI.backgroundColor = Color.white;
            GUILayout.Label(L10n.T("Shift+Ctrl+Y 打开本页 · 点击模式按钮立即以机甲脚下为锚点执行摆放",
                "Shift+Ctrl+Y opens this page · click a mode to place (anchored at your mech)"), Array.Empty<GUILayoutOption>());
            }
            else if (_uiTab == 2)
            {
            // ---------- 快捷键修改页（原第 7 区，独立成页） ----------
            GUI.backgroundColor = Color.white;   // 标题条定色：浅灰底不被前面控件残留色染花
            GUILayout.Label(L10n.T("── 快捷键修改（点【修改】后输入新的按键--点【应用】完成修改）──",
                "── Hotkeys (click Edit, type the new keys -- click Apply to finish) ──"),
                HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            DrawHotkeySettings();

            // 回归线传送带间距开关（F9）—— 之前只能按 F9 或改 cfg，窗口里没有开关；
            // 误关后表现为「间距功能失效」且无处可见状态，这里补上总开关（与 F9 完全同步）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool spNow = TropicBeltSpacing.ModConfig.EnableSpacing != null && TropicBeltSpacing.ModConfig.EnableSpacing.Value;
            bool spNext = GUILayout.Toggle(spNow, L10n.T("回归线传送带间距（省料间距，快捷键 F9）",
                "Tropic belt spacing (material-saving spacing, hotkey F9)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (TropicBeltSpacing.ModConfig.EnableSpacing != null && spNext != spNow)
            {
                TropicBeltSpacing.ModConfig.EnableSpacing.Value = spNext;
                try { TropicBeltSpacing.ModConfig.Save(); } catch { }
                _status = L10n.T("回归线传送带间距已" + (spNext ? "开启" : "关闭") + "（已写入 TropicBeltSpacing.cfg）",
                    "Belt spacing turned " + (spNext ? "ON" : "OFF") + " (saved to TropicBeltSpacing.cfg)");
            }

            // 保持传送带高度开关（配合拉传送带时按住 Shift）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool keepH = GUILayout.Toggle(BuildFeatures.BeltKeepHeightEnable != null && BuildFeatures.BeltKeepHeightEnable.Value,
                L10n.T("拉传送带时按住 Shift 锁定层高 + 不吸附同 Z 传送带",
                    "Hold Shift while pulling belts: keep height + no same-Z snapping"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (BuildFeatures.BeltKeepHeightEnable != null && keepH != BuildFeatures.BeltKeepHeightEnable.Value)
            {
                BuildFeatures.SetBeltKeepHeight(keepH);
            }

            // 星球指北针开关（左下角星球缩略图上的紫色 N 指北针；Alt+N 也可切换）
           GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool cpNow = BuildFeatures.CompassEnable != null && BuildFeatures.CompassEnable.Value;
            bool cpNext = GUILayout.Toggle(cpNow, L10n.T("星球指北针（紫色 N 指向北极）",
                "Planet compass (purple N points to the pole)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (BuildFeatures.CompassEnable != null && cpNext != cpNow)
            {
                BuildFeatures.SetCompassEnable(cpNext);
            }
            // 星球电力显示开关（小地图左下角的发电性能/实时耗电数字；Alt+M 独立开关）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool pdNow = BuildFeatures.PowerDisplayEnable != null && BuildFeatures.PowerDisplayEnable.Value;
            bool pdNext = GUILayout.Toggle(pdNow, L10n.T("星球电力显示（发电性能/实时耗电数字）",
                "Stats overlay (power gen/consumption + favorites rows)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (BuildFeatures.PowerDisplayEnable != null && pdNext != pdNow)
            {
                BuildFeatures.SetPowerDisplay(pdNext);
                _status = L10n.T("星球电力显示已" + (pdNext ? "开启" : "关闭") + "（已写入 cfg）",
                    "Stats overlay turned " + (pdNext ? "ON" : "OFF") + " (cfg saved)");
            }
            // 建造秒完成开关（按背包判定：待建建筑缺料时自动从背包补料秒建成）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool ibfNow = InstantBuildFeature.Enabled;
            bool ibfNext = GUILayout.Toggle(ibfNow, L10n.T("建造秒完成（按背包判定：有料秒建成，缺料白影等待）",
                "Instant build (auto-refill missing items, finish instantly)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (ibfNext != ibfNow)
            {
                InstantBuildFeature.SetEnable(ibfNext);
                _status = L10n.T("建造秒完成已" + (ibfNext ? "开启" : "关闭") + "（已写入 cfg）",
                    "Instant build turned " + (ibfNext ? "ON" : "OFF") + " (cfg saved)");
            }

            // 建造师模式开关（免费建造，不扣背包物品）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool bmNow = BuildFeatures.BuilderModeEnable != null && BuildFeatures.BuilderModeEnable.Value;
            bool bmNext = GUILayout.Toggle(bmNow, L10n.T("建造师模式（免费建造不扣物品）",
                "Builder mode (free building, no item cost)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (BuildFeatures.BuilderModeEnable != null && bmNext != bmNow)
            {
                BuildFeatures.SetBuilderMode(bmNext);
            }

            // 传送带切割：功能开关（悬停传送带按快捷键断开连接，快捷键在上面修改）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool bcNow = BuildFeatures.BeltCutEnable != null && BuildFeatures.BeltCutEnable.Value;
            bool bcNext = GUILayout.Toggle(bcNow, L10n.T("传送带切割（悬停传送带按快捷键切割）",
                "Belt cutter (hover a belt, press hotkey to cut)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (BuildFeatures.BeltCutEnable != null && bcNext != bcNow)
            {
                BuildFeatures.SetBeltCutEnable(bcNext);
            }

            // 分拣器伸入开关（连接建筑时按住快捷键，整个爪子向建筑滑 0.27 格，头充分伸进端口）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool srmNow = BuildFeatures.InserterAdvanceOn;
            bool srmNext = GUILayout.Toggle(srmNow, L10n.T("分拣器伸入（连建筑按住快捷键向建筑滑0.27格）",
                "Sorter advance (hold hotkey while connecting: slide 0.27 grid)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (srmNext != srmNow)
            {
                BuildFeatures.SetInserterAdvance(srmNext);
            }

            // 批量拿取传送带货物开关（按住 Shift+Ctrl 左键点击，拿取该带及上游全部货物）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool bgNow = BeltGrabFeature.GetEnable();
            bool bgNext = GUILayout.Toggle(bgNow, L10n.T("批量拿取传送带货物（按住 Shift+Ctrl 左键拿取含上游货物）",
                "Belt cargo grab (hold Shift+Ctrl, left-click a belt to grab its and upstream cargo)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (bgNext != bgNow)
            {
                BeltGrabFeature.SetEnable(bgNext);
            }

            // 自动研究队列开关（重制版引擎：前置优先+官方材料链+开局生产科技+分层排队；快捷键 Ctrl+Shift+H 可改；独立版在装时自动休眠不显示）
            if (!AutoResearchQueueFeature.Asleep)
            {
                GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
                bool atqNow = AutoResearchQueueFeature.GetEnable();
                bool atqNext = GUILayout.Toggle(atqNow, L10n.T("自动研究队列（前置优先、材料链自动回退、分层排队，自动补满研究队列，快捷键开关）",
                    "Auto research queue (prereq-first, material-chain fallback, tiered auto-fill of the research queue; hotkey toggles)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(L10n.T("一键重排队列", "Re-sort queue"), _optW100H24))
                {
                    int rn = AutoResearchQueueFeature.ResortAll();
                    _status = rn >= 0
                        ? L10n.T("已按重制版规则重排研究队列：入队 " + rn + " 项（前置优先、材料链自动回退、蓝→红→黄→紫→绿→白分层）",
                            "Queue re-sorted by the remastered rules: " + rn + " queued (prereq-first, material-chain fallback, blue→red→yellow→purple→green→white)")
                        : L10n.T("重排失败：请先进入游戏存档", "Re-sort failed: load a save first");
                }
                GUILayout.EndHorizontal();
                if (atqNext != atqNow)
                {
                    AutoResearchQueueFeature.SetEnable(atqNext);
                    _status = L10n.T("自动研究队列已" + (atqNext ? "开启" : "关闭") + "（已写入 cfg）",
                        "Auto research queue turned " + (atqNext ? "ON" : "OFF") + " (cfg saved)");
                }
            }

            // 自动圈养黑雾开关（原 AutoFogPen 合并：Ctrl+Shift+Y 一键圈养阵；独立版在装时自动休眠不显示）
            if (!AutoFogPenFeature.Asleep)
            {
                GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
                bool afpNow = AutoFogPenFeature.GetEnable();
                bool afpNext = GUILayout.Toggle(afpNow, L10n.T("自动圈养黑雾（Ctrl+Shift+Y 一键圈养阵：信标+感应塔供电网+激光塔环）",
                    "Dark-fog ranch (Ctrl+Shift+Y builds the lure ring: signal tower + pylon grid + laser ring)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                if (afpNext != afpNow)
                {
                    AutoFogPenFeature.SetEnable(afpNext);
                    _status = L10n.T("自动圈养黑雾已" + (afpNext ? "开启" : "关闭") + "（已写入 cfg）",
                        "Dark-fog ranch turned " + (afpNext ? "ON" : "OFF") + " (cfg saved)");
                }
            }

            // 宇宙讯息功能（0.10.35.29642 官方宇宙讯息系统辅助：冷却立即完成/星图常亮/全部标记已找到）

            // 讯息领取冷却立即完成（同一 cfg 节，默认开：靠近讯息后不用等冷却直接领装饰）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool cmgCdNow = CosmicMsgGuideFeature.GetClearCooldown();
            bool cmgCdNext = GUILayout.Toggle(cmgCdNow, L10n.T("讯息领取冷却立即完成（靠近宇宙讯息后无需等约 1 小时冷却，直接领取装饰）",
                "Instant message reward (skip the ~1 h cooldown after approaching a cosmic message and grab the decoration right away)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (cmgCdNext != cmgCdNow)
            {
                CosmicMsgGuideFeature.SetClearCooldown(cmgCdNext);
                _status = L10n.T("讯息领取冷却立即完成已" + (cmgCdNext ? "开启" : "关闭") + "（已写入 cfg）",
                    "Instant message reward turned " + (cmgCdNext ? "ON" : "OFF") + " (cfg saved)");
            }

            // 一键领取全部讯息装饰（调用原版 TryCollectDecoration，ignoreDistance=true 全银河领取）
            // 同行左侧 = 星图常亮开关（仅对已找到的讯息生效，与 cfg「星图常亮显示已找到讯息」同源）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool cmgSaNow = CosmicMsgGuideFeature.GetStarmapAlways();
            bool cmgSaNext = GUILayout.Toggle(cmgSaNow, L10n.T("星图常亮（已找到的讯息按原版标记常亮）",
                "Starmap always-on (found messages keep the vanilla marker)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            if (GUILayout.Button(L10n.T("一键领取全部讯息/装饰品", "Collect all messages & decorations"), _optW100H24))
            {
                int n = CosmicMsgGuideFeature.CollectAllDecorations();
                _status = n >= 0
                    ? L10n.T("已领取 " + n + " 条讯息/装饰品的装饰奖励（冷却清零状态下可再次点击重复领取）",
                        "Collected decoration rewards from " + n + " message(s)/decoration(s) (click again to collect repeatedly while cooldown is zeroed)")
                    : L10n.T("领取失败：请先进入游戏存档", "Collect failed: load a save first");
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (cmgSaNext != cmgSaNow)
            {
                CosmicMsgGuideFeature.SetStarmapAlways(cmgSaNext);
                _status = L10n.T("星图常亮已" + (cmgSaNext ? "开启" : "关闭") + "（已写入 cfg）",
                    "Starmap always-on turned " + (cmgSaNext ? "ON" : "OFF") + " (cfg saved)");
            }

            // —— 蓝图回归线自由摆放（合并自独立模组 BPTropicFree 1.4.0）：总开关 + 两个子开关 ——
            GUI.backgroundColor = Color.white;   // 标题条定色：浅灰底不被前面控件残留色染花
            GUILayout.Label(L10n.T("── 蓝图回归线自由摆放（BPTropicFree）──",
                "── Free placement across tropics (BPTropicFree) ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool tfNow = BPTropicFree.TropicFreeFeature.Enabled;
            bool tfNext = GUILayout.Toggle(tfNow, L10n.T("蓝图回归线自由摆放（快捷键开关，默认Alt+U）",
                "Free placement across tropics (toggle hotkey, default Alt+U)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (tfNext != tfNow)
            {
                BPTropicFree.TropicFreeFeature.SetEnable(tfNext);
                _status = L10n.T("蓝图回归线自由摆放已" + (tfNext ? "开启" : "关闭") + "（已写入 BPTropicFree.cfg）",
                    "Free placement turned " + (tfNext ? "ON" : "OFF") + " (saved to BPTropicFree.cfg)");
            }

            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool tfIgNow = BPTropicFree.TropicFreeFeature.IgnoreLimits;
            bool tfIgNext = GUILayout.Toggle(tfIgNow, L10n.T("无视回归线（放行45~48与平台越界、跳过吸附）",
                "Ignore tropic limits (allow 45~48, platform bounds, skip snapping)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (tfIgNext != tfIgNow)
            {
                BPTropicFree.TropicFreeFeature.SetIgnoreLimits(tfIgNext);
                _status = L10n.T("无视回归线限制已" + (tfIgNext ? "开启" : "关闭") + "（已写入 BPTropicFree.cfg）",
                    "Ignore-limits turned " + (tfIgNext ? "ON" : "OFF") + " (saved to BPTropicFree.cfg)");
            }

            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool tfUgNow = BPTropicFree.TropicFreeFeature.UniformGrid;
            bool tfUgNext = GUILayout.Toggle(tfUgNow, L10n.T("锁死蓝图大小（刚性摆放，纬度1/cos补偿）",
                "Lock blueprint size (rigid placement, 1/cos latitude compensation)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (tfUgNext != tfUgNow)
            {
                BPTropicFree.TropicFreeFeature.SetUniformGrid(tfUgNext);
                _status = L10n.T("锁死蓝图大小已" + (tfUgNext ? "开启" : "关闭") + "（已写入 BPTropicFree.cfg）",
                    "Lock-size turned " + (tfUgNext ? "ON" : "OFF") + " (saved to BPTropicFree.cfg)");
            }

            // —— 重置所有快捷键：全部恢复出厂默认并写回各自 cfg（IMGUI 页签 1 底部）——
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            Color rkBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.78f, 0.32f, 0.32f);   // 红 = 破坏性操作
            if (GUILayout.Button(L10n.T("重置所有快捷键", "Reset all hotkeys"), _optH26))
            {
                int okCount = DSPMiaoToolbox.HotkeyHub.ResetAll();
                SaveQuiet();
                _ugHkNextAt = 0f;   // UGUI 热键行文本立即刷新
                _status = L10n.T("已恢复全部默认快捷键（" + okCount + " 项，已写入各模组 cfg）",
                    "All hotkeys restored to defaults (" + okCount + " items, written to each module's cfg)");
            }
            GUI.backgroundColor = rkBg;
            GUILayout.EndHorizontal();
            }
            else if (_uiTab == 4)
            {
            // ---------- 自动航路页（4.3.9 合并自 DSPAutoRoute：只保留页签，无快捷键、无独立面板） ----------
            GUI.backgroundColor = Color.white;
            GUILayout.Label(L10n.T("── 自动航路（就近配发 · 只动自有航路）──",
                "── Auto route (nearest-first · own routes only) ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            if (AutoRouteFeature.StandalonePresent)
            {
                GUILayout.Label(L10n.T("检测到独立版 DSPAutoRoute：本页只做只读展示（不再挂补丁，避免两份逻辑各自增删航路）",
                    "Standalone DSPAutoRoute detected — this page is read-only (no patches)."),
                    GUI.skin.label, Array.Empty<GUILayoutOption>());
            }

            // 两个动作按钮
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUI.backgroundColor = AutoRouteLogic.Running ? new Color(0.55f, 0.45f, 0.20f) : new Color(0.41f, 0.75f, 0.47f);
            if (GUILayout.Button(AutoRouteLogic.Running ? L10n.T("配发中…", "Assigning…") : L10n.T("立即配发", "Assign now"), _optH26))
            {
                AutoRouteLogic.RequestManual();
            }
            GUI.backgroundColor = new Color(0.75f, 0.55f, 0.25f);
            if (GUILayout.Button(L10n.T("恢复官方默认", "Restore vanilla"), _optH26))
            {
                AutoRouteFeature.RestoreDefaults();
            }
            GUI.backgroundColor = Color.white;
            GUILayout.EndHorizontal();
            GUILayout.Label(L10n.T("左：按当前供需增删自有 [auto] 航路（玩家手动航路永不删）   右：清除全部自有航路并把倍率复位为 1",
                "Left: add/remove own [auto] routes only.  Right: remove all own routes and reset multiplier to 1."),
                GUI.skin.label, Array.Empty<GUILayoutOption>());

            // 自动配发开关
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool arAuto = AutoRouteFeature.AutoEnabled;
            bool arAutoNext = GUILayout.Toggle(arAuto, L10n.T("自动配发（每 30 秒自动增删一次，只动自有航路）",
                "Auto-assign (every 30 s, own routes only)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (arAutoNext != arAuto) AutoRouteFeature.SetAuto(arAutoNext);

            // 忽略气态采集站
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool arIgn = AutoRouteFeature.IgnoreCollectors;
            bool arIgnNext = GUILayout.Toggle(arIgn, L10n.T("忽略气态采集站（只是不当供应源，≠ 不去气态拿货）",
                "Ignore gas collectors (not a supply source; demand still gets routes)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (arIgnNext != arIgn) AutoRouteFeature.SetIgnoreCollectors(arIgnNext);

            // 轮询倍率
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUILayout.Label(L10n.T("轮询倍率", "Dispatch mult"), new GUILayoutOption[] { GUILayout.Width(72f) });
            int arMult = Mathf.RoundToInt(GUILayout.HorizontalSlider(AutoRouteFeature.Mult,
                AutoRouteFeature.MinMult, AutoRouteFeature.MaxMult, new GUILayoutOption[] { GUILayout.Width(240f) }));
            GUILayout.Label("x" + AutoRouteFeature.Mult, new GUILayoutOption[] { GUILayout.Width(44f) });
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (arMult != AutoRouteFeature.Mult) AutoRouteFeature.SetMult(arMult);
            GUILayout.Label(L10n.T("1 = 原生；越大派船轮询越慢、越省 CPU；只慢派船，不改航线本身",
                "1 = vanilla; higher = slower dispatch polling and less CPU; routes themselves unchanged."),
                GUI.skin.label, Array.Empty<GUILayoutOption>());

            // 状态 + 自有航路列表
            GUILayout.Label(L10n.T("自动:", "Auto:") + (AutoRouteFeature.AutoEnabled ? L10n.T("开", "ON") : L10n.T("关", "OFF"))
                + " · " + L10n.T("忽略采集站:", "Ignore collectors:")
                + (AutoRouteFeature.IgnoreCollectors ? L10n.T("开", "ON") : L10n.T("关", "OFF"))
                + " · " + L10n.T("自有航路 ", "Own routes ") + AutoRouteLogic.OwnRouteCount
                + "\n" + (AutoRouteLogic.LastResult ?? ""), GUI.skin.label, Array.Empty<GUILayoutOption>());
            GUILayout.Label(L10n.T("自有航路（", "Own routes (") + AutoRouteLogic.RouteLineTotal + L10n.T(" 条，滚动列表请用 UGUI 界面）",
                " total — see the UGUI window for the scrollable list)"), GUI.skin.label, Array.Empty<GUILayoutOption>());
            string[] arLines = AutoRouteLogic.RouteLines;
            int arShown = arLines != null ? arLines.Length : 0;
            if (arShown == 0)
            {
                GUILayout.Label(L10n.T("（没有本功能创建的航路）", "(no routes created by this feature)"),
                    GUI.skin.label, Array.Empty<GUILayoutOption>());
            }
            else if (_uiTab == 5)
            {
            // ---------- 宠物页（4.8.0 合并自 DSPMiaoPet：无独立浮窗/F8 热键，配置并入主 cfg） ----------
            PetTab.DrawImgui();
            }
            else
            {
                int arCap = arShown > 40 ? 40 : arShown;
                for (int i = 0; i < arCap; i++) GUILayout.Label(arLines[i], GUI.skin.label, Array.Empty<GUILayoutOption>());
                if (arShown > arCap)
                {
                    GUILayout.Label(L10n.T("… 其余 " + (arShown - arCap) + " 条见 UGUI 窗口的滚动列表（本页为兜底界面）",
                        "… remaining " + (arShown - arCap) + " in the UGUI scroll list (this is the fallback view)"),
                        GUI.skin.label, Array.Empty<GUILayoutOption>());
                }
            }
            }
            else
            {
            // ---------- 戴森球设置页（3.6.23：轨道计算器内嵌渲染——UGUI 版内嵌页签容器，IMGUI 版走同一套逻辑访问器） ----------
            GUI.backgroundColor = Color.white;
            GUILayout.Label(L10n.T("── 戴森球设置（轨道计算器）──",
                "── Dyson Sphere (Orbit Calculator) ──"), HeaderBoxStyle(), Array.Empty<GUILayoutOption>());
            OrbitCalcUI oc = OrbitCalcUI.Instance;
            if (oc == null)
            {
                GUILayout.Label(L10n.T("（轨道计算器模块未加载）", "(Orbit calculator module not loaded)"),
                    GUI.skin.label, Array.Empty<GUILayoutOption>());
            }
            else
            {
                GUILayout.Label(oc.PlanetInfoText(), GUI.skin.label, Array.Empty<GUILayoutOption>());
                string[] subTabs =
                {
                    L10n.T("戴森云规划", "Cloud planner"), L10n.T("戴森球生成", "Sphere builder"),
                    L10n.T("射线角度计算器", "Ray calculator"), L10n.T("轨道弹射计算器", "Ejector calculator"),
                    L10n.T("建设进度", "Build progress"),
                };
                oc.SubTab = GUILayout.SelectionGrid(oc.SubTab, subTabs, 5, GUI.skin.button);
                switch (oc.SubTab)
                {
                    case 0: // 戴森云规划（m17622：按钮常驻——它正是"无云→生成云"的入口）
                    {
                        string info = oc.CloudInfoText();
                        GUILayout.Label(info ?? L10n.T(
                            "当前恒星还没有戴森云数据——直接点下方按钮即可一键生成（首次会自动创建戴森球数据）。",
                            "This star has no dyson cloud yet — click the button below to generate one (first click creates the sphere data)."),
                            GUI.skin.label, Array.Empty<GUILayoutOption>());
                        if (GUILayout.Button(L10n.T(
                                "一键生成 20 轨道均匀戴森云（斐波那契分布，含官方轨道 #1，单击直接执行）",
                                "One-click 20-orbit uniform cloud (Fibonacci, incl. official orbit #1, single click runs)"), _optH26))
                            oc.RunCloudPlan();
                        GUILayout.Label(OrbitCalcUI.CloudDescText, GUI.skin.label, Array.Empty<GUILayoutOption>());
                        string sailLife = OrbitCalcUI.SailLifeText(); // m17854：帆寿命绿字（跟随科技）
                        if (sailLife != null)
                        {
                            GUI.contentColor = new Color(0.45f, 0.92f, 0.50f);
                            GUILayout.Label(sailLife, GUI.skin.label, Array.Empty<GUILayoutOption>());
                            GUI.contentColor = Color.white;
                        }
                        GUILayout.Label(OrbitCalcUI.CloudFibText, GUI.skin.label, Array.Empty<GUILayoutOption>());
                        break;
                    }
                    case 1: // 戴森球生成
                    {
                        int maxL = oc.LayerMax;
                        // 4.2.72：旧实现每次事件（重绘 + 每次 Layout）都 new string[maxL] 并逐个拼
                        // "层号 ●"（LayerMax 可达 15，一次最多 30 个临时串）→ 戴森球页滚动即持续 GC。
                        // 改为静态缓存：仅当层数变化或「某层是否占用」位图变化时才重建。
                        uint occMask = 0u;
                        for (int n = 1; n <= maxL && n <= 32; n++) if (oc.LayerOccupied(n)) occMask |= (1u << (n - 1));
                        if (_orbitLayerNames == null || _orbitLayerMax != maxL || _orbitLayerMask != occMask)
                        {
                            _orbitLayerMax = maxL;
                            _orbitLayerMask = occMask;
                            _orbitLayerNames = new string[maxL];
                            for (int n = 1; n <= maxL; n++)
                                _orbitLayerNames[n - 1] = (occMask & (1u << (n - 1))) != 0 ? n + " ●" : n.ToString(CultureInfo.InvariantCulture);
                        }
                        int drawSel = Mathf.Clamp(oc.SphereLayerSel - 1, 0, maxL - 1);
                        int picked = GUILayout.SelectionGrid(drawSel, _orbitLayerNames, 5, GUI.skin.button);
                        if (picked + 1 != oc.SphereLayerSel) oc.SphereLayerSel = picked + 1;   // 0=未选在网格里表达不了，点击即选中
                        GUILayout.Label(oc.SphereInfoText() ?? L10n.T(
                            "当前恒星还没有戴森球数据——选好层级直接点下方按钮即可（首次粘贴会自动创建戴森球数据）。",
                            "This star has no dyson sphere yet — pick a layer and click below (first paste creates the sphere data)."),
                            GUI.skin.label, Array.Empty<GUILayoutOption>());
                        string stressWarn = OrbitCalcUI.StressWarnText(); // m17810：应力等级不足红字
                        if (stressWarn != null)
                        {
                            GUI.contentColor = new Color(1f, 0.45f, 0.42f);
                            GUILayout.Label(stressWarn, GUI.skin.label, Array.Empty<GUILayoutOption>());
                            GUI.contentColor = Color.white;
                        }
                        if (GUILayout.Button(L10n.T("粘贴蓝图生成戴森球层（60节点足球，单击直接执行）",
                            "Paste blueprint as a new sphere layer (60-node football, single click runs)"), _optH26))
                            oc.RunPaste();
                        GUI.backgroundColor = new Color(0.9f, 0.45f, 0.4f);
                        if (GUILayout.Button(L10n.T("删除所选层（点选 ● 层后单击执行，后台线程释放防卡顿）",
                            "Delete selected layer (pick a ● layer then click; freed on background thread)"), _optH26))
                            oc.RunDelete();
                        GUI.backgroundColor = new Color(0.95f, 0.82f, 0.25f); // m18286：停转按钮黄色（用户指定）
                        if (GUILayout.Button(L10n.T("戴森球不旋转（角速度=0，对所有已生成层生效）",
                            "Stop sphere rotation (angular speed = 0, applies to all existing layers)"), _optH26))
                            oc.RunStopRotation();   // m18217（用户）：一键停转
                        GUI.backgroundColor = Color.white;
                        GUILayout.Label(OrbitCalcUI.SphereDescText, GUI.skin.label, Array.Empty<GUILayoutOption>());
                        if (!string.IsNullOrEmpty(oc.LogText)) GUILayout.Label(oc.LogText, GUI.skin.label, Array.Empty<GUILayoutOption>());
                        break;
                    }
                    case 2: // 射线角度计算器
                    {
                        // m07572/m07797（用户）：对日角度计算间隔滑块 1~30，默认 1=每帧重算（原版）。
                        // 节流 PowerGeneratorComponent.EnergyCap_Gamma_Req：每站每 N tick 才真正重算方向匹配，计算量 ≈1/N。
                        if (!_gammaRateSliderInit)
                        {
                            _gammaRateSlider = GammaAngleRateFeature.Rate;   // 跟随 cfg（含外部改 cfg 后开窗）
                            _gammaRateSliderInit = true;
                        }
                        int curRate = Mathf.RoundToInt(_gammaRateSlider);
                        if (GammaAngleRateFeature.SashEnabled)
                        {
                            GUILayout.Label(L10n.T(
                                "检测到 SampleAndHoldSim：其自带 gamma 降频，本滑条自动让位（不生效）",
                                "SampleAndHoldSim detected: it already throttles gamma — this slider yields (inactive)"),
                                GUI.skin.label, Array.Empty<GUILayoutOption>());
                        }
                        else
                        {
                        GUILayout.Label(L10n.T(
                            "对日角度计算间隔：" + curRate + " tick（1=每帧重算·原版；越大越省 CPU）",
                            "Sun-angle recompute interval: " + curRate + " ticks (1 = every frame, vanilla; higher saves CPU)"),
                            GUI.skin.label, Array.Empty<GUILayoutOption>());
                        }
                        float newRate = GUILayout.HorizontalSlider(_gammaRateSlider, GammaAngleRateFeature.MinRate,
                            GammaAngleRateFeature.MaxRate);
                        if (Mathf.RoundToInt(newRate) != curRate)
                        {
                            _gammaRateSlider = Mathf.Clamp(Mathf.RoundToInt(newRate), GammaAngleRateFeature.MinRate, GammaAngleRateFeature.MaxRate);
                            GammaAngleRateFeature.SetRate(Mathf.RoundToInt(_gammaRateSlider));
                        }
                        if (GUILayout.Button(L10n.T("计算本行星射线接收器最优经纬度（单日平均·当前季节，720 时刻）",
                            "Compute optimal receiver latitude for this planet (single-day avg · current season, 720 samples)"), _optH26))
                            oc.CalcGamma();
                        ScanOutput go = oc.GammaOutput;
                        if (go != null)
                        {
                            DrawLatBandsImGUI(go, OrbitCalcUI.BandsHeaderGamma);
                            GUILayout.Label(go.advice, GUI.skin.label, Array.Empty<GUILayoutOption>());
                            string est = oc.GammaEstimateText();
                            if (est != null) GUILayout.Label(est, GUI.skin.label, Array.Empty<GUILayoutOption>());
                        }
                        break;
                    }
                    default: // 轨道弹射计算器
                    {
                        oc.RefreshOrbitList();
                        var labels = oc.OrbitLabels;
                        if (labels.Count == 0)
                        {
                            GUILayout.Label(L10n.T("（戴森云为空——先到『戴森云规划』生成轨道）",
                                "(Cloud empty — generate orbits in the Cloud planner tab first)"),
                                GUI.skin.label, Array.Empty<GUILayoutOption>());
                        }
                        else
                        {
                            string[] arr = new string[labels.Count];   // 项目自带 StringConversion.ToArray 扩展签名不同，手动拷贝
                            for (int i = 0; i < arr.Length; i++) arr[i] = labels[i];
                            oc.OrbitSel = GUILayout.SelectionGrid(Mathf.Clamp(oc.OrbitSel, 0, arr.Length - 1),
                                arr, 5, GUI.skin.button);
                        }
                        bool all = GUILayout.Toggle(oc.AllOrbits, L10n.T(
                            "综合已规划全部轨道计算（≤20 层自动轨道逐层窗口占比取均值，忽略上方单选；默认）",
                            "Aggregate all planned orbits (mean window share across ≤20 auto orbits; ignores single selection; default)"));
                        if (all != oc.AllOrbits) oc.AllOrbits = all;
                        bool occ = GUILayout.Toggle(oc.OcclusionOn, L10n.T(
                            "考虑行星遮挡（包络 半径+120 m，与游戏本体一致）",
                            "Account for planet occlusion (envelope radius+120 m, same as the game)"));
                        if (occ != oc.OcclusionOn) oc.OcclusionOn = occ;
                        if (GUILayout.Button(L10n.T("计算本行星轨道弹射器最优经纬度（全年窗口占比，720 时刻）",
                            "Compute optimal ejector silo latitude for this planet (yearly window share, 720 samples)"), _optH26))
                            oc.CalcEjector();
                        ScanOutput eo = oc.EjectorOutput;
                        if (eo != null)
                        {
                            DrawLatBandsImGUI(eo, OrbitCalcUI.BandsHeaderEjector);
                            GUILayout.Label(eo.advice, GUI.skin.label, Array.Empty<GUILayoutOption>());
                        }
                        break;
                    }
                    case 4: // 戴森球建设进度（UGUI 版同款数据：总体/结构点数/细胞点数三条百分比）
                    {
                        List<OrbitCalcUI.ProgSys> sys = oc.ProgressSystems();
                        if (sys == null || sys.Count == 0)
                        {
                            GUILayout.Label(L10n.T(
                                "当前存档还没有任何戴森球——造出第一个节点后再来这里看建设进度。",
                                "No dyson sphere in this save yet — come back once the first node exists."),
                                GUI.skin.label, Array.Empty<GUILayoutOption>());
                            break;
                        }
                        oc.ProgressSel = Mathf.Clamp(oc.ProgressSel, 0, sys.Count - 1);
                        string[] sysNames = new string[sys.Count];
                        for (int i = 0; i < sys.Count; i++) sysNames[i] = sys[i].Name;
                        int pickedSys = GUILayout.SelectionGrid(oc.ProgressSel, sysNames, 5, GUI.skin.button);
                        if (pickedSys != oc.ProgressSel) oc.ProgressSel = pickedSys;
                        DysonSphere selSphere = oc.ProgressSelectedSphere();
                        if (selSphere != null)
                        {
                            OrbitCalcUI.SpherePcts(selSphere, out float pAll, out float pSt, out float pCe);
                            DrawProgressImGUI(L10n.T("总体", "Overall"), pAll);
                            DrawProgressImGUI(L10n.T("结构点数", "Structure"), pSt);
                            DrawProgressImGUI(L10n.T("细胞点数", "Cell"), pCe);
                            GUILayout.Label(oc.ProgressDetailText(), GUI.skin.label, Array.Empty<GUILayoutOption>());
                        }
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(oc.StatusText)) GUILayout.Label(oc.StatusText, GUI.skin.label, Array.Empty<GUILayoutOption>());
            }
            }

            GUILayout.Space(4f * EffScale);
            // 结果提示：只在有内容时显示（空闲状态不再显示“按快捷键打开/关闭本窗口”之类的提示）
            if (!string.IsNullOrEmpty(_status))
            {
                GUILayout.Label(_status, Array.Empty<GUILayoutOption>());
            }

            // 量出当前页签内容的基准高度（Layout 阶段才有意义），按页签缓存：
            // 分辨率驱动的缩放用「两页基准高度的较大者」做参考，切页/状态行增减都不影响窗口与字号。
            if (Event.current != null && Event.current.type == EventType.Layout)
            {
                Rect lastRect = GUILayoutUtility.GetLastRect();
                if (lastRect.yMax > 50f && _scroll.y <= 0.5f)
                {
                    _measuredContent = lastRect.yMax;
                    float baseH = _measuredContent / Mathf.Max(0.05f, EffScale);
                    if (baseH > 400f && baseH < 3000f && _uiTab >= 0 && _uiTab < _tabBaseH.Length)
                    {
                        _tabBaseH[_uiTab] = baseH;
                    }
                }

                // ★ 分辨率驱动缩放：内容大小跟分辨率走（分辨率越高内容越大、越低越小）。
                //   fitScale = 屏幕可用高度 ÷ 内容基准高度（两页取较大者，未测量前回退配置值），限 0.45~1.6。
                //   窗口高度=屏幕可用高度（见 ClampWindowRect），内容超出窗口的极端情况由滚动视图兜底。
                float reference = Mathf.Max(_tabBaseH[0], Mathf.Max(_tabBaseH[1], _tabBaseH[2]));
                if (reference < 400f) reference = Mathf.Max(400f, _uiHeight);
                float avail = Mathf.Max(240f, Screen.height - 64f);
                float fit = Mathf.Clamp(avail / reference, 0.45f, 1.6f);
                float newFit = Mathf.Round(fit * 200f) / 200f;   // 0.005 步进：收敛后不再触发重建
                if (Mathf.Abs(newFit - _fitScale) > 0.004f)
                {
                    _fitScale = newFit;
                    BuildGuiStyles();      // 字号/尺寸按新缩放重建
                    ClampWindowRect(false);
                }
            }

            GUILayout.EndScrollView();
            GUILayout.EndVertical();
            }
            finally
            {
            // 还原字体/边距与 box 内边距（同一帧里其它 GUI 不受影响）；并复位背景色，
            // 防止页签最后设置的紫色背景跨事件残留染色下一个事件的控件与其它 OnGUI 界面
            GUI.skin.label.fontSize = oldLabelFont;
            GUI.skin.box.fontSize = oldBoxFont;
            GUI.skin.button.fontSize = oldBtnFont;
            GUI.skin.textField.fontSize = oldFieldFont;
            GUI.skin.box.padding = _skinBoxPadBackup;
            GUI.skin.label.margin = _skinLabelMarginBackup;
            GUI.skin.box.margin = _skinBoxMarginBackup;
            GUI.skin.button.margin = _skinBtnMarginBackup;
            GUI.skin.textField.margin = _skinFieldMarginBackup;
            GUI.backgroundColor = Color.white;
            }
        }

        /// <summary>
        /// 一行“标签 + 输入框”。输入框用固定宽度，所以窗口被缩放或拉宽时
        /// 输入框自身尺寸都保持锁定，不会被拉长压扁，版式也不会跳。
        /// </summary>
        private int _summarySteps = -1;

        /// <summary>刷新“已偏移 N 次”的那行文字（只在计数变化时调用）。</summary>
        private void RefreshOffsetSummary()
        {
            _offsetSummary = string.Format(
                CultureInfo.InvariantCulture,
                DSPBlueprintOffset.L10n.T("已偏移 {0} 次，累计净偏移：({1:F4}, {2:F4}, {3:F4})", "Applied {0} times, net offset: ({1:F4}, {2:F4}, {3:F4})"),
                _appliedSteps, _sumX, _sumY, _sumZ);
        }

        /// <summary>把角度归一到 [0,360)（保留 4 位小数），避免负角度导致爪子朝向数据异常。</summary>
        private static float NormalizeAngle(float deg)
        {
            float a = deg % 360f;
            if (a < 0f) a += 360f;
            float r = Round4(a);
            if (r >= 360f) r -= 360f;   // float32 下 (-1e-5f + 360f) == 360f，会返回 360 越界
            return r;
        }

        /// <summary>三个“短标签 + 窄输入框”挤在一行（省高度）。</summary>
        private void DrawThreeFields(string l1, ref string v1, string l2, ref string v2, string l3, ref string v3)
        {
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUILayout.Label(l1, _optWLabel32);
            v1 = GUILayout.TextField(v1, _optWField92);
            GUILayout.Label(l2, _optWLabel32);
            v2 = GUILayout.TextField(v2, _optWField92);
            GUILayout.Label(l3, _optWLabel32);
            v3 = GUILayout.TextField(v3, _optWField92);
            GUILayout.EndHorizontal();
        }

        /// <summary>两个“标签 + 输入框”挤在一行。</summary>
        private void DrawTwoFields(string l1, ref string v1, string l2, ref string v2)
        {
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUILayout.Label(l1, _optWLabel64);
            v1 = GUILayout.TextField(v1, _optWField120);
            GUILayout.Label(l2, _optWLabel64);
            v2 = GUILayout.TextField(v2, _optWField120);
            GUILayout.EndHorizontal();
        }

        private void DrawFieldRow(string label, ref string value)
        {
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUILayout.Label(label, _optW90);
            value = GUILayout.TextField(value, _optWField);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        // ==================== 7. 快捷键设置（合并版：各功能统一修改） ====================

        /// <summary>每行输入框当前显示的文本。</summary>
        private string[] _hkTexts;
        /// <summary>「蓝图拖拽复制上限」输入框当前显示的文本。</summary>
        private string _dragLimitText;
        /// <summary>「蓝图拖拽复制上限」最后同步/应用的官方值（用于外部变化跟随）。</summary>
        private int _dragLimitCanonical = -1;
        /// <summary>「气态采集站摆放数量」输入框当前显示的文本（合并自 DSPGasCollectorPlacer）。</summary>
        private string _gasCountText;
        /// <summary>每行最后一次同步/应用的“官方值”：输入框内容等于它时才允许被外部修改自动刷新，避免覆盖玩家正在输入的内容。</summary>
        private string[] _hkCanonical;
        /// <summary>外部值刷新节流（GetText 会分配字符串，Layout 事件 + 每秒 2 次足够）。</summary>
        private float _hkRefreshAt = -99f;

        /// <summary>可自动换行的勾选框样式（懒创建；GUIStyle 只能在 OnGUI 里创建）。</summary>
        private GUIStyle ToggleWrapStyle()
        {
            if (_toggleWrapStyle == null)
            {
                try { _toggleWrapStyle = new GUIStyle(GUI.skin.toggle) { wordWrap = true }; }
                catch { return GUI.skin != null ? GUI.skin.toggle : null; }
            }
            return _toggleWrapStyle;
        }

        /// <summary>可自动换行的说明标签样式（懒创建；气态采集站摆放说明/状态行用）。</summary>
        private GUIStyle _gasWrapLabelStyle;
        private GUIStyle WrapLabelStyle()
        {
            if (_gasWrapLabelStyle == null)
            {
                try { _gasWrapLabelStyle = new GUIStyle(GUI.skin.label) { wordWrap = true }; }
                catch { return GUI.skin != null ? GUI.skin.label : null; }
            }
            return _gasWrapLabelStyle;
        }

        private void DrawHotkeySettings()
        {
            DSPMiaoToolbox.HotkeyHub.Entry[] entries = DSPMiaoToolbox.HotkeyHub.Entries;
            if (_hkTexts == null || _hkTexts.Length != entries.Length)
            {
                _hkTexts = new string[entries.Length];
                _hkCanonical = new string[entries.Length];
                for (int i = 0; i < entries.Length; i++)
                {
                    _hkTexts[i] = _hkCanonical[i] = entries[i].GetText();
                }
            }

            // 外部修改跟随（如 r2modman 改 cfg）只在 Layout 事件做，且每 0.5 秒最多一次；
            // OnGUI 一帧会进多次（Layout/Repaint/事件），不节流的话每帧都要 ToString 分配。
            bool refresh = false;
            if (Event.current != null && Event.current.type == EventType.Layout
                && Time.realtimeSinceStartup - _hkRefreshAt >= 0.5f)
            {
                _hkRefreshAt = Time.realtimeSinceStartup;
                refresh = true;
            }

            for (int i = 0; i < entries.Length; i++)
            {
                DSPMiaoToolbox.HotkeyHub.Entry e = entries[i];
                // 玩家没有编辑这一行时跟随外部变化；一旦开始编辑则以玩家输入为准
                if (refresh && string.Equals(_hkTexts[i], _hkCanonical[i], StringComparison.Ordinal))
                {
                    string now = e.GetText();
                    if (!string.Equals(now, _hkCanonical[i], StringComparison.Ordinal))
                    {
                        _hkTexts[i] = _hkCanonical[i] = now;
                    }
                }

                GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
                GUILayout.Label(DSPBlueprintOffset.L10n.T(e.Label, e.LabelEn),
                    e.Label != null && e.Label.Length > 9 ? _optWLabelWide : _optWLabel130);
                _hkTexts[i] = GUILayout.TextField(_hkTexts[i], Array.Empty<GUILayoutOption>());
                Color hkBg = GUI.backgroundColor;
                GUI.backgroundColor = ApplyGreen;          // 「应用」统一绿色
                if (GUILayout.Button(DSPBlueprintOffset.L10n.T("应用", "Apply"), _optW48H24))
                {
                    KeyCode main;
                    KeyCode[] mods;
                    if (DSPMiaoToolbox.HotkeyHub.TryParse(_hkTexts[i], out main, out mods))
                    {
                        string canonical = e.TrySet(main, mods);
                        if (canonical != null)
                        {
                            _hkTexts[i] = _hkCanonical[i] = canonical;
                            _status = DSPBlueprintOffset.L10n.T(
                                "已保存：" + e.Label + " → " + canonical + "（已写入 cfg，立即生效）",
                                "Saved: " + e.LabelEn + " → " + canonical + " (cfg written, effective immediately)");
                        }
                        else
                        {
                            _status = DSPBlueprintOffset.L10n.T(
                                "保存失败：" + e.Label + "（对应功能未加载成功，无法写入）",
                                "Save failed: " + e.LabelEn + " (target module not loaded, cannot write)");
                        }
                    }
                    else
                    {
                        _status = DSPBlueprintOffset.L10n.T(
                            "快捷键无效：「" + _hkTexts[i] + "」（示例：F9、LeftAlt + Alpha5、LeftControl + LeftShift + K）",
                            "Invalid hotkey: \"" + _hkTexts[i] + "\" (examples: F9, LeftAlt + Alpha5, LeftControl + LeftShift + K)");
                    }
                }
                GUI.backgroundColor = hkBg;
                GUILayout.EndHorizontal();
            }

            // 大矿机全球自动摆放：卫星配电站自动配套开关（紧跟热键行下方，摆放完成后每台旁自动摆一座）
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool gmpStNow = GiantMinerPlacerFeature.GetAutoPowerStation();
            bool gmpStNext = GUILayout.Toggle(gmpStNow, L10n.T("大矿机旁自动摆放卫星配电站（全球摆完自动配套，可在配置文件关）",
                "Auto satellite substation next to placed giant miners (placed after the global sweep; can be disabled in the config file)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (gmpStNext != gmpStNow)
            {
                GiantMinerPlacerFeature.SetAutoPowerStation(gmpStNext);
                _status = L10n.T("大矿机卫星配电站自动配套已" + (gmpStNext ? "开启" : "关闭") + "（下次摆放生效）",
                    "Giant miner auto satellite substation turned " + (gmpStNext ? "ON" : "OFF") + " (applies to the next sweep)");
            }

            // —— 无敌开关（机甲 + 玩家建筑，立即生效）——
            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool mechaNow = InvincibleFeature.GetMecha();
            bool mechaNext = GUILayout.Toggle(mechaNow, L10n.T("机甲无敌（免疫环境/敌人/撞击伤害，取消勾选立即恢复）",
                "Mecha invincible (immune to environment/enemy/impact damage; untick to restore immediately)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (mechaNext != mechaNow)
            {
                InvincibleFeature.SetMecha(mechaNext);
                _status = L10n.T("机甲无敌已" + (mechaNext ? "开启" : "关闭") + "（立即生效）",
                    "Mecha invincible turned " + (mechaNext ? "ON" : "OFF") + " (effective immediately)");
            }

            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool bldgNow = InvincibleFeature.GetBuilding();
            bool bldgNext = GUILayout.Toggle(bldgNow, L10n.T("建筑无敌（玩家建筑免疫伤害，黑雾建筑照常可打）",
                "Building invincible (player buildings immune; dark fog buildings can still be attacked)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (bldgNext != bldgNow)
            {
                InvincibleFeature.SetBuilding(bldgNext);
                _status = L10n.T("建筑无敌已" + (bldgNext ? "开启" : "关闭") + "（立即生效）",
                    "Building invincible turned " + (bldgNext ? "ON" : "OFF") + " (effective immediately)");
            }

            // 「同时隐藏爪子」不再提供 UI 开关：该状态由 Alt+A 三档循环的第二档「隐藏爪子」
            // 自动写入（也可直接编辑 cfg），功能本身保持不变。

            // —— 碰撞盒对齐（DSPBPColliderSnap）：开关 + 蓝图拖拽复制上限（同步 DSPBPColliderSnap.cfg）——
            DSPBPColliderSnap.BPColliderSnapPlugin snap = DSPBPColliderSnap.BPColliderSnapPlugin.Instance;
            if (snap != null)
            {
                // 外部变化跟随（r2modman 改 cfg）：与快捷键行同样走 0.5 秒节流；
                // 只有当输入框内容就是当前官方值（玩家没在编辑）时才自动刷新
                if (refresh)
                {
                    int curLimit = snap.GetDragLimit();
                    if (curLimit != _dragLimitCanonical)
                    {
                        int parsedLimit;
                        if (_dragLimitCanonical < 0
                            || !NumericParse.TryParseInt(_dragLimitText, out parsedLimit)
                            || parsedLimit != curLimit)
                        {
                            _dragLimitText = curLimit.ToString();
                            _dragLimitCanonical = curLimit;
                        }
                    }
                }

                GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
                    bool snapNow = snap.GetEnableSnap();
                bool snapNext = GUILayout.Toggle(snapNow, L10n.T("碰撞盒对齐（蓝图拖拽紧贴+磁吸+解锁复制上限）",
                    "Collider snap (drag align + magnet + copy limit unlock)"), ToggleWrapStyle(), Array.Empty<GUILayoutOption>());
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                if (snapNext != snapNow)
                {
                    snap.SetEnableSnap(snapNext);
                    _dragLimitCanonical = snap.GetDragLimit();
                    _status = L10n.T("碰撞盒对齐已" + (snapNext ? "开启" : "关闭") + "（已写入 DSPBPColliderSnap.cfg）",
                        "Collider snap turned " + (snapNext ? "ON" : "OFF") + " (saved to DSPBPColliderSnap.cfg)");
                }

                GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
                GUILayout.Label(L10n.T("蓝图拖拽复制上限", "Drag copy limit"), _optWLabel130);
                if (_dragLimitText == null) { _dragLimitText = snap.GetDragLimit().ToString(); _dragLimitCanonical = snap.GetDragLimit(); }
                _dragLimitText = GUILayout.TextField(_dragLimitText, _optWField);
                Color dlBg = GUI.backgroundColor;
                GUI.backgroundColor = ApplyGreen;          // 「应用」统一绿色
                if (GUILayout.Button(L10n.T("应用", "Apply"), _optW48H24))
                {
                    int v;
                    if (NumericParse.TryParseInt(_dragLimitText, out v))
                    {
                        int canonical = snap.TrySetDragLimit(v);
                        _dragLimitText = canonical.ToString();
                        _dragLimitCanonical = canonical;
                        _status = DSPBlueprintOffset.L10n.T(
                            "已保存：蓝图拖拽复制上限 → " + canonical + "（范围 15~255，已写入 cfg，立即生效）",
                            "Saved: drag copy limit → " + canonical + " (range 15~255, cfg written, effective immediately)");
                    }
                    else
                    {
                        _status = DSPBlueprintOffset.L10n.T(
                            "份数无效：「" + _dragLimitText + "」（请输入 15~255 之间的整数）",
                            "Invalid count: \"" + _dragLimitText + "\" (enter an integer between 15 and 255)");
                    }
                }
                GUI.backgroundColor = dlBg;
                GUILayout.EndHorizontal();
            }

            // ==== 气态采集站全球自动摆放（原 DSPGasCollectorPlacer 合并；无快捷键，控件直接放在本页）====
            GUILayout.Space(6f);
            GUILayout.Label(L10n.T("气态采集站全球摆放（气巨星 / 冰巨星）", "Orbital collector auto-placement (gas / ice giants)"), HeaderBoxStyle());
            GUILayout.Label(L10n.T("在当前气态巨星轨道上按球面均匀点位摆放采集站虚影，由建造无人机送料组装；不消耗背包/物流塔已有成品则留待送料。",
                "Place collector ghosts on evenly-spaced orbital points of the current gas giant; construction drones deliver materials. No hotkey — use the buttons below."),
                WrapLabelStyle());

            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            GUILayout.Label(L10n.T("摆放数量（40~494）", "Count (40~494)"), _optWLabel130);
            if (_gasCountText == null) { _gasCountText = GasCollectorPlacerFeature.GetCountText(); }
            _gasCountText = GUILayout.TextField(_gasCountText, _optWField);
            Color gasBg = GUI.backgroundColor;
            GUI.backgroundColor = ApplyGreen;
            if (GUILayout.Button(L10n.T("应用", "Apply"), _optW48H24))
            {
                string canonical = GasCollectorPlacerFeature.SetCountText(_gasCountText);
                if (canonical != null)
                {
                    _gasCountText = canonical;
                    _status = L10n.T("已保存：气态采集站摆放数量 → " + canonical + "（范围 40~494，已写入 cfg）",
                        "Saved: orbital collector count → " + canonical + " (range 40~494, cfg written)");
                }
                else
                {
                    _status = L10n.T("数量无效：「" + _gasCountText + "」（请输入 40~494 之间的整数）",
                        "Invalid count: \"" + _gasCountText + "\" (enter an integer between 40 and 494)");
                }
            }
            GUI.backgroundColor = gasBg;
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
            bool gasPlacing = GasCollectorPlacerFeature.IsPlacing;
            GUI.backgroundColor = gasPlacing ? new Color(0.85f, 0.45f, 0.35f) : ApplyGreen;
            if (GUILayout.Button(gasPlacing ? L10n.T("取消摆放", "Cancel") : L10n.T("开始摆放", "Start placing"), _optW100H24))
            {
                if (gasPlacing)
                {
                    GasCollectorPlacerFeature.CancelPlacement();
                }
                else
                {
                    GasCollectorPlacerFeature.StartPlacement();
                }
            }
            GUI.backgroundColor = gasBg;
            GUILayout.Label(GasCollectorPlacerFeature.PlanetHint(), WrapLabelStyle());
            GUILayout.EndHorizontal();

            string gasStatus = GasCollectorPlacerFeature.StatusText;
            if (!string.IsNullOrEmpty(gasStatus))
            {
                GUILayout.Label(gasStatus, WrapLabelStyle());
            }
        }

        #region 工具箱主窗口 UGUI 渲染层（UI/Mode=UGUI 时启用；异常自动回退 IMGUI）

        // 套路与 BpQuickOffsetUse / GiantMinerPlacer / BuildFeatures 的 UGUI region 完全一致：
        //   - 逻辑字段（_ox.._sz/_uiTab/_status/_showWindow）与 IMGUI 版共用，UGUI 只换渲染层；
        //   - 固定 1.0 缩放（不读 EffScale/_fitScale/_uiScale 等 IMGUI 布局字段）；
        //   - 行序与 IMGUI 版 DrawWindow / DrawHotkeySettings 逐行对应（页签 0 蓝图工具 / 页签 1 戴森球设置 / 页签 2 快捷键+开关）；
        //   - 开关行 / 热键行直接循环复用 IMGUI 的同一数据源（各 cfg getter/setter、HotkeyHub.Entries），
        //     不另建第二份硬编码清单；Entries 数量变化才按 key 重建页签 1。
        private static RectTransform _ugRoot;          // 窗口根（480 × 内容高，canvas 中心锚点；开=SetOn）
        private static RectTransform _ugTab0;          // 页签 0 容器：蓝图工具
        private static RectTransform _ugTabOrbit;      // 页签 1 容器：戴森球设置（轨道计算器入口）
        private static RectTransform _ugTab1;          // 页签 2 容器：快捷键 + 功能开关
        private static UnityEngine.UI.Image _ugTab0Bg;   // 页签胶囊底（选中染绿）
        private static UnityEngine.UI.Image _ugTabOrbitBg;
        private static UnityEngine.UI.Image _ugTab2Bg;
        private static float _ugTab0H;                   // 页签 0 内容高度（窗口高度跟当前页签走）
        private static readonly Dictionary<int, UnityEngine.Sprite> _ugBpBgs = new Dictionary<int, UnityEngine.Sprite>();

        /// <summary>蓝图风格背景精灵（m19401 用户：背景改 R2 图标同款蓝图风）。按窗口高度缓存——
        /// 窗口高度跟页签内容走，每个高度只烘焙一次 480×h 贴图，切页签直接复用。</summary>
        internal static UnityEngine.Sprite BpBgSprite(int h)
        {
            if (_ugBpBgs.TryGetValue(h, out UnityEngine.Sprite s) && s != null) return s;
            s = UguiKit.SpriteFrom(UguiKit.GenBlueprint(480, h, 10f), UnityEngine.Vector4.zero);
            _ugBpBgs[h] = s;
            return s;
        }
        private static float _ugTabOrbitH;               // 页签 1 内容高度
        private static float _ugTab1H;                   // 页签 2 内容高度
        private static RectTransform _ugTabFarm;         // 4.2.53 页签 3「自动农场」容器（tabFarmc）
        private static float _ugTabFarmH;                // 页签 3 内容高度
        private static UnityEngine.UI.Image _ugTabFarmBg;   // 4.2.52「自动农场」按钮底（收集窗口打开时染绿）
        private static RectTransform _ugTabRoute;        // 4.3.9 页签 4「自动航路」容器（tabRoutec）
        private static float _ugTabRouteH;               // 页签 4 内容高度
        private static UnityEngine.UI.Image _ugTabRouteBg;  // 页签 4 胶囊底（选中染绿）
        private static RectTransform _ugTabPet;          // 4.8.0 页签 5「宠物」容器（tabPetc，合并自 DSPMiaoPet）
        private static float _ugTabPetH;                 // 页签 5 内容高度
        private static UnityEngine.UI.Image _ugTabPetBg;    // 页签 5 胶囊底（选中染绿）
        private static Text _ugBpDesc;                 // 蓝图描述行（镜像 _bpDesc）
        private static Text _ugOffsetSummary;          // 已偏移 N 次（镜像 _offsetSummary）
        private static Text _ugLastBounds;             // 包围盒提示（镜像 _lastBoundsText）
        private static Text _ugStatus0;                // 页签 0 底部状态行（镜像 _status）
        private static Text _ugStatus1;                // 页签 1 底部状态行（镜像 _status）
        private static UnityEngine.UI.InputField[] _ugFields0;  // 页签 0 的 11 个输入框（见 BuildUgTab0）
        private static List<UnityEngine.UI.Toggle> _ugToggles;   // 页签 1 开关行（每帧 SetIsOnWithoutNotify 同步）
        private static List<Func<bool>> _ugToggleGets;           // 与 _ugToggles 一一对应的 cfg 取值
        private static List<UnityEngine.UI.Toggle> _ugSegs;      // 全部互斥选择组的 Toggle（平铺）
        private static List<Func<int>> _ugSegGets;               // 与 _ugSegs 一一对应的取值委托
        // 4.2.72：与 _ugSegs 一一对应的「选项下标」。旧实现用 UguiSegIndexOf(i) 解析 Toggle 名字
        // "sg<y>_<i>"（Substring + int.TryParse）判选中，每帧 × 全部段选择项 = 每帧数十次
        // Substring 分配 + 解析，是对 FG 热路径最重的一处无谓 GC；下标在构建时就知道，直接记下来。
        private static List<int> _ugSegIdx;
        private static Text[] _ugHkTexts;              // 每行热键文本（等待按键时显示“按任意键…”）
        private static UnityEngine.UI.InputField _ugDragLimit;   // 蓝图拖拽复制上限输入框
        // 气态采集站全球摆放（原 DSPGasCollectorPlacer 合并）：快捷键设置页内的控件
        private static UnityEngine.UI.InputField _ugGasCount;    // 摆放数量输入框
        private static Button _ugGasBtn;                         // 开始摆放 / 取消 按钮
        private static Text _ugGasBtnText;                       // 按钮文字（随摆放状态切换）
        private static Text _ugGasHint;                          // 当前星球可摆放提示
        private static Text _ugGasStatus;                        // 摆放状态行
        private static int _ugHkKey = -1;              // 已建热键行数（HotkeyHub.Entries 数量变化才重建页签 1）
        private static UnityEngine.UI.InputField _ugHkEdit;    // 热键行内编辑框（编辑期间创建，退出销毁）
        private static int _ugHkEditIdx = -1;                  // 正在编辑的热键行下标；-1 = 无（文本输入 + 应用，IMGUI 版同款交互）
        private static Text _ugHkValText;                      // 编辑行的显示 Text（编辑期间隐藏，退出还原）
        private static float _ugHkNextAt;              // 热键行文本 0.5s 节流（GetText 每行分配字符串，×19 行/帧是常驻 GC 源）
        private static float _ugGasNextAt;             // 气态采集站控件文本 0.5s 节流
        private static int _ugHkLastWait = -2;         // 上次刷新时的编辑行下标；变化即强制立即刷新（进入/退出编辑要即时反馈）
        private static bool _ugBuilt;
        private static bool _ugSyncPending;            // 开窗/清零时把字段值写进输入框（防每帧覆盖用户输入）

        // 行内布局常量（固定 1.0 缩放；x=8 起排版，内容宽 464；行序对齐 IMGUI 版）
        private const float UgX = 8f, UgW = 464f;   // 本页内容宽（窗口 480 - 左右留白）
        private const float UgW1 = 884f;             // 快捷键页（900 宽）的内容宽

        /// <summary>构建一次窗口层级（480 宽；两个页签容器各自按行序绝对布局）。</summary>
        private static void EnsureUguiMain()
        {
            BlueprintOffsetPlugin self = Instance;
            if (self == null) return;
            if (_ugBuilt && _ugHkKey == UguiHkKey()) return;
            RectTransform canvas = UguiHost.EnsureCanvas();
            if (canvas == null) return;
            Font f = UguiHost.Font;
            Color bgCol = Color.white;   // 蓝图纹理自带颜色（m19401 用户：主窗口背景改成 R2 图标同款蓝图风）
            // 4.2.72：pill Sprite 原来每次重建窗口都新包一个，旧的不销毁 → 反复开关/改缩放即累积
            // Sprite 对象；底图已由 UguiKit 纹理缓存持有，这里只需复用同一个 Sprite 包装。
            if (_ugPillSpr == null)
            {
                _ugPillSpr = UguiKit.SpriteFrom(
                    UguiKit.GenRounded(32, 32, 8f, Color.white, Color.clear, 0f), new Vector4(8f, 8f, 8f, 8f));
            }
            UnityEngine.Sprite pill = _ugPillSpr;

            if (!_ugBuilt)
            {
                try
                {
                // 根：480 宽，屏幕居中（首次创建时定位；高度按两个页签容器较高者定）
                _ugRoot = UguiKit.NewRect(canvas, "MainToolboxWin", 0f, 0f, 480f, 640f);
                _ugRoot.anchorMin = new Vector2(0.5f, 0.5f);
                _ugRoot.anchorMax = new Vector2(0.5f, 0.5f);
                _ugRoot.pivot = new Vector2(0.5f, 0.5f);
                _ugRoot.anchoredPosition = UguiHost.ScreenToCanvas(Screen.width * 0.5f, Screen.height * 0.5f);
                UguiHost.ApplyWindowScale(_ugRoot);   // 全局界面缩放（UI/界面缩放，默认 0.9）
                UguiKit.NewImage(_ugRoot, "bg", 0f, 0f, 480f, 640f, BpBgSprite(640), bgCol, UnityEngine.UI.Image.Type.Simple, true);
                // 标题栏（拖动手柄）+ 标题文字 + 关闭钮
                RectTransform title = UguiKit.NewRect(_ugRoot, "title", 0f, 0f, 480f, 28f);
                title.anchorMin = new Vector2(0f, 1f); title.anchorMax = new Vector2(1f, 1f);
                title.offsetMin = new Vector2(0f, title.offsetMin.y); title.offsetMax = new Vector2(0f, title.offsetMax.y);
                UnityEngine.UI.Image titleBg = title.gameObject.AddComponent<UnityEngine.UI.Image>();
                titleBg.color = new Color(0f, 0f, 0f, 0f);
                titleBg.raycastTarget = true;                 // 拖动手柄必须可点
                UguiKit.MakeDraggable(title, _ugRoot);
                UguiKit.NewText(title, "t", 8f, 0f, 420f, 28f, 15, Color.white, TextAnchor.MiddleLeft, true, f)
                    .text = self.TitleText;
                UguiKit.NewPill(title, "closeBtn", 440f, 3f, 32f, 22f, "×", 15, pill,
                    new Color(0.75f, 0.34f, 0.34f, 1f), f, () => { if (Instance != null) Instance._showWindow = false; });
                RectTransform cbRt = title.Find("closeBtn") as RectTransform;
                if (cbRt != null)
                {
                    cbRt.anchorMin = new Vector2(1f, 1f); cbRt.anchorMax = new Vector2(1f, 1f);
                    cbRt.pivot = new Vector2(1f, 1f);
                    cbRt.anchoredPosition = new Vector2(-6f, -3f);   // 关闭按钮贴窗口右缘（随宽度浮动）
                }

                // 署名行（与 IMGUI 版 AuthorLineText 同源）
                UguiKit.NewText(_ugRoot, "author", UgX, 30f, UgW, 18f, 12, new Color(0.75f, 0.75f, 0.75f),
                    TextAnchor.MiddleLeft, false, f).text = AuthorLineText;

                // 页签胶囊（4.3.9：五个页签排成两行——上行 4 个（偏移工具 / 自动农场 / 戴森球设置 / 自动航路），
                //   第二行单独放「快捷键和功能开关」，避免胶囊被挤到 8 个字挤不下；
                //   点击切换页签；选中染绿；快捷键 Shift+Ctrl+Y 亦切到自动农场页）
                string[] tabs = TabNames;
                UguiKit.NewPill(_ugRoot, "tab0", UgX, 52f, 110f, 26f, tabs[0], 12, pill,
                    BlueprintOffsetPlugin.ApplyGreen, f, () => { if (Instance != null) Instance._uiTab = 0; });
                UguiKit.NewPill(_ugRoot, "tabFarm", 126f, 52f, 110f, 26f, L10n.T("自动农场", "Fog Farm"), 12, pill,
                    new Color(0.4f, 0.4f, 0.45f, 1f), f, () => { if (Instance != null) Instance._uiTab = 3; });
                UguiKit.NewPill(_ugRoot, "tabOrbit", 244f, 52f, 110f, 26f, tabs[1], 12, pill,
                    new Color(0.4f, 0.4f, 0.45f, 1f), f, () => { if (Instance != null) Instance._uiTab = 1; });
                UguiKit.NewPill(_ugRoot, "tabRoute", 362f, 52f, 110f, 26f, L10n.T("自动航路", "Auto Route"), 12, pill,
                    new Color(0.4f, 0.4f, 0.45f, 1f), f, () => { if (Instance != null) Instance._uiTab = 4; });
                // 第二行：宠物（4.8.0，按用户要求放在「快捷键和功能开关」左边）+ 快捷键和功能开关
                UguiKit.NewPill(_ugRoot, "tabPet", UgX, 82f, 110f, 26f, L10n.T("宠物", "Pets"), 12, pill,
                    new Color(0.4f, 0.4f, 0.45f, 1f), f, () => { if (Instance != null) Instance._uiTab = 5; });
                UguiKit.NewPill(_ugRoot, "tab2", 126f, 82f, 110f, 26f, tabs[2], 12, pill,
                    new Color(0.4f, 0.4f, 0.45f, 1f), f, () => { if (Instance != null) Instance._uiTab = 2; });
                Transform tg0 = _ugRoot.Find("tab0");
                Transform tgF = _ugRoot.Find("tabFarm");
                Transform tgO = _ugRoot.Find("tabOrbit");
                Transform tgR = _ugRoot.Find("tabRoute");
                Transform tgP = _ugRoot.Find("tabPet");
                Transform tg2 = _ugRoot.Find("tab2");
                _ugTab0Bg = tg0 != null ? tg0.GetComponent<UnityEngine.UI.Image>() : null;
                _ugTabFarmBg = tgF != null ? tgF.GetComponent<UnityEngine.UI.Image>() : null;
                _ugTabOrbitBg = tgO != null ? tgO.GetComponent<UnityEngine.UI.Image>() : null;
                _ugTabRouteBg = tgR != null ? tgR.GetComponent<UnityEngine.UI.Image>() : null;
                _ugTabPetBg = tgP != null ? tgP.GetComponent<UnityEngine.UI.Image>() : null;
                _ugTab2Bg = tg2 != null ? tg2.GetComponent<UnityEngine.UI.Image>() : null;
                }
                catch (Exception ex)
                {
                    LogToolbox("[UI诊断] 阶段A（根+标题+页签胶囊）异常: " + ex.Message + "\n" + ex.StackTrace);
                    throw;
                }
            }

            // 各页签容器（内容用逐行绝对布局；重建任一页签时先销毁旧容器）
            if (_ugTab0 != null) UnityEngine.Object.Destroy(_ugTab0.gameObject);
            if (_ugTabOrbit != null) UnityEngine.Object.Destroy(_ugTabOrbit.gameObject);
            if (_ugTab1 != null) UnityEngine.Object.Destroy(_ugTab1.gameObject);
            if (_ugTabFarm != null) UnityEngine.Object.Destroy(_ugTabFarm.gameObject);   // 4.2.53 页签 3
            if (_ugTabRoute != null) UnityEngine.Object.Destroy(_ugTabRoute.gameObject);  // 4.3.9 页签 4
            if (_ugTabPet != null) UnityEngine.Object.Destroy(_ugTabPet.gameObject);  // 4.8.0 页签 5
            PetTab.Forget();   // 宠物页控件随容器销毁：丢引用防悬空（页签重建共用路径）
            // UI 同步集合必须在两页构建之前清空重建：页签0 的 UgSegRow 先于页签1 执行，
            // 旧版只在 BuildUgTab1 里 new 这些集合 → 首次打开时 _ugSegs 还是 null，
            // UgSegRow::_ugSegs.Add 抛 NRE，整个 UGUI 窗口回退 IMGUI（3.2.5 修复）。
            if (_ugToggles == null) _ugToggles = new List<UnityEngine.UI.Toggle>(16); else _ugToggles.Clear();
            if (_ugToggleGets == null) _ugToggleGets = new List<Func<bool>>(16); else _ugToggleGets.Clear();
            if (_ugSegs == null) _ugSegs = new List<UnityEngine.UI.Toggle>(16); else _ugSegs.Clear();
            if (_ugSegGets == null) _ugSegGets = new List<Func<int>>(16); else _ugSegGets.Clear();
            if (_ugSegIdx == null) _ugSegIdx = new List<int>(16); else _ugSegIdx.Clear();
            float h0, h1, hOrb;
            try { h0 = BuildUgTab0(f, pill); }
            catch (Exception ex)
            {
                LogToolbox("[UI诊断] 阶段B（页签0内容）异常: " + ex.Message + "\n" + ex.StackTrace);
                throw;
            }
            try { hOrb = BuildUgTabOrbit(f, pill); }
            catch (Exception ex)
            {
                LogToolbox("[UI诊断] 阶段B2（页签1戴森球内容）异常: " + ex.Message + "\n" + ex.StackTrace);
                throw;
            }
            try { h1 = BuildUgTab1(f, pill); }
            catch (Exception ex)
            {
                LogToolbox("[UI诊断] 阶段C（页签2内容）异常: " + ex.Message + "\n" + ex.StackTrace);
                throw;
            }
            float hFarm;
            try { hFarm = BuildUgTabFarm(f, pill); }
            catch (Exception ex)
            {
                LogToolbox("[UI诊断] 阶段C2（页签3自动农场内容）异常: " + ex.Message + "\n" + ex.StackTrace);
                throw;
            }
            float hRoute;
            try { hRoute = BuildUgTabRoute(f, pill); }
            catch (Exception ex)
            {
                LogToolbox("[UI诊断] 阶段C3（页签4自动航路内容）异常: " + ex.Message + "\n" + ex.StackTrace);
                throw;
            }
            float hPet;
            try { hPet = BuildUgTabPet(f, pill); }
            catch (Exception ex)
            {
                LogToolbox("[UI诊断] 阶段C4（页签5宠物内容）异常: " + ex.Message + "\n" + ex.StackTrace);
                throw;
            }
            _ugTab0H = h0;
            _ugTabOrbitH = hOrb;
            _ugTab1H = h1;
            _ugTabFarmH = hFarm;
            _ugTabRouteH = hRoute;
            _ugTabPetH = hPet;
            float top = 112f;   // 4.3.9：页签胶囊改成两行，内容整体下移到第二行胶囊下方
            // 窗口高度跟当前页签内容走：另一页更高时不再在底部留空白
            _ugRoot.sizeDelta = new Vector2(UgWinW(self._uiTab), top + UgTabContentHeight(self._uiTab) + 8f);
            RectTransform bgRt = _ugRoot.Find("bg") as RectTransform;
            if (bgRt != null)
            {
                bgRt.sizeDelta = _ugRoot.sizeDelta;
                UnityEngine.UI.Image bgImg = bgRt.GetComponent<UnityEngine.UI.Image>();
                if (bgImg != null) bgImg.sprite = BpBgSprite((int)_ugRoot.sizeDelta.y);   // m19401：按实际高度换蓝图背景
            }
            try
            {
                LogToolbox(string.Format(
                    "[UI诊断] 构建完成: h0={0:F0} h1={1:F0} tab={2} rootH={3:F0} canvasScale={4:F2} rootScale={5:F2} screenH={6}",
                    h0, h1, self._uiTab, _ugRoot.sizeDelta.y,
                    UguiHost.EnsureCanvas() != null
                        ? UguiHost.EnsureCanvas().GetComponent<UnityEngine.Canvas>().scaleFactor
                        : -1f,
                    _ugRoot.localScale.y, Screen.height));
            }
            catch { }
            _ugHkKey = UguiHkKey();
            _ugBuilt = true;
            _ugSyncPending = true;
            // 页签重建会销毁行内控件：编辑态一并复位
            _ugHkEdit = null;
            _ugHkEditIdx = -1;
            _ugHkValText = null;
        }

        /// <summary>热键行数 key：HotkeyHub.Entries 数量（变化才重建页签 1）。</summary>
        private static int UguiHkKey()
        {
            DSPMiaoToolbox.HotkeyHub.Entry[] e = DSPMiaoToolbox.HotkeyHub.Entries;
            return e == null ? 0 : e.Length;
        }

        /// <summary>分区标题（对应 IMGUI 的 GUI.skin.box Label 行）：浅灰底条 + 深色文字（3.6.18 同款配色）。</summary>
        /// <summary>当前生效的界面缩放（内容 × 自适应）。页签内容需要按屏幕高度收窄时用它换算像素。</summary>
        internal static float UgScaleNow
        {
            get { BlueprintOffsetPlugin i = Instance; return i != null ? i.EffScale : 1f; }
        }

        /// <summary>主窗口宽度随页签变化：只有「快捷键和功能开关」页用 900 宽，其余页保持 480。</summary>
        internal static float UgWinW(int tab) { return tab == 2 ? 900f : 480f; }

        internal static float UgHeader(Transform parent, float y, string zh, string en, Font font, float w = 480f)
        {
            // 底条：sprite=null 的 Image 即实心方块；颜色与 IMGUI 标题条一致 #8A8A92，铺满窗口内容宽
            UguiKit.NewImage(parent, "hdb" + y, 0f, y, w, 20f, null,
                new Color32(138, 138, 146, 255), UnityEngine.UI.Image.Type.Simple, false);
            UguiKit.NewText(parent, "hd" + y, UgX, y, w - 16f, 20f, 14, new Color32(255, 235, 80, 255),
                TextAnchor.MiddleLeft, true, font, true).text = L10n.T(zh, en);
            return y + 24f;
        }

        /// <summary>互斥选择组一行（label + N 个 Toggle；选中写状态，同步用 SetIsOnWithoutNotify）。</summary>
        /// <summary>估算文本渲染宽度（像素）：CJK 全角按一个字号、半角按 0.55 字号（分段行自动换行分列用）。</summary>
        private static float EstTextWidth(string s, float fontSize)
        {
            if (string.IsNullOrEmpty(s)) return 0f;
            float w = 0f;
            foreach (char c in s) w += c >= 0x2E80 ? fontSize : fontSize * 0.55f;
            return w;
        }

        private static float UgSegRow(RectTransform parent, float y, string label, string[] options,
            Font font, Func<int> get, Action<int> set)
        {
            Text head = UguiKit.NewText(parent, "sg" + y, UgX, y, 110f, 20f, 13, Color.white,
                TextAnchor.MiddleLeft, false, font);
            head.text = label;
            head.resizeTextForBestFit = true;    // 行头过长（如「Y 缩放与旋转的基准点」）自动缩小到列宽内
            head.resizeTextMinSize = 10;
            head.resizeTextMaxSize = 13;
            float bx = UgX + 112f;
            float usable = UgW - 112f;
            // 每项需要宽度 = 勾选框 16 + 间隙 6 + 文本估算宽；列数按「最宽项也放得下」确定，
            // 放不下的项自动折到下一行（3.2.6 修复：固定单行分列时中文标签溢出互相叠压）。
            float need = 0f;
            for (int i = 0; i < options.Length; i++)
                need = Mathf.Max(need, 22f + EstTextWidth(options[i], 12f));
            int perRow = Mathf.Clamp(Mathf.FloorToInt(usable / Mathf.Max(need, 1f)), 1, options.Length);
            float cw = usable / perRow;
            int rows = Mathf.CeilToInt(options.Length / (float)perRow);
            List<UnityEngine.UI.Toggle> group = new List<UnityEngine.UI.Toggle>(options.Length);
            for (int i = 0; i < options.Length; i++)
            {
                int idx = i;   // 闭包捕获
                int col = i % perRow, row = i / perRow;
                UnityEngine.UI.Toggle tg = UguiKit.NewToggle(parent, "sg" + y + "_" + i, bx + col * cw,
                    y + row * 22f, 16f,
                    options[i], (int)cw - 22f, 12, new Color(0.9f, 0.9f, 0.9f), font, get() == idx, v =>
                    {
                        if (v) set(idx);
                        for (int j = 0; j < group.Count; j++)
                            if (group[j] != null) group[j].SetIsOnWithoutNotify(j == get());
                    });
                group.Add(tg);
                _ugSegs.Add(tg);
                _ugSegGets.Add(get);
                _ugSegIdx.Add(idx);
            }
            return y + rows * 22f + 2f;
        }

        /// <summary>页签 0：蓝图工具（行序与 IMGUI 版 DrawWindow 的 _uiTab==0 分支逐行对应）。返回容器高度。</summary>
        private static float BuildUgTab0(Font f, UnityEngine.Sprite pill)
        {
            BlueprintOffsetPlugin self = Instance;
            _ugTab0 = UguiKit.NewRect(_ugRoot, "tab0c", 0f, 112f, 480f, 100f);
            RectTransform c = _ugTab0;
            float y = 0f;
            _ugFields0 = new UnityEngine.UI.InputField[11];

            // 1. 导入蓝图
            y = UgHeader(c, y, "── 1. 导入蓝图（从游戏剪贴板读取）──", "── 1. Import blueprint (from game clipboard) ──", f);
            _ugBpDesc = UguiKit.NewText(c, "bpdesc", UgX, y, UgW, 18f, 13, new Color(0.85f, 0.85f, 0.85f),
                TextAnchor.MiddleLeft, false, f, true);
            y += 20f;
            UguiKit.NewPill(c, "bRead", UgX, y, 228f, 26f, L10n.T("从剪贴板读取蓝图", "Read from clipboard"), 14, pill,
                new Color(0.75f, 0.74f, 0.41f, 1f), f, () => Instance.ReadFromClipboard());
            UguiKit.NewPill(c, "bRestore", 244f, y, 228f, 26f, L10n.T("还原到读取时的状态", "Restore to loaded state"), 14, pill,
                new Color(0.75f, 0.34f, 0.34f, 1f), f, () => Instance.RestoreOriginal());
            y += 30f;

            // 2. 坐标偏移
            y = UgHeader(c, y, "── 2. 坐标偏移（X/Y 水平、Z 高度；可正负，4 位小数）──",
                "── 2. Offset (X/Y planar, Z height; ±, 4 decimals) ──", f);
            y = UgThreeFields(c, y, "X", () => self._ox, s => self._ox = s, "Y", () => self._oy, s => self._oy = s,
                "Z", () => self._oz, s => self._oz = s, 0, f);
            UguiKit.NewPill(c, "bOffset", UgX, y, 150f, 24f, L10n.T("2·应用偏移", "2·Apply offset"), 13, pill,
                BlueprintOffsetPlugin.ApplyGreen, f, () => Instance.ApplyOffset());
            UguiKit.NewPill(c, "bClrOff", 166f, y, 100f, 24f, L10n.T("输入清零", "Clear inputs"), 13, pill,
                new Color(0.4f, 0.4f, 0.45f, 1f), f, () =>
                {
                    Instance._ox = "0.0"; Instance._oy = "0.0"; Instance._oz = "0.0";
                    _ugSyncPending = true;
                });
            y += 28f;
            _ugOffsetSummary = UguiKit.NewText(c, "offsum", UgX, y, UgW, 18f, 13, new Color(0.85f, 0.85f, 0.85f),
                TextAnchor.MiddleLeft, false, f, true);
            y += 20f;

            // 3. 垂直叠加
            y = UgHeader(c, y, "── 3. 垂直叠加（沿 Z 轴复制多层）──", "── 3. Stack copies along Z ──", f);
            y = UgTwoFields(c, y, L10n.T("叠加层数", "Layers"), () => self._layers, s => self._layers = s,
                L10n.T("每层间隔", "Layer gap"), () => self._layerHeight, s => self._layerHeight = s, 3, f);
            UguiKit.NewPill(c, "bStack", UgX, y, 150f, 24f, L10n.T("3·垂直叠加", "3·Stack"), 13, pill,
                BlueprintOffsetPlugin.ApplyGreen, f, () => Instance.ApplyStack());
            UguiKit.NewPill(c, "bRst2", 166f, y, 100f, 24f, L10n.T("恢复为 2 层", "Reset to 2 layers"), 13, pill,
                new Color(0.4f, 0.4f, 0.45f, 1f), f, () =>
                {
                    Instance._layers = "2"; Instance._layerHeight = "10.0000";
                    _ugSyncPending = true;
                });
            y += 28f;
            y = UgLabel(c, y, L10n.T(
                "第 1 层保持原位，第 N 层高度 = 原高度 + 每层间隔 × (N-1)；层内连线保留，层与层之间不互连。",
                "Layer 1 stays in place; layer N height = original + gap × (N-1); connections kept within a layer, layers are not interconnected."), f, 32f);

            // 4. 线性变换
            y = UgHeader(c, y, "── 4. 线性变换（缩放 X/Y/Z，Z 为高度；绕竖直轴旋转）──",
                "── 4. Linear transform (scale X/Y/Z, rotate around vertical axis) ──", f);
            y = UgThreeFields(c, y, "X", () => self._sx, s => self._sx = s, "Y", () => self._sy, s => self._sy = s,
                "Z", () => self._sz, s => self._sz = s, 5, f);
            y = UgFieldRow(c, y, L10n.T("旋转角度(度)", "Rotation (deg)"), () => self._rotDeg, s => self._rotDeg = s, 8, f);
            y = UgLabel(c, y, L10n.T("X 缩放基准点（先按N键确定星球南北极）",
                "X-scale anchor (press N in game to mark planet poles)"), f, 16f);
            y = UgSegRow(c, y, L10n.T("X 基准", "X anchor"), XAnchorNames, f,
                () => self._xAnchorMode, v => self._xAnchorMode = v);
            y = UgLabel(c, y, L10n.T("旋转方向 · 建筑朝向（分拣器指向不对时改这里）",
                "Rotation dir · building facing (change if sorters point wrong)"), f, 16f);
            y = UgSegRow(c, y, L10n.T("方向·朝向", "Dir·face"), RotateComboNames, f,
                () => self._rotateSense * 2 + self._yawFollow,
                v => { self._rotateSense = v / 2; self._yawFollow = v % 2; });
            y = UgLabel(c, y, L10n.T("Y 缩放与旋转的基准点", "Y-scale & rotation anchor"), f, 16f);
            y = UgSegRow(c, y, L10n.T("Y 基准", "Y anchor"), AnchorNames, f,
                () => self._anchorMode, v => self._anchorMode = v);
            _ugLastBounds = UguiKit.NewText(c, "bounds", UgX, y, UgW, 18f, 13, new Color(0.85f, 0.85f, 0.85f),
                TextAnchor.MiddleLeft, false, f, true);
            y += 20f;
            UguiKit.NewPill(c, "bLinear", UgX, y, 150f, 24f, L10n.T("4·应用线性变换", "4·Apply transform"), 13, pill,
                BlueprintOffsetPlugin.ApplyGreen, f, () => Instance.ApplyLinearTransform());
            UguiKit.NewPill(c, "bRstLin", 166f, y, 100f, 24f, L10n.T("恢复默认", "Reset"), 13, pill,
                new Color(0.4f, 0.4f, 0.45f, 1f), f, () =>
                {
                    Instance._sx = "1.0"; Instance._sy = "1.0"; Instance._sz = "1.0"; Instance._rotDeg = "0";
                    _ugSyncPending = true;
                });
            y += 28f;

            // 5. 整行自动线性变换（IL 恢复）
            y = UgHeader(c, y, "── 5. 按机甲当前纬度坐标自动线性变换整行（测试）──",
                "── 5. Auto-transform a whole row by mecha latitude (test) ──", f);
            y = UgSegRow(c, y, L10n.T("目标档位", "Target"), TargetShareNames, f,
                () => self._targetShare, v => self._targetShare = v);
            y = UgSegRow(c, y, L10n.T("锚点", "Anchor"), AutoAnchorNames, f,
                () => self._autoAnchorRight ? 1 : 0, v => self._autoAnchorRight = v == 1);
            y = UgFieldRow(c, y, L10n.T("阶梯行数", "Tier rows"), () => self._autoStepText, s => self._autoStepText = s, 9, f);
            y = UgLabel(c, y, L10n.T(
                "整行相同建筑情况下：熔炉X2≈5，制造台X2≈7，化工厂X2≈7，精炼厂X2≈12，对撞机X2≈17",
                "For identical buildings per row: Arc furnace ×2 ≈ 5, Assembler ×2 ≈ 7, Chemical plant ×2 ≈ 7, Refinery ×2 ≈ 12, Collider ×2 ≈ 17"), f, 32f);
            y = UgFieldRow(c, y, L10n.T("占地微调", "Footprint tweak"), () => self._autoCalibText, s => self._autoCalibText = s, 10, f);
            UguiKit.NewPill(c, "bAuto", UgX, y, 150f, 24f, L10n.T("5·应用自动线性变换", "5·Apply auto transform"), 13, pill,
                BlueprintOffsetPlugin.ApplyGreen, f, () =>
                {
                    if (Instance._targetShare >= 0) Instance.ApplyAutoScale(Instance._targetShare);
                    else Instance._status = L10n.T("自动变换：请先选择目标占比", "Auto transform: pick a target size first");
                });
            UguiKit.NewPill(c, "bRstAuto", 166f, y, 100f, 24f, L10n.T("恢复默认数值", "Reset values"), 13, pill,
                new Color(0.4f, 0.4f, 0.45f, 1f), f, () =>
                {
                    Instance._targetShare = -1; Instance._autoCalibText = "-0.3";
                    _ugSyncPending = true;
                });
            y += 28f;

            // 5b. 等比纬线自动宽度（免选档位，6.5.0）
            UguiKit.NewPill(c, "bAutoProp", UgX, y, UgW, 24f, L10n.T("5b·应用等比宽度阶梯（免选档位）",
                "5b·Apply proportional-width ladder (auto width)"), 13, pill,
                new Color(0.31f, 0.62f, 0.40f, 1f), f, () => Instance.ApplyAutoScaleProportional());
            y += 28f;
            y = UgLabel(c, y, L10n.T(
                "等比模式：宽度 = 当前拖放宽 × 各阶纬线圈 ÷ 机甲纬线圈，占纬线比例恒定；向两极自动收窄、向赤道放宽（封顶一圈）。",
                "Proportional mode: width = current drag width × target ring ÷ mecha ring; constant angular share, auto narrow toward poles, capped at one ring."), f, 32f);

            // 6. 去掉物流塔材料锁定
            y = UgHeader(c, y, "── 6. 去掉物流塔材料锁定（沙盒库存锁定）──",
                "── 6. Remove station material lock (sandbox stock lock) ──", f);
            UguiKit.NewPill(c, "bUnlock", UgX, y, UgW, 30f, L10n.T("6·去掉物流塔材料锁定", "6·Remove station material lock"), 14, pill,
                new Color(0.75f, 0.45f, 0.30f, 1f), f, () => Instance.ApplyRemoveStationLock());
            y += 34f;
            y = UgLabel(c, y, L10n.T("去掉蓝图里物流塔的沙盒「材料锁定」（库存保持 keepMode 清零），去锁后再写回剪贴板。",
                "Removes the sandbox material lock from stations in the blueprint (keepMode cleared). Write back afterwards."), f, 32f);

            // 7. 写回剪贴板
            y = UgHeader(c, y, "── 7. 写回剪贴板（必须手动点击）──", "── 7. Write back to clipboard (manual) ──", f);
            UguiKit.NewPill(c, "bWrite", UgX, y, UgW, 30f, L10n.T("★★★ 7·写回剪贴板 ★★★", "★★★ 7·Write to clipboard ★★★"), 14, pill,
                new Color(0.60f, 0.45f, 0.75f, 1f), f, () => Instance.WriteToClipboard());
            y += 34f;
            y = UgLabel(c, y, L10n.T("以上所有处理都只改内存，点击此按钮才会覆盖剪贴板。",
                "All edits are in-memory only — nothing touches the clipboard until you click this."), f, 32f);

            _ugStatus0 = UguiKit.NewText(c, "status0", UgX, y + 4f, UgW, 36f, 13, new Color(1f, 0.85f, 0.4f),
                TextAnchor.MiddleLeft, false, f, true);
            y += 44f;
            c.sizeDelta = new Vector2(480f, y);
            return y;
        }

        /// <summary>页签 1：戴森球设置（3.6.23：轨道计算器内嵌——取消独立小窗，四个子页签直接构建进本容器）。返回容器高度。</summary>
        private static float BuildUgTabOrbit(Font f, UnityEngine.Sprite pill)
        {
            _ugTabOrbit = UguiKit.NewRect(_ugRoot, "tabOrbitc", 0f, 112f, 480f, 100f);
            RectTransform c = _ugTabOrbit;
            OrbitCalcUI oc = OrbitCalcUI.Instance;
            float h = oc != null ? oc.EnsureEmbedded(c, f) : -1f;
            if (h <= 0f)
            {   // 内嵌构建失败：给出最小可读占位（原因已落日志），不让页签空白
                UguiKit.NewText(c, "orbFail", UgX, 8f, UgW, 40f, 13, new Color(0.9f, 0.6f, 0.4f),
                    TextAnchor.MiddleLeft, false, f, true).text = L10n.T(
                    "轨道计算器内嵌 UI 构建失败（详见日志）。", "Embedded orbit UI failed to build (see log).");
                h = 48f;
            }
            c.sizeDelta = new Vector2(480f, h);
            return h;
        }

        /// <summary>页签 2：快捷键 + 功能开关（行序与 IMGUI 版快捷键分支 + DrawHotkeySettings 对应）。返回容器高度。</summary>
        /// <summary>页签 3「自动农场」（4.2.53）：顶部红色警示 + 2×2 模式卡片（按钮+缩略图），点击卡片按钮立即执行摆放。返回容器高度。</summary>
        private static float BuildUgTabFarm(Font f, UnityEngine.Sprite pill)
        {
            _ugTabFarm = UguiKit.NewRect(_ugRoot, "tabFarmc", 0f, 112f, 480f, 100f);
            RectTransform c = _ugTabFarm;

            // 顶部红色警示（用户 m10614 原文）
            UguiKit.NewText(c, "warn", UgX, 0f, UgW, 26f, 14, new Color(0.95f, 0.25f, 0.25f, 1f), TextAnchor.MiddleCenter, true, f)
                .text = L10n.T("根据机甲站位生成自动黑雾农场，注意机甲站位！",
                               "Farm is generated at YOUR MECH position — mind where you stand!");

            // 单列卡片（用户 m10884：从上到下按顺序排，UI 加长到竖直完全放下，示意图缩放到 UI 同宽）
            // 每卡 = 模式按钮(464×28) + 俯视缩略图(464×191，228×94 等比放大到页宽)
            string[] labels =
            {
                L10n.T("① 无收集（只摆防御环）", "① None (defense ring only)"),
                L10n.T("② 配送器全物品收集", "② Distributor: collect all items"),
                L10n.T("③ 小塔全物品收集", "③ Small tower: collect all items"),
                L10n.T("④ 小塔只收集黑雾6材料", "④ Small tower: fog materials only (6)")
            };
            Color[] cols =
            {
                new Color(0.40f, 0.40f, 0.45f, 1f),   // 中性灰（主窗口规格）
                new Color(0.25f, 0.55f, 0.78f, 1f),   // 青蓝（物流站主题）
                BlueprintOffsetPlugin.ApplyGreen,      // 绿（主操作色）
                new Color(0.85f, 0.55f, 0.25f, 1f)    // 橙（黑雾材料主题）
            };
            float cardW = 464f;                          // 与 UgW 同宽（480 - 8×2 边距）
            float thumbH = Mathf.Round(cardW * 94f / 228f);   // 191：缩略图等比放大到页宽
            float cardH = 28f + 4f + thumbH;             // 按钮 + 间隙 + 缩略图
            for (int i = 0; i < 4; i++)
            {
                float x = 8f;
                float y = 32f + i * (cardH + 10f);
                int mode = i;   // 闭包捕获局部副本（热路径无分配，仅构建期）
                UguiKit.NewPill(c, "mode" + i, x, y, cardW, 28f, labels[i], 13, pill, cols[i], f,
                    () => AutoFogPenFeature.ExecuteCollectMode(mode));
                // 4.2.72：4 张缩略图 Sprite 同样按 mode 复用（底图由 AutoFogPenFeature 缓存）
                if (_ugThumbSprs == null) _ugThumbSprs = new UnityEngine.Sprite[4];
                if (_ugThumbSprs[i] == null)
                    _ugThumbSprs[i] = UguiKit.SpriteFrom(AutoFogPenFeature.FarmThumbTex(mode), UnityEngine.Vector4.zero);
                UguiKit.NewImage(c, "thumb" + i, x, y + 32f, cardW, thumbH, _ugThumbSprs[i], Color.white,
                    UnityEngine.UI.Image.Type.Simple, false);
            }

            // 底部提示行
            float footY = 32f + 4f * (cardH + 10f) + 4f;
            UguiKit.NewText(c, "foot", UgX, footY, UgW, 18f, 12, new Color(0.75f, 0.75f, 0.75f, 1f), TextAnchor.MiddleLeft, false, f)
                .text = L10n.T("Shift+Ctrl+Y 打开本页 · 点击模式按钮立即以机甲脚下为锚点执行摆放",
                               "Shift+Ctrl+Y opens this page · click a mode to place (anchored at your mech)");

            return footY + 18f;
        }

        /// <summary>页签 4「自动航路」（4.3.9 合并自 DSPAutoRoute）：内容由 AutoRouteUi 建；这里只负责容器。</summary>
        private static float BuildUgTabRoute(Font f, UnityEngine.Sprite pill)
        {
            _ugTabRoute = UguiKit.NewRect(_ugRoot, "tabRoutec", 0f, 112f, 480f, 100f);
            float h = AutoRouteUi.BuildPage(_ugTabRoute, f, pill);
            _ugTabRoute.sizeDelta = new Vector2(480f, h);
            return h;
        }

        /// <summary>页签 5「宠物」（4.8.0 合并自 DSPMiaoPet）：内容由 PetTab 建；这里只负责容器。</summary>
        private static float BuildUgTabPet(Font f, UnityEngine.Sprite pill)
        {
            _ugTabPet = UguiKit.NewRect(_ugRoot, "tabPetc", 0f, 112f, 480f, 100f);
            float h = PetTab.BuildPage(_ugTabPet, f, pill);
            _ugTabPet.sizeDelta = new Vector2(480f, h);
            return h;
        }

        /// <summary>当前页签的内容高度（窗口高度 = 112 + 内容高 + 8）。</summary>
        private static float UgTabContentHeight(int tab)
        {
            if (tab == 0) return _ugTab0H;
            if (tab == 1) return _ugTabOrbitH;
            if (tab == 3) return _ugTabFarmH;
            if (tab == 4) return _ugTabRouteH;
            if (tab == 5) return _ugTabPetH;
            return _ugTab1H;
        }

        /// <summary>窄版标题条（双列布局用）：只铺一列宽。</summary>
        private static float UgHeaderCol(RectTransform parent, float x, float y, float w, string zh, string en, Font font)
        {
            UguiKit.NewImage(parent, "hdbc" + x + "_" + y, x - 8f, y, w + 16f, 20f, null,
                new Color32(138, 138, 146, 255), UnityEngine.UI.Image.Type.Simple, false);
            UguiKit.NewText(parent, "hdc" + x + "_" + y, x, y, w, 20f, 13, new Color32(255, 235, 80, 255),
                TextAnchor.MiddleLeft, true, font, true).text = L10n.T(zh, en);
            return y + 24f;
        }

        /// <summary>双列版开关行：标签按 EstTextWidth 估算行数自动换行（不再 best-fit 缩成 8 号字）。</summary>
        private static float UgToggleRowCol(RectTransform parent, float x, float y, float w, Font font, string label,
            Func<bool> get, Action<bool> set)
        {
            float lw = w - 26f;
            int lines = Mathf.Max(1, Mathf.CeilToInt(EstTextWidth(label, 12f) / Mathf.Max(lw - 8f, 1f)));
            float h = Mathf.Max(22f, lines * 15f + 7f);
            UnityEngine.UI.Toggle tg = UguiKit.NewToggle(parent, "tgc" + x + "_" + y, x, y, 16f, label, lw, 12,
                new Color(0.9f, 0.9f, 0.9f), font, get(), v => set(v));
            Text lb = tg.transform.Find("label") != null ? tg.transform.Find("label").GetComponent<Text>() : null;
            if (lb != null)
            {
                lb.resizeTextForBestFit = false;                      // 关掉 best-fit：双列窄行里缩到 8 号字没法看
                lb.horizontalOverflow = HorizontalWrapMode.Wrap;      // 改自动换行，按估算行数给足高度
                RectTransform lrt = lb.rectTransform;
                lrt.sizeDelta = new Vector2(lw, h);
            }
            _ugToggles.Add(tg);
            _ugToggleGets.Add(get);
            return y + h + 2f;
        }

        /// <summary>页签 2：快捷键 + 功能开关（4.7.0 双列布局：左列=快捷键修改，右列=功能开关；
        /// 1080p 单列纵向溢出屏幕，双列后高度约减半；行序与 IMGUI 版 DrawHotkeySettings 对应不变）。</summary>
        private static float BuildUgTab1(Font f, UnityEngine.Sprite pill)
        {
            BlueprintOffsetPlugin self = Instance;
            _ugTab1 = UguiKit.NewRect(_ugRoot, "tab1c", 0f, 112f, UgWinW(2), 100f);
            RectTransform c = _ugTab1;
            // 集合初始化已上移到 EnsureUguiMain（页签0 先构建；此处若重复 new 会把页签0 已加进去的条目清掉）

            const float colW = 352f;   // 双列：每列 352px（右列累计右移 72px：6 + 440 + 102 + 352 + 6 = 900）
            const float lx = 6f, rx = 542f;
            float ly = 0f, ry = 0f;

            // ============ 左列：快捷键修改 ============
            // UGUI 版交互：点「修改」→ 该行文本变「按任意键…」→ UguiTickMain 捕获主键+修饰键 → TrySet 写 cfg。
            ly = UgHeaderCol(c, lx, ly, colW, "快捷键修改（点【修改】后按键，【应用】完成）",
                "Hotkeys (click Edit, press keys, Apply)", f);
            DSPMiaoToolbox.HotkeyHub.Entry[] entries = DSPMiaoToolbox.HotkeyHub.Entries;
            _ugHkTexts = entries == null ? new Text[0] : new Text[entries.Length];
            if (entries != null)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    DSPMiaoToolbox.HotkeyHub.Entry e = entries[i];
                    // 行高 32：标签最长约 14 个字，108px 宽 12 号字自动换行成两行也放得下
                    UguiKit.NewText(c, "hk" + i, lx, ly, 176f, 30f, 12, Color.white,
                        TextAnchor.MiddleLeft, true, f).text = L10n.T(e.Label, e.LabelEn);
                    _ugHkTexts[i] = UguiKit.NewText(c, "hkv" + i, lx + 180f, ly, 252f, 30f, 12,
                        new Color(0.75f, 0.9f, 1f), TextAnchor.MiddleLeft, true, f);
                    _ugHkTexts[i].text = e.GetText();
                    int idx = i;   // 闭包捕获
                    UguiKit.NewPill(c, "hkb" + i, lx + 436f, ly + 6f, 40f, 20f, L10n.T("修改", "改"), 11, pill,
                        BlueprintOffsetPlugin.ApplyGreen, f, () => { HkButtonClicked(idx); });
                    ly += 32f;
                }
            }
            ly += 4f;

            // ============ 右列：功能开关 ============
            ry = UgHeaderCol(c, rx, ry, colW, "功能开关", "Feature toggles", f);
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("回归线传送带间距（省料间距，快捷键 F9）", "Tropic belt spacing (hotkey F9)"),
                () => TropicBeltSpacing.ModConfig.EnableSpacing != null && TropicBeltSpacing.ModConfig.EnableSpacing.Value, v =>
                {
                    if (TropicBeltSpacing.ModConfig.EnableSpacing == null) return;
                    TropicBeltSpacing.ModConfig.EnableSpacing.Value = v;
                    try { TropicBeltSpacing.ModConfig.Save(); } catch { }
                    Instance._status = L10n.T("回归线传送带间距已" + (v ? "开启" : "关闭") + "（已写入 TropicBeltSpacing.cfg）",
                        "Belt spacing turned " + (v ? "ON" : "OFF") + " (saved to TropicBeltSpacing.cfg)");
                });
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("拉传送带按 Shift 锁层高+不吸附", "Hold Shift: belt keeps height, no snap"),
                () => BuildFeatures.BeltKeepHeightEnable != null && BuildFeatures.BeltKeepHeightEnable.Value,
                v => BuildFeatures.SetBeltKeepHeight(v));
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("星球指北针（紫色 N 指向北极）", "Planet compass (N to the pole)"),
                () => BuildFeatures.CompassEnable != null && BuildFeatures.CompassEnable.Value,
                v => BuildFeatures.SetCompassEnable(v));
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("星球电力显示（发电/耗电数字）", "Stats overlay (power numbers)"),
                () => BuildFeatures.PowerDisplayEnable != null && BuildFeatures.PowerDisplayEnable.Value, v =>
                {
                    BuildFeatures.SetPowerDisplay(v);
                    Instance._status = L10n.T("星球电力显示已" + (v ? "开启" : "关闭") + "（已写入 cfg）",
                        "Stats overlay turned " + (v ? "ON" : "OFF") + " (cfg saved)");
                });
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("建造秒完成（有料秒建成）", "Instant build (finish instantly)"),
                () => InstantBuildFeature.Enabled, v =>
                {
                    InstantBuildFeature.SetEnable(v);
                    Instance._status = L10n.T("建造秒完成已" + (v ? "开启" : "关闭") + "（已写入 cfg）",
                        "Instant build turned " + (v ? "ON" : "OFF") + " (cfg saved)");
                });
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("建造师模式（免费建造）", "Builder mode (free building)"),
                () => BuildFeatures.BuilderModeEnable != null && BuildFeatures.BuilderModeEnable.Value,
                v => BuildFeatures.SetBuilderMode(v));
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("传送带切割（悬停按快捷键）", "Belt cutter (hover + hotkey)"),
                () => BuildFeatures.BeltCutEnable != null && BuildFeatures.BeltCutEnable.Value,
                v => BuildFeatures.SetBeltCutEnable(v));
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("分拣器伸入（连接时滑 0.27 格）", "Sorter advance (slide 0.27 grid)"),
                () => BuildFeatures.InserterAdvanceOn, v => BuildFeatures.SetInserterAdvance(v));
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("批量拿取传送带货物（Shift+Ctrl）", "Belt cargo grab (Shift+Ctrl)"),
                () => BeltGrabFeature.GetEnable(), v => BeltGrabFeature.SetEnable(v));

            // 自动研究队列开关（独立版在装时自动休眠不显示）+ 一键重排
            if (!AutoResearchQueueFeature.Asleep)
            {
                ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("自动研究队列（前置优先、分层排队）",
                        "Auto research queue (prereq-first, tiered)"),
                    () => AutoResearchQueueFeature.GetEnable(), v =>
                    {
                        AutoResearchQueueFeature.SetEnable(v);
                        Instance._status = L10n.T("自动研究队列已" + (v ? "开启" : "关闭") + "（已写入 cfg）",
                            "Auto research queue turned " + (v ? "ON" : "OFF") + " (cfg saved)");
                    });
                UguiKit.NewPill(c, "atqResort", rx, ry, colW, 24f, L10n.T("一键重排队列", "Re-sort queue"), 13, pill,
                    BlueprintOffsetPlugin.ApplyGreen, f, () =>
                    {
                        int rn = AutoResearchQueueFeature.ResortAll();
                        Instance._status = rn >= 0
                            ? L10n.T("已按重制版规则重排研究队列：入队 " + rn + " 项（前置优先、材料链自动回退、蓝→红→黄→紫→绿→白分层）",
                                "Queue re-sorted by the remastered rules: " + rn + " queued (prereq-first, material-chain fallback, blue→red→yellow→purple→green→white)")
                            : L10n.T("重排失败：请先进入游戏存档", "Re-sort failed: load a save first");
                    });
                ry += 28f;
            }

            // 自动圈养黑雾开关（独立版在装时自动休眠不显示）
            if (!AutoFogPenFeature.Asleep)
            {
                ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("自动圈养黑雾（Ctrl+Shift+Y 一键阵）",
                        "Dark-fog ranch (Ctrl+Shift+Y)"),
                    () => AutoFogPenFeature.GetEnable(), v =>
                    {
                        AutoFogPenFeature.SetEnable(v);
                        Instance._status = L10n.T("自动圈养黑雾已" + (v ? "开启" : "关闭") + "（已写入 cfg）",
                            "Dark-fog ranch turned " + (v ? "ON" : "OFF") + " (cfg saved)");
                    });
            }

            // 讯息冷却立即完成
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("讯息领取冷却立即完成", "Instant message reward"),
                () => CosmicMsgGuideFeature.GetClearCooldown(), v =>
                {
                    CosmicMsgGuideFeature.SetClearCooldown(v);
                    Instance._status = L10n.T("讯息领取冷却立即完成已" + (v ? "开启" : "关闭") + "（已写入 cfg）",
                        "Instant message reward turned " + (v ? "ON" : "OFF") + " (cfg saved)");
                });
            // 星图常亮 + 一键领取全部讯息装饰（开关一行，按钮下一行铺满列宽）
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("星图常亮（已找到的讯息常亮）", "Starmap always-on"),
                () => CosmicMsgGuideFeature.GetStarmapAlways(), v =>
                {
                    CosmicMsgGuideFeature.SetStarmapAlways(v);
                    Instance._status = L10n.T("星图常亮已" + (v ? "开启" : "关闭") + "（已写入 cfg）",
                        "Starmap always-on turned " + (v ? "ON" : "OFF") + " (cfg saved)");
                });
            UguiKit.NewPill(c, "cmgCollectAll", rx, ry, colW, 24f, L10n.T("一键领取全部讯息/装饰品", "Collect all messages & decorations"), 12, pill,
                BlueprintOffsetPlugin.ApplyGreen, f, () =>
                {
                    int n = CosmicMsgGuideFeature.CollectAllDecorations();
                    Instance._status = n >= 0
                        ? L10n.T("已领取 " + n + " 条讯息/装饰品的装饰奖励（冷却清零状态下可再次点击重复领取）",
                            "Collected decoration rewards from " + n + " message(s)/decoration(s) (click again to collect repeatedly while cooldown is zeroed)")
                        : L10n.T("领取失败：请先进入游戏存档", "Collect failed: load a save first");
                });
            ry += 28f;

            // 蓝图回归线自由摆放（BPTropicFree）：小标题 + 总开关 + 两个子开关
            ry = UgHeaderCol(c, rx, ry, colW, "蓝图回归线自由摆放", "Free placement across tropics", f);
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("回归线自由摆放（快捷键 Alt+U）", "Free placement (Alt+U)"),
                () => BPTropicFree.TropicFreeFeature.Enabled, v =>
                {
                    BPTropicFree.TropicFreeFeature.SetEnable(v);
                    Instance._status = L10n.T("蓝图回归线自由摆放已" + (v ? "开启" : "关闭") + "（已写入 BPTropicFree.cfg）",
                        "Free placement turned " + (v ? "ON" : "OFF") + " (saved to BPTropicFree.cfg)");
                });
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("无视回归线（放行45~48与平台越界）", "Ignore tropic limits (45~48, platform)"),
                () => BPTropicFree.TropicFreeFeature.IgnoreLimits, v =>
                {
                    BPTropicFree.TropicFreeFeature.SetIgnoreLimits(v);
                    Instance._status = L10n.T("无视回归线限制已" + (v ? "开启" : "关闭") + "（已写入 BPTropicFree.cfg）",
                        "Ignore-limits turned " + (v ? "ON" : "OFF") + " (saved to BPTropicFree.cfg)");
                });
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("锁死蓝图大小（刚性摆放）", "Lock blueprint size (rigid)"),
                () => BPTropicFree.TropicFreeFeature.UniformGrid, v =>
                {
                    BPTropicFree.TropicFreeFeature.SetUniformGrid(v);
                    Instance._status = L10n.T("锁死蓝图大小已" + (v ? "开启" : "关闭") + "（已写入 BPTropicFree.cfg）",
                        "Lock-size turned " + (v ? "ON" : "OFF") + " (saved to BPTropicFree.cfg)");
                });

            // 大矿机卫星配电站自动配套
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("大矿机旁自动摆卫星配电站", "Auto satellite substation by giant miners"),
                () => GiantMinerPlacerFeature.GetAutoPowerStation(), v =>
                {
                    GiantMinerPlacerFeature.SetAutoPowerStation(v);
                    Instance._status = L10n.T("大矿机卫星配电站自动配套已" + (v ? "开启" : "关闭") + "（下次摆放生效）",
                        "Giant miner auto satellite substation turned " + (v ? "ON" : "OFF") + " (applies to the next sweep)");
                });

            // 无敌开关（机甲 + 玩家建筑，立即生效）
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("机甲无敌（取消勾选立即恢复）", "Mecha invincible (untick to restore)"),
                () => InvincibleFeature.GetMecha(), v =>
                {
                    InvincibleFeature.SetMecha(v);
                    Instance._status = L10n.T("机甲无敌已" + (v ? "开启" : "关闭") + "（立即生效）",
                        "Mecha invincible turned " + (v ? "ON" : "OFF") + " (effective immediately)");
                });
            ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("建筑无敌（黑雾建筑照常可打）", "Building invincible (fog still attackable)"),
                () => InvincibleFeature.GetBuilding(), v =>
                {
                    InvincibleFeature.SetBuilding(v);
                    Instance._status = L10n.T("建筑无敌已" + (v ? "开启" : "关闭") + "（立即生效）",
                        "Building invincible turned " + (v ? "ON" : "OFF") + " (effective immediately)");
                });

            // 碰撞盒对齐（DSPBPColliderSnap）：开关 + 蓝图拖拽复制上限（模块未加载时整组不建，与 IMGUI 一致）
            DSPBPColliderSnap.BPColliderSnapPlugin snap = DSPBPColliderSnap.BPColliderSnapPlugin.Instance;
            if (snap != null)
            {
                ry = UgToggleRowCol(c, rx, ry, colW, f, L10n.T("碰撞盒对齐（紧贴+磁吸+复制上限）", "Collider snap (align+magnet+limit)"),
                    () => snap != null && snap.GetEnableSnap(), v =>
                    {
                        DSPBPColliderSnap.BPColliderSnapPlugin s2 = DSPBPColliderSnap.BPColliderSnapPlugin.Instance;
                        if (s2 == null) return;
                        s2.SetEnableSnap(v);
                        Instance._status = L10n.T("碰撞盒对齐已" + (v ? "开启" : "关闭") + "（已写入 DSPBPColliderSnap.cfg）",
                            "Collider snap turned " + (v ? "ON" : "OFF") + " (saved to DSPBPColliderSnap.cfg)");
                    });
                UguiKit.NewText(c, "dl", rx, ry, 96f, 24f, 12, Color.white, TextAnchor.MiddleLeft, false, f)
                    .text = L10n.T("拖拽复制上限", "Copy limit");
                _ugDragLimit = UgInputCore(c, "dlf", rx + 100f, ry, 66f, 22f, f, s => { });
                UguiKit.NewPill(c, "dlb", rx + 170f, ry, 52f, 22f, L10n.T("应用", "OK"), 12, pill,
                    BlueprintOffsetPlugin.ApplyGreen, f, () =>
                    {
                        DSPBPColliderSnap.BPColliderSnapPlugin s2 = DSPBPColliderSnap.BPColliderSnapPlugin.Instance;
                        int v;
                        if (s2 != null && int.TryParse(_ugDragLimit != null ? _ugDragLimit.text : "", out v))
                        {
                            int canonical = s2.TrySetDragLimit(v);
                            if (_ugDragLimit != null) _ugDragLimit.text = canonical.ToString();
                            Instance._status = L10n.T("已保存：蓝图拖拽复制上限 → " + canonical + "（范围 15~255，已写入 cfg，立即生效）",
                                "Saved: drag copy limit → " + canonical + " (range 15~255, cfg written, effective immediately)");
                        }
                        else
                        {
                            Instance._status = L10n.T("份数无效：「" + (_ugDragLimit != null ? _ugDragLimit.text : "") + "」（请输入 15~255 之间的整数）",
                                "Invalid count: \"" + (_ugDragLimit != null ? _ugDragLimit.text : "") + "\" (enter an integer between 15 and 255)");
                        }
                    });
                ry += 26f;
            }

            // ==== 两列之下的全宽区：气态采集站 + 重置快捷键 + 状态行 ====
            float y = Mathf.Max(ly, ry);
            for (float dy = 0f; dy < y; dy += 12f)   // 列分界白色虚线：2px 宽、6 显 6 隐
                UguiKit.NewImage(c, "dash" + dy.ToString("0"), rx - 24f, dy, 2f, 6f, null,
                    new Color(1f, 1f, 1f, 0.55f), UnityEngine.UI.Image.Type.Simple, false);
            y = UgHeader(c, y, "气态采集站全球摆放（气巨星 / 冰巨星）", "Orbital collector auto-placement (gas / ice giants)", f, UgW1);
            UguiKit.NewText(c, "gasdesc", UgX, y, UgW1, 30f, 12, new Color(0.8f, 0.85f, 0.9f),
                TextAnchor.UpperLeft, true, f).text = L10n.T(
                "在当前气态巨星轨道上按球面均匀点位摆放采集站虚影，由建造无人机送料组装。",
                "Place collector ghosts on evenly-spaced orbital points of the current gas giant; drones deliver materials.");
            y += 32f;

            UguiKit.NewText(c, "gasl", UgX, y, 130f, 24f, 13, Color.white, TextAnchor.MiddleLeft, false, f)
                .text = L10n.T("摆放数量（40~494）", "Count (40~494)");
            _ugGasCount = UgInputCore(c, "gasf", UgX + 134f, y, 120f, 22f, f, s => { });
            UguiKit.NewPill(c, "gasb", 262f, y, 64f, 22f, L10n.T("应用", "Apply"), 12, pill,
                BlueprintOffsetPlugin.ApplyGreen, f, () =>
                {
                    string canonical = GasCollectorPlacerFeature.SetCountText(_ugGasCount != null ? _ugGasCount.text : "");
                    if (canonical != null)
                    {
                        if (_ugGasCount != null) _ugGasCount.text = canonical;
                        Instance._status = L10n.T("已保存：气态采集站摆放数量 → " + canonical + "（范围 40~494，已写入 cfg）",
                            "Saved: orbital collector count → " + canonical + " (range 40~494, cfg written)");
                    }
                    else
                    {
                        Instance._status = L10n.T("数量无效：「" + (_ugGasCount != null ? _ugGasCount.text : "") + "」（请输入 40~494 之间的整数）",
                            "Invalid count: \"" + (_ugGasCount != null ? _ugGasCount.text : "") + "\" (enter an integer between 40 and 494)");
                    }
                });
            y += 26f;

            _ugGasBtn = UguiKit.NewPill(c, "gasrun", UgX, y, 110f, 24f, L10n.T("开始摆放", "Start placing"), 13, pill,
                BlueprintOffsetPlugin.ApplyGreen, f, () =>
                {
                    if (GasCollectorPlacerFeature.IsPlacing) GasCollectorPlacerFeature.CancelPlacement();
                    else GasCollectorPlacerFeature.StartPlacement();
                    _ugGasNextAt = 0f;   // 立即刷新按钮文字/状态
                });
            Transform gasBtnLabel = _ugGasBtn.transform.Find("label");
            _ugGasBtnText = gasBtnLabel != null ? gasBtnLabel.GetComponent<Text>() : null;
            _ugGasHint = UguiKit.NewText(c, "gashint", UgX + 118f, y, UgW1 - 118f, 24f, 12,
                new Color(0.7f, 0.9f, 0.7f), TextAnchor.MiddleLeft, true, f);
            y += 28f;
            _ugGasStatus = UguiKit.NewText(c, "gasstatus", UgX, y, UgW1, 20f, 12,
                new Color(1f, 0.85f, 0.4f), TextAnchor.MiddleLeft, true, f);
            y += 24f;

            // —— 重置所有快捷键：全部恢复出厂默认并写回各自 cfg（页签最下面，与 IMGUI 同一入口）——
            UguiKit.NewPill(c, "rkall", UgX, y, UgW1, 24f, L10n.T("重置所有快捷键", "Reset all hotkeys"), 13,
                pill, new Color(0.78f, 0.32f, 0.32f), f, () =>
                {
                    int okCount = DSPMiaoToolbox.HotkeyHub.ResetAll();
                    Instance.SaveQuiet();
                    _ugHkNextAt = 0f;   // 热键行文本立即刷新
                    Instance._status = L10n.T("已恢复全部默认快捷键（" + okCount + " 项，已写入各模组 cfg）",
                        "All hotkeys restored to defaults (" + okCount + " items, written to each module's cfg)");
                });
            y += 30f;

            _ugStatus1 = UguiKit.NewText(c, "status1", UgX, y + 4f, UgW1, 36f, 13, new Color(1f, 0.85f, 0.4f),
                TextAnchor.MiddleLeft, false, f, true);
            y += 44f;

            c.sizeDelta = new Vector2(UgWinW(2), y);
            return y;
        }

        /// <summary>一行功能开关（左边开关右边标签；回调翻转 cfg，与 IMGUI 版同一 setter）。</summary>
        private static float UgToggleRow(RectTransform parent, float y, Font font, string label,
            Func<bool> get, Action<bool> set)
        {
            UnityEngine.UI.Toggle tg = UguiKit.NewToggle(parent, "tg" + y, UgX, y, 16f, label, UgW - 26f, 13,
                new Color(0.9f, 0.9f, 0.9f), font, get(), v => set(v));
            _ugToggles.Add(tg);
            _ugToggleGets.Add(get);
            return y + 24f;
        }

        /// <summary>说明文字行（可指定行高，两行说明传 32）。返回新的 y。</summary>
        internal static float UgLabel(RectTransform parent, float y, string text, Font font, float h)
        {
            UguiKit.NewText(parent, "lb" + y, UgX, y, UgW, h, 13, new Color(0.8f, 0.8f, 0.8f),
                TextAnchor.MiddleLeft, false, font, true).text = text;
            return y + h + 2f;
        }

        /// <summary>InputField 工厂（与 BpQuickOffsetUse 的 NewInputFieldCore 同款）：背景即点击区，Text 永不 raycast。</summary>
        private static UnityEngine.UI.InputField UgInputCore(RectTransform parent, string name, float x, float y,
            float w, float h, Font font, Action<string> onWrite)
        {
            RectTransform rt = UguiKit.NewRect(parent, name, x, y, w, h);
            UnityEngine.UI.Image bg = rt.gameObject.AddComponent<UnityEngine.UI.Image>();
            bg.color = new Color(0f, 0.2f, 0.28f, 0.9f);
            bg.raycastTarget = true;                      // 背景即点击区
            UnityEngine.UI.InputField inp = rt.gameObject.AddComponent<UnityEngine.UI.InputField>();
            inp.targetGraphic = bg;
            inp.transition = UnityEngine.UI.Selectable.Transition.ColorTint;
            inp.lineType = UnityEngine.UI.InputField.LineType.SingleLine;
            Text txt = UguiKit.NewText(rt, "text", 6f, 0f, w - 12f, h, 13, Color.white, TextAnchor.MiddleLeft, false, font);
            inp.textComponent = txt;
            inp.text = string.Empty;
            if (onWrite != null) inp.onValueChanged.AddListener(s => onWrite(s));
            UguiKit.AttachFocusGlow(inp);                 // 聚焦高亮（点击输入框明显变色）
            return inp;
        }

        /// <summary>三个“短标签(32) + 输入框(92)”一行（与 IMGUI 版 DrawThreeFields 列位一致）。idx0 是该行在 _ugFields0 里的起始下标。</summary>
        private static float UgThreeFields(RectTransform parent, float y,
            string l1, Func<string> g1, Action<string> s1, string l2, Func<string> g2, Action<string> s2,
            string l3, Func<string> g3, Action<string> s3, int idx0, Font font)
        {
            float x = UgX;
            _ugFields0[idx0] = UgFieldCell(parent, "f" + idx0, x, y, l1, g1, s1, font);
            x += 132f;
            _ugFields0[idx0 + 1] = UgFieldCell(parent, "f" + (idx0 + 1), x, y, l2, g2, s2, font);
            x += 132f;
            _ugFields0[idx0 + 2] = UgFieldCell(parent, "f" + (idx0 + 2), x, y, l3, g3, s3, font);
            return y + 26f;
        }

        /// <summary>两个“标签(64) + 输入框(120)”一行（与 IMGUI 版 DrawTwoFields 列位一致）。</summary>
        private static float UgTwoFields(RectTransform parent, float y,
            string l1, Func<string> g1, Action<string> s1, string l2, Func<string> g2, Action<string> s2, int idx0, Font font)
        {
            float x = UgX;
            UguiKit.NewText(parent, "fl" + idx0, x, y, 64f, 24f, 13, Color.white, TextAnchor.MiddleLeft, false, font).text = l1;
            _ugFields0[idx0] = UgInputCore(parent, "f" + idx0, x + 66f, y, 120f, 22f, font, s1);
            x += 66f + 126f;
            UguiKit.NewText(parent, "fl" + (idx0 + 1), x, y, 64f, 24f, 13, Color.white, TextAnchor.MiddleLeft, false, font).text = l2;
            _ugFields0[idx0 + 1] = UgInputCore(parent, "f" + (idx0 + 1), x + 66f, y, 120f, 22f, font, s2);
            return y + 26f;
        }

        /// <summary>“标签(90) + 输入框(250)”一行（与 IMGUI 版 DrawFieldRow 列位一致）。</summary>
        private static float UgFieldRow(RectTransform parent, float y, string label,
            Func<string> get, Action<string> set, int idx, Font font)
        {
            UguiKit.NewText(parent, "fl" + idx, UgX, y, 90f, 24f, 13, Color.white, TextAnchor.MiddleLeft, false, font).text = label;
            _ugFields0[idx] = UgInputCore(parent, "f" + idx, UgX + 94f, y, 250f, 22f, font, set);
            return y + 26f;
        }

        /// <summary>三联行里的一格：短标签(32) + 输入框(92)，返回输入框。</summary>
        private static UnityEngine.UI.InputField UgFieldCell(RectTransform parent, string name, float x, float y,
            string label, Func<string> get, Action<string> set, Font font)
        {
            UguiKit.NewText(parent, name + "l", x, y, 32f, 24f, 13, Color.white, TextAnchor.MiddleLeft, false, font).text = label;
            UnityEngine.UI.InputField inp = UgInputCore(parent, name, x + 34f, y, 92f, 22f, font, set);
            return inp;
        }

        /// <summary>游戏语言切换（UguiHost.Tick 检测 LCID 变化后调用）：重建共享字体并整体重建主窗口，让 L10n.T 文案切换语言。</summary>
        internal static void OnGameLanguageChanged()
        {
            try
            {
                UguiHost.RebuildFontAndTexts();
                if (_ugRoot != null) { UnityEngine.Object.Destroy(_ugRoot.gameObject); _ugRoot = null; }
                _ugBuilt = false;
                _ugHkKey = -1;                       // 强制 EnsureUguiMain 下帧全量重建（含标题/分节头等静态文字）
                _ugSyncPending = true;
                LogToolbox("[UGUI] 语言切换：字体已重挂全部 Text，主窗口已标记整窗重建");
            }
            catch (Exception ex) { LogToolbox("[UGUI] 语言切换重建失败：" + ex.Message); }
        }

        /// <summary>UGUI 每帧同步（建议接在 BlueprintOffsetPlugin.Update 的 UguiHost.Tick() 块之后调用）。</summary>
        internal static void UguiTickMain()
        {
            BlueprintOffsetPlugin self = Instance;
            if (self == null) return;   // 极早期：插件未 Awake，不建窗不隐藏
            if (!UguiHost.UseUgui(UguiHost.FMainToolbox) || !self._showWindow)
            {
                UguiKit.SetOn(_ugRoot, false);   // IMGUI 模式 / 窗口关：隐藏 UGUI 根，交还 IMGUI
                return;
            }
            try
            {
                if (UguiHost.EnsureCanvas() == null) return;
                EnsureUguiMain();
                if (_ugRoot == null) return;
                UguiKit.SetOn(_ugRoot, true);

                // 页签：SetOn 容器 + 胶囊染色（写的是共用字段 _uiTab）
                bool tab0 = self._uiTab == 0;
                UguiKit.SetOn(_ugTab0, tab0);
                bool tabOrbit = self._uiTab == 1;                 // 页签 1：戴森球设置
                UguiKit.SetOn(_ugTabOrbit, tabOrbit);
                bool tabFarm = self._uiTab == 3;                  // 页签 3：自动农场（4.2.53）
                bool tabRoute = self._uiTab == 4;                 // 页签 4：自动航路（4.3.9）
                bool tabPet = self._uiTab == 5;                   // 页签 5：宠物（4.8.0）
                UguiKit.SetOn(_ugTabFarm, tabFarm);
                UguiKit.SetOn(_ugTabRoute, tabRoute);
                UguiKit.SetOn(_ugTabPet, tabPet);
                bool tabHot = !tab0 && !tabOrbit && !tabFarm && !tabRoute && !tabPet;
                UguiKit.SetOn(_ugTab1, tabHot);   // 页签 2：快捷键 + 功能开关
                if (_ugTab0Bg != null && _ugTab0Bg.color != (tab0 ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f)))
                    _ugTab0Bg.color = tab0 ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f);
                if (_ugTabOrbitBg != null && _ugTabOrbitBg.color != (tabOrbit ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f)))
                    _ugTabOrbitBg.color = tabOrbit ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f);
                // 4.3.9：快捷键页胶囊是 "tab2"（第二行），旧代码错用了从未赋值的 _ugTab1Bg → 该页从不染绿，这里改正
                if (_ugTab2Bg != null && _ugTab2Bg.color != (tabHot ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f)))
                    _ugTab2Bg.color = tabHot ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f);
                if (_ugTabRouteBg != null && _ugTabRouteBg.color != (tabRoute ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f)))
                    _ugTabRouteBg.color = tabRoute ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f);
                // 4.2.53：自动农场为第 4 真页签——选中染绿
                if (_ugTabFarmBg != null && _ugTabFarmBg.color != (tabFarm ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f)))
                    _ugTabFarmBg.color = tabFarm ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f);
                if (_ugTabPetBg != null && _ugTabPetBg.color != (tabPet ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f)))
                    _ugTabPetBg.color = tabPet ? BlueprintOffsetPlugin.ApplyGreen : new Color(0.4f, 0.4f, 0.45f, 1f);

                // 戴森球设置内嵌 UI 每帧驱动（10Hz 节流在 TickEmbedded 内部；非本页签时为不可见零开销）
                if (OrbitCalcUI.Instance != null) OrbitCalcUI.Instance.TickEmbedded(tabOrbit);

                // 自动航路页每帧同步（开关/倍率/状态行/航路列表；非本页签时不调用）
                if (tabRoute) AutoRouteUi.Sync();

                // 宠物页每帧同步（总开关/状态行/行配色；非本页签时不调用）
                if (tabPet) PetTab.Sync();

                // 窗口高度跟当前页签内容走（切页签/重建页签后自动贴合，底部不留空白）
                float wantH = 112f + UgTabContentHeight(self._uiTab) + 8f;
                float wantW = UgWinW(self._uiTab);
                if (_ugRoot.sizeDelta.y != wantH || _ugRoot.sizeDelta.x != wantW)   // 宽高任一变了都重贴背景（修：切页签时高度恰好相同导致背景残留旧宽度、只显示一半）
                {
                    _ugRoot.sizeDelta = new Vector2(UgWinW(self._uiTab), wantH);
                    RectTransform bgRt = _ugRoot.Find("bg") as RectTransform;
                    if (bgRt != null)
                    {
                        bgRt.sizeDelta = _ugRoot.sizeDelta;
                        UnityEngine.UI.Image bgImg = bgRt.GetComponent<UnityEngine.UI.Image>();
                        if (bgImg != null && bgImg.sprite != null && Mathf.RoundToInt(bgImg.sprite.rect.height) != (int)wantH)
                            bgImg.sprite = BpBgSprite((int)wantH);   // m19401：换当前页签高度烘焙好的蓝图背景
                    }
                }

                // 开窗/清零时才把字段值写进输入框（防每帧覆盖用户正在输入的内容）
                if (_ugSyncPending && _ugFields0 != null)
                {
                    _ugSyncPending = false;
                    string[] vals =
                    {
                        self._ox, self._oy, self._oz, self._layers, self._layerHeight,
                        self._sx, self._sy, self._sz, self._rotDeg, self._autoStepText, self._autoCalibText
                    };
                    for (int i = 0; i < _ugFields0.Length && i < vals.Length; i++)
                        if (_ugFields0[i] != null) _ugFields0[i].text = vals[i] ?? "0";
                    if (_ugDragLimit != null)
                    {
                        DSPBPColliderSnap.BPColliderSnapPlugin snap = DSPBPColliderSnap.BPColliderSnapPlugin.Instance;
                        if (snap != null) _ugDragLimit.text = snap.GetDragLimit().ToString();
                    }
                    if (_ugGasCount != null) _ugGasCount.text = GasCollectorPlacerFeature.GetCountText();
                }

                // 镜像文本（SetText 去抖：只有变化才写）
                UguiKit.SetText(_ugBpDesc, self._bpDesc);
                if (self._summarySteps != self._appliedSteps)
                {
                    self._summarySteps = self._appliedSteps;
                    self.RefreshOffsetSummary();
                }
                UguiKit.SetText(_ugOffsetSummary, self._offsetSummary);
                UguiKit.SetText(_ugLastBounds, self._lastBoundsText);
                UguiKit.SetText(_ugStatus0, self._status);
                UguiKit.SetText(_ugStatus1, self._status);

                // 气态采集站摆放控件：按钮文字（开始/取消）+ 星球提示 + 状态行（0.5s 节流，SetText 去抖）
                if (_ugGasBtn != null)
                {
                    float gasNow = UnityEngine.Time.unscaledTime;
                    if (gasNow >= _ugGasNextAt)
                    {
                        _ugGasNextAt = gasNow + 0.5f;
                        bool gasPlacing = GasCollectorPlacerFeature.IsPlacing;
                        UguiKit.SetText(_ugGasBtnText, gasPlacing ? L10n.T("取消摆放", "Cancel") : L10n.T("开始摆放", "Start placing"));
                        UguiKit.SetText(_ugGasHint, GasCollectorPlacerFeature.PlanetHint());
                        UguiKit.SetText(_ugGasStatus, GasCollectorPlacerFeature.StatusText);
                    }
                }

                // 开关行：每帧 SetIsOnWithoutNotify 同步（不触发 onChanged，跟随 cfg/外部修改）
                if (_ugToggles != null)
                {
                    for (int i = 0; i < _ugToggles.Count && i < _ugToggleGets.Count; i++)
                        if (_ugToggles[i] != null) _ugToggles[i].SetIsOnWithoutNotify(_ugToggleGets[i]());
                }
                // 互斥选择组：同上
                if (_ugSegs != null)
                {
                    for (int i = 0; i < _ugSegs.Count && i < _ugSegGets.Count; i++)
                        if (_ugSegs[i] != null)
                            _ugSegs[i].SetIsOnWithoutNotify(_ugSegGets[i]() == (i < _ugSegIdx.Count ? _ugSegIdx[i] : -1));
                }

                // 热键行文本 + 等待按键状态
                DSPMiaoToolbox.HotkeyHub.Entry[] entries = DSPMiaoToolbox.HotkeyHub.Entries;
                if (entries != null && _ugHkTexts != null)
                {
                    // 0.5s 节流（对齐 IMGUI 路径 :1986 的做法）：GetText 每行每帧分配新字符串，
                    // ×19 行是 UGUI 主窗口最大常驻 GC 源；进入/退出编辑时立即刷新一次保证交互即时。
                    float now = UnityEngine.Time.unscaledTime;
                    if (_ugHkEditIdx != _ugHkLastWait)
                    {
                        _ugHkLastWait = _ugHkEditIdx;
                        _ugHkNextAt = now;   // 进入/退出编辑当帧立刻刷
                    }
                    if (now >= _ugHkNextAt)
                    {
                        _ugHkNextAt = now + 0.5f;
                        for (int i = 0; i < _ugHkTexts.Length && i < entries.Length; i++)
                            UguiKit.SetText(_ugHkTexts[i], entries[i].GetText());
                    }
                }
                UguiHkEditTick();
            }
            catch (Exception ex)
            {
                // 全身兜底：销毁 UGUI 根 + 清空构建标志，自然落回 IMGUI（该功能被 UguiHost 标记回退）
                UguiHost.FallBack(UguiHost.FMainToolbox, "工具箱主窗口", ex);
                LogToolbox("[UI诊断] 堆栈: " + ex.StackTrace);
                if (_ugRoot != null) { UnityEngine.Object.Destroy(_ugRoot.gameObject); _ugRoot = null; }
                _ugBuilt = false;
                _ugTab0 = null;
                _ugTabOrbit = null;
                _ugTab1 = null;
                _ugTabFarm = null;   // 4.2.53 页签 3
                _ugTabRoute = null;  // 4.3.9 页签 4
                AutoRouteUi.Forget();  // 页签已被销毁：丢掉指向旧控件的引用
                _ugTab0Bg = null;
                _ugTabOrbitBg = null;
                _ugTab2Bg = null;
                _ugTabFarmBg = null;
                _ugTabRouteBg = null;
                _ugFields0 = null;
                _ugToggles = null;
                _ugToggleGets = null;
                _ugSegs = null;
                _ugSegGets = null;
                _ugSegIdx = null;
                _ugHkTexts = null;
                _ugDragLimit = null;
                _ugGasCount = null;
                _ugGasBtn = null;
                _ugGasBtnText = null;
                _ugGasHint = null;
                _ugGasStatus = null;
                _ugHkEdit = null;
                _ugHkEditIdx = -1;
                _ugHkValText = null;
                _ugBpDesc = null;
                _ugOffsetSummary = null;
                _ugLastBounds = null;
                _ugStatus0 = null;
                _ugStatus1 = null;
            }
        }

        // 4.2.72：旧的 UguiSegIndexOf（解析 Toggle 名 "sg<y>_<idx>" 还原下标，每帧 Substring 分配）
        // 已由构建期记录的 _ugSegIdx 取代，此处删除以免再被误用。

        /// <summary>热键行「修改/应用」按钮：未编辑=进入文本编辑；编辑中=提交（IMGUI 版同款纯文本交互）。</summary>
        private static void HkButtonClicked(int idx)
        {
            if (_ugHkEditIdx == idx) { CommitHkEdit(); return; }
            EnterHkEdit(idx);
        }

        /// <summary>进入第 idx 行编辑：隐藏显示 Text、原位建 InputField（预填当前快捷键）、按钮文字改「应用」。</summary>
        private static void EnterHkEdit(int idx)
        {
            ExitHkEdit();   // 其它行还在编辑：先还原
            DSPMiaoToolbox.HotkeyHub.Entry[] entries = DSPMiaoToolbox.HotkeyHub.Entries;
            if (entries == null || idx < 0 || idx >= entries.Length || _ugTab1 == null) return;
            Text val = _ugHkTexts != null && idx < _ugHkTexts.Length ? _ugHkTexts[idx] : null;
            if (val == null) return;
            RectTransform vr = val.rectTransform;
            _ugHkValText = val;
            val.gameObject.SetActive(false);
            Font f = UguiHost.Font;
            // NewRect 约定 anchoredPosition=(x, -y)（y 向下为正）；读回来的 y 是负值，传入前要取负
            _ugHkEdit = UgInputCore(_ugTab1, "hke", vr.anchoredPosition.x, -vr.anchoredPosition.y,
                vr.sizeDelta.x, vr.sizeDelta.y, f, s => { });
            _ugHkEdit.text = entries[idx].GetText();
            _ugHkEditIdx = idx;
            Transform btnT = _ugTab1.Find("hkb" + idx);
            UnityEngine.UI.Button btn = btnT != null ? btnT.GetComponent<UnityEngine.UI.Button>() : null;
            if (btn != null)
            {
                Text lbl = UguiKit.PillLabel(btn);
                if (lbl != null) lbl.text = L10n.T("应用", "Apply");
            }
            _ugHkLastWait = -2;   // 强制立即刷新镜像
        }

        /// <summary>提交编辑：解析成功 → TrySet 写 cfg + 底部状态行「已保存」并退出；失败 → 底部提示「快捷键无效」并留在编辑态改完再点。</summary>
        private static void CommitHkEdit()
        {
            int idx = _ugHkEditIdx;
            if (idx < 0 || _ugHkEdit == null) { ExitHkEdit(); return; }
            DSPMiaoToolbox.HotkeyHub.Entry[] entries = DSPMiaoToolbox.HotkeyHub.Entries;
            if (entries == null || idx >= entries.Length) { ExitHkEdit(); return; }
            DSPMiaoToolbox.HotkeyHub.Entry e = entries[idx];
            KeyCode main; KeyCode[] mods;
            if (!DSPMiaoToolbox.HotkeyHub.TryParse(_ugHkEdit.text, out main, out mods))
            {
                Instance._status = L10n.T(
                    "快捷键无效：「" + _ugHkEdit.text + "」（示例：F9、LeftAlt + Alpha5、LeftControl + LeftShift + K；可写 ALT/CTRL/SHIFT/ESC/数字 简写）",
                    "Invalid hotkey: \"" + _ugHkEdit.text + "\" (examples: F9, LeftAlt + Alpha5, LeftControl + LeftShift + K; ALT/CTRL/SHIFT/ESC/digit shorthand ok)");
                return;   // 留在编辑态，改正后再点「应用」
            }
            string canonical = e.TrySet(main, mods);
            if (canonical == null)
            {
                Instance._status = L10n.T(
                    "保存失败：" + e.Label + "（对应功能未加载成功，无法写入）",
                    "Save failed: " + e.LabelEn + " (target module not loaded, cannot write)");
                return;
            }
            Instance._status = L10n.T(
                "已保存：" + e.Label + " → " + canonical + "（已写入 cfg，立即生效）",
                "Saved: " + e.LabelEn + " → " + canonical + " (cfg written, effective immediately)");
            ExitHkEdit();
        }

        /// <summary>退出编辑（不提交）：销毁 InputField、还原显示 Text 与按钮文字。</summary>
        private static void ExitHkEdit()
        {
            if (_ugHkEdit != null) { UnityEngine.Object.Destroy(_ugHkEdit.gameObject); _ugHkEdit = null; }
            if (_ugHkValText != null) { _ugHkValText.gameObject.SetActive(true); _ugHkValText = null; }
            if (_ugHkEditIdx >= 0 && _ugTab1 != null)
            {
                Transform btnT = _ugTab1.Find("hkb" + _ugHkEditIdx);
                UnityEngine.UI.Button btn = btnT != null ? btnT.GetComponent<UnityEngine.UI.Button>() : null;
                if (btn != null)
                {
                    Text lbl = UguiKit.PillLabel(btn);
                    if (lbl != null) lbl.text = L10n.T("修改", "Edit");
                }
            }
            _ugHkEditIdx = -1;
            _ugHkLastWait = -2;   // 强制立即刷新镜像
        }

        /// <summary>编辑期间每帧：Esc 取消编辑（快捷键改为纯文本输入 + 应用，不做按键捕获）。</summary>
        private static void UguiHkEditTick()
        {
            if (_ugHkEditIdx >= 0 && Input.GetKeyDown(KeyCode.Escape))
            {
                ExitHkEdit();
                if (Instance != null) Instance._status = L10n.T("已取消修改快捷键", "Hotkey edit cancelled");
            }
        }

        #endregion

        // ==================== 功能实现 ====================

        /// <summary>从游戏剪贴板读取蓝图代码。</summary>
        private void ReadFromClipboard()
        {
            try
            {
                string text = GUIUtility.systemCopyBuffer;
                if (string.IsNullOrEmpty(text))
                {
                    _status = DSPBlueprintOffset.L10n.T("剪贴板为空，请先在游戏内复制蓝图代码", "Clipboard empty — copy a blueprint code in game first");
                    return;
                }

                BlueprintData bp = BlueprintData.CreateNew();
                BlueprintDataIOError err = bp.FromBase64String(text.Trim());
                if (err != BlueprintDataIOError.OK || bp.buildings == null || bp.buildings.Length == 0)
                {
                    _bp = null;
                    _bpOriginal = null;
                    _bpDesc = DSPBlueprintOffset.L10n.T("(未载入蓝图)", "(no blueprint loaded)");
                    ResetCounters();
                    _status = DSPBlueprintOffset.L10n.T("读取失败：", "Read failed: ") + err;
                    return;
                }

                _bp = bp;
                _bpOriginal = bp.Clone(); // 失败时为 null，仅影响“还原”功能
                ResetCounters();
                _bpDesc = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("已载入：{0} | 建筑 {1} 个", "Loaded: {0} | {1} buildings"),
                    string.IsNullOrEmpty(bp.shortDesc) ? DSPBlueprintOffset.L10n.T("(无描述)", "(no description)") : bp.shortDesc,
                    bp.buildings.Length);
                _status = DSPBlueprintOffset.L10n.T("读取成功（此时剪贴板尚未被修改）", "Loaded (clipboard not modified yet)");
            }
            catch (Exception ex)
            {
                _status = DSPBlueprintOffset.L10n.T("读取异常：", "Read error: ") + ex.Message;
            }
        }

        /// <summary>把输入的偏移量应用到内存蓝图（不写剪贴板）。</summary>
        private void ApplyOffset()
        {
            if (!RequireBlueprint()) return;

            float ox, oy, oz;
            if (!TryParse4(_ox, out ox)) { _status = OffsetBadNumStatus("X", _ox); return; }
            if (!TryParse4(_oy, out oy)) { _status = OffsetBadNumStatus("Y", _oy); return; }
            if (!TryParse4(_oz, out oz)) { _status = OffsetBadNumStatus("Z", _oz); return; }

            if (ox == 0f && oy == 0f && oz == 0f)
            {
                _status = DSPBlueprintOffset.L10n.T("偏移量为 0，未做任何修改", "Offset is 0 — nothing changed");
                return;
            }

            BlueprintBuilding[] buildings = _bp != null ? _bp.buildings : null;
            if (buildings == null) { _status = DSPBlueprintOffset.L10n.T("偏移异常：蓝图建筑列表为空", "Offset error: building list is empty"); return; }

            // 先快照：Z 超界要整体回滚（本操作是原地修改，直接“取消”会留下改了一半的数据）；
            // 快照放在 try 外，中途异常时 catch 也能用它回滚
            float[] backup = new float[buildings.Length * 6];
            for (int i = 0; i < buildings.Length; i++)
            {
                BlueprintBuilding b = buildings[i];
                if (b == null) { continue; }
                backup[i * 6 + 0] = b.localOffset_x;
                backup[i * 6 + 1] = b.localOffset_y;
                backup[i * 6 + 2] = b.localOffset_z;
                backup[i * 6 + 3] = b.localOffset_x2;
                backup[i * 6 + 4] = b.localOffset_y2;
                backup[i * 6 + 5] = b.localOffset_z2;
            }

            try
            {
                for (int i = 0; i < buildings.Length; i++)
                {
                    BlueprintBuilding b = buildings[i];
                    if (b == null) { continue; }

                    // 起点
                    b.localOffset_x = Round4(b.localOffset_x + ox);
                    b.localOffset_y = Round4(b.localOffset_y + oy);
                    b.localOffset_z = Round4(b.localOffset_z + oz);

                    // 终点（传送带等建筑的第二个端点），必须同步偏移，否则建筑会被拉长
                    b.localOffset_x2 = Round4(b.localOffset_x2 + ox);
                    b.localOffset_y2 = Round4(b.localOffset_y2 + oy);
                    b.localOffset_z2 = Round4(b.localOffset_z2 + oz);
                }

                _bp.CheckBuildingData(); // 让游戏整理内部索引 / 连接关系

                // 与叠加/线性变换同口径：偏移后 Z 高度超界会让整张蓝图被游戏拒收，
                // 这里提前拦截并整体回滚到偏移前
                string badOffsetZ;
                if (!AllZInRange(buildings, out badOffsetZ))
                {
                    RollbackBuildingOffsets(buildings, backup);
                    _bp.CheckBuildingData();
                    _status = badOffsetZ;
                    return;
                }

                _appliedSteps++;
                _sumX = Round4(_sumX + ox);
                _sumY = Round4(_sumY + oy);
                _sumZ = Round4(_sumZ + oz);

                _status = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("已偏移 ({0:F4}, {1:F4}, {2:F4})，建筑 {3} 个。结果仅在内存中。", "Offset by ({0:F4}, {1:F4}, {2:F4}) on {3} buildings. In memory only."),
                    ox, oy, oz, buildings.Length);
            }
            catch (Exception ex)
            {
                // 中途异常：回滚到偏移前，避免留下改了一半的数据与提示/计数不一致
                RollbackBuildingOffsets(buildings, backup);
                try { _bp.CheckBuildingData(); }
                catch (Exception exCbd)
                {
                    // 4.2.72：这里原为空 catch —— 回滚后的索引整理失败会被完全吞掉，随后玩家
                    // 继续在「结构已损坏」的蓝图数据上点写回/应用，症状（建筑消失、连接错位）
                    // 与真正原因毫无关联。至少留一条带异常类型的日志。
                    LogToolbox("[偏移回滚] CheckBuildingData 失败: " + exCbd.GetType().Name + " " + exCbd.Message);
                }
                _status = DSPBlueprintOffset.L10n.T("偏移异常：", "Offset error: ") + ex.Message;
            }
        }

        /// <summary>把建筑坐标数组整体恢复到快照状态（偏移/异常/Z 超界回滚共用）。</summary>
        private static void RollbackBuildingOffsets(BlueprintBuilding[] buildings, float[] backup)
        {
            for (int i = 0; i < buildings.Length; i++)
            {
                BlueprintBuilding b = buildings[i];
                if (b == null) { continue; }
                b.localOffset_x = backup[i * 6 + 0];
                b.localOffset_y = backup[i * 6 + 1];
                b.localOffset_z = backup[i * 6 + 2];
                b.localOffset_x2 = backup[i * 6 + 3];
                b.localOffset_y2 = backup[i * 6 + 4];
                b.localOffset_z2 = backup[i * 6 + 5];
            }
        }

        /// <summary>
        /// 垂直叠加：把当前蓝图沿 Z 轴复制成多层，第 i 层统一抬高 “每层间隔 × i”。
        /// 每一层都是整体克隆，因此层内传送带/分拣器的连线完整保留，层与层之间不互连。
        /// </summary>
        private void ApplyStack()
        {
            if (!RequireBlueprint()) return;

            int layers;
            if (!NumericParse.TryParseInt(_layers, out layers))
            {
                _status = DSPBlueprintOffset.L10n.T("叠加层数格式错误：「", "Invalid layer count: \"") + NumericParse.DescribeRaw(_layers) + DSPBlueprintOffset.L10n.T("」不是整数", "\" is not an integer");
                return;
            }
            if (layers < 1)
            {
                _status = DSPBlueprintOffset.L10n.T("叠加层数至少为 1", "Layer count must be at least 1");
                return;
            }
            if (layers == 1)
            {
                _status = DSPBlueprintOffset.L10n.T("叠加层数为 1，未做修改", "Layer count is 1 — nothing to do");
                return;
            }

            float layerHeight;
            if (!TryParse4(_layerHeight, out layerHeight))
            {
                _status = DSPBlueprintOffset.L10n.T("每层间隔格式错误：「", "Invalid layer gap: \"") + NumericParse.DescribeRaw(_layerHeight) + DSPBlueprintOffset.L10n.T("」不是合法数字（最多 4 位小数）", "\" is not a number (up to 4 decimals)");
                return;
            }
            if (layerHeight == 0f)
            {
                _status = DSPBlueprintOffset.L10n.T("每层间隔为 0，各层会完全重叠，已取消", "Layer gap is 0 (layers would overlap) — cancelled");
                return;
            }

            int baseCount = _bp.buildings.Length;
            long total = (long)baseCount * layers;
            if (total > MaxBlueprintBuildings)
            {
                _status = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("叠加后建筑数 {0} 超过游戏上限 {1}，已取消（当前 {2} 个 × {3} 层）", "Stacked building count {0} exceeds game limit {1} — cancelled ({2} × {3} layers)"),
                    total, MaxBlueprintBuildings, baseCount, layers);
                return;
            }

            try
            {
                BlueprintData result = _bp.Clone();
                if (result == null || result.buildings == null)
                {
                    _status = DSPBlueprintOffset.L10n.T("叠加失败：蓝图克隆失败", "Stack failed: could not clone blueprint");
                    return;
                }

                List<BlueprintBuilding> all = new List<BlueprintBuilding>((int)total);
                all.AddRange(result.buildings); // 第 0 层保持原位

                for (int layer = 1; layer < layers; layer++)
                {
                    BlueprintData one = _bp.Clone();
                    if (one == null || one.buildings == null)
                    {
                        _status = DSPBlueprintOffset.L10n.T("叠加失败：第 ", "Stack failed: layer ") + (layer + 1).ToString(CultureInfo.InvariantCulture) + DSPBlueprintOffset.L10n.T(" 层克隆失败", " clone failed");
                        return;
                    }

                    float dz = Round4(layerHeight * layer);
                    BlueprintBuilding[] bs = one.buildings;
                    for (int i = 0; i < bs.Length; i++)
                    {
                        BlueprintBuilding b = bs[i];
                        b.localOffset_z = Round4(b.localOffset_z + dz);
                        b.localOffset_z2 = Round4(b.localOffset_z2 + dz);
                    }
                    all.AddRange(bs);
                }

                BlueprintBuilding[] merged = all.ToArray();
                // 重排 index：游戏在导出连线时用的是“目标建筑的 index 字段”，
                // 所以这里必须让 index 与数组下标一致，层内连线才不会串到别的层。
                for (int i = 0; i < merged.Length; i++)
                {
                    merged[i].index = i;
                }

                result.buildings = merged;
                result.CheckBuildingData();
                string badZ;
                if (!AllZInRange(result.buildings, out badZ)) { _status = badZ; return; }
                _bp = result;

                _status = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("垂直叠加完成：{0} 层 × 层高 {1:F4}（第 1 层不动），共 {2} 个建筑。结果仅在内存中。", "Stacked: {0} layers × gap {1:F4} (layer 1 untouched), {2} buildings total. In memory only."),
                    layers, layerHeight, merged.Length);
            }
            catch (Exception ex)
            {
                _status = DSPBlueprintOffset.L10n.T("叠加异常：", "Stack error: ") + ex.Message;
            }
        }

        // ==================== 整行自动线性变换（以下方法均由 v5.2.1 IL 反编译恢复） ====================

        /// <summary>
        /// 整行自动线性变换：按 Y 坐标把建筑分组成“纬度行”，逐行把 X 跨度缩放到目标宽度。
        /// 档位 option 对应 TargetShareNames/TargetShareDenoms；目标宽度可被 cfg（目标宽度_1_N_球）覆盖。
        /// </summary>
        /// <summary>建筑占地宽缓存（modelIndex → 蓝图占地格宽，按 yaw 近似换算），避免逐建筑查 LDB。</summary>
        private readonly Dictionary<short, double> _footWidthCache = new Dictionary<short, double>();

        /// <summary>
        /// 6.4.1：环形坐标解卷绕。
        /// 蓝图本地 X 是“绕行星一圈 ringWidth 格”的环形坐标（ringWidth = areaSegments × 5，
        /// 如 800 格环）。全环/跨 0 点的设计会把跨越 0 点的那一端存成 ringWidth−小量
        /// （实测：pos1 x=-0.38 而 x2=799.48，800 格环），直接按数值求跨度会虚胖 20 倍。
        /// 当某 area 的坐标跨度超过半环时，把大于半环的坐标整体减去 ringWidth 恢复连续。
        /// </summary>
        private static void UnwrapRingX(BlueprintData clone)
        {
            if (clone == null || clone.buildings == null || clone.buildings.Length == 0) return;
            if (clone.areas == null || clone.areas.Length == 0) return;

            BlueprintBuilding[] bs = clone.buildings;
            Dictionary<byte, double> ringByArea = new Dictionary<byte, double>();
            for (int a = 0; a < clone.areas.Length; a++)
            {
                BlueprintArea ar = clone.areas[a];
                if (ar == null) continue;
                double rw = (double)ar.areaSegments * 5.0;
                if (rw > 0) ringByArea[(byte)a] = rw;
            }
            if (ringByArea.Count == 0) return;

            foreach (KeyValuePair<byte, double> kv in ringByArea)
            {
                double rw = kv.Value;
                double mn = double.MaxValue, mx = double.MinValue;
                bool any = false;
                for (int i = 0; i < bs.Length; i++)
                {
                    BlueprintBuilding b = bs[i];
                    if (b == null || b.areaIndex != kv.Key) continue;
                    any = true;
                    // 2.23.25 修复：单体建筑 x2/y2/z2 全 0（与 ComputeBounds、阶梯跨度同一口径），
                    // 必须排除——否则 mn 被拖到 0，"跨度>半环"判据退化成"max_x>半环"，
                    // 内容起点 x>0 的非环绕蓝图会被误判跨 0 点整体撕开。
                    double lo = (double)b.localOffset_x;
                    double hi = lo;
                    if (b.localOffset_x2 != 0f || b.localOffset_y2 != 0f || b.localOffset_z2 != 0f)
                    {
                        lo = Math.Min(lo, (double)b.localOffset_x2);
                        hi = Math.Max(hi, (double)b.localOffset_x2);
                    }
                    if (lo < mn) mn = lo;
                    if (hi > mx) mx = hi;
                }
                if (!any) continue;
                if (mx - mn <= rw * 0.5) continue;   // 未超过半环：无需解卷绕

                float shift = (float)rw;
                for (int i = 0; i < bs.Length; i++)
                {
                    BlueprintBuilding b = bs[i];
                    if (b == null || b.areaIndex != kv.Key) continue;
                    if (b.localOffset_x > rw * 0.5) b.localOffset_x -= shift;
                    if (b.localOffset_x2 > rw * 0.5) b.localOffset_x2 -= shift;
                }
            }
        }

        private void ApplyAutoScale(int option)
        {
            ApplyAutoScaleCore(option);
        }

        /// <summary>
        /// 6.5.0：等比纬线自动宽度（免选档位）。每阶梯目标宽 = 原拖放宽 × seg(该阶纬线)/seg(机甲纬线)，
        /// 即蓝图占纬线的千分比（角宽）恒定：向两极爬随纬线周长自动收窄，向赤道爬自动放宽（封顶一圈格数）。
        /// 底座宽推算、纬度自调、占地保底、锚点刚体缩放、RepairConnectors 与档位模式完全复用。
        /// </summary>
        private void ApplyAutoScaleProportional()
        {
            ApplyAutoScaleCore(-1);
        }

        private void ApplyAutoScaleCore(int option)
        {
            if (!RequireBlueprint()) return;

            bool prop = option < 0;   // -1 = 等比纬线模式（不查档位表）
            if (!prop && (option >= TargetShareDenoms.Length || option >= TargetRefWidths.Length))
            {
                _status = "自动变换：目标占地选项无效";
                return;
            }

            try
            {
                int denom = prop ? 0 : TargetShareDenoms[option];
                float targetWidth = prop
                    ? 0f
                    : (TargetRefWidthEntries != null && option < TargetRefWidthEntries.Length && TargetRefWidthEntries[option] != null)
                        ? TargetRefWidthEntries[option].Value
                        : TargetRefWidths[option];

                BlueprintData clone = _bp.Clone();
                if (clone == null || clone.buildings == null || clone.buildings.Length == 0)
                {
                    _status = DSPBlueprintOffset.L10n.T("自动变换失败：蓝图克隆失败或没有建筑", "Auto transform failed: clone failed or no buildings");
                    return;
                }

                // 6.4.1：环形坐标解卷绕（全环蓝图跨越 0 点时，端点会被存成 ringWidth−小量，
                // 例如 pos1 x=-0.38 而 x2=799.48（800 格环）。不处理的话跨度会虚胖成 800，
                // 缩放比被压到 0.08，整条蓝图叠死在 3 格里（贴出全红）。
                UnwrapRingX(clone);

                float minX, maxX, minY, maxY;
                ComputeBounds(clone.buildings, out minX, out maxX, out minY, out maxY);

                // 6.4.0：Y 坐标一律原样保留，绝不取整！
                // 高纬度复制蓝图时，游戏给的是投影坐标：纬线在本地系里不是整数格
                // （实测：对撞机行 y=3.4258 / 0.0102，分拣器通道 y=2.5492/1.9499/1.4859/0.8827，
                //   传送带四条道 y=1.715/1.716/1.720/1.721，两个 z 层）。
                // 6.1.0~6.3.0 的“y 栅格化（取整）”会把 2.5492→3（撞进行程）、四条带道塌成一线，
                // 造成“Y 向内挤压、贴出全红”；低纬度本地 Y 恰好是整数才没暴露。
                // 游戏粘贴时自己会把每个建筑投影吸附到目标纬线，模组预取整是多余且有害的。

                List<BlueprintBuilding> all = new List<BlueprintBuilding>();
                foreach (BlueprintBuilding b in clone.buildings)
                {
                    if (b == null) continue;
                    all.Add(b);
                }
                all.Sort((a, b) => a.localOffset_y.CompareTo(b.localOffset_y));

                // 6.1.0：阶梯刚体缩放（修复“上下建筑错位”）。
                // 6.0.0 的注释声称“全局统一缩放”，实际代码仍是逐行缩放：每行用自己的比例
                // （目标宽 / 该行跨度）和自己的锚点（该行西/东边缘）原位缩放，后果——
                //   ① 行间电力杆 / 竖向 feeder / 分拣器与上下两行的相对位置被按不同映射拆开，
                //      贴出后上下相邻建筑错位、电网断开（界面上的“未接电网”警告）；
                //   ② x 跨度为 0 的行（竖直传送带列等）被整行跳过，完全没缩放；
                //   ③ 对角 / 阶梯布局的行间距不随内容一起收缩，整体斜率被破坏。
                // 现改为：全体建筑按 y 直接划入阶梯（不再逐行分组），每个阶梯求出一个统一
                // 比例 + 统一锚点（全蓝图整体西 / 东边缘），阶梯内所有建筑（含传送带 /
                // 分拣器两端）做同一映射的刚体缩放——上下相对位置严格保持；跨阶梯建筑的
                // 两端按各自阶梯比例映射（阶梯向两极收窄本身是设计目标）。
                float globalSpan = maxX - minX;
                if (globalSpan < 0.01f)
                {
                    _status = DSPBlueprintOffset.L10n.T("自动变换失败：蓝图 X 方向宽度为 0", "Auto transform failed: blueprint X width is 0");
                    return;
                }

                // 底座宽自动推算（6.0.0）：粘贴后的实际占地 = 坐标跨度 + 建筑底座宽，
                // 底座宽随建筑类型不同（研究站 / 制造台 / 熔炉…）而不同，
                // 固定校准值换一种建筑就不准。
                // 蓝图的拖放宽度 dragBoxSize_x 本身就是“坐标跨度 + 底座宽”，因此：
                //     底座宽 = 原拖放宽度 − 原坐标跨度
                // 直接从蓝图自身自动推算，换任何建筑类型都自动适配；
                // 缩放后拖放宽度 = 目标宽度，与 1/N 参考地基蓝图的拖放宽度一致。
                float oldDragW = clone.dragBoxSize_x;
                float footprint = oldDragW - globalSpan;
                if (footprint < 0f) footprint = 0f;

                // 手动微调（cfg，默认 1.5）：自动推算后按 1/20 实测仍偏大约 1.5 格
                // （游戏的拖放宽度比真实占地略小一小段），故默认再扣 1.5；
                // 不同蓝图如仍有细差可在此增减。
                // 手动微调（窗口/cfg 可调，默认 -0.5）：球面收敛公式下按各带实测校准，
                // 28.8° 带定准 0.7 后，28° 附近实测又窄 2.3 格 → 0.7 − 2.3 = -0.5（负值 = 放宽）；
                // 不同蓝图如仍有细差可在窗口里直接增减（会自动保存到 cfg）。
                float calib;
                if (!NumericParse.TryParseFloat4(_autoCalibText ?? "", out calib))
                {
                    calib = (AutoScaleCalib != null) ? AutoScaleCalib.Value : -0.3f;
                }

                // 球面网格公式（按游戏 PlanetGrid 真实查找表逐字复刻，纬度格距 0.36°）：
                // 纬度线号 = round(|站位纬度|/0.36) + 行序；粗段索引 latIdx = floor(纬度/1.8° − 0.1)
                // 粗段数 = segmentTable[ceil(|cos(1.8°×latIdx)|×200)]；一圈格数 = 粗段数 × 5
                // 该行目标宽 = 一圈格数 × (档位值 − 1)/1000 + 1 − 底座宽 − 微调（坐标 4 位小数）
                double mechaLat = ReadMechaLatitude();
                if (double.IsNaN(mechaLat))
                {
                    _status = DSPBlueprintOffset.L10n.T("自动变换失败：未读取到机甲站位（需站在行星表面上）", "Auto transform failed: no mecha position (stand on a planet surface)");
                    return;
                }
                int mechaRing = (int)Math.Round(Math.Abs(mechaLat) / 0.36);

                // 等比纬线模式（6.5.0）：以机甲所在纬线的一圈格数为基准，各阶梯按
                // seg(阶梯纬线)/seg(机甲纬线) 的比例缩放整图拖放宽——千分比（角宽）恒定。
                int seg0 = 0;
                double baseCells = 0.0;
                float maxStepDrag = 0f;
                if (prop)
                {
                    int lat0 = (int)Math.Floor(mechaRing * 0.36 / 1.8 - 0.1);
                    if (lat0 < 0) lat0 = 0;
                    seg0 = PlanetSegmentTable[(int)Math.Ceiling(Math.Abs(Math.Cos(lat0 * 1.8 * Math.PI / 180.0)) * 200.0)];
                    if (seg0 < 1) seg0 = 1;
                    baseCells = seg0 * 5.0;
                }

                List<string> diag = new List<string>();
                diag.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "机甲纬线{0} 站位纬{1:F2}° 偏移{2:F1} 锚{3} 总跨度{4:F1} 拖放宽{5}",
                    mechaRing, Math.Abs(mechaLat), calib, _autoAnchorRight ? "右" : "左", globalSpan, oldDragW));

                // 阶梯化：每 N 格高度为一个阶梯（N 可调，默认 5），阶梯内所有建筑共用同一目标宽（按阶梯起始纬度计算），
                // 避免大模型逐行计算时上下不对等。
                // 整行相同建筑情况下：熔炉X2≈5，制造台X2≈7，化工厂X2≈7，精炼厂X2≈12，对撞机X2≈17
                int stepRows;
                if (!NumericParse.TryParseInt(_autoStepText ?? "", out stepRows) || stepRows < 1)
                {
                    stepRows = (AutoStepRows != null && AutoStepRows.Value >= 1) ? AutoStepRows.Value : 5;
                }

                // 按 y 把建筑划入阶梯：阶梯序号 = (y − 蓝图最小y) / N，按“N 格高度”真实划分。
                // 逐建筑（而不是逐行）划分：跨行建筑（竖向 feeder、行间电力杆、分拣器）
                // 按自己 pos1 的 y 归阶梯，不会被拆散，也不会因“单列成行、跨度为 0”被跳过。
                List<int> stepBases = new List<int>();
                List<List<BlueprintBuilding>> stepMembers = new List<List<BlueprintBuilding>>();
                List<double> stepWests = new List<double>();
                List<double> stepEasts = new List<double>();
                Dictionary<int, int> stepIndexByBase = new Dictionary<int, int>();
                int curBase = int.MinValue;
                foreach (BlueprintBuilding b in all)
                {
                    int sb = (int)((b.localOffset_y - minY) / stepRows);
                    if (sb != curBase)
                    {
                        curBase = sb;
                        stepIndexByBase[sb] = stepMembers.Count;
                        stepBases.Add(sb);
                        stepMembers.Add(new List<BlueprintBuilding>());
                        stepWests.Add(double.MaxValue);
                        stepEasts.Add(double.MinValue);
                    }
                    int si = stepMembers.Count - 1;
                    stepMembers[si].Add(b);
                    double lo = b.localOffset_x;
                    double hi = b.localOffset_x;
                    if (b.localOffset_x2 != 0f || b.localOffset_y2 != 0f || b.localOffset_z2 != 0f)
                    {
                        lo = Math.Min(lo, b.localOffset_x2);
                        hi = Math.Max(hi, b.localOffset_x2);
                    }
                    if (lo < stepWests[si]) stepWests[si] = lo;
                    if (hi > stepEasts[si]) stepEasts[si] = hi;
                }

                // 逐阶梯刚体缩放：比例 = 阶梯目标跨度 / 阶梯实际跨度；
                // 锚点 = 全蓝图整体西（或东）边缘，所有阶梯共用同一锚点——
                // 阶梯衔接处不产生额外平移，上下相对位置只受“收窄”本身影响。
                double stepAnchor = _autoAnchorRight ? (double)maxX : (double)minX;
                int clampedSteps = 0;
                // 2.23.25：先逐阶梯求比例存入数组（默认 1 = 不缩放，如"竖线阶梯"），
                // 再统一按"每端点各自所属阶梯的比例"映射——跨阶梯建筑（竖向 feeder、
                // 行间电力杆、分拣器）的远端不再借用 pos1 阶梯的比例，与设计注释一致。
                double[] stepScales = new double[stepMembers.Count];
                for (int k = 0; k < stepScales.Length; k++) { stepScales[k] = 1.0; }
                for (int si = 0; si < stepMembers.Count; si++)
                {
                    double stepSpan = stepEasts[si] - stepWests[si];
                    if (stepSpan < 0.01) continue;   // 整个阶梯是一根竖线：x 方向没有可缩放的内容

                    int stepBase = stepBases[si];
                    // stepBase 是阶梯序号（每阶高 stepRows 行、每行 1 条纬线），
                    // 第 k 阶的基线纬线号 = mechaRing + k*stepRows —— 漏乘 stepRows 会把
                    // 高纬阶梯的纬度按近赤道计算，目标宽度收窄严重不足（阶梯超宽/搭接）。
                    int line = mechaRing + stepBase * stepRows;
                    double stepPhi = line * 0.36;
                    int latIdx = (int)Math.Floor(stepPhi / 1.8 - 0.1);
                    if (latIdx < 0) latIdx = 0;
                    int seg = PlanetSegmentTable[(int)Math.Ceiling(Math.Abs(Math.Cos(latIdx * 1.8 * Math.PI / 180.0)) * 200.0)];
                    double stepCells = seg * 5.0;
                    // 自动静调（实测口径）：0°→1.8、28.8°→1.7，带内线性、带外保持；
                    // 0.3 格余量由窗口【占地微调】默认值 -0.3 承担（加法口径：负 = 更小、正 = 更大）
                    double stepCalib = 1.8 - 0.1 * Math.Min(stepPhi / 28.8, 1.0);
                    // 等比纬线模式（6.5.0）：整图拖放宽按 seg 比例缩放（封顶一圈），再照档位口径减底座/微调；
                    // 档位模式：目标拖放宽 = 该纬线一圈格数 × 档位千分比 + 1。
                    double stepDrag = prop
                        ? Math.Min(oldDragW * (stepCells / baseCells), stepCells)
                        : stepCells * ((double)targetWidth - 1.0) / 1000.0 + 1.0;
                    if (stepDrag > maxStepDrag) maxStepDrag = (float)stepDrag;
                    double stepGoal = stepDrag - footprint - stepCalib + calib;

                    // 6.4.2：占地保底（两重封顶，绝不再“反向膨胀”）。
                    //   boxMinSpan = 阶梯内最密一行 Σ blueprintBoxSize.x（占地覆盖盒，可能偏大）；
                    //   minSpan = min(boxMinSpan, stepSpan) —— 覆盖盒偏大时以设计自身密度兜底。
                    // 目标宽低于 minSpan 时保持原样（scale=1）：可能到不了档位宽（换更高档位），
                    // 但绝不把建筑压重叠、也绝不反向膨胀把爪子拉断（6.4.1 实测反向膨胀 1.74 倍）。
                    double minSpan = 0;
                    {
                        Dictionary<int, double> perRow = new Dictionary<int, double>();
                        foreach (BlueprintBuilding b in stepMembers[si])
                        {
                            int it = b.itemId;
                            if (it > 2000 && it < 2020) continue;   // 传送带(2001~2009)/分拣器(2011~2019)可丢，不参与保底；真实建筑全部参与
                            if (!_footWidthCache.TryGetValue(b.modelIndex, out double fw0))
                            {
                                fw0 = 0;
                                try
                                {
                                    ModelProto mp = LDB.models.Select(b.modelIndex);
                                    if (mp != null && mp.prefabDesc != null)
                                        fw0 = (double)mp.prefabDesc.blueprintBoxSize.x;
                                }
                                catch { fw0 = 0; }
                                if (fw0 > 0)
                                {
                                    _footWidthCache[b.modelIndex] = fw0; // 只缓存成功值：查询失败下次重查（LDB 可能尚未就绪）
                                }
                            }
                            if (fw0 <= 0) continue;
                            int ry = SnapI(b.localOffset_y);
                            perRow.TryGetValue(ry, out double acc);
                            perRow[ry] = acc + fw0;
                        }
                        foreach (KeyValuePair<int, double> kv in perRow)
                        {
                            if (kv.Value > minSpan) minSpan = kv.Value;
                        }
                    }
                    if (minSpan > stepSpan || minSpan <= 0) minSpan = stepSpan;   // 覆盖盒偏大/不可用时以当前跨度兜底
                    if (stepGoal < minSpan)
                    {
                        stepGoal = minSpan;
                        clampedSteps++;
                    }

                    double stepScale = stepGoal / stepSpan;
                    stepScales[si] = stepScale;
                    if (diag.Count < 16)
                    {
                        diag.Add(string.Format(
                            CultureInfo.InvariantCulture,
                            "阶{0}(高{1}-{2}格) 纬线{3} 纬{4:F2}° 段{5} 一圈{6:0}格 自调{7:F2} {8}跨度{9:F2} 比例{10:F4}",
                            stepBase + 1, stepBase * stepRows, (stepBase + 1) * stepRows, line, stepPhi, seg, stepCells, stepCalib,
                            prop
                                ? string.Format(CultureInfo.InvariantCulture, "等比宽{0:F1} ", stepDrag)
                                : string.Format(CultureInfo.InvariantCulture, "档宽{0:F2} ", stepCells * ((double)targetWidth - 1.0) / 1000.0 + 1.0),
                            stepSpan, stepScale));
                    }
                }

                // 统一映射：pos1 按 pos1 的 y 所在阶梯比例，pos2（真实两点建筑）按
                // pos2 的 y 所在阶梯比例。单体建筑（x2/y2/z2 全 0）不动 x2，保持
                // "0 = 无第二点"的蓝图口径（否则会被写进一个非 0 的脏第二点）。
                foreach (BlueprintBuilding b in all)
                {
                    int sb1 = (int)((b.localOffset_y - minY) / stepRows);
                    int i1;
                    double s1 = stepIndexByBase.TryGetValue(sb1, out i1) ? stepScales[i1] : 1.0;
                    b.localOffset_x = (float)Math.Round(stepAnchor + ((double)b.localOffset_x - stepAnchor) * s1, 4, MidpointRounding.AwayFromZero);

                    if (b.localOffset_x2 != 0f || b.localOffset_y2 != 0f || b.localOffset_z2 != 0f)
                    {
                        int sb2 = (int)((b.localOffset_y2 - minY) / stepRows);
                        int i2;
                        double s2 = stepIndexByBase.TryGetValue(sb2, out i2) ? stepScales[i2] : 1.0;
                        b.localOffset_x2 = (float)Math.Round(stepAnchor + ((double)b.localOffset_x2 - stepAnchor) * s2, 4, MidpointRounding.AwayFromZero);
                    }
                }

                if (clampedSteps > 0)
                {
                    diag.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "档位过窄保底：{0} 个阶梯的目标宽低于当前实际跨度（建筑占地限制），已保持原样不压缩——如需更窄请换更大间距的原蓝图或更高档位。",
                        clampedSteps));
                }

                // 6.2.0：连接件拓扑修复（传送带去重/补节、分拣器跨距校验）。
                // 刚体缩放只保证“坐标”一致，而游戏对连接件有硬性拓扑约束：
                // 传送带每节占一个整数节点（同节点不能有两节）、分拣器跨距必须是 1~3 格直线。
                // 任意比例缩放必然产生：压缩（比例<1）→ 相邻节塌缩重叠（“与其他物体碰撞”）；
                // 拉伸（比例>1）→ 链条拉开断流；分拣器跨距变 0 或 >3（“连接目标无法铺设”）。
                // 修复细节见 RepairConnectors；诊断并入结果文本。
                string repairInfo = RepairConnectors(clone);
                if (repairInfo != null) diag.Add(repairInfo);

                float oldWidth = clone.dragBoxSize_x;
                // 等比模式（6.5.0）：拖放宽取各阶目标拖放宽的最大值（已被一圈封顶）；档位模式：即所选档宽。
                float newDragW = prop ? maxStepDrag : targetWidth;
                if (newDragW < 1f) newDragW = 1f;
                double areaScale = oldWidth > 0f ? (double)newDragW / (double)oldWidth : 1.0;
                if (clone.areas != null)
                {
                    foreach (BlueprintArea area in clone.areas)
                    {
                        if (area == null) continue;
                        area.width = (int)Math.Round((double)area.width * areaScale);
                    }
                }
                clone.dragBoxSize_x = (int)Math.Round(newDragW);
                clone.CheckBuildingData();
                _bp = clone;

                if (AutoAnchorRight != null && AutoAnchorRight.Value != _autoAnchorRight)
                {
                    AutoAnchorRight.Value = _autoAnchorRight;
                    SaveQuiet();
                }

                if (AutoStepRows != null && AutoStepRows.Value != stepRows)
                {
                    AutoStepRows.Value = stepRows;
                    SaveQuiet();
                }

                _status = prop
                    ? string.Format(
                        CultureInfo.InvariantCulture,
                        DSPBlueprintOffset.L10n.T("等比宽度阶梯完成（机甲行环 {0}，基准一圈 {1:0} 格）\n{2}", "Proportional-width ladder done (mecha ring {0}, base ring {1:0} cells)\n{2}"),
                        mechaRing, baseCells, string.Join("\n", diag))
                    : string.Format(
                        CultureInfo.InvariantCulture,
                        DSPBlueprintOffset.L10n.T("整行线性变换完成（机甲行环 {0}，1/{1} 球）\n{2}", "Row transform done (mecha ring {0}, 1/{1} sphere)\n{2}"),
                        mechaRing, denom, string.Join("\n", diag));
            }
            catch (Exception ex)
            {
                _status = DSPBlueprintOffset.L10n.T("自动变换异常：", "Auto transform error: ") + ex.Message;
            }
        }

        /// <summary>
        /// 6.2.1：传送带 / 分拣器拓扑修复（整行自动变换与线性变换共用）。
        ///
        /// 游戏侧硬约束（逆向 Assembly-CSharp 的 BlueprintBuilding.Export / CheckBuildingData 确认）：
        ///   · itemId 2001~2009 = 传送带，只序列化“节点 pos1 + yaw”，不序列化 pos2；
        ///     同一整数节点不能有两节——缩放比例 &lt;1 时相邻节会塌缩到同一节点，
        ///     贴出即“与其他物体碰撞”；比例 &gt;1 时相邻节被拉开，链条断流。
        ///   · itemId 2011~2019 = 分拣器，序列化 pos1/pos2，跨距必须是 1~3 格直线；
        ///     缩放后跨距取整为 0 或 &gt;3 时报“连接目标无法铺设”。
        ///
        /// 修复策略（利用蓝图自带的 inputObj/outputObj 连接链；粘贴接线与
        /// InitBuildPreviewByBPData 的 BuildPreview.input/output 完全一致）：
        ///   ① 与“最近存活上游传送带”落到同一整数节点的重叠节 → 丢弃
        ///      （不动点迭代：6.2.0 会漏删塌缩长龙里的隔节，重压缩时整条红）；
        ///   ② 跨链同节点兜底去重（分流器/汇流点两侧的独立链）；
        ///   ③ 跨距缩放后不再是 1~3 格直线的分拣器 → 修正端点（8 向量化 + 跨距夹 1~3）；
        ///      完全塌缩（方向不可辨）才移除；
        ///   ④ 建筑占地碰撞扫描（LDB blueprintBoxSize）：压进占地的连接件 → 移除；
        ///   ⑤ 被拉开的直线链（自身 yaw 朝向缺口）→ 按缺节数补插同朝向新节
        ///      （拐角、跨层、缺口进占地不补——宁可断流也不贴错）。
        /// 2.22.6 修复：节点键的 z 分量改用厘米精度（×100 取整）。原先 z 按整层取整，
        ///      0 层带（z=0）与 0.37 层带（z=0.49→0）同 (x,y) 时节点键相同，被“同节点
        ///      去重”误删——实测整图线性变换后 0 层带整批丢失（210→150）。堆叠带子
        ///      合法，只有真同节点同高度才去重；补节的跨层判断同步改厘米精度。
        /// 被丢弃者置 index=-1，由随后的 CheckBuildingData() 统一移除；
        /// 补插节追加到数组尾且 index=追加位置，同样由 CheckBuildingData() 认可。
        /// 返回诊断文本；蓝图里没有传送带/分拣器时返回 null（原样返回）。
        /// </summary>
        private static string RepairConnectors(BlueprintData clone)
        {
            BlueprintBuilding[] bs = clone.buildings;
            if (bs == null || bs.Length == 0) return null;

            int n = bs.Length;
            bool[] isBelt = new bool[n];
            bool[] isSorter = new bool[n];
            bool[] drop = new bool[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                BlueprintBuilding b = bs[i];
                if (b == null) continue;
                int it = b.itemId;
                isBelt[i] = it > 2000 && it < 2010;
                isSorter[i] = it > 2010 && it < 2020;
                if (isBelt[i] || isSorter[i]) any = true;
            }
            if (!any) return null;

            Dictionary<BlueprintBuilding, int> idxOf = new Dictionary<BlueprintBuilding, int>(n);
            for (int i = 0; i < n; i++) if (bs[i] != null) idxOf[bs[i]] = i;

            // 沿链找第一个未被丢弃者（跨过连续丢弃段）。
            // 2.23.25 修复：蓝图里传送带闭环（环形流水线 A→B→C→A）合法且常见；强压缩后
            // 整环被 ① 去重全部 drop 时，任何存活建筑引用进该闭环，下面的 while 会沿
            // outputObj/inputObj 环走永不停止（OnGUI 冻结）。链条长度不可能超过节点数 n，
            // 走超过 n 步必是闭环 → 返回 null（= 视作无存活上游/下游，链条安全断开）。
            // ReSharper disable InconsistentNaming
            Func<BlueprintBuilding, BlueprintBuilding> resolveOut = delegate (BlueprintBuilding s0)
            {
                BlueprintBuilding s = s0;
                int guard = n + 1;
                while (s != null && guard-- > 0)
                {
                    int j;
                    if (!idxOf.TryGetValue(s, out j) || !drop[j]) return s;
                    s = s.outputObj;
                }
                return null;
            };
            Func<BlueprintBuilding, BlueprintBuilding> resolveIn = delegate (BlueprintBuilding s0)
            {
                BlueprintBuilding s = s0;
                int guard = n + 1;
                while (s != null && guard-- > 0)
                {
                    int j;
                    if (!idxOf.TryGetValue(s, out j) || !drop[j]) return s;
                    s = s.inputObj;
                }
                return null;
            };
            // ReSharper restore InconsistentNaming

            // ① 传送带去重（重压缩时可能 3 节以上塌缩到同一节点）：
            //    与“最近的存活上游传送带”同节点 → 丢弃。
            //    6.2.0 的写法遇到“上游恰好也被丢弃”就整节跳过，塌缩长龙里
            //    隔一节漏一节 → 幸存节仍互相重叠（整条红）。改为不动点迭代：
            //    每轮都与“穿过已丢弃段解析出的最近存活上游”比较，直到不再变化。
            int droppedBelts = 0;
            bool changed = true;
            int passGuard = 0;
            while (changed && passGuard++ <= n + 2)
            {
                changed = false;
                for (int i = 0; i < n; i++)
                {
                    if (!isBelt[i] || drop[i]) continue;
                    BlueprintBuilding prev = resolveIn(bs[i].inputObj);
                    if (prev == null) continue;
                    int j;
                    if (!idxOf.TryGetValue(prev, out j) || !isBelt[j]) continue;
                    if (SnapI(bs[i].localOffset_x) == SnapI(prev.localOffset_x)
                        && SnapI(bs[i].localOffset_y) == SnapI(prev.localOffset_y)
                        && SnapI(bs[i].localOffset_z * 100f) == SnapI(prev.localOffset_z * 100f))
                    {
                        drop[i] = true;
                        droppedBelts++;
                        changed = true;
                    }
                }
            }

            // ② 跨链同节点：两条不同链被压到同一节点同样非法 → 保留数组序靠前者。
            //    （同链塌缩已在 ① 处理，这里兜底分流器/汇流点两侧的独立链。）
            {
                Dictionary<long, int> nodeOwner = new Dictionary<long, int>();
                for (int i = 0; i < n; i++)
                {
                    if (!isBelt[i] || drop[i]) continue;
                    BlueprintBuilding b = bs[i];
                    // 节点键：x/y 按整数格，z 按厘米精度（×100）——0 层带与 0.37 层带同 (x,y)
                    // 但高度不同，是合法堆叠；若 z 也按整层取整（0.49→0）会把上下两层
                    // 误判为同节点，整批 0 层带被当成重复删掉（实测 210→150 丢带的根源）。
                    long key = NodeKeyOf(b.areaIndex, SnapI(b.localOffset_x), SnapI(b.localOffset_y), SnapI(b.localOffset_z * 100f));
                    int owner;
                    if (nodeOwner.TryGetValue(key, out owner)) { drop[i] = true; droppedBelts++; }
                    else nodeOwner[key] = i;
                }
            }

            // ③ 分拣器跨距修复：必须是 1~3 格直线（轴向或 45° 对角都算直线，
            //    L 形位移如 (2,1) 不是直线）。缩放/旋转后跨距非法的爪子
            //    2.24.x 起不再直接移除（实测整图线性变换后爪子整批丢失），
            //    而是：按原 pos1→pos2 浮点方向量化到 8 向、跨距取整夹到 1~3，
            //    修正 pos2 端点；只有完全塌缩（长度 < 0.25 格、方向不可辨）才移除。
            //    修正后端点若没对准目标，游戏只在贴出时把该爪标红，不影响其余建筑。
            int droppedSorters = 0;
            int repairedSorters = 0;
            for (int i = 0; i < n; i++)
            {
                if (!isSorter[i]) continue;
                BlueprintBuilding b = bs[i];
                int dx = SnapI(b.localOffset_x2) - SnapI(b.localOffset_x);
                int dy = SnapI(b.localOffset_y2) - SnapI(b.localOffset_y);
                int dist = Math.Abs(dx) + Math.Abs(dy);
                bool straight = dx == 0 || dy == 0 || Math.Abs(dx) == Math.Abs(dy);
                if (dist >= 1 && dist <= 3 && straight) continue;

                float fx = b.localOffset_x2 - b.localOffset_x;
                float fy = b.localOffset_y2 - b.localOffset_y;
                float mag = (float)Math.Sqrt((double)fx * fx + (double)fy * fy);
                if (mag < 0.25f)
                {
                    drop[i] = true;
                    droppedSorters++;
                    continue;
                }

                int nd = (int)Math.Round(mag);
                if (nd < 1) nd = 1; else if (nd > 3) nd = 3;
                double ang = Math.Atan2(fy, fx);
                int k = (int)Math.Round(ang / (Math.PI / 4.0));
                int ux = (int)Math.Round(Math.Cos(k * Math.PI / 4.0));
                int uy = (int)Math.Round(Math.Sin(k * Math.PI / 4.0));
                // 相对 pos1 原坐标（含小数）平移，保持与 pos1 的几何一致性
                b.localOffset_x2 = Round4(b.localOffset_x + ux * nd);
                b.localOffset_y2 = Round4(b.localOffset_y + uy * nd);
                repairedSorters++;
            }

            // ④ 占地碰撞扫描已移除（6.4.3）：
            //    占地保底已封顶为当前跨度（变换不会把连接件压得比原设计更密），
            //    原设计合法 → 变换后仍合法，扫描只剩误删副作用——
            //    blueprintBoxSize 是覆盖盒（对撞机 x=5.9，实际摆放间距 3.58；y=3.4），
            //    高纬度分数坐标下贴边 0.01 格的带道也会被吞掉（实测 002 的 44 条
            //    传送带只剩 22 条、44 个爪子全丢）。故彻底移除，连接件只按
            //    “同节点去重 + 分拣器跨距”两个硬拓扑规则修剪。

            // ⑤ 绕过被丢弃者重新接驳（必须先于 CheckBuildingData 的自动置空，链条才不断）
            for (int i = 0; i < n; i++)
            {
                BlueprintBuilding b = bs[i];
                if (b == null || drop[i]) continue;
                b.outputObj = resolveOut(b.outputObj);
                b.inputObj = resolveIn(b.inputObj);
            }

            // ⑥ 直线链空档补节（比例 >1 时相邻节被拉开 ≥2 格）
            //    注意：先判断 15000 建筑上限再补节/重接——否则超限时补节对象没进数组，
            //    但重接已经发生，存活传送带会引用数组外的对象（悬空引用）。
            int survivors = n - (droppedBelts + droppedSorters);
            List<BlueprintBuilding> fillers = new List<BlueprintBuilding>();
            for (int i = 0; i < n; i++)
            {
                if (!isBelt[i] || drop[i]) continue;
                BlueprintBuilding b = bs[i];
                BlueprintBuilding nxt = b.outputObj;   // 上一步已解析：非空即为存活者
                if (nxt == null) continue;
                int j;
                if (!idxOf.TryGetValue(nxt, out j) || !isBelt[j] || drop[j]) continue;

                int ax = SnapI(b.localOffset_x), ay = SnapI(b.localOffset_y), az = SnapI(b.localOffset_z * 100f);
                int bx = SnapI(nxt.localOffset_x), by = SnapI(nxt.localOffset_y);
                int dx = bx - ax, dy = by - ay;
                if (az != SnapI(nxt.localOffset_z * 100f)) continue;   // 跨层（垂直叠加）不补；z 用厘米精度比较
                if (dx != 0 && dy != 0) continue;               // 只补直线
                int dist = Math.Abs(dx) + Math.Abs(dy);
                if (dist < 2 || dist > 4) continue;             // 只补 2~4 格空档
                if (survivors + fillers.Count + (dist - 1) > MaxBlueprintBuildings)
                {
                    continue;                                   // 超上限：该空档不补节、也不重接
                }

                // 传送带自身必须朝向缺口方向（每节覆盖 [节点, 节点+朝向] 这条边）。
                // yaw 为 (x,y) 平面内自 +x 逆时针的角度（与线性变换的旋转公式一致）。
                double rad = (double)b.yaw * Math.PI / 180.0;
                int udx = (int)Math.Round(Math.Cos(rad));
                int udy = (int)Math.Round(Math.Sin(rad));
                int sdx = dx == 0 ? 0 : (dx > 0 ? 1 : -1);
                int sdy = dy == 0 ? 0 : (dy > 0 ? 1 : -1);
                if (udx != sdx || udy != sdy) continue;         // 拐角/朝向不一致：宁可断流也不贴错

                BlueprintBuilding prevPiece = b;
                for (int s2 = 1; s2 < dist; s2++)
                {
                    double t2 = (double)s2 / dist;
                    BlueprintBuilding f = NewPieceLike(b);
                    f.localOffset_x = (float)((double)b.localOffset_x + (nxt.localOffset_x - b.localOffset_x) * t2);
                    f.localOffset_y = (float)((double)b.localOffset_y + (nxt.localOffset_y - b.localOffset_y) * t2);
                    f.inputObj = prevPiece;
                    f.outputObj = null;
                    prevPiece.outputObj = f;
                    prevPiece = f;
                    fillers.Add(f);
                }
                prevPiece.outputObj = nxt;                      // 末节接回下游
                nxt.inputObj = prevPiece;
            }

            // ⑦ 应用删除标记 + 追加补节（CheckBuildingData 会移除 index=-1 并统一重排 index）
            if (droppedBelts + droppedSorters > 0)
            {
                for (int i = 0; i < n; i++) if (drop[i] && bs[i] != null) bs[i].index = -1;
            }
            int inserted = 0;
            if (fillers.Count > 0 && survivors + fillers.Count <= MaxBlueprintBuildings)
            {
                BlueprintBuilding[] arr = new BlueprintBuilding[n + fillers.Count];
                Array.Copy(bs, arr, n);
                for (int i = 0; i < fillers.Count; i++)
                {
                    BlueprintBuilding f = fillers[i];
                    f.index = n + i;
                    arr[n + i] = f;
                }
                clone.buildings = arr;
                inserted = fillers.Count;
            }

            if (droppedBelts == 0 && droppedSorters == 0 && repairedSorters == 0 && inserted == 0) return null;
            return string.Format(
                CultureInfo.InvariantCulture,
                "连接件修复：传送带去重 {0} 节、按缺口补插 {1} 节；分拣器修正跨距 {2} 个、移除 {3} 个（塌缩到同一点，方向不可辨）。",
                droppedBelts, inserted, repairedSorters, droppedSorters);
        }

        /// <summary>坐标取整节点（远离零取整），供连接件拓扑判定使用。</summary>
        private static int SnapI(double v)
        {
            return (int)Math.Round(v, 0, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// 把 (区域, 整数节点 x,y,z) 打包成 64 位键。
        /// 位分配：area 8 位(56..63)、x 20 位(36..55)、y 20 位(16..35)、z 16 位(0..15)。
        /// 2.23.25 加入 areaIndex：多区域蓝图里两个区域各自的传送带本地坐标可能相同，
        /// 是合法共存——键里没有区域会被 ②"跨链同节点去重"误删后到者。
        /// 坐标越界时收敛到边界（x/y 限 ±524287，z*100 厘米限 ±32767，都远超真实范围）。
        /// </summary>
        private static long NodeKeyOf(int a, int x, int y, int z)
        {
            a &= 0xFF;
            x = Math.Max(-524288, Math.Min(524287, x));
            y = Math.Max(-524288, Math.Min(524287, y));
            z = Math.Max(-32768, Math.Min(32767, z));
            return ((long)a << 56) | ((long)(x + 524288) << 36) | ((long)(y + 524288) << 16) | (long)(z + 32768);
        }

        /// <summary>按字段浅拷贝一个连接件（用于补插传送带节；连接引用由调用方负责接驳）。</summary>
        private static BlueprintBuilding NewPieceLike(BlueprintBuilding src)
        {
            BlueprintBuilding f = new BlueprintBuilding();
            f.areaIndex = src.areaIndex;
            f.localOffset_x = src.localOffset_x;
            f.localOffset_y = src.localOffset_y;
            f.localOffset_z = src.localOffset_z;
            f.localOffset_x2 = src.localOffset_x2;
            f.localOffset_y2 = src.localOffset_y2;
            f.localOffset_z2 = src.localOffset_z2;
            f.pitch = src.pitch;
            f.pitch2 = src.pitch2;
            f.yaw = src.yaw;
            f.yaw2 = src.yaw2;
            f.tilt = src.tilt;
            f.tilt2 = src.tilt2;
            f.itemId = src.itemId;
            f.modelIndex = src.modelIndex;
            f.outputToSlot = src.outputToSlot;
            f.inputFromSlot = src.inputFromSlot;
            f.outputFromSlot = src.outputFromSlot;
            f.inputToSlot = src.inputToSlot;
            f.outputOffset = src.outputOffset;
            f.inputOffset = src.inputOffset;
            f.recipeId = src.recipeId;
            f.filterId = src.filterId;
            if (src.parameters != null) f.parameters = (int[])src.parameters.Clone();
            f.content = src.content;
            return f;
        }

        /// <summary>
        /// 线性变换：三轴缩放 + 绕竖直轴旋转。X 以 PickXAnchor 选定基准，Y/旋转以 PickAnchor 选定基准；
        /// 旋转同步 pitch/yaw/tilt（及 2 号端点），角度归一到 [0,360)。
        /// </summary>
        private void ApplyLinearTransform()
        {
            if (!RequireBlueprint()) return;

            float sx, sy, sz, rotDeg;
            if (!TryParse4(_sx, out sx)) { _status = LinearBadNumStatus("X 缩放", _sx); return; }
            if (!TryParse4(_sy, out sy)) { _status = LinearBadNumStatus("Y 缩放", _sy); return; }
            if (!TryParse4(_sz, out sz)) { _status = LinearBadNumStatus("Z 缩放", _sz); return; }
            if (!TryParse4(_rotDeg, out rotDeg)) { _status = LinearBadNumStatus("旋转角度", _rotDeg); return; }

            if (sx <= 0f || sy <= 0f || sz <= 0f)
            {
                _status = DSPBlueprintOffset.L10n.T("缩放比例必须大于 0（暂不支持负数镜像：镜像会翻转建筑朝向，产生方向全错的蓝图）", "Scale must be > 0 (negative mirroring is not supported: it would flip building facings and produce a broken blueprint)");
                return;
            }

            if (sx == 1f && sy == 1f && sz == 1f && rotDeg == 0f)
            {
                _status = DSPBlueprintOffset.L10n.T("缩放为 1 且旋转为 0，未做修改", "Scale 1 and rotation 0 — nothing to do");
                return;
            }

            try
            {
                BlueprintData clone = _bp.Clone();
                if (clone == null || clone.buildings == null)
                {
                    _status = DSPBlueprintOffset.L10n.T("变换失败：蓝图克隆失败", "Transform failed: could not clone blueprint");
                    return;
                }

                // 6.4.1：环形坐标解卷绕（同 ApplyAutoScale；否则旋转/缩放的包围盒会被虚胖 20 倍）
                UnwrapRingX(clone);

                BlueprintBuilding[] buildings = clone.buildings;
                float xMin, xMax, yMin, yMax;
                ComputeBounds(buildings, out xMin, out xMax, out yMin, out yMax);
                float xAnchor = PickXAnchor(xMin, xMax, _xAnchorMode);
                PickAnchor(xMin, xMax, yMin, yMax, _anchorMode, out float anchorX, out float anchorY);
                float anchorYScale = anchorY;

                float rotSign = _rotateSense == 0 ? 1f : -1f;
                float yawSign = _yawFollow == 0 ? 1f : -1f;
                double rad = rotDeg * rotSign * Math.PI / 180;
                double cos = Math.Cos(rad);
                double sin = Math.Sin(rad);
                bool hasRot = Math.Abs(rotDeg) > 0.0001f;

                for (int i = 0; i < buildings.Length; i++)
                {
                    BlueprintBuilding b = buildings[i];

                    float nx = xAnchor + (b.localOffset_x - xAnchor) * sx;
                    float ny = anchorYScale + (b.localOffset_y - anchorYScale) * sy;
                    float nz = b.localOffset_z * sz;
                    float nx2 = xAnchor + (b.localOffset_x2 - xAnchor) * sx;
                    float ny2 = anchorYScale + (b.localOffset_y2 - anchorYScale) * sy;
                    float nz2 = b.localOffset_z2 * sz;

                    if (hasRot)
                    {
                        float dx = nx - anchorX;
                        float dy = ny - anchorY;
                        float dx2 = nx2 - anchorX;
                        float dy2 = ny2 - anchorY;

                        nx = anchorX + (float)((double)dx * cos - (double)dy * sin);
                        ny = anchorY + (float)((double)dx * sin + (double)dy * cos);
                        nx2 = anchorX + (float)((double)dx2 * cos - (double)dy2 * sin);
                        ny2 = anchorY + (float)((double)dx2 * sin + (double)dy2 * cos);

                        Quaternion q = Quaternion.Euler(0f, rotDeg * yawSign, 0f) * Quaternion.Euler(b.pitch, b.yaw, b.tilt);
                        Vector3 e = q.eulerAngles;
                        b.pitch = NormalizeAngle(e.x);
                        b.yaw = NormalizeAngle(e.y);
                        b.tilt = NormalizeAngle(e.z);

                        Quaternion q2 = Quaternion.Euler(0f, rotDeg * yawSign, 0f) * Quaternion.Euler(b.pitch2, b.yaw2, b.tilt2);
                        Vector3 e2 = q2.eulerAngles;
                        b.pitch2 = NormalizeAngle(e2.x);
                        b.yaw2 = NormalizeAngle(e2.y);
                        b.tilt2 = NormalizeAngle(e2.z);
                    }

                    b.localOffset_x = Round4(nx);
                    b.localOffset_y = Round4(ny);
                    b.localOffset_z = Round4(nz);
                    b.localOffset_x2 = Round4(nx2);
                    b.localOffset_y2 = Round4(ny2);
                    b.localOffset_z2 = Round4(nz2);
                }

                // 6.2.0：连接件拓扑修复（传送带去重/补节、分拣器跨距校验）
                string repairInfo = RepairConnectors(clone);
                clone.CheckBuildingData();
                string badZ;
                if (!AllZInRange(clone.buildings, out badZ)) { _status = badZ; return; }
                _bp = clone;

                // Z 校验通过、变换确认生效后才更新包围盒提示（避免显示未生效克隆的数据）
                _lastBoundsText = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("包围盒 X[{0:F4}, {1:F4}] Y[{2:F4}, {3:F4}]  →  X 基准 {4:F4}（{5}），Y/旋转基准 ({6:F4}, {7:F4})", "Bounds X[{0:F4}, {1:F4}] Y[{2:F4}, {3:F4}]  →  X anchor {4:F4} ({5}), Y/rotation anchor ({6:F4}, {7:F4})"),
                    xMin, xMax, yMin, yMax, xAnchor,
                    XAnchorNames[Mathf.Clamp(_xAnchorMode, 0, XAnchorNames.Length - 1)],
                    anchorX, anchorY);

                _status = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("线性变换完成：缩放 ({0:F4}, {1:F4}, {2:F4})，旋转 {3:F4}°（X 基准：{4}；Y/旋转基准：{5}）。结果仅在内存中。{6}", "Transform done: scale ({0:F4}, {1:F4}, {2:F4}), rotation {3:F4}° (X anchor: {4}; Y/rotation anchor: {5}). In memory only. {6}"),
                    sx, sy, sz, rotDeg,
                    XAnchorNames[Mathf.Clamp(_xAnchorMode, 0, XAnchorNames.Length - 1)],
                    AnchorNames[Mathf.Clamp(_anchorMode, 0, AnchorNames.Length - 1)],
                    repairInfo == null ? "" : "\n" + repairInfo);
            }
            catch (Exception ex)
            {
                _status = DSPBlueprintOffset.L10n.T("变换异常：", "Transform error: ") + ex.Message;
            }
        }

        /// <summary>
        /// 线性变换核心（静态可复用，2.23.19）：对传入蓝图做「三轴缩放 + 绕竖直轴旋转」，
        /// 返回变换后的克隆副本。供 Alt+5 工具箱与蓝图快速偏移输出对话框（Alt+V 线性变换页）共用。
        /// 返回 null = 成功（result 为变换后的副本）；否则为错误文本（result = null）。
        /// </summary>
        internal static string LinearTransformBlueprint(
            BlueprintData source,
            float sx, float sy, float sz, float rotDeg,
            int xAnchorMode, int anchorMode, int rotateSense, int yawFollow,
            out BlueprintData result)
        {
            result = null;
            if (source == null || source.buildings == null || source.buildings.Length == 0)
            {
                return DSPBlueprintOffset.L10n.T("蓝图建筑列表为空", "Blueprint building list is empty");
            }
            if (sx <= 0f || sy <= 0f || sz <= 0f)
            {
                return DSPBlueprintOffset.L10n.T("缩放比例必须大于 0（暂不支持负数镜像：镜像会翻转建筑朝向，产生方向全错的蓝图）", "Scale must be > 0 (negative mirroring is not supported: it would flip building facings and produce a broken blueprint)");
            }
            if (sx == 1f && sy == 1f && sz == 1f && Math.Abs(rotDeg) < 0.0001f)
            {
                return DSPBlueprintOffset.L10n.T("缩放为 1 且旋转为 0，未做修改", "Scale 1 and rotation 0 — nothing to do");
            }

            try
            {
                BlueprintData clone = source.Clone();
                if (clone == null || clone.buildings == null)
                {
                    return DSPBlueprintOffset.L10n.T("变换失败：蓝图克隆失败", "Transform failed: could not clone blueprint");
                }

                // 环形坐标解卷绕（否则旋转/缩放的包围盒会被虚胖 20 倍）
                UnwrapRingX(clone);

                BlueprintBuilding[] buildings = clone.buildings;
                float xMin, xMax, yMin, yMax;
                ComputeBounds(buildings, out xMin, out xMax, out yMin, out yMax);
                float xAnchor = PickXAnchor(xMin, xMax, xAnchorMode);
                PickAnchor(xMin, xMax, yMin, yMax, anchorMode, out float anchorX, out float anchorY);
                float anchorYScale = anchorY;

                float rotSign = rotateSense == 0 ? 1f : -1f;
                float yawSign = yawFollow == 0 ? 1f : -1f;
                double rad = rotDeg * rotSign * Math.PI / 180;
                double cos = Math.Cos(rad);
                double sin = Math.Sin(rad);
                bool hasRot = Math.Abs(rotDeg) > 0.0001f;

                for (int i = 0; i < buildings.Length; i++)
                {
                    BlueprintBuilding b = buildings[i];

                    float nx = xAnchor + (b.localOffset_x - xAnchor) * sx;
                    float ny = anchorYScale + (b.localOffset_y - anchorYScale) * sy;
                    float nz = b.localOffset_z * sz;
                    float nx2 = xAnchor + (b.localOffset_x2 - xAnchor) * sx;
                    float ny2 = anchorYScale + (b.localOffset_y2 - anchorYScale) * sy;
                    float nz2 = b.localOffset_z2 * sz;

                    if (hasRot)
                    {
                        float dx = nx - anchorX;
                        float dy = ny - anchorY;
                        float dx2 = nx2 - anchorX;
                        float dy2 = ny2 - anchorY;

                        nx = anchorX + (float)((double)dx * cos - (double)dy * sin);
                        ny = anchorY + (float)((double)dx * sin + (double)dy * cos);
                        nx2 = anchorX + (float)((double)dx2 * cos - (double)dy2 * sin);
                        ny2 = anchorY + (float)((double)dx2 * sin + (double)dy2 * cos);

                        Quaternion q = Quaternion.Euler(0f, rotDeg * yawSign, 0f) * Quaternion.Euler(b.pitch, b.yaw, b.tilt);
                        Vector3 e = q.eulerAngles;
                        b.pitch = NormalizeAngle(e.x);
                        b.yaw = NormalizeAngle(e.y);
                        b.tilt = NormalizeAngle(e.z);

                        Quaternion q2 = Quaternion.Euler(0f, rotDeg * yawSign, 0f) * Quaternion.Euler(b.pitch2, b.yaw2, b.tilt2);
                        Vector3 e2 = q2.eulerAngles;
                        b.pitch2 = NormalizeAngle(e2.x);
                        b.yaw2 = NormalizeAngle(e2.y);
                        b.tilt2 = NormalizeAngle(e2.z);
                    }

                    b.localOffset_x = Round4(nx);
                    b.localOffset_y = Round4(ny);
                    b.localOffset_z = Round4(nz);
                    b.localOffset_x2 = Round4(nx2);
                    b.localOffset_y2 = Round4(ny2);
                    b.localOffset_z2 = Round4(nz2);
                }

                // 连接件拓扑修复（传送带去重/补节、分拣器跨距校验）；repairInfo 为提示信息，不阻断
                RepairConnectors(clone);
                clone.CheckBuildingData();
                string badZ;
                if (!AllZInRange(clone.buildings, out badZ)) { return badZ; }

                result = clone;
                return null;
            }
            catch (Exception ex)
            {
                return DSPBlueprintOffset.L10n.T("变换异常：", "Transform error: ") + ex.Message;
            }
        }

        /// <summary>
        /// 6·去掉物流塔材料锁定：遍历蓝图内全部建筑，对所有物流塔（prefabDesc.isStation：
        /// 星际/行星物流站等）把 parameters 里每个存储槽的 keepMode（槽内偏移 +4）与
        /// keepIncRatio（+5）清零。
        ///
        /// 背景：沙盒模式开启「材料锁定」（库存保持）的物流塔，复制进蓝图时会把
        /// StationStore.keepMode / keepIncRatio 写进存储槽参数。原版粘贴时
        /// ApplyPrebuildParametersToEntity 会把 keepMode 应用回建成的物流塔 ——
        /// 沙盒锁定的塔贴到普通存档会保持「材料锁定」。清零后贴出的物流塔恢复普通库存模式。
        ///
        /// ⚠ 2048 参数表布局（由原版 ApplyPrebuildParametersToEntity 读取端 IL 确认，
        ///    与 CopyFromFactoryObject 写入端一致）：
        ///    [0..191)   存储槽区：步长 6 = [itemId, localLogic, remoteLogic, itemCountMax,
        ///               keepMode, keepIncRatio]，实际 5 槽（0..29），上限按 32 槽保护；
        ///    [192..319) 进出口 IO 槽区：步长 4 = [dir(IODir), storageIdx, ...] ——
        ///               传送带输出/输入端口配置，清掉会导致贴出的塔丢失输出管线；
        ///    [320..]    功耗/配送范围等标量配置（如 tripRange*1e8）。
        ///    因此只允许清理 [0..192) 区域，绝不能越过 192。
        /// </summary>
        private void ApplyRemoveStationLock()
        {
            if (!RequireBlueprint()) return;

            try
            {
                BlueprintBuilding[] buildings = _bp != null && _bp.buildings != null ? _bp.buildings : null;
                if (buildings == null || buildings.Length == 0)
                {
                    _status = DSPBlueprintOffset.L10n.T("未载入蓝图，无法去锁", "No blueprint loaded — nothing to unlock");
                    return;
                }

                const int StationStorageRegionEnd = 192;   // 192 起是 IO 槽区（步长4）与配置区（320+），不可触碰
                int stations = 0;
                int slots = 0;
                for (int i = 0; i < buildings.Length; i++)
                {
                    BlueprintBuilding b = buildings[i];
                    if (b == null) continue;
                    ItemProto ip = LDB.items.Select((int)b.itemId);
                    if (ip == null || ip.prefabDesc == null || !ip.prefabDesc.isStation) continue;
                    if (b.parameters == null || b.parameters.Length < 6) continue;

                    stations++;
                    // 2.23.25 修复：清理上界还要受数组实际长度约束——长度落在 [6,192) 的
                    // 短参数表（旧版/第三方工具生成的蓝图）会越界抛异常，且异常前已改的
                    // 塔无法回滚。Min 取两者较小者，短表只清它自己拥有的槽。
                    int lim = Math.Min(StationStorageRegionEnd, b.parameters.Length);
                    for (int s = 0; s * 6 + 5 < lim; s++)
                    {
                        b.parameters[s * 6 + 4] = 0;   // keepMode：0 = 普通库存模式（去掉材料锁定）
                        b.parameters[s * 6 + 5] = 0;   // keepIncRatio 一并清零（keepMode=0 时不参与计算）
                        slots++;
                    }
                }

                if (stations == 0)
                {
                    _status = DSPBlueprintOffset.L10n.T(
                        "未发现带参数表的物流塔（没有可去锁的建筑）",
                        "No stations with parameter tables found — nothing to unlock");
                    return;
                }

                _status = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T(
                        "已去掉 {0} 座物流塔的材料锁定（清理 {1} 个存储槽）。结果仅在内存中，写回剪贴板后生效。",
                        "Removed material locks from {0} station(s), {1} storage slot(s) reset. In memory only — write back to apply."),
                    stations, slots);
                BlueprintOffsetPlugin.LogToolbox("[去材料锁] " + _status);
            }
            catch (Exception ex)
            {
                _status = DSPBlueprintOffset.L10n.T("去锁异常：", "Unlock error: ") + ex.Message;
            }
        }

        /// <summary>把当前蓝图序列化写回游戏剪贴板（必须手动点击才会调用）。</summary>
        private void WriteToClipboard()
        {
            if (!RequireBlueprint()) return;

            try
            {
                _bp.CheckBuildingData();
                GUIUtility.systemCopyBuffer = _bp.ToBase64String();
                _status = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("已写回剪贴板（建筑 {0} 个，累计偏移 ({1:F4}, {2:F4}, {3:F4})）", "Written to clipboard ({0} buildings, net offset ({1:F4}, {2:F4}, {3:F4}))"),
                    _bp.buildings.Length, _sumX, _sumY, _sumZ);
            }
            catch (Exception ex)
            {
                _status = DSPBlueprintOffset.L10n.T("写回异常：", "Clipboard write error: ") + ex.Message;
            }
        }

        /// <summary>检查所有建筑的 Z 高度是否都在游戏接受范围内，超范围时输出提示文本并返回 false。</summary>
        private static bool AllZInRange(BlueprintBuilding[] buildings, out string bad)
        {
            bad = null;
            if (buildings == null) return true;

            for (int i = 0; i < buildings.Length; i++)
            {
                // 4.2.72：BlueprintBuilding 是引用类型，蓝图数组里可能存在 null 槽（游戏侧删层、
                // 导入失败都会留下空位），旧实现直接取 .localOffset_z 会 NRE —— 而 AllZInRange
                // 的 4 个调用点都在 ApplyOffset/叠加/克隆/续接里，异常会连带回滚整次操作。
                if (buildings[i] == null) continue;
                float z = buildings[i].localOffset_z;
                float z2 = buildings[i].localOffset_z2;
                if (z > MinOffsetZ && z < MaxOffsetZ && z2 > MinOffsetZ && z2 < MaxOffsetZ) continue;

                bad = string.Format(
                    CultureInfo.InvariantCulture,
                    DSPBlueprintOffset.L10n.T("第 {0} 个建筑高度超出游戏接受范围（z={1:F4} / z2={2:F4}，需在 {3:F1}~{4:F1} 之间），已取消本次操作", "Building {0} height exceeds the game range (z={1:F4} / z2={2:F4}, must be {3:F1}~{4:F1}) — cancelled"),
                    i, z, z2, MinOffsetZ, MaxOffsetZ);
                return false;
            }
            return true;
        }

        /// <summary>一键还原：丢弃全部处理，回到刚读取时的蓝图快照（不影响剪贴板）。</summary>
        private void RestoreOriginal()
        {
            try
            {
                if (_bpOriginal == null)
                {
                    _status = DSPBlueprintOffset.L10n.T("没有可还原的蓝图，请先读取（或读取时快照失败）", "Nothing to restore — load a blueprint first (or snapshot failed)");
                    return;
                }

                BlueprintData copy = _bpOriginal.Clone();
                if (copy == null)
                {
                    _status = DSPBlueprintOffset.L10n.T("还原失败：蓝图克隆失败", "Restore failed: could not clone blueprint");
                    return;
                }

                _bp = copy;
                ResetCounters();
                _status = DSPBlueprintOffset.L10n.T("已还原为读取时的蓝图（内存），剪贴板未改动", "Restored to the loaded blueprint (memory); clipboard untouched");
            }
            catch (Exception ex)
            {
                _status = DSPBlueprintOffset.L10n.T("还原异常：", "Restore error: ") + ex.Message;
            }
        }

        /// <summary>清空偏移计数（读取 / 还原时调用）。同时复位包围盒显示，
        /// 避免换载新蓝图后仍显示上一张的包围盒/基准点误导用户。</summary>
        private void ResetCounters()
        {
            _appliedSteps = 0;
            _sumX = _sumY = _sumZ = 0f;
            _lastBoundsText = LastBoundsPlaceholder;
        }

        /// <summary>有可用蓝图才允许处理；否则提示并返回 false。</summary>
        private bool RequireBlueprint()
        {
            if (_bp != null && _bp.buildings != null) return true;
            _status = DSPBlueprintOffset.L10n.T("请先从剪贴板读取蓝图", "Load a blueprint from the clipboard first");
            return false;
        }

        /// <summary>X 缩放基准点：0=最左，1=中心，2=最右。</summary>
        private static float PickXAnchor(float xMin, float xMax, int mode)
        {
            switch (mode)
            {
                case 1: return (xMin + xMax) * 0.5f;
                case 2: return xMax;
                default: return xMin;
            }
        }

        /// <summary>Y 缩放/旋转基准点：0=包围盒中心，1=左侧中点，2=右侧中点，3=原点，4..7=四角。</summary>
        private static void PickAnchor(float xMin, float xMax, float yMin, float yMax, int mode, out float ax, out float ay)
        {
            float cx = (xMin + xMax) * 0.5f;
            float cy = (yMin + yMax) * 0.5f;
            switch (mode)
            {
                case 1: ax = xMin; ay = cy; return;
                case 2: ax = xMax; ay = cy; return;
                case 3: ax = 0f; ay = 0f; return;
                case 4: ax = xMin; ay = yMin; return;
                case 5: ax = xMin; ay = yMax; return;
                case 6: ax = xMax; ay = yMin; return;
                case 7: ax = xMax; ay = yMax; return;
                default: ax = cx; ay = cy; return;
            }
        }

        /// <summary>计算全部建筑（含 2 号端点）在 X/Y 方向上的包围盒；空集时归零。</summary>
        private static void ComputeBounds(BlueprintBuilding[] buildings, out float xMin, out float xMax, out float yMin, out float yMax)
        {
            xMin = float.MaxValue;
            xMax = float.MinValue;
            yMin = float.MaxValue;
            yMax = float.MinValue;
            for (int i = 0; i < buildings.Length; i++)
            {
                BlueprintBuilding b = buildings[i];
                if (b == null) { continue; }
                if (b.localOffset_x < xMin) xMin = b.localOffset_x;
                if (b.localOffset_x > xMax) xMax = b.localOffset_x;
                if (b.localOffset_y < yMin) yMin = b.localOffset_y;
                if (b.localOffset_y > yMax) yMax = b.localOffset_y;

                // 6.1.0 修复：无二端点的建筑（x2/y2/z2 全 0，绝大多数单体建筑属于此类）
                // 不能把 (0,0) 计入包围盒——否则整图位于 x/y 正半区时 minX/minY 会被拖到 0，
                // 自动变换的阶梯纬度与锚点、线性变换的基准点全部算错（上下错位的帮凶之一）。
                // 判定口径与 ApplyAutoScale 的阶梯跨度统计保持一致。
                if (b.localOffset_x2 != 0f || b.localOffset_y2 != 0f || b.localOffset_z2 != 0f)
                {
                    if (b.localOffset_x2 < xMin) xMin = b.localOffset_x2;
                    if (b.localOffset_x2 > xMax) xMax = b.localOffset_x2;
                    if (b.localOffset_y2 < yMin) yMin = b.localOffset_y2;
                    if (b.localOffset_y2 > yMax) yMax = b.localOffset_y2;
                }
            }
            if (xMin > xMax) { xMin = 0f; xMax = 0f; }
            if (yMin > yMax) { yMin = 0f; yMax = 0f; }
        }

        /// <summary>「坐标偏移」某输入框不是合法数字的报错文本：标出是哪个框、原文是什么
        /// （不可见字符按 \uXXXX 转义显示，玩家一眼能看到问题字符）。</summary>
        private static string OffsetBadNumStatus(string field, string raw)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                DSPBlueprintOffset.L10n.T("偏移量格式错误：{0} 输入「{1}」不是合法数字（可正负，最多 4 位小数，示例 0.25 / -1.5）", "Invalid {0}: \"{1}\" is not a number (±, up to 4 decimals, e.g. 0.25 / -1.5)"),
                field, NumericParse.DescribeRaw(raw));
        }

        /// <summary>「线性变换」某输入框不是合法数字的报错文本（同上，标出框名与原文）。</summary>
        private static string LinearBadNumStatus(string field, string raw)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                DSPBlueprintOffset.L10n.T("缩放/旋转参数格式错误：{0} 输入「{1}」不是合法数字（最多 4 位小数）", "Invalid {0}: \"{1}\" is not a number (up to 4 decimals)"),
                field, NumericParse.DescribeRaw(raw));
        }

        /// <summary>解析 4 位小数数字：拒绝空串/非数字/NaN/无穷/超一百万，统一 Round4 后输出。
        /// 输入先经 NumericParse 归一化：全角数字/句号→半角、中文句号→小数点、
        /// 手滑多敲的小数点折叠（0..25→0.25）、剔除零宽字符——见 NumericParse.cs 类注释。</summary>
        private static bool TryParse4(string text, out float value)
        {
            return NumericParse.TryParseFloat4(text, out value);
        }

        /// <summary>蓝图单点坐标精度：四舍五入到小数点后 4 位（远离零取整）。</summary>
        private static float Round4(float v)
        {
            return NumericParse.Round4(v);
        }

        /// <summary>蓝图 Z 坐标可接受范围（游戏按该范围校验高度，超出会拒收）。（IL 恢复）</summary>
        private const float MinOffsetZ = -0.1f;
        private const float MaxOffsetZ = 48.1f;
    }
}
























































































