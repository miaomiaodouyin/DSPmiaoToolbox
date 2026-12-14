# Proposal

## Why

大矿机自动全球摆放的「矿脉类型筛选窗口」存在一个状态污染 BUG：`ScanVeinTypes(PlanetData)` 在读取 `planet.factory.veinPool` **之前**就清空类型列表并写入 `_filterPlanetId = planet.id`。玩家离开星球再返回时，星球工厂（factory）是异步重新加载的——若在加载完成前打开筛选窗口（或窗口开着时的重扫逻辑触发），扫描会抛 NullReferenceException 被吞掉，留下"planetId 已更新 + 类型列表为空"的污染状态。之后两套渲染层（IMGUI/UGUI）的切星球重扫守卫 `localPlanet.id != _filterPlanetId` 因 id 相同而永远不再触发，窗口从此固定显示「当前星球没有可开采的固体矿脉」，筛选功能彻底失效，直到玩家飞去别的星球再回来才能自愈。

## What Changes

- `ScanVeinTypes` 改为**先校验后写状态**：`planet.factory == null` 时直接返回 false（不清列表、不更新 `_filterPlanetId`），扫描成功才提交新状态并返回 true。
- 切星球重扫守卫保持"id 不同就尝试重扫"，失败后**下一帧自动重试**（工厂加载完成的那一帧列表自动出现），重试期间的失败日志做一次性节流。
- 窗口空列表分支增加**区分提示**：列表为空且 `localPlanet.factory == null` 时显示「星球数据加载中，列表稍后自动刷新」，而非误导性的「没有可开采固体矿脉」（IMGUI 与 UGUI 两套渲染层行为一致）。
- 「确认开始摆放」增加守卫：`localPlanet.factory == null` 时提示「星球数据尚未加载完成」并拒绝启动任务（IMGUI/UGUI 两条路径都加）。

## Capabilities

### New Capabilities

- `giant-miner-filter`: 大矿机摆放矿脉类型筛选窗口的完整行为规范——开关、矿脉类型扫描（含工厂未加载态）、类型勾选、确认启动、取消、300% 速率快捷按钮，以及切星球时的重扫与加载态自愈。本次修复的"返回星球后失效"是该能力必须满足的 Scenario。

### Modified Capabilities

（无——`openspec/specs/` 目前尚无已归档能力；`stats-overlay` 能力在未归档的 `add-stats-overlay-drag` 提案中，与本变更无关。）

## Impact

- **代码**：`src/GiantMinerPlacer.cs` 单文件——`ScanVeinTypes`（L353-387，签名加返回值 bool）、`ToggleFilterWindow`（L341-350）、`DrawFilterWindow` 空列表分支（L423-428）与确认按钮（L460-474）、`RebuildUguiList` 空列表分支（L585-593）、`OnUguiConfirm`（L615-627）、`UguiTickFilter` 重扫守卫（L653-655）。
- **不改动**：摆放任务状态机（GiantMinerPlacementJob）、快捷键绑定、cfg 键、Harmony 补丁、`StartJob` 主体。
- **版本**：manifest 3.1.1 → 3.1.2（以 2026-12-02 的 3.1.1 源码为基线，该源码含另一会话的筛选删除与扫描多线程化改动）；README 中英「最近更新」各加一条修复说明。
