# 妙妙工具箱（DSPMiaoToolbox）

戴森球计划（Dyson Sphere Program）多功能工具箱 · Requires BepInEx 5.4.17

<details>
<summary><b>🌐 中文</b>（点此展开 ）</summary>

## 中文

### 写在前面

你好呀，我是妙妙在路上（抖音@妙妙在路上），一个沉迷极限密铺蓝图的 DSP 玩家。

这个工具箱最早没啥远大理想：几个小模组功能重复、配置东一块西一块，索性合并成一个 DLL 好管理。后来玩的时候"这里要是能顺手一点就好了"的念头越来越多，就干脆一个个写进去，攒成了现在这个大礼包——传送带间距、蓝图工具箱、拖拽对齐、回归线自由摆放、悬停坐标、无碰撞摆放、隐藏建筑、指北针、统计悬浮、传送带定高、悬浮传送带、建造秒完成、建造师模式、传送带切割、一键填埋矿脉、分拣器伸入、星球透视、地下建筑清理、批量拿取传送带货物、大矿机全球摆放，全在这一个包里。

如果它对你的蓝图创作有帮助，欢迎来抖音给我点个关注！❤❤❤❤❤
有些思路参考了 Soar、莳槡_makuwa 的模组，其中「建造秒完成」与「初始化本行星/批量拆除」的实现改写自 Soar（soarqin）的 DSP_Mods 代码（MIT，详见 THIRD-PARTY-NOTICES），向各位尊贵的大佬致谢！
界面跟随游戏语言自动切换中英文，需要 BepInEx 5.4.17。

所有功能的开关和快捷键都集中在游戏内的「妙妙蓝图工具箱」窗口（Alt+5）里改，改完立即生效并写回各自的 cfg，不用退出游戏。UI 里有些按钮标了颜色，机械化走线的时候不至于点错功能 ：）

---

### 最近更新
- **修复建成后模型穿模 + 电网全局最少配电站重构（4.4.9）**：有玩家反馈摆完建成后出现模型碰撞。排查实锤——油井电网的中继配电站落点此前**只查「中继彼此间距 + 水位」，不查与已有建筑（印章虚影）的碰撞**，步长放宽（4.4.7）后中继更容易正好压在 PLS/传送带上（仿真实测最多 6 处配电站×PLS 穿模、最近仅 0.7m）。现在给中继落点加**防穿模**：先把全星球已落地建筑（实体+虚影）的建造碰撞体快照成障碍集，中继落点先做 OBB 相交检测，压到建筑就**沿垂直航向两侧 2.5/5/7.5/10m 探一个空位**（垂向偏移不破坏最小生成树连通）；PLS 供电兜底也改为**由近及远 6→22m 探空位**。在此基础上把电网重构为「**全部摆放结束后全局统一算最少配电站**」：油井印章与大矿机各自摆完即收尾，电网交给全局后置统一算（感应塔+配电站+中继一张最小生成树），收尾**自动建成电力节点**触发原生连网；对地形造成的孤岛做「**绕地形侧移补链**」（直线被水面/陡坡/建筑堵死时沿垂直弧方向侧移找实地连回主网）+「**冗余孤岛清理**」，并用**近环兜底**确保坡陡/泡水处的矿机也被罩住。仿真器实测（显微镜座β-4，0.88 与 0.98 两档）：**电力节点穿模 0、真穿模 0**（剩余 68 处搭接全是印章内部「带→PLS」接口相连、属蓝图设计良性搭接，已用直连/2跳连接判定甄别），电网仍 **1 张网 0 孤立**、17 PLS 全供电、34 矿机 0 漏供、零异常；油井回归 25/25、大矿机专项 10/10、合并回归 7/7 全过。
- **电网中继步长放宽迭代调优：少摆 4 座配电站仍一张网（4.4.7）**：把中继步长安全系数从 0.88 一点点放宽、仿真器多轮反复试错（0.88→0.90→0.92→0.94→0.96→0.98→0.99→1.00→1.01→1.02→1.04 等共 14 档），找「最宽且仍 1 张电网」的最优解。实测 **0.98 / 0.99 / 1.00 同为最少配电站且 1 网，1.01 起断链成多网**；取 **0.98**——与 1.00 省得一样多，但多留约 1.2m 弦长余量抗摆放偏移、跨地形更稳。合并场景配电站 **74→70 座（省 4 座）**、油井中继 37→36，仍 **87 电力节点同属 1 张网、0 孤立**，34 台矿机 0 漏供，零异常。另留 `PowerGridKit.MarginOverride` 调参口 + `SetGridMargin` 测试钩子，便于日后再微调。
- **电网自动建成连网：摆完即一张网，不再「点开电塔看到 N 个电网」（4.4.6）**：此前油井/大矿机摆下的电力节点（感应塔 + 中继配电站）都是**虚影**，而电力节点只有**建成**才触发原生自动连结——玩家建了电塔/矿机、中继却仍是虚影时，各塔自成孤岛（仿真实测：只建 17 座感应塔而中继留虚影 = **17 张网**；中继也建成才 = 1 张网）。现在摆完收尾时**把已扣料的电力虚影立即驱动原生 `BuildFinally` 建成实体**，全星球当场合并成**一张电网**；缺料虚影（`itemRequired>0`）保留给玩家补料、不强建，生产建筑（萃取器/传送带/PLS）仍留虚影走原生施工。仿真器实测（显微镜座β-4）：油井 17 井摆完**即 1 张网**（54 电力节点、0 孤立）；先油井后大矿机合并 **91 电力节点同属 1 张网、0 孤立**，零异常。
- **油井电力感应塔并入大矿机电网计算：两套电网真正连成一张（4.4.5）**：此前大矿机的电网计算只认卫星配电站（2212），**油井蓝图自带的电力感应塔（2201）被漏在计算外**——同星球先摆油井再摆大矿机时，大矿机既不知道感应塔已覆盖了一些矿机（白摆配电站），也不把自己的配电站连到油井电网上（两套网各成孤岛）。现在把**全星球已落地的电力节点（2212 配电站 + 2201 感应塔，含油井蓝图自带的）一并纳入**：① 覆盖共享按各节点**自身覆盖半径**判定（感应塔 10.5m / 配电站 26.5m），已被油井感应塔罩住的矿机直接跳过；② 中继最小生成树把这些既有节点**作为锚点预先入树**，新配电站直接连进既有电网（含油井网），只为新站补中继、不为既有节点彼此重复补塔，中继数只减不增。仿真器实测（显微镜座β-4，先摆 17 口油井再摆 34 台大矿机、中途不重置）：**17 座油井感应塔与大矿机电网同属一张网、0 孤立**，34 台矿机 0 漏供，中继航点 28 个（与无油井时持平、未因锚定增加），零异常；大矿机/油井单独回归均不受影响。
- **油井 PLS 供电兜底：落单的行星运输站就近补一座中继，保证全供上电（4.4.4）**：蓝图自带的电力感应塔覆盖半径其实只有 **10.5m**，而 PLS（行星内物流运输站，2103）距感应塔约 **13~14m**——它从来不是感应塔直接供电，而是靠 nearby 中继配电站（2212，覆盖 26.5m）罩住。中继航点只保证塔与塔连通，个别 PLS 会离所有中继都远而落单断电。现在摆完印章后**逐座核对 PLS 是否落在某电力节点覆盖圈内**（按原生 PowerSystem 同式把各点投影到参考球面再量弦距，且**把全星球已有电力节点——含大矿机先摆的中继/感应塔、已建与虚影——都算进覆盖来源**，避免误判落单白补塔）：确未覆盖的 PLS 才就近补一座中继配电站（优先往背离感应塔的空旷外侧外推 6m，再退而切平面 8 向试摆）。仿真器实测（显微镜座β-4，20 井 / 17 水上）：**17 座 PLS 全部供电**、仅 **1 座**真落单补了中继（共 31 座中继 = 30 航点 + 1 兜底）、17 感应塔同一张网 0 孤立、零异常。**不为 PLS 单独配电的初衷不变**——不把它当电网节点、不每井摆站，只为真落单者兜底。
- **油井电网改用蓝图自带电力感应塔供电，不再每井另摆卫星配电站（4.4.3）**：抽油蓝图每张印章本就含一座**电力感应塔（2201）**就地给整条产线供电，此前却还在每口井边另摆一座卫星配电站，纯属重复浪费。现在**彻底移除每井的卫星配电站**——供电节点直接用蓝图盖下来的感应塔；卫星配电站（2212）**只作塔与塔之间的中继**。连网按原生电力规则核实：两节点按「双方连结距离取大」判连，故感应塔↔中继配电站按配电站的大连结距离（53.5m）判连、塔↔塔按感应塔小连结距离判连；中继数加权最小生成树据此区分「塔塔直连阈值」与「塔↔中继步长」，超距树边等距补中继配电站，把全星球油井感应塔**连成一张电网**。仿真器实测（显微镜座β-4号星，20 口井 / 17 口水上）：每井印章各带 1 座感应塔（17 座）、**每井卫星配电站 0 座**、仅 30 座中继配电站，建成后 **17 座感应塔同属一张电网、0 座孤立**，零异常；大矿机回归不受影响。
- **油井电网与大矿机电网合并统一计算（4.4.2）：共享配电站，进一步少摆**：此前油井和大矿机各算各的电网——油井「一井一站」、大矿机「覆盖共享」，两套独立代码、参数也已分叉（油井步长 0.85 / 纯弧长 MST，大矿机 0.88 / 中继数加权 MST）。现在抽出公共电网模块 `PowerGridKit`，两边共用同一套**覆盖共享 + 中继数加权最小生成树**：① 油井也改为覆盖共享——先试「两口井中点」共享站（一座罩多井，自动避开印章），井后扇形探兜底，已被现有配电站（含大矿机摆下的）罩住的井直接跳过；② 步长统一 0.88、MST 统一中继数加权；③ **跨功能复用**——同星球先摆大矿机再摆油井（或反之），后者自动复用前者已落地的配电站，不再重复摆。仿真器实测：油井 20 口 → 主配电站 **16 座**（共享省 4 座）+ 27 中继，全部供电零异常；大矿机回归 34 台 → 22 主站 + 30 中继、0 漏供、全星球一张网，行为与合并前完全一致。
- **优化大矿机「自动配套卫星配电站」：覆盖共享，少摆配电站**：以前每台矿机各摆一座配电站，矿机扎堆时配电站也扎堆、白白浪费。现在改为**覆盖共享贪心**——已被现有配电站罩住的矿机直接跳过；新摆的配电站优先落在「能同时罩住两台矿机的中点」（供电覆盖半径 26.5m，两台相距 ≤53m 即可共用一座），再按 24 方位环形兜底选覆盖矿机最多的点位。仿真器实测（草原+潘多拉4号星，28 台矿机）：主配电站从 27 座降到 **24 座**、**0 台矿机漏供电**、零异常；矿机越密集省得越多。电网中继间距经核实仍按原生连结距离 53.5m 的安全余量布置，连网不断链。
- **自动航路（第 5 页签）**：扫描全星系星际物流塔的供需，对「同一物品有星球产出、另有星球在要」的组合，**自动增删星际物流塔之间的航路**（塔间直派、不经中转），只动自建的 `[auto]` 航路，**手动航路一条不删**。两个按钮——「立即配发」按当前供需跑一轮（缺的补、多的删，汇报新增/移除条数）、「一键回官方」清除全部 `[auto]` 航路并恢复原版；两个开关——「自动配发」每 30 秒自动跑一轮（默认关，打开瞬间先跑一轮）、「忽略气态采集站」让采集站不当供应源（默认开，注意 ≠ 不去气态拿货）；另有「轮询倍率 1~10」拉长派船间隔省 CPU。**开关一动当帧就重算**，航路增减立刻可见，不用等周期。航路列表一次可见 **36 行**、按实际条数动态补行（硬上限 400），全部自有航路都能翻到，屏矮或界面放大时自动收窄、窗口不出屏。
- **新增「油井自动摆放」（集成进大矿机筛选窗口）**：Ctrl+Shift+T 筛选窗口新增「油井（抽油蓝图）」勾选项——勾选确认后，在全星球每口油井上自动盖章一张「14k 双出口抽油小塔」产线蓝图（萃取器 + 储液罐 + 物流塔 + 分拣器 + 传送带 + **电力感应塔**共 14 建筑，以萃取器为锚点逐井刚性平移，**不旋转、无视回归线**，任意纬度不变形不碰撞）；**海平面以下的油井自动跳过**（状态行汇报跳过数）；供电**直接用蓝图自带的电力感应塔**（不再每井另摆卫星配电站），卫星配电站只作塔间中继，用中继数加权最小生成树把全星球油井感应塔**连成一张电网**（公共模块 `PowerGridKit`）。缺料落白影、走原生施工、分帧求解不卡游戏。仿真器实测：20 口井 / 17 口水上 → 17 口盖章各带 1 座感应塔 + 30 中继、**每井卫星配电站 0 座**，17 座感应塔同网零孤立、17 台萃取器原生建成、零异常。
- **新增「自动黑雾农场」**：Ctrl+Shift+Y（或主窗口「自动农场」页签）弹出收集模式选择窗口——无收集（只摆防御环）/ 配送器全物品收集 / 小塔全物品收集 / 小塔只收集黑雾6材料，四种模式各带真实布局缩略图；点选即在机甲站位生成整环收集农场（整环一体蓝图零断带、高纬度刚性平移不变形、已摆建筑查重跳过、缺料落白影、摆完自动补齐分拣器连接）。
- **一键领取覆盖 12/7 新增的表面装饰品**：12/7 游戏更新后新增的装饰原型属于「表面装饰」（`DoodadManager.doodads[]`，type 3），此前一键领取只遍历宇宙讯息数组（`messages[]`，type 1），新装饰一个都领不到；现在两个数组都遍历领取，冷却清零同样覆盖表面装饰，按钮与提示文案改为「一键领取全部讯息/装饰品」。黑雾通讯器（type 2）不参与。
- **自动研究队列：防空转补位 + 应力系统等级文案修正**：常规候选全部卡死时（前沿被黑雾/非官方科技堵住等），自动分析哪些科技还能升级（多级科技未满级、无限科技），按同一排序把升级等级补进队列空位，不再空转；准入完全走原版 CanEnqueueTech（等级上限/队列容量/前置计数原版把关），应力系统独占连排流程不变。「戴森球应力系统」的等级上限跟随游戏当前版本（新版该科技已不足 6 级，等级被拆分），文案与行为均已改为「满级」语义。
- **修复射线角度计算器在新存档全纬度带 50% 的问题**：接收器采样窗口从「全年」改为「单个自转周期（当前季节单日平均）」——快自转行星全年平均时昼夜对每个纬度均分（全带≈50%，物理正确但对选址无用），只有单日窗口能给出纬度梯度；潮汐锁定行星两种窗口结果一致，弹射器计算器保持全年窗口不变。同时修复地轴倾角显示被放大 57.3 倍的问题（obliquity 生成端单位本就是度，误乘了 Rad2Deg），并修复 manifest 描述乱码。
- **新增「戴森球设置」计算器（UGUI）**：戴森云规划（一键 ~20 轨道均匀云）、戴森球生成（蓝图贴新层 / 后台删层）、射线角度计算器（最优纬度 720 时刻回归 + 纬度带条形图动画）、轨道弹射计算器（轨道胶囊选号 + 全年截获率）、目标行星筛选（任意星球免跑图）、星系评分排行榜（全星系从高到低）。
- **一键领取全部讯息装饰**：工具箱「快捷键和功能开关」页新增按钮，按一下把全部宇宙讯息的装饰直接领进背包（调用原版 TryCollectDecoration，无需逐条靠近；冷却清零状态下可反复点击重复领取）。
- **讯息全部标记为已找到**：把全部宇宙讯息按原版「找到」流程标记（调用原版 RegisterDoodadObjFounded，只记旗标/记录装饰原型/按原版偏好自动钉选，不发任何物品），星图上的未知「?」全部变成原版「宇宙讯息」标记；装饰仍靠近后按原版「获取物品」领取。默认开启，cfg「讯息全部标记为已找到」可关（无快捷键）。
- **讯息领取冷却立即完成**：靠近宇宙讯息后不再等约 1 小时的领取冷却，装饰直接可领（原版冷却存在 DoodadData.decorationReadyTick，每帧把未到期冷却归零；已领取状态不受影响）。默认开启，工具箱开关行可关。
- **适配 0.10.35.29642 官方更新**
- **自动研究队列**：按官方标准自动补满研究队列（每 3 秒检查，留 1 格手动，Ctrl+Shift+H 开关、默认关）
- **修复 UGUI 工具箱窗口首次打开必现的崩溃回退**：页签 0 的分段选择行（X/Y 基准、朝向等）在共享 UI 集合初始化之前构建，触发空引用异常导致整个窗口退回 IMGUI——现在这些集合在两页构建前统一清空重建。
- **重扫描场景全面多线程化**：一键填埋/恢复矿脉的地面样式统计、地下建筑清理的实体扫描升级为多线程并行（大星球自动启用、小星球保持串行，任何异常自动回退单线程，结果与串行完全一致）；加上此前的筛选删除建筑统计与大矿机摆放求解，工具箱的重扫描/重计算场景现在全部吃满多核。
- **界面全面升级为 UGUI 渲染**：工具箱主窗口、大矿机筛选窗口、蓝图偏移、传送带定高、悬浮传送带、悬停坐标、指北针、统计覆盖层全部迁到 UGUI。相比旧 IMGUI（即刻模式：每帧在 CPU 重新计算布局、重新排字、重新生成顶点，8 个界面常驻就是持续的 CPU 负担），UGUI 是保留模式——UI 元素持久存在，只在变化时才重建网格，静止时近乎零 CPU 开销，文字网格缓存并批量合批后交给 GPU 绘制，所以文字清晰不糊、支持高分辨率、界面本身不再拖累游戏帧率；配置文件可一键切回 IMGUI（「UI/界面 界面渲染层」，即时生效，某个界面异常会自动回退保证可用）。按钮全部带按压回弹动画；点击数字输入框时背景高亮、光标亮黄并自动定位到数字末尾。
- **新增「大矿机全球自动摆放」**：Ctrl+Shift+T 一键全星球矿脉自动摆放大型采矿机，自动地基、可选配套卫星配电站，建成后开采速度默认 300%，全程多线程并行。装了独立版时自动休眠。
- **新增「筛选删除」**：拆除模式下漏斗按钮按建筑类型批量拆除——多线程统计全星球建筑、类型搜索/全选、原版接口 100% 回收物资、分帧执行不卡顿。装了独立版时自动休眠。

