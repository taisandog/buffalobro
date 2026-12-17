using System;
using System.Buffers;
using System.Text;

namespace Buffalo.IOCP.DataProtocol
{
    /// <summary>
    /// 网络数据包基类（支持 Pipeline 零拷贝只读序列与池化内存承载）
    /// </summary>
    public class DataPacketBase : IDisposable
    {
        /// <summary>
        /// 合并标签(用Object.Equals比较相等则合并)
        /// </summary>
        protected object? _mergeTag;

        /// <summary>
        /// 合并标签(用Object.Equals比较相等则合并)
        /// </summary>
        public object? MergeTag
        {
            set { _mergeTag = value; }
            get { return _mergeTag; }
        }

        private bool _isHeart = false;

        /// <summary>
        /// 是否心跳包
        /// </summary>
        public bool IsHeart
        {
            set { _isHeart = value; }
            get { return _isHeart; }
        }

        /// <summary>
        /// 是否验证丢失
        /// </summary>
        public bool IsLost
        {
            protected set;
            get;
        }

        private int _maxResend = 0;

        /// <summary>
        /// 最大重发次数(0为无限重发)
        /// </summary>
        public int MaxResend
        {
            set { _maxResend = value; }
            get { return _maxResend; }
        }

        internal int _resendCount = 0;
        internal long SendTick;

        /// <summary>
        /// 当前重发计数
        /// </summary>
        public int ResendCount
        {
            get { return _resendCount; }
        }

        /// <summary>
        /// 发送时间,用来判断是否重发
        /// </summary>
        public DateTime SendTime
        {
            set;
            get;
        }

        protected INetProtocol? _netProtocol;

        /// <summary>
        /// 协议
        /// </summary>
        public INetProtocol? NetProtocol
        {
            get { return _netProtocol; }
        }

        private bool _isRaw = false;

        /// <summary>
        /// 是否原始发送的数据
        /// </summary>
        public bool IsRaw
        {
            get { return _isRaw; }
            set { _isRaw = value; }
        }

        /// <summary>
        /// 数据包总长度（协议头 + 数据体）
        /// </summary>
        public int Length
        {
            protected set;
            get;
        }

        private byte[]? _data;
        private ReadOnlyMemory<byte> _memory;
        private bool _hasMemory;
        private ReadOnlySequence<byte> _payloadSequence;
        private bool _hasSequence;
        private byte[]? _pooledBuffer;
        private int _pooledLength;
        private bool _zeroCopyAccessed;
        private bool _transientReleased;

        /// <summary>
        /// 校验瞬态零拷贝载荷是否已在回调结束后被回收
        /// </summary>
        private void ThrowIfTransientReleased()
        {
            if (_transientReleased && _data == null && !_hasMemory)
            {
                throw new InvalidOperationException("数据包零拷贝缓冲已在 OnReceiveData 回调结束后回收；如需跨回调异步保留数据包，请在回调内调用 RetainPayload() 或直接访问 Data 属性。");
            }
        }

        /// <summary>
        /// 有效载荷字节长度（零分配读取）
        /// </summary>
        public int PayloadLength
        {
            get
            {
                if (_data != null)
                {
                    return _data.Length;
                }
                if (_pooledBuffer != null)
                {
                    return _pooledLength;
                }
                if (_hasMemory)
                {
                    return _memory.Length;
                }
                if (_hasSequence)
                {
                    return (int)_payloadSequence.Length;
                }
                return 0;
            }
        }

        /// <summary>
        /// 是否包含有效载荷数据
        /// </summary>
        public bool HasPayload
        {
            get { return PayloadLength > 0; }
        }

        /// <summary>
        /// 有效载荷的只读序列视图（在 OnReceiveData 回调内可直接零拷贝读取 Pipeline 缓冲）
        /// </summary>
        public ReadOnlySequence<byte> PayloadSequence
        {
            get
            {
                ThrowIfTransientReleased();
                if (_hasSequence)
                {
                    _zeroCopyAccessed = true;
                    return _payloadSequence;
                }
                if (_pooledBuffer != null)
                {
                    _zeroCopyAccessed = true;
                    return _pooledLength > 0
                        ? new ReadOnlySequence<byte>(_pooledBuffer, 0, _pooledLength)
                        : ReadOnlySequence<byte>.Empty;
                }
                if (_hasMemory)
                {
                    return new ReadOnlySequence<byte>(_memory);
                }
                if (_data != null)
                {
                    return new ReadOnlySequence<byte>(_data);
                }
                return ReadOnlySequence<byte>.Empty;
            }
        }

