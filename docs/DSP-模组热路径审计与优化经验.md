# DSP 模组热路径审计与优化经验（BepInEx / Harmony 模组通用）

> 来源：DSPMiaoToolbox 3.1.1 性能审计轮（三代理并行审计 40 个源文件 → 人工核实 → 9 项实施，编译零错误）。
> 结论先行：**并行化解决"单次批量太大"（n→线程），本篇解决"频率太高"（每帧/每拖拽帧/每次点击，n→1）**。
> 剩余热点几乎全是延迟型：修法 = 缓存 + 脏检查 + 节流 + 预算，收益立竿见影且零风险。
> 姊妹篇：《DSP-模组CPU并行化经验.md》（批量枚举/per-index缓冲/主线程收割/三层降级）、《DSP-模组GPU与多线程复用经验.md》（GPU 路线判定）、《DSP-IMGUI-to-UGUI-经验.md》（UI 迁移）。

---

## 1. 审计方法论：三步找到值得动手的点

### 第一步：grep 特征扫热路径标志

一次扫描（ripgrep，可整目录跑）：

```
Update\(|OnGUI|LateUpdate|每帧|Poll|Physics\.Raycast|Physics\.Overlap|
GetField|GetValue|GetType\(\)|\.Select\(|\.Where\(|\.ToList\(|\.ToArray\(|
string\.Format|CalcSize|new GUIStyle|new GUIContent|new List<|new Vector3\[|
GUIStyle|Event\.current|GUILayout|\.text \+=|ToString\(\)|
Stopwatch|Parallel\.|Thread\(|ThreadPool|Task\.Run|lock \(|节流|并行|线程
```

命中 ≠ 问题，**第二步必须读上下文确认执行频率**。

### 第二步：频率分级（决定优先级与修法）

| 频率 | 例子 | 优先级 |
|---|---|---|
| 每帧常驻 | Update 驱动、UGUI 窗口 Tick、Harmony 每帧 Postfix | 最高，哪怕单次便宜 |
| 功能开启时每帧 | 磁吸预览、拖拽蓝图、拆除模式、扫描窗口开着 | 高（持续拖拽 = 连续每帧） |
| 每次交互 | 点击全选拿取、开关窗口 | 中（卡顿感明显才值得） |
| 一次性 | 初始化、开模组加载 | 不值得动 |

最常见的误判：把"点击时 10–30ms"当成每帧问题大动干戈，或把真正的每帧分配当成"反正有去抖"放过。

### 第三步：按缩放维度分类修法

| 类型 | 症状 | 修法 | 出处模式 |
|---|---|---|---|
| **n→1（缩 n）** | 每帧重复做"上次结果还成立"的事 | 缓存 + 失效信号 | 模式 1 |
| **值不变也产生代价** | 等值写仍触发重建/重排 | 脏检查 | 模式 2 |
| **去抖挡不住上游** | SetText 去抖了，但字符串每帧照建 | 节流上游 | 模式 3 |
| **批×耗时矛盾** | 固定批整批跑完才掐表 | 自适应批 | 模式 4 |
| **每帧分配** | 闭包/委托/字符串/装箱 | 消除分配 | 模式 5、6 |
| **跳过不计费** | continue 绕过预算检查 | 跳过也查预算 | 模式 7 |
| **校验在内层** | 每个(物品×来源)对重查分支 | 双遍式 | 模式 8 |

**GPU 判定**（详见姊妹篇 + 本轮决策记录 §5）：本轮 40 文件审计结论为"无现实 GPU 收益点"——这本身是有价值产出，判定依据见 §5。

---

## 2. 八个实战验证的修复模式

### 模式 1：热路径缓存 + 游标失效信号（最大收益项）

**场景**：磁吸每拖拽帧全量扫 entityPool（BPColliderSnapPlugin）。
**做法**：缓存候选下标列表；以下任一变化才重建：
- 工厂/池引用变了
- **池游标变了**——游戏池自带 `beltCursor` / `entityRecycleCursor` / `inserterCursor`（还有要反射拿的 `entityRecycleCursor`），这是现成的失效信号，只读缓存可以放心信
- 搜索锚点位移超过容忍半径（本轮：`max(2m, 拒绝圈×25%)`，拒绝圈变大也算失效）
- 上次在缓存圈边界撞到过障碍（说明圈外可能有新候选）

**正确性铁律（比性能更重要）**：
- 缓存只做**预筛**，消费端必须复验关键条件（本轮：爪循环内仍复验 `ins.id == 0 || ins.insertTarget != beltEntity` → continue）；
- 失效模式设计成"**最坏漏一次、绝不拿错**"：过期缓存最坏漏一条边到下次重建，不会拿错网络；
- 反射不可用 / 游标读取失败 → **回退旧的全量路径**（`cursor = int.MinValue` 且单独处理，注意 `MinValue == MinValue` 恒等的回退漏洞）。

### 模式 2：UGUI 等值写脏检查

