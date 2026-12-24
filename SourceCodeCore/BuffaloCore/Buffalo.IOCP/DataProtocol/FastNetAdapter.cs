using Buffalo.Kernel;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;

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
        BigEndian =2,
        
    }

    public class FastNetAdapter : INetProtocol
    {
        private NumberEndianness _numEndianness = NumberEndianness.LittleEndian;
        /// <summary>
        /// 包id的字节序
        /// </summary>
        public NumberEndianness NumEndianness
        {
            get { return _numEndianness; }
            set { _numEndianness = value; }
        }
        /// <summary>
        /// 数据包头
        /// </summary>
        private byte[] _DATA_HEAD = new byte[] { 0X00, 0X0F };
        /// <summary>
        /// 包头
        /// </summary>
        public byte[] DATA_HEAD
        {
            get
            {
                return _DATA_HEAD;
            }
        }

        /// <summary>
        /// 数据包尾
        /// </summary>
        public byte[] DATA_TAIL
        {
            get
            {
                return null;
            }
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
            get
            {
                return _PACKET_LENGHT;
            }
        }

        /// <summary>
        /// 将数据包输出为数组
        /// </summary>
        /// <returns></returns>
        public override byte[] ToArray(DataPacketBase packet)
        {
            using (MemoryStream stm = new MemoryStream())
            {
                using (BinaryWriter bw = new BinaryWriter(stm))
                {
                    bw.Write(_DATA_HEAD);
                    byte[] packetId = IntToBytes(FastDataPacket.GetPacketIdIntValue(packet.PacketID));
                    bw.Write(packetId);

                    int len=0;

                    if (packet.Data != null)
                    {
                        len = packet.Data.Length;
                    }

                    byte[] prefixBytes = IntToBytes(len);
                    bw.Write(prefixBytes);
                    if (packet.Data != null)
                    {
                        bw.Write(packet.Data);
                    }
                }
                return stm.ToArray();
            }
        }

        /// <summary>
        /// 整型转Java字节数组
        /// </summary>
        /// <param name="number"></param>
        /// <returns></returns>
        private byte[] IntToBytes(int number)
        {
            
            byte[] result = new byte[4];
            if (_numEndianness == NumberEndianness.BigEndian)
            {
                result[0] = (byte)((number >> 24) & 0xFF);
                result[1] = (byte)((number >> 16) & 0xFF);
                result[2] = (byte)((number >> 8) & 0xFF);
                result[3] = (byte)(number & 0xFF);
            }
            else 
            {
                result[0] = (byte)(number & 0xFF); 
                result[1] = (byte)((number >> 8) & 0xFF); 
                result[2] = (byte)((number >> 16) & 0xFF);
                result[3] = (byte)((number >> 24) & 0xFF);
            }
            return result;
        }
        /// <summary>
        /// 字节数组转整型
        /// </summary>
        /// <param name="number"></param>
        /// <returns></returns>
        private int BytesToInt(NetByteBuffer arrayBytes,int startIndex)
        {
            int value = 0;
            if (_numEndianness == NumberEndianness.BigEndian)
            {
                for (int i = 0; i < 4; i++)
                {
                    int num = (3 - i) * 8;
                    value += (arrayBytes[i + startIndex]) << num;
                }
            }
            else 
            {
                for (int i = 0; i < 4; i++)
                {
                    int num =  i * 8;
                    value += (arrayBytes[i + startIndex]) << num;
                }
            }
            return value;
        }


        /// <summary>
        /// 根据数据格式化一个包,如果数据长度小于最小返回null
        /// </summary>
        /// <param name="data">数据</param>
        /// <returns>失败返回null</returns>
        public FastDataPacket Format(int packetId, byte[] data)
        {
            if (data == null || data.Length < _PACKET_LENGHT)
            {
                return null;
            }
            FastDataPacket packet = null;
            //判断是否为空包
            if (data.Length == _PACKET_LENGHT)
            {
                packet = new FastDataPacket(packetId, null, false, this);
            }
            else
            {
                byte[] da = new byte[data.Length - _PACKET_LENGHT];
                Array.Copy(data, _PACKET_LENGHT, da, 0, da.Length);
                packet = new FastDataPacket(packetId, da, false, this);
            }
            packet.IsHeart = packetId <= 0;
            return packet;
        }

       
        /// <summary>单包载荷上限，默认 16 MiB。</summary>
        public int MaxPacketDataLength { get; set; } = 16 * 1024 * 1024;

        /// <summary>
        /// 判断数据是否合法,并进行一次数据解析
        /// </summary>
        /// <returns>是否进行下一次判断</returns>
        public override bool IsDataLegal(out DataPacketBase recPacket, ClientSocketBase socket)
        {
            recPacket = null;
            NetByteBuffer bufferData = socket.BufferData;
            //检查是否达到最小包长度
            if (bufferData.Count < _PACKET_LENGHT)
            {
                return false;
            }
            //检查包头是否正确，出错就重新寻找包头
            if (bufferData[0] != _DATA_HEAD[0] || bufferData[1] != _DATA_HEAD[1])
            {
                int last = bufferData.Count - 1;
                for (int i = 1; i < last; i++)
                {
                    if (bufferData[i] == _DATA_HEAD[0] && bufferData[i + 1] == _DATA_HEAD[1])
                    {

                        bufferData.RemoveHeadBytes(i);
                        return true;
                    }
                }

                // 最后一个字节可能是下次接收时才能补全的包头。
                bufferData.RemoveHeadBytes(bufferData[last] == _DATA_HEAD[0] ? last : bufferData.Count);
                return false;
            }

            int packetId = BytesToInt(bufferData, 2);
            int dataLength = BytesToInt(bufferData, 6);
            if (packetId < 0 || dataLength < 0 || dataLength > MaxPacketDataLength ||
                dataLength > Array.MaxLength - _PACKET_LENGHT)
            {
                bufferData.RemoveHeadBytes(2);
                return true;
            }
            int totalLen = dataLength + _PACKET_LENGHT;
            if (bufferData.Count < totalLen)//只有半包，并非完整包，退出，等待下一轮
            {
                return false;
            }



            if (socket.HasReceiveDataHandle && socket.DataManager != null)
            {
                byte[] payload = null;
                if (dataLength > 0)
                {
                    payload = new byte[dataLength];
                    bufferData.ReadBytes(_PACKET_LENGHT, payload, 0, dataLength);
                }
                recPacket = new FastDataPacket(packetId, payload, false, this) { IsHeart = packetId <= 0 };
            }

            bufferData.RemoveHeadBytes(totalLen);
            return true;
        }



        /// <summary>
        /// 创建数据包
        /// </summary>
        /// <returns></returns>
        public override DataPacketBase CreateDataPacket(object packetId,  bool isLost, byte[] data, bool verify)
        {
            FastDataPacket packet = new FastDataPacket((int)packetId, data, isLost, this);
            return packet;
        }

        /// <summary>
        /// 创建socket连接
        /// </summary>
        /// <returns></returns>
        public override ClientSocketBase CreateClientSocket(Socket socket, int maxSendPool = 15, int maxLostPool = 15,
            HeartManager heartManager = null, bool isServerSocket = false, SocketCertConfig certConfig = null)
        {
            FastClientSocket ret = new FastClientSocket(socket, maxSendPool, maxLostPool, heartManager, isServerSocket, this ,certConfig);
            return ret;
        }


        public override bool IsEmptyPacketId(string packetId)
        {
            if(string.IsNullOrWhiteSpace(packetId) || packetId == "0") 
            {
                return true;
            }
            return false;
        }


        public override int BufferLength 
        {
            get { return 1024; }
        }
    }
}
