using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Model;
using ZMap.TileGrid;

namespace ZMap.Source.ShapeFile;

/// <summary>
/// 使用 ShapeFile Provider 读取文件以预热文件快照和空间索引。
/// </summary>
public sealed class ShapeFilePreloader : IVectorFilePreloader
{
    /// <inheritdoc />
    public async Task PreloadAsync(string path, CancellationToken cancellationToken,
        Action<IVectorReader> afterLoad = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var provider = new ShapeFileSourceProvider();
        var definition = new FileSourceDefinition
        {
            Id = "preload", Name = "preload", Uri = path, Format = "shapefile"
        };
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
    }
}