---

### 安装

用 r2modman / Thunderstore Mod Manager 导入本包，或者手动把 `BepInEx/plugins/DSPMiaoToolbox/` 整个目录放进游戏的 `BepInEx/plugins/` 下面。

更新版本直接覆盖 DLL 就行，cfg 全部向后兼容，迁移逻辑会自动处理（比如快捷键拆分、默认值变更这类事都会一次性自动迁，不会覆盖你自己改过的键位）。

---

### 所有功能

1. 传送带间距（F9 开关）
2. 蓝图工具箱（Alt+5 开关窗口）
3. 蓝图快速偏移输出（蓝图框选模式 Alt+V）
4. 蓝图拖拽碰撞对齐（Ctrl+Shift+J 开关）
5. 悬停坐标（Ctrl+Shift+K 开关，默认关）
6. 蓝图回归线自由摆放（Alt+U 开关，默认关）
7. 无碰撞摆放（Alt+W 开关）
8. 隐藏建筑模型（Alt+A 三态循环）
9. 星球缩略图指北针（Alt+N 开关，默认开）
10. 统计信息显示（Alt+M 开关，默认开）
11. 工具箱快捷按钮
12. 传送带定高（Alt+C）
13. 拉传送带时按住 Shift 保持高度
14. 悬浮传送带（Alt+V）【重制版】
15. 建造秒完成（Alt+B 开关，默认开）
16. 建造师模式（免费建造）
17. 传送带切割（Alt+X）
18. 一键填埋/恢复矿脉（Ctrl+Shift+M）
19. 分拣器伸入（按住 Ctrl+Alt）
20. 星球透视 + 地下建筑清理
21. 批量拿取传送带货物（按住 Shift+Ctrl + 左键点击）
22. 大矿机全球自动摆放（Ctrl+Shift+T 弹出类型筛选窗口）
23. 筛选删除（拆除模式漏斗按钮，按类型批量拆除）
24. 自动研究队列（黑雾科技排除；Ctrl+Shift+H 开关，默认关）
25. 宇宙讯息辅助（全部标记已找到 / 领取冷却立即完成 / 已找到星图常亮；无快捷键）
26. 自动黑雾农场（Ctrl+Shift+Y 弹出收集模式选择：防御圈养环 + 配送器/小塔收集环；主窗口「自动农场」页签；默认开）
27. 戴森球设置计算器（戴森云规划 / 戴森球生成 / 射线角度计算器 / 轨道弹射计算器；目标行星筛选 + 星系评分；UGUI）
28. 油井自动摆放（集成进大矿机筛选窗口 Ctrl+Shift+T：逐井盖章抽油蓝图 + 跳过水下油井 + 蓝图自带感应塔供电、卫星配电站仅作中继，公共模块 PowerGridKit）
29. 自动航路（工具箱第 5 页签「自动航路」，合并独立版 DSPAutoRoute：按当前供需自动增删星际物流塔航路、调度倍率 1~10 拉长派船间隔、忽略气态采集站开关、一键恢复官方默认；只动自建的 [auto] 航路，手动航路永不删；航路列表全量列出；开关一动立刻重算；默认关）

以上功能快捷键都可以自由更改。

---

### 功能逐条说明

下面按功能逐个讲。每条都会写清楚：它是干什么的、怎么用、默认快捷键、有哪些可以调的地方。

### 1. 传送带间距（F9 开关）

拉传送带的时候自动把节点间距放大，用更少的传送带覆盖同样的距离，省料也省设施。

![跨层爬坡长间距节点（0 层 → 0.37 层）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-1-belt-spacing.png)

- 默认「自由间距」模式：1.6~1.8 当地格一节，每节不超过 √5.3 米（2.302m，原版硬上限减 3cm 余量），所以建出来的带子蓝图在原版游戏里照样能重建。
- 「蓝图安全（整数格）」模式：严格只用原版的整数格节点，间距全部是整数格，对蓝图洁癖玩家友好。cfg 里 `BlueprintSafe` 可开。
- 爬坡自动处理：有高度差的路段会自动缩小水平间距，避免 2 格节撞上 TooFar 判定。
- 垂直抽稀（默认开）：竖直往上拉带时，把高度差均分成不超过 1.45 格的节，每一段都走游戏的「直接连接」机制，又省料又美观。斜坡带同样生效。
- 远距延伸（默认开）：原版网格行走最多 256 个点，1 格间距下大概 322m 就到顶了。开启后超远的传送带会自动按当前间距继续延伸，最远约 580m，末端精确落在终点上。
- 太近的强制连接（默认开）：两端接口落在同一个网格里（间距不足 1 格）时原版是绝对连不上的，这里会直接建一节短带把它们连起来；拉带过程中双击 R 也有类似效果。
- F9 一键开关全部间距逻辑，工具箱「快捷键和功能开关」页也有同一个总开关（两处永远同步）。cfg 里还有 SkipClimb、SkipVertical（特殊地形整条交给原版）、LogSpacing（日志）等细项可调。间距关着的时候拉带，会低频弹条提示（10 分钟最多一条），免得你忘了它是关的。

### 2. 蓝图工具箱（Alt+5 开关窗口）

打开「妙妙蓝图工具箱」窗口，里面是蓝图的各种变换工具，五个页签：「偏移工具」「自动农场」「戴森球设置」「自动航路」和「快捷键和功能开关」。

**坐标偏移**：把整张蓝图沿 X/Y/Z 平移。输入框支持 4 位小数，可以反复叠加（工具会记录累计净偏移）。每次操作后都能点「还原到读取时的状态」一键撤销。

**垂直叠加**：把蓝图沿 Z 轴复制成多层，层与层之间不互连。层数和每层间隔自己填。

**线性变换**：三轴缩放 + 绕竖直轴旋转，支持选择基准点/基准轴（居中、选第一个建筑等模式）。配合回归线自由摆放，斜着贴着赤道摆一排厂房就靠这个。

**去物流塔材料锁定**：沙盒模式里开了「库存保持」的物流塔，存成蓝图后这个标记会跟着走，贴到普通存档就成了甩不掉的锁定。这个按钮把蓝图里所有物流塔的库存保持标记清掉——只动这一个标记，塔的进出口端口、输出设置、物流方式全部原样保留。清理完记得点「写回剪贴板」才生效。

**数字输入纠错**：输入框对中文输入法相当宽容——全角数字、中文句号、手滑多敲的小数点（`0..25`）、从别处复制粘贴带进来的零宽字符，都能自动纠正。真纠不了的会明确告诉你哪个框、原文是什么。

**连接修复**：偏移/叠加之后传送带和分拣器的连接关系会自动修复——重复的传送带节去重、拉开的空档按缺口补节（直线 2~4 格）、跨距不再是 1~3 格直线的分拣器自动移除。建筑上限也从原版的 255 解锁到了 15000。

**写回剪贴板**：改完点这个按钮，蓝图以新状态写回剪贴板，再去游戏里粘贴就是改好的。

![蓝图工具箱窗口 · 偏移工具页](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-2-toolbox-cn.png)

![蓝图工具箱窗口 · 快捷键和功能开关页](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-2-toolbox-en.png)

### 3. 蓝图快速偏移输出（蓝图框选模式 Alt+V）

蓝图模式框选建筑后按 Alt+V，弹出一个综合对话框，**输出顺序：先缩放/旋转（绕基准点），再按 X/Y/Z 平移（格）**：

- 三行输入：平移 X/Y/Z（格，精确到小数点后 4 位）、缩放 X/Y/Z（倍率，1 = 不变）、旋转角度（度，正 = 逆时针）。
- 基准点可选：X 缩放基准（最左/中心/最右）、Y 缩放与旋转基准（包围盒中心/左侧中点/右侧中点/原点）、旋转方向·建筑朝向四选一。
- **一个「输出蓝图」按钮**搞定一切：把变换写进当前框选蓝图并直接进入粘贴模式，等效原版【立即使用】但带上了全部变换。只填平移就是纯偏移输出，只改缩放/旋转就是纯变换输出，全默认就是原样快速使用。
- Esc 取消；快捷键可在工具箱「快捷键修改」页改（默认 LeftAlt + V）。注意：这个 Alt+V 只在蓝图框选模式生效，建造模式里的 Alt+V 仍是「悬浮传送带」，两个互不打架。
- Z 超界会整体回滚并提示，不会留下改了一半的蓝图。

### 4. 蓝图拖拽碰撞对齐（Ctrl+Shift+J 开关）

粘贴蓝图拖拽摆放时，按整组建筑**真实的碰撞盒角跨度**来贴合排布，而不是原版那样忽略地面网格导致建筑之间留缝或者重叠。鼠标靠近已建建筑时会自动磁吸贴合。拖拽复制的份数上限同样解锁到 15000，默认99，设置数量太大会导致游戏性能暴降！

![蓝图拖拽碰撞对齐](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-3-drag-align.png)

### 5. 悬停坐标（Ctrl+Shift+K 开关，默认关）

鼠标悬停在建筑上时显示：当前经纬度、与建筑 X/Y/Z 轴的距离、建筑模型体积、最近碰撞距离。对同类高塔（风电、物流塔这类）会额外显示最近同类的碰撞距离，用来对齐 spacing 很方便。

![悬停坐标（模型体积/最近碰撞距离）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-4-hover-coords.png)

### 6. 蓝图回归线自由摆放（Alt+U 开关，默认关）

粘贴蓝图时无视回归线（纬度 45~48）的摆放限制和地基平台越界判定，蓝图跟着光标连续移动、不瞬移。同时统一做刚性摆放锁死蓝图物理尺寸——东西向格距按锚点纬度做 1/cos 补偿（球面经线收敛），任意纬度不变形不碰撞，跨回归线零跳变。默认关闭是因为改动原版摆放规则比较激进，需要的时候 Alt+U 打开。

![回归线自由摆放（无视回归线限制）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-5-free-placement.png)

### 7. 无碰撞摆放（Alt+W 开关）

开启后摆放建筑忽略碰撞体积，可以重叠放置；机甲行走时也能穿过建筑。摆放蓝图时同样放行碰撞判定。手动摆放只放行「唯一失败原因是碰撞」的情况，缺料、距离太远这些其它错误照常拦截，不会误放。

### 8. 隐藏建筑模型（Alt+A 三态循环）

按一次隐藏所有建筑模型，再按一次连分拣器（爪子）也隐藏，第三次恢复显示。隐藏状态下传送带、矿脉、植被、蓝图虚影照常显示，被隐藏的建筑也无法被鼠标选中（拾取射线做了过滤），不会挡住你的点击。换星球自动保持生效。

![隐藏建筑模型（带子照常显示）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-7-hide-buildings.png)

### 9. 星球缩略图指北针（Alt+N 开关，默认开）

左下角星球卡片上显示紫色 N + 箭头，随视角实时旋转指向星球北极。此功能主要目的是为了直观的体现偏移是+还是-数。还有个调试模式会在小地图上叠加 P/+Y/-Y 标记用来校准。

![星球缩略图指北针（紫色 N 指向北极）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-8-compass.png)

### 10. 统计信息显示（Alt+M 开关，默认开）

此功能是为了在制作蓝图时方便观察各中间产物的详细信息，当前版本下可以同时监控 15 种材料（单列显示）。筛选是按照统计面板的★标记统计的。同时也兼容了击杀统计显示（某些黑雾农场可能用得到）。

![统计信息悬浮显示（字体翻倍后）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-9-stats-overlay.png)

左下角星球卡片上方的实时信息悬浮显示，从上到下：

- **时间筛选**（最上排）：1 分钟 / 10 分钟 / 1 小时 / 10 小时 / 100 小时 / 总计，六档与面板时间框一致。
- **范围选项卡**：统计全星区 / 当前星球 / 各行星系 / 各星球……选项与统计面板的范围下拉框**动态同步**，在这里选等于直接切面板的范围，两处永远一致。飞离星球（太空/星系视图）时如果选的是「当前星球」，会自动按统计全星区口径兜底显示。
- **发电性能**（青色）和**实时耗电**（橙色）：口径与统计面板一致。实时耗电是电网当下实际送达的功率，供电不足时会真实反映缺口。
- **收藏夹筛选行**：统计面板里收藏（★ 标记）的物品会显示在这里——单列显示，每行是物品图标 + 生产数值 + 消耗数值，口径与面板同行数字完全相同，最多 15 种。统计面板击杀页收藏的敌人（枪骑、强袭者这些）也会显示为敌人图标 + 击杀数。物品按生产+消耗降序、击杀按击杀数降序。面板没勾选任何收藏筛选时，显示全部已收藏物品。数字不带 /min 后缀。

### 11. 工具箱快捷按钮

星球卡片右侧边缘有个圆形「妙」字按钮（原生按钮克隆，带悬停提示和点击音效），点击开关工具箱窗口。不想显示可以在 cfg 里关。

### 12. 传送带定高（Alt+C）

拉传送带时按 Alt+C 打开高度输入框，输入高度后点「应用」（或回车），整条带子精确抬到这个高度。

- 支持小数点后 4 位，按输入精确生效、不取整到层——输入 3.63 就是恰好 3.63 格。
- 单位可以选「格」或「米」（1 格 = 1.3333 米），输入时也可以加后缀临时切：`4格` / `4c` = 4 格，`5m` = 5 米。
- 再按一次 Alt+C（或 Esc）关闭输入框；解除定高 = 输入 0 后点应用，或者退出建造时自动解除恢复贴地。
- 定高生效期间原版的传送带高度增减键被接管；解除后照常可用。
- 窗口打开期间在输入框里打字不会误触游戏键位。

### 13. 拉传送带时按住 Shift 保持高度

拉带过程中按住 Shift 不松，整条带子保持在起点的高度水平延伸（不随地形起伏），松开恢复原版。读的是物理键盘状态，窗口切出去看攻略、输入法打断都不会让保持突然失效。和定高功能自动互让：定高生效时 Shift 保持高度让位，松开 Shift 后定高继续。

### 14. 悬浮传送带（Alt+V）【重制版】

手持传送带，鼠标悬停在任意一格传送带上按 Alt+V，弹出设置窗口——**只设置当前悬停传送带的 Z 轴（不动 XY）**，输入目标 Z 层数后点生成（或回车），在悬停那格传送带的正上/下方生成一格同向传送带，立即完工。

- **输入 = 目标 Z 层数，0 层 = 悬停带正下方的地基面/地面**：公式与游戏拉带提示的「建造高度」显示完全同口径（不含 0.2 米实体基准）。悬停贴地带（0 层）输入 3.63 → 生成后建造高度显示 **3.63**（无 0.15 偏差）；输入 -0.5 → 地基面下方 0.5（可埋地做隐藏走线）。正负不限、不做任何贴地钳制。
- **生成手持等级的传送带**：手持 1 级带就生成 1 级、手持 2 级就生成 2 级，以此类推（与悬停带的型号无关）。窗口里会显示当前手持的等级。
- **完全免料**：不检查、不消耗背包和物流清单里的任何物品，直接生成。
- 仅保留防输入离谱的兜底（半径不小于星球半径 20%）。
- 窗口显示悬停带的**离地层数**（与建造高度同口径）和海平面 Z 作参考，行尾带版本号（用来核对游戏实际加载的 DLL 版本）；生成后的提示报**实际建成的离地层数**（与建造高度同值，可直接对照验收）。
- 高度可以微调到小数，用来做高低分层输送带、跨带桥接都很方便。

### 15. 建造秒完成（Alt+B 开关，默认开）

