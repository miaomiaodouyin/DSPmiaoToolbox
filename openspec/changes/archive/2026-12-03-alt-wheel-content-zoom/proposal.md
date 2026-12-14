# alt-wheel-content-zoom：滚轮只缩放内容、窗口大小不变

## Why

3.1.4 的 Alt+滚轮直接写「界面缩放」，窗口外框随之变大变小，且会覆盖用户在配置文件里设置的整体缩放。用户要求：窗口大小不变，只缩放窗口内元素；超出部分可滚动。另开独立的「内容缩放」配置键承载滚轮结果。

## What Changes

- 新增 cfg 键「内容缩放」（默认 1，0.6~2.0 收敛，SettingChanged 挂同一 UI 管线）；Alt+滚轮改写本键，气泡文案改「内容缩放」。
- 缩放拆分：内容缩放（EffScale = 界面缩放 × 自适应 × 内容缩放）管字体/按钮/间距/实测内容高度；外框缩放（FrameScale = 界面缩放 × 自适应）管窗口宽高与标题栏字号。
- ClampWindowRect 用 FrameScale 计算窗口尺寸，实测内容高度按外框比例折算——滚轮缩放时窗口大小稳定；内容超出由既有隐形滚动视图承载。
- 自适应收敛公式按内容缩放归一，滚轮不影响 _fitScale，外框零漂移。
- README 中英最近更新条目改写（窗口大小不变 + 可滚动）。

## Impact

- 受影响规范：specs/toolbox-ui/spec.md（修改 Alt+滚轮实时缩放需求，新增内容缩放键与窗口不变场景）
- 受影响代码：src/BlueprintOffsetPlugin.cs（缩放属性拆分、cfg 绑定、ClampWindowRect、BuildGuiStyles 标题字号、TickAltWheelScale）
