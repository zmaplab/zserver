using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZServer.Runtime;

namespace ZServer.Tests;

public class WmtsCacheAtomicTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadersSeeCompleteFileAndFailuresLeaveNoTemporaryFile(bool fail)
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "tile.png");
            await File.WriteAllTextAsync(path, "old");
            using var input = new BlockingStream(fail);
            var write = RuntimeWmtsRenderService.WriteCacheAsync(path, input, CancellationToken.None);
            await input.Entered.Task;
            Assert.Equal("old", await File.ReadAllTextAsync(path));
            input.Release.SetResult();
            if (fail)
                await Assert.ThrowsAsync<IOException>(() => write);
            else
                await write;
            Assert.Equal(fail ? "old" : "new", await File.ReadAllTextAsync(path));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>不可定位的空图像不会替换已有瓦片，也不会残留临时文件。</summary>
    [Fact]
    public async Task EmptyNonSeekableInputPreservesExistingFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "tile.png");
        try
        {
            await File.WriteAllTextAsync(path, "old");
            using var input = new BlockingStream(false, empty: true);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RuntimeWmtsRenderService.WriteCacheAsync(path, input, CancellationToken.None));
            Assert.Equal("old", await File.ReadAllTextAsync(path));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>不可定位的后端输出可同时写入缓存并作为完整响应返回，失败时释放输入。</summary>
    /// <param name="fail">是否模拟读取失败。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CacheImageReturnsCompleteNonSeekableOutputAndReleasesInput(bool fail)
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "tile.png");
            await File.WriteAllTextAsync(path, "old");
            var input = new BlockingStream(fail);
            var caching = RuntimeWmtsRenderService.CacheImageAsync(path, input, CancellationToken.None);
            await input.Entered.Task;
            input.Release.SetResult();
            if (fail)
            {
                await Assert.ThrowsAsync<IOException>(() => caching);
                Assert.Equal("old", await File.ReadAllTextAsync(path));
            }
            else
            {
                await using var result = await caching;
                using var reader = new StreamReader(result);
                Assert.Equal("new", await reader.ReadToEndAsync());
                Assert.Equal("new", await File.ReadAllTextAsync(path));
            }

            Assert.True(input.Disposed);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class BlockingStream(bool fail, bool empty = false) : Stream
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _read;
        public bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_read) return 0;
            _read = true;
            if (empty) return 0;
            Entered.SetResult();
            await Release.Task;
            if (fail) throw new IOException("Simulated write failure.");
            return Encoding.UTF8.GetBytes("new", buffer.Span);
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) Disposed = true;
            base.Dispose(disposing);
        }
    }
}
