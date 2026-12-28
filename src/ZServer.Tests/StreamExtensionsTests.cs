using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZMap.Extensions;

namespace ZServer.Tests;

/// <summary>验证流读取辅助方法兼容可定位与流式输出。</summary>
public class StreamExtensionsTests
{
    /// <summary>不可定位流按顺序读取到结束，不访问 Length。</summary>
    [Fact]
    public async Task ToArrayReadsNonSeekableStream()
    {
        var bytes = await new NonSeekableReadStream(Encoding.UTF8.GetBytes("streamed"))
            .ToArrayAsync(CancellationToken.None);
        Assert.Equal("streamed", Encoding.UTF8.GetString(bytes));
    }

    /// <summary>可定位流仍按当前位置读取剩余内容。</summary>
    [Fact]
    public async Task ToArrayReadsSeekableStream()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("seekable"));
        var bytes = await stream.ToArrayAsync(CancellationToken.None);
        Assert.Equal("seekable", Encoding.UTF8.GetString(bytes));
    }

    private sealed class NonSeekableReadStream : Stream
    {
        private readonly MemoryStream _inner;

        public NonSeekableReadStream(byte[] bytes) => _inner = new MemoryStream(bytes);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new System.NotSupportedException();
        public override long Position
        {
            get => throw new System.NotSupportedException();
            set => throw new System.NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new System.NotSupportedException();
        public override void SetLength(long value) => throw new System.NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new System.NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
