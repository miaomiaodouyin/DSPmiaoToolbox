# Alt Wheel Ui Scale

## Why

用户希望不打开配置文件就能快速调整工具箱界面大小：长按 Alt + 鼠标滚轮实时放大/缩小界面元素。

## What Changes

- 新增 `TickAltWheelScale()`（BlueprintOffsetPlugin.Update 每帧调用，打字输入态跳过）：按住 LeftAlt/RightAlt + 滚轮每格 ±0.05 调节「界面缩放」cfg 键（0.6~2.0 原有收敛），复用 SettingChanged → ApplyUiSettings 立即生效管线。
- 提示气泡「界面缩放 {P0}」0.5s 节流（UIRealtimeTip.Popup(text,false,0)，与既有调用签名一致）。
- UGUI 渲染模式主窗口固定大小，滚轮调节直接忽略（不提示）；cfg「界面缩放」描述补充此快捷操作。

## Impact

- Affected specs: toolbox-ui（ADDED：Alt+滚轮实时缩放）
- Affected code: src/BlueprintOffsetPlugin.cs（字段 _nextScaleTipAt、方法 TickAltWheelScale、Update 挂钩、cfg 描述）
- 版本：3.1.3 → 3.1.4；README 中英最近更新各加一条。
