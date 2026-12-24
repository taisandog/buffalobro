using Buffalo.IOCP.DataProtocol;
using Buffalo.Kernel.Collections;
using GameBoxIOCP.Sources.TimeLineUnit;
using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Buffalo.IOCP
{
    /// <summary>管理连接超时、主动心跳、数据重发和空连接回收。所有间隔均以毫秒计。</summary>
    public class HeartManager
    {
        private static readonly long _origin = TimeProvider.System.GetTimestamp();
        internal static long Now => TimeProvider.System.GetElapsedTime(_origin).Ticks / TimeSpan.TicksPerMillisecond;

        private readonly object _lifecycle = new object();
        private volatile HeartLoop? _loop;
        private volatile bool _needSendheart = true;
        private readonly int _disconnectInterval;

        /// <summary>接收超时间隔。</summary>
        public int TimeOut { get; }
        /// <summary>心跳间隔，前三项关闭时沿用空连接检查间隔。</summary>
        public int TimeHeart { get; }
        /// <summary>待确认包重发间隔。</summary>
        public int TimeResend { get; }
        /// <summary>配置的主动心跳间隔。</summary>
        public int TimeHeartSource { get; }
        /// <summary>日志输出器。</summary>
        public IConnectMessage Message { get; }
        /// <summary>当前调度器的连接注册表，停止时为空。</summary>
        public TimelineManager? Clients => _loop?.Timeline;
        /// <summary>心跳调度是否已启动。</summary>
        public bool Running => _loop != null;
        /// <summary>注册连接数。</summary>
        public int Count => Clients?.Clients.Count ?? 0;

        /// <summary>切换主动心跳时，已注册的连接也要重新计算最近到期时间。</summary>
        public bool NeedSendheart
        {
            get => _needSendheart;
            set
            {
                _needSendheart = value;
                var timeline = Clients;
                if (timeline != null && TimeHeartSource > 0)
                {
                    foreach (var pair in timeline.Clients)
                    {
                        timeline.Request(pair.Value);
                    }
                }
            }
        }

        /// <summary>前三项都关闭时，timeCheckDisconnect 指定空连接检查间隔。</summary>
        public HeartManager(int timeOut, int timeHeart, int timeResend, int timeCheckDisconnect, IConnectMessage message)
        {
            TimeOut = timeOut;
            TimeResend = timeResend;
            TimeHeartSource = timeHeart;
            bool onlyDisconnect = timeOut <= 0 && timeHeart <= 0 && timeResend <= 0;
            TimeHeart = onlyDisconnect ? timeCheckDisconnect : timeHeart;
            // 仅重发且没有待确认包等情况下，保留低频空连接回收。
            _disconnectInterval = onlyDisconnect && timeCheckDisconnect > 0 ? timeCheckDisconnect : 30000;
            Message = message;
        }

        /// <summary>检查连接是否已注册。</summary>
        public bool ExistsClient(ClientSocketBase client) => Clients?.Clients.ContainsKey(client) == true;
        /// <summary>注册连接，未启动或重复注册时返回 false。</summary>
        public bool AddClient(ClientSocketBase client) => Clients?.AddClient(client) == true;
        /// <summary>取消连接的调度。</summary>
        public bool RemoveSocket(ClientSocketBase socket) => Clients?.RemoveSocket(socket) ?? true;

        /// <summary>检查已启动的调度线程。</summary>
        public void CheckRunning()
        {
            lock (_lifecycle)
            {
                if (_loop != null && !_loop.IsAlive)
                {
                    StartHeart(_loop.TotalTime, _loop.Timeline.Scale);
                }
            }
        }

        internal void EnsureStarted()
        {
            lock (_lifecycle)
            {
                if (_loop == null)
                {
                    StartHeart();
                }
            }
        }

        /// <summary>自动选择刻度并启动调度。</summary>
        public void StartHeart() => StartHeart(0, 0);

        /// <summary>指定一圈时长和刻度。未指定时按最短有效间隔选择刻度，默认 512 格。</summary>
        public void StartHeart(int totalCircleTime, int scale)
        {
            if (totalCircleTime <= 0 || scale <= 0)
            {
                int shortest = _disconnectInterval;
                if (TimeOut > 0) shortest = Math.Min(shortest, TimeOut);
                if (TimeHeartSource > 0) shortest = Math.Min(shortest, TimeHeartSource);
                if (TimeResend > 0) shortest = Math.Min(shortest, TimeResend);
                scale = Math.Clamp(shortest / 10, 1, 100);
                totalCircleTime = 512 * scale;
            }

            lock (_lifecycle)
            {
                var previous = _loop;
                if (previous != null && previous.IsAlive)
                {
                    if (previous.TotalTime != totalCircleTime || previous.Timeline.Scale != scale)
                    {
                        previous.Configure(totalCircleTime, scale);
                    }
                    return;
                }

                var next = new HeartLoop(this, totalCircleTime, scale);
                _loop = null;
                previous?.Stop();
                next.Start();
                _loop = next;
            }
        }

        /// <summary>唤醒并等待调度线程退出。回调可以在自身执行期间停止管理器。</summary>
        public void StopHeart()
        {
            HeartLoop? loop;
            lock (_lifecycle)
            {
                loop = _loop;
                _loop = null;
                loop?.Stop();
            }
            loop?.WaitForCallbacks();
        }

        private long NextDeadline(TimeIndexColl item, long now)
        {
            var socket = item.Connection;
            long deadline = long.MaxValue;
            if (TimeOut > 0)
            {
                deadline = Math.Min(deadline, socket.LastReceiveTick + TimeOut);
            }
            if (NeedSendheart && TimeHeartSource > 0)
            {
                long heart = Math.Max(item.NextHeart, socket.LastSendTick + TimeHeartSource);
                deadline = Math.Min(deadline, heart);
            }
            if (TimeResend > 0)
            {
                long oldest = socket.DataManager?.OldestSendTick ?? long.MaxValue;
                if (oldest != long.MaxValue)
                {
                    deadline = Math.Min(deadline, oldest + TimeResend);
                }
            }

            if (deadline != long.MaxValue)
            {
                return deadline;
            }
            if (item.NextDisconnect == 0)
            {
                item.NextDisconnect = now + _disconnectInterval;
            }
            return item.NextDisconnect;
        }

        private void CheckConnection(TimelineManager timeline, TimeIndexColl item)
        {
            var socket = item.Connection;
            if (!socket.Connected)
            {
                if (timeline.Remove(item))
                {
                    socket.HandleClose("连接已断开");
                    socket.Close(true);
                }
                return;
            }

            long now = Now;
            item.NextDisconnect = now + _disconnectInterval;
            long received = socket.LastReceiveTick;
            if (TimeOut > 0 && now - received >= TimeOut)
            {
                // 排队期间可能再次收包。只有本次观察到的接收时间仍有效才能关闭。
                if (timeline.Remove(item, received))
                {
                    socket.HandleClose("连接接收超时");
                    socket.Close(true);
                }
                return;
            }

            if (NeedSendheart && TimeHeartSource > 0 && now >= item.NextHeart &&
                now - socket.LastSendTick >= TimeHeartSource && timeline.IsCurrent(item))
            {
                // 自定义心跳可能不发送数据，避免反复投递已经到期的节点。
                item.NextHeart = now + TimeHeartSource;
                socket.SendHeard();
            }

            if (TimeResend > 0 && timeline.IsCurrent(item) && socket.DataManager is { } manager)
            {
                long oldest = manager.OldestSendTick;
                if (oldest != long.MaxValue && now - oldest >= TimeResend)
                {
                    manager.CheckResend(TimeResend, now);
                }
            }
        }

        // 每次启动独立拥有时间轮、停止信号和工作队列，旧回调不能向新一轮归还节点。
        private sealed class HeartLoop
        {
            private readonly HeartManager _owner;
            private DeadlineWheel _wheel;
            private DeadlineWheel? _pendingWheel;
            private readonly AutoResetEvent _wake = new(false);
            private volatile bool _stopping;
            private readonly Thread _thread;
            private readonly Channel<TimeIndexColl> _work = Channel.CreateBounded<TimeIndexColl>(
                new BoundedChannelOptions(1024) { SingleWriter = true });
            private readonly Task[] _workers = new Task[Math.Clamp(Environment.ProcessorCount, 2, 8)];
            [ThreadStatic]
            private static HeartLoop? _callback;
            internal readonly TimelineManager Timeline;
            internal int TotalTime { get; private set; }
            internal bool IsAlive => _thread.IsAlive;

            internal HeartLoop(HeartManager owner, int totalTime, int scale)
            {
                _owner = owner;
                TotalTime = totalTime;
                Timeline = new TimelineManager(totalTime, scale, true);
                _wheel = new DeadlineWheel(Math.Max(1, totalTime / scale), scale, Now);
                _thread = new Thread(Run) { IsBackground = true, Name = "Buffalo.IOCP 心跳调度" };
            }

            internal void Start()
            {
                for (int i = 0; i < _workers.Length; i++)
                {
                    _workers[i] = ProcessWorkAsync();
                }
                _thread.Start();
            }

            internal void Configure(int totalTime, int scale)
            {
                var replacement = new DeadlineWheel(Math.Max(1, totalTime / scale), scale, Now);
                TotalTime = totalTime;
                Timeline.Configure(totalTime, scale);
                Interlocked.Exchange(ref _pendingWheel, replacement);
                _wake.Set();
            }

            internal void Stop()
            {
                _stopping = true;
                _wake.Set();
                _thread.Join();
                _wheel.Clear();
                Timeline.Dispose();
                _work.Writer.TryComplete();
                _wake.Dispose();
            }

            internal void WaitForCallbacks()
            {
                if (_callback != this)
                {
                    Task.WaitAll(_workers, 3000);
                }
            }

            private void Run()
            {
                while (!_stopping)
                {
                    // 改变刻度时保留所有连接及执行中的回调，只有调度线程可以替换槽位。
                    if (Interlocked.Exchange(ref _pendingWheel, null) is { } replacement)
                    {
                        _wheel.Clear();
                        _wheel = replacement;
                        foreach (var pair in Timeline.Clients)
                        {
                            Timeline.Request(pair.Value);
                        }
                    }
                    long now = Now;
                    _wheel.Advance(now);
                    // 限制单次处理的更新数，持续注册时也要给已到期任务留出执行机会。
                    int budget = 4096;
                    while (budget > 0 && Timeline.TryTakeChange(out var item))
                    {
                        budget--;
                        if (item.Cancelled)
                        {
                            DeadlineWheel.Remove(item);
                        }
                        else if (!item.Executing)
                        {
                            _wheel.Schedule(item, _owner.NextDeadline(item, now));
                        }
                    }

                    while (_wheel.Ready is { } ready && !_stopping)
                    {
                        if (ready.Cancelled)
                        {
                            DeadlineWheel.Remove(ready);
                            continue;
                        }

                        // 正常收发只更新时间，到原定刻度再延迟调度。
                        long deadline = _owner.NextDeadline(ready, now);
                        if (deadline > now)
                        {
                            _wheel.Schedule(ready, deadline);
                            continue;
                        }
                        if (!_work.Writer.TryWrite(ready))
                        {
                            break;
                        }
                        DeadlineWheel.Remove(ready);
                        ready.Executing = true;
                    }

                    if (budget > 0)
                    {
                        long delay = (_wheel.CurrentTick + 1) * _wheel.Scale - Now;
                        _wake.WaitOne(_wheel.Ready == null ? (int)Math.Max(0, delay) : 1);
                    }
                }
            }

            private async Task ProcessWorkAsync()
            {
                while (await _work.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    while (_work.Reader.TryRead(out var item))
                    {
                        if (_owner._loop != this || !Timeline.IsCurrent(item))
                        {
                            continue;
                        }
                        _callback = this;
                        try
                        {
                            _owner.CheckConnection(Timeline, item);
                        }
                        catch (Exception ex)
                        {
                            try
                            {
                                if (Util.HasShowError(_owner.Message))
                                {
                                    _owner.Message.LogError(ex.ToString());
                                }
                            }
                            catch { /* 日志回调不能终止工作线程。 */ }
                        }
                        finally
                        {
                            _callback = null;
                            Timeline.Complete(item);
                        }
                    }
                }
            }
        }
    }
}
