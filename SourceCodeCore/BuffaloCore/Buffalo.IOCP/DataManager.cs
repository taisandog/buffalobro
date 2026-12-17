using Buffalo.Kernel.Collections;
using Buffalo.IOCP.DataProtocol;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;

namespace Buffalo.IOCP
{
    /// <summary>
    /// 数据管理器
    /// </summary>
    public class DataManager:IDisposable
    {
        #region 属性
        /// <summary>
        /// 要发送的数据包
        /// </summary>
        private ConcurrentQueue<DataPacketBase> _sendPacket;
        /// <summary>
        /// 要求回应的包
        /// </summary>
        private LinkedDictionary<object, DataPacketBase> _lostPacket;
        /// <summary>
        /// 已接受过的ID(去重)
        /// </summary>
        private LinkedDictionary<object, bool> _receiverID;

        /// <summary>
        /// 最大发消息的缓存池
        /// </summary>
        private int _maxMessagePool = 20;
        /// <summary>
        /// 最大发消息的缓存池
        /// </summary>
        public int MaxMessagePool
        {
            get { return _maxMessagePool; }
            set { _maxMessagePool = value; }
        }
        /// <summary>
        /// 最大发消息的缓存池
        /// </summary>
        private int _maxLostMessagePool = 20;
        /// <summary>
        /// 最大验证丢失消息的缓存池
        /// </summary>
        public int MaxLostMessagePool
        {
            get { return _maxLostMessagePool; }
            set { _maxLostMessagePool = value; }
        }
        /// <summary>
        /// 关联连接
        /// </summary>
        private ClientSocketBase _socket;
        /// <summary>
        /// 关联连接
        /// </summary>
        public ClientSocketBase BelongSocket
        {
            get { return _socket; }
        }


        private INetProtocol _netProtocol = null;
        #endregion

        #region 方法
        /// <summary>
        /// 数据管理
        /// </summary>
        /// <param name="maxSendPool">最大发送消息缓冲池</param>
        /// <param name="maxLostMessagePool">最大验证丢失消息的缓冲池</param>
        public DataManager(int maxSendPool,int maxLostMessagePool, ClientSocketBase socket, INetProtocol netProtocol)
        {
            _sendPacket = new ConcurrentQueue<DataPacketBase>();
            _lostPacket = new LinkedDictionary<object, DataPacketBase>();
            _receiverID = new LinkedDictionary<object, bool>();
            _netProtocol = netProtocol;
            _socket = socket;
            if (_netProtocol == null)
            {
                throw new NullReferenceException("netProtocol can't be null");
            }
            _maxMessagePool = maxSendPool;
            if (_maxMessagePool < 5)
            {
                _maxMessagePool = 5;
            }

            _maxLostMessagePool = maxLostMessagePool;
            if (_maxLostMessagePool < 5)
            {
                _maxLostMessagePool = 5;
            }
        }
       
        /// <summary>
        /// 发送队列是否为空（O(1) 无锁检查）
        /// </summary>
        public bool IsSendQueueEmpty
        {
            get
            {
                ConcurrentQueue<DataPacketBase> queSend = _sendPacket;
                return queSend == null || queSend.IsEmpty;
            }
        }

