using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ZMap.Infrastructure;
using ZMap.Source;
using ZMap.Source.ShapeFile;

namespace ZServer.Tests;

/// <summary>通过真实 ShapeFile 预加载验证私有文件和映射的释放。</summary>
public class PreloadServiceLifetimeTests
{
    /// <summary>预加载完成、读取失败和取消时均释放候选 ShapeFile 的私有文件。</summary>
    /// <param name="mode">成功、实际文件读取失败或取消的测试场景。</param>
    /// <returns>异步验证任务。</returns>
    [Theory]
    [InlineData("success")]
    [InlineData("failure")]
    [InlineData("cancel")]
    public async Task PreloadReleasesSnapshotOnEveryExit(string mode)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings.shp");
        var service = new PreloadService(NullLogger<PreloadService>.Instance);
        using var cancellation = new CancellationTokenSource();
        string snapshotFile = null;
        void Observe(IVectorReader reader)
        {
            var source = typeof(ShapeFileSourceProvider).GetNestedType("ShapeFileVectorReader", BindingFlags.NonPublic)!
                .GetField("_source", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(reader)!;
            var state = typeof(ShapeFileSource).GetField("_snapshot", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(source)!;
            snapshotFile = ((SnapshotFileSet)state.GetType().GetField("Files")!.GetValue(state)!).File;
            Assert.True(File.Exists(snapshotFile));
            if (mode == "failure")
                File.Delete(Path.ChangeExtension(snapshotFile, ".dbf"));
            else if (mode == "cancel")
                cancellation.Cancel();
        }

        if (mode == "failure")
            await Assert.ThrowsAnyAsync<IOException>(() => service.LoadShapeAsync(path, cancellation.Token, Observe));
        else if (mode == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.LoadShapeAsync(path, cancellation.Token, Observe));
        else
            await service.LoadShapeAsync(path, cancellation.Token, Observe);
        Assert.NotNull(snapshotFile);
        Assert.False(File.Exists(snapshotFile));
    }
}
