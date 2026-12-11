# DSP 模组 GPU 与多线程复用经验

> 适用：戴森球计划（Unity 2022 / Mono / .NET Framework 4.x / C# 7.3）BepInEx 5 模组。
> 原则：**以后做新模组/新功能，先评估能否把工作挪给 GPU（UI 用 UGUI）或多线程**，再写主线程单循环。
> 深入案例见同目录 `DSP-模组CPU并行化经验.md`（大矿机摆放并行求解全程实录）。

---

## 0. 一分钟决策表

| 工作性质 | 方案 | DSP 案例 |
|---|---|---|
| UI 常驻重绘 | **UGUI 保留模式**（GPU 合批），IMGUI 只做回退 | 工具箱 8 个界面 3.0.0 迁移 |
| 全星球量级纯读扫描（几十万~百万条独立计算） | **分块并行 + 块序合并**，设启用阈值 | 筛选删除建筑统计、填埋样式统计、地下清理扫描 |
| 批量候选「判定→打分」 | **Parallel.For 批量 + per-index 缓冲**，物理查询主线程补查 | 大矿机摆放 |
| 游戏池写操作（拆建筑/改地形/删实体） | **不能并行**：主线程分帧泵（每帧 6~12ms 预算） | 筛选删除执行、全星球抹除 |
| 顺序依赖的路径计算（i 依赖 i-1） | 不并行，本身微秒级 | 传送带间距 |
| 每帧 <0.1ms 的小循环 | 不并行，并行开销反而大 | 蓝图拖拽对齐 O(n²)（n≤160） |

---

## 1. GPU 线：UI 一律 UGUI

### 1.1 为什么
- IMGUI 是即刻模式：每帧 CPU 重算布局+排字+重建顶点，8 个常驻界面=持续 CPU 税。
- UGUI 是保留模式：网格只在变化时重建，文字网格缓存合批交 GPU，静止近乎零 CPU。
- 附带收益：文字清晰不糊、支持高分辨率、带动画/交互事件。

### 1.2 迁移要点（踩过的坑）
1. **双模式共存**：`UguiHost` 每功能三态 Ug / Img / FallBack，UGUI 初始化异常自动回退旧 IMGUI——迁移期间功能永远可用。
2. **`ResetInputAxes` 是 UGUI 杀手**：游戏开窗瞬间会把输入轴复位，UGUI 事件系统全灭。不要真调 `ResetInputAxes`，只置 `VFInput.inputing` 等标志位。
3. **旧 uGUI InputField 三件套**：Handler 接口（聚焦高亮）/ `ForceLabelUpdate()`（光标立现）/ 开窗自动聚焦（`EventSystem.SetSelectedGameObject`）。
4. **每帧同步模式**：布局每帧算、`SetText` 去抖、文本 raycastTarget=false、输入框只在开窗时写值。
5. 配置留「界面渲染层」开关，用户可一键切回 IMGUI。

---

## 2. 多线程线：四种已验证模式

### 2.1 动手前必须做的安全验证（本次新增经验）
**先 dump 游戏 IL 确认要调的 API 是纯数据读**，再写并行代码：
- `PlatformSystem.GetReformType(i)` = `reformData[i]>>5`，`GetReformColor` = `&31` → 纯 byte[] 读 ✅
- `PlanetRawData.QueryModifiedHeight(v)` = PositionHash→indexMap→heightData 查表+Sqrt，无主线程限定 API ✅
- 反例：任何涉及 `Physics.Raycast`、`renderer`、`Transform`、池写、字典无序写入的 → 不能进并行段。
- 工具：`dump2.ps1 -Assembly <dll> -TypeNames <FullName> -MethodFilter <逗号分隔>`（TypeName 必须 FullName，短名只出 40B 假成功）。

