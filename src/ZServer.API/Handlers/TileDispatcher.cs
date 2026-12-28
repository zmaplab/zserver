using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Orleans;
using ZMap;
using ZMap.Engine.Runtime;
using ZServer.Caching;
using ZServer.Interfaces.WMTS;
using ZServer.Protocol;
using ZServer.Runtime;

namespace ZServer.API.Handlers;

/// <summary>统一 WMTS 与 XYZ 的瓦片参数规范化、本地缓存快捷检查、Grain 路由、调用和响应写回。</summary>
public sealed class TileDispatcher(
    IClusterClient clusterClient,
    RuntimeWmtsRenderService runtimeWmts,
    IRuntimeSnapshotManager snapshots,
    ITileCache tileCache,
    ILogger<TileDispatcher> logger)
{
    // 能力文档不依赖 Grain 状态；按请求轮转分片，避免所有请求集中在同一个 Grain Key。
    private const int CapabilitiesShardCount = 8;
    private static long _capabilitiesShardSequence;

    /// <summary>分发一次 WMTS/XYZ 瓦片请求并写入 HTTP 响应。</summary>
    /// <param name="httpContext">当前 HTTP 上下文。</param>
    /// <param name="request">强类型瓦片请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    public async Task HandleAsync(HttpContext httpContext, WmtsGetTileRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var format = request.Format;
            if (ImageFormats.TryNormalize(format, out var normalizedFormat))
            {
                format = normalizedFormat;
            }

            var normalized = request with { Format = format };
            var cacheKey = new TileCacheKey(normalized.Layers, normalized.Filter, normalized.Format,
                normalized.TileMatrixSet, normalized.TileMatrix, normalized.TileRow, normalized.TileCol,
                normalized.Bordered, normalized.Styles);
            logger.LogDebug(
                "[{TraceIdentifier}] Request wmts service {TileMatrix} {TileMatrixSet}  {TileCol}  {TileRow}",
                request.TraceIdentifier ?? httpContext.TraceIdentifier, normalized.TileMatrix,
                normalized.TileMatrixSet, normalized.TileCol, normalized.TileRow);

            // API 本地缓存命中可避免 Orleans 调度和响应序列化；内部使用同一快照执行完整授权检查。
            if (runtimeWmts.IsReady)
            {
                using var cached = await runtimeWmts.TryGetCachedTileAsync(normalized, cancellationToken);
                if (cached != null && cached.IsSuccess() && cached.Stream != null)
                {
                    httpContext.Response.ContentType = cached.ContentType ?? format;
                    if (cached.Stream.CanSeek)
                    {
                        httpContext.Response.ContentLength = cached.Stream.Length;
                    }

                    await cached.Stream.CopyToAsync(httpContext.Response.Body, cancellationToken);
                    return;
                }
            }

            var snapshotVersion = snapshots.CurrentVersion;
            var grain = clusterClient.GetGrain<IWMTSGrain>(cacheKey.RoutingKey);
            var result = await grain.GetTileAsync(normalized.Layers, normalized.Styles, normalized.Format,
                normalized.TileMatrixSet, normalized.TileMatrix, normalized.TileRow, normalized.TileCol,
                normalized.Filter, WmtsGrainCompatibility.ToArguments(normalized), cancellationToken);
            if (snapshotVersion.HasValue && result?.Exception == null && result.Body is { Length: > 0 })
            {
                await TryStoreLocalCacheAsync(cacheKey, result.Body, snapshotVersion.Value, cancellationToken);
            }

            await httpContext.WriteZServerResponseAsync(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("[{TraceIdentifier}] 请求已取消", request.TraceIdentifier ?? httpContext.TraceIdentifier);
        }
    }

    /// <summary>将 Grain 成功返回的瓦片写入 API 进程本地缓存，供后续请求直接命中。</summary>
    private async Task TryStoreLocalCacheAsync(TileCacheKey cacheKey, byte[] body, long snapshotVersion,
        CancellationToken cancellationToken)
    {
        try
        {
            if (snapshots.CurrentVersion != snapshotVersion || !snapshots.IsReady)
            {
                return;
            }

            using var lease = snapshots.Acquire();
            if (lease.Snapshot.Version != snapshotVersion)
            {
                return;
            }

            var cacheVersion = tileCache.GetOrCreateVersion(lease.Snapshot);
            if (tileCache.TryOpenRead(cacheKey, cacheVersion, out var existing))
            {
                await existing.DisposeAsync();
                return;
            }

            await using var image = new MemoryStream(body, writable: false);
            await using var saved = await tileCache.SaveAsync(cacheKey, cacheVersion, image, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // 本地缓存写失败不能影响已成功渲染的响应，后续请求仍可回退 Grain 缓存。
            logger.LogDebug("写入 API 本地瓦片缓存失败，异常类型：{ExceptionType}", exception.GetType().Name);
        }
    }

    /// <summary>分发一次 WMTS 能力文档请求并写入 HTTP 响应。</summary>
    /// <param name="httpContext">当前 HTTP 上下文。</param>
    /// <param name="request">强类型能力文档请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    public async Task HandleCapabilitiesAsync(HttpContext httpContext, CapabilitiesRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var shard = (int)((uint)Interlocked.Increment(ref _capabilitiesShardSequence) %
                              CapabilitiesShardCount);
            var grain = clusterClient.GetGrain<IWmtsCapabilitiesGrain>($"capabilities:{shard}");
            var result = await grain.GetCapabilitiesAsync(request.Version, request.Format,
                WmtsGrainCompatibility.ToArguments(request), cancellationToken);
            await httpContext.WriteZServerResponseAsync(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("[{TraceIdentifier}] 请求已取消", httpContext.TraceIdentifier);
        }
    }
}
