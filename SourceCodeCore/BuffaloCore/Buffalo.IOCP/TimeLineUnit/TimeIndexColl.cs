using Buffalo.IOCP.DataProtocol;
using System.Collections.Generic;

namespace GameBoxIOCP.Sources.TimeLineUnit
{
    /// <summary>
    /// 一次连接注册对应一个节点，重新注册时不复用旧节点。
    /// </summary>
    public class TimeIndexColl
    {
        /// <summary>当前槽位，未挂入时间轮时为 -1。</summary>
        public int TimeIndex = -1;

        /// <summary>连接。</summary>
        public ClientSocketBase Socket = null!;

        /// <summary>创建未注册的索引。</summary>
        public TimeIndexColl() { }

        // 公开字段保留兼容，注册身份不能随外部对 Socket 字段的修改而改变。
        internal readonly ClientSocketBase Connection = null!;
        internal TimeIndexColl(ClientSocketBase socket)
        {
            Connection = Socket = socket;
        }

        // 链表及执行状态只由时间轮线程修改。工作线程完成后通过队列归还节点。
        internal LinkedListNode<TimeIndexColl>? Link;
        internal long ExpireTick;
        internal int PollingIndex = -1;
        internal bool Executing;
        internal int Pending;
        internal volatile bool Cancelled;
        internal long NextHeart;
        internal long NextDisconnect;

        /// <summary>清空连接。</summary>
        public void Clear()
        {
            Socket = null!;
        }
    }
}
