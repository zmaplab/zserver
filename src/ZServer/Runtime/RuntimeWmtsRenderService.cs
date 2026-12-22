using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Permission;
using ZMap.Runtime;
using ZMap.TileGrid;
using ZServer.Rendering;

namespace ZServer.Runtime;

/// <summary>
/// WMTS/XYZ 到 RuntimeSnapshot/RenderService 的瓦片渲染过渡入口。
/// </summary>
public sealed class RuntimeWmtsRenderService
{
    private readonly RuntimeSnapshots _snapshots;
    private readonly RenderService _renderService;
    private readonly IPermissionService _permissionService;
    private readonly ILogger<RuntimeWmtsRenderService> _logger;

    /// <summary>创建 Runtime WMTS 渲染入口。</summary>
    /// <param name="snapshots">运行时快照管理器；不得为 null。</param>
    /// <param name="renderService">图像渲染服务；不得为 null。</param>
    /// <param name="permissionService">请求授权服务；不得为 null。</param>
    /// <param name="logger">用于记录渲染失败的日志器，可为空。</param>
    /// <exception cref="ArgumentNullException">必要依赖为 null。</exception>
    public RuntimeWmtsRenderService(RuntimeSnapshots snapshots, RenderService renderService,
        IPermissionService permissionService, ILogger<RuntimeWmtsRenderService> logger = null)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _renderService = renderService ?? throw new ArgumentNullException(nameof(renderService));
        _permissionService = permissionService ?? throw new ArgumentNullException(nameof(permissionService));
        _logger = logger;
    }

    /// <summary>当前 RuntimeSnapshot 是否可用于渲染。</summary>
    public bool IsReady => _snapshots.IsReady;

    /// <summary>生成 Runtime WMTS 能力文档，按授权和服务白名单过滤目标。</summary>
    public async Task<MapResult> GetCapabilitiesAsync(IDictionary<string, object> arguments,
        CancellationToken cancellationToken = default)
    {
        using var lease = _snapshots.Acquire();
        var grids = await lease.Snapshot.GridSets.GetAllAsync();
        var formats = _renderService.Capabilities.AdvertisedFormats;
        var layers = new List<RuntimeLayer>();
        foreach (var layer in lease.Snapshot.Layers.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (layer.Enabled && layer.IsPublishedFor(ServiceType.WMTS) &&
                RuntimeStyleCompatibility.IsApplicable(layer, layer.DefaultStyleSheet) &&
                layer.SourceInfo.Srid is { } srid &&
                grids.Any(grid => grid.SRID == srid) &&
                await _permissionService.EnforceAsync("read", layer.AuthorizationResourceId, PolicyEffect.Allow))
            {
                layers.Add(layer);
            }
        }
        var groups = new List<RuntimeLayerGroup>();
        foreach (var group in lease.Snapshot.Groups.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!group.Enabled || !group.IsPublishedFor(ServiceType.WMTS) || group.Layers.IsDefaultOrEmpty ||
                lease.Snapshot.Layers.Values.Any(layer => layer.Name == group.RequestName) ||
                !await _permissionService.EnforceAsync("read", group.RequestName, PolicyEffect.Allow))
                continue;
            var srid = group.Layers[0].SourceInfo.Srid;
            if (!srid.HasValue || !grids.Any(grid => grid.SRID == srid) ||
                group.Layers.Any(layer => !layer.Enabled || !layer.IsPublishedFor(ServiceType.WMTS) ||
                    layer.SourceInfo.Srid != srid ||
                    !RuntimeStyleCompatibility.IsApplicable(layer, layer.DefaultStyleSheet)))
                continue;
            var authorized = true;
            foreach (var member in group.Layers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await _permissionService.EnforceAsync("read", member.AuthorizationResourceId, PolicyEffect.Allow))
                    continue;
                authorized = false;
                break;
            }
            if (authorized) groups.Add(group);
        }

        var ns = XNamespace.Get("http://www.opengis.net/wmts/1.0");
        var ows = XNamespace.Get("http://www.opengis.net/ows/1.1");
        var xlink = XNamespace.Get("http://www.w3.org/1999/xlink");
        var serviceUrl = arguments != null && arguments.TryGetValue("ServiceUrl", out var value) &&
                         value is string url && !string.IsNullOrWhiteSpace(url) ? url : "/wmts";
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(ns + "Capabilities",
                new XAttribute(XNamespace.Xmlns + "ows", ows),
                new XAttribute(XNamespace.Xmlns + "xlink", xlink),
                new XAttribute("version", "1.0.0"),
                new XElement(ows + "ServiceIdentification",
                    new XElement(ows + "Title", "ZServer"),
                    new XElement(ows + "ServiceType", "OGC WMTS"),
                    new XElement(ows + "ServiceTypeVersion", "1.0.0")),
                new XElement(ows + "ServiceProvider",
                    new XElement(ows + "ProviderName", "ZServer"),
                    new XElement(ows + "ProviderSite", new XAttribute(xlink + "href", serviceUrl))),
                new XElement(ows + "OperationsMetadata",
                    CreateOperation(ows, xlink, "GetCapabilities", serviceUrl),
                    CreateOperation(ows, xlink, "GetTile", serviceUrl)),
                new XElement(ns + "Contents",
                    layers.Select(layer => CreateWmtsLayer(ns, ows, layer,
                        RuntimeLayerQueryService.AdvertisedLayerName(lease.Snapshot, layer), grids, formats)),
                    groups.Select(group => CreateWmtsGroup(ns, ows, group, grids, formats)),
                    grids.Select(grid => CreateTileMatrixSet(ns, ows, grid)))));
        var bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                                           document.ToString());
        return new MapResult(new MemoryStream(bytes), null, null);
    }

    /// <summary>
    /// 解析目标、矩阵和行列并调用 RenderService。
    /// </summary>
    public async Task<MapResult> GetTileAsync(string layers, string styles, string format,
        string tileMatrixSet, string tileMatrix, int tileRow, int tileCol, string filter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        try
        {
            return await GetTileCoreAsync(layers, styles, format, tileMatrixSet, tileMatrix, tileRow, tileCol,
                filter, arguments, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return RuntimeRenderFailure.Create(exception, _logger);
        }
    }

    // 使用同一快照完成目标授权、缓存查找及渲染；异常由协议入口统一转换。
    private async Task<MapResult> GetTileCoreAsync(string layers, string styles, string format,
        string tileMatrixSet, string tileMatrix, int tileRow, int tileCol, string filter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ImageFormats.TryNormalize(format, out var mediaType) ||
            !_renderService.Capabilities.SupportsFormat(mediaType))
        {
            return new MapResult(Stream.Null, "InvalidFormat", "The requested output format is not supported.");
        }
        var transparent = _renderService.Capabilities.SupportsTransparentBackground(mediaType);
        if (string.IsNullOrWhiteSpace(layers))
            return new MapResult(Stream.Null, "LayerNotDefined", "No layers have been requested.");
        if (string.IsNullOrWhiteSpace(tileMatrixSet))
            return new MapResult(Stream.Null, "InvalidTileMatrixSet", "No tile matrix set requested.");

        using var lease = _snapshots.Acquire();
        var gridSet = await lease.Snapshot.GridSets.FindAsync(tileMatrixSet);
        if (gridSet == null)
            return new MapResult(Stream.Null, "TileMatrixSetNotDefined", "Could not find the requested tile matrix set.");
        if (string.IsNullOrWhiteSpace(tileMatrix) || !gridSet.GridLevels.TryGetValue(tileMatrix, out var matrix))
            return new MapResult(Stream.Null, "TileMatrixNotDefined", "Could not find the requested tile matrix.");
        if (tileRow < 0 || tileCol < 0 || tileRow >= matrix.NumTilesHeight || tileCol >= matrix.NumTilesWidth)
            return new MapResult(Stream.Null, "TileOutOfRange", "Tile row or column is outside the matrix.");
        // WMTS/XYZ 行号从顶部开始；底部起算的内部网格需要转换行号以匹配能力文档。
        var sourceRow = gridSet.YBaseToggle ? matrix.NumTilesHeight - 1 - tileRow : tileRow;
        var tile = gridSet.GetEnvelope(tileMatrix, tileCol, sourceRow);
        if (tile == null)
        {
            return new MapResult(Stream.Null, "TileMatrixNotDefined",
                "Could not find the requested tile matrix.");
        }

        var targets = layers.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var styleList = string.IsNullOrEmpty(styles) ? [] : styles.Split(';', StringSplitOptions.None);
        var filterList = string.IsNullOrEmpty(filter) ? [] : filter.Split(';', StringSplitOptions.None);
        if (styleList.Length > 0 && styleList.Length != targets.Length)
            return new MapResult(Stream.Null, "StyleDefinedError", "Style count does not match layer count.");
        if (filterList.Length > 0 && filterList.Length != targets.Length)
            return new MapResult(Stream.Null, "FilterDefinedError", "Filter count does not match layer count.");
        var query = new RuntimeLayerQueryService(lease.Snapshot,
            async (kind, resource) => await _permissionService.EnforceAsync(
                "read", resource, PolicyEffect.Allow));
        ImmutableArray<RuntimeLayerSelection> selections;
        try
        {
            var requests = targets.Select((target, index) => new RuntimeLayerTarget(target,
                styleList.ElementAtOrDefault(index), filterList.ElementAtOrDefault(index))).ToArray();
            selections = (await query.SelectTargetsAsync(requests, ServiceType.WMTS)).Selections;
        }
        catch (RuntimeSelectionException exception)
        {
            return new MapResult(Stream.Null, exception.Code, exception.Message);
        }

        if (selections.Length == 0)
        {
            return new MapResult(Stream.Null, "LayerNotDefined", "No authorized layers were selected.");
        }
        cancellationToken.ThrowIfCancellationRequested();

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
            selections,
            lease.Snapshot.Version,
            new Viewport
            {
                Tile = new Tile(tileMatrix, tileCol, tileRow),
                Extent = tile.Extent,
                Width = gridSet.TileWidth,
                Height = gridSet.TileHeight,
                Transparent = transparent,
                BackgroundColor = "#FFFFFF",
                Bordered = bordered
            },
            gridSet.SRID,
            new Zoom(tile.ScaleDenominator, ZoomUnits.Scale),
            mediaType,
            transparent,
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
            stream = await CacheImageAsync(cachePath, stream, cancellationToken);
        }

        return new MapResult(stream, null, null, null, mediaType);
    }

    /// <summary>缓存图像并返回可从头读取的响应流，兼容后端返回不可定位的流。</summary>
    /// <param name="path">目标缓存文件路径。</param>
    /// <param name="image">调用方转交所有权的可读图像流。</param>
    /// <param name="cancellationToken">复制及发布操作的取消信号。</param>
    /// <returns>由调用方释放的响应流，位置位于开头。</returns>
    /// <exception cref="OperationCanceledException">复制或发布过程中收到取消信号。</exception>
    /// <exception cref="IOException">图像无法读取或缓存无法写入。</exception>
    internal static async Task<Stream> CacheImageAsync(string path, Stream image, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(image);
        if (!image.CanSeek)
        {
            var buffer = new MemoryStream();
            try
            {
                // 缓存和 HTTP 响应都需要完整图像；不可定位流只能读取一次。
                await using (image)
                    await image.CopyToAsync(buffer, cancellationToken);
                image = buffer;
            }
            catch
            {
                await buffer.DisposeAsync();
                throw;
            }
        }

        try
        {
            await WriteCacheAsync(path, image, cancellationToken);
            image.Position = 0;
            return image;
        }
        catch
        {
            await image.DisposeAsync();
            throw;
        }
    }

    /// <summary>以临时文件原子发布非空瓦片，失败或取消时清理未完成的数据。</summary>
    /// <param name="path">目标缓存文件路径；不得为空。</param>
    /// <param name="image">待写入的图像流；不得为 null 或空。</param>
    /// <param name="cancellationToken">写入及发布操作的取消信号。</param>
    /// <returns>缓存发布完成后的任务。</returns>
    /// <exception cref="ArgumentException">目标路径为空。</exception>
    /// <exception cref="ArgumentNullException">图像流为 null。</exception>
    /// <exception cref="InvalidOperationException">图像流没有内容。</exception>
    /// <exception cref="OperationCanceledException">写入或发布前收到取消信号。</exception>
    /// <exception cref="IOException">缓存文件无法写入或发布。</exception>
    internal static async Task WriteCacheAsync(string path, Stream image,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(image);
        if (ReferenceEquals(image, Stream.Null) || image.CanSeek && image.Length == 0)
            throw new InvalidOperationException("Refusing to cache an empty image.");
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = CreateCacheTemporaryFile(temporary))
            {
                if (image.CanSeek)
                {
                    image.Position = 0;
                }

                await image.CopyToAsync(output, cancellationToken);
                if (output.Length == 0)
                    throw new InvalidOperationException("Refusing to cache an empty image.");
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
            if (!File.Exists(path))
                TryDeleteEmptyCacheDirectory(directory);
        }
    }

    private static FileStream CreateCacheTemporaryFile(string path)
    {
        try
        {
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (DirectoryNotFoundException)
        {
            // 并发失败请求可能刚清理空目录，重建一次后继续创建临时文件。
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
    }

    private static void TryDeleteEmptyCacheDirectory(string directory)
    {
        if (string.IsNullOrEmpty(directory)) return;
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
        catch (IOException)
        {
            // 其它请求可能正在写入该目录。
        }
        catch (UnauthorizedAccessException)
        {
            // 清理失败不能掩盖原始写入或取消异常。
        }
    }

    private static XElement CreateWmtsLayer(XNamespace ns, XNamespace ows, RuntimeLayer layer, string requestName,
        IReadOnlyList<GridSet> grids, IReadOnlyList<string> formats)
    {
        var element = new XElement(ns + "Layer",
            new XElement(ows + "Title", layer.Name),
            new XElement(ows + "Identifier", requestName));
        foreach (var style in layer.AvailableStyles)
        {
            if (!RuntimeStyleCompatibility.IsApplicable(layer, style)) continue;
            element.Add(new XElement(ns + "Style",
                new XAttribute("isDefault", style == layer.DefaultStyleSheet ? "true" : "false"),
                new XElement(ows + "Title", style.Name ?? style.Id),
                new XElement(ows + "Identifier", style.Id)));
        }

        foreach (var format in formats)
        {
            element.Add(new XElement(ns + "Format", format));
        }

        foreach (var grid in grids.Where(x => x.SRID == layer.SourceInfo.Srid))
        {
            element.Add(new XElement(ns + "TileMatrixSetLink",
                new XElement(ns + "TileMatrixSet", grid.Name)));
        }

        return element;
    }

    private static XElement CreateOperation(XNamespace ows, XNamespace xlink, string name, string url) =>
        new(ows + "Operation", new XAttribute("name", name),
            new XElement(ows + "DCP", new XElement(ows + "HTTP",
                new XElement(ows + "Get", new XAttribute(xlink + "href", url)))));

    private static XElement CreateWmtsGroup(XNamespace ns, XNamespace ows, RuntimeLayerGroup group,
        IReadOnlyList<GridSet> grids, IReadOnlyList<string> formats)
    {
        var element = new XElement(ns + "Layer",
            new XElement(ows + "Title", group.Name), new XElement(ows + "Identifier", group.RequestName));
        var styles = group.Layers.SelectMany(layer => layer.AvailableStyles.Where(style =>
                RuntimeStyleCompatibility.IsApplicable(layer, style)))
            .Select(style => style.Id).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal).ToArray();
        for (var index = 0; index < styles.Length; index++)
            element.Add(new XElement(ns + "Style", new XAttribute("isDefault", index == 0 ? "true" : "false"),
                new XElement(ows + "Title", styles[index]), new XElement(ows + "Identifier", styles[index])));
        foreach (var format in formats) element.Add(new XElement(ns + "Format", format));
        foreach (var grid in grids.Where(grid => grid.SRID == group.Layers[0].SourceInfo.Srid))
            element.Add(new XElement(ns + "TileMatrixSetLink", new XElement(ns + "TileMatrixSet", grid.Name)));
        return element;
    }

    private static XElement CreateTileMatrixSet(XNamespace ns, XNamespace ows, GridSet grid)
    {
        var element = new XElement(ns + "TileMatrixSet",
            new XElement(ows + "Identifier", grid.Name),
            new XElement(ows + "SupportedCRS", $"urn:ogc:def:crs:EPSG::{grid.SRID}"));
        foreach (var matrix in grid.GridLevels.Values.OrderBy(x => x.Index))
        {
            element.Add(new XElement(ns + "TileMatrix",
                new XElement(ows + "Identifier", matrix.Name),
                new XElement(ns + "ScaleDenominator", matrix.ScaleDenominator.ToString("R",
                    System.Globalization.CultureInfo.InvariantCulture)),
                new XElement(ns + "TopLeftCorner",
                    $"{grid.Extent.MinX.ToString("R", System.Globalization.CultureInfo.InvariantCulture)} " +
                    $"{grid.Extent.MaxY.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}"),
                new XElement(ns + "TileWidth", grid.TileWidth),
                new XElement(ns + "TileHeight", grid.TileHeight),
                new XElement(ns + "MatrixWidth", matrix.NumTilesWidth),
                new XElement(ns + "MatrixHeight", matrix.NumTilesHeight)));
        }

        return element;
    }
}
