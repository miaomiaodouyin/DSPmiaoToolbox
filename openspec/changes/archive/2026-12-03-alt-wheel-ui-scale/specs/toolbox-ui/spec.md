# toolbox-ui 能力增量

## ADDED Requirements

### Requirement: Alt+滚轮实时缩放

游戏内 SHALL 支持长按 Alt + 鼠标滚轮实时调节工具箱主窗口缩放，写入既有「界面缩放」配置键并立即生效。

#### Scenario: 滚轮调节

- **WHEN** 用户按住 Alt 并滚动鼠标滚轮（IMGUI 渲染模式、非打字输入态）
- **THEN** 界面缩放以 0.05 为步进增减（0.6~2.0 收敛），主窗口立即按新缩放重排，并以气泡提示当前百分比（0.5s 节流）

#### Scenario: UGUI 模式忽略

- **WHEN** UI 渲染模式为 UGUI（主窗口固定大小）时按住 Alt 滚动滚轮
- **THEN** 缩放值不变、无提示

#### Scenario: 打字态不触发

- **WHEN** 正在游戏内文本框输入（VFInput.inputing）
- **THEN** Alt+滚轮不改变缩放
