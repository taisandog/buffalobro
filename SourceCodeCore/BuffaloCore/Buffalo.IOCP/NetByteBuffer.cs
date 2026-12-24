using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;

namespace Buffalo.Kernel
{
    /// <summary>
    /// 使用共享数组池的网络内容缓冲，使用完毕后应释放。实例成员不支持并发调用。
    /// </summary>
    public class NetByteBuffer : IEnumerable<byte>, IDisposable
    {
        /// <summary>
        /// 初次租用和缩容时请求的最小容量
        /// </summary>
        private readonly int _initialBufferLength;
        // 数组池可能向上取整，使用实际长度判断是否需要缩容。
        private int _initialRentedBufferLength;
        /// <summary>
        /// 缓冲字节数组
        /// </summary>
        private byte[] _buffer = Array.Empty<byte>();
        private int _bufferVersion;
        // 数组中第一个有效字节的下标。
        private int _headIndex;
        /// <summary>
        /// 有效数据的长度
        /// </summary>
        private int _readableByteCount;
        /// <summary>
        /// 是否已经释放
        /// </summary>
        private bool _disposed;

        /// <summary>创建缓冲区，首次写入时按指定的最小容量租用数组。</summary>
        public NetByteBuffer(int capacity)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(capacity);
            _initialBufferLength = capacity;
        }

        /// <summary>缓冲区内的有效字节数。</summary>
        public int Count 
        {
            get
            {
                return _readableByteCount;
            }
        }
        /// <summary>当前缓冲数组的实际长度。</summary>
        public int Capacity
        {
            get
            {
                return _buffer.Length;
            }
        }
        /// <summary>按相对于缓冲区头部的索引访问字节。</summary>
        public byte this[int index]
        {
            get
            {
                CheckRange(index, 1);
                return _buffer[GetArrayIndex(index)];
            }
            set
            {
                CheckRange(index, 1);
                _buffer[GetArrayIndex(index)] = value;
                _bufferVersion++;
            }
        }

        // 把相对于读头的偏移换算为数组下标。
        private int GetArrayIndex(int offsetFromHead)
        {
            int tailLength = _buffer.Length - _headIndex;
            return offsetFromHead < tailLength ? _headIndex + offsetFromHead : offsetFromHead - tailLength;
        }

        private void CheckRange(int startIndex, int length)
        {
            if (startIndex < 0 || length < 0 || startIndex > _readableByteCount - length)
            {
                throw new IndexOutOfRangeException("数组越界");
            }
        }

        /// <summary>
        /// 复制数组到缓冲尾部。
        /// </summary>
        public void AppendBytes(byte[] array, int sourceIndex, int length)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(array);
            ReadOnlySpan<byte> source = array.AsSpan(sourceIndex, length);
            if (source.IsEmpty)
            {
                return;
            }

