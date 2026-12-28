using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ZMap.Source;
using ZMap.Source.ShapeFile;

namespace ZServer.Tests;

/// <summary>通过真实 ShapeFile 预加载验证直接读取原文件及异常路径的资源生命周期。</summary>
public class PreloadServiceLifetimeTests
{
    /// <summary>预加载完成、读取失败和取消时直接使用原文件，且不会删除原始数据文件。</summary>
    /// <param name="mode">成功、实际文件读取失败或取消的测试场景。</param>
    /// <returns>异步验证任务。</returns>
    [Theory]
    [InlineData("success")]
    [InlineData("failure")]
    [InlineData("cancel")]
    public async Task PreloadUsesOriginalFileAndReleasesReadResourcesOnEveryExit(string mode)
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-preload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "source.shp");
            foreach (var extension in new[] { ".shp", ".shx", ".dbf", ".prj" })
            {
                File.Copy(Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings" + extension),
                    Path.ChangeExtension(path, extension));
            }
            var service = new PreloadService(new ShapeFilePreloader(), NullLogger<PreloadService>.Instance);
            using var cancellation = new CancellationTokenSource();
            string snapshotFile = null;
            void Observe(IVectorReader reader)
            {
                var source = typeof(ShapeFileSourceProvider).GetNestedType("ShapeFileVectorReader", BindingFlags.NonPublic)!
                    .GetField("_source", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(reader)!;
                var state = typeof(ShapeFileSource).GetField("_snapshot", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(source)!;
                snapshotFile = (string)state.GetType().GetField("File")!.GetValue(state)!;
                Assert.Equal(Path.GetFullPath(path), snapshotFile);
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
            Assert.Equal(Path.GetFullPath(path), snapshotFile);
            Assert.True(File.Exists(snapshotFile));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
