using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ZMap;
using ZMap.Engine.Capabilities;
using ZMap.Engine.Rendering;
using ZMap.Engine.Runtime;
using ZMap.Ogc;
using ZMap.Permission;
using ZMap.TileGrid;
using ZServer.Caching;
using ZServer.Protocol;

namespace ZServer.Runtime;

/// <summary>
/// WMTS/XYZ 到 RuntimeSnapshot/RenderService 的瓦片渲染过渡入口。
/// </summary>
public sealed class RuntimeWmtsRenderService
{
    private readonly RenderService _renderService;
    private readonly RuntimeRenderPreparation _preparation;
    private readonly RuntimePermissionQuery _permissionQuery;
    private readonly RuntimeLayerSelectionExecutor _selectionExecutor;
    private readonly ITileCache _tileCache;

    /// <summary>创建 Runtime WMTS 渲染入口。</summary>
    /// <param name="snapshots">运行时快照管理器；不得为 null。</param>
    /// <param name="renderService">图像渲染服务；不得为 null。</param>
    /// <param name="permissionService">请求授权服务；不得为 null。</param>
    /// <param name="logger">用于记录渲染失败的日志器，可为空。</param>
    /// <param name="tileCache">可选的服务器侧瓦片缓存；未注入时不使用缓存。</param>
    /// <exception cref="ArgumentNullException">必要依赖为 null。</exception>
    public RuntimeWmtsRenderService(IRuntimeSnapshotManager snapshots, RenderService renderService,
        IPermissionService permissionService, ILogger<RuntimeWmtsRenderService> logger = null,
        ITileCache tileCache = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        _renderService = renderService ?? throw new ArgumentNullException(nameof(renderService));
        ArgumentNullException.ThrowIfNull(permissionService);
        _preparation = new RuntimeRenderPreparation(snapshots, renderService, logger);
        _permissionQuery = new RuntimePermissionQuery(permissionService);
        _selectionExecutor = new RuntimeLayerSelectionExecutor(_permissionQuery);
        _tileCache = tileCache;
    }

    /// <summary>当前 RuntimeSnapshot 是否可用于渲染。</summary>
    public bool IsReady => _preparation.IsReady;

    /// <summary>生成 Runtime WMTS 能力文档，按授权和服务白名单过滤目标。</summary>
    /// <param name="arguments">兼容 Orleans 调用的扩展参数。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>能力文档或协议错误。</returns>
    public Task<MapResult> GetCapabilitiesAsync(IDictionary<string, object> arguments,
        CancellationToken cancellationToken = default)
    {
        return GetCapabilitiesAsync(WmtsGrainCompatibility.ToCapabilitiesRequest("1.0.0", null, arguments),
            cancellationToken);
    }

    /// <summary>生成 Runtime WMTS 能力文档，按授权和服务白名单过滤目标。</summary>
    /// <param name="request">强类型能力文档请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>能力文档或协议错误。</returns>
    public async Task<MapResult> GetCapabilitiesAsync(CapabilitiesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var lease = _preparation.AcquireSnapshot();
        var grids = lease.Snapshot.GetGridSets();
        var formats = _renderService.Capabilities.AdvertisedFormats;
        var query = _permissionQuery.Create(lease.Snapshot);
        var published = await query.GetPublishedTargetsAsync(ServiceType.WMTS,
            srid => grids.Any(grid => grid.Srid == srid), cancellationToken);
        var serviceUrl = !string.IsNullOrWhiteSpace(request.ServiceUrl) ? request.ServiceUrl : "/wmts";
        var bytes = WmtsCapabilitiesBuilder.Build(lease.Snapshot, published.Layers, published.Groups,
            formats, serviceUrl);
        return new MapResult(new MemoryStream(bytes), null, null);
    }

