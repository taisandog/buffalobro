using System;
using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;

namespace Buffalo.IOCP.DataProtocol
{
    /// <summary>
    /// 发包前拦截事件委托
    /// </summary>
    /// <param name="packet">即将发送的数据包</param>
    public delegate void OnSendPacketHandle(DataPacketBase packet);

    /// <summary>
    /// 网络协议适配器抽象基类（基于 System.IO.Pipelines 零拷贝读写）
    /// </summary>
    public abstract class INetProtocol : IConnectMessage
    {
        private IConnectMessage? _message;

        /// <summary>
        /// 日志消息输出器
        /// </summary>
        public IConnectMessage? Messager
        {
            get { return _message; }
            set { _message = value; }
        }

        /// <summary>
        /// 输出普通日志
        /// </summary>
        /// <param name="message">日志内容</param>
        public void Log(string message)
        {
            if (_message != null)
            {
                _message.Log(message);
            }
        }

        /// <summary>
        /// 输出错误日志
        /// </summary>
        /// <param name="message">日志内容</param>
        public void LogError(string message)
        {
            if (_message != null)
            {
                _message.LogError(message);
            }
        }

        /// <summary>
        /// 输出警告日志
        /// </summary>
        /// <param name="message">日志内容</param>
        public void LogWarning(string message)
        {
            if (_message != null)
            {
                _message.LogWarning(message);
            }
        }

        /// <summary>
        /// 是否输出普通日志
        /// </summary>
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

        /// <summary>
        /// 是否输出错误日志
        /// </summary>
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

        /// <summary>
        /// 是否输出警告日志
        /// </summary>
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

        /// <summary>
        /// 进行发包前的事件
        /// </summary>
        public event OnSendPacketHandle? OnSendPacket;

        /// <summary>
        /// 触发进行发包前的事件
        /// </summary>
        /// <param name="packet">数据包</param>
        internal void PutSendPacketEvent(DataPacketBase packet)
        {
            OnSendPacket?.Invoke(packet);
        }

        /// <summary>
        /// 数据包空包长度
        /// </summary>
        public abstract int PACKET_LENGHT
        {
            get;
        }

        /// <summary>
        /// 将数据包输出为字节数组
        /// </summary>
        /// <param name="packet">数据包</param>
        /// <returns>编码后的完整报文数组</returns>
        public abstract byte[] ToArray(DataPacketBase packet);

        /// <summary>
        /// 将数据包直接编码写入缓冲写入器（Pipeline 发送零中间数组分配）
        /// </summary>
        /// <param name="packet">数据包</param>
        /// <param name="writer">目标缓冲写入器（如 PipeWriter）</param>
        public virtual void WritePacket(DataPacketBase packet, IBufferWriter<byte> writer)
        {
            byte[] data = ToArray(packet);
            if (data != null && data.Length > 0)
            {
                writer.Write(data);
            }
        }

        /// <summary>
        /// 从 Pipeline 只读序列中尝试解析一个数据包
        /// </summary>
        /// <param name="buffer">当前可读序列，消费数据后直接推进切片</param>
        /// <param name="socket">所属客户端连接</param>
        /// <param name="recPacket">解析得到的业务数据包（若仅消费了握手、分片或无效包头而未产出完整包则为 null）</param>
        /// <returns>若有推进消费并可继续解析下一包则返回 true；若当前为半包需等待更多网络数据则返回 false</returns>
        public abstract bool TryParsePacket(ref ReadOnlySequence<byte> buffer, ClientSocketBase socket, out DataPacketBase? recPacket);

        /// <summary>
        /// 创建数据包
        /// </summary>
        /// <param name="packetId">包编号</param>
        /// <param name="lost">是否检测丢包重发</param>
        /// <param name="data">数据体</param>
        /// <param name="verify">是否校验</param>
        /// <returns>数据包实例</returns>
        public abstract DataPacketBase CreateDataPacket(object packetId, bool lost, byte[]? data, bool verify);