        /// <summary>
        /// 获取有效载荷的连续只读跨度（单段 Pipeline 数据与池化数据零拷贝；跨段数据自动拷贝到池化内存，无 GC 数组分配）
        /// </summary>
        /// <returns>有效载荷只读跨度</returns>
        public ReadOnlySpan<byte> GetPayloadSpan()
        {
            ThrowIfTransientReleased();
            if (_data != null)
            {
                return _data;
            }
            if (_pooledBuffer != null)
            {
                _zeroCopyAccessed = true;
                return _pooledBuffer.AsSpan(0, _pooledLength);
            }
            if (_hasMemory)
            {
                return _memory.Span;
            }
            if (_hasSequence)
            {
                _zeroCopyAccessed = true;
                if (_payloadSequence.IsEmpty)
                {
                    return ReadOnlySpan<byte>.Empty;
                }
                if (_payloadSequence.IsSingleSegment)
                {
                    return _payloadSequence.FirstSpan;
                }
                int len = (int)_payloadSequence.Length;
                byte[] rented = ArrayPool<byte>.Shared.Rent(len);
                _payloadSequence.CopyTo(rented);
                _pooledBuffer = rented;
                _pooledLength = len;
                _payloadSequence = default;
                _hasSequence = false;
                return rented.AsSpan(0, len);
            }
            return ReadOnlySpan<byte>.Empty;
        }

        /// <summary>
        /// 将有效载荷按指定编码直接解码为字符串（直接从 ReadOnlySequence 解码，零中间 byte[] 分配）
        /// </summary>
        /// <param name="encoding">字符编码，为 null 时默认使用 UTF-8</param>
        /// <returns>解码后的字符串</returns>
        public string GetPayloadString(Encoding? encoding = null)
        {
            Encoding enc = encoding ?? Encoding.UTF8;
            ReadOnlySequence<byte> seq = PayloadSequence;
            if (seq.IsEmpty)
            {
                return string.Empty;
            }
            return enc.GetString(seq);
        }

        /// <summary>
        /// 固化并持有独立的数据体数组（若需在 OnReceiveData 回调结束后跨线程异步保留数据包，可调用此方法或直接访问 Data）
        /// </summary>
        /// <returns>独立分配的字节数组</returns>
        public byte[]? RetainPayload()
        {
            return Data;
        }

        /// <summary>
        /// 数据体（按需延迟物化，仅在访问时从 Pipeline 缓冲拷贝一次；若仅使用 GetPayloadSpan/PayloadSequence/GetPayloadString 则完全零拷贝）
        /// </summary>
        public byte[]? Data
        {
            set
            {
                ReturnPooledBuffer();
                _data = value;
                _memory = default;
                _hasMemory = false;
                _payloadSequence = default;
                _hasSequence = false;
                _transientReleased = false;
            }
            get
            {
                ThrowIfTransientReleased();
                if (_data != null)
                {
                    return _data;
                }
                if (_pooledBuffer != null)
                {
                    byte[] copy = _pooledLength > 0
                        ? _pooledBuffer.AsSpan(0, _pooledLength).ToArray()
                        : Array.Empty<byte>();
                    ReturnPooledBuffer();
                    _data = copy;
                    return _data;
                }
                if (_hasMemory)
                {
                    _data = _memory.IsEmpty ? Array.Empty<byte>() : _memory.ToArray();
                    _memory = default;
                    _hasMemory = false;
                    return _data;
                }
                if (_hasSequence)
                {
                    _data = _payloadSequence.IsEmpty ? Array.Empty<byte>() : _payloadSequence.ToArray();
                    _payloadSequence = default;
                    _hasSequence = false;
                    return _data;
                }
                return null;
            }
        }

