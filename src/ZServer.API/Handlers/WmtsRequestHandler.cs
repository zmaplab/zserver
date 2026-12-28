using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using ZServer.Protocol;

namespace ZServer.API.Handlers;

/// <summary>处理 WMTS 能力文档与瓦片请求。</summary>
public sealed class WmtsRequestHandler(TileDispatcher tileDispatcher)
{
    /// <summary>执行一次 WMTS 请求并写入 HTTP 响应。</summary>
    /// <param name="httpContext">当前 HTTP 上下文。</param>
    /// <param name="request">HTTP 参数绑定对象。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    public async Task HandleAsync(HttpContext httpContext, WmtsHttpRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(request);
        if (string.Equals(request.Request?.Trim(), "GetCapabilities", StringComparison.OrdinalIgnoreCase))
        {
            var capabilities = new CapabilitiesRequest
            {
                Version = string.IsNullOrWhiteSpace(request.Version) ? "1.0.0" : request.Version.Trim(),
                Format = request.Format,
                ServiceUrl = $"{httpContext.Request.Scheme}://{httpContext.Request.Host}{httpContext.Request.Path}",
                TraceIdentifier = httpContext.TraceIdentifier
            };
            await tileDispatcher.HandleCapabilitiesAsync(httpContext, capabilities, cancellationToken);
            return;
        }

        if (string.IsNullOrWhiteSpace(request.Layers) || string.IsNullOrWhiteSpace(request.TileMatrix) ||
            string.IsNullOrWhiteSpace(request.TileMatrixSet) || !request.TileRow.HasValue ||
            !request.TileCol.HasValue)
        {
            httpContext.Response.StatusCode = 400;
            return;
        }

        var tile = new WmtsGetTileRequest
        {
            Layers = request.Layers,
            Styles = request.Styles,
            Format = request.Format,
            TileMatrixSet = request.TileMatrixSet,
            TileMatrix = request.TileMatrix,
            TileRow = request.TileRow.Value,
            TileCol = request.TileCol.Value,
            Filter = request.Filter,
            Bordered = request.Bordered,
            TraceIdentifier = httpContext.TraceIdentifier
        };
        await tileDispatcher.HandleAsync(httpContext, tile, cancellationToken);
    }
}
