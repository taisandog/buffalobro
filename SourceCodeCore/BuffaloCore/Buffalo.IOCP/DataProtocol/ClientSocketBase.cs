using Buffalo.Kernel;
using Buffalo.IOCP.DataProtocol;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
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
    /// <param name="data">数据</param>
    public delegate void DataEvent(ClientSocketBase socket, DataPacketBase data);

    /// <summary>
    /// 通知事件
    /// </summary>
    public delegate void MessageEvent(ClientSocketBase clientSocket);
    /// <summary>
    /// 一般通知事件
    /// </summary>
    public delegate bool NormalMessageHandle(ClientSocketBase clientSocket,int type, object message);
    /// <summary>
    /// 连接处理错误
    /// </summary>
    public delegate void ClientSocketError(ClientSocketBase clientSocket, Exception ex);


    /// <summary>
    /// 数据通讯处理
    /// </summary>
    public abstract partial class ClientSocketBase : IDisposable
    {
        #region 事件

        /// <summary>
        /// 收到数据
        /// </summary>
        private event DataEvent OnReceiveData;
        private SocketCertConfig _certConfig;
        /// <summary>
        /// 加密证书配置
        /// </summary>
        public SocketCertConfig CertConfig
        {
            get { return _certConfig; }
            
        }

        /// <summary>
        /// 重建字节流
        /// </summary>
        private void RebuildTlsStream()
        {
            
            if (_certConfig == null)
            {
                return;
            }
            CloseTlsStream();

            _netStream = new NetworkStream(_bindSocket);
            
            _tlsStream = _certConfig.CreateStream(_netStream, _isServerSocket);


        }

        private void CloseTlsStream() 
        {
            SslStream sslStream = _tlsStream;
            if (sslStream != null)
            {
                try
                {
                    sslStream.Close();
                    sslStream.Dispose();
                }
                catch { }
            }
            sslStream = null;
            _tlsStream = null;

            NetworkStream netStream = _netStream;
            if (netStream != null)
            {
                netStream.Close();
                netStream.Dispose();
            }
            _netStream = null;
            netStream = null;
        }

        public void AddReceiveDataHandle(DataEvent receiveData)
        {
            OnReceiveData += receiveData;
            Receive();
        }
        /// <summary>
        /// 通讯已经关闭
        /// </summary>
        public event MessageEvent OnClose;

        /// <summary>
        /// 通讯错误
        /// </summary>
        public event ClientSocketError OnError;
        /// <summary>
        /// 需要锁的对象
        /// </summary>
        internal object _lokRootObject = new object();
        /// <summary>
        /// 一般通知事件
        /// </summary>
        public event NormalMessageHandle OnMessage;
        /// <summary>
        /// 当前的加密Stream
        /// </summary>
        private SslStream _tlsStream;

        /// <summary>
        /// 网络流
        /// </summary>
        private NetworkStream _netStream;

        //private BlockThreadPool _thdPool = null;
        #endregion
        public void Dispose()
        {
            Close();
        }

        #region 属性
        protected Socket _bindSocket;

        /// <summary>
        /// 绑定的Socket连接
        /// </summary>
        public Socket BindSocket
        {
            get
            {
                return _bindSocket;
            }
        }
        protected DataManager _dataManager;
        /// <summary>
        /// 数据包管理
        /// </summary>
        public DataManager DataManager
        {

            get
            {
                return _dataManager;
            }
        }
        protected INetProtocol _netProtocol;
        /// <summary>
        /// 协议
        /// </summary>
        public INetProtocol NetProtocol
        {
            get
            {
                return _netProtocol;
            }
        }
        /// <summary>
        /// 是否连接
        /// </summary>
        public bool Connected
        {

            get
            {
                return _bindSocket != null && _bindSocket.Connected;
            }
        }
        /// <summary>
        /// 收到的数据缓存区
        /// </summary>
        protected NetByteBuffer _bufferData;

        /// <summary>
        /// 接收缓冲区初次租用和缩容时请求的最小字节数。子类可按协议覆盖。
        /// </summary>
        protected virtual int InitialReceiveBufferCapacity 
        {
            get 
            {
                return 256;
            }
        }

        /// <summary>
        /// 当前接收缓冲区。接收启动后，应在协议解析期间操作缓冲区。
        /// </summary>
        public NetByteBuffer BufferData
        {

            get
            {
                return _bufferData;
            }
        }

        /// <summary>
        /// 连接超时时间
        /// </summary>
        protected int _outTime;
        internal Buffalo.Kernel.Collections.TimelineManager? ScheduleOwner;
        private long _lastReceiveTick;
        private long _lastSendTick;
        private DateTime _lastReceiveTime;
        private DateTime _lastSendTime;

        internal long LastReceiveTick => Volatile.Read(ref _lastReceiveTick);
        internal long LastSendTick => Volatile.Read(ref _lastSendTick);
        internal bool IsClosing => Volatile.Read(ref _isClosed) != 0 || LastReceiveTick == long.MinValue;

        // 收包与超时抢占同一个时间戳。超时一旦认领成功，后来的收包不能撤回关闭。
        internal bool TryClaimTimeout(long observed)
        {
            return observed != long.MinValue &&
                Interlocked.CompareExchange(ref _lastReceiveTick, long.MinValue, observed) == observed;
        }

        private void RecordReceive(DateTime time, long tick)
        {
            long previous;
            do
            {
                previous = LastReceiveTick;
                if (previous == long.MinValue)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref _lastReceiveTick, tick, previous) != previous);
            _lastReceiveTime = time;
            if (tick < previous)
            {
                Volatile.Read(ref ScheduleOwner)?.Request(this);
            }
        }

        private void RecordSend(DateTime time, long tick)
        {
            _lastSendTime = time;
            if (Interlocked.Exchange(ref _lastSendTick, tick) > tick)
            {
                Volatile.Read(ref ScheduleOwner)?.Request(this);
            }
        }

        /// <summary>
        /// 最后收到数据时间。外部赋值时将相对时间同步给调度器。
        /// </summary>
        public DateTime LastReceiveTime
        {
            set => RecordReceive(value, HeartManager.Now + (value - DateTime.Now).Ticks / TimeSpan.TicksPerMillisecond);
            get => _lastReceiveTime;
        }

        /// <summary>
        /// 最后发送数据时间
        /// </summary>
        public DateTime LastSendTime
        {
            set => RecordSend(value, HeartManager.Now + (value - DateTime.Now).Ticks / TimeSpan.TicksPerMillisecond);
            get => _lastSendTime;
        }

        protected IPEndPoint _remoteIP;
        /// <summary>
        /// 远程IP
        /// </summary>
        public IPEndPoint RemoteIP
        {
            get
            {
                if (_remoteIP == null && _bindSocket != null)
                {
                    _remoteIP = (IPEndPoint)_bindSocket.RemoteEndPoint;
                }
                return _remoteIP;
            }
        }


        /// <summary>
        /// 远程主机IP
        /// </summary>
        protected String _HostIP;
        /// <summary>
        /// 远程主机IP
        /// </summary>
        public String HostIP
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
        /// 远程主机IP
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
        private const int ReceiveIdle = 0;
        private const int ReceiveActive = 1;
        private const int ReceiveClosed = 2;
        private int _receiveState;
        private int _isClosed;
        private int _hasHandledClose;

        /// <summary>
        /// 异步发送
        /// </summary>
        protected SocketAsyncEventArgs _sendSocketAsync;

        /// <summary>
        /// 是否正在发送
        /// </summary>
        protected bool IsSend;
        /// <summary>
        /// 心跳管理
        /// </summary>
        protected HeartManager _heartmanager;

        public HeartManager HeartManager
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
            get
            {
                return _id;
            }
        }
        #endregion

        #region 方法
        protected static long _autoincrementId = 0;
        protected static object autoLock = new object();

        private static INetProtocol _defaultAdapter = new FastNetAdapter();

        protected virtual INetProtocol CreateDefaultAdapter()
        {

            return _defaultAdapter;
        }
        private bool _isServerSocket = false;
        /// <summary>
        /// 是否服务器连接
        /// </summary>
        public bool IsServerSocket
        {
            get { return _isServerSocket; }
        }




        /// <summary>
        /// 创建Socket
        /// </summary>
        /// <param name="socket"></param>
        /// <param name="maxSendPool"></param>
        /// <param name="maxLostPool"></param>
        /// <param name="isServerSocket"></param>
        /// <param name="heartManager"></param>
        /// <param name="netProtocol"></param>
        protected ClientSocketBase(Socket socket, int maxSendPool, int maxLostPool, bool isServerSocket,
            HeartManager heartManager, INetProtocol netProtocol, SocketCertConfig certConfig)
        {
            _netProtocol = netProtocol;
            if (_netProtocol == null)
            {
                _netProtocol = CreateDefaultAdapter();
            }
            _certConfig = certConfig;
            _isServerSocket = isServerSocket;
            //_thdPool = new BlockThreadPool(2000);
            _dataManager = new DataManager(maxSendPool, maxLostPool,this, _netProtocol);
            _bindSocket = socket;
            lock (autoLock)
            {
                _id = _autoincrementId;
                _autoincrementId++;

                if (_netProtocol.ShowLog)
                {
                    _netProtocol.Log("SocketCreate:id=" + _id);
                }

            }
            _sendSocketAsync = new SocketAsyncEventArgs();
            _sendSocketAsync.AcceptSocket = BindSocket;
            _sendSocketAsync.Completed += new EventHandler<SocketAsyncEventArgs>(OnSendCompleted);
            
            if (_certConfig != null)
            {
                RebuildTlsStream();
            }

            _bufferData = new NetByteBuffer(InitialReceiveBufferCapacity);
            _lastSendTime = _lastReceiveTime = DateTime.Now;
            _lastSendTick = _lastReceiveTick = HeartManager.Now;
            if (heartManager != null)
            {
                _heartmanager = heartManager;
                heartManager.AddClient(this);
            }
        }

        /// <summary>
        /// 发送数据
        /// </summary>
        /// <param name="dataPacket"></param>
        public virtual void SendPacket(DataPacketBase dataPacket)
        {
            lock (_lokRootObject)
            {
                if (Connected)
                {
                    string err = _dataManager.AddData(dataPacket);
                    if (err != null )
                    {
                        PutMessageEvent(1, err);
                    }
                }
            }
            CheckSend(_sendSocketAsync);
        }
        /// <summary>
        /// 发送字节数组
        /// </summary>
        /// <param name="data"></param>
        public abstract DataPacketBase Send(byte[] data);
        /// <summary>
        /// 发送字符串
        /// </summary>
        /// <param name="data"></param>
        public abstract DataPacketBase Send(string data);


        private object _lokSend = new object();
        /// <summary>
        /// 发送原始数据
        /// </summary>
        /// <param name="data"></param>
        public virtual DataPacketBase SendRaw(byte[] data)
        {
            DataPacketBase dp = new DataPacketBase();
            dp.IsRaw = true;
            dp.Data = data;
            SendPacket(dp);
            return dp;
        }
        /// <summary>
        /// 执行发送方法
        /// </summary>
        internal void RunSend() 
        {
            CheckSend(_sendSocketAsync);
        }

        /// <summary>
        /// 发送
        /// </summary>
        /// <param name="isAsync">是否异步发送</param>
        protected void CheckSend(SocketAsyncEventArgs sendSocketAsync)
        {
            lock (_lokSend)
            {
                if (IsSend)
                {
                    return;
                }
                IsSend = true;
            }
            bool isSync = true;
            DataPacketBase dataPacket = null;
            bool hasSend = false;
            try
            {

                if (!Connected)
                {
                    return;
                }

                lock (_lokRootObject)
                {
                    dataPacket = _dataManager.GetData();
                }
                if (dataPacket == null)
                {
                    return;
                }
                Socket socket = null;

                try
                {
                    byte[] data = null;
                    if (dataPacket.IsRaw)
                    {
                        data = dataPacket.Data;
                    }
                    else
                    {
                        data = _netProtocol.ToArray(dataPacket);
                    }
                    
                    lock (_lokRootObject)
                    {
                        socket = _bindSocket;
                    }
                    sendSocketAsync.AcceptSocket = socket;
                    
                    sendSocketAsync.SetBuffer(data, 0, data.Length);
                    
                    sendSocketAsync.UserToken = null;
                    sendSocketAsync.UserToken = dataPacket;
                    if (socket != null && Connected)
                    {
                        isSync = TlsSendAsync(socket, sendSocketAsync);
                        hasSend = true;
                    }
                }
                catch (Exception ex)
                {
                    DoSendFault(dataPacket);
                    if (_netProtocol.ShowError)
                    {
                        _netProtocol.LogError("Send Error:" + ex.ToString());
                    }
                }
                finally
                {
                    dataPacket = null;
                    
                    if (!isSync) 
                    {
                        OnSendCompleted(this, sendSocketAsync);
                    }
                    socket = null;
                }


            }
            catch (Exception ex)
            {
                if (_netProtocol.ShowError)
                {
                    _netProtocol.Log("Send Error:" + ex.ToString());
                }
            }
            finally
            {
                if (!hasSend)
                {
                    ClearIsSend();
                }

                //if (!isSync)
                //{
                //    DoSocketSend(sendSocketAsync);
                //}
               
                
            }
        }
        /// <summary>
        /// 清空已发送
        /// </summary>
        private void ClearIsSend() 
        {
            lock (_lokSend)
            {
                IsSend = false;
            }
        }
        private bool TlsSendAsync(Socket socket, SocketAsyncEventArgs sendSocketAsync)
        {
            if (_tlsStream == null)
            {
                return socket.SendAsync(sendSocketAsync);
            }
            IAsyncResult res=_tlsStream.BeginWrite(sendSocketAsync.Buffer, 0, sendSocketAsync.Buffer.Length, SendCallback, sendSocketAsync);
            //_tlsStream.WriteAsync(sendSocketAsync.Buffer, 0, sendSocketAsync.Buffer.Length, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false); ;
            return true;
        }
        public void SendCallback(IAsyncResult ar)
        {
            SocketAsyncEventArgs sendSocketAsync = ar.AsyncState as SocketAsyncEventArgs;
            _tlsStream.EndWrite(ar);
            //_tlsStream.Flush();
            DoSocketSend(sendSocketAsync);
        }


       

        /// <summary>
        /// 发送失败
        /// </summary>
        /// <param name="dataPacket"></param>
        private void DoSendFault(DataPacketBase dataPacket)
        {
            //if (dataPacket.IsHeart || (!dataPacket.IsLost))
            //{
            //    return;
            //}
            //lock (_lokRootObject)
            //{
            //    if (Connected && !_dataManager.IsSendPacketFull)
            //    {
            //        string err = _dataManager.AddData(dataPacket);
            //        if (err != null )
            //        {
            //            PutMessageEvent(1, err);
            //        }
            //    }
            //}
        }

        /// <summary>
        /// 触发消息事件
        /// </summary>
        /// <param name="clientSocket"></param>
        /// <param name="type"></param>
        /// <param name="message"></param>
        /// <returns></returns>
        public int PutMessageEvent(int type, object message) 
        {
            if ( OnMessage != null)
            {
                return OnMessage(this, type, message)?1:0;
            }
            return -1;
        }

        /// <summary>
        /// 启动接收循环，每个连接只启动一次。
        /// </summary>
        protected void Receive()
        {
            if (Connected && Interlocked.CompareExchange(ref _receiveState, ReceiveActive, ReceiveIdle) == ReceiveIdle)
            {
                _ = ReceiveLoopAsync();
            }
        }

        private async Task ReceiveLoopAsync()
        {
            NetByteBuffer buffer = _bufferData;
            ArraySegment<byte>[]? receiveSegments = null;
            string closeReason = "对端关闭连接";
            try
            {
                int readSize = Math.Max(1, _netProtocol.BufferLength);
                while (!IsClosing && _bindSocket is { } socket)
                {
                    SslStream? tls = _tlsStream;
                    if (buffer.Count == 0)
                    {
                        // 用零字节读等待，避免在空闲时把接收数组交给底层。TLS 由 SslStream 检查已解密的数据。
                        if (tls == null)
                        {
                            await socket.ReceiveAsync(Memory<byte>.Empty, SocketFlags.None).ConfigureAwait(false);
                        }
                        else
                        {
                            await tls.ReadAsync(Memory<byte>.Empty).ConfigureAwait(false);
                        }
                        if (IsClosing)
                        {
                            break;
                        }
                    }

                    int received;
                    if (tls != null)
                    {
                        received = await tls.ReadAsync(buffer.GetWriteMemory(readSize)).ConfigureAwait(false);
                    }
                    else
                    {
                        ArraySegment<byte> tail = buffer.GetWriteSegments(readSize, out ArraySegment<byte> wrapped);
                        if (wrapped.Count == 0)
                        {
                            received = await socket.ReceiveAsync(tail.AsMemory(), SocketFlags.None).ConfigureAwait(false);
                        }
                        else
                        {
                            receiveSegments ??= new ArraySegment<byte>[2];
                            receiveSegments[0] = tail;
                            receiveSegments[1] = wrapped;
                            try
                            {
                                received = await socket.ReceiveAsync(receiveSegments, SocketFlags.None).ConfigureAwait(false);
                            }
                            finally
                            {
                                Array.Clear(receiveSegments);
                            }
                        }
                    }
                    if (received == 0 || IsClosing)
                    {
                        break;
                    }

                    buffer.AdvanceWrite(received);
                    DateTime receivedAt = DateTime.Now;
                    RecordReceive(receivedAt, HeartManager.Now);
                    while (buffer.Count > 0 && !IsClosing)
                    {
                        int countBefore = buffer.Count;
                        if (!_netProtocol.IsDataLegal(out DataPacketBase packet, this))
                        {
                            break;
                        }
                        if (packet != null && !IsClosing)
                        {
                            DoDataPacket(packet, receivedAt);
                        }
                        if (buffer.Count >= countBefore && !IsClosing)
                        {
                            throw new InvalidDataException("协议要求继续解包，但接收缓冲区未推进");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                closeReason = $"接收失败：{ex.Message}";
                if (!IsClosing && ex is not SocketException && ex.InnerException is not SocketException)
                {
                    try { OnError?.Invoke(this, ex); } catch { }
                }
            }
            finally
            {
                try
                {
                    if (!IsClosing)
                    {
                        HandleClose(closeReason);
                        Close(true);
                    }
                }
                finally
                {
                    ReleaseReceiveResources();
                }
            }
        }

        internal virtual void ReleaseReceiveResources()
        {
            _bufferData?.Dispose();
            _bufferData = null;
        }

        /// <summary>
        /// 处理发送
        /// </summary>
        /// <param name="e"></param>
        private void DoSocketSend(SocketAsyncEventArgs e)
        {

            RecordSend(DateTime.Now, HeartManager.Now);
            ClearIsSend();
            CheckSend(e);
        }

        public virtual void DoDataPacket(DataPacketBase dataPacket, DateTime recDate)
        {
            if ( OnReceiveData != null)
            {
                OnReceiveData(this, dataPacket);
            }
        }


        /// <summary>
        /// 是否有接收信息的触发
        /// </summary>
        public bool HasReceiveDataHandle
        {
            get
            {
                return OnReceiveData != null;
            }
        }
        protected void OnSendCompleted(object sender, SocketAsyncEventArgs e)
        {
            if (e.SocketError != SocketError.Success)
            {
                HandleClose("Client error:" + e.SocketError);
                Close(true);
                return;
            }
            DoSocketSend(e);
            //DoCompleted(sender, e);

        }
        /// <summary>
        /// 关闭连接并释放资源，可重复调用。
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
                HandleClose("主动关闭连接");
            }

            Volatile.Read(ref ScheduleOwner)?.RemoveSocket(this);

            Socket? socket;
            DataManager? dataManager;
            SocketAsyncEventArgs? sendArgs;
            lock (_lokRootObject)
            {
                socket = _bindSocket;
                _bindSocket = null;
                dataManager = _dataManager;
                _dataManager = null;
                sendArgs = _sendSocketAsync;
                _sendSocketAsync = null;
            }

            if (socket != null)
            {
                try { socket.Shutdown(SocketShutdown.Both); } catch { }
                socket.Dispose();
            }

            CloseTlsStream();
            sendArgs?.Dispose();
            dataManager?.Close();

            // 接收已启动时由循环归还缓冲，等待底层读取和协议回调退出。
            if (Interlocked.Exchange(ref _receiveState, ReceiveClosed) == ReceiveIdle)
            {
                ReleaseReceiveResources();
            }

            _message = null;
            _remoteIP = null;
            try { EventHandleClean.ClearAllEvents(this); } catch { }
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
        /// 发送跳包
        /// </summary>
        public virtual void SendHeard()
        {
            DataPacketBase data = _netProtocol.CreateDataPacket(0, false, null,false);
            data.IsHeart = true;
            SendPacket(data);
        }
       

        public void Log(string message)
        {
            if (_message != null)
            {
                _message.Log(message);
            }
        }

        public void LogError(string message)
        {
            if (_message != null)
            {
                _message.LogError(message);
            }
        }

        public void LogWarning(string message)
        {
            if (_message != null)
            {
                _message.LogWarning(message);
            }
        }

        public bool ShowLog
        {
            get
            {
                if (_message == null)
                {
                    return false;
                }
                return _message.ShowLog;
            }

        }
        public bool ShowError
        {
            get
            {
                if (_message == null)
                {
                    return false;
                }
                return _message.ShowError;
            }

        }
        public bool ShowWarning
        {
            get
            {
                if (_message == null)
                {
                    return false;
                }
                return _message.ShowWarning;
            }

        }
        private IConnectMessage _message;

        public IConnectMessage Messager
        {
            get
            {
                return _message;
            }
            set { _message = value; }
        }
        #endregion
    }
}
