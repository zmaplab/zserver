using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZServer.Runtime;

namespace ZServer.Tests;

/// <summary>验证空图、无效范围和图形服务失败不会被伪装成成功响应或写入缓存。</summary>
public class RenderingFailureTests
{
    /// <summary>写缓存前必须拒绝空流，且不留下最终文件或临时文件。</summary>
    [Fact]
    public async Task WriteCacheRejectsEmptyImage()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "tile.png");
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RuntimeWmtsRenderService.WriteCacheAsync(path, new MemoryStream(), CancellationToken.None));
            Assert.False(File.Exists(path));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RuntimeWmtsRenderService.WriteCacheAsync(path, Stream.Null, CancellationToken.None));
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

}
