# Design: fix-orbit-calc-period-windows

## Context

现状（代码即证据）：

- `src\Orbit\ScanSamples.cs:29` `Build(PlanetData planet, int sampleCount, bool withOcclusion, double periodOverride = 0.0)`：窗口 = `periodOverride>1 ? periodOverride : (orbitalPeriod>1 ? orbitalPeriod : 3600)`，`t = t0 + period·i/sampleCount`。
- `src\Orbit\ScanSamples.cs:104` `SampleCache.Get(..., bool rotationWindow = false)`：rotationWindow=true 时窗口 = rotationPeriod（m19886 单日窗口）。
- 调用点：`OrbitCalcUI.cs:381`（CalcGamma，rotationWindow:true）、`:400`（CalcEjector，默认公转窗口）、`:465`（星系评分，`rotationWindow: _rankGammaMode`）。
- 姿态源：`planet.PredictUPose(t, out pos, out rot)`（含轨道+自转，历史 IL 取证）；`rot` 为世界←本地正向旋转（m18641）。
- 弹射器窗口判定 `EjectorMath.EjectorElevSin`（`OrbitMath.cs:94`）依赖 `rot[i]` → 评分同时受公转位置与自转相位影响。
- 潮汐锁定判定口径：`|rotationPeriod − orbitalPeriod| < 1 && > 1`（`GammaScanner.cs:93-95`、`OrbitCalcUI.cs:275`）——复用同一容差。

## Goals / Non-Goals

**Goals**：窗口 = f(orbitalPeriod, rotationPeriod) 的纯函数；两个计算器 + 星系评分统一；缓存键含周期；离线仿真可证收敛。

**Non-Goals**：不改 720 采样数、不改每帧 4 纬度行的分帧预算、不改窗口判定常量（sin5°/sin60°/遮挡包络）、不建模云层/透镜/距离衰减、不做云规划与球生成。

## Approach

### 1. 联合周期计算（新静态方法，放 `OrbitMath`）

```csharp
/// 联合周期：最小公共周期（近似 LCM），不可通约时退化为会合周期。
public static double JointPeriod(double pOrb, double pRot)
```

算法：
1. 兜底清洗：`pOrb ≤ 1 → 3600`；`pRot ≤ 1 → pOrb`（自转缺失≈不自转时按公转窗口，等同现行行为）。
2. 潮汐锁定短路：`|pOrb − pRot| < 1 → return pOrb`。
3. 连分数逼近比值 `r = max/min`：逐层展开，检查每个收敛子 `a/b`（b ≤ 64）：令 `T = min·a = max·b`，若 `|T/min − a| ≤ 1e-3·a` 且 `|T/max − b| ≤ 1e-3·b` 成立（即 r ≈ a/b 在容差内）→ `return T`。取**第一个**满足者（最小公共周期）。
4. 无收敛子满足 → 会合周期兜底：`S = pOrb·pRot/|pOrb − pRot|`，钳制 `S ≤ 64·max(pOrb, pRot)`；`return S`。

容差与 64 上限的依据：DSP 行星周期为生成期浮点值，同源比值（潮汐锁定、手工调整档位）都在小整数比附近；非整比自然行星（如 r≈3.17）连分数第 2~3 层即失败 → 会合周期，其物理含义恰是"太阳相对地表重复一次"的最短可靠窗口。

### 2. ScanSamples 改造

- `Build` 签名改为 `Build(planet, sampleCount, withOcclusion, double periodOverride = 0.0)` **保持不变**，语义不变（仍是"铺满指定周期"）；变化在调用方不再传 rotationPeriod 单值。
- 新增 `SampleCache.Get(planet, sampleCount, withOcclusion)` —— **删除 `rotationWindow` 参数**；内部 `cadence = OrbitMath.JointPeriod(planet.orbitalPeriod, planet.rotationPeriod)`。
- 缓存键增加 `_cadence` 字段：复用条件加 `Math.Abs(cadence − _cadence) < 1`。
- Build 内部把 `periodOverride` 换成直接传 `cadence`（或由 Get 计算 cadence 后传 Build，Build 不再自己兜底——兜底统一收敛到 JointPeriod，消除两处口径漂移）。取后者：`Build(planet, n, occ, double windowPeriod)`，windowPeriod 由 Get 用 JointPeriod 得出。

### 3. 调用点统一

- `OrbitCalcUI.cs:381`：`SampleCache.Get(planet, OrbitMath.SampleCount, false)`（删除 rotationWindow:true）。
- `OrbitCalcUI.cs:400` / `:465`：同签名随 Get 更新；`_rankGammaMode` 决定扫描器类型，不再决定窗口。

### 4. 文案与解释口径

- `GammaScanner.FinishScan`：删除"本图按单个自转周期（当前季节）计算 / 半年后季节反转"分支（spinPerYear ≥ 1.5 分支），改为"本图按公转×自转最小公共周期平均，已覆盖全部昼夜与季节相位"；保留 spinPerYear 数值展示。
- 潮汐锁定提示、戴森球饱和提示不变。
- `EjectorScanner.FinishScan`："公转时间"措辞改"联合周期（公转×自转最小公共周期）"；"全年 720 时刻"改"全周期 720 时刻"。

### 5. 离线验证（红线 4：修复必须带可机器验证判据）

扩展 `repro-ejector\Program.cs`（纯托管复现，不依赖游戏）：
- 复刻 PredictUPose 的最小模型（圆轨道 + 固定 obliquity + 匀速自转，双精度），枚举三类行星：潮汐锁定 r=1、有理比 r=12、不可通约 r=3.17。
- 判据 A（覆盖性）：窗口 T 的评分 vs 4T 窗口评分，偏差 ≤ 0.5%。
- 判据 B（相位无关）：t0 平移 T/7 后重算，偏差 ≤ 0.5%。
- 判据 C（回归）：现行实现（单自转窗口 / 单公转窗口）在 r=3.17 慢自转场景判据 B 失败 → 证明旧实现确有 bug（负对照）。
- 判据 D（锁定不退化）：r=1 时新旧窗口一致。
- repro-orbit 同理跑 gamma 侧强度均值（强度公式照 GammaScanner.SamplePoint）。

### 6. 编译与交付

- `build.ps1`（dotnet-sdk-8 优先）零警告（红线 14.h：CS 警告清零）。
- 版本号：manifest.json / [BepInPlugin] / README 同步 bump（单一真源，红线 7）；新 patch 版本。
- 打包 dist zip；给出 r2modman(lantu) 最短游戏内验证路径（红线 12）。

## Risks / Trade-offs

- **联合周期可能很长**（如 r=3.17 → S ≈ 1.46·P_orb·… 视具体值），窗口变长不增加计算量（720 点不变），只让采样更稀疏；稀疏对平滑评分（强度均值）影响小，对 0/1 窗口（弹射器）影响可控——判据 A 用 4T 对照量化。
- **m19886 的动机（快自转行星全 50%）**：联合窗口对快自转行星确实会回到近 50% 均值——这正是"按真实周期算"的物理正确结果；纬度梯度信息改由建议文案解释季节偏差，且最优带差异仍保留（季节覆盖不再只取当前季节）。此回退是有意的，规格已写明。
- **缓存字段变更**：SampleCache 为私有静态，无外部消费者，兼容风险为零（grep 确认唯一调用点在 OrbitCalcUI）。

## Migration

无存档/配置迁移；纯计算路径替换。
