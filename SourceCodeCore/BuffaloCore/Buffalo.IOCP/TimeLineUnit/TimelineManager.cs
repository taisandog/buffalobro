using Buffalo.IOCP.DataProtocol;
using GameBoxIOCP.Sources.TimeLineUnit;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Buffalo.Kernel.Collections
{
    /// <summary>维护连接注册表。每次注册使用独立节点，旧节点的取消或完成不会影响新注册。</summary>
    public class TimelineManager : IDisposable
    {
        private readonly object _gate = new object();
        private int _time;
        private volatile int _scale;
        private readonly bool _managed;
        private volatile bool _disposed;
        private TimingCircle<ClientSocketBase>? _polling;
        private readonly ConcurrentQueue<(TimeIndexColl Item, bool Completed)> _changes = new();

        /// <summary>连接总表。请通过 AddClient 和 RemoveSocket 修改注册关系。</summary>
        public ConcurrentDictionary<ClientSocketBase, TimeIndexColl> Clients { get; } = new();

        /// <summary>刻度（毫秒）。</summary>
        public int Scale => _scale;

        /// <summary>创建支持按槽巡检的连接注册表，时间和刻度单位均为毫秒。</summary>
        public TimelineManager(int time, int scale) : this(time, scale, false)
        {
        }

        internal TimelineManager(int time, int scale, bool managed)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
            _time = time;
            _scale = scale;
            _managed = managed;
            if (!managed)
            {
                _polling = new TimingCircle<ClientSocketBase>(time, scale);
            }
        }

        internal void Configure(int time, int scale)
        {
            lock (_gate)
            {
                _time = time;
                _scale = scale;
                _polling?.Dispose();
                _polling = null;
            }
        }

        // 仅旧版调用方主动要求巡检时才创建兼容视图，不能推进心跳线程的游标。
        private TimingCircle<ClientSocketBase> Polling
        {
            get
            {
                if (_polling == null)
                {
                    _polling = new TimingCircle<ClientSocketBase>(_time, Scale);
                    foreach (var pair in Clients)
                    {
                        pair.Value.PollingIndex = _polling.AddValue(pair.Key);
                    }
                }
                return _polling;
            }
        }

        /// <summary>重设巡检视图的时间基准。</summary>
        public void Reset(long time)
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    Polling.Reset(time);
                }
            }
        }

        /// <summary>添加连接，重复注册时返回 false。</summary>
        public bool AddClient(ClientSocketBase socket)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return false;
                }
                var item = new TimeIndexColl(socket);
                if (_managed && Interlocked.CompareExchange(ref socket.ScheduleOwner, this, null) != null)
                {
                    return false;
                }
                // 先发布归属再复查关闭状态，避免与 Close 交错时留下孤立注册。
                if ((_managed && socket.IsClosing) || !Clients.TryAdd(socket, item))
                {
                    if (_managed)
                    {
                        Interlocked.CompareExchange(ref socket.ScheduleOwner, null, this);
                    }
                    return false;
                }
                if (_polling != null)
                {
                    item.PollingIndex = _polling.AddValue(socket);
                }
                if (_managed)
                {
                    Request(item);
                }
                else
                {
                    item.TimeIndex = item.PollingIndex;
                }
                return true;
            }
        }

        /// <summary>移除注册，同时清理指定的巡检槽。</summary>
        public bool RemoveSocket(ClientSocketBase socket, ConcurrentDictionary<ClientSocketBase, bool>? forceDelete = null)
        {
            lock (_gate)
            {
                forceDelete?.TryRemove(socket, out _);
                return Clients.TryGetValue(socket, out var item) && Remove(item);
            }
        }

        internal bool Remove(TimeIndexColl item, long? timeoutObserved = null)
        {
            lock (_gate)
            {
                if (!IsCurrent(item) ||
                    (timeoutObserved.HasValue && !item.Connection.TryClaimTimeout(timeoutObserved.Value)))
                {
                    return false;
                }
                var socket = item.Connection;
                item.Cancelled = true;
                Clients.TryRemove(socket, out _);
                _polling?.DeleteValue(socket, item.PollingIndex);
                if (_managed)
                {
                    Interlocked.CompareExchange(ref socket.ScheduleOwner, null, this);
                    Request(item);
                }
                return true;
            }
        }

        internal bool IsCurrent(TimeIndexColl item)
        {
            return !_disposed && !item.Cancelled && item.Connection != null &&
                Clients.TryGetValue(item.Connection, out var current) && current == item;
        }

        internal void Request(ClientSocketBase socket)
        {
            if (Clients.TryGetValue(socket, out var item))
            {
                Request(item);
            }
        }

        internal void Request(TimeIndexColl item)
        {
            // 合并相同注册的连续通知。执行中的节点由完成通知统一重新计算。
            if (!_disposed && item.Connection != null && Interlocked.Exchange(ref item.Pending, 1) == 0)
            {
                _changes.Enqueue((item, false));
            }
        }

        internal void Complete(TimeIndexColl item)
        {
            if (!_disposed)
            {
                _changes.Enqueue((item, true));
            }
        }

        internal bool TryTakeChange(out TimeIndexColl item)
        {
            if (!_changes.TryDequeue(out var change))
            {
                item = null!;
                return false;
            }
            item = change.Item;
            if (change.Completed)
            {
                item.Executing = false;
            }
            else
            {
                Interlocked.Exchange(ref item.Pending, 0);
            }
            return true;
        }

        /// <summary>推进兼容巡检视图，不会消费或取消心跳任务。</summary>
        public void MoveToTimeCheckTime(long curTime, Queue<ConcurrentDictionary<ClientSocketBase, bool>> queItems)
        {
            TimingCircle<ClientSocketBase>? polling;
            lock (_gate)
            {
                polling = _disposed ? null : Polling;
            }
            polling?.TryMoveToTime(curTime, queItems);
        }

        /// <summary>取消全部连接注册，保留注册表供继续使用。</summary>
        public void Clear()
        {
            lock (_gate)
            {
                foreach (var pair in Clients)
                {
                    Remove(pair.Value);
                }
                _polling?.Clear();
            }
        }

        /// <summary>取消全部注册并停止接受新连接。</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                foreach (var pair in Clients)
                {
                    pair.Value.Cancelled = true;
                    Interlocked.CompareExchange(ref pair.Key.ScheduleOwner, null, this);
                }
                Clients.Clear();
                _changes.Clear();
                _polling?.Dispose();
            }
        }
    }
}
