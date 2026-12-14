# DSP 模组「独立版合并进工具箱」经验（以自动航路为例）

> 适用：把一个已独立发布的 BepInEx 模组（如 DSPAutoRoute）合并成妙妙工具箱的一个页签/功能，
> 去掉它自带的快捷键与浮窗，统一工具箱风格，并保证联机/单机行为与原版一致。
> 本文沉淀 4.3.9 → 4.4.0 这一轮合并 + 修 bug + 打包 + 文档的完整做法与踩坑。

## 一、合并的总体原则

1. **逻辑原样搬，UI 全部重做。** 独立版的算法（Reconcile、Harmony 补丁、配置语义）是验证过的，
   直接搬进工具箱的 `src/<Feature>/` 子目录；独立版的浮窗（RouteUi）、热键解析（Plugin.HandleHotkey）、
   自带 UguiKit 拷贝**全部丢弃**，改用工具箱的 `UguiKit` + 页签容器 + `UgHeader/UgToggleRow` 等行级原语。
2. **配置并入主 cfg，不另开文件。** 用 `XxxFeature.Init(ConfigFile cfg)` 把键 Bind 进工具箱主
   `DSPBlueprintOffset.cfg`（节名「中文/English」双语），在 `BlueprintOffsetPlugin.Awake` 的合并 try 块里
   按序调用。**不要**写进 TropicBeltSpacing 的 ModConfig（那是另一个子插件的独立 cfg）。
3. **主线程写、逻辑线程读镜像。** 配置值在主线程改，逻辑线程（GameTick 后缀）只读静态镜像字段
   （`AutoRouteLogic.AutoEnabled / IgnoreCollectors`、`AutoRoutePatches.DispatchMult`），
   由 `SyncMirrors()` 推送。避免跨线程读 ConfigEntry。
4. **让位独立版。** 若 `Chainloader.PluginInfos` 里检测到独立版 GUID（`com.miao.dspautoroute`），
   本页签退化为只读展示、不挂补丁，避免两份逻辑各自增删同一批航路打架。
5. **csproj 不用改。** 工程是 `<EnableDefaultCompileItems>false</EnableDefaultCompileItems>` +
   `<Compile Include="src\**\*.cs" />`，新建 `src/AutoRoute/*.cs` 自动参与编译。LangVersion 7.3，禁用 C#8+ 语法。

## 二、页签接入的改动清单（UGUI + IMGUI 双渲染层）

新增页签索引（自动航路 = 4；0 偏移 / 1 戴森球 / 2 快捷键 / 3 农场 / 4 航路）。**每一处都要同步改**，漏一处就白屏/错页：

- `EnsureUguiMain`：页签胶囊行（两行布局：第 1 行 4 个、第 2 行「快捷键和功能开关」）、
  容器构建 `BuildUgTabX`、销毁旧容器列表、`_ugTabXBg` 染色字段、高度三元链 `wantH` 基数。
- `UguiTickMain`：`SetOn` 可见性、染色、`wantH` 计算、`_ugSyncPending` 写回、异常兜底清空字段。
- IMGUI `DrawWindow`：页签按钮行 + `else if (_uiTab == 4)` 分支（**必须插在戴森球 `else` 之前**）。
- 命名遗留坑：`_ugTab1` 实际承载「快捷键页」，`_ugTab1Bg` 从未赋值、`_ugTab2Bg` 才是快捷键胶囊——
  染色逻辑要用对字段，否则该页永不染绿。

## 三、本轮修的真 bug：开关点了「没反应」

**现象**：点「忽略气态采集站」开关，航路毫无变化。
**根因**：`SetIgnoreCollectors()` 只写配置 + 更新镜像，真正的 `Reconcile()` 要等
`GalacticTransport.GameTick` 后缀里**每 1800 tick（30s）**的自动周期；而「自动配发」默认关，
周期根本不来 → 玩家以为开关失效。
**修法**：开关 setter 末尾直接 `AutoRouteLogic.RequestManual()`，置 `_manualFlag`，
同帧 GameTick 后缀立刻跑一轮。`SetAuto(true)` 同理（打开即先跑一轮）。
**可观测性**：加 `PassSerial`（每次配发/恢复 +1）并透到测试钩子 `ArStatus`，
以后「点了没反应」能立刻查到有没有真跑过一轮。仿真断言 `passSerial 4→5→6`、`+11/−11`。

