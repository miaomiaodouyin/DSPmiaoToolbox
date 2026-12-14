# toolbox-ui Specification

## Purpose

TBD - created by archiving change alt-wheel-ui-scale. Update Purpose after archive.

## Requirements

### Requirement: Alt+滚轮实时缩放

游戏内 SHALL 支持长按 Alt + 鼠标滚轮实时调节工具箱窗口**内容**缩放，写入独立「内容缩放」配置键并立即生效；窗口外框大小 SHALL 保持不变。

#### Scenario: 滚轮调节

- **WHEN** 用户按住 Alt 并滚动鼠标滚轮（IMGUI 渲染模式、非打字输入态）
- **THEN** 内容缩放以 0.05 为步进增减（0.6~2.0 收敛），窗口内元素（字体/按钮/间距）立即按新缩放重排，并以气泡提示「内容缩放 N%」（0.5s 节流）

#### Scenario: 窗口大小不变

- **WHEN** 内容缩放变化（滚轮或改配置文件）
- **THEN** 窗口外框（宽度/高度/标题栏字号）保持不变；内容超出窗口时由窗口内隐形滚动视图承载，滚轮可滚动查看

#### Scenario: UGUI 模式忽略

- **WHEN** UI 渲染模式为 UGUI（主窗口固定大小）时按住 Alt 滚动滚轮
- **THEN** 内容缩放值不变、无提示

#### Scenario: 打字态不触发

- **WHEN** 正在游戏内文本框输入（VFInput.inputing）
- **THEN** Alt+滚轮不改变内容缩放