    /// <summary>
    /// 解析目标、矩阵和行列并调用 RenderService。
    /// </summary>
    public Task<MapResult> GetTileAsync(string layers, string styles, string format,
        string tileMatrixSet, string tileMatrix, int tileRow, int tileCol, string filter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        return GetTileAsync(WmtsGrainCompatibility.ToRequest(layers, styles, format, tileMatrixSet,
            tileMatrix, tileRow, tileCol, filter, arguments), cancellationToken);
    }

    /// <summary>解析强类型瓦片请求、矩阵和行列并调用 <see cref="RenderService"/>。</summary>
    /// <param name="request">强类型瓦片请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>瓦片流或协议错误。</returns>
    public async Task<MapResult> GetTileAsync(WmtsGetTileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await _preparation.ExecuteAsync(token => GetTileCoreAsync(request, token), cancellationToken);
    }

    /// <summary>
    /// 尝试在当前 API 进程中直接命中当前快照的版本化瓦片缓存。
    /// 返回 null 表示未命中、快照未就绪或请求需交由 Grain 处理；命中前执行与 Grain 路径相同的
    /// 格式校验、矩阵范围检查、目标选择与授权检查，确保不会绕过“授权先于缓存”。
    /// </summary>
    /// <param name="request">强类型瓦片请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>命中时的瓦片流；否则返回 null。</returns>
    public async Task<MapResult> TryGetCachedTileAsync(WmtsGetTileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsReady || _tileCache == null)
        {
            return null;
        }

