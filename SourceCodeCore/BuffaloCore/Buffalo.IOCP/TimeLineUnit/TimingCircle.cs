using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Buffalo.Kernel.Collections
{
    /// <summary>
    /// 兼容公开的周期巡检接口。已激活的数据每圈返回一次，直到显式删除。
    /// 心跳管理器使用独立的单次到期时间轮，不需要分配这些并发字典。
    /// </summary>
    public class TimingCircle<T> : IDisposable where T : notnull
    {
        /// <summary>保护时间轮推进、延迟添加、删除和清理操作。普通添加无需获取此锁。</summary>
        private readonly object _gate = new object();
        /// <summary>每个刻度对应的毫秒数。</summary>
        private readonly long _scale;
        /// <summary>按槽位保存已激活的数据，每转一圈巡检一次。</summary>
        private readonly ConcurrentDictionary<T, bool>[] _arrTimings;
        /// <summary>按槽位记录待激活数据及其首次到期的绝对刻度，各槽的字典按需创建。</summary>
        private readonly Dictionary<T, long>?[] _pending;
        /// <summary>下一刻度要巡检的槽位索引，也是普通添加时的写入位置。</summary>
        private volatile int _currentIndex;
        /// <summary>上次推进或重置时的绝对刻度，用于计算本次跨过的刻度数。</summary>
        private long _lastTick;
        /// <summary>标记时间轮是否已释放，供普通添加时在写入前后检查。</summary>
        private volatile bool _disposed;

        /// <summary>所有已激活的槽位。</summary>
        public ConcurrentDictionary<T, bool>[] AllData => _arrTimings;

        /// <summary>总时间和刻度均以毫秒计。</summary>
        public TimingCircle(long totalTime, long scale)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
            _scale = scale;
            int count = checked((int)Math.Max(1, totalTime / scale));
            _arrTimings = new ConcurrentDictionary<T, bool>[count];
            _pending = new Dictionary<T, long>[count];
            for (int i = 0; i < count; i++)
            {
                _arrTimings[i] = new ConcurrentDictionary<T, bool>();
            }
        }

        /// <summary>设置时间基准，保留现有周期槽位。</summary>
        public void Reset(long time)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _lastTick = time / _scale;
            }
        }

        /// <summary>删除指定槽位中的值，包括尚未到期的数据。</summary>
        public bool DeleteValue(T value, int index)
        {
            lock (_gate)
            {
                if (_disposed || (uint)index >= (uint)_arrTimings.Length)
                {
                    return false;
                }
                bool pending = _pending[index]?.Remove(value) == true;
                return _arrTimings[index].TryRemove(value, out _) || pending;
            }
        }

        /// <summary>清除全部数据。</summary>
        public void Clear()
        {
            lock (_gate)
            {
                for (int i = 0; i < _arrTimings.Length; i++)
                {
                    _arrTimings[i].Clear();
                    _pending[i] = null;
                }
            }
        }

        /// <summary>推进到指定时间。跨多圈时每个槽只返回一次。</summary>
        public void MoveToTime(long curTime, Queue<ConcurrentDictionary<T, bool>> queItems)
        {
            ObjectDisposedException.ThrowIf(!TryMoveToTime(curTime, queItems), this);
        }

        internal bool TryMoveToTime(long curTime, Queue<ConcurrentDictionary<T, bool>> queItems)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return false;
                }
                long tick = curTime / _scale;
                if (tick <= _lastTick)
                {
                    return true;
                }
                long delta = tick - _lastTick;
                int steps = (int)Math.Min(delta, _arrTimings.Length);
                // 先发布下一个写入槽，后续激活延时数据时不阻塞普通添加。
                int start = _currentIndex;
                _currentIndex = GetAddIndex(delta);
                _lastTick = tick;
                for (int i = 0; i < steps; i++)
                {
                    int index = (int)(((long)start + i) % _arrTimings.Length);
                    var slot = _arrTimings[index];
                    var pending = _pending[index];
                    if (pending != null)
                    {
                        foreach (var pair in pending)
                        {
                            if (pair.Value <= tick)
                            {
                                slot[pair.Key] = true;
                                pending.Remove(pair.Key);
                            }
                        }
                        if (pending.Count == 0)
                        {
                            _pending[index] = null;
                        }
                    }
                    queItems.Enqueue(slot);
                }
                return true;
            }
        }

        /// <summary>默认从下一个刻度开始巡检，指定时间则延迟到该时间首次激活。</summary>
        public int AddValue(T value, long time = -1)
        {
            if (time <= 0)
            {
                // 普通添加只依赖一次游标快照。槽字典在整个生命周期内不替换。
                ObjectDisposedException.ThrowIf(_disposed, this);
                int index = _currentIndex;
                var slot = _arrTimings[index];
                slot[value] = true;
                if (_disposed)
                {
                    slot.TryRemove(value, out _);
                    throw new ObjectDisposedException(nameof(TimingCircle<T>));
                }
                return index;
            }

            // 指定首次到期时间时，需要与推进操作一致地读取刻度、游标及待激活表。
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                long due = time / _scale + (time % _scale > 0 ? 1 : 0);
                if (due > _lastTick)
                {
                    int index = GetAddIndex(due - _lastTick - 1);
                    _arrTimings[index].TryRemove(value, out _);
                    (_pending[index] ??= new Dictionary<T, long>())[value] = due;
                    return index;
                }

                _pending[_currentIndex]?.Remove(value);
                _arrTimings[_currentIndex][value] = true;
                return _currentIndex;
            }
        }

        private int GetAddIndex(long count)
        {
            return (int)((_currentIndex + count % _arrTimings.Length) % _arrTimings.Length);
        }

        /// <summary>释放所有槽位中的连接引用。</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    Clear();
                }
            }
        }
    }
}
