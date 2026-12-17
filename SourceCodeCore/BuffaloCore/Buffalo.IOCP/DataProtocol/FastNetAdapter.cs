using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Net.Sockets;

namespace Buffalo.IOCP.DataProtocol
{
    /// <summary>
    /// ID字节序
    /// </summary>
    public enum NumberEndianness
    {
        /// <summary>
        /// 小端
        /// </summary>
        LittleEndian = 1,

        /// <summary>
        /// 大端
        /// </summary>
        BigEndian = 2,
    }

    /// <summary>
    /// 高性能二进制防粘包协议适配器（基于 System.IO.Pipelines 与 SequenceReader 零拷贝拆包封包）
    /// </summary>
    public class FastNetAdapter : INetProtocol
    {
        private NumberEndianness _numEndianness = NumberEndianness.LittleEndian;

        /// <summary>
        /// 包id与长度头的字节序
        /// </summary>
        public NumberEndianness NumEndianness
        {
            get { return _numEndianness; }
            set { _numEndianness = value; }
        }

        /// <summary>
        /// 数据包头魔数
        /// </summary>
        private readonly byte[] _DATA_HEAD = new byte[] { 0X00, 0X0F };

        /// <summary>
        /// 包头
        /// </summary>
        public byte[] DATA_HEAD
        {
            get { return _DATA_HEAD; }
        }

        /// <summary>
        /// 数据包尾
        /// </summary>
        public byte[]? DATA_TAIL
        {
            get { return null; }
        }

        /// <summary>
        /// 数据包空包长度
        /// </summary>
        public int _PACKET_LENGHT = 10;

        /// <summary>
        /// 数据包空包长度
        /// </summary>
        public override int PACKET_LENGHT
        {
            get { return _PACKET_LENGHT; }
        }

        /// <summary>
        /// 单包最大允许的数据体长度（默认 16MB）
        /// </summary>
        private int _maxPacketDataLength = 16 * 1024 * 1024;

        /// <summary>
        /// 单包最大允许的数据体长度（默认 16MB，防止恶意超大长度头耗尽内存）
        /// </summary>
        public int MaxPacketDataLength
        {
            get { return _maxPacketDataLength; }
            set
            {
                _maxPacketDataLength = value;
                if (value > 0 && MaxReceiveBufferSize < value + _PACKET_LENGHT)
                {
                    MaxReceiveBufferSize = value + _PACKET_LENGHT;
                }
            }
        }

        /// <summary>
        /// 提取数据包的整型包编号（优先走 FastDataPacket 免字符串解析）
        /// </summary>
        /// <param name="packet">数据包</param>
        /// <returns>整型包编号</returns>
        private static int ExtractPacketId(DataPacketBase packet)
        {
            if (packet is FastDataPacket fastPacket)
            {
                return fastPacket.PacketIDValue;
            }
            return FastDataPacket.GetPacketIdIntValue(packet.PacketID);
        }

        /// <summary>
        /// 将数据包直接写入缓冲写入器（零中间数组分配、零 MemoryStream 开销）
        /// </summary>
        /// <param name="packet">要发送的数据包</param>
        /// <param name="writer">目标缓冲写入器</param>
        public override void WritePacket(DataPacketBase packet, IBufferWriter<byte> writer)
        {
            ReadOnlySpan<byte> payload = packet.GetPayloadSpan();
            int payloadLen = payload.Length;
            int totalLen = _PACKET_LENGHT + payloadLen;

            Span<byte> dest = writer.GetSpan(totalLen);
            WriteHeader(dest, ExtractPacketId(packet), payloadLen);
            if (payloadLen > 0)
            {
                payload.CopyTo(dest.Slice(_PACKET_LENGHT));
            }
            writer.Advance(totalLen);
        }