> 教训：**「改配置」和「生效」是两件事。** 任何开关/按钮，若生效依赖周期任务，
> 必须在 setter 里主动触发一次即时执行，否则默认关闭的周期会让用户永远等不到。

## 四、仿真验收方法论（headless A/B）

- 脚本 `FangZhenqi\exam-autoroute-merge.ps1`：备份存档三件套 → 部署 dist dll 到 profile →
  junction 把游戏 BepInEx 指向 profile → `-batchmode` 启动 → 等 `ready.json` 握手 + 存档载入 →
  经命令通道 JSON 调 `AutoRouteTestHook` 各方法断言 → finally 还原存档/junction/独立版。
- **存档载入判定坑**：第一个 `Loading total time` 是菜单预加载，真实继续存档在
  `OnContinueButtonClick` 之后。必须轮询钩子（如 `ArStatus.ready` / `OilWhereAmI.factoryLoaded`）确认，
  不能只看日志关键字。
- 断言要覆盖：默认值、Reconcile 跑通、倍率探针（mult3 时 p1@10 关 / p1@30 开）、开关即时 pass、
  页签构建（行数/高度/窗口不出屏）、按钮点击、恢复默认清场、清场回基线、`errors=0`。
- 本轮 36/36 PASS（lantu 真存档，124 条航路全列出、pageH 848、windowPx 806.7/1440）。

## 五、README 与发布规范

- **双语逐条对应**：中文「最近更新 / 所有功能 / 功能逐条说明」与英文 Recent updates / All features /
  Features one by one 一一镜像。新增功能要**两边都补**（本轮英文 All features 曾漏第 29 项）。
- **更新条目不带版本号**：用户要求「最近更新」去掉 `4.3.x` 前缀，只留功能描述。
- **图片一律绝对 URL**：`https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/<name>.png`。
  相对路径 `images/...` 在 GitHub 网页能显示，但 **Thunderstore 抓 README 会 404**。本轮揪出
  `feature-26-mode-select.png` 一处漏网相对路径并修正；最终 38/38 全绝对。
- **配置文件真实节名不翻译**：英文段里 `DSPBlueprintOffset.cfg` 的「自动航路/AutoRoute」是真实键名，保留中文。
- **术语对齐游戏官方英文**：轨道采集站 = Orbital Collector；「一键回官方」译 Restore vanilla 比直译更地道。

## 六、打包流水线（版本号单一来源）

- `manifest.json` 的 `version_number` 是**唯一版本源**；`build.ps1` 读它生成
  `dist/AssemblyVersion.g.cs`（AssemblyVersion/FileVersion/InformationalVersion），UI 标题读程序集版本自动同步。
- 升版本只改 manifest 一处（4.3.9 → 4.4.0），跑 `build.ps1` 即得 `dist/DSPMiaoToolbox-4.4.0.zip`
  （内含 `BepInEx/plugins/DSPMiaoToolbox/{dll,manifest.json,README.md,icon.png,LICENSE,...}`）。
- **改 README 后要重打包**，否则包内 README 仍是旧文本（Thunderstore 展示用包内 README）。
- 脚本编码坑：含中文注释的 `.ps1` 必须存 **UTF-8 带 BOM**，否则 Windows PowerShell 5.1 按 GBK 读会解析报错
  （`Unexpected token ')'`）。用 `[System.IO.File]::WriteAllText($f,$txt,(New-Object System.Text.UTF8Encoding $true))` 补 BOM。

## 七、检查清单（合并新功能时逐项过）

- [ ] 逻辑搬进 `src/<Feature>/`，丢弃独立浮窗/热键/UguiKit 拷贝
- [ ] `Init(ConfigFile)` 并入主 cfg，Awake try 块按序调用
- [ ] 主线程写 / 逻辑线程读镜像，`SyncMirrors()` 推送
- [ ] 独立版 GUID 让位检测
- [ ] UGUI + IMGUI 双渲染层页签全链路（胶囊/容器/染色/高度/销毁/分支）
- [ ] 开关/按钮 setter 主动触发即时执行（别只改配置）
- [ ] 加可观测计数（PassSerial 类）透到测试钩子
- [ ] headless 仿真多轮验收，存档载入用钩子确认而非日志关键字
- [ ] README 双语逐条 + 更新条目去版本号 + 图片全绝对 URL
- [ ] manifest 升版本 → build.ps1 → 重打包（包内 README 同步）
- [ ] 中文 .ps1 存 UTF-8 BOM