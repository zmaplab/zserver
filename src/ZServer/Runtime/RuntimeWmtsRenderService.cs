using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Infrastructure;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Permission;
using ZMap.Store;
using ZMap.TileGrid;
using ZServer.Rendering;

namespace ZServer.Runtime;

/// <summary>
/// WMTS/XYZ 到 RuntimeSnapshot/RenderService 的瓦片渲染过渡入口。
/// </summary>
/// <remarks>
/// 首版先把矩阵和行列显式传入 RenderRequest；缓存切换仍由旧 WmtsService 保持，
/// 避免在 RuntimeSnapshot 版本和 SnapshotTileCache 版本之间产生错误的生命周期绑定。
/// </remarks>
public sealed class RuntimeWmtsRenderService
{
    private readonly RuntimeSnapshots _snapshots;
    private readonly RenderService _renderService;
    private readonly IPermissionService _permissionService;
    private readonly IGridSetStore _gridSetStore;

    /// <summary>创建 Runtime WMTS 渲染入口。</summary>
    public RuntimeWmtsRenderService(RuntimeSnapshots snapshots, RenderService renderService,
        IPermissionService permissionService, IGridSetStore gridSetStore)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _renderService = renderService ?? throw new ArgumentNullException(nameof(renderService));
        _permissionService = permissionService ?? throw new ArgumentNullException(nameof(permissionService));
        _gridSetStore = gridSetStore ?? throw new ArgumentNullException(nameof(gridSetStore));
    }

    /// <summary>当前 RuntimeSnapshot 是否可用于渲染。</summary>
    public bool IsReady => _snapshots.IsReady;

    /// <summary>
    /// 解析目标、矩阵和行列并调用 RenderService。
    /// </summary>
    public async Task<MapResult> GetTileAsync(string layers, string styles, string format,
        string tileMatrixSet, string tileMatrix, int tileRow, int tileCol, string filter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        if (!ImageFormats.TryNormalize(format, out var mediaType))
        {
            return new MapResult(Stream.Null, "InvalidFormat", "The requested output format is not supported.");
        }

        var gridSet = await _gridSetStore.FindAsync(tileMatrixSet);
        var tile = gridSet?.GetEnvelope(tileMatrix, tileCol, tileRow);
        if (tile == null)
        {
            return new MapResult(Stream.Null, "TileMatrixNotDefined",
                "Could not find the requested tile matrix.");
        }

        using var lease = _snapshots.Acquire();
        var targets = layers.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var styleList = string.IsNullOrEmpty(styles) ? [] : styles.Split(';', StringSplitOptions.None);
        var filterList = string.IsNullOrEmpty(filter) ? [] : filter.Split(';', StringSplitOptions.None);
        var query = new RuntimeLayerQueryService(lease.Snapshot,
            async (kind, resource) => await _permissionService.EnforceAsync(
                "read", resource, PolicyEffect.Allow));
        var selections = new List<RuntimeLayerSelection>();
        for (var index = 0; index < targets.Length; index++)
        {
            var selected = await query.SelectAsync(
                [targets[index]],
                ServiceType.WMTS,
                styleList.ElementAtOrDefault(index),
                filterList.ElementAtOrDefault(index));
            selections.AddRange(selected.Selections);
        }

        if (selections.Count == 0)
        {
            return new MapResult(Stream.Null, "LayerNotDefined", "No authorized layers were selected.");
        }

        var bordered = arguments != null &&
                       arguments.TryGetValue("Bordered", out var borderedValue) &&
                       borderedValue is true;
        var cachePath = string.IsNullOrWhiteSpace(lease.Snapshot.TileCacheVersion)
            ? null
            : Utility.GetWmtsPath(layers, filter, mediaType, tileMatrixSet, tileMatrix, tileRow, tileCol,
                bordered, styles, lease.Snapshot.TileCacheVersion).FullPath;
        if (cachePath != null && File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
        {
            return new MapResult(File.OpenRead(cachePath), null, null, null, mediaType);
        }

        var request = new RenderRequest(
            selections.ToImmutableArray(),
            lease.Snapshot.Version,
            new Viewport
            {
                Tile = new Tile(tileMatrix, tileCol, tileRow),
                Extent = tile.Extent,
                Width = gridSet.TileWidth,
                Height = gridSet.TileHeight,
                Transparent = true,
                Bordered = bordered
            },
            gridSet.SRID,
            new Zoom(tile.ScaleDenominator, ZoomUnits.Scale),
            mediaType,
            true,
            "#FFFFFF",
            1,
            ImmutableDictionary<string, object>.Empty,
            cancellationToken)
        {
            Tile = new TileRenderAddress(tileMatrixSet, tileMatrix, tileRow, tileCol)
        };
        var stream = await _renderService.RenderAsync(request);
        if (cachePath != null)
        {
            try
            {
                await WriteCacheAsync(cachePath, stream, cancellationToken);
            }
            catch
            {
                await stream.DisposeAsync();
                throw;
            }

            stream.Position = 0;
        }

        return new MapResult(stream, null, null, null, mediaType);
    }

    private static async Task WriteCacheAsync(string path, Stream image,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(image);
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                               FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (image.CanSeek)
                {
                    image.Position = 0;
                }

                await image.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