        /// <summary>
        /// 将数据包输出为字节数组（单次定长数组分配，无 MemoryStream 开销）
        /// </summary>
        /// <param name="packet">数据包</param>
        /// <returns>编码后的字节数组</returns>
        public override byte[] ToArray(DataPacketBase packet)
        {
            ReadOnlySpan<byte> payload = packet.GetPayloadSpan();
            int payloadLen = payload.Length;
            byte[] result = new byte[_PACKET_LENGHT + payloadLen];

            Span<byte> dest = result.AsSpan();
            WriteHeader(dest, ExtractPacketId(packet), payloadLen);
            if (payloadLen > 0)
            {
                payload.CopyTo(dest.Slice(_PACKET_LENGHT));
            }
            return result;
        }

        /// <summary>
        /// 将 10 字节协议头写入目标跨度
        /// </summary>
        /// <param name="dest">目标跨度（至少 10 字节）</param>
        /// <param name="packetId">整型包编号</param>
        /// <param name="payloadLength">载荷长度</param>
        private void WriteHeader(Span<byte> dest, int packetId, int payloadLength)
        {
            _DATA_HEAD.AsSpan().CopyTo(dest);
            if (_numEndianness == NumberEndianness.BigEndian)
            {
                BinaryPrimitives.WriteInt32BigEndian(dest.Slice(2, 4), packetId);
                BinaryPrimitives.WriteInt32BigEndian(dest.Slice(6, 4), payloadLength);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(2, 4), packetId);
                BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(6, 4), payloadLength);
            }
        }

        /// <summary>
        /// 根据完整原始报文数组格式化一个数据包,如果数据长度小于最小包长则返回 null
        /// </summary>
        /// <param name="packetId">包编号</param>
        /// <param name="data">包含协议头的完整报文数据</param>
        /// <returns>失败返回 null</returns>
        public FastDataPacket? Format(int packetId, byte[]? data)
        {
            if (data == null || data.Length < _PACKET_LENGHT)
            {
                return null;
            }
            FastDataPacket packet;
            if (data.Length == _PACKET_LENGHT)
            {
                packet = new FastDataPacket(packetId, (byte[]?)null, false, this);
            }
            else
            {
                byte[] da = new byte[data.Length - _PACKET_LENGHT];
                Buffer.BlockCopy(data, _PACKET_LENGHT, da, 0, da.Length);
                packet = new FastDataPacket(packetId, da, false, this);
            }
            packet.IsHeart = packetId <= 0;
            return packet;
        }

        /// <summary>
        /// 在异常数据流中向量化搜索下一个合法包头并推进序列切片
        /// </summary>
        /// <param name="buffer">当前可读序列（方法内部会丢弃包头前的无效字节）</param>
        /// <returns>若已对齐到完整包头则返回 true；若尚未收到完整包头需等待后续数据则返回 false</returns>
        private bool ResyncToPacketHeader(ref ReadOnlySequence<byte> buffer)
        {
            SequenceReader<byte> reader = new SequenceReader<byte>(buffer);
            // 起始位置已确定不匹配包头，跳过首字节继续向量化查找包头首字节
            reader.Advance(1);

            byte firstHeadByte = _DATA_HEAD[0];
            ReadOnlySpan<byte> headSpan = _DATA_HEAD;

            while (reader.TryAdvanceTo(firstHeadByte, advancePastDelimiter: false))
            {
                if (reader.Remaining < headSpan.Length)
                {
                    // 包头首字节恰好在当前接收末尾，保留该末尾字节等待下一批 TCP 数据拼合验证
                    buffer = buffer.Slice(reader.Position);
                    return false;
                }
                if (reader.IsNext(headSpan, advancePast: false))
                {
                    buffer = buffer.Slice(reader.Position);
                    return true;
                }
                reader.Advance(1);
            }

            // 整个缓冲区均无合法包头，全部丢弃归还内存池
            buffer = buffer.Slice(buffer.End);
            return false;
        }

        /// <summary>
        /// 从 Pipeline 只读序列中零拷贝解析一个 FastNet 数据包
        /// </summary>
        /// <param name="buffer">当前可读序列，解析消费后推进切片</param>
        /// <param name="socket">客户端连接</param>
        /// <param name="recPacket">解析出的数据包</param>
        /// <returns>是否可继续尝试解析下一包</returns>
        public override bool TryParsePacket(ref ReadOnlySequence<byte> buffer, ClientSocketBase socket, out DataPacketBase? recPacket)
        {
            recPacket = null;
            if (buffer.Length < _PACKET_LENGHT)
            {
                return false;
            }

            SequenceReader<byte> reader = new SequenceReader<byte>(buffer);
            if (!reader.IsNext(_DATA_HEAD, advancePast: true))
            {
                if (!ResyncToPacketHeader(ref buffer))
                {
                    return false;
                }
                if (buffer.Length < _PACKET_LENGHT)
                {
                    return false;
                }
                reader = new SequenceReader<byte>(buffer);
                reader.Advance(_DATA_HEAD.Length);
            }

            int packetId;
            int dataLength;
            if (_numEndianness == NumberEndianness.BigEndian)
            {
                reader.TryReadBigEndian(out packetId);
                reader.TryReadBigEndian(out dataLength);
            }
            else
            {
                reader.TryReadLittleEndian(out packetId);
                reader.TryReadLittleEndian(out dataLength);
            }

            // 非法包编号或非法长度：丢弃当前假包头重新同步
            if (packetId < 0 || dataLength < 0 || dataLength >= _maxPacketDataLength)
            {
                buffer = buffer.Slice(_DATA_HEAD.Length);
                return true;
            }

            long totalLen = (long)_PACKET_LENGHT + dataLength;
            if (buffer.Length < totalLen)
            {
                // 半包，等待后续网络数据到达
                return false;
            }

            if (socket.HasReceiveDataHandle && socket.DataManager != null)
            {
                ReadOnlySequence<byte> payloadSlice = dataLength > 0
                    ? buffer.Slice(_PACKET_LENGHT, dataLength)
                    : ReadOnlySequence<byte>.Empty;

                FastDataPacket dataPacket = new FastDataPacket(packetId, in payloadSlice, dataLength > 0, false, this);
                dataPacket.IsHeart = packetId <= 0;
                recPacket = dataPacket;
            }

            buffer = buffer.Slice(totalLen);
            return true;
        }

        /// <summary>
        /// 创建数据包
        /// </summary>
        /// <param name="packetId">包编号</param>
        /// <param name="isLost">是否检测丢包重发</param>
        /// <param name="data">数据体</param>
        /// <param name="verify">是否验证</param>
        /// <returns>FastDataPacket 实例</returns>
        public override DataPacketBase CreateDataPacket(object packetId, bool isLost, byte[]? data, bool verify)
        {
            return new FastDataPacket((int)packetId, data, isLost, this);
        }

        /// <summary>
        /// 创建socket连接
        /// </summary>
        /// <param name="socket">底层 Socket</param>
        /// <param name="maxSendPool">最大发送队列</param>
        /// <param name="maxLostPool">最大重发队列</param>
        /// <param name="heartManager">心跳管理器</param>
        /// <param name="isServerSocket">是否服务端连接</param>
        /// <param name="certConfig">TLS 证书配置</param>
        /// <returns>FastClientSocket 实例</returns>
        public override ClientSocketBase CreateClientSocket(Socket socket, int maxSendPool = 15, int maxLostPool = 15,
            HeartManager? heartManager = null, bool isServerSocket = false, SocketCertConfig? certConfig = null)
        {
            return new FastClientSocket(socket, maxSendPool, maxLostPool, heartManager, isServerSocket, this, certConfig);
        }

        /// <summary>
        /// 判断是否为空包编号
        /// </summary>
        /// <param name="packetId">包编号</param>
        /// <returns>为空或 0 返回 true</returns>
        public override bool IsEmptyPacketId(string? packetId)
        {
            return string.IsNullOrWhiteSpace(packetId) || packetId == "0";
        }

        /// <summary>
        /// 默认单次缓冲段大小提示（4KB 与内存池标准块对齐）
        /// </summary>
        public override int BufferLength
        {
            get { return 4096; }
        }
    }
}
