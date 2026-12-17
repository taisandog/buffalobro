using System;
using System.Buffers;

namespace Buffalo.IOCP.DataProtocol
{
    /// <summary>
    /// WebSocket 协议数据包
    /// </summary>
    public class WebSocketDataPacket : DataPacketBase
    {
        private OperType _webSocketMessageType = OperType.Binary;

        /// <summary>
        /// WebSocket类型(Websocket协议有效)
        /// </summary>
        public OperType WebSocketMessageType
        {
            get { return _webSocketMessageType; }
            set { _webSocketMessageType = value; }
        }

        private byte[]? _webSocketMask = null;

        /// <summary>
        /// WebSocket用来打包的掩码(Websocket协议有效)
        /// </summary>
        public byte[]? WebSocketMask
        {
            get { return _webSocketMask; }
            set { _webSocketMask = value; }
        }

        /// <summary>
        /// 释放数据包资源
        /// </summary>
        public override void Dispose()
        {
            _webSocketMask = null;
            base.Dispose();
        }

        /// <summary>
        /// 构造，生成一个数据包（字节数组载荷）
        /// </summary>
        /// <param name="packetID">包编号</param>
        /// <param name="lost">是否验证丢失</param>
        /// <param name="data">数据体</param>
        /// <param name="netProtocol">所属协议</param>
        public WebSocketDataPacket(int packetID, bool lost, byte[]? data, INetProtocol netProtocol)
        {
            InitHeader(packetID, lost, netProtocol);
            if (data != null)
            {
                this.Data = data;
                this.Length = data.Length + _netProtocol!.PACKET_LENGHT;
            }
            else
            {
                this.Data = null;
                this.Length = _netProtocol!.PACKET_LENGHT;
            }
        }

        /// <summary>
        /// 构造一个数据包（只读内存切片载荷，发送零拷贝）
        /// </summary>
        /// <param name="packetID">包编号</param>
        /// <param name="lost">是否验证丢失</param>
        /// <param name="payloadMemory">只读内存载荷</param>
        /// <param name="netProtocol">所属协议</param>
        public WebSocketDataPacket(int packetID, bool lost, ReadOnlyMemory<byte> payloadMemory, INetProtocol netProtocol)
        {
            InitHeader(packetID, lost, netProtocol);
            SetMemoryPayload(payloadMemory);
            this.Length = payloadMemory.Length + _netProtocol!.PACKET_LENGHT;
        }

        /// <summary>
        /// 构造一个数据包（Pipeline 只读序列零拷贝载荷，适用于无掩码 WebSocket 帧）
        /// </summary>
        /// <param name="packetID">包编号</param>
        /// <param name="lost">是否验证丢失</param>
        /// <param name="payloadSequence">Pipeline 只读序列载荷</param>
        /// <param name="netProtocol">所属协议</param>
        internal WebSocketDataPacket(int packetID, bool lost, in ReadOnlySequence<byte> payloadSequence, INetProtocol netProtocol)
        {
            InitHeader(packetID, lost, netProtocol);
            SetSequencePayload(in payloadSequence);
            this.Length = (int)payloadSequence.Length + _netProtocol!.PACKET_LENGHT;
        }

        /// <summary>
        /// 构造一个数据包（池化数组承载已解掩码或分片重组后的载荷，免 GC 数组分配）
        /// </summary>
        /// <param name="packetID">包编号</param>
        /// <param name="lost">是否验证丢失</param>
        /// <param name="pooledBuffer">从 ArrayPool.Shared 租借的数组</param>
        /// <param name="pooledLength">有效载荷字节数</param>
        /// <param name="netProtocol">所属协议</param>
        internal WebSocketDataPacket(int packetID, bool lost, byte[]? pooledBuffer, int pooledLength, INetProtocol netProtocol)
        {
            InitHeader(packetID, lost, netProtocol);
            SetPooledPayload(pooledBuffer, pooledLength);
            this.Length = pooledLength + _netProtocol!.PACKET_LENGHT;
        }

        /// <summary>
        /// 初始化包头元数据
        /// </summary>
        /// <param name="packetID">包编号</param>
        /// <param name="lost">是否验证丢失</param>
        /// <param name="netProtocol">所属协议</param>
        private void InitHeader(int packetID, bool lost, INetProtocol netProtocol)
        {
            _netProtocol = netProtocol ?? throw new NullReferenceException("netProtocol can't be null");
            if (packetID > 0)
            {
                this.PacketID = packetID.ToString();
            }
            this.IsLost = lost;
            this.MaxResend = _netProtocol.DefaultMaxResend;
        }
    }
}
