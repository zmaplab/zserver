using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZMap.Ogc.Wmts;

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
            var write = WmtsService.WriteCacheAsync(path, input);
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

    private sealed class BlockingStream(bool fail) : Stream
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_read) return 0;
            _read = true;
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
    }
}