        try
        {
            return await GetCachedTileCoreAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 本地快捷路径的校验、授权或缓存异常全部回退 Grain，保持协议错误和诊断语义一致。
            return null;
        }
    }

    private async Task<MapResult> GetCachedTileCoreAsync(WmtsGetTileRequest request,
        CancellationToken cancellationToken)
    {
        var (prepared, error) = await PrepareTileAsync(request, cancellationToken);
        if (error != null || prepared == null)
        {
            return null;
        }

        try
        {
            var cacheVersion = _tileCache.GetOrCreateVersion(prepared.Lease.Snapshot);
            if (!_tileCache.TryOpenRead(prepared.CacheKey, cacheVersion, out var cachedStream))
            {
                return null;
            }

            return new MapResult(cachedStream, null, null, null, prepared.MediaType);
        }
        finally
        {
            prepared.Lease.Dispose();
        }
    }

    // 使用同一快照完成格式/矩阵校验、目标授权、缓存查找及渲染；异常由协议入口统一转换。
    private async Task<MapResult> GetTileCoreAsync(WmtsGetTileRequest request,
        CancellationToken cancellationToken)
    {
        var (prepared, error) = await PrepareTileAsync(request, cancellationToken);
        if (error != null)
        {
            return error;
        }

        try
        {
            var snapshot = prepared.Lease.Snapshot;
            var cacheVersion = _tileCache?.GetOrCreateVersion(snapshot);
            if (cacheVersion != null && _tileCache.TryOpenRead(prepared.CacheKey, cacheVersion, out var cachedStream))
            {
                return new MapResult(cachedStream, null, null, null, prepared.MediaType);
            }

            var renderRequest = _preparation.CreateRenderRequest(
                snapshot,
                prepared.Selections,
                new Viewport
                {
                    Extent = prepared.Tile.Extent,
                    Width = prepared.GridSet.TileWidth,
                    Height = prepared.GridSet.TileHeight,
                    Bordered = prepared.Bordered
                },
                prepared.GridSet.Srid,
                new Zoom(prepared.Tile.ScaleDenominator, ZoomUnits.Scale),
                prepared.MediaType,
                prepared.Transparent,
                "#FFFFFF",
                cancellationToken);
            var stream = await _renderService.RenderAsync(renderRequest);
            if (cacheVersion != null)
            {
                stream = await _tileCache.SaveAsync(prepared.CacheKey, cacheVersion, stream, cancellationToken);
            }

            return new MapResult(stream, null, null, null, prepared.MediaType);
        }
        finally
        {
            prepared.Lease.Dispose();
        }
    }

    private async Task<(PreparedTile Prepared, MapResult Error)> PrepareTileAsync(WmtsGetTileRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatError = _preparation.ResolveFormat(request.Format, false, out var mediaType);
        if (formatError != null)
        {
            return (null, formatError);
        }

        var transparent = _preparation.SupportsTransparentBackground(mediaType);
        if (string.IsNullOrWhiteSpace(request.Layers))
        {
            return (null, new MapResult(Stream.Null, "LayerNotDefined", "No layers have been requested."));
        }

        if (string.IsNullOrWhiteSpace(request.TileMatrixSet))
        {
            return (null, new MapResult(Stream.Null, "InvalidTileMatrixSet", "No tile matrix set requested."));
        }

        var lease = _preparation.AcquireSnapshot();
        var transferred = false;
        try
        {
            if (!lease.Snapshot.TryGetGridSet(request.TileMatrixSet, out var gridSet))
            {
                return (null, new MapResult(Stream.Null, "TileMatrixSetNotDefined",
                    "Could not find the requested tile matrix set."));
            }

            if (string.IsNullOrWhiteSpace(request.TileMatrix) ||
                !gridSet.TryGetMatrix(request.TileMatrix, out var matrix))
            {
                return (null, new MapResult(Stream.Null, "TileMatrixNotDefined",
                    "Could not find the requested tile matrix."));
            }

            if (request.TileRow < 0 || request.TileCol < 0 ||
                request.TileRow >= matrix.NumTilesHeight || request.TileCol >= matrix.NumTilesWidth)
            {
                return (null, new MapResult(Stream.Null, "TileOutOfRange",
                    "Tile row or column is outside the matrix."));
            }

            // WMTS/XYZ 行号从顶部开始；底部起算的内部网格需要转换行号以匹配能力文档。
            var sourceRow = gridSet.YBaseToggle ? matrix.NumTilesHeight - 1 - request.TileRow : request.TileRow;
            var tile = gridSet.GetEnvelope(request.TileMatrix, request.TileCol, sourceRow);
            if (tile == null)
            {
                return (null, new MapResult(Stream.Null, "TileMatrixNotDefined",
                    "Could not find the requested tile matrix."));
            }

            var targets = request.Layers.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var styleList = string.IsNullOrEmpty(request.Styles) ? [] : request.Styles.Split(';');
            var filterList = string.IsNullOrEmpty(request.Filter) ? [] : request.Filter.Split(';');
            if (styleList.Length > 0 && styleList.Length != targets.Length)
            {
                return (null, new MapResult(Stream.Null, "StyleDefinedError",
                    "Style count does not match layer count."));
            }

            if (filterList.Length > 0 && filterList.Length != targets.Length)
            {
                return (null, new MapResult(Stream.Null, "FilterDefinedError",
                    "Filter count does not match layer count."));
            }

            var selected = await _selectionExecutor.ExecuteAsync(lease.Snapshot, targets, styleList, filterList,
                ServiceType.WMTS, requireSelections: true, cancellationToken: cancellationToken);
            if (!selected.IsSuccess)
            {
                return (null, selected.ToErrorResult());
            }

            var cacheKey = new TileCacheKey(request.Layers, request.Filter, mediaType, request.TileMatrixSet,
                request.TileMatrix, request.TileRow, request.TileCol, request.Bordered, request.Styles);
            transferred = true;
            return (new PreparedTile(lease, mediaType, transparent, cacheKey, selected.Selections, gridSet, tile,
                request.Bordered), null);
        }
        finally
        {
            if (!transferred)
            {
                lease.Dispose();
            }
        }
    }

    private sealed record PreparedTile(
        RuntimeSnapshotLease Lease,
        string MediaType,
        bool Transparent,
        TileCacheKey CacheKey,
        System.Collections.Immutable.ImmutableArray<RuntimeLayerSelection> Selections,
        RuntimeGridSet GridSet,
        TileEnvelope Tile,
        bool Bordered);
}
