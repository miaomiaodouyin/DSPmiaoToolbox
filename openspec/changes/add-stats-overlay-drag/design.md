# Design

## Context

统计悬浮窗当前在 `src/BuildFeatures.cs` 中有两条渲染路径，定位逻辑各自实现但算法保持一致：

- **UGUI 路径**（`UpdateUguiPower`，约 L2700–2760）：`left = rx0 + 8f`（星球小地图左缘 + 8px），`groupBottom = Screen.height * 0.38f`（注释注明"位置改为屏幕左上固定区……不再跟随统计卡片"）。行元素在共享 Canvas 的全屏 root 内用绝对坐标逐行定位（`UgSetRect`/`UgPowerPairPos`），不能挪 root 本身。
- **IMGUI 路径**（`OnGUIPowerDisplay`，约 L1140–1160）：同款 left/groupBottom 算法，UGUI 异常时自动回退到这里（`UguiHost.FallBack(UguiHost.FPowerDisplay, ...)`）。

cfg 绑定沿用 BepInEx ConfigEntry 模式（参考 `PowerDisplayHotkey`/`PowerTimeLevel` 的 Bind 写法，均在 `BuildFeatures.cs` 内）；`UguiKit` 已提供点击/事件辅助（`UguiPowerButton` 已带按压回弹动画），但根容器目前没有拖拽事件处理。

## Goals / Non-Goals

**Goals:**

- 两条渲染路径共用同一套"期望位置"数据与钳制逻辑，拖动体验完全一致。
- 位置持久化沿用现有 cfg 机制，向后兼容（无键 = 默认位置）。
- 拖动实现不引入新的输入依赖，UGUI 用 EventSystem 拖拽接口，IMGUI 用现有鼠标事件处理。

**Non-Goals:**

- 不做多显示器/超宽屏特殊适配（钳制以当前主窗口为准）。
- 不做锚点吸附、半透明、缩放等后续增强（留给 `stats-overlay` 能力后续变更）。
- 不改动统计数据采集、下拉框行为、回退机制本身。

## Decisions

1. **位置以"面板左上角相对屏幕的像素坐标"持久化，而非比例坐标** —— 与现有绝对坐标定位体系（`UgSetRect` 直接用像素）一致，换算最少。替代方案"按屏幕比例存储"可在跨分辨率时更稳定，但恢复时仍需钳制兜底，收益小、心智负担大，不采用。分辨率变化场景由钳制逻辑兜住（见 spec 的 Screen bounds clamping）。

2. **拖拽判定区域 = 深色底板（bg）矩形，控件按钮各自吞掉事件** —— UGUI 侧给 bg 挂实现 `IDragHandler/IBeginDragHandler/IEndDragHandler` 的小组件，范围/时间下拉按钮自身已是 Selectable，优先接收点击，天然不冲突；收藏夹行区域归属 bg，允许拖动（spec 中"控件区域不触发拖动"限定为两个下拉框）。IMGUI 侧在 OnGUI 中用 `Event.current.type == MouseDrag` 且鼠标点落在 bg 矩形、且未命中下拉框 Rect 时位移面板。

3. **拖动/恢复共用一个 `ClampToScreen(Rect panel, Vector2 pos)` 纯函数** —— 钳制规则：X ∈ [8, Screen.width - panelW - 8]，Y 底线至少留出面板高度的一半可见。两条路径调用同一实现，保证行为一致且只需测试一处。

4. **cfg 新增两个 ConfigEntry：`位置X` / `位置Y`（section 沿用 `电力显示/PowerDisplay`）**，默认值 = 当前写死的默认位置；`OnSettingInputted` 既有写回机制不变。是否"已拖动过"不需要单独状态位——值等于默认值即视为默认位置。

5. **重置按钮放在工具箱窗口 UGUI「界面」页的统计显示开关行下方**（`BlueprintOffsetPlugin.cs` 约 L2457 区域，复用 `UgToggleRow` 的行布局），点击 = 清 cfg 两个键（恢复默认值）+ 立即把当前面板挪回默认位置。

## Risks / Trade-offs

- [两条路径拖动手感不一致] → 钳制与位移计算集中在共用函数；tasks 中为 IMGUI/UGUI 各设验收项。
- [拖动与下拉框点击事件冲突] → 拖拽 handler 只挂 bg；下拉框按钮自带 Selectable 吞事件；收藏夹行可拖属有意设计，若误触率高再收紧为"仅底板边缘可拖"。
- [极小窗口下钳制后面板可能盖住小地图] → 钳制优先保证"面板可见"，遮挡由用户自行拖走；不做智能避让（Non-Goal）。
- [cfg 手改负数/超大值] → 恢复时必经钳制函数，脏值无危害。

## Migration Plan

纯新增 cfg 键 + 新增 UI 交互，无数据迁移；旧 cfg 无位置键时走默认位置，升级即用。回滚 = 删除两个 ConfigEntry 与拖拽 handler，无残留状态。

## Open Questions

（无——实现粒度已可在 tasks 中拆解，无需用户再决策。）
