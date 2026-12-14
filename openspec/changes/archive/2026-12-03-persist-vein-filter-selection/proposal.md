# Persist Vein Filter Selection

## Why

筛选窗口每次关闭后重新打开，矿脉类型勾选全部回到默认全选——用户精心勾选的组合（例如只留光栅石矿）无法跨窗口保留，反复手动重勾。

## What Changes

- 新增 cfg 键「大矿机全球摆放/GiantMinerPlacer / 筛选窗口勾选的矿脉类型」（string，空串=默认全选）：保存勾选的 EVeinType 序号逗号串。
- 扫描完成后按保存值恢复勾选（列表中没有的类型忽略；空串保持默认全开）。
- 五个关窗/确认路径统一保存：热键关窗、IMGUI 确认、IMGUI 取消、UGUI 确认、UGUI 取消。全部勾选时写空串（= 默认全选，cfg 不膨胀）。

## Impact

- Affected specs: giant-miner-filter（ADDED：勾选偏好持久化）
- Affected code: src/GiantMinerPlacer.cs（Init cfg 绑定、SaveVeinSelection/ApplySavedSelection 两个私有静态方法、ScanVeinTypes 提交点、五个关窗/确认挂钩）
- 版本：3.1.2 → 3.1.3；README 中英最近更新各加一条。