开启后：缺料的待建建筑（蓝图粘贴出来的白影）会自动从背包补料，凑齐立即建成；手动放置或粘贴时已经付了料的建筑直接完工，不再等无人机过来。每 6 tick 分片扫描一轮，大基地也不卡。

如果装了 starfi5h 的 DeliverySlotsTweaks，本模组会自动接管其 GetItemCount/TakeItem 静态替换，建造师模式和秒完成照样工作，不会出现「点击建造栏仍提示物品不足」的问题。

### 16. 建造师模式（免费建造）

开启后背包数量判定被接管为 888：建造不消耗物品、背包为空也能建，底部建造栏的数量恒显示 888。和秒完成是两个独立开关——建造师管「免费」，秒完成管「速度快」。

### 17. 传送带切割（Alt+X）

鼠标悬停在某节传送带上按 Alt+X，断开它与下游传送带的连接。传送带本体保留、不掉落物品，用来把一条长带截成两段独立运转。

### 18. 一键填埋/恢复矿脉（Ctrl+Shift+M）

第一次按：整星掩埋全部矿脉（复用游戏沙盒的原生「改造整星」机制，不消耗地基）；第二次按：恢复矿脉，资源储量不变。装了独立版 PlanetVeinBurier 的话本功能自动休眠，不会冲突。

### 19. 分拣器伸入（按住 Ctrl+Alt）

注意！此功能无法保存合法蓝图！也可以理解为毫无意义的功能！主要是我为了查看每种建筑加了爪子后的模型大小关系。

拉爪子（分拣器）连接到建筑时按住 **Ctrl+Alt**：整个爪子沿「从底座指向建筑」的方向向建筑滑动 0.27 格（cfg 可调），头充分伸进建筑端口、连接视觉到位。松开按键恢复原版位置。（v3.3.7 起默认键改为 Ctrl+Alt——裸 LeftCtrl 与官方 Ctrl+C 复制 / Ctrl+V 粘贴起手键重叠，按 Ctrl+C 会误触发伸入；老配置会自动一次性迁移，你手动改过的键位不受影响。）

### 20. 星球透视 + 地下建筑清理

**星球透视（默认 Ctrl+Shift+X 开关）**：隐藏星球的**地表地形网格**，让你直接看到地表下面的矿脉、地基、建筑底部与下层结构（建筑/矿脉模型保持可见）。可选同时隐藏地基改造层、水面（看海底）、大气层、云层（cfg 控制）。只切换渲染器显隐，不改地形数据、不影响存档；透视时自动延长鼠标拾取射线（原版 480 → 6000），整星视角也能点选地下建筑。

**地下建筑清理（默认按住 Alt+Y + 左键点击）**：透视开启时按住快捷键左键点击屏幕，弹出原版确认框，确认后一键删除**地基面以下**的全部建筑（原独立版判 -1 层；工具箱版默认判 **-2.1 层**，约 2.8 米，避免误删贴地建筑）。

- **判定层数可在工具箱 UI 调节**：「快捷键修改」页「地下建筑清理（按住）」行下方的「地下清理判定层数」输入框（负数 = 地面以下，0 层 = 地基面/地面，1 层 = 1.333333 米；范围 -0.05 ~ -100），应用后写 cfg 立即生效。
- 两条快捷键都能在「快捷键修改」页修改。
- 删除走原版拆除管线（RemoveEntityWithComponents），自动清理传送带网络/分拣器/电力等引用；物品返还可选（cfg「删除时返还物品」）。
- 仅对所在行星生效；若安装了独立版 DSPHideSurface，工具箱内置功能自动休眠，二者留一即可。

![星球透视（太空中看穿地基网格）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-19-xray.png)

### 21. 批量拿取传送带货物（按住 Shift+Ctrl + 左键点击）

空手时按住 LeftShift + LeftCtrl，鼠标左键点击一条传送带——一次性拿取被点击传送带上的**全部货物**，然后沿运输链一路往上游清过去，把沿途货物全都收进背包（带原版拾取计数弹窗）。

- **两条上游边都递归**：传送带自己的输入连接（直连的上游带、汇入的左右输入带），以及**分拣器（爪子）的拾取端**——爪子从哪条带拾取，那条带连同它的全部上游链一起清。爪子上正夹着的在途货物也一并拿走。
- 整个遍历升级为「传送带 + 爪子」完整运输图洪填，上限 2000 条防环形链死循环。
- 只在**空手**时触发（手持建造物品时点击不响应，不会干扰正常建造/拉带）；打字与鼠标在 UI 上时同样不触发。
- 走原版拿取管线（CargoTraffic.PickupBeltItems + TryAddItemToPackage），自动清理带面货物引用，增产插件加成照常生效。
- 开关、修饰键（默认 LeftShift + LeftControl）、是否含爪子货物、是否含上游链、遍历上限都可在 cfg（DSPBlueprintOffset.cfg「拿取传送带货物/BeltGrab」）里调。

### 22. 大矿机全球自动摆放（Ctrl+Shift+T 弹出类型筛选窗口）

按 **Ctrl+Shift+T**，弹出「矿脉类型筛选」窗口（列出当前星球实际存在的固体矿脉类型，默认全选，可只勾想摆的类型），点**确认**后工具箱在当前星球范围内为勾选的固体矿脉自动规划并摆放大型采矿机（Advanced Mining Machine）；窗口内「取消」可停止剩余摆放（已摆好的保留）。分帧求解（每帧约 6ms）不卡游戏，摆完弹提示汇报数量。气态行星直接提示无矿可采。启动摆放时自动把本星球**已建成的大矿机**「开采速度」统一为 **300%**（默认值可在配置文件调 100~300）。

![大矿机摆放 · 矿脉类型筛选窗口](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-miner-filter-cn.png)

- **一颗星一锅端**：扫描全星球矿脉并按矿物类型聚类，每簇矿脉只摆一台大矿机。
- **白点居中**：规划从屏幕中心白点指向的位置开始铺开。
- **混型矿点自动处理**：多矿种混生点位临时掩埋多余矿种绕过原生校验，摆完后自动复原。
- **原生权威校验**：每个候选位置走游戏原生 `CheckBuildConditions` 验证——自动避开已有建筑碰撞、可摆就摆、缺料时按原版规则摆虚影（蓝图模式）。
- **完全无补丁**：摆放规划与开采速度统一均为纯运行时调用游戏 API，不挂任何 Harmony 补丁；private 成员走反射访问，兼容 0.10.34+ 的成员可见性强制检查。
- **开采速度统一 300%**：每次启动摆放时自动把本星球已建成的大矿机「开采速度」统一为 300%（配置文件可调 100~300，设 100 保持原生）；摆放会话期间持续保活（每 2 秒检查、布局结束再统一一次），本轮虚影建成即生效。筛选窗口内的「自动配置当前行星大型采矿机的开采速率300%」按钮可随时手动统一（跨存档很久才补料建成的虚影，点按钮或再启动一次摆放即可修正）。
- **自动配套卫星配电站（覆盖共享）**：全球摆放完成后，按**覆盖共享贪心**为矿机配套卫星配电站——已被现有配电站供电覆盖半径（26.5m）罩住的矿机跳过；新配电站优先落在能同时罩住两台矿机的中点（两台相距 ≤53m 可共用一座），再按 24 方位环形兜底选覆盖矿机最多的点位（最远 25m 且不超出覆盖半径；原生校验通过即落地、缺料转虚影，全部点位失败则跳过该台，不影响已摆矿机）。矿机越密集越省配电站。可在「快捷键和功能开关」页勾选开关（热键行下方），也可在配置文件关。
- **油井也在同一窗口**：筛选窗口新增「油井（抽油蓝图）」勾选项，勾选确认后逐井盖章抽油产线蓝图并配套电网（详见功能 28），与固体矿脉大矿机摆放互不影响、可同窗一起确认。
- **掩埋的矿脉不会摆放大型采矿机**。
- **行星视图模式下，无法使用此功能**。
- 快捷键可在游戏内「快捷键修改」页改。

---

### 23. 筛选删除（拆除模式漏斗按钮，按类型批量拆除）

进入拆除模式（按 `X`）后，建设面板工具行 F1 左侧会出现一个**漏斗形「筛选」按钮**，点击弹出「筛选删除」窗口：

![筛选删除：拆除模式工具行的漏斗按钮（F1 左侧）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-filter-button.png)

- **自动统计当前星球的所有建筑**：按类型分组，显示每种建筑的数量与图标（多线程并行扫描，大星球不卡顿）；
- **勾选想拆除的建筑类型**：支持名称 / ID 搜索过滤、全选 / 清空；
- **「拆除所选」一键批量拆除**：拆除入口复用游戏原版 `DoDismantleObject`，物品照常回收到背包、计入物品拾取提示，与手拆完全一致；
- **分帧执行不卡顿**：默认每帧 6ms 时间预算（配置文件可调），一次拆几百上千个建筑游戏也不冻结；另有「极速模式」用更大预算换速度（默认开，拆完自动恢复），十万级建筑也不怕；
- **聚合返还**：批量拆除的物资按类型合并入包（1000 次背包调用 → 按类型几次），拾取弹字也按类型汇总，物资 100% 返还；
- 每次拆除完成后自动重新扫描刷新统计；按 `ESC` 或点击右上角 ✕ 关闭窗口；

![筛选删除窗口：按建筑类型勾选，一键批量拆除](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-filter-window.png)

---

### 24. 自动研究队列（重制版引擎，Ctrl+Shift+H 开关，默认关）

![自动研究队列·节点图演示（开局序/严格档位等待/层内优先表/链条下探/官方终检）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-24-auto-research-queue-demo.png)

开局手动把研究排上队之后，这个功能会一直盯着队列：每隔 **3 秒**检查一次，只要队列还有空位（永远给你留 1 格手动安排），就自动把下一个该研究的科技补进去。排队规则严格向官方标准看齐：

- **严格官方「蓝色可研究」标准**：只排全部前置**已研究完成或已在队列中**的科技（门槛与官方 `CanEnqueueTechIgnoreFull` 一致，多级前置按已到级数判定）；每个候选入队前再走一遍原版 `CanEnqueueTech` 终检，行为与玩家手动排队完全一致；
- **材料链自动回退（复刻官方建议链）**：目标科技的研究材料还没法生产时，引擎顺着**官方 UITechNode 建议链**倒推——先排材料对应的解锁科技（物品未解锁→取物品的前置科技；再沿主配方递归），链条最前端"当前即可研究"的科技才是入队目标；
- **开局生产科技优先**：电磁学(1001) → 电磁矩阵(1002) → 制造台Mk.I(1201) → 自动化冶金(1401) → 基础物流系统(1601) → 机甲核心1(2101) → 批量建造1(2701)——无需矩阵即可研究的开局科技最先排，让你最快跑通第一条生产线；
- **分层排队**：材料科技 → 蓝 → 红 → 黄 → 紫 → 绿 → 白（按科技消耗的最高矩阵档位分层，先排完低层再碰高层）；
- **严格档位等待**：**当前矩阵的科技没全部研究完成之前，绝不排队下一种矩阵的科技**——例如全部蓝糖科技研究完成后，才开始排队包含红糖的科技；前沿层按**全部未研究科技**（含已排队/在研）的最低层计算，所以前沿层科技排进队列但还没研究完时，更高层照样不入队；可无限升级项全部是白糖，只会把前沿层钉在最高层、不会卡死低层；队列在等待期排得少是预期行为；
- **层内优先表**（用户指定）：红层 机甲核心2 → 批量建造3 → X射线裂解；黄层 钛合金 → 星际物流 → 集装物流 → 机甲核心3 → 批量建造4 → 高强度材料 → 微型核聚变 → 星际电力运输 → 气态行星开采 → 高强度轻质结构 → 运输船引擎1~3 → 机舱扩容1~4 → 集装分拣器改良1~5 → 机舱容量3~5；紫层 机甲核心4 → 驱动引擎4 → 批量建造5 → 运输船引擎4；绿层 光子聚束采矿 → 集装分拣器改良6 → 宇宙探索4，**戴森球应力系统强制排在绿层最后**；未列出的科技排在该层优先表之后；
- **全局优先科技组**（在前置约束之内生效）：运输船引擎(3401~3406) > 运输机机舱扩容(3501~3510) > 机甲核心(2102~2106) > 批量建造(2702~2706)；
- **同层消耗量排序**：矩阵消耗总量（全部 ItemPoints 之和）低的优先；解锁新配方的材料科技优先于纯加成科技；最后按科技 ID；
- **自动跳过**：任务自动完成的科技（ID 1）、消耗黑雾矩阵（物品 5201）的黑雾科技、已解锁和已在队列里的科技；
- **一键重排队列**：开关行右侧的「一键重排队列」按钮立即清空当前队列，由重制版引擎按上述规则立即重新填满（最多 7 格）；
- **快捷键 Ctrl+Shift+H 随时开关**：切换时屏幕中央弹提示（默认键可以在「快捷键修改」页改）；工具箱「快捷键和功能开关」页也有同一个开关（两处永远同步）；
- **检查间隔默认 3 秒**：cfg 里「检查间隔（秒）」可调（最小 1 秒），每次检查只是一次遍历排序，开销可忽略；

---

### 25. 宇宙讯息辅助（无快捷键，三项默认开）

0.10.35 新增的 4 种宇宙讯息随机分布在银河系里。本组功能帮你自动处理讯息的「找到/领取/显示」，全程无快捷键，只有工具箱开关行和 cfg：

![宇宙讯息装饰：机甲雕像、发光基座、控制台、探测车（可用环境改造摆出来）](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-25-cosmic-msg-decorations.png)

- **讯息全部标记为已找到**：把全部宇宙讯息按原版「找到」流程标记（只记旗标/记录装饰原型/按原版偏好自动钉选，**不发任何物品**），星图上的未知「?」全部变成原版「宇宙讯息」标记；装饰仍要靠近后按原版「获取物品」领取（配合「领取冷却立即完成」即到即领）。默认开，cfg「讯息全部标记为已找到」可关——想保留「?」探索玩法就关掉它；
- **领取冷却立即完成**：靠近讯息后装饰立即可领，不用等约 1 小时冷却（默认开，工具箱开关行可关）；
- **一键领取全部装饰**：开关页新增「一键领取全部讯息装饰」按钮，按一下把全部讯息的装饰直接领进背包（无需逐条靠近；配合冷却清零可反复领取）；
- **星图常亮**：已找到的宇宙讯息在星图里按原版「宇宙讯息」标记常亮显示（默认开，工具箱开关页「一键领取全部讯息装饰」按钮左侧的开关或 cfg「星图常亮显示已找到讯息」可关，无快捷键）；未找到的不强显。

### 26. 自动黑雾农场（Ctrl+Shift+Y，默认开）

按 Ctrl+Shift+Y（或主窗口「自动农场」页签）弹出「选择收集模式」窗口，四个模式各带真实布局缩略图，点一下就在机甲站位生成完整的黑雾农场——先摆防御圈养环，再按所选模式摆收集环：

![黑雾农场：脚下信标塔与感应塔供电网，圈养环上激光塔自动补位 + 整环收集](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-26-darkfog-ranch.png)

**游戏内模式选择窗口**（Ctrl+Shift+Y，四个模式各带真实布局缩略图）：

![自动黑雾农场模式选择窗口：①无收集（只摆防御环）②配送器全物品收集 ③小塔全物品收集 ④小塔只收集黑雾6材料](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-26-mode-select.png)

**实际摆放效果**（整环收集农场，圈养环激光塔 + 整环收集建筑全景）：

![自动黑雾农场实拍：整环收集建筑与圈养环](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-26-ring-real.png)

- **① 无收集（只摆防御环）**：脚下信标塔（自动配置为黑雾仇恨标记）+ 感应塔供电网 + 圈养环上的激光塔（含供电塔补位）；默认保留 6 个强袭者营地，只刷强袭者；
- **② 配送器全物品收集**：防御环 + 配送器收集环，收走全部掉落物；
- **③ 小塔全物品收集**：防御环 + 收集塔环，收取全部物品（滤波清单烘焙在蓝图里）；
- **④ 小塔只收集黑雾6材料**：防御环 + 精简收集环，只收黑雾六种材料；
- **摆放质量**：收集环为整环一体蓝图，零断带；高纬度按刚性平移摆放，不旋转、不变形；已摆过的建筑自动查重跳过（重复执行只补缺）；缺料点位落白色虚影待补货；摆完自动补齐分拣器与传送带的连接；
- **圈养半径**可在 cfg 调（默认 46.5 格，范围 12~72）；「快捷键和功能开关」页有总开关（信标/供电网/激光塔可分别关），快捷键可改；装有独立版 AutoFogPen 时自动休眠。

### 27. 戴森球设置计算器（工具箱「戴森球设置」页签，UGUI）

工具箱主窗口的「戴森球设置」页签包含四个计算子页（纯本地计算与显示，不改任何游戏数据）：

**戴森云规划**：一键生成约 20 条均匀分布的戴森云轨道（极区到极区均匀布线，自动避开轨道重叠）——戴森云为空时先来这里把轨道骨架立起来，然后就能发射太阳帆填云。

