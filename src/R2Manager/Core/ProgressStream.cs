using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CloudStore.Core;

/// <summary>
/// 包一层流，在读取时累计字节数用于进度上报。
///
/// 注意：必须保持可定位（CanSeek / Seek / Position 全部透传）。
/// AWS SDK 会先顺序读一遍载荷算 payload SHA256，再回退到 0 真正发送；
/// 一旦这里报 CanSeek=false，SDK 就无法计算哈希，会退化成分块流式签名
/// （x-amz-content-sha256: STREAMING-AWS4-HMAC-SHA256-PAYLOAD），
/// 而 Cloudflare R2 不实现该签名，所有 PUT / UploadPart 都会被直接拒绝。
/// </summary>
internal sealed class ProgressStream : Stream
{
    private readonly Stream _inner;
    private readonly Action<long> _onRead;
    private long _count;

    /// <summary>读到的最高位置，用来判断「是不是在重读同一段」。</summary>
    private long _highWater;

    public ProgressStream(Stream inner, Action<long> onRead)
    {
        _inner = inner;
        _onRead = onRead;
    }

    /// <summary>已上报的字节数（= 载荷推进到的最高位置）。</summary>
    public long TotalRead => Interlocked.Read(ref _count);

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => _inner.CanWrite;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush() => _inner.Flush();

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = _inner.Read(buffer, offset, count);

        if (read > 0)
        {
            Report(read);
        }

        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        return ReadCoreAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        return ReadCoreAsync(buffer, cancellationToken);
    }

    private async ValueTask<int> ReadCoreAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

        if (read > 0)
        {
            Report(read);
        }

        return read;
    }

    /// <summary>
    /// 上报读到的字节。
    /// <para>
    /// 可定位的流按「位置最高水位」算，而不是按每次读取的增量累加：
    /// SDK 有可能先把载荷整段读一遍算哈希，再 Seek 回 0 正式发送。
    /// 按增量累加的话，同一段字节会被上报两次，界面上进度直接冲到 200%。
    /// 改用最高水位后，单遍读取的结果完全不变，重读时也不会重复计数。
    /// </para>
    /// </summary>
    private void Report(int read)
    {
        if (_inner.CanSeek)
        {
            long position = _inner.Position;

            if (position <= _highWater)
            {
                // 回退重读同一段，不重复计入。
                return;
            }

            long delta = position - _highWater;
            _highWater = position;

            Interlocked.Add(ref _count, delta);
            _onRead(delta);
            return;
        }

        // 不可定位的流拿不到位置，只能按这次实际读到的字节数累加。
        // 以前固定上报 1 字节，进度会慢到几乎不动。
        Interlocked.Add(ref _count, read);
        _onRead(read);
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
