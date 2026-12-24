using Buffalo.Kernel;
using Buffalo.IOCP;
using Buffalo.IOCP.DataProtocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading.Tasks;

namespace Buffalo.IOCP.DataProtocol
{
    /// <summary>
    /// WebSocket适配器
    /// </summary>
    public class WebSocketAdapter : INetProtocol
    {
        /// <summary>
        /// 默认支持协议
        /// </summary>
        public const SslProtocols DefaultProtocols = SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls;

        public override int BufferLength
        {
            get { return 2048; }
        }

       

        /// <summary>
        /// 处理消息
        /// </summary>
        /// <param name="mess"></param>
        /// <returns>返回是否被处理</returns>
        protected virtual bool DoWSMessage(Message mess, WebSocketClientSocket socket, out DataPacketBase recPacket)
        {
            recPacket = null;
            OperType otype = mess.Header.Opcode;
            switch (otype)
            {
                case OperType.Binary:
                case OperType.Text:
                    recPacket = Format(mess.Payload);
                    ((WebSocketDataPacket)recPacket).WebSocketMessageType = otype;
                    return true;

                case OperType.Ping:
                    socket.SendPong();
                    return true;
                case OperType.Pong:
                case OperType.Row:
                    return true;
                case OperType.Close:
                    socket.HandleClose("WebSocket 对端关闭连接");
                    socket.Close(true);
                    return true;
                default:
                    break;
            }
            return true;
        }


        /// <summary>
        /// 数据包空包长度
        /// </summary>
        public override int PACKET_LENGHT
        {
            get
            {
                return ProtocolDraft10.EmptyPacketLength;
            }
        }


        /// <summary>
        /// 将数据包输出为数组
        /// </summary>
        /// <returns></returns>
        public override byte[] ToArray(DataPacketBase packetBase)
        {
            var packet = (WebSocketDataPacket)packetBase;
            return ProtocolDraft10.PackageServerData(packet.Data, packet.WebSocketMessageType, packet.WebSocketMask);
        }



        /// <summary>
        /// 根据数据格式化一个包,如果数据长度小于最小返回null
        /// </summary>
        /// <param name="data">数据</param>
        /// <returns>失败返回null</returns>
        public WebSocketDataPacket Format(byte[] data)
        {
            if (data == null)
            {
                return null;
            }

            WebSocketDataPacket packet = CreateDataPacket(0, false, data,false) as WebSocketDataPacket;

            return packet;

        }
        public const int HandshakeType = 0x100;

        public const int MaxHandshakeHeaderLength = 16 * 1024;

        /// <summary>单帧及重组后的消息载荷上限，非正数时只受数组容量限制。</summary>
        public int MaxMessageLength { get; set; } = 16 * 1024 * 1024;

        /// <summary>
        /// 判断数据是否合法,并进行一次数据解析
        /// </summary>
        /// <returns>是否进行下一次判断</returns>
        public override bool IsDataLegal(out DataPacketBase recPacket, ClientSocketBase socket)
        {
            recPacket = null;
            if (socket is not WebSocketClientSocket wsocket || !wsocket.Connected)
            {
                return false;
            }

            NetByteBuffer buffer = socket.BufferData;
            if (wsocket.HasWebSocketFirstTransfer)
            {
                int scanLimit = Math.Min(buffer.Count, MaxHandshakeHeaderLength);
                int i = wsocket.HandshakeSearchOffset;
                for (; i < scanLimit; i++)
                {
                    if (buffer[i - 3] == '\r' && buffer[i - 2] == '\n' &&
                        buffer[i - 1] == '\r' && buffer[i] == '\n')
                    {
                        break;
                    }
                }
                if (i == scanLimit || scanLimit < 4)
                {
                    if (buffer.Count >= MaxHandshakeHeaderLength)
                    {
                        throw new InvalidDataException("WebSocket 握手头超出接收上限");
                    }
                    wsocket.HandshakeSearchOffset = Math.Max(3, scanLimit);
                    return false;
                }

                byte[] header = new byte[i + 1];
                buffer.ReadBytes(0, header, 0, header.Length);
                buffer.RemoveHeadBytes(header.Length);
                if (wsocket.IsServerSocket)
                {
                    var handshake = wsocket.ServerHandshake(header, 0, header.Length);
                    if (!handshake.IsSuccess)
                    {
                        wsocket.Close();
                        return false;
                    }
                    if (wsocket.PutMessageEvent(HandshakeType, handshake) != 0 && wsocket.Connected)
                    {
                        ProtocolDraft10.ResponseWebSocketHandShake(handshake, wsocket);
                    }
                }
                else
                {
                    var handshake = wsocket.ClientHandshake(header, 0, header.Length);
                    wsocket.PutMessageEvent(HandshakeType, handshake);
                    if (!handshake.IsSuccess)
                    {
                        wsocket.Close();
                        return false;
                    }
                }
                return true;
            }

            if (socket.DataManager == null)
            {
                return false;
            }
            Message? message = ProtocolDraft10.AnalyzeClientData(buffer, MaxMessageLength);
            if (message == null)
            {
                return false;
            }

            OperType opcode = message.Header.Opcode;
            if ((int)opcode >= (int)OperType.Close)
            {
                return DoWSMessage(message, wsocket, out recPacket);
            }

            if (wsocket.FragmentOpcode == OperType.None)
            {
                if (opcode != OperType.Binary && opcode != OperType.Text)
                {
                    return true;
                }
                if (message.Header.FIN)
                {
                    return DoWSMessage(message, wsocket, out recPacket);
                }
                wsocket.FragmentOpcode = opcode;
            }
            else if (opcode != OperType.Row)
            {
                throw new InvalidDataException("WebSocket 分片消息尚未结束");
            }

            NetByteBuffer fragments = wsocket.BufferMessage;
            long accumulated = (long)fragments.Count + message.Payload.Length;
            if (MaxMessageLength > 0 && accumulated > MaxMessageLength)
            {
                throw new InvalidDataException($"WebSocket 分片消息长度 {accumulated} 超出接收上限");
            }
            fragments.AppendBytes(message.Payload, 0, message.Payload.Length);
            if (!message.Header.FIN)
            {
                return true;
            }

            message.Header.Opcode = wsocket.FragmentOpcode;
            wsocket.FragmentOpcode = OperType.None;
            message.Payload = fragments.ToByteArray();
            fragments.Clear();
            return DoWSMessage(message, wsocket, out recPacket);
        }

        /// <summary>
        /// 创建数据包
        /// </summary>
        /// <returns></returns>
        public override DataPacketBase CreateDataPacket(object packetId, bool lost, byte[] data, bool verify)
        {
            WebSocketDataPacket packet = new WebSocketDataPacket((int)packetId, lost, data, this);
            packet.WebSocketMessageType = OperType.Binary;
            return packet;
        }

        /// <summary>
        /// 创建socket连接
        /// </summary>
        /// <returns></returns>
        public override ClientSocketBase CreateClientSocket(Socket socket, int maxSendPool = 15, int maxLostPool = 15,
            HeartManager heartManager = null, bool isServerSocket = false, SocketCertConfig certConfig = null)
        {
            WebSocketClientSocket ret = new WebSocketClientSocket(socket, maxSendPool, maxLostPool, heartManager, isServerSocket, this,certConfig);
            return ret;
        }
    }
}