**戴森球生成**：把戴森球框架蓝图粘贴到新层、或在后台删除指定层——配合自由摆放，整球施工不用一层层手动挪。

**射线角度计算器**：接收器最优经纬度计算——对目标行星按每 15° 一条纬度带回归 720 个时刻的受光（按单个自转周期取「当前季节单日平均」：快自转行星全年平均时昼夜对每个纬度均分、全带≈50%，只有单日窗口能给出纬度梯度；潮汐锁定行星两种窗口结果一致），输出每条纬度带的平均光照率条形图、最优纬度（如「推荐 75°~90°，带内平均 99.9%」）、建议仰角与最大仰角，并按当前宇宙倍率估算单台接收器功率。表头「纬度带」三个字红色高亮；每次点击计算，条形图动画同帧重播。

**轨道弹射计算器**：弹射器最优经纬度计算——目标轨道以胶囊列出，只显示轨道编号（#1~#30，每行 10 个，点选单个轨道计算），输出该轨道全年截获率、平均/峰值功率与建议发射节奏，同样附带纬度带功率分布。轨道胶囊选中染色只在点选时刷新，界面每帧零分配。

**目标行星**：两个计算器默认算「当前星球」，也可下拉切换星系内任意行星（按从内到外排序）——不用一颗颗飞过去试。切到系外行星时，全年受光计算整体改用目标行星的轨道参数。

**星系评分**：一键给全星系可建戴森球的行星打分排序——射线接收器按「全纬度带均分÷带数」（即最优纬度单日平均受光率）从高到低，弹射器按云轨道全年截获率排序；排行榜条形图带同款生长动画，每条同时启动。

![戴森球设置计算器：纬度带光照分布 + 星系评分排行榜](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-27-dyson-calculator.png)

### 28. 油井自动摆放（集成进大矿机筛选窗口 Ctrl+Shift+T）

油井摆放和大矿机共用同一个 **Ctrl+Shift+T** 筛选窗口：窗口里新增「**油井（抽油蓝图）**」勾选项，勾选后点**确认**，工具箱就在当前星球**每口油井**上自动盖章一张抽油产线蓝图，并配好电网。气态行星没有油井，勾了也会提示无井可摆。

- **逐井盖章「14k 双出口抽油小塔」蓝图**：每张蓝图 14 个建筑（萃取器 + 储液罐 + 星际物流塔 + 2 分拣器 + 9 传送带），以**萃取器为锚点**对准油井，其余建筑按蓝图相对位置刚性平移落位——**不旋转、无视回归线**，东西向格距按锚点纬度做 1/cos 补偿，任意纬度不变形、不碰撞，跨回归线零跳变。
- **水面下的油井自动跳过**：按海平面半径（`max(planet.waterHeight, realRadius)`）过滤，井位低于海平面的不摆，状态行汇报「水下跳过 N」。
- **配套电网（公共模块 `PowerGridKit`，4.4.3 起用蓝图自带感应塔）**：抽油蓝图每张印章含一座**电力感应塔（2201）**，就地给整条产线供电——**不再每井另摆卫星配电站**。摆完印章后，把各印章感应塔坐标建**中继数加权最小生成树**（球面弧长、优先少中继）：按原生电力规则「两节点连结距离取大」判连，塔↔塔按感应塔小连结距离、塔↔中继按配电站大连结距离（53.5m）；超距树边等距补**中继配电站（2212）**，让全星球油井感应塔合成**一张网**，并自动并入附近你已有的电网。步长安全系数 0.88（与大矿机一致）。
- **原生权威校验 + 缺料落白影**：每个点位走游戏原生建造校验，可摆就摆、缺料转虚影（蓝图模式）等物流补建；萃取器自动绑定油井。分帧求解（每帧约 6ms）不卡游戏，摆完弹提示汇报「N 口井（自带感应塔）+ N 中继配电站 / 水下跳过 N」。
- **查重跳过**：井位附近已有建筑（含已摆过的萃取器）自动跳过，重复执行只补缺。
- 勾选状态写回 `DSPBlueprintOffset.cfg`；快捷键随大矿机筛选窗口（Ctrl+Shift+T，可在「快捷键修改」页改）。

---

### 29. 自动航路

![自动航路页签：立即配发 / 恢复官方默认 / 自动配发 / 忽略气态采集站 / 轮询倍率 / 自有航路列表](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-29-auto-route.png)

工具箱主窗口第 5 个页签「**自动航路**」。没有快捷键、没有独立浮窗——入口只有页签上的两个按钮和两个开关。

- **它做什么**：扫描全星系星际物流塔的供需，对「同一物品有星球产出、另有星球在要」的组合，自动在 `GalacticTransport.astro2astroRoutes` 里增删**星际航路**（星际塔之间直接派船，不经中转）。**只增删自己创建的 `[auto]` 航路**，你手动连的航路一条都不动。
- **立即配发（左按钮）**：按当前供需跑一轮，缺的补、多余的删；结果行汇报「新增 N / 移除 M」。
- **一键回官方（右按钮）**：清除全部 `[auto]` 航路、调度倍率归 1、自动关——一条命令回到原版状态，手动航路照旧。
- **自动配发（开关，默认关）**：打开后每 30 秒（1800 tick）自动跑一轮，只动自有航路。**打开的那一刻会先立刻跑一轮**，不用等周期。
- **忽略气态采集站（开关，默认开）**：开着时采集站**不当供应源**（它们只负责把气态/轨道资源凑成一队发回来），关掉就让它们也直接参与星际配对。注意「忽略」只是不当供应源，≠ 不去气态拿货——需求侧点满照样有航路。**这个开关一动会立刻重算一轮**，当场就能看到航路增减。
- **轮询倍率 1~10**：只放慢物流塔的**派船轮询间隔**（原生 `FramingDispatchTime` 的取模周期 ×N），不改航线本身、不改运输量；越大越省 CPU，代价是船出发得慢。1 = 原生。
- **航路列表**：一次可见 36 行、整页 848px（屏矮/界面放大时自动收窄，最少 6 行）；**按实际条数动态补行（硬上限 400）**，标题显示「自有航路（共 N 条）」或「（N / M，可滚动）」，每行是「供应星球 → 需求星球 · 物品名」——全部自有航路都能翻到。
- **配置与让位**：三项设置存在 `DSPBlueprintOffset.cfg` 的「自动航路/AutoRoute」下；

---

### 快捷键一览

| 快捷键 | 功能 | 默认 |
|---|---|---|
| F9 | 传送带间距 开/关 | 开 |
| Alt+5 | 工具箱窗口 开/关 | 关 |
| Alt+W | 无碰撞摆放 开/关 | 关 |
| Alt+A | 隐藏建筑模型 三态循环 | 显示 |
| Alt+N | 星球指北针 开/关 | 开 |
| Alt+M | 统计信息显示 开/关 | 开 |
| Alt+B | 建造秒完成 开/关 | 开 |
| Alt+U | 蓝图回归线自由摆放 开/关 | 关 |
| Ctrl+Shift+K | 悬停坐标 开/关 | 关 |
| Ctrl+Shift+J | 蓝图拖拽碰撞对齐 开/关 | 关 |
| Ctrl+Shift+M | 一键填埋/恢复矿脉 | — |
| Alt+X | 传送带切割 | — |
| Alt+V | 悬浮传送带（建造模式） | — |
| Alt+V | 蓝图快速偏移/线性变换输出（蓝图框选模式） | — |
| Alt+C | 传送带定高输入框 | — |
| 按住 Ctrl+Alt | 分拣器伸入 | 开 |
| 拉带时按住 Shift | 保持当前高度 | 开 |
| Ctrl+Shift+X | 星球透视开关 | 关 |
| 按住 Alt+Y + 左键 | 地下建筑清理（透视时） | — |
| 按住 Shift+Ctrl + 左键 | 批量拿取传送带货物（含爪子链+上游） | — |
| Ctrl+Shift+T | 大矿机全球自动摆放 + 油井自动摆放（弹出类型筛选窗口，确认后开始） | — |
| Ctrl+Shift+H | 自动研究队列 开/关 | 关 |
| Ctrl+Shift+Y | 自动黑雾农场 模式选择窗口 | — |

所有快捷键都能在游戏内「快捷键修改」页改（格式：键名用 KeyCode 枚举名，+ 分隔，顺序随意，例如 `LeftAlt + N`、`K + LeftShift + LeftControl`），改完立即生效并写回 cfg。

---

### 配置文件

各功能的 cfg 保持原模组的位置与文件名：

1. `BepInEx/config/TropicBeltSpacing.cfg` —— 间距相关的所有细项（蓝图安全、垂直抽稀、远距延伸、强制连接、日志等）
2. `BepInEx/plugins/DSPMiaoToolbox/DSPBlueprintOffset.cfg` —— 蓝图工具箱、统计信息显示、指北针、无碰撞、隐藏建筑、秒完成、星球透视/地下清理、批量拿取、大矿机全球摆放、筛选删除、自动研究队列等合并版新增功能
3. `BepInEx/config/dsh.hovercoord.cfg` —— 悬停坐标
4. `BepInEx/plugins/DSPMiaoToolbox/DSPBPColliderSnap.cfg` —— 蓝图拖拽碰撞对齐
5. `BepInEx/config/BPTropicFree.cfg` —— 回归线自由摆放

r2modman 的 Config editor 可以直接编辑 2 号和 4 号（在 DSPMiaoToolbox 模组目录下）。统计范围、时间档、各快捷键、地下清理判定层数也可以直接在游戏内悬浮显示和「快捷键修改」页改，效果与改 cfg 完全相同。

**界面渲染层**：2 号 cfg 里「UI/界面 界面渲染层（UI/Mode）」可选 `UGUI`（默认）或 `IMGUI`——工具箱全部界面（主窗口、筛选窗口、偏移窗口、定高/悬浮带输入框、悬停坐标、指北针、统计覆盖层）默认走 UGUI 渲染。UGUI 是保留模式渲染：UI 元素持久存在、只在变化时重建网格并批量合批交给 GPU，静止时近乎零 CPU 开销（旧 IMGUI 每帧都要在 CPU 上重新布局/排字/生成顶点）；因此文字更清晰、天然支持高分辨率，界面本身不再影响游戏帧率。如个别界面在你的机器上显示异常，可整体切回 `IMGUI`（经典原版渲染），设置立即生效、无需重启。单个界面渲染异常时也会自动回退到 IMGUI，不影响其它界面。

---

### 兼容性

- 与 LongerBelts 等改传送带路径的模组兼容（间距逻辑会自动接管其路径生成，可用 `UseVanillaGridPath` 关闭接管）。
- 与 DeliverySlotsTweaks 兼容：自动接管其背包替换，建造师模式/秒完成正常工作。
- 合并模组的补丁目标互不重叠，合并后行为与分开安装完全一致。
- 与 NebulaMultiplayerMod 有兼容问题，联机会导致【数据不同步】。

---

