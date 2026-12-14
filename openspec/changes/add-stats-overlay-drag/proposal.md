# Proposal

## Why

统计信息悬浮窗（Alt+M 开关的发电/耗电/收藏夹行覆盖层）目前位置写死在屏幕左上固定区（`src/BuildFeatures.cs` 中 UGUI 路径 `groupBottom = Screen.height * 0.38f`，IMGUI 路径同款算法），玩家无法移动。当手动研究面板较高、或玩家同时开启蓝图画布、其他悬浮 UI 时，悬浮窗会与这些界面重叠遮挡，且没有恢复默认位置的途径。

## What Changes

- 统计悬浮窗支持**鼠标拖动**：按住面板空白区域（非下拉框、非按钮）即可整体移动。
- 拖动后的位置**写入 cfg 并在下次启动时恢复**（沿用本模组既有 BepInEx ConfigEntry 模式）。
- 拖动位置做**屏幕边界钳制**：不允许把面板拖出屏幕可视范围。
- 新增**恢复默认位置**能力：在工具箱窗口「界面/界面渲染层」相关页增加一个"重置统计悬浮窗位置"按钮；cfg 缺省值 = 当前写死的默认位置。
- IMGUI 与 UGUI 两条渲染路径行为完全一致（本项目统计悬浮窗的既有双路径架构，见 `UguiHost.FPowerDisplay` 回退机制）。

## Capabilities

### New Capabilities

- `stats-overlay`: 统计信息悬浮窗的完整行为规范——显示/隐藏、发电/耗电/收藏夹行内容、统计范围与时间档下拉框，以及本次新增的拖动定位与位置持久化。今后悬浮窗相关需求（如透明度、缩放、锚点吸附）都归入此能力。

### Modified Capabilities

（无——这是 `openspec/specs/` 的第一个能力，尚无既有规范需要修改。）

## Impact

- **代码**：`src/BuildFeatures.cs`（IMGUI `OnGUIPowerDisplay` 定位段约 L1140–1160、UGUI `UpdateUguiPower` 定位段约 L2700–2760、`EnsureUguiPower` 需为根容器添加拖拽事件处理）、cfg 绑定段（`PowerDisplayHotkey`/`PowerTimeLevel` 附近新增 2 个 ConfigEntry：位置 X/Y）。
- **UI**：`BlueprintOffsetPlugin.cs` 工具箱窗口「界面」页新增一个重置按钮（约 L2457 附近的 UGUI 开关行区域）。
- **配置兼容**：新增 cfg 键对旧版本向后兼容（键不存在时取默认位置，`CfgMigrator` 无需改动）。
- **不改动**：统计数据采集逻辑（`RefreshPowerStats`/`RefreshFavoriteRows`）、双路径回退机制、快捷键绑定。
