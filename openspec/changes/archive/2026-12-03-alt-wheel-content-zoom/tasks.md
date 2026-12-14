# alt-wheel-content-zoom Tasks

## 1. 实现

- [x] 1.1 缩放拆分：`_contentScale` 字段 + `EffScale = _uiScale × _fitScale × _contentScale`（内容）、新增 `FrameScale = _uiScale × _fitScale`（外框）
- [x] 1.2 cfg「内容缩放」键（默认 1，描述注明滚轮实时调节）+ SettingChanged → OnUiSettingChanged；ApplyUiSettings 读取收敛（0.6~2.0）并落 `_contentScale`
- [x] 1.3 ClampWindowRect 外框尺寸全用 FrameScale；实测内容高度按 `frame/EffScale` 折算，内容超出由隐形滚动视图承载
- [x] 1.4 标题栏字号改 `ScaledFontFrame`（外框缩放），滚轮时标题栏高度/拖动区稳定
- [x] 1.5 TickAltWheelScale 目标键 `_contentScaleEntry`、气泡文案「内容缩放 {0:P0}」；自适应收敛公式无需改（baseContent 按 EffScale 归一自动抵消内容缩放）

## 2. 发布

- [x] 2.1 README 中英最近更新条目改写（窗口大小不变 + 超出可滚动）
- [x] 2.2 manifest 3.1.5；build.ps1 -Zip；IL 验证；zip 抽查；openspec validate + archive；present