### 从源码构建

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Zip
# 可选参数：
#   -GameDir "X:\...\Dyson Sphere Program"
#   -BepInExCore "X:\...\BepInEx\core"
```

---

### 已知的小事项

- 统计信息显示在飞离星球（太空/星系视图）时仍会显示，此时如果范围选的是「当前星球」会自动按统计全星区兜底，落回星球后恢复。
- 无碰撞摆放会保留游戏对「物流运输站相隔太近」的判定：即便开启无碰撞，物流站间距过近时依然会被拦截（TowerTooClose 检查保留）。
- 蓝图安全模式的间距模式下，如果拉带距离特别短且不在整数格上，会强制直连一节短带（可在 cfg 关闭 ForceConnectTooClose，改为直接失败）。
- 隐藏建筑模型后，被隐藏的建筑不可被鼠标选中是刻意设计（方便点击被挡住的设施）。
- 机甲无碰撞开启时会顺带能穿过敌人（玩家和实心建筑同在碰撞层 12，Unity 层级机制所限）。

</details>

<details>
<summary><b>🌐 English</b>（click to expand）</summary>

## English

### Hi there

I'm MiaoMiaoOnTheRoad (Douyin@MiaoMiaoOnTheRoad), a Dyson Sphere Program player obsessed with extreme-dense blueprint layouts.

This toolbox had no grand ambitions at first: several small mods had overlapping features and configs scattered everywhere, so I merged them into a single DLL to keep things manageable. Then the "wouldn't it be nice if this were a little smoother" moments kept piling up during play, and I just kept writing them in — that's how it grew into this all-in-one pack: belt spacing, blueprint toolbox, drag alignment, free placement across tropics, hover coordinates, no-collision placement, hide buildings, planet compass, stats overlay, precise belt height, hover belt, instant build, builder mode, belt cutter, vein burier, sorter advance, planet x-ray, underground cleaner, belt cargo grab, and giant miner global placer — all in one package.

If this mod helps you, please follow me on Douyin! ❤❤❤❤❤
Some ideas were borrowed from great modders like Soar and Shi Sang — many thanks to them all! In particular, the instant-build batching and the "reset planet / filter demolish" flow are derived from Soar's (soarqin's) DSP_Mods code (MIT, see THIRD-PARTY-NOTICES).
The UI follows the game language (Chinese/English). Requires BepInEx 5.4.17.

All feature toggles and hotkeys live in the in-game "Miao Blueprint Toolbox" window (Alt+5). Changes apply instantly and are written back to each module's cfg file — no game restart needed. Some buttons are colour-coded for readability — no misclicks while running repetitive belt routes :)

---

### Recent updates
- **Fix post-build model clipping + global minimum-substation grid rebuild (4.4.9)**: a player reported model collisions after building. Root cause confirmed — the oil grid's relay-substation placement previously checked **only relay-to-relay spacing + water level, never collision with existing buildings (the stamp ghosts)**, so after the spacing was relaxed (4.4.7) a relay could land right on top of a PLS / belt (simulator showed up to 6 substation×PLS clips, the closest only 0.7 m). Relay placement now has **anti-clipping**: snapshot every placed building's (entity + ghost) build colliders into an obstacle set, test each relay spot for OBB overlap, and if it hits a building **probe perpendicular to the route at 2.5 / 5 / 7.5 / 10 m to either side for a free spot** (a lateral offset does not break the minimum-spanning-tree connectivity); the PLS power fallback likewise probes outward 6 → 22 m. On top of that the grid was rebuilt into a **single global minimum-substation pass after all placement finishes**: the oil stamps and giant miners each finish their own placement, then a global post-pass computes the whole grid (Tesla towers + substations + relays as one minimum spanning tree) and **auto-builds the power nodes at the end** to trigger native linking; terrain-caused islands are handled by a **lateral detour around obstacles** (when the straight line is blocked by water / steep slope / buildings, sidestep along the perpendicular arc to find solid ground and rejoin the main grid) plus **redundant-island cleanup**, and a **near-ring fallback** guarantees miners on steep / flooded spots are still covered. Simulator-verified (Microscopii β-4, both 0.88 and 0.98 margins): **0 power-node clips, 0 real clips** (the 68 remaining overlaps are all stamp-internal belt→PLS port connections — benign blueprint design, distinguished via direct / 2-hop connection checks), the grid is still **one network, 0 isolated**, all 17 PLS powered, 34 miners with 0 unpowered, zero exceptions; oil regression 25/25, giant-miner suite 10/10 and combined regression 7/7 all pass.
- **Relay-spacing margin relaxed via iterative tuning: 4 fewer substations, still one grid (4.4.7)**: relaxed the relay-spacing safety margin from 0.88 step by step with repeated simulator trial-and-error (14 steps spanning 0.88 → 1.04) to find the widest spacing that still yields one power grid. Measured: **0.98 / 0.99 / 1.00 all give the minimum substation count on one network; 1.01+ breaks into multiple networks**. Chose **0.98** — saves exactly as much as 1.00 but keeps ~1.2 m of chord headroom to absorb placement offsets, so it is more robust across terrain. Combined-scenario substations drop **74 → 70 (4 fewer)**, oil relays 37 → 36, still **87 power nodes on one network, 0 isolated**, 34 miners with 0 unpowered, zero exceptions. Also added a `PowerGridKit.MarginOverride` tuning hook + `SetGridMargin` test hook for future fine-tuning.
- **Power grid auto-built into one network: place and it's a single grid, no more "click a tower and see N grids" (4.4.6)**: the power nodes (Tesla towers + relay substations) the oil/giant-miner passes place used to be **ghosts**, and a power node only triggers the native auto-link when it is **built** — so if you built the towers/miners while the relays were still ghosts, each tower was its own island (simulator: building only the 17 Tesla towers with relays left as ghosts = **17 networks**; building the relays too = 1 network). Now at the end of placement the toolbox **drives the native `BuildFinally` to immediately build every already-paid power ghost**, merging the whole planet into **one power grid** on the spot; unpaid ghosts (`itemRequired>0`) are left for you to supply materials (never force-built), and production buildings (extractors/belts/PLS) stay ghosts for native construction. Verified in the simulator (Microscopii β-4): 17 oil wells placed = **1 network immediately** (54 power nodes, 0 isolated); oil-then-giant-miner combined = **91 power nodes on 1 network, 0 isolated**, zero exceptions.
- **Oil-well Tesla towers now part of the giant-miner grid computation: the two grids truly become one (4.4.5)**: the giant-miner grid calculation used to recognise only satellite substations (2212), so the **Tesla towers (2201) the oil blueprint stamps down were left out of it** — on a planet where you place oil wells then giant miners, the miner pass neither knew a Tesla tower already covered some miners (it placed a redundant substation) nor connected its own substations to the oil grid (the two grids stayed separate islands). Now **every power node already on the planet (2212 substations + 2201 Tesla towers, including the oil blueprint's own) is included**: ① coverage sharing judges by each node's **own cover radius** (Tesla tower 10.5 m / substation 26.5 m), so a miner already inside an oil Tesla tower's coverage is skipped; ② the relay MST **pre-seeds these existing nodes as anchors already in the tree**, so new substations connect straight into the existing grid (including the oil grid) and relays are added only for the new stations — never duplicated between existing nodes — so the relay count only goes down, never up. Verified in the simulator (Microscopii β-4, 17 oil wells placed first then 34 giant miners, no reset in between): **all 17 oil Tesla towers share one network with the giant-miner grid, 0 isolated**, 34 miners with 0 unpowered, 28 relay waypoints (same as without oil — anchoring added none), zero exceptions; standalone giant-miner and oil regressions both unaffected.
- **Oil-well PLS power fallback: a lone planetary logistics station gets one nearby relay so every station is powered (4.4.4)**: the blueprint's Tesla tower actually has a cover radius of only **10.5 m**, while the PLS (planetary logistics station, 2103) sits about **13–14 m** from it — so the PLS was never powered by the Tesla tower directly, but by a nearby relay substation (2212, 26.5 m cover). The relay walk only guarantees tower-to-tower connectivity, so an occasional PLS ends up far from every relay and loses power. After stamping, the toolbox now **checks each PLS against every power node's coverage** (projecting points onto the reference sphere and measuring chord distance exactly like the native PowerSystem, and **counting all existing power nodes on the planet — including the giant miner's earlier relays/Tesla towers, both built and ghost — as coverage sources** so it doesn't misjudge a station as lone and waste a tower): only a genuinely uncovered PLS gets one nearby relay substation (preferring a 6 m push outward away from the Tesla tower into open ground, then an 8-direction tangent-plane probe). Verified in the simulator (Microscopii β-4, 20 wells / 17 above water): **all 17 PLS powered**, only **1** truly-lone station needed a relay (31 relays total = 30 walk + 1 fallback), 17 Tesla towers on one network with 0 isolated, zero exceptions. **The "no dedicated PLS power" intent is unchanged** — the PLS is not a grid node and no per-well station is placed; only a truly-lone station gets a fallback.
- **Oil-well grid now powered by the blueprint's own Tesla towers — no more per-well satellite substation (4.4.3)**: every pump-blueprint stamp already contains a **Tesla tower (2201)** that powers the whole production line in place, yet the toolbox used to also place a satellite substation next to each well — pure duplication. The **per-well satellite substation is now removed entirely**: the power nodes are the Tesla towers the blueprint stamps down, and satellite substations (2212) are used **only as relays between towers**. Connection follows the native power rule (two nodes connect at the **larger** of their connection distances), so tower↔relay connects at the substation's large distance (53.5 m) while tower↔tower uses the Tesla tower's small distance; the relay-count-weighted MST distinguishes the "tower-to-tower direct threshold" from the "tower↔relay step", filling over-distance tree edges with evenly-spaced relay substations to wire **all the planet's oil-well Tesla towers into one grid**. Verified in the simulator (Microscopii β-4, 20 wells / 17 above water): each stamp carries 1 Tesla tower (17), **0 per-well satellite substations**, only 30 relay substations; after construction **all 17 Tesla towers share one network, 0 isolated**, zero exceptions; giant-miner regression unaffected.
- **Oil-well grid and giant-miner grid merged into one computation (4.4.2): shared substations, even fewer placed**: previously the oil-well and giant-miner grids were computed separately — oil used "one station per well", the giant miner used "coverage sharing", two independent code paths whose parameters had even diverged (oil step 0.85 / plain-arc MST, miner 0.88 / relay-count-weighted MST). A shared power-grid module `PowerGridKit` now serves both with the same **coverage-sharing + relay-count-weighted minimum spanning tree**: ① oil wells also use coverage sharing — a "midpoint of two wells" shared station is tried first (one station covers several wells, automatically clear of the stamps), with a behind-the-well fan probe as fallback, and wells already inside an existing substation's coverage (including ones the giant miner placed) are skipped; ② step unified to 0.88 and MST unified to relay-count weighting; ③ **cross-feature reuse** — on a planet where you place giant miners then oil wells (or vice versa), the later pass automatically reuses the substations the earlier one already placed instead of duplicating them. Verified in the simulator: 20 oil wells → **16 primary substations** (4 saved by sharing) + 27 relays, all powered, zero exceptions; giant-miner regression 34 miners → 22 primary + 30 relays, 0 unpowered, one planet-wide network, behavior identical to before the merge.
- **Optimized giant-miner "automatic satellite substation": coverage sharing, fewer substations**: previously every miner got its own substation, so clustered miners meant clustered (wasted) substations. Now it uses **coverage-sharing greedy placement** — miners already within an existing substation's coverage are skipped; a new substation is preferentially placed at the **midpoint that covers two miners at once** (power coverage radius 26.5 m, so two miners ≤53 m apart can share one), with a 24-direction ring fallback that picks the spot covering the most miners. Verified in the simulator (grassland + Pandora 4th star, 28 miners): primary substations dropped from 27 to **24**, **0 miners left unpowered**, zero exceptions; the denser the miners, the more it saves. The power-relay spacing was re-checked against the native connection distance (53.5 m) with a safe margin, so the grid stays connected.
- **Auto route (tab 5)**: scans the supply and demand of every interstellar logistics station across the star system and, for each "one planet produces an item while another wants it" combination, **automatically adds/removes interstellar routes between logistics stations** (station-to-station direct dispatch, no transit), touching only its own `[auto]` routes and **never deleting a manual route**. Two buttons — "Assign now" runs one pass against current supply/demand (adds what's missing, removes the surplus, reports added/removed counts) and "Restore vanilla" clears all `[auto]` routes back to stock; two toggles — "Auto assign" runs a pass every 30 seconds (default off, runs one immediately when switched on) and "Ignore orbital collectors" keeps collectors from being supply sources (default on; note this ≠ not fetching from gas giants); plus a "dispatch multiplier 1~10" that lengthens the dispatch interval to save CPU. **Flipping a toggle re-runs a pass in the same frame**, so route changes appear at once with no waiting for the cycle. The route list shows **36 rows at once** and grows rows on demand (hard cap 400) so every own route is reachable, shrinking to fit on short screens or with UI scaling so the window never leaves the screen.
- **New "Oil well auto-placement" (merged into the giant-miner filter window)**: the Ctrl+Shift+T filter window gains an "Oil wells (pump blueprint)" checkbox — tick it and Confirm, and the toolbox stamps a "14k dual-outlet pump small-tower" production blueprint onto **every oil well** on the planet (extractor + storage tank + interstellar logistics station + 2 sorters + belts + **Tesla tower** = 14 buildings, rigidly translated per well with the **extractor as the anchor**, **no rotation, tropic lines ignored**, no deformation or collision at any latitude); **oil wells below sea level are skipped automatically** (the status line reports the skip count); power comes **straight from the blueprint's own Tesla tower** (no per-well satellite substation anymore), with satellite substations used only as relays between towers, and a relay-count-weighted minimum spanning tree wires **all the planet's oil-well Tesla towers into a single power grid** (shared module `PowerGridKit`). Out-of-material spots become ghosts, construction goes through the vanilla pipeline, and solving is frame-sliced so it never stutters. Verified in the simulator: 20 wells / 17 above water → 17 stamped each with 1 Tesla tower + 30 relays, **0 per-well satellite substations**, all 17 Tesla towers on one network with none isolated, 17 extractors built natively, zero exceptions.
- **Merged "Orbital collector auto-placement" (formerly the standalone DSPGasCollectorPlacer 1.0.0)**: places orbital collector ghosts on evenly-spaced points of the current gas / ice giant's orbit (latitude-band self-avoiding lattice + golden-angle spiral fallback), assembled by construction drones; frame-sliced so it never stutters, with a session guard. **The standalone floating panel and its Ctrl+Shift+G hotkey are gone** — the controls (count 40~494 input + Apply, Start placing / Cancel buttons, planet hint and status line) now live directly in the toolbox main window's "Hotkey settings" page and are driven by buttons; the count is stored in `DSPBlueprintOffset.cfg` under "气态采集站摆放". When the standalone DSPGasCollectorPlacer is installed, the toolbox takes over (disables its floating panel and hotkey) so you operate everything from the toolbox. Wired into both the IMGUI and UGUI render layers. The "Reset all hotkeys" button now sits at the very bottom of this page.
- **Auto research queue fixes (three confirmed bugs, verified by headless A/B simulation)**: ① **The final level of the stress tech was never enqueued** — the demand formula subtracted the current level and then subtracted the "currently researching" tech again, but the in-flight entry is already counted in the queued count, so it was deducted twice: with only the last level left the demand computed to 0 and it never entered the queue, and while researching one level was always missing; it is now `maxLevel - curLevel + 1 - queuedCount`, matching vanilla semantics. ② **Upgrade-fill wrongly excluded "last-level-only" techs** — the `curLevel >= maxLevel` filter also dropped the final level of multi-level techs and every single-level tech, so they were never filled even as the sole candidate; the filter is removed and vanilla `CanEnqueueTech` is the only gate. ③ **Enqueue log level off-by-one** — the logged level was one higher than the level actually enqueued (enqueuing level 1 showed Lv2/2); it now reports the new entry's real level.
- **Code-audit fixes (five confirmed bugs)**: ① **The Nebula respawn shield was never actually installed** — detection matched the r2modman package name "NebulaMultiplayerMod" as a substring, but Nebula's real assembly names are NebulaModel/NebulaNetwork/NebulaPatcher/NebulaWorld, none of which contains it, so detection was always false; it now matches the "Nebula" prefix, making the 4.3.4 multiplayer death-respawn crash fix actually take effect. ② **Tropic belt spacing: old-config direction migration never ran** — BepInEx's Bind saves immediately when binding a new key, so re-reading the "source version" from disk always returned the just-written current version and the pre-1.0.4 reversed defaults (equator 1.6 / pole 1.8) were never corrected; the gate now uses the marker-presence flag captured before binding plus the old marker value adopted at bind time. Configs already stamped by 4.2.72–4.3.4: delete the ConfigVersion line in TropicBeltSpacing.cfg and restart to trigger the correction. ③ **Belt-height / blueprint-offset windows showed mixed languages after a game language switch** — static text (title, axis labels, buttons) was written only at window build time and stayed in the old language while dynamic lines followed every frame; both windows now subscribe to the font-rebuild broadcast and rebuild on language change. ④ **Hotkey parsing now rejects combos with more than 4 modifiers** — the combo fingerprint only encodes the first 4 modifiers, so a 5-modifier combo collided with the "same main key + first 4 modifiers" combo and they shared press state, triggering each other. ⑤ Filter-demolish progress "（失败 N)" paired a full-width Chinese opening bracket with a half-width closing one; brackets are now paired per language.
- **Fixed the null-reference crash on death-respawn when playing with Nebula (multiplayer)**. `0.10.35` moved the respawn animation logic back into `ArmorWreckage.RespawnLogic`, but Nebula 0.9.x still runs its old inlined copy inside a prefix on `MechaArmorModel.WreckagesRespawnLogic` without null checks — at respawn the mecha is in wreckage state, so `partModels/boneModels[armorId]` can be null, throwing `NullReferenceException` (`at WreckagesRespawnLogic_Prefix [0x00076]`) and breaking the respawn flow. The toolbox now ships a "Nebula wreckage respawn shield": it takes over that method at a higher priority, null-checks every wreckage, then calls the vanilla `RespawnLogic`; a wreckage with a missing model just skips its own animation. Nothing is patched when Nebula is absent, and the cfg entry `Compatibility Shield / Nebula Wreckage Respawn Shield` can turn it off.
- **Fixed the Harmony error when patching `TickSkillLogic`**. The old transpiler passed a `CodeInstruction` as the operand of the branch it inserted, so Harmony failed while emitting the method with `The operand is none of the supported types!`. It now uses `ILGenerator.DefineLabel()` for a real label (the return label is fixed before the transpiler runs), and the patch loads normally — look for "TickSkillLogic 判空补丁已挂载" in the log.
- **Settings are no longer reset when updating the mod**. r2modman installs/updates a mod by deleting the whole `BepInEx\plugins\<mod folder>` and unpacking the new package, which used to take the cfg stored in the plugin folder with it (`BepInEx\config` is untouched). The plugin cfg is now mirrored to `BepInEx\config\<name>.cfg.bak` as soon as it changes (within 1.5 s, plus once more on exit), and on startup, if the plugin-folder cfg is gone, the newest `.bak` is restored automatically — only newly added keys are filled in, existing values are kept.
- **New "persistent status banner"**: a lightweight status strip at the bottom-center of the screen — white "No-collision ON — press Alt+W to disable" while no-collision placement is active, yellow "Hidden buildings: ××× — press Alt+A to cycle" while hide-buildings is in effect; the banner text follows the current hotkey in real time (cfg key changes apply instantly), it is purely visual with no sound, and it auto-hides when both features are off or you return to the main menu.
- **New "Auto dark-fog farm"**: Ctrl+Shift+Y (or the new "Auto farm" tab in the toolbox window) opens a collection-mode picker with four modes — none (defense ring only) / distributor collects all / small tower collects all / small tower collects the 6 fog materials only — each with a real-layout thumbnail; picking one instantly builds the whole farm at Icarus's station (single-piece full-ring blueprint with zero belt gaps, rigid high-latitude placement without deformation, already-built spots skipped, white ghosts when out of materials, sorter connections auto-linked afterwards).
- **Ranch ring auto-widens across tropic lines: radius +0.5 cells (46.5→47) when the coverage contains one**: the true circle is unchanged, plus a new check — sampling 33 points across the ring's latitude span (beacon latitude ± ring radius in radians) and comparing `DetermineLongitudeSegmentCount` row buckets against the beacon's: if any sample differs (i.e. the coverage contains a tropic line / row-bucket boundary), the radius is automatically widened to 47 cells before building; the completion toast and log note "tropic line detected, radius widened to 47 cells".
- **The ranch ring is now a true circle (N-S width first, E-W width taken from it)**: the row-width ellipse still wasn't a circle in the user's test. Final approach per the user's instruction: use the north-south pitch (constant 1.2588 m at every latitude) as the base and take the east-west pitch as the same value, dropping the site row-width compensation — the ring is now a standard 46.5×1.2588 ≈ 58.4 m circle at any latitude, with constant diameter, uniform turret spacing, and zero kinks across tropic lines. Note: high-latitude platform rows are wider than at the equator (the game grid's own stepping), so the circle no longer hugs the east/west platform edges — edge-hugging and a true circle are mutually exclusive, and the user chose the circle.
- **Ranch ring now uses the same math as "free placement across tropics", restoring a smooth circle across tropic lines**: The earlier per-latitude-row sampling hugged the platform edge but the east-west pitch stepped at every tropic boundary, leaving kinks and sudden turret-spacing changes in the ring (confirmed by the user's screenshot). The ring points are now parametrized in continuous longitude/latitude radian space, reusing the toolbox's BPTropicFree size-lock math: east-west arc = cell arc / cos(point latitude) — since 1/cos is continuous, crossing tropic lines causes zero jumps and zero kinks; the site's east-west row-width ratio (pEw/pNs, one table lookup at the beacon's latitude) is folded in as a constant so due-east/due-west still touch the platform's east/west edge midpoints (46.5 × center-row pitch), due-north/south = 46.5 × N-S pitch, intermediate directions transition smoothly, and the equatorial band degenerates to a perfect circle.
- **The ranch ring now samples the grid pitch per latitude, so crossing the tropic boundaries no longer shrinks it**: the earlier ellipse used a single pitch measured at the beacon's latitude, but the ring's north/south ends cross tropic boundaries (the latitude-row borders where `DetermineLongitudeSegmentCount` steps to a new row bucket) — the platform cells on those northern rows are wider (75°→1.63 m, 76°→1.92 m), so a closed-form ellipse fell short there again. The ring is now built by marching through grid space: each direction walks 46.5 cells from the beacon, re-reading the local east-west pitch every quarter cell (formulas identical to the game's SnapTo), so the ring follows each latitude row's platform edge; due east/west/north/south are unchanged from before.
- **Ranch ring default 46 → 46.5 cells (half-grid configs supported)**: the ellipse semi-axes now land on the centers of the outermost platform cells (cell centers sit on half-grid offsets), so laser turrets fill the platform edge instead of sitting one ring inside it; the config now accepts half-grid values (e.g. 46.5), and configs still on the old defaults (45/46) are migrated to 46.5 automatically (user-customized values are untouched).
- **Fixed the dark-fog ranch ring shrinking at high latitudes (46-cell ring is now a 46-cell ellipse)**: decompiling `PlanetGrid.SnapTo` / `DetermineLongitudeSegmentCount` proves the player-visible platform grid has different pitches on the two axes — north-south is a constant 1.2588 m, while east-west is quantized per latitude row (45°→1.111, 50°→1.346, 70°→1.433, 75°→1.626 m, up to 2.19 m near the poles). A 46-cell platform laid at high latitude is therefore much wider than at the equator, and a circular ring (whether pitched by `CalcLocalGridSize` or a fixed 1.257 m) could never fill it — the east-west span came up to ~10 cells short. The ring is now an ellipse: east-west semi-axis = 46 × local east-west pitch, north-south semi-axis = 46 × north-south pitch (formulas replicated exactly from the game's SnapTo math), so it spans exactly 46 platform cells on both axes at any latitude; the power relay now stops at the ellipse edge as well.
- **One-click collect now covers the 12/7 surface decorations**: after the Dec 7 game update the new decoration prototypes live in the surface-decoration array (`DoodadManager.doodads[]`, type 3); one-click collect used to iterate only the cosmic-message array (`messages[]`, type 1), so none of the new decorations could be collected. Both arrays are now iterated and collected, cooldown clearing covers surface decorations too, and the button/status text now reads "Collect all messages & decorations". Dark-fog communicators (type 2) are untouched.
- **Auto research queue: anti-idle upgrade fill + stress-tech level wording fix**: when every regular candidate is stuck (frontier blocked by Dark Fog / non-official techs), the engine now analyzes which techs can still be leveled up (multi-level techs below max level, infinite techs) and fills the free queue slots with their next levels using the same ranking — no more idling; admission still goes through the vanilla CanEnqueueTech (level cap / queue capacity / prerequisite counting are all enforced by the game), and the Dyson-sphere stress tech's exclusive queue flow is unchanged. The stress tech's level cap now follows the current game version (in this version it no longer has 6 levels — the extra levels were split out), and all wording/behavior uses "max level" semantics.
- **Fixed the ray receiver calculator showing ~50% on every latitude band of a new save**: the receiver's sampling window changed from "a full year" to "one rotation period (current-season single-day average)" — on fast rotators a full-year average splits day/night equally across every latitude (all bands ≈50%, physically correct but useless for siting), so only the single-day window yields a latitude gradient; tidally-locked planets give identical results in both windows, and the ejector calculator keeps its full-year window. Also fixes the axial-tilt readout being inflated 57.3× (obliquity is already in degrees at generation; the code wrongly multiplied by Rad2Deg) and fixes the mojibake in the manifest description.
- **New "Dyson sphere settings" calculator (UGUI)**: Dyson swarm planning (one-click ~20 uniform orbits), Dyson sphere generation (paste blueprints onto a new layer / delete layers in the background), ray receiver angle calculator (optimal latitude via a 720-tick regression + animated latitude-band bars), orbit ejector calculator (orbit-number pills + annual interception rates), target-planet selection (any planet, no flying around to test), galaxy ranking leaderboard (all sphere-capable planets, high → low).
- **New "Dark-fog ranch" (the standalone AutoFogPen 1.1.6 mod, merged in)**: Ctrl+Shift+Y builds a complete dark-fog lure ring at Icarus's feet in one press — a signal tower right underfoot (pre-configured as the aggro marker: local-star visibility, header detail, height 12.5, radius 1.5, ground+air attraction on, space threats off) + a pylon power grid (one pylon 3 cells out in front of the tower, then relay pylons stepping out at 10/20/30/40 cells) + 40 laser turrets evenly spaced on the ranch ring (default radius 46 cells, auto-adjusted to the planet's real grid size) with supply pylons auto-filled between every 4 turrets. With materials it builds for real; without, the spot gets a white ghost to finish by hand. Toggle/hotkey on the Hotkeys & Toggles tab; 6 striker camps are kept by default so only Strikers spawn; auto-sleeps when the standalone AutoFogPen is installed.
- **One-click collect all message decorations**: a new button on the Hotkeys & Toggles tab collects every cosmic message's decoration straight into your inventory (calls the vanilla TryCollectDecoration with ignore-distance, no per-message approaching; click again freely while the cooldown is zeroed).
- **Mark all cosmic messages as found**: every cosmic message is put through the vanilla "found" flow (the vanilla RegisterDoodadObjFounded is invoked — flags recorded, decoration prototype saved, vanilla auto-pin preference respected; no items are granted), so every unknown "?" on the starmap turns into the proper vanilla "Cosmic Message" marker; decorations are still collected by approaching and using the vanilla "collect" button (instant thanks to the cooldown fix). Default on, cfg「讯息全部标记为已找到」to disable (no hotkey).
- **Instant message reward**: no more ~1-hour collection cooldown after approaching a cosmic message — the decoration can be grabbed right away (the vanilla cooldown lives in DoodadData.decorationReadyTick; pending cooldowns are zeroed every frame, already-collected state untouched). Default on; toggle it on the hotkeys tab.
- **Adapted to the official 0.10.35.29642 update**
- **Auto research queue**: auto-fills the research queue to the official standard (checks every 3 seconds, leaves 1 manual slot, Ctrl+Shift+H toggles, default off)
- **Fixed the crash that always sent the UGUI toolbox window back to IMGUI on first open**: the tab-0 segmented rows (X/Y anchors, rotation, etc.) were built before the shared UI collections were initialized, throwing a null-reference exception that fell the whole window back to IMGUI — the collections are now cleared and rebuilt before both tabs are built, so UGUI rendering actually takes effect.
- **All heavy scans are now multithreaded**: the ground-style histogram of one-click vein bury / restore and the entity scan of the underground cleaner have been upgraded to multithreaded parallel scans (auto-enabled on big planets, serial on small ones, automatic serial fallback on any exception — results are identical to the serial path); together with the filter-demolish building stats and the giant-miner placement solver, every heavy scan / computation in the toolbox now uses all cores.
- **All interfaces upgraded to UGUI rendering**: the toolbox main window, giant-miner filter window, blueprint offset, belt height, hover belt, hover coordinates, compass and stats overlay have all moved to UGUI. Compared with the old IMGUI (immediate mode: every frame the CPU re-layouts, re-typesets and re-generates vertices — 8 persistent interfaces meant a constant CPU tax), UGUI is retained-mode: UI elements persist, meshes are only rebuilt when something changes, and cached text meshes are batched and handed to the GPU — so text is crisp, high-resolution friendly, and the interfaces themselves no longer affect frame rate; a config option switches back to IMGUI ("UI/Interface Interface render mode", effective immediately, and any broken interface automatically falls back so nothing becomes unusable). All buttons now have a press-bounce animation; clicking a numeric field highlights it, shows a bright yellow caret and jumps the caret to the end of the number.
- **New "Giant miner global placer"**: Ctrl+Shift+T places giant miners on every vein across the planet in one go — auto foundation, optional satellite substation, 300% mining speed after completion, fully multithreaded. Auto-sleeps when the standalone mod is installed.
- **New "Filter demolish"**: a funnel button in demolish mode batch-demolishes buildings by type — multithreaded planet-wide scan, type search / select-all, 100% refunds through the vanilla pipeline, frame-budgeted and lag-free. Auto-sleeps when the standalone mod is installed.

---

### Install

Import this package with r2modman / Thunderstore Mod Manager, or drop the whole `BepInEx/plugins/DSPMiaoToolbox/` folder into the game's `BepInEx/plugins/`.

To update, just overwrite the DLL. All cfg files are backward compatible; migrations run automatically (hotkey splits, default changes, etc.) and never overwrite keys you customized yourself.

---

### All features

1. Belt spacing (toggle with F9)
2. Blueprint toolbox (Alt+5 toggles the window)
3. Quick blueprint offset output (Alt+V in blueprint mode)
4. Blueprint drag collider alignment (Ctrl+Shift+J toggles)
5. Hover coordinates (Ctrl+Shift+K toggles, default off)
6. Free placement across tropics (Alt+U toggles, default off)
7. No-collision placement (Alt+W toggles)
8. Hide building models (Alt+A, 3-state cycle)
9. Planet compass (Alt+N toggles, default on)
10. Stats overlay (Alt+M toggles, default on)
11. Toolbox quick button
12. Precise belt height (Alt+C)
13. Hold Shift while pulling belts to keep height
14. Hover belt (Alt+V) [remake]
15. Instant build (Alt+B toggles, default on)
16. Builder mode (free building)
17. Belt cutter (Alt+X)
18. Vein burier / restore (Ctrl+Shift+M)
19. Sorter advance (hold Ctrl+Alt)
20. Planet x-ray + underground cleaner
21. Belt cargo grab (hold Shift+Ctrl + left-click)
22. Giant miner global placer (Ctrl+Shift+T opens the vein-type filter window)
23. Filter demolish (funnel button in demolish mode; batch-demolish by type)
24. Auto research queue (remastered engine: strict vanilla "blue researchable" standard + official material-chain suggestions + early-game production techs first; tiers material → blue → red → yellow → purple → green → white + strict tier waiting (a lower tier is fully researched before a higher one starts); user-specified in-tier priority table and matrix consumption; global priority groups carrier engines > cargo capacity > mecha core > blueprint; auto-fill every 3 s leaving 1 manual slot; dark-fog and task techs excluded; Ctrl+Shift+H toggles, default off)
25. Cosmic message helpers (mark-all-found / instant collection cooldown / always-on starmap markers; no hotkey)
26. Auto dark-fog farm (Ctrl+Shift+Y opens the collection-mode picker: defense lure ring + distributor/small-tower collector ring; "Auto farm" tab in the toolbox window; default on)
27. Dyson sphere settings calculator (swarm planning / sphere generation / ray receiver angles / orbit ejector angles; target-planet selection + galaxy ranking; UGUI)
28. Oil well auto-placement (merged into the giant-miner filter window Ctrl+Shift+T: per-well pump-blueprint stamping + skip underwater wells + powered by the blueprint's own Tesla towers with satellite substations only as relays, shared module PowerGridKit)
29. Auto route (toolbox tab 5, merged from the standalone DSPAutoRoute: auto add/remove interstellar logistics routes from current supply and demand, dispatch multiplier 1~10, ignore-orbital-collector toggle, one-click restore to vanilla; only its own [auto] routes are touched, manual routes are never removed; the route list shows everything; toggles take effect immediately; default off)

All of the above hotkeys can be freely changed.

---

### Features, one by one

Each entry below covers: what it does, how to use it, the default hotkey, and what can be tuned.

**1. Belt spacing (toggle with F9)**
Automatically enlarges belt node spacing while pulling belts — fewer belts for the same distance, saving materials and buildings.

![Climb spacing nodes (layer 0 → 0.37)](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-1-belt-spacing.png)

- Default "free spacing" mode: 1.6–1.8 local grids per segment, each ≤ √5.3 m (2.302 m — the vanilla hard limit minus a 3 cm margin), so blueprints built this way can still be rebuilt in vanilla.
- "Blueprint-safe (integer grid)" mode: strictly vanilla integer-grid nodes only, all spacing in whole grids — for players who want pixel-perfect legal blueprints. Enable via `BlueprintSafe` in the cfg.
- Climbs handled automatically: horizontal spacing shrinks on climbs so 2-grid segments don't hit the TooFar check.
- Vertical thinning (default on): when pulling belts upward, the height difference is split into segments of at most 1.45 grids, each using the game's "direct connect" mechanic — material-saving and clean. Works on slopes too.
- Long reach (default on): vanilla grid walking caps at 256 points (~322 m at 1-grid spacing) and very long belts simply can't be pulled. With this on, over-long belts keep extending at the current spacing up to ~580 m, with the end node landing exactly on target.
- Force connect (default on): when both belt ends land inside the same grid (< 1 grid apart), vanilla absolutely refuses to connect — this builds a short belt to join them anyway; double-tapping R while pulling does something similar.
- F9 toggles all spacing logic at once, and the toolbox "Hotkeys & Toggles" tab has the same master toggle (always in sync). Fine knobs in the cfg: SkipClimb, SkipVertical (hand special terrain to vanilla), LogSpacing (logging), etc. When spacing is OFF, pulling a belt shows a throttled reminder (max once per 10 minutes) so you never wonder why it's off.

**2. Blueprint toolbox (Alt+5 toggles the window)**
Opens the "Miao Blueprint Toolbox" window with the blueprint transform tools. Two tabs: "Tools" and "Hotkeys & Toggles".

**Offset**: translate the whole blueprint along X/Y/Z. Input boxes accept 4 decimals and operations stack (the net offset is tracked). Every operation can be undone with one click via "restore to loaded state".

**Stack**: copies the blueprint into multiple layers along Z; layers are not interconnected. Layer count and per-layer gap are yours to fill.

**Linear transform**: scale on all three axes + rotate around the vertical axis, with anchor presets (centre, first building, etc.). Combined with free tropic placement, this is how you line up a row of assemblers hugging the equator.

**Remove station material lock**: stations saved from sandbox mode with "keep stock" enabled carry that flag inside the blueprint, and pasting into a normal save leaves the lock stuck on. This button clears the keep-stock flag from every logistics station in the blueprint — only that flag; ports, output settings and logistics modes are all left untouched. Remember to click "write back to clipboard" afterwards.

**Number input correction**: the input boxes are very forgiving of Chinese IME artefacts — full-width digits, CJK periods, accidental double dots (`0..25`), zero-width characters pasted in from elsewhere — all auto-corrected. When truly unparseable, it tells you which box failed and what the raw text was.

**Connector repair**: after offset/stack, belt and sorter connections are repaired automatically — duplicate belt segments deduped, opened gaps of 2–4 straight grids refilled, sorters whose span is no longer a 1–3-grid straight line removed. The building cap is also unlocked from the vanilla 255 to 15000.

**Write back to clipboard**: after editing, click this button and the blueprint is written back to the clipboard in its new state — paste it in game and you get the edited version.

![Blueprint toolbox window · offset tools tab](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-2-toolbox-cn.png)

![Blueprint toolbox window · hotkeys & toggles tab](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-2-toolbox-en.png)

**3. Quick blueprint offset output (Alt+V in blueprint mode)**

After box-selecting buildings in blueprint mode, Alt+V opens one dialog — **output order: scale/rotate around the anchor first, then translate along X/Y/Z (grids)**:

- Three input rows: translate X/Y/Z (grids, 4 decimals), scale X/Y/Z (multiplier, 1 = unchanged), rotation (degrees, positive = counter-clockwise).
- Anchors are selectable: X-scale anchor (leftmost/centre/rightmost), Y-scale & rotation anchor (bounding-box centre/left-mid/right-mid/origin), rotation direction × building facing (four choices).
- **One "Output Blueprint" button does it all**: writes the transforms into the current selection and jumps straight into paste mode — vanilla's Use-Now with all transforms applied. Translate only = pure offset output; scale/rotate only = pure transform output; all defaults = quick as-is output.
- Esc cancels; the hotkey is editable on the "Hotkeys & Toggles" tab (default LeftAlt + V). Note: this Alt+V only fires in blueprint box-select mode — in build mode Alt+V is still "hover belt", the two never fight.
- Out-of-range Z rolls everything back with a message instead of leaving a half-edited blueprint.

**4. Blueprint drag collider alignment (Ctrl+Shift+J toggles)**

When dragging pasted blueprints, layout fits by the **real collider corner spans** of the whole group instead of ignoring the ground grid and leaving gaps or overlaps between buildings. Dropping near existing buildings magnet-snaps to their collider edges. The drag-copy cap is unlocked to 15000 — default 99; very large counts will tank your FPS!

![Blueprint drag collider alignment](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-3-drag-align.png)

**5. Hover coordinates (Ctrl+Shift+K toggles, default off)**
While hovering a building it shows: current latitude/longitude, X/Y/Z axis distances to the building, model volume, and nearest collider distance. For same-type towers (wind turbines, storage towers, etc.) it also shows the distance to the nearest same-type collider — very handy for aligning spacing.

![Hover coordinates (model volume / nearest collider)](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-4-hover-coords.png)

**6. Free placement across tropics (Alt+U toggles, default off)**
When pasting, ignores the tropic (latitude 45–48) placement restriction and foundation platform bounds; the blueprint follows the cursor continuously without teleporting. It also applies uniform rigid placement that locks the blueprint's physical size — east-west grid pitch is compensated by 1/cos(latitude) (spherical meridian convergence), so it never deforms or collides at any latitude, with zero jitter across tropic lines. Off by default because it changes vanilla placement rules quite aggressively — Alt+U when you need it.

![Free placement across tropics](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-5-free-placement.png)

**7. No-collision placement (Alt+W toggles)**
While on, buildings ignore collider volumes and can overlap; the mecha walks through buildings too. Blueprint pasting also bypasses collision checks. Manual placement only bypasses when collision is the ONLY failure — missing items or range errors are still blocked normally.

**8. Hide building models (Alt+A, 3-state cycle)**
First press hides all building models, second press also hides sorters, third shows everything again. While hidden, belts, veins, vegetation and blueprint ghosts stay visible, and hidden buildings cannot be picked with the mouse (raycast filtered) — they never block your clicks. Persists across planet changes.

![Hide building models (belts stay visible)](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-7-hide-buildings.png)

**9. Planet compass (Alt+N toggles, default on)**
Purple N + arrow on the planet card at the bottom left, rotating in real time to point at the planet's north pole. The main purpose of this feature is to show at a glance whether an offset is + or −. A debug mode also overlays P/+Y/-Y markers on the minimap for calibration.

![Planet compass (purple N points to the pole)](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-8-compass.png)

**10. Stats overlay (Alt+M toggles, default on)**
Made for watching detailed info of intermediate products while building blueprints — the current version can monitor up to 15 materials at once in a single column. Filtering follows the ★ favourites in the statistics panel. Kill statistics are supported too (some dark-fog farms may want this).

![Stats overlay (doubled font size)](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-9-stats-overlay.png)

The live overlay above the planet card, top to bottom:
- **Time filter** (top row): 1 min / 10 min / 1 h / 10 h / 100 h / Total — six levels matching the panel's time box.
- **Scope filter**: all galaxy / local planet / each system / each planet... — options are **live-synced** with the statistics panel's scope dropdown; choosing here directly switches the panel's scope, and the two always agree. Away from a planet with "local planet" selected, it automatically falls back to all-galaxy for display.
- **Power gen** (cyan) and **power load** (orange): same metrics as the statistics panel. Load is what the grid actually delivered right now, so shortages show up honestly.
- **Favourites column**: items starred (★) in the statistics panel show here — a single column, one row per item: icon + production + consumption, exactly the same numbers as the panel row, up to 15 items. Enemies starred on the kill page (Gun Rider, Marauder, etc.) show as enemy icon + kill count. Items sorted by production+consumption descending, kills by kill count descending. Numbers carry no /min suffix; with no favourite filter selected in the panel, all starred entries show.

**11. Toolbox quick button**
A round 妙 button on the right edge of the planet card (native button clone with hover tip and click sound) toggles the toolbox window. Can be disabled in the cfg.

**12. Precise belt height (Alt+C)**
While pulling a belt, Alt+C opens a height input box; type a height and click Apply (or press Enter) — the whole belt is lifted to exactly that height.
- Up to 4 decimals, applied exactly as typed — no rounding to layers. 3.63 means exactly 3.63 grids.
- Units: "grid" or "meters" (1 grid = 1.3333 m); type a suffix to switch on the fly: `4格` / `4c` = 4 grids, `5m` = 5 m.
- Alt+C again (or Esc) closes the box; enter 0 and apply to return belts to the ground, or exit build mode to disarm automatically.
- While armed, the vanilla belt height keys are taken over; disarm restores them.
- Typing in the input box never leaks keystrokes to game hotkeys.

**13. Hold Shift while pulling belts to keep height**
Hold Shift during the pull and the whole belt stays at the starting height (flat, ignoring terrain); release to return to vanilla. It reads the physical keyboard state, so alt-tabbing for a wiki check or an IME interruption won't silently kill the hold. Cooperates with precise belt height: when belt height is armed, Shift-hold yields, and resumes after.

**14. Hover belt (Alt+V) [remake]**
Hold a belt, hover over any belt cell and press Alt+V: a settings window opens — **it only sets the Z axis of the hovered belt (XY untouched)**. Enter the target Z layer count and click Build (or press Enter): one same-direction belt is generated above/below the hovered cell and finishes instantly.

- **Input = target Z layers, with 0 = the foundation/ground surface right under the hovered belt** — the formula matches the game's "build height" tip exactly (no 0.2 m entity-base offset). Hovering a ground-level belt and typing 3.63 → the belt reads **exactly 3.63** in build height (no 0.15 error); typing -0.5 puts it 0.5 below the foundation (hidden routing allowed). Positive or negative, no clamping.
- **Builds the tier you hold**: holding a mk I belt builds mk I, holding mk II builds mk II, and so on (independent of the hovered belt's tier). The window shows the tier currently in hand.
- **Completely free**: no items are checked or consumed from the inventory or logistics list — it simply builds.
- The only safeguard is a degenerate-input floor (radius ≥ 20% of the planet radius).
- The window shows the hovered belt's **above-ground layers** (same convention as build height) and sea-level Z for reference, plus a version tag to verify which DLL the game actually loaded; the result tip reports the **actual built above-ground layers** (same value build height shows, for direct verification).
- Offsets accept decimals — handy for layered conveyors and bridging over belts.

**15. Instant build (Alt+B toggles, default on)**
When on: under-fed ghosts (e.g. from pasted blueprints) automatically pull the missing items from your inventory and finish as soon as they're complete; manually placed or pasted buildings that were already paid for finish immediately without waiting for drones. Scans in shards every 6 ticks so even huge bases stay smooth.

If starfi5h's DeliverySlotsTweaks is installed, this mod automatically takes over its GetItemCount/TakeItem static replacements, so builder mode and instant build keep working — no more "not enough items" when clicking the build bar.

**16. Builder mode (free building)**
When on, inventory count checks are taken over as 888: building costs nothing and works with an empty inventory, and the build bar always shows 888. Separate from instant build — builder mode handles "free", instant build handles "fast".

**17. Belt cutter (Alt+X)**
Hover over a belt segment and press Alt+X to disconnect it from the downstream belt. The segment itself stays and no items drop — useful to split one long belt into two independent runs.

**18. Vein burier / restore (Ctrl+Shift+M)**
First press buries all veins on the planet (reusing the sandbox's native "reform planet" mechanic, no foundations consumed); second press restores them with reserves unchanged. Automatically sleeps if the standalone PlanetVeinBurier mod is installed.

**19. Sorter advance (hold Ctrl+Alt)**
Note! This feature cannot produce a legal blueprint! You could honestly call it a meaningless feature! I mainly built it to inspect the model size relationships of every building with a sorter attached.

While connecting a sorter to a building, holding **Ctrl+Alt** slides the whole sorter (base + head) 0.27 grid toward the building (configurable) so the head properly reaches into the port. Release to restore. (Since v3.3.7 the default key is Ctrl+Alt — a bare LeftCtrl overlaps the official Ctrl+C copy / Ctrl+V paste lead-in, so pressing Ctrl+C used to trigger the advance; existing configs are migrated once automatically, and keys you changed yourself are left untouched.)

**20. Planet x-ray + underground cleaner**
**Planet x-ray (default Ctrl+Shift+X toggle)**: hides the planet's **surface terrain mesh** so you can directly see veins, foundations, building bases and lower structures under the surface (buildings/veins stay visible). Optionally hides the terrain reform layer, ocean (see underwater), atmosphere and clouds (via cfg). It only toggles renderer visibility — no terrain data is changed, saves unaffected; while x-ray is on the mouse pickup ray is automatically extended (vanilla 480 → 6000) so underground buildings can be clicked from a whole-planet view.

**Underground cleaner (hold Alt+Y + left-click by default)**: with x-ray on, hold the hotkey and left-click the screen — a vanilla confirmation box pops up, and confirming deletes **all buildings below the foundation surface** (the standalone mod judged at layer -1; the toolbox version defaults to **layer -2.1**, ≈2.8 m, to avoid deleting near-surface buildings by mistake).

- **The depth is adjustable in the toolbox UI**: on the "Hotkeys & Toggles" page, the "underground clean depth" box right under the "underground cleaner (hold)" hotkey row (negative = below ground, 0 = foundation/ground surface, 1 layer = 1.333333 m; range -0.05 ~ -100). Applying writes the cfg and takes effect immediately.
- Both hotkeys are editable on the same page.
- Deletion uses the vanilla removal pipeline (RemoveEntityWithComponents) which cleans belt networks / sorters / power references; item refund is optional (cfg).
- Only works on the planet you are on. If the standalone DSPHideSurface is installed, the built-in feature sleeps automatically — keep either one.

![Planet x-ray (see through the foundation mesh from space)](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-19-xray.png)

**21. Belt cargo grab (hold Shift+Ctrl + left-click)**
With an empty hand, hold LeftShift + LeftCtrl and left-click a belt: all cargo on the clicked belt is picked up at once, then the whole transport chain is swept upstream — everything along the way goes straight into your inventory with the vanilla pickup popups.

- **Both upstream edges are followed**: the belt's own input connections (direct upstream plus side inputs), and **sorter pickup ends** — whatever a sorter picks from, that belt and its whole upstream chain get cleared too. Cargo currently clamped in a sorter is grabbed as well.
- The whole walk upgraded to a full "belts + sorters" transport-graph flood fill, capped at 2000 belts as a runaway-loop safeguard.
- Only triggers with an **empty hand** (clicking while holding a build item is left alone, so normal building/pulling is never disturbed); also skipped while typing or when the cursor is over UI.
- Uses the vanilla pickup pipeline (CargoTraffic.PickupBeltItems + TryAddItemToPackage): belt-cargo references are cleaned and proliferation bonuses apply as usual.
- Toggle, modifier keys (default LeftShift + LeftControl), include-sorter-cargo, include-upstream and the walk cap are all configurable in the cfg (DSPBlueprintOffset.cfg, "拿取传送带货物/BeltGrab").

**22. Giant miner global placer (Ctrl+Shift+T opens the vein-type filter window)**
Press **Ctrl+Shift+T** to open the **vein-type filter window** (lists the solid vein types actually present on the current planet, all selected by default — untick what you don't want); click **Confirm** and the toolbox plans and places Advanced Mining Machines across the selected solid veins on the current planet; **Cancel** in the window stops the remaining placements (placed ones are kept). Solving is frame-budgeted (~6 ms per frame) so the game never stutters; a popup reports the count when done. Gas giants simply get a "no veins to mine" tip. When a sweep starts, the "mining speed" of **all built giant miners on the planet** is normalized to **300%** (default configurable in the config file, 100–300).

![Giant miner placement · vein type filter window](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-miner-filter-cn.png)

- **One planet, one sweep**: scans the whole planet, clusters veins by ore type and places one giant miner per cluster.
- **Crosshair-centred**: planning starts from whatever the screen centre (the white crosshair dot) points at.
- **Mixed-type veins handled**: extra ore types at mixed spots are buried temporarily to pass vanilla validation and restored once the machine is placed.
- **Vanilla-authoritative validation**: every candidate spot runs the game's native `CheckBuildConditions` — existing buildings are avoided automatically, legal spots get built, and out-of-material placements become vanilla-style ghosts (blueprint mode).
- **Fully patch-free**: both placement planning and mining-speed normalization are pure runtime API calls — no Harmony patches at all; private members are accessed via reflection, compatible with the 0.10.34+ forced member-visibility checks.
- **Mining speed normalized to 300%**: every sweep start normalizes the "mining speed" of all built giant miners on the planet to 300% (configurable 100–300 in the config file; 100 keeps the vanilla default). It stays alive during the session (checked every 2 seconds and re-normalized when the sweep finishes), so ghosts from this sweep get 300% as soon as they are built. The "Auto-set mining speed of all giant miners on this planet to 300%" button in the filter window normalizes on demand anytime (for ghosts finished long after a save/load, just press the button or start another sweep).
- **Automatic satellite substation (coverage sharing)**: after the sweep finishes, satellite substations are placed by **coverage-sharing greedy** — miners already inside an existing substation's power coverage radius (26.5 m) are skipped; a new substation is preferentially placed at the midpoint covering two miners at once (two miners ≤53 m apart share one), with a 24-direction ring fallback picking the spot covering the most miners (up to 25 m and never beyond the coverage radius; vanilla validation passes → placed, out of materials → ghost, all spots fail → that machine is skipped without affecting the already-placed miners). The denser the miners, the fewer substations. Toggle it on the "Hotkeys & Toggles" tab (right below the placer hotkey row) or in the config file.
- **Oil wells in the same window**: the filter window gains an "Oil wells (pump blueprint)" checkbox — tick and Confirm to stamp a pump-production blueprint per well and wire the companion grid (see feature 28); independent of the solid-vein giant-miner sweep, both can be confirmed together in one window.
- **Buried veins do not get a giant miner placed on them.**
- **This feature is unavailable in planet view.**
- The hotkey is editable on the "Hotkeys & Toggles" tab.

---

### 23. Filter demolish (funnel button in demolish mode; batch-demolish by type)

After switching to demolish mode (press `X`), a **funnel-shaped "filter" button** appears on the build menu's tool row, left of F1. Click it to open the "filter demolish" window:

![Filter demolish: the funnel button on the tool row (left of F1) in demolish mode](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-filter-button.png)

- **Automatic scan of every building on the planet**: grouped by type with counts and icons (multithreaded parallel scan — big planets don't stutter);
- **Tick the building types you want to demolish**: name / ID search filter, select-all / clear;
- **One-click "demolish selected"**: the demolish entry reuses the vanilla `DoDismantleObject` — items are refunded to your inventory with the vanilla pickup popups, exactly like manual demolition;
- **Frame-budgeted execution**: a 6 ms per-frame time budget by default (configurable) — demolishing hundreds or thousands of buildings never freezes the game; an optional "turbo mode" (on by default) trades frame rate for speed and restores automatically when done — even 100k-building wipes are fine;
- **Aggregated refund**: batch-demolition items are merged into your inventory per type (1000 inventory calls → a few), with pickup popups summarized per type; 100% of items are returned;
- Statistics automatically re-scan and refresh after each run; press `ESC` or click the ✕ in the top-right corner to close;

![Filter demolish window: tick building types and demolish them in one click](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-filter-window.png)

---

### 24. Auto research queue (remastered engine, Ctrl+Shift+H toggles, default off)

![Auto research queue node-graph demo (early-game order / strict tier waiting / in-tier priority tables / chain fallback / vanilla final check)](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-24-auto-research-queue-demo.png)

Once you have queued some research, this feature keeps an eye on the queue: every **3 seconds** it checks, and while there is free room (it always leaves 1 slot for manual planning) it automatically enqueues the next tech to research. Its queueing rules strictly follow the official standard:

- **Strict vanilla "blue researchable" standard**: only techs whose prerequisites are all **researched or already queued** are considered (the same threshold as the vanilla `CanEnqueueTechIgnoreFull` check, multi-level prereqs judged by current level), and every candidate passes the vanilla `CanEnqueueTech` final check before enqueueing — identical to manual queueing;
- **Material-chain fallback (mirrors the game's suggestion chain)**: when a target tech's research materials can't be produced yet, the engine walks backwards along the **official UITechNode suggestion chain** — material not unlocked → the tech that unlocks that item → recursive walk along its main recipe — and queues the chain's front, i.e. the tech that is researchable right now;
- **Early-game production techs first**: Electromagnetism (1001) → Electromagnetic Matrix (1002) → Smelter Mk.I (1201) → Arc Smelter (1401) → Basic Logistics System (1601) → Mecha Core 1 (2101) → Blueprint: Mass Construction (2701) — no-matrix early techs are queued first so your first production line spins up fastest;
- **Tiered queueing**: material techs → blue → red → yellow → purple → green → white (tiered by the highest matrix a tech consumes; a lower tier is fully queued before a higher one is touched);
- **Strict tier waiting**: **while the current matrix tier has any unresearched tech, techs of the next matrix tier are never queued** — e.g. every blue-matrix tech finishes researching before any tech containing red matrices is added; the frontier tier is computed over **all unresearched techs** (including queued / in-progress ones), so frontier techs sitting in the queue still hold higher tiers back; infinitely-repeatable upgrades are all white-tier, so they only pin the frontier at the top tier and never deadlock a lower one; a shorter queue while waiting is expected;
- **User-specified in-tier priority tables**: red tier — Mecha Core 2 → Blueprint: Mass Construction 3 → X-ray Cracking; yellow tier — Titanium Alloy → Interstellar Logistics → Logistics Station Integrated → Mecha Core 3 → Mass Construction 4 → High-Strength Material → Miniature Fusion Reactor → Interstellar Power Transportation → Gas Giants Exploitation → High-Strength Lightweight Structure → Logistics Carrier Engine 1–3 → Cargo Capacity 1–4 → Pile Sorter Upgrades 1–5 → Cargo Capacity 3–5; purple tier — Mecha Core 4 → Drive Engine 4 → Mass Construction 5 → Logistics Carrier Engine 4; green tier — Photon Spotlight Mining → Pile Sorter Upgrade 6 → Cosmic Exploration 4, with the **Dyson Sphere Stress System forced to the end of the green tier**; unlisted techs run after their tier's table;
- **Global priority groups** (within prereq constraints): Logistics Carrier Engine (3401–3406) > Cargo Capacity (3501–3510) > Mecha Core (2102–2106) > Mass Construction (2702–2706);
- **Same-tier consumption sort**: lowest total matrix cost (sum of all ItemPoints) first; material techs that unlock new recipes beat pure-bonus techs; ties broken by tech ID;
- **Automatically skipped**: auto-completed task techs (ID 1), dark-fog techs consuming the dark-fog matrix (item 5201), researched techs and techs already in the queue;
- **One-click queue re-sort**: the "Re-sort queue" button next to the toggle instantly clears the current queue and the remastered engine immediately re-fills it under the same rules (up to 7 slots);
- **Ctrl+Shift+H toggles it anytime**: an on-screen tip confirms the switch (the default key can be changed on the "Hotkeys & Toggles" tab); the same toggle also lives on that tab and stays in sync;
- **Check interval defaults to 3 seconds**: configurable via "检查间隔（秒）" in the cfg (minimum 1 second); each check is just one sorted pass, negligible overhead;

---

### 25. Cosmic message helpers (no hotkey, all three default on)

The 4 cosmic messages added in 0.10.35 are scattered randomly across the galaxy. This feature group handles found/collect/display for you automatically — no hotkeys, only the Hotkeys & Toggles tab and cfg:

![Cosmic message decorations: Icarus statue, glowing pedestal, console and rover (placeable via planet reform)](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-25-cosmic-msg-decorations.png)

- **Mark all messages as found**: every cosmic message is put through the vanilla "found" flow (flags recorded, decoration prototype saved, vanilla auto-pin preference respected — **no items are granted**), turning every unknown "?" on the starmap into the proper vanilla "Cosmic Message" marker; decorations are still collected by approaching and pressing the vanilla collect button (instant with the cooldown fix). Default on; cfg "讯息全部标记为已找到" to disable — turn it off if you want to keep the "?" hunting gameplay;
- **Instant collection**: the decoration is ready to grab as soon as you approach, no ~1-hour cooldown wait (default on; toggle on the Hotkeys & Toggles tab);
- **One-click collect all**: a "Collect all message decorations" button on the Hotkeys & Toggles tab grabs every message's decoration in one press (no per-message approaching; repeat freely while the cooldown is zeroed);
- **Always-on starmap markers**: found cosmic messages stay visible on the starmap as the vanilla "Cosmic Message" marker (default on; toggled by the switch to the LEFT of the "Collect all message decorations" button on the hotkeys tab, or via cfg "星图常亮显示已找到讯息", no hotkey); un-found ones are not force-shown.

### 26. Auto dark-fog farm (Ctrl+Shift+Y, default on)

Press Ctrl+Shift+Y (or use the "Auto farm" tab in the toolbox window) to open the collection-mode picker — four modes, each with a real-layout thumbnail. Pick one and the full dark-fog farm is generated at Icarus's station: the defense lure ring first, then the collector ring for the chosen mode:

![Dark-fog farm: underfoot signal tower with the pylon power grid, laser turrets ringing the ranch + full-ring collectors](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-26-darkfog-ranch.png)

- **① None (defense ring only)**: underfoot signal tower (pre-configured as the dark-fog aggro marker) + pylon power grid + laser turrets on the ranch ring (supply pylons auto-filled); 6 striker camps kept by default so only Strikers spawn;
- **② Distributor collects all items**: defense ring + distributor collector ring for every drop;
- **③ Small tower collects all items**: defense ring + collector-tower ring (filter lists baked into the blueprint);
- **④ Small tower collects the 6 dark-fog materials only**: defense ring + a slim collector ring;
- **Placement quality**: the collector ring is a single-piece full-ring blueprint — zero belt gaps; rigid translation at high latitudes (no rotation, no deformation); already-built spots are skipped on re-run (only the gaps get filled); out-of-material spots get white ghosts to finish by hand; sorter-to-belt connections are linked automatically afterwards;
- **Ring radius** is configurable (default 46.5 cells, range 12–72); master toggle and hotkey on the "Hotkeys & Toggles" tab (signal tower / pylon grid / laser turrets can each be disabled in cfg); auto-sleeps when the standalone AutoFogPen is installed.

### 27. Dyson sphere settings calculator (toolbox "Dyson sphere settings" tab, UGUI)

The toolbox main window's "Dyson sphere settings" tab holds four calculator sub-pages (pure local computation and display — no game data is touched):

**Dyson swarm planning**: one-click generation of ~20 evenly distributed Dyson-cloud orbits (pole-to-pole uniform routing, automatic overlap avoidance) — stand up the orbit skeleton first when the cloud is empty, then launch solar sails to fill it.

**Dyson sphere generation**: paste a sphere frame blueprint onto a new layer, or delete a given layer in the background — combined with free placement, whole-sphere construction needs no manual layer shuffling.

**Ray receiver angle calculator**: computes the receiver's optimal latitude/longitude — for the target planet it regresses 720 time ticks for every 15° latitude band, using a single rotation period as the sampling window ("current-season single-day average": on fast rotators a full-year average splits day/night equally across every latitude, flattening all bands to ~50%; only the single-day window yields a latitude gradient, and tidally-locked planets give identical results in both windows), outputting a per-band average light-rate bar chart, the optimal latitude (e.g. "recommended 75°~90°, in-band average 99.9%"), the suggested and maximum tilt angles, and a single-receiver power estimate under the current universe multiplier. The "latitude band" header is highlighted in red; every press of Calculate restarts the bar animation in the same frame.

**Orbit ejector calculator**: computes the ejector's optimal latitude/longitude — the target orbits are listed as pills showing only the orbit number (#1~#30, ten per row, click one orbit to calculate); the page outputs the orbit's annual interception rate, average/peak power and a suggested launch cadence, with the same latitude-band power table. Pill tinting refreshes only on selection and the UI allocates nothing per frame.

**Target planet**: both calculators default to "current planet"; a dropdown switches to any planet in the galaxy (sorted inner → outer) — no more flying to each one to test. On an exo-planet target the whole year-light calculation switches to that planet's orbital parameters.

**Galaxy ranking**: one-click scoring of every sphere-capable planet in the galaxy — ray receivers ranked by "average over all latitude bands ÷ band count" (the optimal latitude's single-day average light rate), ejectors by their cloud orbit's annual interception rate; the leaderboard bars play the same growth animation, all starting in the same frame.

![Dyson sphere settings calculator: latitude-band light distribution + galaxy ranking](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-27-dyson-calculator.png)

### 28. Oil well auto-placement (merged into the giant-miner filter window Ctrl+Shift+T)

Oil wells share the same **Ctrl+Shift+T** filter window as the giant miners: the window gains an "**Oil wells (pump blueprint)**" checkbox. Tick it and click **Confirm**, and the toolbox stamps a pump-production blueprint onto **every oil well** on the current planet and wires up the power grid. Gas giants have no oil wells, so ticking it there just reports "no wells to place".

- **Per-well "14k dual-outlet pump small-tower" blueprint**: each blueprint has 14 buildings (extractor + storage tank + interstellar logistics station + 2 sorters + 9 belts). The **extractor is the anchor** aligned to the well; the rest are rigidly translated to their blueprint-relative positions — **no rotation, tropic lines ignored**, east-west grid pitch compensated by 1/cos(anchor latitude), so nothing deforms or collides at any latitude and there is zero jitter across tropic lines.
- **Underwater wells skipped automatically**: filtered by sea-level radius (`max(planet.waterHeight, realRadius)`); wells below sea level are not placed, and the status line reports "skipped N underwater".
- **Companion power grid (shared module `PowerGridKit`; since 4.4.3 uses the blueprint's own Tesla towers)**: each pump-blueprint stamp contains a **Tesla tower (2201)** that powers the whole production line in place — **no per-well satellite substation is placed anymore**. After stamping, the Tesla-tower coordinates of all stamps are wired with a **relay-count-weighted minimum spanning tree** (spherical arc length, preferring fewer relays): per the native power rule "two nodes connect at the larger connection distance", tower↔tower uses the Tesla tower's small distance and tower↔relay uses the substation's large distance (53.5 m); over-distance tree edges get evenly-spaced **relay substations (2212)**, merging the whole planet's oil-well Tesla towers into **one network** and auto-merging any existing grid nearby. Step safety factor 0.88 (same as the giant miner).
- **Vanilla-authoritative validation + ghosts when out of materials**: every spot runs the game's native build check — legal spots are built, out-of-material spots become ghosts (blueprint mode) for logistics to finish; extractors auto-bind to their well. Frame-sliced solving (~6 ms per frame) never stutters; a popup reports "stamped N wells / N substations / N relays / N skipped underwater" when done.
- **Dedup skip**: wells with nearby existing buildings (including already-placed extractors) are skipped, so re-running only fills the gaps.
- The checkbox state is written to `DSPBlueprintOffset.cfg`; the hotkey follows the giant-miner filter window (Ctrl+Shift+T, editable on the "Hotkeys & Toggles" tab).

---

### 29. Auto route

![Auto route tab: assign now / restore vanilla / auto assign / ignore orbital collectors / dispatch multiplier / own-route list](https://raw.githubusercontent.com/miaomiaodouyin/DSPMiaoToolbox/main/images/feature-29-auto-route.png)

The fifth tab of the toolbox window is **Auto route**. No hotkey, no separate floating panel — the only entries are the two buttons and two toggles on that tab.

- **What it does**: it scans every interstellar logistics station in the galaxy for supply/demand pairs (one planet produces an item, another planet wants it) and adds or removes **interstellar routes** in `GalacticTransport.astro2astroRoutes` (interstellar stations dispatch ships straight to each other, no relay). It **only adds and removes the `[auto]` routes it created itself** — routes you wired by hand are never touched.
- **Assign now (left button)**: one pass against current supply and demand — missing ones added, surplus ones removed; the status line reports "added N / removed M".
- **Restore vanilla (right button)**: clears every `[auto]` route, resets the dispatch multiplier to 1 and turns auto off — one click back to the vanilla state, your manual routes untouched.
- **Auto assign (toggle, default off)**: once on, it runs one pass every 30 seconds (1800 ticks), touching only its own routes. **Switching it on runs a pass immediately** instead of waiting for the cycle.
- **Ignore orbital collectors (toggle, default on)**: while on, collectors are **not** treated as a supply source (they just gather gas/orbital resources into a batch and send it home); switch it off and they join interstellar pairing directly. Note this is only about being a *supply source* — it does not mean "never fetch from gas giants", the demand side still gets routes. **Flipping this toggle recomputes immediately**, so route changes show up on the spot.
- **Dispatch multiplier 1~10**: it only slows the stations' **ship-dispatch polling interval** (vanilla `FramingDispatchTime` modulo period × N) — it does not change the routes themselves or the haul volume; higher saves CPU at the cost of slower departures. 1 = vanilla.
- **Route list**: 36 rows visible at once, 848 px tall page (auto-narrowed on short screens or with UI scaling, at least 6 rows); row widgets are **built on demand for the actual count** (hard cap 400) and the caption reads "own routes (N total)" or "(shown / total, scrollable)". Each row is "supply planet → demand planet · item" — every own route is reachable by scrolling.
- **Config and yielding**: the three settings live in `DSPBlueprintOffset.cfg` under "自动航路/AutoRoute";

---

### Hotkeys

| Hotkey | Function | Default |
|---|---|---|
| F9 | Belt spacing on/off | on |
| Alt+5 | Toolbox window | off |
| Alt+W | No-collision placement | off |
| Alt+A | Hide building models (3-state) | shown |
| Alt+N | Planet compass | on |
| Alt+M | Stats overlay | on |
| Alt+B | Instant build | on |
| Alt+U | Free placement across tropics | off |
| Ctrl+Shift+K | Hover coordinates | off |
| Ctrl+Shift+J | Blueprint drag collider alignment | off |
| Ctrl+Shift+M | Vein burier / restore | — |
| Alt+X | Belt cutter | — |
| Alt+V | Hover belt (build mode) | — |
| Alt+V | Quick blueprint offset/transform output (blueprint mode) | — |
| Alt+C | Belt height input | — |
| Hold Ctrl+Alt | Sorter advance | on |
| Hold Shift (pulling) | Keep belt height | on |
| Ctrl+Shift+X | Planet x-ray toggle | off |
| Hold Alt+Y + left-click | Underground cleaner (x-ray on) | — |
| Hold Shift+Ctrl + left-click | Belt cargo grab (incl. sorter chains + upstream) | — |
| Ctrl+Shift+T | Giant miner global placer + oil well auto-placement (opens the vein-type filter window; starts on confirm) | — |
| Ctrl+Shift+H | Auto research queue on/off | off |
| Ctrl+Shift+Y | Auto dark-fog farm — collection-mode picker | — |

Every hotkey can be changed in-game on the "Hotkeys & Toggles" tab (format: KeyCode names joined with `+`, order free, e.g. `LeftAlt + N`, `K + LeftShift + LeftControl`). Changes apply instantly and are written to the cfg files.

---

### Config files

Each feature keeps its original module's cfg location:

1. `BepInEx/config/TropicBeltSpacing.cfg` — all belt-spacing fine options (blueprint-safe, vertical thinning, long reach, force connect, logging, etc.)
2. `BepInEx/plugins/DSPMiaoToolbox/DSPBlueprintOffset.cfg` — toolbox, stats overlay, compass, no-collision, hide buildings, instant build, planet x-ray / underground cleaner, belt cargo grab, giant miner placer, filter demolish, auto tech queue and the other merged features
3. `BepInEx/config/dsh.hovercoord.cfg` — hover coordinates
4. `BepInEx/plugins/DSPMiaoToolbox/DSPBPColliderSnap.cfg` — blueprint drag collider alignment
5. `BepInEx/config/BPTropicFree.cfg` — free placement across tropics

r2modman's Config Editor can edit #2 and #4 directly (under the DSPMiaoToolbox mod folder). Scope, time level, hotkeys and the underground-clean depth can also be changed in-game with the same effect.

**UI rendering layer**: entry `UI/界面 界面渲染层 (UI/Mode)` in cfg #2 accepts `UGUI` (default) or `IMGUI` — every toolbox interface (main window, filter window, offset window, belt-height / hover-belt input boxes, hover coordinates, compass, stats overlay) renders via UGUI by default. UGUI is retained-mode rendering: UI elements persist, meshes are rebuilt only on change and batched to the GPU, with near-zero CPU cost while static (the old IMGUI re-layouts, re-typesets and regenerates vertices on the CPU every frame); text is therefore crisper, natively high-resolution friendly, and the interfaces themselves no longer affect frame rate. If any interface looks wrong on your machine, switch to `IMGUI` (classic vanilla rendering); it applies immediately without a restart. A single interface that fails to render also falls back to IMGUI automatically without affecting the others.

---

### Compatibility

- Works with LongerBelts and other belt-path mods (spacing logic takes over their path generation; `UseVanillaGridPath` disables the takeover).
- Works with DeliverySlotsTweaks: its inventory replacement is taken over so builder mode / instant build keep working.
- Auto-sleeps when the standalone PlanetVeinBurier mod is present.
- Auto-sleeps when the standalone DSPHideSurface mod is present (planet x-ray / underground cleaner).
- Auto-sleeps when the standalone DSPGiantMinerPlacer mod is present (giant miner global placer).
- Auto-sleeps when the standalone FilterDemolish mod is present (filter demolish).
- Auto-sleeps when the standalone DSPAutoResearchQueue mod (or the legacy DSPAutoTechQueue) is present (auto research queue).
- Auto-sleeps when the standalone AutoFogPen is present (dark-fog ranch; keep either one).
- The merged modules have non-overlapping patch targets; merged behaviour equals separate installation.
- Known issue with NebulaMultiplayerMod: playing multiplayer together causes data desync.

---

### Build from source

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Zip
# Optional parameters:
#   -GameDir "X:\...\Dyson Sphere Program"
#   -BepInExCore "X:\...\BepInEx\core"
```

