using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Buffalo.IOCP.DataProtocol
{
    /*----------------------------------------------------------------
     * 创建者：wx57ba58dea2328 
     * 地址：https://blog.51cto.com/u_11990719/3108209
     *----------------------------------------------------------------*/

    /// <summary>
    /// WebSocket 帧头值类型（栈分配，零 GC 开销）
    /// </summary>
    public readonly struct WebSocketFrameHeader
    {
        /// <summary>
        /// 载荷在帧内的起始偏移
        /// </summary>
        public readonly int HeaderLength;

        /// <summary>
        /// 载荷字节长度
        /// </summary>
        public readonly ulong PayloadLength;

        /// <summary>
        /// 是否包含掩码
        /// </summary>
        public readonly bool MASK;

        /// <summary>
        /// 4 字节掩码打包值（按原始内存字节序打包）
        /// </summary>
        public readonly uint MaskKeyValue;

        /// <summary>
        /// 操作码
        /// </summary>
        public readonly OperType Opcode;

        /// <summary>
        /// 是否最后一帧
        /// </summary>
        public readonly bool FIN;

        /// <summary>
        /// RSV1 标志位
        /// </summary>
        public readonly bool RSV1;

        /// <summary>
        /// RSV2 标志位
        /// </summary>
        public readonly bool RSV2;

        /// <summary>
        /// RSV3 标志位
        /// </summary>
        public readonly bool RSV3;

        /// <summary>
        /// 构造帧头值类型
        /// </summary>
        public WebSocketFrameHeader(
            bool fin, bool rsv1, bool rsv2, bool rsv3,
            OperType opcode, bool mask, uint maskKeyValue,
            int headerLength, ulong payloadLength)
        {
            FIN = fin;
            RSV1 = rsv1;
            RSV2 = rsv2;
            RSV3 = rsv3;
            Opcode = opcode;
            MASK = mask;
            MaskKeyValue = maskKeyValue;
            HeaderLength = headerLength;
            PayloadLength = payloadLength;
        }
    }

    /// <summary>
    /// WebSocket 协议编解码器（基于 System.IO.Pipelines 零拷贝解析与缓冲写入）
    /// </summary>
    public class ProtocolDraft10
    {
        private const String WebSocketKeyPattern = @"Sec\-WebSocket\-Key:\s+(?<key>.*)\r\n";
        private const String MagicKey = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

        /// <summary>
        /// 单帧允许的最大载荷字节数（默认 1GB）
        /// </summary>
        public const ulong MaxFramePayloadLength = 1024UL * 1024 * 1024;

        private readonly static Regex _reg = new Regex(WebSocketKeyPattern);

        #region Handshake
        /// <summary>
        /// 是否WebSocket握手
        /// </summary>
        /// <param name="content">字节数据</param>
        /// <param name="start">起始偏移</param>
        /// <param name="count">字节长度</param>
        /// <returns>是否包含握手头</returns>
        public static bool IsWebSocketHandShake(byte[] content, int start, int count)
        {
            if (content.Length < 50)
            {
                return false;
            }
            using (MemoryStream ms = new MemoryStream(content, start, count))
            {
                using (StreamReader reader = new StreamReader(ms, Encoding.UTF8))
                {
                    string? line = null;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.IndexOf("Sec-WebSocket-Key:", StringComparison.CurrentCultureIgnoreCase) >= 0)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 获取握手失败信息
        /// </summary>
        /// <param name="server">服务器(Server:)</param>
        /// <param name="httpError">http标记错误，例如:HTTP/1.1 500 ServerError</param>
        /// <param name="messparams">其他参数</param>
        /// <param name="message">Ws_err_msg错误信息</param>
        /// <param name="postData">其他内容</param>
        /// <returns>HTTP 错误响应文本</returns>
        public static string GetWebSocketHandShakeFail(string? server, string? httpError, IDictionary<string, string>? messparams = null, string? message = null, string? postData = null)
        {
            StringBuilder sbRet = new StringBuilder();
            if (string.IsNullOrWhiteSpace(httpError))
            {
                httpError = "HTTP/1.1 500 ServerError";
            }
            sbRet.AppendLine(httpError);
            if (string.IsNullOrWhiteSpace(server))
            {
                server = "Kestrel";
            }
            sbRet.AppendLine("Server: " + server);
            sbRet.AppendLine("Content-Type: text/plain; charset=utf-8");
            if (!string.IsNullOrWhiteSpace(postData))
            {
                sbRet.AppendLine("Content-Length: " + postData.Length.ToString());
            }
            sbRet.AppendLine("Date: " + DateTime.Now);

            sbRet.AppendLine("Connection: keep-alive");
            sbRet.AppendLine("Sec-Websocket-Version: 13");
            if (!string.IsNullOrWhiteSpace(message))
            {
                sbRet.AppendLine("Ws_err_msg: " + System.Web.HttpUtility.UrlEncode(message));
            }
            sbRet.AppendLine("X-Content-Type-Options: nosniff");
            if (messparams != null)
            {
                foreach (KeyValuePair<string, string> pair in messparams)
                {
                    sbRet.AppendLine(pair.Key + ":" + System.Web.HttpUtility.UrlEncode(pair.Value));
                }
            }
            sbRet.AppendLine("");//必须有一行空行作为结尾

            if (!string.IsNullOrWhiteSpace(postData))
            {
                sbRet.AppendLine(postData);
                sbRet.AppendLine("");//必须有一行空行作为结尾
            }

            return sbRet.ToString();
        }

        /// <summary>
        /// 获取WebSocket握手信息
        /// </summary>
        /// <param name="host">主机</param>
        /// <param name="getParam">请求路径与查询参数</param>
        /// <param name="webSocketKey">websocket key</param>
        /// <returns>HTTP 握手请求文本</returns>
        public static string GetWebSocketHandShake(string host, string getParam, string? webSocketKey)
        {
            StringBuilder sbRet = new StringBuilder();
            sbRet.AppendLine("GET " + getParam + " HTTP/1.1");
            sbRet.AppendLine("Host: " + host);
            sbRet.AppendLine("Connection: Upgrade");
            sbRet.AppendLine("Upgrade: websocket");
            sbRet.AppendLine("Sec-WebSocket-Version: 13");

            if (string.IsNullOrWhiteSpace(webSocketKey))
            {
                webSocketKey = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
            }
            sbRet.AppendLine("Sec-WebSocket-Key: " + webSocketKey);
            sbRet.AppendLine("");//必须有一行空行作为结尾

            return sbRet.ToString();
        }

        /// <summary>
        /// 回应websocket握手
        /// </summary>
        /// <param name="hanshakeInfo">握手内容</param>
        /// <param name="socket">连接</param>
        public static void ResponseWebSocketHandShake(WebSocketHandshake hanshakeInfo, ClientSocketBase socket)
        {
            string inputKey = hanshakeInfo.HandshakeContent["Sec-WebSocket-Key"];
            string aKey = inputKey + MagicKey;
            byte[] bytes = Encoding.ASCII.GetBytes(aKey);
            byte[] hashBytes = SHA1.HashData(bytes);
            string accessKey = Convert.ToBase64String(hashBytes);

            StringBuilder sbSend = new StringBuilder();
            sbSend.Append("HTTP/1.1 101 Switching Protocols\r\n");
            sbSend.Append("Upgrade: websocket\r\n");
            sbSend.Append("Connection: Upgrade\r\n");
            sbSend.Append("Sec-WebSocket-Accept: ");
            sbSend.Append(accessKey);
            sbSend.Append("\r\n\r\n");
            byte[] data = Encoding.UTF8.GetBytes(sbSend.ToString());

            socket.SendRaw(data);
        }
        #endregion

        #region Decode
        /// <summary>
        /// WebSocket 最小帧头长度（无掩码空帧为 2 字节）
        /// </summary>
        public const int EmptyPacketLength = 2;

        /// <summary>
        /// 从 Pipeline 只读序列中零分配解析一帧 WebSocket 帧头并切出原始载荷序列
        /// </summary>
        /// <param name="buffer">可读序列，完整解析一帧后自动推进到下一帧起始位置</param>
        /// <param name="header">解析出的栈上帧头结构</param>
        /// <param name="rawPayload">帧原始载荷切片（若带掩码则尚未解掩码）</param>
        /// <returns>解析出完整一帧返回 true；半包数据不足返回 false</returns>
        public static bool TryReadFrame(ref ReadOnlySequence<byte> buffer, out WebSocketFrameHeader header, out ReadOnlySequence<byte> rawPayload)
        {
            header = default;
            rawPayload = ReadOnlySequence<byte>.Empty;

            if (buffer.Length < EmptyPacketLength)
            {
                return false;
            }

            SequenceReader<byte> reader = new SequenceReader<byte>(buffer);
            reader.TryRead(out byte b0);
            reader.TryRead(out byte b1);

            bool fin = (b0 & 0x80) != 0;
            bool rsv1 = (b0 & 0x40) != 0;
            bool rsv2 = (b0 & 0x20) != 0;
            bool rsv3 = (b0 & 0x10) != 0;
            OperType opcode = ParseOpcode(b0 & 0x0F);

            bool masked = (b1 & 0x80) != 0;
            int len7 = b1 & 0x7F;
            int extLenBytes = len7 == 126 ? 2 : (len7 == 127 ? 8 : 0);
            int maskBytes = masked ? 4 : 0;
            int headerLen = 2 + extLenBytes + maskBytes;

            if (buffer.Length < headerLen)
            {
                return false;
            }

            ulong payloadLen;
            if (len7 == 126)
            {
                reader.TryReadBigEndian(out short len16);
                payloadLen = (ushort)len16;
            }
            else if (len7 == 127)
            {
                reader.TryReadBigEndian(out long len64);
                payloadLen = (ulong)len64;
            }
            else
            {
                payloadLen = (ulong)len7;
            }

            if (payloadLen > MaxFramePayloadLength)
            {
                throw new InvalidDataException("WebSocket 帧载荷长度超出最大允许限制");
            }

            long totalFrameLen = headerLen + (long)payloadLen;
            if (buffer.Length < totalFrameLen)
            {
                return false;
            }

            uint maskKeyVal = 0;
            if (masked)
            {
                Span<byte> maskSpan = stackalloc byte[4];
                reader.TryCopyTo(maskSpan);
                maskKeyVal = Unsafe.ReadUnaligned<uint>(ref MemoryMarshal.GetReference(maskSpan));
            }

            header = new WebSocketFrameHeader(fin, rsv1, rsv2, rsv3, opcode, masked, maskKeyVal, headerLen, payloadLen);
            rawPayload = payloadLen > 0
                ? buffer.Slice(headerLen, (long)payloadLen)
                : ReadOnlySequence<byte>.Empty;

            buffer = buffer.Slice(totalFrameLen);
            return true;
        }

        /// <summary>
        /// 将 4 位数值映射为 WebSocket 操作码枚举
        /// </summary>
        /// <param name="rawOpcode">低 4 位操作码</param>
        /// <returns>操作类型枚举</returns>
        private static OperType ParseOpcode(int rawOpcode)
        {
            switch (rawOpcode)
            {
                case 0x0: return OperType.Row;
                case 0x1: return OperType.Text;
                case 0x2: return OperType.Binary;
                case 0x8: return OperType.Close;
                case 0x9: return OperType.Ping;
                case 0xA: return OperType.Pong;
                default: return OperType.None;
            }
        }

        /// <summary>
        /// 将只读序列拷贝至目标连续跨度并按 64 位批量执行 WebSocket XOR 解掩码
        /// </summary>
        /// <param name="source">带掩码的源数据序列</param>
        /// <param name="destination">目标可写跨度（长度须等于 source.Length）</param>
        /// <param name="maskKeyValue">打包后的 4 字节掩码值</param>
        public static void CopyAndUnmask(in ReadOnlySequence<byte> source, Span<byte> destination, uint maskKeyValue)
        {
            if (source.IsEmpty)
            {
                return;
            }
            source.CopyTo(destination);
            ApplyMask(destination, maskKeyValue);
        }

        /// <summary>
        /// 使用 4 字节掩码跨度对目标数据进行原地 64 位批量 XOR 掩码/解掩码处理
        /// </summary>
        /// <param name="data">待处理数据跨度</param>
        /// <param name="maskKey">4 字节掩码</param>
        public static void ApplyMask(Span<byte> data, ReadOnlySpan<byte> maskKey)
        {
            if (data.IsEmpty || maskKey.Length < 4)
            {
                return;
            }
            uint mask32 = Unsafe.ReadUnaligned<uint>(ref MemoryMarshal.GetReference(maskKey));
            ApplyMask(data, mask32);
        }

        /// <summary>
        /// 使用打包后的 32 位掩码值对目标数据进行原地 64 位批量 XOR 掩码/解掩码处理
        /// </summary>
        /// <param name="data">待处理数据跨度</param>
        /// <param name="mask32">打包后的 4 字节掩码</param>
        public static void ApplyMask(Span<byte> data, uint mask32)
        {
            int len = data.Length;
            if (len == 0 || mask32 == 0)
            {
                return;
            }

            ref byte baseRef = ref MemoryMarshal.GetReference(data);
            int i = 0;

            if (len >= 8)
            {
                ulong mask64 = ((ulong)mask32 << 32) | mask32;
                int limit8 = len - 8;
                for (; i <= limit8; i += 8)
                {
                    ref byte cur = ref Unsafe.Add(ref baseRef, i);
                    ulong val = Unsafe.ReadUnaligned<ulong>(ref cur);
                    Unsafe.WriteUnaligned(ref cur, val ^ mask64);
                }
            }

            if (i < len)
            {
                Span<byte> maskBytes = stackalloc byte[4];
                Unsafe.WriteUnaligned(ref MemoryMarshal.GetReference(maskBytes), mask32);
                for (; i < len; i++)
                {
                    Unsafe.Add(ref baseRef, i) ^= maskBytes[i & 3];
                }
            }
        }

        /// <summary>
        /// 从只读序列解析一帧完整 WebSocket 消息对象
        /// </summary>
        /// <param name="data">可读字节序列，成功解析后推进切片</param>
        /// <returns>完整消息；半包返回 null</returns>
        public static Message? AnalyzeClientData(ref ReadOnlySequence<byte> data)
        {
            if (!TryReadFrame(ref data, out WebSocketFrameHeader frameHeader, out ReadOnlySequence<byte> rawPayload))
            {
                return null;
            }

            byte[]? maskKeyArr = null;
            if (frameHeader.MASK)
            {
                maskKeyArr = new byte[4];
                Unsafe.WriteUnaligned(ref maskKeyArr[0], frameHeader.MaskKeyValue);
            }

            MessageHeader header = new MessageHeader
            {
                FIN = frameHeader.FIN,
                RSV1 = frameHeader.RSV1,
                RSV2 = frameHeader.RSV2,
                RSV3 = frameHeader.RSV3,
                Opcode = frameHeader.Opcode,
                MASK = frameHeader.MASK,
                Maskey = maskKeyArr,
                PayloadDataStartIndex = frameHeader.HeaderLength,
                Payloadlen = frameHeader.PayloadLength
            };

            byte[] payload = frameHeader.PayloadLength > 0 ? new byte[(int)frameHeader.PayloadLength] : Array.Empty<byte>();
            if (payload.Length > 0)
            {
                if (frameHeader.MASK)
                {
                    CopyAndUnmask(in rawPayload, payload, frameHeader.MaskKeyValue);
                }
                else
                {
                    rawPayload.CopyTo(payload);
                }
            }

            return new Message
            {
                Header = header,
                Payload = payload
            };
        }
        #endregion

        #region Encode
        private const byte byte80 = 0x80;

        /// <summary>
        /// 默认客户端掩码密钥
        /// </summary>
        public static byte[] DefaultMaskKey = new byte[] { 113, 105, 97, 110 };

        /// <summary>
        /// 计算编码后的 WebSocket 帧头字节长度
        /// </summary>
        /// <param name="payloadLength">载荷长度</param>
        /// <param name="hasMask">是否启用掩码</param>
        /// <returns>帧头字节数（2~14）</returns>
        public static int GetFrameHeaderLength(long payloadLength, bool hasMask)
        {
            int extLen = payloadLength < 126 ? 0 : (payloadLength <= ushort.MaxValue ? 2 : 8);
            return 2 + extLen + (hasMask ? 4 : 0);
        }

        /// <summary>
        /// 将 WebSocket 帧头写入目标跨度
        /// </summary>
        /// <param name="dest">目标跨度</param>
        /// <param name="operType">帧操作码</param>
        /// <param name="payloadLength">载荷长度</param>
        /// <param name="maskKey">4 字节掩码（无掩码传 null）</param>
        /// <returns>实际写入的帧头字节数</returns>
        private static int WriteFrameHeader(Span<byte> dest, OperType operType, long payloadLength, byte[]? maskKey)
        {
            bool hasMask = maskKey != null && maskKey.Length >= 4;
            dest[0] = (byte)(byte80 | ((byte)operType & 0x0F));

            int offset;
            byte maskBit = hasMask ? byte80 : (byte)0;
            if (payloadLength < 126)
            {
                dest[1] = (byte)(maskBit | (byte)payloadLength);
                offset = 2;
            }
            else if (payloadLength <= ushort.MaxValue)
            {
                dest[1] = (byte)(maskBit | 126);
                BinaryPrimitives.WriteUInt16BigEndian(dest.Slice(2, 2), (ushort)payloadLength);
                offset = 4;
            }
            else
            {
                dest[1] = (byte)(maskBit | 127);
                BinaryPrimitives.WriteUInt64BigEndian(dest.Slice(2, 8), (ulong)payloadLength);
                offset = 10;
            }

            if (hasMask)
            {
                maskKey.AsSpan(0, 4).CopyTo(dest.Slice(offset, 4));
                offset += 4;
            }
            return offset;
        }

        /// <summary>
        /// 将 WebSocket 数据帧直接编码写入缓冲写入器（零中间数组分配，且绝不污染原数据数组）
        /// </summary>
        /// <param name="payload">原始载荷跨度</param>
        /// <param name="type">WebSocket 帧类型</param>
        /// <param name="maskKey">掩码（不使用则为 null）</param>
        /// <param name="writer">目标缓冲写入器</param>
        public static void WritePackageData(ReadOnlySpan<byte> payload, OperType type, byte[]? maskKey, IBufferWriter<byte> writer)
        {
            bool hasMask = maskKey != null && maskKey.Length >= 4;
            int payloadLen = payload.Length;
            int headerLen = GetFrameHeaderLength(payloadLen, hasMask);
            int totalLen = headerLen + payloadLen;

            Span<byte> dest = writer.GetSpan(totalLen);
            WriteFrameHeader(dest, type, payloadLen, maskKey);

            if (payloadLen > 0)
            {
                Span<byte> destPayload = dest.Slice(headerLen, payloadLen);
                payload.CopyTo(destPayload);
                if (hasMask)
                {
                    ApplyMask(destPayload, maskKey.AsSpan(0, 4));
                }
            }

            writer.Advance(totalLen);
        }

        /// <summary>
        /// 对要发送的数据进行 WebSocket 帧编码（单次数组分配，不污染传入的 data 原数组）
        /// </summary>
        /// <param name="data">载荷数据</param>
        /// <param name="type">操作码</param>
        /// <param name="maskKey">掩码</param>
        /// <returns>编码后的完整帧数组</returns>
        public static byte[] PackageServerData(byte[]? data, OperType type, byte[]? maskKey)
        {
            ReadOnlySpan<byte> payload = data != null ? data.AsSpan() : ReadOnlySpan<byte>.Empty;
            bool hasMask = maskKey != null && maskKey.Length >= 4;
            int headerLen = GetFrameHeaderLength(payload.Length, hasMask);
            byte[] result = new byte[headerLen + payload.Length];

            Span<byte> dest = result.AsSpan();
            WriteFrameHeader(dest, type, payload.Length, maskKey);
            if (!payload.IsEmpty)
            {
                Span<byte> destPayload = dest.Slice(headerLen, payload.Length);
                payload.CopyTo(destPayload);
                if (hasMask)
                {
                    ApplyMask(destPayload, maskKey.AsSpan(0, 4));
                }
            }
            return result;
        }
        #endregion
    }

    /// <summary>
    /// 操作类型
    /// </summary>
    public enum OperType : int
    {
        Pong = 0xA,
        Ping = 0x9,
        Close = 0x8,
        Binary = 0x2,
        Text = 0x1,
        Row = 0x0,
        None = -1
    }

    /// <summary>
    /// 消息包头
    /// </summary>
    public class MessageHeader
    {
        public int PayloadDataStartIndex;
        public ulong Payloadlen;
        public bool MASK;
        public byte[]? Maskey;
        public OperType Opcode;
        public bool FIN;
        public bool RSV1;
        public bool RSV2;
        public bool RSV3;
    }

    /// <summary>
    /// 消息
    /// </summary>
    public class Message
    {
        /// <summary>
        /// 包头
        /// </summary>
        public MessageHeader? Header;

        /// <summary>
        /// 内容
        /// </summary>
        public byte[]? Payload;
    }
}