### 2.2 模式 A：分块并行统计（本次 3.1.1 新增，最简单最常用）
适合「全星球量级纯读 + 独立计数」：
```csharp
bool parallelDone = false;
if (total >= 65536 && Environment.ProcessorCount > 1)   // 阈值门：小数据直接串行
{
    try
    {
        int workers = Math.Min(8, Environment.ProcessorCount);          // 核数封顶 8
        int chunk = (total + workers - 1) / workers;
        var parts = new Dictionary<int, int>[workers];                  // 每块独立容器，零锁
        System.Threading.Tasks.Parallel.For(0, workers, w =>
        {
            var local = new Dictionary<int, int>();
            /* 只读全局 + 只写 local[w] */
            parts[w] = local;
        });
        for (int w = 0; w < workers; w++) MergeInto(main, parts[w]);     // 主线程块序合并
        parallelDone = true;
    }
    catch { /* 清零，回退串行 */ }
}
if (!parallelDone) { /* 原串行循环一行不动 */ }
```
要点：
- **块序合并 = 结果与串行逐位一致**（合并满足交换律：计数、求和）；若合并不满足交换律（如顺序敏感的列表），必须按块序 AddRange（地下清理扫描靠这个保持 id 升序，原版拆除管线行为不变）。
- **阈值门**：填埋 65536 格、地下清理 8192 实体——小输入时并行开销 > 收益。
- **catch 全包 → 串行重扫**：`Parallel.For` 内单迭代异常会聚合成 `AggregateException`，绝不能让 onclick/热键路径吞掉。

### 2.3 模式 B：Task.Run 分区扫描（筛选删除 DemolishEngine 先例）
与 A 等价的 Task 版本：`tasks[w] = Task.Run(() => 扫描分区)` + `WaitAll` + 串行兜底。
适合「调用点本来就是一次性命令」；Parallel.For 适合「每帧多批」。

### 2.4 模式 C：批量候选判定 + per-index 缓冲（大矿机）
- 批量枚举（如 512/批）→ `Parallel.For` 每迭代纯判定 → 结果写 **per-index 数组**（verdict/pos/rot…）→ 主线程按序收割统计。
- **Unity 物理查询**（Raycast 等）：Unity 2020.2+ 允许多线程读，但要保险——并行段内 try/catch，异常则「物理永久降级 + 整批串行重跑」；或把射线段挂起（verdict=5）回主线程补查。
- 打分片 ≥256 才并行，主线程顺序扫 best（严格 `>` 保序，与串行同结果）。
- 时间预算从「每调用 10ms」改为「整批掐表」，批内不打断。

### 2.5 模式 D：主线程分帧泵（写操作的唯一正解）
游戏池写（RemoveEntityWithComponents / veinPool / heightmap / 扣料）非线程安全 →
每帧 6ms 预算泵 + 可选极速模式（拆完自动恢复），十万级操作不冻结。并行只用于它前后的**只读统计**。

### 2.6 线程安全自查清单（并行合并前过一遍）
- [ ] 并行段内只读全局？写入全部落 per-index/局部容器？
- [ ] 主线程在 Parallel.For/WaitAll 内阻塞等待（不与游戏模拟并发）？
- [ ] 游戏 API（含间接调用）一个都没进并行段？
- [ ] 合并满足交换律，或已按块序合并保序？
- [ ] 异常兜底 = 整体串行重扫，结果以串行为准？
- [ ] C# 7.3 语法（无 using 声明、无 switch 表达式）；LangVersion 检查过？
- [ ] IL 验证：`Parallel::For` 存在 + 串行兜底分支调用保留 + 阈值常量在位？

---

## 3. 本次实测数据（说服力背书）

| 场景 | 串行 | 并行后 |
|---|---|---|
| 大矿机摆放·障碍收集（原全星球 colChunks 扫描） | 第一簇卡分钟级（假死） | 28 簇全程 **1.1 秒**（nearColliderLogic 快照 + 缓存过滤） |
| 大矿机摆放·候选判定+打分 | 单核逐个 | Parallel.For 批量（阈值门控） |
| 筛选删除·全星球建筑统计 | 单线程扫 | Task.Run 分区（cfg 可关） |
| 填埋样式统计 / 地下清理扫描 | 全量单循环 | 分块并行（≥65536 / ≥8192 才启用） |
| 工具箱 8 界面 IMGUI | 每帧 CPU 税 | UGUI 静止近零（GPU 合批） |

---

## 4. 三句话总结

1. **UI 给 GPU（UGUI 保留模式 + IMGUI 回退），重读给多核（分块并行+块序合并），重写给分帧泵（主线程预算）**——三条路线先想清楚再动手。
2. **并行前先 IL 验证游戏 API 是纯数据读**；不确定就当不安全；物理查询单独降级通道。
3. **结果必须与串行逐位一致**：阈值门、worker 封顶 8、per-index 缓冲、块序合并、异常串行兜底，五件套齐全才算完工。
