using System;
using System.Buffers;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Buffalo.IOCP.DataProtocol
{
    /// <summary>
    /// WebSocket 协议适配器（基于 System.IO.Pipelines 零拷贝帧解析与池化分片重组）
    /// </summary>
    public class WebSocketAdapter : INetProtocol
    {
        /// <summary>
        /// 默认支持协议
        /// </summary>
        public const SslProtocols DefaultProtocols = SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls;

        /// <summary>
        /// HTTP 握手头部最大允许字节数（防止恶意超长非 HTTP 流耗尽内存）
        /// </summary>
        public const int MaxHandshakeHeaderLength = 16 * 1024;

        private int _maxMessageLength = 16 * 1024 * 1024;

        /// <summary>
        /// 单条 WebSocket 消息（含单帧载荷及多帧分片累计总长度）的最大允许字节数（默认 16MB）
        /// </summary>
        public int MaxMessageLength
        {
            get { return _maxMessageLength; }
            set
            {
                _maxMessageLength = value;
                if (value > 0 && MaxReceiveBufferSize < value + 16)
                {
                    MaxReceiveBufferSize = value + 16;
                }
            }
        }

        /// <summary>
        /// 握手通知消息类型标识
        /// </summary>
        public const int HandshakeType = 0x100;

        /// <summary>
        /// HTTP 头部结束分隔符 \r\n\r\n
        /// </summary>
        private static ReadOnlySpan<byte> HttpHeaderTerminator => "\r\n\r\n"u8;

        /// <summary>
        /// 单次接收最小缓冲段长度提示（4KB 与共享内存池块对齐）
        /// </summary>
        public override int BufferLength
        {
            get { return 4096; }
        }

        /// <summary>
        /// 数据包空包长度
        /// </summary>
        public override int PACKET_LENGHT
        {
            get { return ProtocolDraft10.EmptyPacketLength; }
        }

        /// <summary>
        /// 处理控制帧操作（Ping / Pong / Close）
        /// </summary>
        /// <param name="opcode">帧操作码</param>
        /// <param name="socket">WebSocket 连接</param>
        /// <returns>连接保持有效可继续解析返回 true；连接已关闭返回 false</returns>
        protected virtual bool HandleControlFrame(OperType opcode, WebSocketClientSocket socket)
        {
            switch (opcode)
            {
                case OperType.Ping:
                    socket.SendPong();
                    return true;
                case OperType.Pong:
                    return true;
                case OperType.Close:
                    socket.HandleClose("websocket user closed");
                    socket.Close(true);
                    return false;
                default:
                    return true;
            }
        }

        /// <summary>
        /// 处理完整 WebSocket 消息（兼容子类重写扩展）
        /// </summary>
        /// <param name="mess">完整解码消息</param>
        /// <param name="socket">WebSocket 连接</param>
        /// <param name="recPacket">输出的数据包</param>
        /// <returns>返回是否继续解析</returns>
        protected virtual bool DoWSMessage(Message mess, WebSocketClientSocket socket, out DataPacketBase? recPacket)
        {
            recPacket = null;
            if (mess.Header == null)
            {
                return true;
            }
            OperType otype = mess.Header.Opcode;
            switch (otype)
            {
                case OperType.Binary:
                case OperType.Text:
                    recPacket = Format(mess.Payload);
                    return true;
                case OperType.Ping:
                case OperType.Pong:
                case OperType.Close:
                    return HandleControlFrame(otype, socket);
                default:
                    return true;
            }
        }

        /// <summary>
        /// 将 WebSocket 数据包直接编码写入缓冲写入器（零中间数组分配）
        /// </summary>
        /// <param name="packetBase">要发送的数据包</param>
        /// <param name="writer">目标缓冲写入器</param>
        public override void WritePacket(DataPacketBase packetBase, IBufferWriter<byte> writer)
        {
            if (packetBase is not WebSocketDataPacket packet)
            {
                return;
            }

            // Ping / Pong 等无载荷控制帧也必须编码输出 2~6 字节标准帧头
            ReadOnlySpan<byte> payload = packet.GetPayloadSpan();
            if (payload.IsEmpty && packet.Data == null && !packet.IsHeart
                && packet.WebSocketMessageType != OperType.Ping
                && packet.WebSocketMessageType != OperType.Pong
                && packet.WebSocketMessageType != OperType.Close)
            {
                return;
            }

            ProtocolDraft10.WritePackageData(payload, packet.WebSocketMessageType, packet.WebSocketMask, writer);
        }

        /// <summary>
        /// 将数据包输出为字节数组
        /// </summary>
        /// <param name="packetBase">数据包</param>
        /// <returns>编码后的帧数组</returns>
        public override byte[] ToArray(DataPacketBase packetBase)
        {
            if (packetBase is not WebSocketDataPacket packet)
            {
                return Array.Empty<byte>();
            }
            if (packet.Data == null && !packet.HasPayload && !packet.IsHeart
                && packet.WebSocketMessageType != OperType.Ping
                && packet.WebSocketMessageType != OperType.Pong
                && packet.WebSocketMessageType != OperType.Close)
            {
                return Array.Empty<byte>();
            }
            return ProtocolDraft10.PackageServerData(packet.Data, packet.WebSocketMessageType, packet.WebSocketMask);
        }

        /// <summary>
        /// 根据载荷数组格式化一个 WebSocket 数据包
        /// </summary>
        /// <param name="data">载荷数据</param>
        /// <returns>WebSocketDataPacket 实例</returns>
        public WebSocketDataPacket? Format(byte[]? data)
        {
            if (data == null)
            {
                return null;
            }
            return CreateDataPacket(0, false, data, false) as WebSocketDataPacket;
        }

        /// <summary>
        /// 在可读序列中查找 HTTP 握手头结束标记 \r\n\r\n
        /// </summary>
        /// <param name="buffer">可读字节序列</param>
        /// <param name="headerEnd">找到时输出 \r\n\r\n 之后的位置</param>
        /// <returns>是否已完整收到 HTTP 头部</returns>
        private static bool TryFindHttpHeaderEnd(in ReadOnlySequence<byte> buffer, out SequencePosition headerEnd)
        {
            SequenceReader<byte> reader = new SequenceReader<byte>(buffer);
            ReadOnlySpan<byte> term = HttpHeaderTerminator;
            while (reader.TryAdvanceTo((byte)'\r', advancePastDelimiter: false))
            {
                if (reader.Remaining < term.Length)
                {
                    headerEnd = default;
                    return false;
                }
                if (reader.IsNext(term, advancePast: true))
                {
                    headerEnd = reader.Position;
                    return true;
                }
                reader.Advance(1);
            }
            headerEnd = default;
            return false;
        }

        /// <summary>
        /// 从 Pipeline 只读序列中解析 WebSocket 握手或数据帧
        /// </summary>
        /// <param name="buffer">可读字节序列，消费后推进切片</param>
        /// <param name="socket">客户端连接</param>
        /// <param name="recPacket">解析出的完整业务数据包</param>
        /// <returns>是否可继续尝试解析下一帧</returns>
        public override bool TryParsePacket(ref ReadOnlySequence<byte> buffer, ClientSocketBase socket, out DataPacketBase? recPacket)
        {
            recPacket = null;
            if (socket is not WebSocketClientSocket wsocket || !wsocket.Connected)
            {
                return false;
            }

            // 1. 首次传输：按 \r\n\r\n 精确切分 HTTP Upgrade 握手头，保留后续粘连帧
            if (wsocket.HasWebSocketFirstTransfer)
            {
                if (!TryFindHttpHeaderEnd(in buffer, out SequencePosition headerEnd))
                {
                    if (buffer.Length > MaxHandshakeHeaderLength)
                    {
                        wsocket.Close();
                    }
                    return false;
                }

                ReadOnlySequence<byte> handshakeSlice = buffer.Slice(0, headerEnd);
                buffer = buffer.Slice(headerEnd);

                WebSocketHandshake hanshakeInfo;
                if (wsocket.IsServerSocket)
                {
                    hanshakeInfo = wsocket.ServerHandshake(in handshakeSlice);
                    if (hanshakeInfo.IsSuccess)
                    {
                        int retInt = socket.PutMessageEvent(HandshakeType, hanshakeInfo);
                        if (retInt != 0)
                        {
                            ProtocolDraft10.ResponseWebSocketHandShake(wsocket.HanshakeInfo, wsocket);
                        }
                    }
                    else
                    {
                        wsocket.Close();
                        return false;
                    }
                }
                else
                {
                    hanshakeInfo = wsocket.ClientHandshake(in handshakeSlice);
                    if (!hanshakeInfo.IsSuccess)
                    {
                        socket.PutMessageEvent(HandshakeType, hanshakeInfo);
                        wsocket.Close();
                        return false;
                    }
                    socket.PutMessageEvent(HandshakeType, hanshakeInfo);
                }

                return !buffer.IsEmpty;
            }

            if (socket.DataManager == null || buffer.Length < PACKET_LENGHT)
            {
                return false;
            }

            // 2. 帧头与原始载荷切片（栈分配帧头，零堆对象分配）
            if (!ProtocolDraft10.TryReadFrame(ref buffer, out WebSocketFrameHeader header, out ReadOnlySequence<byte> rawPayload))
            {
                return false;
            }

            // 3. 控制帧优先处理（RFC 6455 允许控制帧穿插在分片消息中间，不得破坏分片重组状态与缓冲区）
            if (header.Opcode == OperType.Ping || header.Opcode == OperType.Pong || header.Opcode == OperType.Close)
            {
                return HandleControlFrame(header.Opcode, wsocket);
            }

            if (_maxMessageLength > 0 && header.PayloadLength > (ulong)_maxMessageLength)
            {
                throw new System.IO.InvalidDataException($"WebSocket 单帧载荷长度({header.PayloadLength})超出最大限制({_maxMessageLength})");
            }

            int payloadLen = (int)header.PayloadLength;

            // 4. 单帧完整消息快路径（仅当当前未处于分片状态且 FIN=true 时进入）
            if (header.FIN && !wsocket.IsFragmenting)
            {
                if (header.Opcode != OperType.Binary && header.Opcode != OperType.Text)
                {
                    return true;
                }

                WebSocketDataPacket packet;
                if (!header.MASK)
                {
                    // 无掩码帧：直接零拷贝包裹 Pipeline 只读序列
                    packet = new WebSocketDataPacket(0, false, in rawPayload, this);
                }
                else if (payloadLen == 0)
                {
                    packet = new WebSocketDataPacket(0, false, ReadOnlySequence<byte>.Empty, this);
                }
                else
                {
                    // 带掩码帧：租借 ArrayPool 缓冲一次拷贝并 64 位批量解掩码，零 GC 数组分配
                    byte[] rented = ArrayPool<byte>.Shared.Rent(payloadLen);
                    ProtocolDraft10.CopyAndUnmask(in rawPayload, rented.AsSpan(0, payloadLen), header.MaskKeyValue);
                    packet = new WebSocketDataPacket(0, false, rented, payloadLen, this);
                }

                packet.WebSocketMessageType = header.Opcode;
                recPacket = packet;
                return true;
            }

            // 5. 多帧分片重组路径（独立跟踪 IsFragmenting，完整支持 RFC 6455 §5.4 空首分片与累计大小限制）
            if (!wsocket.IsFragmenting)
            {
                // 首分片（FIN=false）必须为 Text 或 Binary，忽略孤立的 Continuation 帧
                if (header.Opcode != OperType.Binary && header.Opcode != OperType.Text)
                {
                    return true;
                }
                wsocket.IsFragmenting = true;
                wsocket.FragmentOpcode = header.Opcode;
            }
            else if (header.Opcode != OperType.Row)
            {
                throw new System.IO.InvalidDataException("WebSocket 分片消息尚未结束前收到新的非 Continuation 数据帧");
            }

            int currentAccumulated = wsocket.IsWSBufferEmpty ? 0 : wsocket.FragmentBuffer.WrittenCount;
            if (_maxMessageLength > 0 && (long)currentAccumulated + payloadLen > _maxMessageLength)
            {
                throw new System.IO.InvalidDataException($"WebSocket 分片消息累计长度({(long)currentAccumulated + payloadLen})超出最大限制({_maxMessageLength})");
            }

            if (payloadLen > 0)
            {
                PooledByteBufferWriter fragWriter = wsocket.FragmentBuffer;
                Span<byte> dest = fragWriter.GetSpan(payloadLen).Slice(0, payloadLen);
                if (header.MASK)
                {
                    ProtocolDraft10.CopyAndUnmask(in rawPayload, dest, header.MaskKeyValue);
                }
                else
                {
                    rawPayload.CopyTo(dest);
                }
                fragWriter.Advance(payloadLen);
            }

            if (header.FIN)
            {
                wsocket.IsFragmenting = false;
                int totalAssembledLen = 0;
                byte[]? assembled = wsocket.IsWSBufferEmpty
                    ? null
                    : wsocket.FragmentBuffer.DetachBuffer(out totalAssembledLen);
                WebSocketDataPacket packet = new WebSocketDataPacket(0, false, assembled, totalAssembledLen, this)
                {
                    WebSocketMessageType = wsocket.FragmentOpcode
                };
                recPacket = packet;
            }

            return true;
        }

        /// <summary>
        /// 创建数据包
        /// </summary>
        /// <param name="packetId">包编号</param>
        /// <param name="lost">是否检测丢包重发</param>
        /// <param name="data">数据体</param>
        /// <param name="verify">是否验证</param>
        /// <returns>WebSocketDataPacket 实例</returns>
        public override DataPacketBase CreateDataPacket(object packetId, bool lost, byte[]? data, bool verify)
        {
            WebSocketDataPacket packet = new WebSocketDataPacket((int)packetId, lost, data, this)
            {
                WebSocketMessageType = OperType.Binary
            };
            return packet;
        }

        /// <summary>
        /// 创建socket连接
        /// </summary>
        /// <param name="socket">底层 Socket</param>
        /// <param name="maxSendPool">最大发送池</param>
        /// <param name="maxLostPool">最大重发池</param>
        /// <param name="heartManager">心跳管理器</param>
        /// <param name="isServerSocket">是否服务端连接</param>
        /// <param name="certConfig">TLS 证书配置</param>
        /// <returns>WebSocketClientSocket 实例</returns>
        public override ClientSocketBase CreateClientSocket(Socket socket, int maxSendPool = 15, int maxLostPool = 15,
            HeartManager? heartManager = null, bool isServerSocket = false, SocketCertConfig? certConfig = null)
        {
            return new WebSocketClientSocket(socket, maxSendPool, maxLostPool, heartManager, isServerSocket, this, certConfig);
        }
    }
}
