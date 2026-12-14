# giant-miner-filter 能力规范（增量）

## ADDED Requirements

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
