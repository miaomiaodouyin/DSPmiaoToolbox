# Tasks

## 1. 位置持久化基础（cfg + 钳制）

- [ ] 1.1 在 `src/BuildFeatures.cs` cfg 绑定区新增「位置X」「位置Y」两个 ConfigEntry（section 沿用 `电力显示/PowerDisplay`，默认值 = 当前写死的默认位置），验证：删除 cfg 中该两键后启动游戏，读回默认值且 cfg 文件重新写出这两键
- [ ] 1.2 实现共用钳制纯函数 `ClampToScreen`（X ∈ [8, Screen.width - 面板宽 - 8]；Y 保底面板至少半高可见），验证：以负数、超大值、极小窗口三种输入自测，输出全部落在屏幕范围内

## 2. UGUI 路径拖动

- [ ] 2.1 为深色底板（bg）挂 `IDragHandler/IBeginDragHandler/IEndDragHandler` 组件，拖动经 `ClampToScreen` 更新面板各行绝对坐标，验证：游戏内按住底板空白处拖动，面板整体（底板/下拉框/发电耗电行/收藏夹行）同步移动
- [ ] 2.2 确认范围/时间下拉框按钮区域不触发拖动（Selectable 优先吞事件），验证：按住两个下拉框拖动时面板不动，且下拉框可正常展开选择
- [ ] 2.3 拖动结束后把钳制后的位置写回 cfg，验证：拖到新位置 → 退出游戏 → 重进，面板出现在上次位置

## 3. IMGUI 路径拖动（行为一致）

- [ ] 3.1 在 `OnGUIPowerDisplay` 用 `Event.current` 的 MouseDrag 实现同款拖动（命中底板矩形且未命中下拉框 Rect 才生效，复用 `ClampToScreen`），验证：cfg 切回 IMGUI 渲染层后，拖动手感与 UGUI 路径一致
- [ ] 3.2 验证回退场景：制造 UGUI 异常自动回退（`UguiHost.FallBack`）后，IMGUI 路径的拖动、钳制、位置写回全部可用，验证：回退状态下完成一次"拖动 + 重启恢复"闭环

## 4. 分辨率兜底与重置入口

- [ ] 4.1 启动恢复位置时先经 `ClampToScreen` 再定位，验证：上次在大分辨率保存的边缘位置，缩小窗口后重启，面板被钳制在可视范围内且仍可拖动
- [ ] 4.2 在工具箱窗口「界面」页统计显示开关行下方新增「重置统计悬浮窗位置」按钮（`src/BlueprintOffsetPlugin.cs` UGUI 开关行区域，复用现有行布局样式），验证：点击后面板立即回到默认位置，cfg 两键恢复默认值

## 5. 集成验证与文档

- [ ] 5.1 运行 `build.ps1` 全量编译，验证：构建成功输出 DLL，无新增警告
- [ ] 5.2 按 `specs/stats-overlay/spec.md` 的 6 条 Requirement 逐场景走查（开关/拖动/控件不误触/持久化/钳制/重置/双路径一致），验证：每条 WHEN/THEN 均与实际行为相符
- [ ] 5.3 在 README.md「最近更新」与功能列表补充"统计悬浮窗可拖动并记忆位置"说明（中英双语），验证：文档描述与实际行为一致

## Workflow follow-up

- 项目验收后运行 `openspec archive`（归档时本变更的规范增量合并进 `openspec/specs/stats-overlay/spec.md`，作为能力主规范）。
- 归档后验证 `openspec list --specs` 能列出 `stats-overlay` 能力。
