# alt-wheel-ui-scale Tasks

## 1. 实现

- [x] 1.1 字段 `_nextScaleTipAt` + `TickAltWheelScale()`；IL（mod-altwheel-3.1.4.il.txt L4-86）：ldc 307/308 Alt 检测 → mouseScrollDelta.y → UseUgui(7) 忽略 → steps=RoundToInt(dy/0.1) 回退 ±1 → Clamp(+0.05×steps, 0.6, 2) → set_Value → 0.5s 节流 UIRealtimeTip::Popup("界面缩放 {0:P0}", false, 0)；try/catch leave/pop 完整
- [x] 1.2 Update 挂钩 @ L108-112：ldsfld VFInput::inputing 守卫分支后紧跟 call TickAltWheelScale
- [x] 1.3 cfg「界面缩放」描述补「游戏内长按 Alt + 鼠标滚轮也可实时调节（每格 0.05，保存到本键）」

## 2. 发布

- [x] 2.1 manifest 3.1.4；README 中英最近更新加条目；build.ps1 -Zip 零错误（DLL 450560B）；zip 抽查（DLL/README/manifest 3.1.4/icon）
- [x] 2.2 openspec validate + archive
