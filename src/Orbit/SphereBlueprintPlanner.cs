using System;
using System.IO;
using UnityEngine;

namespace DSPBlueprintOffset
{
    /// <summary>
    /// 戴森球蓝图粘贴器（spec: sphere-generator；用户需求 m00707：不再程序化生成，
    /// 每次点击 = 把指定蓝图粘贴到当前星系的空白球体上）。
    ///
    /// IL 取证（勿凭记忆改动，见 dump\dysonblueprint-api.txt / dysonblueprint-api2.txt / dysonorbitbp-api.txt）：
    ///  - 官方粘贴序列（UIDEOverview::ApplyBlueprint）：GameMain.UnlockFullscreenPauseOneFrame() →
    ///    new DysonBlueprintData() → FromBase64String(文本, EDysonBlueprintType, sphere, layer)。
    ///    内部流程：HeaderFromBase64String → CheckSignature → CheckType(requestType) → CheckLatLimit →
    ///    ContentFromBase64String（GZip 解压 → Import；成功后自会 CheckAutoNodes/PickAutoNode/RebuildModels）。
    ///  - 头格式（HeaderFromBase64String IL）：DYBP:&lt;格式&gt;,&lt;id&gt;,&lt;gameVersion&gt;,&lt;类型int&gt;,&lt;latLimit&gt;"payload"
    ///    60节点足球.txt = DYBP:0,…,0.10.34.28524,1,81 → 类型 1（单层蓝图），latLimit 81。
    ///  - EDysonBlueprintType 官方用法：UIDELayerPanel 传 1/2（单层/多层），UIDESwarmPanel 传 3（戴森云），
    ///    UIDEOverview 传 4（整球）。requestType 必须与头内类型一致，否则 CheckType 报 8~10。
    ///  - 错误码（枚举取证 DysonBlueprintDataIOError：OK=0, FileIOError=1, HeaderDataError=2, HeaderTooLong=3,
    ///    MD5CannotMatch=4, DataCorruption=5, StressExceed=6, TypeMismatchSphere=7, TypeMismatchSwarm=8,
    ///    TypeMismatchLayers=9, TypeMismatchSingleLayer=10）。
    ///  - 单层粘贴（Import type1 路径）：layer.ImportFromBlueprint(r, sphere)，layer 必须是已存在的新空层。
    ///    本类先按官方方式建层：QueryLayerRadius 钳制（[minOrbitRadius, maxOrbitRadius]、与已有层间隔≥1000、
    ///    避开行星轨道±2200）→ AddLayerOnId(id, radius, identity, QueryLayerRadius-out 角速度)。
    ///  - 每层半径（用户 m00838）：先看已有层是否已占住 maxOrbitRadius——占住则 −1000，否则用 maxOrbitRadius；
    ///    层位由 UI 层级格选定（1~kMaxLayerCount，必须空白）。
    ///  - 层 id 必须 ≥1（取证 m00923：AddLayerOnId IL_00AE 对 id≤0 跳过 layersIdBased 赋值，0 号位恒 null，
    ///    会导致 DysonNode.ImportAsBlueprint IL_0142 读 layersIdBased[0] NRE → 官方错误码 5）。
    ///  - 失败回滚：FromBase64String 失败时内容未写入（异常在 Import 前抛出即层为空），RemoveLayer 撤销建层，
    ///    保证非破坏性。
    /// </summary>
    public class SphereBlueprintPlanner
    {
        /// <summary>
        /// 外部蓝图路径（m17945：默认空 = 用内置60节点足球 蓝图 SphereBpData.FootballBp，
        /// 模组自带不再依赖本机文件；仅当用户填了有效路径且文件存在时才用外部文件覆盖）。
        /// </summary>
        public string blueprintPath = "";

        /// <summary>单层蓝图类型常量（EDysonBlueprintType，IL 取证 UIDE 单层面板传 1）。</summary>
        public const int BpTypeSingleLayer = 1;

        /// <summary>
        /// 半径规则（用户 m00838）：不管选哪个层级，先看当前已规划层级是否已占住最大轨道半径——
        /// 是则新层半径 = maxOrbitRadius − 1000（逐层递减），否则直接用 maxOrbitRadius。
        /// 最终仍经官方 QueryLayerRadius 钳制。
        /// </summary>
        public float PlanRadius(DysonSphere sphere)
        {
            float max = sphere.maxOrbitRadius;
            for (int i = 0; i < sphere.layersSorted.Length; i++)
            {
                var l = sphere.layersSorted[i];
                if (l == null) continue;
                if (Mathf.Abs(l.orbitRadius - max) < DysonSphere.kMinOrbitInterval)
                    return max - DysonSphere.kMinOrbitInterval; // 已有层占住最大半径 → 下移 1000
            }
            return max; // 没有层在最大半径 → 直接用最大半径
        }

