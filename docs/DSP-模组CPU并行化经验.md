# DSP 模组 CPU 并行化经验（BepInEx / Harmony 模组通用）

> 来源：DSPMiaoToolbox 3.0.1「大矿机全球摆放」并行化（候选枚举 + 选址打分两处 Parallel.For）。
> 结论先行：**DSP 模组能并行的是"纯数学大批量"，不能并行的是"Unity API"**。用"批量枚举 + per-index 缓冲 + 主线程按序收割"的三段式，配合三层降级，可以做到结果与串行版逐位一致、只快不崩。

---

## 1. 先判断值不值得并行（DSP 模组现实约束）

| 热点类型 | 能否并行 | 依据 |
|---|---|---|
| 纯数学大批量（SAT 碰撞、打分、扇形计数、寻路粗测） | ✅ 首选 | C# 托管代码，`System.Threading.Tasks` 原生可用 |
| Physics.Raycast / SphereCast 等物理查询 | ⚠️ 可试，必须带降级 | Unity 2020.2+ 物理查询允许工作线程（DSP = Unity 2022 ✓）；旧运行时会炸 |
| LDB / GameMain / 任意 EntityData·FactoryData 写入 | ❌ 绝不 | 主线程限定 + 竞态；写了就是读档损坏 |
| UI / 提示 / 音效 | ❌ | Unity API 主线程限定 |
| 毫秒级小计算（<10ms/帧） | ❌ 不值得 | 线程调度开销 ≥ 收益 |

**判据**：热点循环单帧总耗时 >50ms、且循环体内没有非物理的 Unity API → 才动手。
先加计时日志（`Stopwatch` + 每 N 批 `LogToolbox`）确认瓶颈在 CPU 数学，再改代码。

## 2. 三段式模式：批量枚举 → per-index 缓冲 → 主线程收割

并行最大的坑不是性能，是**顺序等价**和**写冲突**。本项目的模式（可直接套用）：

```csharp
// ① 请求结构（把"枚举下一个候选"从"处理候选"里拆出来）
private struct ProbeReq { public float X, Y; public int Yaw; }
private readonly ProbeReq[] _probeReq = new ProbeReq[512];
private readonly byte[]  _probeVerdict = new byte[512]; // 0过 1扇形 2保护 3碰撞 4地形 5射线待补
private readonly Vector3[] _probePos = new Vector3[512]; // 其余 per-index 结果缓冲同理

// ② 枚举游标独立成方法，跨批续游标（旧串行 while+continue 的状态机化）
private bool NextProbeReq(out ProbeReq req) { /* 三阶段游标：质心圈→网格→矿点驱动 */ }

// ③ 批量执行：Parallel.For 只写 per-index 缓冲，绝不碰共享集合
private void RunProbeBatch(int n)
{
    Parallel.For(0, n, i => { try { ProbeMath(i); } catch { _probeVerdict[i] = 4; _physicsError = true; } });
    // 主线程按 0..n-1 顺序收割统计/记录 —— 与旧串行版顺序逐位一致
    for (int i = 0; i < n; i++) { switch (_probeVerdict[i]) { ... } }
}
```

要点：
- **所有写入落 per-index 数组/槽位**（`_scores[i]`、`_probeVerdict[i]`），循环体内不写 `List`/`Dictionary`/共享字段；
- **主线程收割**：淘汰计数、候选记录、最优值比较全在主线程做，工作线程只算数值；
- **最优值比较留在主线程用严格 `>`**：并行打分时各线程写 `_scores[i]`，主线程顺序扫一遍取第一个更大者 —— 与串行版（先到先得）完全同序，浮点非结合性也不会引入差异。

## 3. 把 Unity API 从热路径里"摘"出来

串行版热点里混着 Unity API 时，按这个顺序处理：