        /// <summary>
        /// 设置只读内存载荷（发送零拷贝切片用）
        /// </summary>
        /// <param name="memory">只读内存块</param>
        protected void SetMemoryPayload(ReadOnlyMemory<byte> memory)
        {
            ReturnPooledBuffer();
            _data = null;
            _payloadSequence = default;
            _hasSequence = false;
            _zeroCopyAccessed = false;
            _transientReleased = false;
            _memory = memory;
            _hasMemory = true;
        }

        /// <summary>
        /// 设置 Pipeline 只读序列载荷（接收回调内零拷贝视图）
        /// </summary>
        /// <param name="sequence">Pipeline 只读序列切片</param>
        internal void SetSequencePayload(in ReadOnlySequence<byte> sequence)
        {
            ReturnPooledBuffer();
            _data = null;
            _memory = default;
            _hasMemory = false;
            _zeroCopyAccessed = false;
            _transientReleased = false;
            _payloadSequence = sequence;
            _hasSequence = true;
        }

        /// <summary>
        /// 设置由 ArrayPool 租借的池化载荷缓冲区（所有权移交给当前数据包，回调结束或物化后自动归还内存池）
        /// </summary>
        /// <param name="pooledBuffer">从 ArrayPool.Shared 租借的数组</param>
        /// <param name="length">有效数据长度</param>
        internal void SetPooledPayload(byte[]? pooledBuffer, int length)
        {
            ReturnPooledBuffer();
            _data = null;
            _memory = default;
            _hasMemory = false;
            _payloadSequence = default;
            _hasSequence = false;
            _zeroCopyAccessed = false;
            _transientReleased = false;
            if (pooledBuffer != null)
            {
                _pooledBuffer = pooledBuffer;
                _pooledLength = length;
            }
            else
            {
                _data = Array.Empty<byte>();
            }
        }

        /// <summary>
        /// 结束接收回调生命周期：
        /// 1. 若回调已通过 GetPayloadSpan/PayloadSequence/GetPayloadString 零拷贝消费了数据，则直接解绑并归还池化内存（零分配）；
        /// 2. 若回调未调用零拷贝读取也未访问 Data（例如旧业务直接将整个 DataPacketBase 放入后台异步队列），且 autoRetainUnconsumed 为 true，则自动固化载荷防止跨线程静默丢数据。
        /// </summary>
        /// <param name="autoRetainUnconsumed">对未在回调内消费的瞬态包是否自动固化 Data</param>
        internal void CompleteReceiveCallback(bool autoRetainUnconsumed = true)
        {
            bool hasTransient = _hasSequence || _pooledBuffer != null;
            if (!hasTransient)
            {
                return;
            }

            if (_data == null && !_zeroCopyAccessed && autoRetainUnconsumed)
            {
                _ = this.Data;
                return;
            }

            _payloadSequence = default;
            _hasSequence = false;
            ReturnPooledBuffer();
            if (_data == null && !_hasMemory)
            {
                _transientReleased = true;
            }
        }

        /// <summary>
        /// 强制释放瞬态 Pipeline 序列引用与池化缓冲区（供 Dispose 调用）
        /// </summary>
        internal void ReleaseTransientPayload()
        {
            _payloadSequence = default;
            _hasSequence = false;
            ReturnPooledBuffer();
            _transientReleased = false;
        }

        /// <summary>
        /// 将内部持有的池化数组归还到 ArrayPool.Shared
        /// </summary>
        private void ReturnPooledBuffer()
        {
            byte[]? pooled = _pooledBuffer;
            _pooledBuffer = null;
            _pooledLength = 0;
            if (pooled != null)
            {
                ArrayPool<byte>.Shared.Return(pooled);
            }
        }

        private string? _packetId;

        /// <summary>
        /// 数据包编号
        /// </summary>
        public virtual string? PacketID
        {
            set { _packetId = value; }
            get { return _packetId; }
        }

        /// <summary>
        /// 释放数据包持有的引用与池化缓冲
        /// </summary>
        public virtual void Dispose()
        {
            ReleaseTransientPayload();
            _mergeTag = null;
            _data = null;
            _memory = default;
            _hasMemory = false;
        }
    }
}
