# persist-vein-filter-selection Tasks

## 1. cfg + 读写方法

- [x] 1.1 Init 绑定 `VeinFilterSelection`（string，默认空串，中文描述含行为说明）；IL：cfg 键 ldstr「筛选窗口勾选的矿脉类型」唯一
- [x] 1.2 `SaveVeinSelection()`：全选→空串，否则逗号串；值变化才写 + SaveQuiet；异常吞掉；IL def @ mod-filter-persist-3.1.3.il.txt:965
- [x] 1.3 `ApplySavedSelection()`：非空串解析 int 集，`_filterSel[i] = saved.Contains(type)`；空串不动（保持默认全开）；IL def @:1034

## 2. 挂钩

- [x] 2.1 ScanVeinTypes 提交点调 ApplySavedSelection（IL :1245）
- [x] 2.2 五个关窗/确认路径调 SaveVeinSelection（IL :936 ToggleFilterWindow 关窗、:1544 IMGUI 确认、:1569 IMGUI 取消、:2145 OnUguiConfirm、:2162 OnUguiCancel）

## 3. 发布

- [x] 3.1 manifest 3.1.3；README 中英最近更新加条目；build.ps1 -Zip 零错误（DLL 450048B）；zip 抽查（DLL/README 67134B/manifest 3.1.3/icon 18665B）
- [x] 3.2 IL 验证通过；openspec validate + archive