            EnsureCapacity(length);
            int writeStartIndex = GetArrayIndex(_readableByteCount);
            int firstLength = Math.Min(length, _buffer.Length - writeStartIndex);
            source.Slice(0, firstLength).CopyTo(_buffer.AsSpan(writeStartIndex));
            if (firstLength != length)
            {
                source.Slice(firstLength).CopyTo(_buffer);
            }
            _readableByteCount += length;
            _bufferVersion++;
        }

        /// <summary>复制当前有效字节到新数组。</summary>
        public byte[] ToByteArray()
        {
            byte[] result = new byte[_readableByteCount];
            ReadBytes(0, result, 0, result.Length);
            return result;
        }

        /// <summary>向缓冲区尾部追加一个字节。</summary>
        public void AppendByte(byte value)
        {
            GetWriteMemory(1).Span[0] = value;
            AdvanceWrite(1);
        }
        /// <summary>
        /// 扩容数组
        /// </summary>
        /// <param name="addCount">增加的容量</param>
        /// <exception cref="InvalidOperationException"></exception>
        private void EnsureCapacity(int addCount)
        {
            long required = (long)_readableByteCount + addCount;
            if (required <= _buffer.Length)
            {
                return;
            }
            if (required > Array.MaxLength)
            {
                throw new InvalidOperationException("环形缓冲区容量超出上限");
            }

            long grown = Math.Max(_initialBufferLength, 2L * _buffer.Length);
            Resize((int)Math.Min(Math.Max(required, grown), Array.MaxLength));
        }
        /// <summary>
        /// 扩容缓冲数组
        /// </summary>
        /// <param name="capacity">新的容量</param>
        private void Resize(int capacity)
        {
            byte[] newBuffer = RentBuffer(capacity);
            CopyBytes(0, newBuffer.AsSpan(0, _readableByteCount));
            ReplaceBuffer(newBuffer);
        }
        /// <summary>
        /// 租用缓冲数组
        /// </summary>
        /// <param name="capacity">容量</param>
        /// <returns></returns>
        private byte[] RentBuffer(int capacity)
        {
            byte[] buffer = capacity == 0 ? Array.Empty<byte>() : ArrayPool<byte>.Shared.Rent(capacity);
            if (capacity == _initialBufferLength)
            {
                _initialRentedBufferLength = buffer.Length;
            }
            return buffer;
        }
        /// <summary>
        /// 覆盖缓冲数组
        /// </summary>
        /// <param name="buffer"></param>
        private void ReplaceBuffer(byte[] buffer)
        {
            byte[] previous = _buffer;
            _buffer = buffer;
            _headIndex = 0;
            _bufferVersion++;
            if (previous != buffer && previous.Length != 0)
            {
                ArrayPool<byte>.Shared.Return(previous);
            }
        }

        /// <summary>
        /// 从缓冲读取指定范围，保留原数据。
        /// </summary>
        public void ReadBytes(int sourceIndex, byte[] destinationArray, int destinationIndex, int length)
        {
            ArgumentNullException.ThrowIfNull(destinationArray);
            CheckRange(sourceIndex, length);
            CopyBytes(sourceIndex, destinationArray.AsSpan(destinationIndex, length));
        }

        internal void ReadBytes(int sourceIndex, Span<byte> destination)
        {
            CheckRange(sourceIndex, destination.Length);
            CopyBytes(sourceIndex, destination);
        }

        private void CopyBytes(int sourceIndex, Span<byte> destination)
        {
            if (destination.IsEmpty)
            {
                return;
            }

            int start = GetArrayIndex(sourceIndex);
            int firstLength = Math.Min(destination.Length, _buffer.Length - start);
            _buffer.AsSpan(start, firstLength).CopyTo(destination);
            if (firstLength != destination.Length)
            {
                _buffer.AsSpan(0, destination.Length - firstLength).CopyTo(destination.Slice(firstLength));
            }
        }

        /// <summary>
        /// 套接字可以一次写满尾部和折返到头部的空闲区。
        /// </summary>
        /// <param name="maxLength"></param>
        /// <param name="wrapped"></param>
        /// <returns></returns>
        internal ArraySegment<byte> GetWriteSegments(int maxLength, out ArraySegment<byte> wrapped)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureCapacity(1);
            // 跳过已有的可读字节，换算出本次开始写入的数组下标。
            int writeStartIndex = GetArrayIndex(_readableByteCount);
            int writableLength = Math.Min(maxLength, _buffer.Length - _readableByteCount);//剩余空间
            int tailLength = Math.Min(writableLength, _buffer.Length - writeStartIndex);//尾部可写空间
            int wrappedLength = writableLength - tailLength;//头部环回写的空间
            wrapped = wrappedLength == 0 ? default : new ArraySegment<byte>(_buffer, 0, wrappedLength);
            return new ArraySegment<byte>(_buffer, writeStartIndex, tailLength);
        }

        /// <summary>
        /// TLS 一次只能接收一段连续的内存。这里先提供可写位置，收完后再用 AdvanceWrite 提交实际字节数。
        /// </summary>
        /// <param name="maxLength"></param>
        /// <returns></returns>
        internal Memory<byte> GetWriteMemory(int maxLength)
        {
            // tail 从当前写入位置开始。空闲区跨过数组尾部时，wrapped 表示从数组下标 0 开始的第二段。
            ArraySegment<byte> tail = GetWriteSegments(maxLength, out ArraySegment<byte> wrapped);

            // 例如尾段只有 4 字节，头段还有 60 字节。头段比尾段大，且要搬的未读字节不超过头段长度时，
            // 才搬一次数据来换取更大的连续写入空间，避免为了几个字节搬动大半个缓冲区。
            if (wrapped.Count > tail.Count && _readableByteCount <= wrapped.Count)
            {
                // 空闲区跨尾回绕时，未读数据在数组中间连续存放。CopyTo 支持源和目标重叠，可以原地挪到下标 0。
                _buffer.AsSpan(_headIndex, _readableByteCount).CopyTo(_buffer);
                _headIndex = 0;
                _bufferVersion++; // 未读数据的位置变了，已有的枚举器需要失效。

                // 未读数据现在从下标 0 开始，写入起始下标正好等于未读字节数。
                int writeStartIndex = _readableByteCount;
                // 上例的两段空闲区已经连在一起，可以连续写入 64 字节。
                return _buffer.AsMemory(writeStartIndex, tail.Count + wrapped.Count);
            }

            // 原样返回从写入位置开始的第一段，下一次接收时再使用剩余空闲区。
            return tail.AsMemory();
        }
        /// <summary>
        /// 通知写入了多少字节
        /// </summary>
        /// <param name="length"></param>
        internal void AdvanceWrite(int length)
        {
            _readableByteCount += length;
            _bufferVersion++;
        }

        /// <summary>移除缓冲区头部的字节，移除全部数据后缩回初始容量。</summary>
        public void RemoveHeadBytes(int length)
        {
            if (length <= 0 || _readableByteCount == 0)
            {
                return;
            }
            if (length >= _readableByteCount)
            {
                Clear();
            }
            else
            {
                _headIndex = GetArrayIndex(length);
                _readableByteCount -= length;
                _bufferVersion++;
            }
        }

        /// <summary>
        /// 清空有效字节并缩回初始容量，归还扩容后的数组。
        /// </summary>
        public void Clear()
        {
            byte[] buffer = _buffer.Length > _initialRentedBufferLength ? RentBuffer(_initialBufferLength) : _buffer;
            _readableByteCount = 0;
            ReplaceBuffer(buffer);
        }

        /// <summary>按缓冲区中的顺序枚举有效字节。</summary>
        public IEnumerator<byte> GetEnumerator()
        {
            return new NetByteBufferIEnumerable(this, _headIndex, _readableByteCount);
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        internal int BufferVersion => _bufferVersion;

        internal byte GetEnumeratorByte(int headIndex, int offset)
        {
            int tailLength = _buffer.Length - headIndex;
            return _buffer[offset < tailLength ? headIndex + offset : offset - tailLength];
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _readableByteCount = 0;
            ReplaceBuffer(Array.Empty<byte>());
        }
    }

    /// <summary>枚举环形缓冲区中的有效字节。</summary>
    public class NetByteBufferIEnumerable : IEnumerator<byte>
    {
        private readonly byte[]? _buffer;
        private readonly NetByteBuffer? _owner;
        private readonly int _bufferVersion;
        private readonly int _headIndex;
        private readonly int _count;
        private int _offset = -1;

        /// <summary>从指定头部位置开始枚举。</summary>
        public NetByteBufferIEnumerable(byte[] buffer, int headIndex, int count)
        {
            _buffer = buffer;
            _headIndex = headIndex;
            _count = count;
        }

        internal NetByteBufferIEnumerable(NetByteBuffer owner, int headIndex, int count)
        {
            _owner = owner;
            _bufferVersion = owner.BufferVersion;
            _headIndex = headIndex;
            _count = count;
        }

        private void CheckVersion()
        {
            if (_owner != null && _owner.BufferVersion != _bufferVersion)
            {
                throw new InvalidOperationException("枚举期间缓冲区已修改");
            }
        }

        /// <summary>当前位置的字节。</summary>
        public byte Current
        {
            get
            {
                if (_offset < 0 || _offset >= _count)
                {
                    throw new InvalidOperationException("枚举器未指向有效字节");
                }
                CheckVersion();
                if (_owner != null)
                {
                    return _owner.GetEnumeratorByte(_headIndex, _offset);
                }
                byte[] buffer = _buffer!;
                int tailLength = buffer.Length - _headIndex;
                return buffer[_offset < tailLength ? _headIndex + _offset : _offset - tailLength];
            }
        }

        object IEnumerator.Current => Current;

        /// <summary>移动到下一个字节。</summary>
        public bool MoveNext()
        {
            CheckVersion();
            if (_offset < _count)
            {
                _offset++;
            }
            return _offset < _count;
        }

        /// <summary>回到第一个字节之前。</summary>
        public void Reset()
        {
            CheckVersion();
            _offset = -1;
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
