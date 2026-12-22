using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.ShapeFile;
using ZMap.TileGrid;

namespace ZServer;

public class PreloadService(ILogger<PreloadService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        return Task.Run(async () =>
        {
            if (string.Equals(Environment.GetEnvironmentVariable("PREHEAT"), "true",
                    StringComparison.InvariantCultureIgnoreCase)
                ||
                string.Equals(Environment.GetEnvironmentVariable("PRE_LOAD_SHP"), "true",
                    StringComparison.InvariantCultureIgnoreCase))
            {
                await LoadAllShapes(cancellationToken);
                logger.LogInformation("预加载矢量文件成功");
            }
        }, cancellationToken);
    }

    private async Task LoadAllShapes(CancellationToken cancellationToken)
    {
        await LoadDirectory(Path.Combine(AppContext.BaseDirectory, "shapes"), cancellationToken);
    }

    private async Task LoadDirectory(string directory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory))
        {
            return;
        }

        var directories = Directory.GetDirectories(directory);
        if (directories.Length > 0)
        {
            foreach (var directory1 in directories)
            {
                await LoadDirectory(directory1, cancellationToken);
            }
        }

        var files = Directory.GetFiles(directory).Where(x => x.EndsWith(".shp"));
        foreach (var file in files)
        {
            await LoadShapeAsync(file, cancellationToken);
        }
    }

    /// <summary>预加载一个 ShapeFile，并在完成、失败或取消时释放其私有快照和映射。</summary>
    /// <param name="path">待加载的 ShapeFile 路径。</param>
    /// <param name="cancellationToken">预加载的取消信号。</param>
    /// <param name="afterLoad">内部测试观察资源生命周期时使用的可选回调。</param>
    /// <returns>预加载任务。</returns>
    /// <exception cref="OperationCanceledException">预加载被取消。</exception>
    /// <exception cref="IOException">ShapeFile 或其配套文件无法读取。</exception>
    internal async Task LoadShapeAsync(string path, CancellationToken cancellationToken,
        Action<IVectorReader> afterLoad = null)
    {
        logger.LogInformation("开始加载矢量文件: {Path}", path);
        cancellationToken.ThrowIfCancellationRequested();
        using var provider = new ShapeFileSourceProvider();
        var definition = new FileSourceDefinition { Id = "preload", Name = "preload", Uri = path, Format = "shapefile" };
        var context = SourceOpenContext.ForFiles();
        var info = await provider.DiscoverAsync(definition, context, cancellationToken);
        await using var reader = (IVectorReader)await provider.OpenAsync(definition, info, context, cancellationToken);
        afterLoad?.Invoke(reader);
        cancellationToken.ThrowIfCancellationRequested();

        var request = new VectorReadRequest(GridSetFactory.GeographicWorld.ToModelExtent(),
            null, ImmutableArray<string>.Empty, null, null, null);
        await foreach (var feature in reader.QueryAsync(request, cancellationToken))
        {
            feature?.Dispose();
        }

        logger.LogInformation("加载矢量文件 {Path} 成功", path);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
