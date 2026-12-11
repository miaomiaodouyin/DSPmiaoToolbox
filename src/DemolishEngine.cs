// ---------------------------------------------------------------------------
// DemolishEngine.cs —— 扫描与收集（后台线程只读，主线程拆除）
// 设计依据（来自 dump\fd_il_core.txt 与 dump\fd_members_*.txt 的核实）：
//   - entityPool 是 PlanetFactory.entityPool（EntityData[]），entityCursor(n) 为
//     高水位有效长度（b1 汇总核实），越界访问会崩，必须截断。
//   - EntityData.protoId 是 Int16（b1 汇总核实），LDB.items.Select(protoId) 取建筑原型。
//   - EntityData.id == 0 / protoId <= 0 表示空槽（已回收）。在建实体只存在于 prebuildPool，
//     不会出现在 entityPool，无需额外过滤（反射实证 EntityData 无 prebuildId 字段）。
//   - 并行：entityPool 本身是普通数组，扫描期间游戏不会写它（同一主线程 Tick 内拿引用，
//     后台只读），分块并行只读扫描是安全的。前提：调用方保证扫描期间主线程不增删实体
//     （当前调用图已满足：扫描泵与拆除泵不重叠）。拆除动作只允许主线程。
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DSPBlueprintOffset
{
    internal static class DemolishEngine
    {
        /// <summary>
        /// 扫描当前星球：按建筑原型(ItemProto id)统计有效建筑数量。
        /// 可在后台线程调用（只读 entityPool）。
        /// </summary>
        internal static Dictionary<int, int> ScanCounts(PlanetFactory factory, bool parallel)
        {
            var counts = new Dictionary<int, int>(128);
            if (factory == null || factory.entityPool == null) return counts;

            EntityData[] pool = factory.entityPool;
            int n = factory.entityCursor;
            if (n < 0) n = 0;
            if (n > pool.Length) n = pool.Length;

            if (!parallel || n < 4096)
            {
                for (int i = 1; i < n; i++)
                {
                    short p = pool[i].protoId;
                    if (p <= 0) continue;
                    int key = p;
                    int cur;
                    counts.TryGetValue(key, out cur);
                    counts[key] = cur + 1;
                }
                return counts;
            }

            int workers = Math.Max(2, Math.Min(16, Environment.ProcessorCount));
            int chunk = (n + workers - 1) / workers;
            var parts = new Dictionary<int, int>[workers];
            Task[] tasks = new Task[workers];
            for (int w = 0; w < workers; w++)
            {
                int from = 1 + w * chunk;
                int to = Math.Min(n, from + chunk);
                var part = new Dictionary<int, int>(64);
                parts[w] = part;
                tasks[w] = Task.Run(() =>
                {
                    for (int i = from; i < to; i++)
                    {
                        short p = pool[i].protoId;
                        if (p <= 0) continue;
                        int key = p;
                        int cur;
                        part.TryGetValue(key, out cur);
                        part[key] = cur + 1;
                    }
                });
            }
            try
            {
                Task.WaitAll(tasks);
                for (int w = 0; w < workers; w++)
                {
                    foreach (var kv in parts[w])
                    {
                        int cur;
                        counts.TryGetValue(kv.Key, out cur);
                        counts[kv.Key] = cur + kv.Value;
                    }
                }
            }
            catch (Exception)
            {
                for (int i = 1; i < n; i++)   // 并行异常 → 串行兜底重扫（onclick 路径不吞 AggregateException）
                {
                    short p = pool[i].protoId;
                    if (p <= 0) continue;
                    int key = p, cur;
                    counts.TryGetValue(key, out cur);
                    counts[key] = cur + 1;
                }
            }
            return counts;
        }

        /// <summary>
        /// 收集所有属于所选建筑原型的实体 id。只读，可在后台线程调用。
        /// 返回后主线程逐个 DoDismantleObject（降序 = 后建先拆，减少连锁遮挡）。
        /// </summary>
        internal static List<int> CollectTargets(PlanetFactory factory, HashSet<int> protoFilter, bool parallel)
        {
            var list = new List<int>(256);
            if (factory == null || factory.entityPool == null || protoFilter == null || protoFilter.Count == 0) return list;

            EntityData[] pool = factory.entityPool;
            int n = factory.entityCursor;
            if (n < 0) n = 0;
            if (n > pool.Length) n = pool.Length;

            if (!parallel || n < 4096)
            {
                for (int i = 1; i < n; i++)
                {
                    if (protoFilter.Contains(pool[i].protoId)) list.Add(i);
                }
            }
            else
            {
                int workers = Math.Max(2, Math.Min(16, Environment.ProcessorCount));
                int chunk = (n + workers - 1) / workers;
                var parts = new List<int>[workers];
                Task[] tasks = new Task[workers];
                for (int w = 0; w < workers; w++)
                {
                    int from = 1 + w * chunk;
                    int to = Math.Min(n, from + chunk);
                    var part = new List<int>(64);
                    parts[w] = part;
                    tasks[w] = Task.Run(() =>
                    {
                        for (int i = from; i < to; i++)
                        {
                            if (protoFilter.Contains(pool[i].protoId)) part.Add(i);
                        }
                    });
                }
                try
                {
                    Task.WaitAll(tasks);
                    for (int w = 0; w < workers; w++) list.AddRange(parts[w]);
                }
                catch (Exception)
                {
                    for (int i = 1; i < n; i++)   // 并行异常 → 串行兜底
                        if (protoFilter.Contains(pool[i].protoId)) list.Add(i);
                }
            }

            list.Sort((a, b) => b.CompareTo(a));        // 降序：后建先拆
            return list;
        }
    }
}