1. **能拆参数的拆参数**：`HasGround(Pose pose)` → `HasGround(Vector3 pos, Quaternion rot)`（Pose 是托管 struct，但保持最简参数更利于内联与测试）；
2. **纯计算的整段下沉**到工作线程（扇形计数、SAT、打分）；
3. **拆不掉的物理查询用"挂起-补查"**：工作线程算到射线段时写 `verdict=5` 并把 pos/rot 存槽位，主线程收割时补 `HasGround` —— 混合模式，物理降级后整体退回串行也不需要新代码路径；
4. **游戏状态读取前置**：批量开始前把需要的只读集合（障碍列表、认领表、矿点表）备好，批量期间当只读用。

## 4. 三层降级：只慢不崩，结果一致

```csharp
// 层1：总开关（cfg 或 const），出问题一键回串行
internal static bool ParallelEnable = true;
private static bool _parallelPhysics = true; // 物理查询子开关

// 层2：单迭代异常 → 标记整批，整批串行重跑（判定以串行为准）
Parallel.For(0, n, i => { try { ProbeMath(i); } catch { _probeVerdict[i]=4; _physicsError=true; } });

// 层3：物理查询不支持多线程 → 永久降级 + 只打一次日志
if (_physicsError && _parallelPhysics) {
    _parallelPhysics = false;
    LogToolbox("[大矿机摆放] 多线程物理查询不可用，永久降级为串行射线");
}
if (_physicsError) for (int i = 0; i < n; i++) ProbeMath(i); // 整批重算
```

规则：**任何异常都不能让批量结果与串行版不同**——降级路径必须是"重跑同一份纯函数"，而不是"跳过"。

## 5. 时间预算的批量化

串行版每候选掐一次表（`_callSw >= 10ms return`）；并行版**整批完成后掐一次**。理由：批内无法中断 `Parallel.For`，10ms 预算对并行批没有意义；掐表点后移只影响帧内节奏，不影响枚举顺序（游标可跨帧恢复）。帧率兜底交给外层每帧预算（本模组 LateTick 6~12ms/帧）。

## 6. 线程安全论证清单（写注释里，review 时逐条过）

- [ ] 批量期间哪些集合是只读的？（工作集 / 障碍缓存 / 认领表 / 已掩埋表）
- [ ] 工作线程的每一次写入落在哪？（必须 per-index）
- [ ] 主线程在 `Parallel.For` 返回前是否阻塞？（是 → 批量期间不可能与游戏模拟并发）
- [ ] `List<T>`/`Dictionary` 是否只在主线程收割段被写？
- [ ] 闭包捕获的变量是否全部有效只读？（`Parallel.For(from, end, i => ...)` 里的局部变量）

## 7. 数值/顺序等价性自查

- 浮点打分：并行只做"算"，比较在主线程按原下标序做 → 非结合性无影响；
- `continue`（跳过低分候选）改写成"返回 0 分"时，论证 `0 > best(≥0)` 恒假 ⇒ 等价；
- 枚举游标三阶段（质心圈→网格→矿点驱动）在批化后**顺序不变**，只是按请求粒度切批；
- IL/回归验证：`dump2.ps1` 转 DLL，grep `Parallel::For`、降级分支、串行重跑调用都在；游戏内对比并行前后日志（矿点总数/摆放数/覆盖数三件套应逐位相同）。

## 8. 已知边界（本项目的取舍）

- 批大小 512（枚举）/ 256 阈值（打分）：太小调度开销占比高，太大帧内延迟抖动；小规模（<256 候选）直接串行（`end - _scanIdx >= 256` 才并行）；
- `Parallel.For` 的 lambda 闭包捕获 `jitter`/`from` 等局部变量是安全的（只读捕获）；
- 每迭代 `try/catch` 会禁用少量 CLR 优化，但换来的降级确定性值得；
- 不要在 `Parallel.For` 里碰 `UnityMainThreadDispatcher` 之类的排队回主线程库——本模式的收割段就是主线程，不需要。

## 9. 三句话总结

1. **只并行纯数学，物理查询带降级，Unity API 一律主线程**；
2. **批量 + per-index 缓冲 + 主线程按序收割** = 无锁且与串行逐位等价；
3. **三层降级（开关→整批重跑→物理永久降级）** 保证只慢不崩，日志验证前后结果一致。