**场景**：拆除模式下每帧无条件写 5 个 RectTransform 属性。
**关键认知**：**等值写也触发网格重建**（Unity 层不做值比较），所以"反正值没变"不成立。
**做法**：缓存 `anchorMin/anchorMax/pivot/sizeDelta/anchoredPosition` 五件套，逐个比较，全等才跳过；控件重建 / Reset 路径必须把缓存标志清掉（漏清 = 永远不再更新，这种 bug 很隐蔽）。
**不用修的反例**：`Toggle.isOn = x`（等值时 setter 内部 `SetPropertyUtility` 早退）——引擎已带脏检查的直接写即可。

### 模式 3：动态文本节流（去抖挡不住上游分配）

**场景**：UGUI 窗口每帧 ×19 行 `GetText()` 构建字符串（BlueprintOffsetPlugin）；
悬停带信息行每帧拼接（BeltHoverBuild）；摆放状态行每帧拼接（GiantMinerPlacer）。
**关键认知**：`SetText` 有去抖（值没变不写）**挡不住上游字符串每帧照建照丢**——GC 压力在构建侧。
**做法**：`unscaledTime` 节流，到期才调上游构建 + SetText：

| 常数 | 用途 |
|---|---|
| 0.5s | 常态文本（对齐项目 IMGUI 路径既有节流） |
| 0.25s | 进度/状态行（保持"活着"的观感） |

**交互即时性**：状态切换（进入/退出按键绑定、任务开始/结束）当帧强制刷新一次（`nextAt = now`），用户不会感到迟钝。
**顺手项**：`_job == null` 时写 `string.Empty`（零分配常量），别写 `""`（每次新对象…实际 `""` 是驻留的，但 `string.Empty` 语义更明确）。

### 模式 4：自适应批大小（固定批的时间预算矛盾）

**场景**：大矿机摆放固定批 512，密地形单批 512×36 射线远超预算，而掐表在整批之后——白跑。
**做法**（可直接抄的参数）：起始批 64；每批前记 `ElapsedMilliseconds`，批后：
- 批耗时 ≥ 6ms → `_batch = max(32, _batch * 3 / 8)`（收缩）
- 批耗时 ≤ 1ms → `_batch = min(上限512, _batch * 2)`（放大）

掐表位置必须在**批间**（游标跨批可续，下一批从断点继续，一帧少跑几批而已）。
**边界**：只对"单批耗时方差大"的批做（枚举+物理查询）；纯数组数学批（打分）方差小，不值得。
**配套**：与并行化姊妹篇的"整帧预算 + 外层预算"叠加时，注意外层预算（12ms）> 内层批预算（10ms），别让两层预算打架。

### 模式 5：每帧闭包消除 + 告警限频

**场景**：Harmony 每帧 Postfix 里 `Safe(() => ...)` 包装——每帧分配委托 + 闭包捕获。
**做法**：每帧路径内联 try/catch（捕获体直接写逻辑）；错误上报加限频（首报 + 5s 冷却 + 累计计数），**Warn 消息的字符串构造本身也很贵**，限频省的不只是日志量。非每帧路径（如 OnClose）保留 Safe 包装无妨。

### 模式 6：反射 → 编译委托

**场景**：万级循环逐次 `FieldInfo.GetValue` 装箱（UxPlanetWipe 读 pathPool 每项的 buffer 长度）。
**做法**：

```csharp
static readonly Func<CargoPath, int> GetPathBufferLength = BuildGetter(); // Expression.Field(p, fi).Compile()
// 调用点：int len = GetPathBufferLength != null ? GetPathBufferLength(path) : buffer.Length;
```

构建失败返回 null → 调用点走兜底值，永不崩。**适用判据**：循环次数 ≥ 千级才值得；个位数调用点直接 GetValue 即可。C# 7.3 / .NET Framework 4.x 下 `Expression.Compile` 可用。

### 模式 7：预算泵的"跳过"也要计费

**场景**：分帧泵里两条 `continue` 路径（空位 / 阶段不符）不计入预算检查——数据集中在池尾部/阶段切换时，单帧整遍扫池（超大基地明显卡顿）。
**做法**：

```csharp
int skips = 0;                       // 每帧开头
// 每条 continue 前：
if (SkipBudgetExceeded(++skips, startTicks, budgetTicks)) break;   // 跳过下帧续扫
continue;
// helper: (skips & 255) == 0 && (Stopwatch.GetTimestamp() - start) >= budgetTicks
```

`& 255` 掩码把 `GetTimestamp` 降到每 256 次跳过查一次。**通用教训**：预算检查必须覆盖**所有**提前退出路径，continue/break/goto 都算。

### 模式 8：双遍式求和（校验出内层）

**场景**：收藏夹统计，每个(物品×工厂)对都重查 `fs null / productIndices null / productPool null / 越界` 四分支。
**做法**：第一遍只遍历"来源"（工厂），把通过校验的收进复用 `List`（`Clear()` 复用，不新建）；第二遍物品×已校验来源，内层只剩 `productIndices[id] → slot → 求和`。
**通用化**：任何"来源校验贵、来源少、条目多"的求和/聚合都适用；暂存集合用 `static + Clear()` 复用（模式 1 同款）。

