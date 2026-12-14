# giant-miner-filter Specification

## Purpose

TBD - created by archiving change fix-vein-filter-after-planet-return. Update Purpose after archive.

## Requirements

### Requirement: 矿脉类型扫描的状态一致性

筛选窗口的矿脉类型扫描 SHALL 在星球数据（`PlanetData.factory`）不可用时保持既有窗口状态不被破坏：不清空类型列表、不更新已记录的星球 id，并在数据就绪后自动完成扫描。

#### Scenario: 离开星球再返回后打开筛选窗口

- **WHEN** 玩家离开某固体矿脉星球后又返回该星球，且星球工厂仍在异步加载（`factory == null`）时打开筛选窗口
- **THEN** 窗口正常打开；若此时类型列表为空，窗口显示「星球数据加载中，列表稍后自动刷新」提示而非「没有可开采的固体矿脉」
- **AND** 工厂加载完成后的下一次重扫（帧级重试）自动填充类型列表并默认全选
- **AND** 后续勾选与「确认开始摆放」行为与首次打开完全一致

#### Scenario: 扫描失败不留污染状态

- **WHEN** `ScanVeinTypes` 因 factory 为 null 或任何异常无法完成扫描
- **THEN** `_filterPlanetId` 与三个列表保持调用前的值（先校验后提交）
- **AND** 切星球重扫守卫（`localPlanet.id != _filterPlanetId`）保持为真，使扫描在数据就绪后自动重试
- **AND** 失败日志按一次性节流输出，不逐帧刷屏

### Requirement: 工厂未加载时禁止启动摆放

「确认开始摆放」SHALL 在 `GameMain.localPlanet` 为 null 或其 factory 未加载时拒绝启动摆放任务，并给出提示；窗口保持打开。

#### Scenario: 落地瞬间点击确认

- **WHEN** 玩家在星球工厂加载完成前点击「确认开始摆放」
- **THEN** 显示「星球数据尚未加载完成，请稍候再试」提示
- **AND** 不关闭窗口、不启动摆放任务
- **WHEN** 工厂加载完成后再次点击
- **THEN** 按当前勾选的类型集合正常启动摆放任务

### Requirement: 勾选偏好持久化

筛选窗口 SHALL 在关闭或确认摆放时把当前矿脉类型勾选组合保存到配置（键：`大矿机全球摆放/GiantMinerPlacer / 筛选窗口勾选的矿脉类型`），并在下一次扫描完成后自动恢复。

#### Scenario: 部分勾选后关闭再打开

- **WHEN** 用户在筛选窗口取消部分矿脉类型后关闭窗口（热键关窗/取消按钮），随后再次打开窗口
- **THEN** 列表按上次保存的组合勾选（当前星球列表中没有的类型忽略），而不是默认全选

#### Scenario: 全选状态不写入

- **WHEN** 用户勾选了列表全部类型后关闭窗口
- **THEN** 配置写入空串（表示默认全选），下次打开窗口全部勾选

#### Scenario: 无保存记录时默认全开

- **WHEN** 配置键为空串或缺失时扫描完成
- **THEN** 所有矿脉类型默认勾选
