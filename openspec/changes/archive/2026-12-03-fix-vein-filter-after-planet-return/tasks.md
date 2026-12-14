# Tasks

## 1. ScanVeinTypes 先校验后提交

- [x] 1.1 签名改 `bool ScanVeinTypes(PlanetData planet)`：入口 `planet == null || planet.factory == null` 时 return false，不清列表、不写 `_filterPlanetId`；成功路径末尾提交状态并 return true；验证：IL 转储确认 factory 守卫（IL_0004）+ `_needsRescan` stfld 在 Clear 之前（dump/mod-filter-fix-3.1.2.il.txt L44-59）
- [x] 1.2 失败日志一次性节流（静态 `_scanFailLogged`，成功扫描时复位）；验证：IL_0011/0019 ldsfld/stsfld 对存在

## 2. 渲染层加载态与重扫

- [x] 2.1 IMGUI `DrawFilterWindow` 空列表分支：`localPlanet.factory == null || _needsRescan` 时显示「星球数据加载中…」，否则显示「没有可开采固体矿脉」（IL_007D/0084）
- [x] 2.2 UGUI `RebuildUguiList` 空列表分支同款双态文案（IL_00D1）+ `_ugEmptyLabel` 残留销毁（IL_008E-00AB）+ 重建 key 并入 needsRescan 位（`planetId*10000+count*2+rescan`）
- [x] 2.3 `UguiTickFilter`/`DrawFilterWindow` 重扫守卫加 `|| _needsRescan`（帧级重试，IL_0018/0024）；失败日志一次性节流无刷屏

## 3. 确认守卫

- [x] 3.1 IMGUI「确认开始摆放」（IL_0255/025C）与 UGUI `OnUguiConfirm`（IL_0005/0013）：`localPlanet == null || factory == null` → ShowTip「星球数据尚未加载完成」并不关窗不启动

## 4. 发布

- [x] 4.1 manifest 3.1.2；README 中英「最近更新」各加修复条目；`build.ps1 -Zip` 零错误（仅既有 CS0162/CS0219/CS0414 警告）；zip 抽查（DLL 449536B、README 66960B、manifest 3.1.2、icon）
- [ ] 4.2 `openspec validate` 通过后 `openspec archive`，能力规范沉淀到 `openspec/specs/giant-miner-filter/`