---

## 3. "看似要修、核实后不用修"清单（先核实再动手）

本轮审计的 10 项低优先级里 3 项属于此类——**实施前逐条读代码核实，审计报告不是施工令**：

| 审计怀疑 | 核实结果 | 教训 |
|---|---|---|
| OnGUI 缺静态门 | 四个窗口首二行已有 `!_windowOpen → return`，这本身就是最廉价的门 | "每帧调用"≠"每帧干活"，先看第一行守卫 |
| 某处 float[] 每帧分配 | 已是 grow-only 静态缓冲，注释写明缘由 | 项目里搜 `_Buf`/`复用`/`grow` 注释；改前确认不是重复劳动 |
| Toggle SetIsOn 每帧×20 要节流 | `Toggle.isOn` setter 对等值早退（引擎内建） | 先查引擎内建脏检查，别给引擎已做的事再包一层 |

反面警惕：**引擎内建去抖 ≠ 上游免费**（模式 3 的教训）——去抖挡得住"写"，挡不住"建"。

---

## 4. 可直接抄的参数与常数

| 参数 | 值 | 出处 |
|---|---|---|
| 常态文本节流 | 0.5s（unscaledTime） | 对齐项目 IMGUI 既有节流 |
| 进度/状态节流 | 0.25s | GiantMinerPlacer 状态行 |
| 告警限频 | 5s 首报 + 计数 | FdPatches |
| 自适应批：起始/下限/上限 | 64 / 32 / 512 | GiantMinerPlacementJob |
| 自适应批：收缩/放大阈值 | 批 ≥6ms ×3/8；批 ≤1ms ×2 | 同上 |
| 预算检查掩码 | `(skips & 255) == 0` | FilterWindow |
| 缓存锚点容忍半径 | `max(2m, 拒绝圈×25%)` | BPColliderSnap |
| 并行触发门槛（沿用姊妹篇） | 单帧热点 >50ms 且循环体无非物理 Unity API | CPU 并行化经验 §1 |
| 分帧泵预算（沿用） | 6ms 片内 / 45ms 帧内 | FilterWindow 既有 |

---

## 5. GPU 决策记录（为什么本轮 0 个 GPU 点）

判定三条，逐条过、全不过就不做（记录在案避免未来重复探索）：

1. **UI 是否已 UGUI 合批？** 本项目 UI 已全量迁 UGUI（姊妹篇），静止近零 CPU，同图集自动合批 → 无 GPU 工作可加。
2. **是否有逐帧自绘世界空间标记？** 无（本项目标记都走游戏自带 signPool）→ `Graphics.DrawMeshInstancedIndirect` 无用武之地。
3. **compute shader 的数据在托管 CPU 数组吗？** 是（entityPool/beltPool 全是托管数组）→ 上传/回读拷贝吞掉全部收益，负优化。

**推论**：模组侧 GPU 的现实入口只有两个——UI 合批（已做）与逐帧自绘标记（有这个需求再做）。审计结论"无 GPU 收益点"是正常且有价值的结果。

---

## 6. 流程复用：怎么组织一次性能轮

1. **并行审计**：按文件聚类分 3 个代理（UI 大文件 / 功能集群 / 杂项+核心入口），统一返回格式——`[文件:行] 触发条件+频率 → 机制 → 做法 → 收益分级`，并单列"已优化勿动"防止重复推荐；
2. **人工核实 top 发现**（读代码确认频率与行号）再排实施顺序：每帧常驻 > 功能期每帧 > 每次交互 > 风格项；
3. **实施纪律**：每个模式改动带"为什么"注释（下轮审计者直接看到先例）；正确性设计写"最坏漏一次、绝不拿错"级别的兜底；
4. **编译验证**：`build.ps1`（Roslyn，`-langversion:7.3 -optimize+`，引用本机游戏 Managed + BepInEx core）；**警告要区分存量与新增**（对行号：新增警告落在本次编辑区内才是本次引入）；
5. **实测场景清单**随报告交付（让用户知道改了什么该在哪试）。

**语言版本约束提醒**：C# 7.3 / .NET Framework 4.x——可用 `Expression.Compile`、`Parallel.For`、`Stopwatch`；不可用 `readonly record struct`、`nint`、集合表达式等。

---

## 7. 优化前五问（速查）

1. 这段代码**多久跑一次**？（每帧 / 功能期每帧 / 交互 / 一次性——不确定就先加 Stopwatch 量）
2. 重复做的计算，**上次结果现在还成立吗**？成立的话，靠什么信号知道它失效了？（优先用池游标）
3. 代价在**写**还是**建**？（值没变也写 → 脏检查；值变了才建 → 节流上游）
4. 引擎/框架**是不是已经做了**？（Toggle.isOn 早退、SetText 去抖——但注意去抖挡不住上游分配）
5. 批量>50ms 且无 Unity API 才考虑并行（→ CPU 并行化经验）；GPU 三条判定全过才考虑 GPU（§5）。
