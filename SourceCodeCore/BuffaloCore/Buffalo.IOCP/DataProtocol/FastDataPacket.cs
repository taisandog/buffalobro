using System;
using System.Buffers;

namespace Buffalo.IOCP.DataProtocol
{
    /// <summary>
    /// FastNet 协议数据包
    /// </summary>
    public class FastDataPacket : DataPacketBase
    {
        private int _packetIdValue;
        private string? _packetIdCache;

        /// <summary>
        /// 空包默认编号
        /// </summary>
        public object EmptyPacketId
        {
            get { return 0; }
        }

        /// <summary>
        /// 整型包编号（直接读取，免字符串转换开销）
        /// </summary>
        public int PacketIDValue
        {
            get { return _packetIdValue; }
        }

        /// <summary>
        /// 字符串包编号（按需延迟格式化，热路径免分配字符串）
        /// </summary>
        public override string? PacketID
        {
            get
            {
                if (_packetIdCache == null && _packetIdValue > 0)
                {
                    _packetIdCache = _packetIdValue.ToString();
                }
                return _packetIdCache;
            }
            set
            {
                _packetIdCache = value;
                _packetIdValue = GetPacketIdIntValue(value);
            }
        }

        /// <summary>
        /// 将字符串包编号解析为整型值
        /// </summary>
        /// <param name="packId">字符串包编号</param>
        /// <returns>整型编号</returns>
        public static int GetPacketIdIntValue(string? packId)
        {
            if (!string.IsNullOrEmpty(packId) && int.TryParse(packId, out int ret))
            {
                return ret;
            }
            return 0;
        }

        /// <summary>
        /// 构造一个数据包（字节数组载荷）
        /// </summary>
        /// <param name="packetID">包编号</param>
        /// <param name="data">数据体</param>
        /// <param name="isLost">是否验证丢失</param>
        /// <param name="netProtocol">所属协议</param>
        public FastDataPacket(int packetID, byte[]? data, bool isLost, INetProtocol netProtocol)
        {
            InitHeader(packetID, isLost, netProtocol);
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
        /// <param name="payloadMemory">只读内存载荷</param>
        /// <param name="isLost">是否验证丢失</param>
        /// <param name="netProtocol">所属协议</param>
        public FastDataPacket(int packetID, ReadOnlyMemory<byte> payloadMemory, bool isLost, INetProtocol netProtocol)
        {
            InitHeader(packetID, isLost, netProtocol);
            if (!payloadMemory.IsEmpty)
            {
                SetMemoryPayload(payloadMemory);
                this.Length = payloadMemory.Length + _netProtocol!.PACKET_LENGHT;
            }
            else
            {
                this.Length = _netProtocol!.PACKET_LENGHT;
            }
        }

        /// <summary>
        /// 构造一个数据包（Pipeline 只读序列零拷贝载荷，供接收解包使用）
        /// </summary>
        /// <param name="packetID">包编号</param>
        /// <param name="payloadSequence">Pipeline 只读序列载荷</param>
        /// <param name="hasPayload">是否携带非空载荷段</param>
        /// <param name="isLost">是否验证丢失</param>
        /// <param name="netProtocol">所属协议</param>
        internal FastDataPacket(int packetID, in ReadOnlySequence<byte> payloadSequence, bool hasPayload, bool isLost, INetProtocol netProtocol)
        {
            InitHeader(packetID, isLost, netProtocol);
            if (hasPayload)
            {
                SetSequencePayload(in payloadSequence);
                this.Length = (int)payloadSequence.Length + _netProtocol!.PACKET_LENGHT;
            }
            else
            {
                this.Length = _netProtocol!.PACKET_LENGHT;
            }
        }

        /// <summary>
        /// 初始化包头元数据
        /// </summary>
        /// <param name="packetID">包编号</param>
        /// <param name="isLost">是否验证丢失</param>
        /// <param name="netProtocol">所属协议</param>
        private void InitHeader(int packetID, bool isLost, INetProtocol netProtocol)
        {
            _netProtocol = netProtocol ?? throw new NullReferenceException("netProtocol can't be null");
            _packetIdValue = packetID > 0 ? packetID : 0;
            this.IsLost = isLost;
            this.MaxResend = _netProtocol.DefaultMaxResend;
        }
    }
}
