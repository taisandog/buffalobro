using GameBoxIOCP.Sources.TimeLineUnit;
using System;
using System.Collections.Generic;

namespace Buffalo.Kernel.Collections
{
    /// <summary>
    /// 单线程维护的单层哈希时间轮。所有时间均为单调时钟的毫秒数。
    /// 槽位只决定检查位置，绝对刻度决定是否到期。
    /// </summary>
    internal sealed class DeadlineWheel
    {
        private readonly LinkedList<TimeIndexColl>?[] _slots;
        private readonly LinkedList<TimeIndexColl> _ready = new();
        internal int Scale { get; }
        internal long CurrentTick { get; private set; }
        internal TimeIndexColl? Ready => _ready.First?.Value;

        internal void Clear()
        {
            _ready.Clear();
            foreach (var slot in _slots)
            {
                slot?.Clear();
            }
        }

        internal DeadlineWheel(int count, int scale, long now)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
            _slots = new LinkedList<TimeIndexColl>[count];
            Scale = scale;
            CurrentTick = now / scale;
        }

        internal static void Remove(TimeIndexColl item)
        {
            var link = item.Link;
            link?.List?.Remove(link);
            item.TimeIndex = -1;
        }

        internal void Schedule(TimeIndexColl item, long deadline)
        {
            Remove(item);
            if (item.Cancelled || deadline == long.MaxValue)
            {
                return;
            }

            var link = item.Link ??= new LinkedListNode<TimeIndexColl>(item);
            // 向上取整，保证不足一格的任务不会提前触发。
            item.ExpireTick = Math.DivRem(Math.Max(0, deadline), Scale, out long rest);
            if (rest != 0)
            {
                item.ExpireTick++;
            }
            if (item.ExpireTick <= CurrentTick)
            {
                _ready.AddLast(link);
                return;
            }

            int index = (int)(item.ExpireTick % _slots.Length);
            item.TimeIndex = index;
            (_slots[index] ??= new LinkedList<TimeIndexColl>()).AddLast(link);
        }

        internal void Advance(long now)
        {
            long target = now / Scale;
            if (target <= CurrentTick)
            {
                return;
            }

            // 长时间暂停后每个槽最多查一次，游标仍然追到真实刻度。
            long steps = Math.Min(target - CurrentTick, _slots.Length);
            for (long i = 1; i <= steps; i++)
            {
                var link = _slots[(CurrentTick + i) % _slots.Length]?.First;
                while (link != null)
                {
                    var next = link.Next;
                    var item = link.Value;
                    if (item.Cancelled || item.ExpireTick <= target)
                    {
                        Remove(item);
                        if (!item.Cancelled)
                        {
                            _ready.AddLast(link);
                        }
                    }
                    link = next;
                }
            }
            CurrentTick = target;
        }
    }
}