        /// <summary>
        /// 发送列表是否已满
        /// </summary>
        public bool IsSendPacketFull
        {
            get
            {
                ConcurrentQueue<DataPacketBase> queSend = _sendPacket;
                bool ret = true;
                if (queSend != null)
                {
                    ret = queSend.Count >= _maxMessagePool;
                }
                queSend = null;
                return ret;
            }
        }
        /// <summary>
        /// 重发列表是否已满
        /// </summary>
        public bool IsLostPacketFull
        {
            get
            {
                LinkedDictionary<object, DataPacketBase> diclp = _lostPacket;
                bool ret = true;
                if (diclp != null)
                {
                    ret = diclp.Count >= _maxLostMessagePool;
                }
                diclp = null;
                return ret;
            }
        }
        public void Close()
        {
            ConcurrentQueue<DataPacketBase> queSend = _sendPacket;
            _sendPacket = null;
            DataPacketBase dp = null;
            if (queSend != null)
            {
                while (queSend.Count > 0)
                {
                    queSend.TryDequeue(out dp);
                }
            }
            dp = null;
            queSend = null;
            LinkedDictionary<object, DataPacketBase> diclp = _lostPacket;
            _lostPacket = null;
            if (diclp != null)
            {
                lock (diclp)
                {
                    diclp.Clear();
                    UpdateOldest(diclp);
                }
            }
            diclp = null;
            LinkedDictionary<object, bool> dicId = _receiverID;
            _receiverID = null;
            if (dicId != null)
            {
                lock (dicId)
                {
                    dicId.Clear();
                }
            }
            dicId = null;
        }
        /// <summary>
        /// 裁剪发送数据
        /// </summary>
        /// <param name="maxPacket"></param>
        private void TrimSendData(ConcurrentQueue<DataPacketBase> queSend)
        {
            DataPacketBase dp = null;

            
            if (queSend == null)
            {
                return;
            }
            while (queSend.Count >= _maxMessagePool)
            {
                if(!queSend.TryDequeue(out dp))
                {
                    break;
                }
                try
                {
                    dp.Dispose();
                }
                catch { }
            }
            queSend = null;
        }
        /// <summary>
        /// 添加要发送的数据
        /// </summary>
        /// <param name="dataPacket">数据</param>
        public string AddData(DataPacketBase dataPacket)
        {
            ConcurrentQueue<DataPacketBase> queSend = _sendPacket;
            if (queSend == null)
            {
                return "Connect is Close";
            }
            object mergeTag = dataPacket.MergeTag;
            if (mergeTag != null)
            {
                string packetId = dataPacket.PacketID;
                if (CheckExists(queSend, mergeTag, packetId))
                {
                    return "merge same Tag";
                }
            }
            queSend.Enqueue(dataPacket);
            TrimSendData(queSend);
            queSend = null;
            return null;
        }
        /// <summary>
        /// 检测是否重复包
        /// </summary>
        /// <param name="dataPacket"></param>
        /// <returns></returns>
        private bool CheckExists(ConcurrentQueue<DataPacketBase> queSend, object mergeTag, string packetId)
        {
            Type mergeTagType = null;
            if (mergeTag == null)
            {
                return false;
            }
            mergeTagType = mergeTag.GetType();

            object curMrgeTag = null;
            foreach (DataPacketBase dp in queSend)
            {
                if (string.Equals(packetId , dp.PacketID))
                {
                    return true;
                }
                
                curMrgeTag = dp.MergeTag;
                if (curMrgeTag == null)
                {
                    continue;
                }
                
                try
                {
                    if (mergeTag.Equals(curMrgeTag))
                    {
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        /// <summary>
        /// 添加收到的回应包
        /// </summary>
        /// <param name="dataPacket"></param>
        public void AddReceive(DataPacketBase dataPacket)
        {
            var packets = _lostPacket;
            if (packets == null || dataPacket.PacketID is not string packetId)
            {
                return;
            }
            DataPacketBase? packet;
            lock (packets)
            {
                packet = packets.RemoveKey(packetId);
                UpdateOldest(packets);
            }
            if (packet != null && dataPacket.NetProtocol?.ShowError == true)
            {
                dataPacket.NetProtocol.Log($"收到回应包，编号 {packet.PacketID}");
            }
        }

        // 在丢包表的锁内更新，时间轮读取时无需获取业务锁。
        private long _oldestSendTick = long.MaxValue;
        internal long OldestSendTick => Volatile.Read(ref _oldestSendTick);

        private void UpdateOldest(LinkedDictionary<object, DataPacketBase> packets)
        {
            long oldest = packets.OldestNode?.Value.Value.SendTick ?? long.MaxValue;
            long previous = Interlocked.Exchange(ref _oldestSendTick, oldest);
            var socket = _socket;
            if (oldest < previous && socket != null)
            {
                Volatile.Read(ref socket.ScheduleOwner)?.Request(socket);
            }
        }

        /// <summary>兼容调用方指定当前时间的重发检查。</summary>
        public void CheckResend(int timeResend, DateTime nowDate)
        {
            CheckResend(timeResend, nowDate, 0);
        }

        internal void CheckResend(int timeResend, long now)
        {
            CheckResend(timeResend, null, now);
        }

        private void CheckResend(int interval, DateTime? wallTime, long now)
        {
            var packets = _lostPacket;
            var send = _sendPacket;
            if (packets == null || send == null)
            {
                return;
            }

            bool added = false;
            lock (packets)
            {
                while (packets.OldestNode is { } node)
                {
                    var packet = node.Value.Value;
                    bool expired = wallTime.HasValue
                        ? (wallTime.Value - packet.SendTime).TotalMilliseconds >= interval
                        : now - packet.SendTick >= interval;
                    if (!expired)
                    {
                        break;
                    }
                    packets.Remove(node);
                    if (packet.MaxResend == 0 || packet.ResendCount < packet.MaxResend)
                    {
                        packet._resendCount++;
                        send.Enqueue(packet);
                        added = true;
                    }
                }
                UpdateOldest(packets);
            }
            if (added)
            {
                _socket?.RunSend();
            }
        }

        /// <summary>
        /// 获取要发送的数据，需要验证重发，如果返回null,就是没数据发
        /// </summary>
        /// <returns></returns>
        public DataPacketBase? GetData()
        {
            var send = _sendPacket;
            if (send == null || !send.TryDequeue(out var dataPacket))
            {
                return null;
            }
            var packets = _lostPacket;
            if (dataPacket.IsLost && packets != null && dataPacket.PacketID is string packetId)
            {
                lock (packets)
                {
                    if (packets.Count < _maxLostMessagePool)
                    {
                        dataPacket.SendTime = DateTime.Now;
                        dataPacket.SendTick = HeartManager.Now;
                        packets[packetId] = dataPacket;
                        TrimLostPacket(packets);
                        UpdateOldest(packets);
                    }
                }
            }
            return dataPacket;
        }
        private DateTime _dtLastCheckLostPacket = DateTime.MinValue;

        /// <summary>
        /// 裁剪需要检测丢包的集合
        /// </summary>
        private void TrimLostPacket(LinkedDictionary<object, DataPacketBase> diclp)
        {
            if (!IsLostPacketFull)
            {
                return;
            }
            DateTime dt = DateTime.Now;
            if (dt.Subtract(_dtLastCheckLostPacket).TotalSeconds < 10)
            {
                return;
            }

            diclp.TrimCount(_maxLostMessagePool);

            _dtLastCheckLostPacket = dt;
        }

       

        /// <summary>
        /// ID是否收到过
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        public bool IsReceive(object id)
        {
            LinkedDictionary<object, bool> dicId = _receiverID;
            if (dicId == null)
            {
                return false;
            }
            lock (dicId)
            {
                
                if (dicId.ContainsKey(id)) 
                {
                    return true;
                }
                dicId[id] = true;
                if (dicId.Count > 500)
                {
                    dicId.TrimCount(450);
                }
                return false;
            }
            
        }

        public void Dispose()
        {
            _sendPacket = null;
            _receiverID = null;
            _lostPacket = null;
            _netProtocol = null;
            _socket = null;
        }
        #endregion
    }
}