        public string PasteBlueprintLayer(DysonSphere sphere, int requestedId)
        {
            if (sphere == null) return L10n.T("戴森球为空，请先进入行星系并打开戴森球界面数据",
                "Dyson sphere is empty — enter a planetary system and open the sphere UI data first");

            // m17945：默认内置60节点足球 蓝图；填了有效路径且文件存在才读外部文件
            string text;
            string bpSource;
            if (!string.IsNullOrEmpty(blueprintPath) && File.Exists(blueprintPath))
            {
                try { text = File.ReadAllText(blueprintPath).Trim(); }
                catch (Exception ex) { return L10n.T("读取蓝图失败：", "Failed to read blueprint: ") + ex.Message; }
                bpSource = L10n.T("外部蓝图 ", "External blueprint ") + System.IO.Path.GetFileName(blueprintPath);
            }
            else
            {
                text = SphereBpData.FootballBp;
                bpSource = L10n.T("内置蓝图（60节点足球）", "built-in blueprint (60-node geodesic)");
            }

            int bpType, latLimit;
            string err;
            if (!TryParseHeader(text, out bpType, out latLimit, out err))
                return L10n.T("蓝图头无效：", "Invalid blueprint header: ") + err;
            if (bpType != BpTypeSingleLayer)
                return string.Format(L10n.T("蓝图类型 {0} 不是单层蓝图（本功能只支持类型 1），未做任何改动",
                    "Blueprint type {0} is not a single-layer blueprint (this feature supports type 1 only) — nothing was changed"), bpType);

            // 层位：用户在 UI 层级格选的层（取证修复 m00838/m00923：游戏层 id 从 1 开始，
            // AddLayerOnId IL 对 id≤0 跳过 layersIdBased 赋值（IL_00AE ble），0 号位恒 null，
            // 之前从 i=0 扫描选中 id=0 导致 ImportAsBlueprint 读 layersIdBased[0] NRE → 错误码 5）
            if (requestedId < 1 || requestedId > DysonSphere.kMaxLayerCount)
                return string.Format(L10n.T("层级编号 {0} 无效（应为 1~{1}），未做任何改动",
                    "Layer id {0} is invalid (should be 1~{1}) — nothing was changed"),
                    requestedId, DysonSphere.kMaxLayerCount);
            if (sphere.layersIdBased[requestedId] != null)
                return string.Format(L10n.T("第 {0} 层已被占用，请选择空白层级，未做任何改动",
                    "Layer {0} is already occupied — pick an empty layer; nothing was changed"), requestedId);
            int nextId = requestedId;

            // 用户需求（m00838）：已有层占住 maxOrbitRadius → −1000，否则用 maxOrbitRadius
            float radius = PlanRadius(sphere);
            if (radius < sphere.minOrbitRadius)
                return string.Format(L10n.T("层位半径 {0:F0} 已低于本星系最小轨道半径 {1:F0}，未做任何改动",
                    "Layer radius {0:F0} is below this system's minimum orbit radius {1:F0} — nothing was changed"),
                    radius, sphere.minOrbitRadius);

            // 官方建层序列（DysonBlueprintData::Import IL_0264-0278 同款）：QueryLayerRadius 钳制 → AddLayerOnId
            float angularSpeed;
            sphere.QueryLayerRadius(ref radius, out angularSpeed); // 取证：参数1 In/参数2 Out
            // m18136（用户）：角速度必须用 QueryLayerRadius 的 out 值（官方 Import 传 V_17=QueryLayerRadius 的 out），
            // 不能传 0——Layer.GameTick 用 orbitAngularSpeed 累加 currentAngle，传 0 层永不公转（官方 out=√(gravity/r)/r×57.29578 °/s）
            DysonSphereLayer layer = sphere.AddLayerOnId(nextId, radius, Quaternion.identity, angularSpeed);
            if (layer == null) return string.Format(L10n.T("第 {0} 层创建失败，未做任何改动",
                "Failed to create layer {0} — nothing was changed"), nextId);

            // 官方粘贴序列（UIDEOverview::ApplyBlueprint）
            GameMain.UnlockFullscreenPauseOneFrame();
            DysonBlueprintData bp = new DysonBlueprintData();
            DysonBlueprintDataIOError ioErr = bp.FromBase64String(
                text, (EDysonBlueprintType)bpType, sphere, layer);
            if (ioErr != DysonBlueprintDataIOError.OK)
            {
                sphere.RemoveLayer(layer); // 非破坏性回滚
                return L10n.T("粘贴失败（错误码 ", "Paste failed (error code ") + (int)ioErr + L10n.T("）：", "): ")
                    + DescribeError(ioErr) + L10n.T("，已回滚新建层", " — the new layer was rolled back");
            }

            // m17903：数量用 nodeCount/frameCount/shellCount（编辑器统计面板同款口径），
            // 不能用 nodeCursor/frameCursor/shellCursor——cursor 是对象池游标（含预留/回收槽位），
            // 导入 60 节点足球后 cursor 可达 451/8035，而 count = cursor − recycleCursor − 1
            // （IL 取证 dump\game-layercount-il.txt）才是面板显示的 60/90/32。
            // m19492：前缀双语固定（zh"粘贴成功"/en"Paste OK"），OrbitCalcUI.RunParse 按前缀复位选层
            return string.Format(L10n.T(
                "粘贴成功（{7}）：第 {0} 层，半径 {1:F0} m（目标 {2:F0}），节点 {3}、框架 {4}、球壳 {5}，蓝图纬度上限 {6}。生成的是未建造结构，需火箭施工。",
                "Paste OK ({7}): layer {0}, radius {1:F0} m (target {2:F0}), nodes {3}, frames {4}, shells {5}, blueprint latitude limit {6}. The result is un-built structure — needs rocket construction."),
                layer.id, layer.orbitRadius, radius, layer.nodeCount, layer.frameCount, layer.shellCount, latLimit, bpSource);
        }

