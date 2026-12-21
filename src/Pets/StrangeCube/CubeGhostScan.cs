// =====================================================================================
// 奇异方块 —— 后台虚影扫描（CubeGhostScan）
// v1.3.9：全星球 prebuild 遍历/计数/选目标/按距离排序 从主线程搬到 Task.Run 工作线程。
//
// 线程模型（与 docs/DSP模组开发复盘-DSPMiaoPet多线程化.md 的方案一致）：
//   主线程（每帧，O(1)）   ：取快照 = prebuildPool 数组引用 + cursor + 工厂 planetId + 方块本地位置 + keep 目标。
//   工作线程（Task.Run）   ：纯读快照做数学：remaining/free/launched 计数、最近空闲目标、空闲虚影按距离排序。
//                            不碰任何 Unity API（无 Transform/Time/GameObject），只用 Vector3 算术（纯 IL，线程安全）。
//   主线程（下一帧）       ：drain 结果队列，工厂不匹配的丢弃；应用前对目标/列表逐项再验证（IsFreeGhost）。
//
// 一致性约定：后台读到的是主线程写进行中的 PrebuildData（int/Vector3 撕裂读最坏误判一个虚影一轮扫描），
// 因此后台结果只作"建议"：任何派无人机动作之前，主线程都重新校验该虚影仍然空闲。
// 防重叠：同一时刻至多一个在飞任务；结果队列最多积压数条（主线程每帧 drain）。
// =====================================================================================
using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal static class CubeGhostScan
    {
        /// <summary>主线程捕获的只读快照（O(1) 取引）。</summary>
        internal struct Snapshot
        {
            public PrebuildData[] buffer;   // 数组引用稳定；元素内容由主线程并发写（可接受，见文件头）
            public int cursor;              // prebuildCursor 快照
            public int factoryId;           // factory.planetId（结果匹配用）
            public Vector3 cubeLocal;       // 方块本地坐标
            public int keepTargetId;        // 当前 BuildTargetId（keep 分支判定）
        }

        /// <summary>后台扫描产物（建议值，主线程应用前逐项再验证）。</summary>
        internal struct Result
        {
            public int factoryId;
            public int remaining, free, launched;  // CountGhosts 同口径
            public int targetId, targetProto;      // 选中的最近空闲目标（0=无空闲）
            public Vector3 targetPos;
            public bool keep;                       // true=保持原目标
            public int[] sortedIds;                 // 空闲虚影按距方块距离升序（不含目标；主线程用前逐项 IsFreeGhost）
            public int scanMs;                      // 后台耗时（诊断）
        }

        private static readonly ConcurrentQueue<Result> _results = new ConcurrentQueue<Result>();
        private static volatile bool _running;
        private static Snapshot _snap;             // 仅主线程写、工作线程读

        // ---- 诊断（PetTestHook 读取）----
        internal static long ScansDone;
        internal static long ScanMsSum;
        internal static int ScanMsMax;
        internal static int QueueDepth => _results.Count;
        internal static bool Running => _running;

        /// <summary>主线程：无在飞任务时启动一次后台扫描（返回是否已启动）。</summary>
        internal static bool TryStart(ref Snapshot snap)
        {
            if (_running) return false;
            _snap = snap;
            _running = true;
            var s = snap; // 闭包复制
            Task.Run(() => Work(s));
            return true;
        }

        private static void Work(Snapshot s)
        {
            Result r = default(Result);
            r.factoryId = s.factoryId;
            r.sortedIds = EmptyIds;
            try
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                PrebuildData[] buf = s.buffer;
                int cur = buf != null ? Math.Min(s.cursor, buf.Length) : 0;

                int remaining = 0, free = 0, launched = 0;
                int keepId = s.keepTargetId;
                int keepProto = 0; Vector3 keepPos = Vector3.zero; bool keepFree = false;
                int best = 0, bestProto = 0; float bestD2 = float.MaxValue; Vector3 bestPos = Vector3.zero;

                int freeN = 0;
                int[] ids = null; float[] d2s = null;
                if (cur > 1) { ids = new int[64]; d2s = new float[64]; }

                for (int i = 1; i < cur; i++)
                {
                    PrebuildData pd = buf[i];
                    if (pd.id != i || pd.protoId <= 0 || pd.isDestroyed || pd.itemRequired != 0) continue;
                    remaining++;
                    if (pd.builderLaunched || pd.builderModuleId == -1) { launched++; continue; }
                    free++;
                    if (i == keepId)
                    {
                        keepFree = true; keepProto = pd.protoId; keepPos = pd.pos;
                        continue; // 不进排序表（它是目标）
                    }
                    float d2 = (pd.pos - s.cubeLocal).sqrMagnitude;
                    if (d2 < bestD2) { bestD2 = d2; best = i; bestProto = pd.protoId; bestPos = pd.pos; }
                    if (freeN == ids.Length) { Array.Resize(ref ids, ids.Length * 2); Array.Resize(ref d2s, d2s.Length * 2); }
                    ids[freeN] = i; d2s[freeN] = d2; freeN++;
                }

                if (keepFree)
                {
                    r.keep = true;
                    r.targetId = keepId; r.targetProto = keepProto; r.targetPos = keepPos;
                }
                else if (best > 0)
                {
                    r.keep = false;
                    r.targetId = best; r.targetProto = bestProto; r.targetPos = bestPos;
                }

                if (freeN > 0)
                {
                    Array.Sort(d2s, ids, 0, freeN);
                    var sorted = new int[freeN];
                    Array.Copy(ids, sorted, freeN);
                    r.sortedIds = sorted;
                }

                r.remaining = remaining; r.free = free; r.launched = launched;

                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                r.scanMs = (int)Math.Min(ms, 999);
            }
            catch (Exception) { /* 后台异常：交回空结果（counts=0, target=0），主线程按无目标处理，绝不带异常跨线程 */ }
            _results.Enqueue(r);
            _running = false;
        }

        private static readonly int[] EmptyIds = new int[0];

        /// <summary>主线程：drain 结果（旧→新）。返回是否取到。</summary>
        internal static bool TryGetResult(out Result r)
        {
            return _results.TryDequeue(out r);
        }

        /// <summary>换厂/停用/读档：丢弃未消费结果（不终止在飞任务，其结果稍后到达也会因 factoryId 不匹配被丢）。</summary>
        internal static void Flush() { while (_results.TryDequeue(out _)) { } }

        internal static void ResetDiagnostics() { ScansDone = 0; ScanMsSum = 0; ScanMsMax = 0; }
    }
}
