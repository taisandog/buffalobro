using System;
using System.Buffers;

namespace Buffalo.IOCP.DataProtocol
{
    /// <summary>
    /// 基于 ArrayPool 的高性能池化字节缓冲写入器，用于分片报文组装等场景，避免中间数组分配
    /// </summary>
    public sealed class PooledByteBufferWriter : IBufferWriter<byte>, IDisposable
    {
        private const int DefaultInitialBufferSize = 4096;
        private const int MaxBufferLength = 0x7FFFFFC7;

        private byte[]? _rentedBuffer;
        private int _index;

        /// <summary>
        /// 构建池化字节缓冲写入器
        /// </summary>
        /// <param name="initialCapacity">初始容量提示（延迟到首次写入时才向内存池租借）</param>
        public PooledByteBufferWriter(int initialCapacity = DefaultInitialBufferSize)
        {
            _rentedBuffer = null;
            _index = 0;
        }

        /// <summary>
        /// 已写入的字节数
        /// </summary>
        public int WrittenCount
        {
            get { return _index; }
        }

        /// <summary>
        /// 已写入数据的只读内存视图
        /// </summary>
        public ReadOnlyMemory<byte> WrittenMemory
        {
            get
            {
                byte[]? buffer = _rentedBuffer;
                if (buffer == null || _index <= 0)
                {
                    return ReadOnlyMemory<byte>.Empty;
                }
                return new ReadOnlyMemory<byte>(buffer, 0, _index);
            }
        }

        /// <summary>
        /// 已写入数据的只读跨度视图
        /// </summary>
        public ReadOnlySpan<byte> WrittenSpan
        {
            get
            {
                byte[]? buffer = _rentedBuffer;
                if (buffer == null || _index <= 0)
                {
                    return ReadOnlySpan<byte>.Empty;
                }
                return new ReadOnlySpan<byte>(buffer, 0, _index);
            }
        }

        /// <summary>
        /// 推进已写入字节数
        /// </summary>
        /// <param name="count">本次写入字节数</param>
        public void Advance(int count)
        {
            if (count < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            if (_rentedBuffer == null || _index > _rentedBuffer.Length - count)
            {
                throw new InvalidOperationException("Advance 超出当前租借缓冲区容量");
            }
            _index += count;
        }

        /// <summary>
        /// 获取可写 Memory
        /// </summary>
        /// <param name="sizeHint">所需最小字节数提示</param>
        /// <returns>可写内存块</returns>
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            CheckAndResizeBuffer(sizeHint);
            return _rentedBuffer.AsMemory(_index);
        }

        /// <summary>
        /// 获取可写 Span
        /// </summary>
        /// <param name="sizeHint">所需最小字节数提示</param>
        /// <returns>可写字节跨度</returns>
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            CheckAndResizeBuffer(sizeHint);
            return _rentedBuffer.AsSpan(_index);
        }

        /// <summary>
        /// 拆离底层租借数组的所有权（调用方负责最终归还 ArrayPool.Shared），同时重置当前写入器为空状态
        /// </summary>
        /// <param name="length">有效数据长度</param>
        /// <returns>来自 ArrayPool.Shared 的底层数组；若为空则返回 null</returns>
        internal byte[]? DetachBuffer(out int length)
        {
            byte[]? buffer = _rentedBuffer;
            length = _index;
            _rentedBuffer = null;
            _index = 0;
            return buffer;
        }

        /// <summary>
        /// 重置写入位置以复用数组，容量超过保留上限时归还数组。
        /// </summary>
        internal void Reset(int maxRetainedCapacity)
        {
            if (_rentedBuffer?.Length > maxRetainedCapacity)
            {
                Clear();
            }
            else
            {
                _index = 0;
            }
        }

        /// <summary>
        /// 清空已写内容并将底层缓冲区归还到 ArrayPool
        /// </summary>
        public void Clear()
        {
            byte[]? buffer = _rentedBuffer;
            _rentedBuffer = null;
            _index = 0;
            if (buffer != null)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>
        /// 检查容量并在不足时从 ArrayPool 扩容
        /// </summary>
        /// <param name="sizeHint">所需最小可写空间</param>
        private void CheckAndResizeBuffer(int sizeHint)
        {
            if (sizeHint < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sizeHint));
            }
            if (sizeHint == 0)
            {
                sizeHint = 256;
            }

            if (_rentedBuffer == null)
            {
                int rentSize = sizeHint > DefaultInitialBufferSize ? sizeHint : DefaultInitialBufferSize;
                _rentedBuffer = ArrayPool<byte>.Shared.Rent(rentSize);
                return;
            }

            int availableSpace = _rentedBuffer.Length - _index;
            if (sizeHint <= availableSpace)
            {
                return;
            }

            int currentLength = _rentedBuffer.Length;
            int growBy = sizeHint > currentLength ? sizeHint : currentLength;
            long newSizeLong = (long)currentLength + growBy;
            if (newSizeLong > MaxBufferLength)
            {
                long required = (long)_index + sizeHint;
                if (required > MaxBufferLength)
                {
                    throw new OutOfMemoryException("缓冲区容量超出最大限制");
                }
                newSizeLong = MaxBufferLength;
            }

            byte[] newBuffer = ArrayPool<byte>.Shared.Rent((int)newSizeLong);
            if (_index > 0)
            {
                Buffer.BlockCopy(_rentedBuffer, 0, newBuffer, 0, _index);
            }
            ArrayPool<byte>.Shared.Return(_rentedBuffer);
            _rentedBuffer = newBuffer;
        }

        /// <summary>
        /// 释放并归还租借的内存池数组
        /// </summary>
        public void Dispose()
        {
            Clear();
        }
    }
}