        /// <summary>
        /// 创建socket连接
        /// </summary>
        /// <param name="socket">连接</param>
        /// <param name="maxSendPool">最大发送池</param>
        /// <param name="maxLostPool">最大重发池</param>
        /// <param name="heartManager">心跳管理</param>
        /// <param name="isServerSocket">是否监听创建连接</param>
        /// <param name="certConfig">TLS证书配置</param>
        /// <returns>客户端连接实例</returns>
        public abstract ClientSocketBase CreateClientSocket(Socket socket, int maxSendPool = 15, int maxLostPool = 15,
            HeartManager? heartManager = null, bool isServerSocket = false, SocketCertConfig? certConfig = null);

        /// <summary>
        /// 是否空包id
        /// </summary>
        /// <param name="packetId">包编号</param>
        /// <returns>为空返回 true</returns>
        public virtual bool IsEmptyPacketId(string? packetId)
        {
            return string.IsNullOrWhiteSpace(packetId);
        }

        /// <summary>
        /// 单次接收最小缓冲段长度提示
        /// </summary>
        public abstract int BufferLength { get; }

        /// <summary>
        /// 默认最大重发次数
        /// </summary>
        public virtual int DefaultMaxResend
        {
            get { return 5; }
        }

        private int _pauseReceiveThreshold = 64 * 1024;

        /// <summary>
        /// 接收背压暂停水位（字节，默认 64KB）。当业务回调较慢导致管道内未消费数据达到该水位时，暂停从 Socket 读取以触发 TCP 流量控制
        /// </summary>
        public virtual int PauseReceiveThreshold
        {
            get { return _pauseReceiveThreshold; }
            set { _pauseReceiveThreshold = value; }
        }

        private int _resumeReceiveThreshold = 32 * 1024;

        /// <summary>
        /// 接收背压恢复水位（字节，默认 32KB）。当管道内未消费数据回落到该水位以下时恢复 Socket 读取
        /// </summary>
        public virtual int ResumeReceiveThreshold
        {
            get { return _resumeReceiveThreshold; }
            set { _resumeReceiveThreshold = value; }
        }

        private int _maxReceiveBufferSize = 16 * 1024 * 1024;

        /// <summary>
        /// 单连接接收缓冲区与未完成帧的最大允许字节数上限（默认 16MB，防止超大恶意帧或无限无定界符数据耗尽内存）
        /// </summary>
        public virtual int MaxReceiveBufferSize
        {
            get { return _maxReceiveBufferSize; }
            set { _maxReceiveBufferSize = value; }
        }

        private bool _autoRetainUnconsumedPayload = true;

        /// <summary>
        /// 当 OnReceiveData 回调既未调用零拷贝 API（GetPayloadSpan/PayloadSequence/GetPayloadString）也未读取 Data 时，
        /// 是否在回调返回前自动固化载荷（默认 true，兼容旧业务将整个 DataPacketBase 异步入队而避免静默丢数据）
        /// </summary>
        public virtual bool AutoRetainUnconsumedPayload
        {
            get { return _autoRetainUnconsumedPayload; }
            set { _autoRetainUnconsumedPayload = value; }
        }

        /// <summary>
        /// 创建接收方向的 Pipe 配置（共享内存池、禁用同步上下文捕获；背压与大帧防死锁由连接层自适应水位门控统一管理）
        /// </summary>
        /// <returns>接收 PipeOptions</returns>
        public virtual PipeOptions CreateReceivePipeOptions()
        {
            int segmentSize = BufferLength > 4096 ? BufferLength : 4096;
            return new PipeOptions(
                pool: MemoryPool<byte>.Shared,
                readerScheduler: PipeScheduler.ThreadPool,
                writerScheduler: PipeScheduler.ThreadPool,
                pauseWriterThreshold: 0,
                resumeWriterThreshold: 0,
                minimumSegmentSize: segmentSize,
                useSynchronizationContext: false);
        }

        /// <summary>
        /// 创建发送方向的 Pipe 配置（默认共享内存池、内联调度减少线程切换）
        /// </summary>
        /// <returns>发送 PipeOptions</returns>
        public virtual PipeOptions CreateSendPipeOptions()
        {
            int segmentSize = BufferLength > 4096 ? BufferLength : 4096;
            return new PipeOptions(
                pool: MemoryPool<byte>.Shared,
                readerScheduler: PipeScheduler.Inline,
                writerScheduler: PipeScheduler.Inline,
                pauseWriterThreshold: 0,
                resumeWriterThreshold: 0,
                minimumSegmentSize: segmentSize,
                useSynchronizationContext: false);
        }
    }
}