        // ---------- 后台删层（用户 m01033：删除按钮 + 多线程释放） ----------
        // IL 取证 dump\dyson-removelayer-il.txt：官方 RemoveLayer(layer) =
        //   needRecalculatePower → layersIdBased[id]=null → layer.Free() → 清 layersSorted → LayerSort → RebuildModels()。
        //   DysonNode/Frame/Shell.Free() 为纯数据清池，无任何 Unity API（dump\dyson-nodefree-il.txt）。
        // 多线程方案：主线程先摘层（sim 从此不再遍历该层）→ 后台线程 layer.Free() 清池 →
        //   主线程在 Free 完成后 RebuildModels()（渲染器必须主线程）。语义与官方一致，仅 Free 移到后台。
        private readonly System.Collections.Generic.Queue<DysonSphereLayer> _freeingLayers =
            new System.Collections.Generic.Queue<DysonSphereLayer>();
        private volatile bool _freeBusy;
        private DysonSphere _freeSphere;
        private string _freeDoneLog;

        /// <summary>摘除并后台释放指定层；返回 UI 提示（null=失败原因不同）。主线程调用。</summary>
        public string RemoveBlueprintLayer(DysonSphere sphere, int layerId)
        {
            if (sphere == null) return L10n.T("戴森球为空", "Dyson sphere is empty");
            if (layerId < 1 || layerId > DysonSphere.kMaxLayerCount)
                return string.Format(L10n.T("层级编号 {0} 无效（应为 1~{1}）",
                    "Layer id {0} is invalid (should be 1~{1})"), layerId, DysonSphere.kMaxLayerCount);
            DysonSphereLayer layer = sphere.layersIdBased[layerId];
            if (layer == null) return string.Format(L10n.T("第 {0} 层是空层，无需删除",
                "Layer {0} is an empty layer — nothing to delete"), layerId);
            if (_freeBusy) return L10n.T("上一次删除仍在后台释放中，请稍候",
                "The previous delete is still being freed in the background — please wait");

            // 官方 RemoveLayer 摘层部分（主线程，IL 同款顺序）
            sphere.needRecalculatePower = true;
            sphere.layersIdBased[layerId] = null;
            for (int i = 0; i < sphere.layersSorted.Length; i++)
                if (ReferenceEquals(sphere.layersSorted[i], layer)) sphere.layersSorted[i] = null;
            sphere.LayerSort();

            int nodes = layer.nodeCount, frames = layer.frameCount, shells = layer.shellCount; // m17903：面板口径
            // m01692（审查 P1）：先在本帧把该层从渲染器摘掉再放后台 Free，消灭"渲染器仍引用
            // 正被后台清池的层数据"的竞态窗口；Free 完成后 PollFreeCompletion 会再 RebuildModels 收尾
            if (sphere.modelRenderer != null) sphere.modelRenderer.RebuildModels();
            _freeBusy = true;
            _freeSphere = sphere;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { layer.Free(); } // 纯数据清池，后台安全（IL 取证无 Unity 调用）
                catch (Exception) { }
                finally { lock (_freeingLayers) { _freeingLayers.Enqueue(layer); } }
            });
            // m19492：前缀双语固定（zh"第…已摘除"/en"Layer …removed"），OrbitCalcUI.RunDelete 按此复位选层
            return string.Format(L10n.T(
                "第 {0} 层已摘除（节点 {1}、框架 {2}、球壳 {3}），后台线程释放中……完成后自动重建模型。",
                "Layer {0} removed (nodes {1}, frames {2}, shells {3}); background-thread release in progress — the model rebuilds automatically when done."),
                layerId, nodes, frames, shells);
        }

        /// <summary>每帧在主线程调用：检查后台释放完成 → 官方 RebuildModels 收尾。返回日志或 null。</summary>
        public string PollFreeCompletion()
        {
            DysonSphereLayer done = null;
            lock (_freeingLayers) { if (_freeingLayers.Count > 0) done = _freeingLayers.Dequeue(); }
            if (done == null) return null;
            _freeBusy = false;
            var sphere = _freeSphere;
            _freeSphere = null;
            if (sphere != null && sphere.modelRenderer != null)
                sphere.modelRenderer.RebuildModels(); // 官方 RemoveLayer 收尾（主线程；摘层帧已先建过一次）
            string log = sphere != null && sphere.modelRenderer != null
                ? string.Format(L10n.T("第 {0} 层后台释放完成，模型已重建。",
                    "Layer {0} background release finished; model rebuilt."), done.id)
                : string.Format(L10n.T("第 {0} 层后台释放完成（球体已切换，跳过模型重建）。",
                    "Layer {0} background release finished (sphere switched — model rebuild skipped)."), done.id);
            _freeDoneLog = log;
            return log;
        }

        /// <summary>解析 DYBP 头（取证：HeaderFromBase64String IL：首引号前 substring(5)，逗号分隔 5 字段）。</summary>
        public static bool TryParseHeader(string text, out int bpType, out int latLimit, out string error)
        {
            bpType = 0; latLimit = 0; error = null;
            if (string.IsNullOrEmpty(text) || text.Length < 23) { error = L10n.T("内容过短", "Content too short"); return false; }
            int q = text.IndexOf('"');
            if (q < 0) { error = L10n.T("找不到引号包裹的载荷", "No quote-wrapped payload found"); return false; }
            if (q < 5) { error = L10n.T("DYBP 头长度异常（首引号位于前缀之内）", "Abnormal DYBP header length (first quote falls inside the prefix)"); return false; } // m01692：q<5 时 Substring(5, q-5) 长度为负直接崩
            string[] f = text.Substring(5, q - 5).Split(',');
            if (f.Length < 5) { error = L10n.T("头字段不足 5 个", "Header has fewer than 5 fields"); return false; }
            if (!int.TryParse(f[3], out bpType)) { error = L10n.T("类型字段无效", "Type field is not a valid integer"); return false; }
            int.TryParse(f[4], out latLimit);
            return true;
        }

        private static string DescribeError(DysonBlueprintDataIOError e)
        {
            switch (e)
            {
                case DysonBlueprintDataIOError.OK: return L10n.T("成功", "success");
                case DysonBlueprintDataIOError.FileIOError: return L10n.T("文件读写错误", "file read/write error");
                case DysonBlueprintDataIOError.HeaderDataError: return L10n.T("蓝图头无效", "invalid blueprint header");
                case DysonBlueprintDataIOError.HeaderTooLong: return L10n.T("蓝图头过长", "blueprint header too long");
                case DysonBlueprintDataIOError.MD5CannotMatch: return L10n.T("签名校验失败", "signature check failed");
                case DysonBlueprintDataIOError.DataCorruption:
                    return L10n.T("数据损坏或解析异常（详见 Player.log 中 Load Blueprint Error 堆栈）",
                        "data corrupted or parse exception (see the Load Blueprint Error stack in Player.log)");
                case DysonBlueprintDataIOError.StressExceed:
                    return L10n.T("纬度科技不足：需「戴森球节点纬度」升级 ≥ 蓝图纬度上限（可在升级界面查看）",
                        "latitude tech insufficient: the Dyson sphere node latitude upgrade must be ≥ the blueprint's latitude limit (see the upgrades screen)");
                case DysonBlueprintDataIOError.TypeMismatchSphere: return L10n.T("蓝图类型不匹配（整球）", "blueprint type mismatch (full sphere)");
                case DysonBlueprintDataIOError.TypeMismatchSwarm: return L10n.T("蓝图类型不匹配（戴森云）", "blueprint type mismatch (swarm)");
                case DysonBlueprintDataIOError.TypeMismatchLayers: return L10n.T("蓝图类型不匹配（多层）", "blueprint type mismatch (multi-layer)");
                case DysonBlueprintDataIOError.TypeMismatchSingleLayer: return L10n.T("蓝图类型不匹配（单层）", "blueprint type mismatch (single layer)");
                default: return L10n.T("未知错误", "unknown error");
            }
        }
    }
}
