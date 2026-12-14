# Proposal: fix-orbit-calc-period-windows

## Why

用户报告：模组的**自动射线角度计算器**与**弹射器轨道计算器**没有按照行星具体的**公转周期**和**自转周期**计算结果。

代码取证（证据 = 源码逐行）：

1. **射线角度计算器**（`src\Orbit\OrbitCalcUI.cs:381` CalcGamma、`:465` 星系评分）：m19886 把采样窗口改成 `rotationWindow: true`，720 个时刻只铺满**单个自转周期**（"当前季节单日平均"）。公转周期完全不进窗口——结果只反映 t0 时刻的瞬时季节姿态，不同公转阶段计算结果会漂移，且解释文案承认"半年后最优半球对调"。
2. **弹射器轨道计算器**（`OrbitCalcUI.cs:400`、`src\Orbit\ScanSamples.cs:57-58`）：采样窗口只用 `orbitalPeriod`。但弹射器发射窗口同时依赖行星**自转姿态**（`EjectorElevSin` 用 `rot[i]` 把目标方向折到站点天顶）。行星联合状态（公转位置 × 自转姿态）的真实重复周期是**公转周期与自转周期的最小公共周期**；当两周期不可通约（非潮汐锁定且比值非整数）时，只采一个公转周期 = 只采到联合环面上的一个低维切片，评分依赖任意的采样起点 t0 相位——慢自转行星上"同一位置不同时刻点计算"会给出明显不同的窗口占比。

用户诉求：两个计算器的结果必须由该行星**真实的** `orbitalPeriod` + `rotationPeriod` 联合推导，不依赖"当前季节/当前相位"的偶然值。

## What Changes

- `ScanSamples` 采样窗口改为**联合周期**：由 `orbitalPeriod` 与 `rotationPeriod` 计算最小公共周期（近似 LCM，连分数逼近比值）；不可通约时用**会合周期**（synodic，`P_orb·P_rot/|P_orb−P_rot|`）兜底，保证 720 个时刻覆盖联合状态环面的全部相位。
- 射线角度计算器（CalcGamma + 星系评分 gamma 模式）与弹射器轨道计算器（CalcEjector + 星系评分 ejector 模式）统一改用联合周期窗口，删除 m19886 的"单日窗口"分支。
- 潮汐锁定（rotationPeriod ≈ orbitalPeriod）与异常小周期（<1s）保持现有兜底行为。
- 采样点数保持 720 不变（性能红线：单次扫描预算不变；联合周期变长只改采样步长，不改每帧行数）。
- `FinishScan` 的建议文案同步改口径（"全年/全周期平均"），删除"半年后对调"类依赖单日窗口的说明。
- 缓存键（SampleCache）纳入两个周期值，周期不同的行星/状态不串缓存。

## Capability Impact

- 新能力 `orbit-calc`（射线接收器扫描 + 弹射器发射窗口扫描共用的时间采样规格）。现仓库 specs 中尚无对应目录（代码注释引用过 spec 名 gamma-receiver-calc / ejector-launch-window，但未落盘），本次一并建立。
- 不影响：云规划、球生成、蓝图偏移等其它页签。

## Assumptions

- `PlanetData.PredictUPose(t)` 接受绝对游戏时间并含自转（历史 IL 取证已确认，`ScanSamples.cs` 头注释）。
- 离线验证用 `repro-ejector` / `repro-orbit` 工程扩展一个"窗口收敛性"仿真：联合周期窗口的评分应与 4× 联合周期窗口的评分一致（±0.5%），证明覆盖完整。
