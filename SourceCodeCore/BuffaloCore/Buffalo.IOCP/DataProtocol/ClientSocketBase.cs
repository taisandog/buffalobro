using System;
using System.Buffers;
using System.IO;
using System.IO.Pipelines;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Buffalo.IOCP.DataProtocol
{
    /// <summary>
    /// 连接事件
    /// </summary>
    /// <param name="clientSocket">客户端连接</param>
    public delegate void SocketEvent(ClientSocketBase clientSocket);

    /// <summary>
    /// 数据事件
    /// </summary>
    /// <param name="socket">客户端连接</param>
    /// <param name="data">数据包</param>
    public delegate void DataEvent(ClientSocketBase socket, DataPacketBase data);

    /// <summary>
    /// 通知事件
    /// </summary>
    /// <param name="clientSocket">客户端连接</param>
    public delegate void MessageEvent(ClientSocketBase clientSocket);

    /// <summary>
    /// 一般通知事件
    /// </summary>
    public delegate bool NormalMessageHandle(ClientSocketBase clientSocket, int type, object message);

    /// <summary>
    /// 连接处理错误
    /// </summary>
    public delegate void ClientSocketError(ClientSocketBase clientSocket, Exception ex);

    /// <summary>
    /// 数据通讯处理基类（基于 System.IO.Pipelines 零字节空闲等待与池化零拷贝收发）
    /// </summary>
    public abstract partial class ClientSocketBase : IDisposable
    {
        /// <summary>
        /// 单批吸纳/合并的最大字节数（64KB）
        /// </summary>
        private const int MaxBatchBytes = 64 * 1024;

        #region 事件与TLS流
        /// <summary>
        /// 收到数据事件
        /// </summary>
        private event DataEvent? OnReceiveData;

        private SocketCertConfig? _certConfig;

        /// <summary>
        /// 加密证书配置
        /// </summary>
        public SocketCertConfig? CertConfig
        {
            get { return _certConfig; }
        }

        /// <summary>
        /// 重建 TLS 加密字节流
        /// </summary>
        private void RebuildTlsStream()
        {
            if (_certConfig == null || _bindSocket == null)
            {
                return;
            }
            CloseTlsStream();

            _netStream = new NetworkStream(_bindSocket, ownsSocket: false);
            _tlsStream = _certConfig.CreateStream(_netStream, _isServerSocket);
        }

        /// <summary>
        /// 关闭并释放 TLS 流与网络流
        /// </summary>
        private void CloseTlsStream()
        {
            SslStream? sslStream = Interlocked.Exchange(ref _tlsStream, null);
            if (sslStream != null)
            {
                try
                {
                    sslStream.Close();
                    sslStream.Dispose();
                }
                catch { }
            }

            NetworkStream? netStream = Interlocked.Exchange(ref _netStream, null);
            if (netStream != null)
            {
                try
                {
                    netStream.Close();
                    netStream.Dispose();
                }
                catch { }
            }
        }

        /// <summary>
        /// 注册数据接收处理器并启动 Pipeline 接收循环（幂等启动）
        /// </summary>
        /// <param name="receiveData">接收数据回调</param>
        public void AddReceiveDataHandle(DataEvent receiveData)
        {
            OnReceiveData += receiveData;
            StartReceive();
        }

        /// <summary>
        /// 通讯已经关闭
        /// </summary>
        public event MessageEvent? OnClose;

        /// <summary>
        /// 通讯错误
        /// </summary>
        public event ClientSocketError? OnError;

        /// <summary>
        /// 内部同步锁对象
        /// </summary>
        internal readonly object _lokRootObject = new object();

        /// <summary>
        /// 一般通知事件
        /// </summary>
        public event NormalMessageHandle? OnMessage;

        /// <summary>
        /// 当前的加密Stream
        /// </summary>
        private SslStream? _tlsStream;

        /// <summary>
        /// 网络流
        /// </summary>
        private NetworkStream? _netStream;
        #endregion

        /// <summary>
        /// 释放连接资源
        /// </summary>
        public void Dispose()
        {
            Close();
        }

        #region 属性与Pipeline状态
        protected Socket? _bindSocket;

        /// <summary>
        /// 绑定的Socket连接
        /// </summary>
        public Socket? BindSocket
        {
            get { return _bindSocket; }
        }

        protected DataManager? _dataManager;

        /// <summary>
        /// 数据包管理
        /// </summary>
        public DataManager? DataManager
        {
            get { return _dataManager; }
        }

        protected INetProtocol _netProtocol;

        /// <summary>
        /// 协议适配器
        /// </summary>
        public INetProtocol NetProtocol
        {
            get { return _netProtocol; }
        }

        /// <summary>
        /// 是否处于有效连接状态
        /// </summary>
        public bool Connected
        {
            get
            {
                Socket? sock = _bindSocket;
                return Volatile.Read(ref _isClosed) == 0 && sock != null && sock.Connected;
            }
        }

        /// <summary>
        /// 接收方向的 Pipeline 实例
        /// </summary>
        protected Pipe? _receivePipe;

        /// <summary>
        /// 接收方向的 Pipeline 读取器
        /// </summary>
        public PipeReader? Input
        {
            get { return _receivePipe?.Reader; }
        }

        /// <summary>
        /// 发送方向的 Pipeline 实例（按需延迟初始化）
        /// </summary>
        private Pipe? _sendPipe;

        private const int IoIdle = 0;
        private const int IoActive = 1;
        private const int IoClosed = 2;
        private CancellationTokenSource? _cts;
        private readonly CancellationToken _connectionToken;
        private int _receiveState = IoIdle;
        private int _sendState = IoIdle;
        private int _isClosed = 0;
        private int _hasHandledClose = 0;
        private volatile string? _pendingCloseReason;
        private Exception? _pendingReceiveError;

        private readonly object _lokBackpressure = new object();
        private long _unconsumedReceiveBytes = 0;
        private bool _readerNeedsMoreFrameData = false;
        private TaskCompletionSource<bool>? _receiveBackpressureTcs = null;

        /// <summary>
        /// 当前接收管道内尚未被业务层消费的字节数（供监控与背压诊断）
        /// </summary>
        public long UnconsumedReceiveBytes
        {
            get { return Volatile.Read(ref _unconsumedReceiveBytes); }
        }

        /// <summary>
        /// 连接超时时间
        /// </summary>
        protected int _outTime;

        /// <summary>
        /// 最后收到数据时间
        /// </summary>
        public DateTime LastReceiveTime
        {
            set;
            get;
        }

        /// <summary>
        /// 最后发送数据时间
        /// </summary>
        public DateTime LastSendTime
        {
            set;
            get;
        }

        protected IPEndPoint? _remoteIP;

        /// <summary>
        /// 远程IP终端节点
        /// </summary>
        public IPEndPoint? RemoteIP
        {
            get
            {
                Socket? sock = _bindSocket;
                if (_remoteIP == null && sock != null)
                {
                    try
                    {
                        _remoteIP = sock.RemoteEndPoint as IPEndPoint;
                    }
                    catch { }
                }
                return _remoteIP;
            }
        }

        /// <summary>
        /// 远程主机IP
        /// </summary>
        protected string? _HostIP;

        /// <summary>
        /// 远程主机IP
        /// </summary>
        public string? HostIP
        {
            get
            {
                if (_HostIP == null && RemoteIP != null)
                {
                    _HostIP = RemoteIP.Address.ToString();
                }
                return _HostIP;
            }
        }

        protected int _port = -1;

        /// <summary>
        /// 远程主机端口
        /// </summary>
        public int Port
        {
            get
            {
                if (_port < 0 && RemoteIP != null)
                {
                    _port = RemoteIP.Port;
                }
                return _port;
            }
        }

        /// <summary>
        /// 当前是否正在执行异步发送
        /// </summary>
        protected bool IsSend
        {
            get { return Volatile.Read(ref _sendState) == IoActive; }
        }

        /// <summary>
        /// 心跳管理
        /// </summary>
        protected HeartManager? _heartmanager;

        /// <summary>
        /// 心跳管理器
        /// </summary>
        public HeartManager? HeartManager
        {
            get { return _heartmanager; }
        }

        /// <summary>
        /// 本连接ID
        /// </summary>
        protected long _id = 0;

        /// <summary>
        /// 本连接ID
        /// </summary>
        public long Id
        {
            get { return _id; }
        }
        #endregion

        #region 构造与收发核心
        protected static long _autoincrementId = 0;
        protected static readonly object autoLock = new object();

        private static readonly INetProtocol _defaultAdapter = new FastNetAdapter();

        /// <summary>
        /// 创建默认协议适配器
        /// </summary>
        /// <returns>协议适配器</returns>
        protected virtual INetProtocol CreateDefaultAdapter()
        {
            return _defaultAdapter;
        }

        private readonly bool _isServerSocket = false;

        /// <summary>
        /// 是否服务器监听接入连接
        /// </summary>
        public bool IsServerSocket
        {
            get { return _isServerSocket; }
        }

        /// <summary>
        /// 创建客户端 Socket 包装连接
        /// </summary>
        /// <param name="socket">底层 Socket</param>
        /// <param name="maxSendPool">最大发送队列</param>
        /// <param name="maxLostPool">最大重发队列</param>
        /// <param name="isServerSocket">是否服务端接入连接</param>
        /// <param name="heartManager">心跳管理器</param>
        /// <param name="netProtocol">网络协议适配器</param>
        /// <param name="certConfig">TLS 证书配置</param>
        protected ClientSocketBase(Socket socket, int maxSendPool, int maxLostPool, bool isServerSocket,
            HeartManager? heartManager, INetProtocol? netProtocol, SocketCertConfig? certConfig)
        {
            _cts = new CancellationTokenSource();
            _connectionToken = _cts.Token;
            _netProtocol = netProtocol ?? CreateDefaultAdapter();
            _certConfig = certConfig;
            _isServerSocket = isServerSocket;
            _dataManager = new DataManager(maxSendPool, maxLostPool, this, _netProtocol);
            _bindSocket = socket;

            if (socket != null)
            {
                try
                {
                    _remoteIP = socket.RemoteEndPoint as IPEndPoint;
                }
                catch { }
            }

            lock (autoLock)
            {
                _id = _autoincrementId;
                _autoincrementId++;

                if (_netProtocol.ShowLog)
                {
                    _netProtocol.Log("SocketCreate:id=" + _id);
                }
            }

            _receivePipe = new Pipe(_netProtocol.CreateReceivePipeOptions());

            LastSendTime = DateTime.Now;
            LastReceiveTime = DateTime.Now;

            if (_certConfig != null)
            {
                RebuildTlsStream();
            }
            if (heartManager != null)
            {
                heartManager.AddClient(this);
                _heartmanager = heartManager;
            }
        }

        /// <summary>
        /// 入队并触发异步发送数据包
        /// </summary>
        /// <param name="dataPacket">数据包</param>
        public virtual void SendPacket(DataPacketBase dataPacket)
        {
            if (dataPacket == null || Volatile.Read(ref _isClosed) != 0)
            {
                return;
            }

            string? err = null;
            bool canSend = false;
            lock (_lokRootObject)
            {
                if (Connected && _dataManager != null)
                {
                    canSend = true;
                    err = _dataManager.AddData(dataPacket);
                }
            }

            if (err != null)
            {
                PutMessageEvent(1, err);
            }
            if (canSend)
            {
                TriggerSend();
            }
        }

        /// <summary>
        /// 发送字节数组
        /// </summary>
        /// <param name="data">数据</param>
        public abstract DataPacketBase Send(byte[] data);

        /// <summary>
        /// 发送字符串
        /// </summary>
        /// <param name="data">文本数据</param>
        public abstract DataPacketBase Send(string data);

        /// <summary>
        /// 发送原始字节数组数据（不附加协议帧头）
        /// </summary>
        /// <param name="data">原始字节数组</param>
        public virtual DataPacketBase SendRaw(byte[] data)
        {
            DataPacketBase dp = new DataPacketBase
            {
                IsRaw = true,
                Data = data
            };
            SendPacket(dp);
            return dp;
        }

        /// <summary>
        /// 执行重发队列触发
        /// </summary>
        internal void RunSend()
        {
            TriggerSend();
        }

        /// <summary>
        /// 无锁抢占触发后台批量 Pipeline 发送循环（空闲连接零驻留任务）
        /// </summary>
        protected void TriggerSend()
        {
            if (Volatile.Read(ref _isClosed) != 0 || !Connected)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _sendState, IoActive, IoIdle) == IoIdle)
            {
                _ = ProcessSendQueueAsync();
            }
        }

        /// <summary>
        /// 异步批量排空发送队列，通过发送 Pipe 将多包连续编码进共享内存池并合并写入 Socket/SslStream
        /// </summary>
        private async Task ProcessSendQueueAsync()
        {
            bool ownsSendPipe = true;
            try
            {
                if (Volatile.Read(ref _isClosed) != 0)
                {
                    return;
                }

                Pipe sendPipe = _sendPipe ??= new Pipe(_netProtocol.CreateSendPipeOptions());
                PipeWriter writer = sendPipe.Writer;
                PipeReader reader = sendPipe.Reader;
                CancellationToken token = _connectionToken;

                while (true)
                {
                    while (Volatile.Read(ref _isClosed) == 0 && Connected && !token.IsCancellationRequested)
                    {
                        int batchCount = WriteSendBatch(writer);
                        if (batchCount == 0)
                        {
                            break;
                        }

                        FlushResult flushResult = await writer.FlushAsync(token).ConfigureAwait(false);
                        if (flushResult.IsCanceled || flushResult.IsCompleted)
                        {
                            break;
                        }

                        if (reader.TryRead(out ReadResult readResult))
                        {
                            ReadOnlySequence<byte> outBuffer = readResult.Buffer;
                            try
                            {
                                if (!outBuffer.IsEmpty)
                                {
                                    await SendSequenceAsync(outBuffer, token).ConfigureAwait(false);
                                    LastSendTime = DateTime.Now;
                                }
                            }
                            finally
                            {
                                reader.AdvanceTo(outBuffer.End);
                            }
                        }
                    }

                    ownsSendPipe = false;
                    ReleaseSendOwnership();

                    DataManager? dm = _dataManager;
                    if (Volatile.Read(ref _isClosed) != 0 || !Connected || token.IsCancellationRequested || dm == null || dm.IsSendQueueEmpty)
                    {
                        break;
                    }
                    if (Interlocked.CompareExchange(ref _sendState, IoActive, IoIdle) != IoIdle)
                    {
                        break;
                    }
                    ownsSendPipe = true;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                try
                {
                    if (_netProtocol.ShowError)
                    {
                        _netProtocol.LogError("Send Error:" + ex.ToString());
                    }
                }
                catch { }
                if (Volatile.Read(ref _isClosed) == 0)
                {
                    string reason = ex is SocketException socketError ? socketError.SocketErrorCode.ToString() : ex.Message;
                    HandleClose("Client error:" + reason);
                    Close(true);
                }
            }
            finally
            {
                if (ownsSendPipe)
                {
                    ReleaseSendOwnership();
                }
            }
        }

        private void ReleaseSendOwnership()
        {
            // 若关闭时仍在发送，由当前循环在底层写入结束后释放管道。
            if (Interlocked.CompareExchange(ref _sendState, IoIdle, IoActive) == IoClosed)
            {
                CompletePipe(Interlocked.Exchange(ref _sendPipe, null));
            }
        }

        /// <summary>
        /// 同步将一批待发数据包编码写入发送 PipeWriter（减少异步状态机字段并兼容 C# 12 Span 限制）
        /// </summary>
        /// <param name="writer">发送管道写入器</param>
        /// <returns>本次写入的数据包个数</returns>
        private int WriteSendBatch(PipeWriter writer)
        {
            int batchCount = 0;
            int batchBytes = 0;

            while (batchBytes < MaxBatchBytes)
            {
                DataPacketBase? dataPacket = null;
                lock (_lokRootObject)
                {
                    if (_dataManager != null)
                    {
                        dataPacket = _dataManager.GetData();
                    }
                }
                if (dataPacket == null)
                {
                    break;
                }

                batchCount++;
                if (dataPacket.IsRaw)
                {
                    ReadOnlySpan<byte> rawSpan = dataPacket.GetPayloadSpan();
                    if (!rawSpan.IsEmpty)
                    {
                        writer.Write(rawSpan);
                        batchBytes += rawSpan.Length;
                    }
                }
                else
                {
                    _netProtocol.WritePacket(dataPacket, writer);
                    batchBytes += dataPacket.Length > 0 ? dataPacket.Length : _netProtocol.PACKET_LENGHT;
                }
            }

            return batchCount;
        }

        /// <summary>
        /// 将只读序列完整发送到底层 Socket 或 TLS 流
        /// </summary>
        /// <param name="buffer">编码后的数据序列</param>
        /// <param name="token">取消令牌</param>
        private async ValueTask SendSequenceAsync(ReadOnlySequence<byte> buffer, CancellationToken token)
        {
            SslStream? tls = _tlsStream;
            if (tls != null)
            {
                if (buffer.IsSingleSegment)
                {
                    await tls.WriteAsync(buffer.First, token).ConfigureAwait(false);
                }
                else
                {
                    foreach (ReadOnlyMemory<byte> segment in buffer)
                    {
                        if (!segment.IsEmpty)
                        {
                            await tls.WriteAsync(segment, token).ConfigureAwait(false);
                        }
                    }
                }
                return;
            }

            Socket? socket = _bindSocket;
            if (socket == null)
            {
                return;
            }

            if (buffer.IsSingleSegment)
            {
                await SendMemoryToSocketAsync(socket, buffer.First, token).ConfigureAwait(false);
            }
            else
            {
                foreach (ReadOnlyMemory<byte> segment in buffer)
                {
                    if (!segment.IsEmpty)
                    {
                        await SendMemoryToSocketAsync(socket, segment, token).ConfigureAwait(false);
                    }
                }
            }
        }

        /// <summary>
        /// 将单段只读内存完整写入 Socket（自动处理内核发送缓冲满时的部分写入）
        /// </summary>
        /// <param name="socket">目标 Socket</param>
        /// <param name="memory">待发送内存块</param>
        /// <param name="token">取消令牌</param>
        private static async ValueTask SendMemoryToSocketAsync(Socket socket, ReadOnlyMemory<byte> memory, CancellationToken token)
        {
            while (!memory.IsEmpty)
            {
                int sent = await socket.SendAsync(memory, SocketFlags.None, token).ConfigureAwait(false);
                if (sent <= 0)
                {
                    throw new SocketException((int)SocketError.ConnectionReset);
                }
                memory = memory.Slice(sent);
            }
        }

        /// <summary>
        /// 触发消息事件
        /// </summary>
        /// <param name="type">消息类型</param>
        /// <param name="message">消息内容</param>
        /// <returns>返回 1 表示处理成功，0 表示处理返回 false，-1 表示未绑定事件</returns>
        public int PutMessageEvent(int type, object message)
        {
            NormalMessageHandle? handler = OnMessage;
            if (handler != null)
            {
                return handler(this, type, message) ? 1 : 0;
            }
            return -1;
        }

        /// <summary>
        /// 启动 Pipeline 接收与解包双循环（幂等，每个连接仅启动一次）
        /// </summary>
        protected void StartReceive()
        {
            Pipe? pipe = _receivePipe;
            if (pipe == null || !Connected)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _receiveState, IoActive, IoIdle) != IoIdle)
            {
                return;
            }

            _ = FillPipeAsync(pipe.Writer, _connectionToken);
            _ = ReadPipeAsync(pipe.Reader, _connectionToken);
        }

        /// <summary>
        /// 兼容子类的启动接收入口
        /// </summary>
        protected void Receive()
        {
            StartReceive();
        }

        /// <summary>
        /// Pipeline 生产者循环：空闲时通过零字节异步等待避免 Pin 住任何托管内存或占用内存池，数据到达后直接写入 PipeWriter 池化段
        /// </summary>
        /// <param name="writer">接收管道写入器</param>
        /// <param name="token">取消令牌</param>
        private async Task FillPipeAsync(PipeWriter writer, CancellationToken token)
        {
            try
            {
                int minBufferSize = _netProtocol.BufferLength > 4096 ? _netProtocol.BufferLength : 4096;
                while (!token.IsCancellationRequested && Volatile.Read(ref _isClosed) == 0)
                {
                    // 自适应接收背压门控：当业务回调处理较慢导致未消费字节达到 PauseReceiveThreshold 时暂停读取（触发内核 TCP 零窗口流控），
                    // 但若消费者已排空所有完整包、仅因单个合法大帧尚未收齐而请求更多半包数据时（_readerNeedsMoreFrameData），则放行单次读取以防死锁。
                    int pauseThreshold = _netProtocol.PauseReceiveThreshold;
                    if (pauseThreshold > 0 && Volatile.Read(ref _unconsumedReceiveBytes) >= pauseThreshold)
                    {
                        Task? waitTask = null;
                        lock (_lokBackpressure)
                        {
                            if (_unconsumedReceiveBytes >= pauseThreshold && !_readerNeedsMoreFrameData && Volatile.Read(ref _isClosed) == 0)
                            {
                                _receiveBackpressureTcs ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                                waitTask = _receiveBackpressureTcs.Task;
                            }
                        }
                        if (waitTask != null)
                        {
                            await waitTask.WaitAsync(token).ConfigureAwait(false);
                            if (token.IsCancellationRequested || Volatile.Read(ref _isClosed) != 0)
                            {
                                break;
                            }
                        }
                    }

                    Socket? socket = _bindSocket;
                    if (socket == null || !socket.Connected)
                    {
                        break;
                    }

                    int bytesRead;
                    if (_tlsStream == null)
                    {
                        // 空闲零字节异步等待：不提前调用 GetMemory，不固定(Pin)任何缓冲区
                        if (socket.Available == 0)
                        {
                            await socket.ReceiveAsync(Memory<byte>.Empty, SocketFlags.None, token).ConfigureAwait(false);
                            socket = _bindSocket;
                            if (socket == null || !socket.Connected || token.IsCancellationRequested || Volatile.Read(ref _isClosed) != 0)
                            {
                                break;
                            }
                        }

                        Memory<byte> memory = writer.GetMemory(minBufferSize);
                        bytesRead = await socket.ReceiveAsync(memory, SocketFlags.None, token).ConfigureAwait(false);
                    }
                    else
                    {
                        SslStream? tls = _tlsStream;
                        if (tls == null)
                        {
                            break;
                        }

                        // TLS 零字节异步等待底层加密帧到达，避免空闲连接占用解密缓冲
                        await tls.ReadAsync(Memory<byte>.Empty, token).ConfigureAwait(false);
                        tls = _tlsStream;
                        if (tls == null || token.IsCancellationRequested || Volatile.Read(ref _isClosed) != 0)
                        {
                            break;
                        }

                        Memory<byte> memory = writer.GetMemory(minBufferSize);
                        bytesRead = await tls.ReadAsync(memory, token).ConfigureAwait(false);
                    }

                    if (bytesRead <= 0)
                    {
                        _pendingCloseReason = "Client Close";
                        break;
                    }

                    LastReceiveTime = DateTime.Now;
                    writer.Advance(bytesRead);
                    int chunkTotal = bytesRead;

                    // 若内核缓冲已有到达的后续字节，在不超过背压暂停水位的前提下批量吸纳后再 Flush
                    if (_tlsStream == null)
                    {
                        int coalesceLimit = MaxBatchBytes;
                        if (pauseThreshold > 0)
                        {
                            long room = pauseThreshold - Volatile.Read(ref _unconsumedReceiveBytes);
                            if (room < coalesceLimit)
                            {
                                coalesceLimit = room > 0 ? (int)room : 0;
                            }
                        }

                        while (socket != null && socket.Connected && socket.Available > 0
                            && chunkTotal < coalesceLimit && !token.IsCancellationRequested && Volatile.Read(ref _isClosed) == 0)
                        {
                            Memory<byte> moreMem = writer.GetMemory(minBufferSize);
                            int moreRead = await socket.ReceiveAsync(moreMem, SocketFlags.None, token).ConfigureAwait(false);
                            if (moreRead <= 0)
                            {
                                _pendingCloseReason = "Client Close";
                                break;
                            }
                            writer.Advance(moreRead);
                            chunkTotal += moreRead;
                        }
                    }

                    lock (_lokBackpressure)
                    {
                        _unconsumedReceiveBytes += chunkTotal;
                        _readerNeedsMoreFrameData = false;
                    }

                    FlushResult result = await writer.FlushAsync(token).ConfigureAwait(false);
                    if (result.IsCompleted || result.IsCanceled)
                    {
                        break;
                    }

                    if (_pendingCloseReason != null)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SocketException sex)
            {
                _pendingCloseReason = "Client error:" + sex.SocketErrorCode;
            }
            catch (IOException ioex)
            {
                if (ioex.InnerException is SocketException innerSex)
                {
                    _pendingCloseReason = "Client error:" + innerSex.SocketErrorCode;
                }
                else
                {
                    _pendingCloseReason = "Client Close";
                }
            }
            catch (Exception ex)
            {
                _pendingReceiveError = ex;
                _pendingCloseReason = "Client error:" + ex.Message;
            }
            finally
            {
                // 不向 CompleteAsync 注入异常，确保消费者 ReadPipeAsync 先完整排空已入管道的报文后再触发关闭事件
                try
                {
                    await writer.CompleteAsync().ConfigureAwait(false);
                }
                catch { }
            }
        }

        /// <summary>
        /// Pipeline 消费者循环：从 PipeReader 零拷贝切片解包，并在推进消费后立即将 4KB 内存块归还共享内存池
        /// </summary>
        /// <param name="reader">接收管道读取器</param>
        /// <param name="token">取消令牌</param>
        private async Task ReadPipeAsync(PipeReader reader, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested && Volatile.Read(ref _isClosed) == 0)
                {
                    ReadResult result = await reader.ReadAsync(token).ConfigureAwait(false);
                    if (result.IsCanceled)
                    {
                        reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
                        break;
                    }

                    ReadOnlySequence<byte> buffer = result.Buffer;
                    long lengthBefore = buffer.Length;
                    DateTime recDate = DateTime.Now;
                    long remainingHalfFrame;

                    try
                    {
                        bool autoRetain = _netProtocol.AutoRetainUnconsumedPayload;
                        while (!buffer.IsEmpty && Volatile.Read(ref _isClosed) == 0)
                        {
                            if (!_netProtocol.TryParsePacket(ref buffer, this, out DataPacketBase? dataPacket))
                            {
                                break;
                            }

                            if (dataPacket != null)
                            {
                                try
                                {
                                    DoDataPacket(dataPacket, recDate);
                                }
                                finally
                                {
                                    dataPacket.CompleteReceiveCallback(autoRetain);
                                }
                            }
                        }

                        remainingHalfFrame = buffer.Length;
                        int maxReceiveBuf = _netProtocol.MaxReceiveBufferSize;
                        if (maxReceiveBuf > 0 && remainingHalfFrame > maxReceiveBuf)
                        {
                            throw new InvalidDataException($"接收缓冲区未完成帧长度({remainingHalfFrame})超出最大限制({maxReceiveBuf})");
                        }
                    }
                    finally
                    {
                        reader.AdvanceTo(buffer.Start, buffer.End);
                    }

                    long consumedThisRound = lengthBefore - remainingHalfFrame;
                    TaskCompletionSource<bool>? tcsToWake = null;
                    int resumeThreshold = _netProtocol.ResumeReceiveThreshold;
                    lock (_lokBackpressure)
                    {
                        _unconsumedReceiveBytes -= consumedThisRound;
                        if (_unconsumedReceiveBytes < 0)
                        {
                            _unconsumedReceiveBytes = 0;
                        }

                        if (!result.IsCompleted)
                        {
                            if (_unconsumedReceiveBytes <= resumeThreshold)
                            {
                                tcsToWake = _receiveBackpressureTcs;
                                _receiveBackpressureTcs = null;
                            }
                            else if (remainingHalfFrame > 0)
                            {
                                // 已消费完当前所有完整报文，剩余数据属于尚未收齐的合法大帧半包，放行生产者继续读取下一分块
                                _readerNeedsMoreFrameData = true;
                                tcsToWake = _receiveBackpressureTcs;
                                _receiveBackpressureTcs = null;
                            }
                        }
                    }
                    tcsToWake?.TrySetResult(true);

                    if (result.IsCompleted)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                _pendingReceiveError = ex;
                _pendingCloseReason ??= "Client error:" + ex.Message;
            }
            finally
            {
                ReleaseReceiveBackpressure(cancel: false);
                try
                {
                    await reader.CompleteAsync().ConfigureAwait(false);
                }
                catch { }

                try
                {
                    if (Volatile.Read(ref _isClosed) == 0)
                    {
                        Exception? err = _pendingReceiveError;
                        if (err != null)
                        {
                            try
                            {
                                OnError?.Invoke(this, err);
                            }
                            catch { }
                        }

                        HandleClose(_pendingCloseReason ?? "Client Close");
                        Close(true);
                    }
                }
                finally
                {
                    ReleaseReceiveResources();
                }
            }
        }

        /// <summary>
        /// 接收解析退出后释放协议缓冲。接收尚未启动时由关闭入口调用。
        /// </summary>
        internal virtual void ReleaseReceiveResources()
        {
        }

        /// <summary>
        /// 检查数据重发
        /// </summary>
        /// <param name="timeResend">重发间隔</param>
        internal void CheckResend(int timeResend)
        {
        }

        /// <summary>
        /// 分发已解析的数据包至业务事件
        /// </summary>
        /// <param name="dataPacket">数据包</param>
        /// <param name="recDate">接收时间</param>
        public virtual void DoDataPacket(DataPacketBase dataPacket, DateTime recDate)
        {
            OnReceiveData?.Invoke(this, dataPacket);
        }

        /// <summary>
        /// 是否有接收信息的触发订阅
        /// </summary>
        public bool HasReceiveDataHandle
        {
            get { return OnReceiveData != null; }
        }

        /// <summary>
        /// 关闭连接并释放底层 Socket、TLS 流与 Pipeline 缓冲资源（幂等线程安全）
        /// </summary>
        /// <param name="isHandleMessage">是否已经处理过关闭消息通知</param>
        public virtual void Close(bool isHandleMessage = false)
        {
            if (Interlocked.Exchange(ref _isClosed, 1) != 0)
            {
                return;
            }

            GC.SuppressFinalize(this);

            if (!isHandleMessage)
            {
                HandleClose("Auto Close");
            }

            CancellationTokenSource? cts = Interlocked.Exchange(ref _cts, null);
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch { }
            }

            ReleaseReceiveBackpressure(cancel: true);

            try
            {
                _heartmanager?.RemoveSocket(this);
            }
            catch { }

            Socket? socket = null;
            DataManager? dm = null;
            lock (_lokRootObject)
            {
                socket = _bindSocket;
                _bindSocket = null;
                dm = _dataManager;
                _dataManager = null;
            }

            if (dm != null)
            {
                try
                {
                    dm.Close();
                }
                catch { }
            }

            // 已启动的收发循环会在停止使用各自的缓冲后完成管道。
            int receiveState = Interlocked.Exchange(ref _receiveState, IoClosed);
            Pipe? recPipe = Interlocked.Exchange(ref _receivePipe, null);
            if (receiveState == IoIdle)
            {
                CompletePipe(recPipe);
                ReleaseReceiveResources();
            }

            if (Interlocked.Exchange(ref _sendState, IoClosed) == IoIdle)
            {
                CompletePipe(Interlocked.Exchange(ref _sendPipe, null));
            }

            CloseTlsStream();

            if (socket != null)
            {
                try
                {
                    socket.Shutdown(SocketShutdown.Both);
                }
                catch { }
                try
                {
                    socket.Dispose();
                }
                catch { }
            }

            if (cts != null)
            {
                try
                {
                    cts.Dispose();
                }
                catch { }
            }

            _message = null;
            _remoteIP = null;

            try
            {
                EventHandleClean.ClearAllEvents(this);
            }
            catch { }
        }

        private static void CompletePipe(Pipe? pipe)
        {
            if (pipe != null)
            {
                try { pipe.Reader.Complete(); } catch { }
                try { pipe.Writer.Complete(); } catch { }
            }
        }

        /// <summary>
        /// 唤醒或取消挂起中的接收背压等待任务
        /// </summary>
        /// <param name="cancel">是否以取消状态结束</param>
        private void ReleaseReceiveBackpressure(bool cancel)
        {
            TaskCompletionSource<bool>? tcs = null;
            lock (_lokBackpressure)
            {
                tcs = _receiveBackpressureTcs;
                _receiveBackpressureTcs = null;
            }
            if (tcs != null)
            {
                if (cancel)
                {
                    tcs.TrySetCanceled();
                }
                else
                {
                    tcs.TrySetResult(true);
                }
            }
        }

        /// <summary>
        /// 触发连接关闭告警与 OnClose 事件（每个连接保证至多触发一次）
        /// </summary>
        /// <param name="str">关闭原因描述</param>
        internal void HandleClose(string str)
        {
            if (Interlocked.Exchange(ref _hasHandledClose, 1) != 0)
            {
                return;
            }

            try
            {
                if (ShowWarning)
                {
                    _message?.LogWarning(string.Format("{0}:{1}", HostIP, str));
                }
            }
            catch { }

            MessageEvent? onClose = OnClose;
            if (onClose != null)
            {
                foreach (MessageEvent handler in onClose.GetInvocationList())
                {
                    try { handler(this); } catch { }
                }
            }
        }

        /// <summary>
        /// 发送心跳包
        /// </summary>
        public virtual void SendHeard()
        {
            DataPacketBase data = _netProtocol.CreateDataPacket(0, false, null, false);
            data.IsHeart = true;
            SendPacket(data);
        }

        /// <summary>
        /// 输出普通日志
        /// </summary>
        /// <param name="message">日志内容</param>
        public void Log(string message)
        {
            _message?.Log(message);
        }

        /// <summary>
        /// 输出错误日志
        /// </summary>
        /// <param name="message">日志内容</param>
        public void LogError(string message)
        {
            _message?.LogError(message);
        }

        /// <summary>
        /// 输出警告日志
        /// </summary>
        /// <param name="message">日志内容</param>
        public void LogWarning(string message)
        {
            _message?.LogWarning(message);
        }

        /// <summary>
        /// 是否显示普通日志
        /// </summary>
        public bool ShowLog
        {
            get { return _message != null && _message.ShowLog; }
        }

        /// <summary>
        /// 是否显示错误日志
        /// </summary>
        public bool ShowError
        {
            get { return _message != null && _message.ShowError; }
        }

        /// <summary>
        /// 是否显示警告日志
        /// </summary>
        public bool ShowWarning
        {
            get { return _message != null && _message.ShowWarning; }
        }

        private IConnectMessage? _message;

        /// <summary>
        /// 日志输出器
        /// </summary>
        public IConnectMessage? Messager
        {
            get { return _message; }
            set { _message = value; }
        }
        #endregion
    }
}
