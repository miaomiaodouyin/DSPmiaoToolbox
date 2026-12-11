// ---------------------------------------------------------------------------
// FdRefundAggregator.cs —— 批量拆除的聚合返还器（1.6.0 → 1.8.0）
// 问题：走原版 DoDismantleObject 时，每个建筑都要 TryAddItemToPackage + UIItemup.Up
//       各一次——千级建筑 = 千次背包调用 + 千个"+1"弹字，这是批量拆除卡顿的大头之一。
// 方案：拆解照旧（1.8.0 起为 UXAssist 同款三件套快速路径，引擎逻辑与全部模组钩子保留），
//       物资改为按类型累积，定期 Flush：每类型一次背包入包 + 一次汇总弹字。
//       物资 100% 返还，只省调用次数（1000 次 → 按类型几次）。
// 1.8.0：增加增产剂加成件数（inc）记账——物流站库存回收要按原版同参传 inc。
// 背包满：TryAddItemToPackage 返回实际入包数，塞不下的部分计入 LostValue
//       （与原版逐对象路径的丢失行为一致，这里显式统计并在完成汇总里报告）。
// ---------------------------------------------------------------------------
using System.Collections.Generic;

namespace DSPBlueprintOffset
{
    /// <summary>聚合返还器。仅主线程调用（Add/Flush 均触达游戏 API），无锁。</summary>
    internal class FdRefundAggregator
    {
        private readonly Dictionary<int, long> _valueByProto = new Dictionary<int, long>();   // 待写入：类型 → 件数合计
        private readonly Dictionary<int, long> _incByProto = new Dictionary<int, long>();     // 1.8.0：类型 → 增产加成件数合计
        private readonly HashSet<int> _typesTouched = new HashSet<int>();                     // 任务级：碰过多少种类型
        private int _totalCount;                                                              // 任务级：应返还件数合计
        private long _lostValue;                                                              // 任务级：未能入包的件数

        public int TotalCount { get { return _totalCount; } }
        public long LostValue { get { return _lostValue; } }
        public int TypesTouched { get { return _typesTouched.Count; } }
        public bool HasPending { get { return _valueByProto.Count > 0; } }

        /// <summary>记一笔应返还物资（先记账，等 Flush 才真正入包）。inc = 增产剂加成件数。
        /// 注意：value 一律是件数（游戏 ObjectAssetValue 只返回 0/1，不产生"价值"概念）。</summary>
        public void Add(int protoId, int value, int inc = 0)
        {
            if (protoId <= 0) return;
            if (value < 0) value = 0;
            if (inc < 0) inc = 0;
            long v, s;
            _valueByProto[protoId] = (_valueByProto.TryGetValue(protoId, out v) ? v : 0) + value;
            _incByProto[protoId] = (_incByProto.TryGetValue(protoId, out s) ? s : 0) + inc;
            _typesTouched.Add(protoId);
            _totalCount += value;   // 件数合计：一笔可为多件
        }

        /// <summary>把累积物资真正写进背包：每类型一次 TryAddItemToPackage + 一次 UIItemup 汇总弹字。
        /// 返回 false = 返还通道异常（调用方应熔断，改走原版逐对象路径）。</summary>
        public bool Flush(Player player)
        {
            if (_valueByProto.Count == 0) return true;
            if (player == null)
            {
                FdPlugin.Warn("聚合返还中止：找不到玩家（本帧应返还价值 " + SumPending() + " 未入包）。");
                CountPendingLost();
                _valueByProto.Clear();
                return false;
            }
            bool ok = true;
            foreach (KeyValuePair<int, long> kv in _valueByProto)
            {
                int protoId = kv.Key;
                long want = kv.Value;
                if (want <= 0) continue;
                if (want > int.MaxValue) _lostValue += want - int.MaxValue;   // 截断溢出的部分显式计入丢失
                int count = want > int.MaxValue ? int.MaxValue : (int)want;
                long incSum;
                _incByProto.TryGetValue(protoId, out incSum);
                int inc = incSum > int.MaxValue ? int.MaxValue : (int)incSum;
                try
                {
                    // 与原版 DoDismantleObject 同参（末参 lastEntityId=0：批量时无单一来源实体）
                    int added = player.TryAddItemToPackage(protoId, count, inc, true, 0, false);
                    if (added > 0) UIItemup.Up(protoId, added);
                    if (added < count) _lostValue += count - added;
                }
                catch (System.Exception ex)
                {
                    _lostValue += count;
                    ok = false;
                    FdPlugin.Warn("聚合返还异常（类型 " + protoId + " 共 " + count + " 件未入包）：" + ex.Message);
                }
            }
            _valueByProto.Clear();
            _incByProto.Clear();
            return ok;
        }

        /// <summary>任意时机安全落袋（中止/场景切换时用）：用当前主玩家把待写入队列冲进背包。</summary>
        public void SafeFlush()
        {
            if (_valueByProto.Count == 0) return;
            Player p = null;
            try { p = GameMain.mainPlayer; } catch { }
            Flush(p);
        }

        private long SumPending()
        {
            long s = 0;
            foreach (KeyValuePair<int, long> kv in _valueByProto) s += kv.Value;
            return s;
        }

        private void CountPendingLost()
        {
            foreach (KeyValuePair<int, long> kv in _valueByProto) _lostValue += kv.Value;
        }

        /// <summary>新一轮批量拆除前清零全部任务级统计与待写入队列。</summary>
        public void ResetJob()
        {
            _valueByProto.Clear();
            _incByProto.Clear();
            _typesTouched.Clear();
            _totalCount = 0;
            _lostValue = 0;
        }
    }
}
