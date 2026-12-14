# Design

## 根因（代码级）

`src/GiantMinerPlacer.cs` 的 `ScanVeinTypes(PlanetData planet)` 当前结构：

```csharp
private static void ScanVeinTypes(PlanetData planet)
{
    _filterVeinTypes.Clear(); _filterNames.Clear(); _filterSel.Clear();
    _filterPlanetId = planet.id;          // ← 状态在读取数据前就已提交
    try
    {
        var vp = planet.factory.veinPool; // ← 离开星球后 factory 被卸载，返回时异步重建；此处 NPE
        ...
    }
    catch (Exception ex) { LogToolbox("矿脉类型扫描异常: " + ex.Message); }
}
```

DSP 的 `PlanetData.factory`（PlanetFactory）只在星球处于本地活动状态时存在：离开星球 → factory 卸载；返回星球 → factory 异步流式重建。重建完成前打开筛选窗口（或窗口重扫触发），`planet.factory` 为 null → NullReferenceException 被 catch 吞掉。此时：

1. `_filterPlanetId` 已经写成当前星球 id；
2. `_filterVeinTypes` 是空列表。

两套渲染层的重扫守卫（IMGUI `DrawFilterWindow` L416、UGUI `UguiTickFilter` L654）条件都是 `GameMain.localPlanet.id != _filterPlanetId`——id 相同 → 永不再扫 → 空列表 + 「没有可开采的固体矿脉」固定显示 = 用户看到的"筛选矿物功能失效"。

`ToggleFilterWindow`（L346）在开窗时调用同一个 `ScanVeinTypes`，是污染状态的另一个入口（落地瞬间按快捷键最常见）。

## 方案

**原则：状态提交必须在数据读取成功之后（先校验后提交）。**

1. `ScanVeinTypes` 签名改 `private static bool ScanVeinTypes(PlanetData planet)`：
   - 入口守卫：`planet == null || planet.factory == null → return false`（**不清列表、不写 `_filterPlanetId`**）；
   - 扫描成功（无异常）→ 提交三个列表 + `_filterPlanetId` → `return true`；
   - 异常 → 不提交、`return false`；失败日志节流（`_scanFailLogged` 一次性标志，成功扫描后复位）。
2. 重扫守卫逻辑不变（`id != _filterPlanetId` 就调 `ScanVeinTypes`），失败自然下一帧重试（守卫不成立的那帧重扫会一直尝试，直到 factory 就绪扫描成功提交，守卫转假）。每帧重扫的成本 = 一次 null 判断（factory 就绪前）或一次正常扫描（就绪后第一帧），可忽略。
3. 加载态提示：空列表分支区分两种情况——`localPlanet.factory == null` → 「星球数据加载中，列表稍后自动刷新…」；否则维持「没有可开采的固体矿脉」。IMGUI（`DrawFilterWindow`）与 UGUI（`RebuildUguiList`）两处一致。
4. 确认守卫：IMGUI 确认按钮与 `OnUguiConfirm` 启动前检查 `GameMain.localPlanet == null || GameMain.localPlanet.factory == null` → `ShowTip("星球数据尚未加载完成，请稍候再试")` 并不关窗。
5. `ToggleFilterWindow`：`ScanVeinTypes` 失败也照常开窗（列表可能为上一星球的旧数据或空，由加载态提示 + 每帧重扫兜底）。

## 取舍

- **不做**工厂实例级重扫（监听 factory 重建后强制刷新）：守卫帧级重试已覆盖，且避免引入 PlanetData 生命周期钩子。
- **不缓存** veinPool 内容：扫描本来就是轻量循环（几百个矿脉），简单正确优先。
- 窗口在太空中保持打开显示旧星球列表：维持现状（玩家看得见、可取消），不额外禁用。