---

### Known notes

- The stats overlay keeps showing in space/system view; if scope is "local planet" it automatically falls back to all-galaxy, and restores when you land.
- No-collision placement preserves the vanilla "logistics stations are too close" check: even with no-collision enabled, stations that are too close together are still blocked (TowerTooClose kept).
- In blueprint-safe spacing mode, very short non-grid-aligned pulls force-connect a short segment (disable ForceConnectTooClose in the cfg to make it fail instead).
- Hidden buildings being un-selectable is intentional (so you can click what was behind them).
- With no-collision on, the mecha also walks through enemies (players and solid buildings share physics layer 12 — a Unity limitation).

</details>

---

### 许可证 / License

本项目采用 MIT 协议发布（详见 [LICENSE](LICENSE)）。
This project is licensed under the MIT License (see [LICENSE](LICENSE)).

- 除下述内容外，全部代码为原创实现。
- All code is original except as noted below.
- 「建造秒完成」合批机制与「初始化本行星 / 批量拆除」流程衍生自 Soar（soarqin）的 [DSP_Mods](https://github.com/soarqin/DSP_Mods)，其版权声明见 [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES)。
- Instant-build batching and the "reset planet / filter demolish" flow are derived from Soar's (soarqin's) [DSP_Mods](https://github.com/soarqin/DSP_Mods); its copyright notice is preserved in [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES).
- 本模组仅适用于已合法购买的《戴森球计划》；模组不包含、也不分发任何游戏本体资源。
- This mod is intended for legally purchased copies of Dyson Sphere Program only; it does not include or distribute any game assets.
