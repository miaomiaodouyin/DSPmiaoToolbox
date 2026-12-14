# Tasks: fix-orbit-calc-period-windows

## 1. 离线仿真先行（负对照证明 bug + 修复判据）

- [ ] 1.1 扩展 `repro-ejector\Program.cs`：最小 PredictUPose 模型（圆轨道+obliquity+匀速自转），实现现行窗口（单公转/单自转）与联合周期（JointPeriod）两种采样，三类行星 r=1 / r=12 / r=3.17。
- [ ] 1.2 跑判据 A/B/C/D（覆盖性、相位无关、旧实现负对照、锁定不退化），结果落盘 `repro-ejector\result.txt`；C 项必须先失败（证明 bug 存在），修复后全绿。
- [ ] 1.3 `repro-orbit\repro.cs` 同法跑 gamma 强度均值对照。

## 2. 联合周期核心

- [ ] 2.1 `src\Orbit\OrbitMath.cs` 新增 `public static double JointPeriod(double pOrb, double pRot)`（兜底清洗 → 锁定短路 → 连分数 LCM(b≤64, 容差1e-3) → 会合周期钳制 64·max）。
- [ ] 2.2 `src\Orbit\ScanSamples.cs`：`SampleCache.Get` 删除 `rotationWindow` 参数，内部 `cadence = OrbitMath.JointPeriod(...)`；缓存键加 `_cadence`（|ΔT|<1s 才复用）；`Build` 收敛为唯一窗口入口 `windowPeriod`，删除内部二次兜底。

## 3. 调用点与文案

- [ ] 3.1 `src\Orbit\OrbitCalcUI.cs:381`（CalcGamma）、`:400`（CalcEjector）、`:465`（StartRankPlanet）改用新 Get 签名；grep 确认无其它 Get/Build 调用点残留。
- [ ] 3.2 `GammaScanner.FinishScan`：删除单日窗口解释分支（spinPerYear≥1.5 段改写为全周期口径），保留 spinPerYear 与季节偏差说明。
- [ ] 3.3 `EjectorScanner.FinishScan`："公转时间/全年 720 时刻"改"联合周期/全周期 720 时刻"（中英双语 L10n 同步）。

## 4. 验证与交付

- [ ] 4.1 `build.ps1` 编译零警告（红线 14.h）；改中文注释的 .ps1 若有改动确认 BOM（模组工具说明）。
- [ ] 4.2 离线判据 A–D 全部复跑通过，把最终数字写进交付说明（红线 4：可机器验证判据）。
- [ ] 4.3 版本 bump：manifest.json + [BepInPlugin]（单一真源，红线 7）；README 功能说明与截图口径更新。
- [ ] 4.4 打包 `dist\DSPMiaoToolbox-<new>.zip`；给出 r2modman(lantu) 最短游戏内验证路径：同一弹射器点位在窗口起点平移前后（游戏内等待 > 半个自转周期）两次点"计算"，窗口占比差 ≤ 0.5%。
- [ ] 4.5 openspec verify：规格逐条核对（窗口公式、缓存键、文案口径、性能预算不变）。
