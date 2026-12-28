using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ZMap.Ogc.Wms;
using ZServer.API.Execution;
using ZServer.Interfaces;
using ZServer.Protocol;

namespace ZServer.API.Handlers;

/// <summary>处理 WMS HTTP 参数转换和响应写回，执行路径由应用层执行端口决定。</summary>
public sealed class WmsRequestHandler(IMapRequestExecutor executor, ILogger<WmsRequestHandler> logger)
{
    private const string WmsCapabilitiesContentType = "application/vnd.ogc.wms_xml";

    /// <summary>执行一次 WMS 请求并写入 HTTP 响应。</summary>
    /// <param name="httpContext">当前 HTTP 上下文。</param>
    /// <param name="request">HTTP 参数绑定对象。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    public async Task HandleAsync(HttpContext httpContext, WmsHttpRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var is130 = WmsVersion.Is130(request.Version);
            var requestSrs = is130 ? request.Crs ?? request.Srs : request.Srs ?? request.Crs;
            var requestX = is130 && request.I.HasValue ? request.I.Value : request.X;
            var requestY = is130 && request.J.HasValue ? request.J.Value : request.Y;
            var operation = request.Request?.Trim();
            if (string.Equals(operation, "GetMap", StringComparison.OrdinalIgnoreCase))
            {
                await HandleGetMapAsync(httpContext, new WmsGetMapRequest
                {
                    Layers = request.Layers,
                    Styles = request.Styles,
                    Srs = requestSrs,
                    BoundingBox = request.BoundingBox,
                    Width = request.Width,
                    Height = request.Height,
                    Format = request.Format,
                    Transparent = request.Transparent,
                    BackgroundColor = request.BackgroundColor,
                    Time = request.Time,
                    FormatOptions = request.FormatOptions,
                    Filter = request.Filter,
                    Bordered = request.Bordered,
                    Buffer = request.Buffer,
                    ScaleDenominator = request.ScaleDenominator,
                    Version = request.Version,
                    TraceIdentifier = httpContext.TraceIdentifier
                }, cancellationToken);
            }
            else if (string.Equals(operation, "GetFeatureInfo", StringComparison.OrdinalIgnoreCase))
            {
                await HandleGetFeatureInfoAsync(httpContext, new WmsFeatureInfoRequest
                {
                    Layers = request.Layers,
                    Srs = requestSrs,
                    BoundingBox = request.BoundingBox,
                    Width = request.Width,
                    Height = request.Height,
                    InfoFormat = request.InfoFormat,
                    FeatureCount = request.FeatureCount,
                    X = requestX,
                    Y = requestY,
                    Styles = request.Styles,
                    Filter = request.Filter,
                    Version = request.Version,
                    TraceIdentifier = httpContext.TraceIdentifier
                }, cancellationToken);
            }
            else if (string.Equals(operation, "GetCapabilities", StringComparison.OrdinalIgnoreCase))
            {
                await HandleGetCapabilitiesAsync(httpContext, new CapabilitiesRequest
                {
                    Version = string.IsNullOrWhiteSpace(request.Version)
                        ? WmsVersion.V111
                        : request.Version.Trim(),
                    Format = request.Format,
                    ServiceUrl = BuildServiceUrl(httpContext),
                    TraceIdentifier = httpContext.TraceIdentifier
                }, cancellationToken);
            }
            else
            {
                httpContext.Response.StatusCode = 404;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("[{TraceIdentifier}] 请求已取消", httpContext.TraceIdentifier);
        }
    }

    private async Task HandleGetMapAsync(HttpContext httpContext, WmsGetMapRequest request,
        CancellationToken cancellationToken)
    {
        using var result = await executor.GetMapAsync(request, cancellationToken);
        await WriteResultAsync(httpContext, result, request.Format, cancellationToken);
    }

    private async Task HandleGetFeatureInfoAsync(HttpContext httpContext, WmsFeatureInfoRequest request,
        CancellationToken cancellationToken)
    {
        using var result = await executor.GetFeatureInfoAsync(request, cancellationToken);
        await WriteResultAsync(httpContext, result, "application/json", cancellationToken);
    }

    private async Task HandleGetCapabilitiesAsync(HttpContext httpContext, CapabilitiesRequest request,
        CancellationToken cancellationToken)
    {
        using var result = await executor.GetCapabilitiesAsync(request, cancellationToken);
        await WriteResultAsync(httpContext, result, WmsCapabilitiesContentType, cancellationToken);
    }

    private static async Task WriteResultAsync(HttpContext httpContext, MapRequestResult result,
        string defaultContentType, CancellationToken cancellationToken)
    {
        if (!result.IsSuccess)
        {
            await httpContext.WriteZServerResponseAsync(ZServerResponseFactory.Failed(
                result.ErrorMessage, result.ErrorCode, result.ErrorLocator));
            return;
        }

        if (result.JsonContent != null)
        {
            await httpContext.WriteAsync(result.JsonContent);
            return;
        }

        var stream = result.Stream ?? Stream.Null;
        httpContext.Response.ContentType = result.ContentType ?? defaultContentType;
        if (stream.CanSeek)
        {
            httpContext.Response.ContentLength = stream.Length;
        }

        await stream.CopyToAsync(httpContext.Response.Body, cancellationToken);
    }

    private static string BuildServiceUrl(HttpContext httpContext)
    {
        return $"{httpContext.Request.Scheme}://{httpContext.Request.Host}{httpContext.Request.Path}";
    }
}
