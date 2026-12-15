# DSP 模组「循环迭代调试」经验：射线接收站闪烁三轮破案（4.6.0）

> 适用：模组行为「看起来不对但说不清哪不对」的疑难 bug——用户只给一句「还是闪烁」，
> 没有复现步骤、没有日志。本文沉淀「进仿真器 → 实时取数 → 定位 → 修 → 再测」的循环方法论，
> 以及本轮抓到的三个具体教训（struct 补丁 `ref`、Postfix 时序、拷贝假象）。
> 配套代码：`src/GammaAngleRateFeature.cs`、`src/GammaRateTestHook.cs`、
> `FangZhenqi\exam-gammaflicker.ps1`。

---

## ⛔ 红线（先说最重要的）

**不要往游戏主文件夹里塞新的文件。**

- 游戏目录（`E:\SteamLibrary\...\Dyson Sphere Program\`）和 r2modman profile 之外的一切
  临时脚本、数据、探针输出，一律放工作区（`G:\deepseekwork\FangZhenqi\`）。
- 模组部署只经 **BepInEx 插件目录**（`plugins\Unknown-DSPMiaoToolbox\...`，这是模组该在的地方，
  由部署脚本覆盖更新，不算「塞文件」）；命令通道、报告、截图都走自己的目录。
- **就算临时真的需要在别处落一个文件（比如让游戏读的配置/转储），用完必须立刻删掉**，
  不留尸体。每次收尾自查一遍：游戏主文件夹里有没有本轮新增的东西，有就清掉。
- 保持游戏主文件夹干净 = 升级游戏 / 验证问题 / 换机器时零污染，也不会出现
  「某个行为是被一个忘了删的临时文件改变」这种幽灵 bug。

---

## 一、方法论：循环迭代，不要一次猜对

用户报「问题依旧」时最容易犯的错是**再猜一个理论直接改**。本轮的正确姿势是用户口述的方法：

```
进仿真器 → 选择继续（用户刚退出的那个存档） → 实时取数 → 看哪里不对 → 修 → 再进仿真器测 → 循环，直到好
```

本轮实际跑了三轮，每轮都推翻/深化了上一轮的认知：

| 轮次 | 采集到的事实 | 结论 | 结果 |
|---|---|---|---|
| 1 | CSV：k1 的 stg 每 tick 平滑、k30 的 stg 冻结成台阶 | 外推基线被污染、slope=0 | 修了，但「问题依旧」 |
| 2 | 双相探针时间线：cap 深锯齿（写满→连乘衰减到 0），且发电相探针 G 行**完全缺失** | 有未知写入者/探针没挂 | 发现补丁没挂载 + 起疑 |
| 3 | R 行 cap 读的是衰减值而非外推写的满值 | **struct 拷贝——外推根本没写回真池** | 真根因，修复闭环 |

**经验**：
1. **第一轮修的往往不是根因**。「修完用户说还有」≠ 用户环境问题，而是你的观察手段还没穿透到
   出问题的那一层数据。继续加深探针，而不是换一个理论再赌。
2. **每次升级观察手段，而不是先升级修复手段**。从「读单个字段」→「双相交错时间线」→
   「读真池 vs 读拷贝的对照」，观察每升一级，事实就多一层。
3. **「看起来平滑」可能是假象**（见第三节）——采样的数据源必须证明它就是消费方读的数据。
4. **迭代终点要有客观判据**：k30 的每 tick 时间线与 k1（原版）**逐 tick 一致** + 功能回归
   6/6 全过，才算闭环。不达就再来一轮。

---

## 二、具体教训一：struct 补丁的 `__instance` 必须声明 `ref`

`PowerGeneratorComponent` 是 **struct**。Harmony 对值类型的 `__instance` 默认传**栈上拷贝**：

```csharp
static bool Prefix(PowerGeneratorComponent __instance, ...)   // ❌ 拷贝，写啥都不落池
static bool Prefix(ref PowerGeneratorComponent __instance, ...) // ✅ 直指 genPool[i] 原地
```

- Prefix 里外推写的 `currentStrength / capacityCurrentTick` 落在拷贝上，**游戏数据池毫无变化**；
  渲染读的是真池 → 闪烁照旧，而补丁自己的统计/返回值却一切正常——极具迷惑性。
- **何时暴露**：只有当「补丁写回字段」且「原方法被跳过」时才出事。只读不写、或从不跳过原方法的
  补丁（返回值经 `ref __result` 传回）感觉不到差别——所以这个坑能潜伏很久。
- **规避**：给 struct 实例方法打补丁，凡是要写字段，Prefix/Postfix 签名一律 `ref`；
  测试钩子采样也走 `ref`（否则采到拷贝，见下）。

## 三、具体教训二：拷贝假象——你采到的数据未必是消费方读的

第 1 轮 CSV 里 stg「平滑爬升」曾让我以为外推生效。真相：采样探针的 `__instance` 也是拷贝，
读到的是**补丁自己写在拷贝里的值**——自我印证的假象。而渲染层读真池（冻结+锯齿），两个世界各演各的。

- **验证数据源**：问一句「这个字段是谁在哪一行消费的」（本轮：`entityAnimPool.power = cap / genEnergyPerTick`，
  PowerSystem 发电相之后）——把探针挪到消费点附近，或双相交错采样对账。
- **双相探针时间线**是本轮的关键武器：请求相 `EnergyCap_Gamma_Req`（写满）与发电相
  `EnergyCap_Gamma`（×response 衰减）各挂一个 Postfix 记录，交错后每 tick 的
  「谁写了什么、response 多少」一目了然。锯齿（写满一次→连乘到 0）与正常（每 tick 写满→×response 稳态）
  的差异肉眼可辨。**给写入者双方都装探针，比盯一个字段强得多。**

## 四、具体教训三：Postfix 时序——跳过原方法的调用也会进 Postfix

Harmony 的 Postfix 在 Prefix 返回 false（跳过原方法）时**照样执行**。外推 tick 若在 Postfix 里
无条件 `Store(基线)`，等于把外推值自己存成新基线 → `slope=(外推-外推)/1=0` → 外推冻结。

- **规避**：`[ThreadStatic] static bool _ranOriginal`，Prefix 走原方法的分支置 true，
  Postfix 仅 `_ranOriginal` 时记基线。
- **同族注意**：Postfix/Transpiler 里区分「原方法真跑了吗」要用显式标志，不能假设。

## 五、小坑清单（本轮顺带）

1. **探针补丁类写好了不等于挂上了**——工具箱是逐类 `_harmony.PatchAll(typeof(Xxx))` 白名单挂载，
   新增补丁类必须记得加进 `BlueprintOffsetPlugin.cs` 的挂载列表（G 行缺失就是这么发现的）。
2. **PowerShell 脚本含中文必须 UTF-8 带 BOM**，否则 PS 5.1 解析炸（`Unexpected token '}'`）；
   编辑后用 `[System.Management.Automation.Language.Parser]::ParseFile` 校验。
3. **命令通道瞬态丢包要重试 3 次**再判失败。
4. **测试前 `Get-Process DSPGAME` 防双开**；改完代码必须重编译再测（拒绝 stale 结论）。
5. genId 是**各工厂独立编号**——跨工厂定位站要记 `(factoryIndex, genId)` 二元组，单用 genId 会串站。

---

## 六、一句话总结

**用户说「问题依旧」时，升级的是观察而不是猜想：进仿真器、取真实消费方读的数据、给每个写入者装探针，
一轮一轮逼近，直到 k30 与原版逐 tick 一致才收——
并且记住 struct 补丁不写 `ref` 一切写回都是幻觉，Postfix 永远会在跳过原方法时也来敲你的门。**
