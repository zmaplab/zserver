using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Orleans;
using ZMap;
using ZMap.Infrastructure;
using ZServer.Interfaces.WMTS;

namespace ZServer.API.Controllers;

/// <summary>
/// WMS 服务
/// </summary>
/// <param name="clusterClient"></param>
/// <param name="logger"></param>
[ApiController]
[Route("[controller]")]
[Authorize(Policy = "default")]
// ReSharper disable once InconsistentNaming
public class WMTSController(
    IClusterClient clusterClient,
    ILogger<WMTSController> logger
)
    : ControllerBase
{
    /// <summary>
    /// 
    /// 支持将多个 layer 合并成一个图层
    /// workspace1:layer1,workspace2:layer2
    /// 缓存路径： workspace1.layer1_workspace2.layer2
    /// </summary>
    /// <param name="layers">需渲染的图层名称列表（用逗号分隔，名称需与服务元数据一致）</param>
    /// <param name="style">图层渲染样式名称列表（用逗号分隔，与 LAYERS 顺序对应，默认用默认样式）</param>
    /// <param name="tileMatrix"></param>
    /// <param name="tileRow"></param>
    /// <param name="tileCol"></param>
    /// <param name="format"></param>
    /// <param name="tileMatrixSet"></param>
    /// <param name="filter"></param>
    /// <param name="bordered"></param>
    /// <param name="request">WMTS 操作名称；默认 GetTile，支持 GetCapabilities。</param>
    /// <param name="version">WMTS 版本；首版输出 1.0.0 能力文档。</param>
    /// <returns></returns>
    [HttpGet]
    public async Task GetAsync([FromQuery(Name = "layer"), StringLength(100)] string layers,
        [StringLength(255)] string style,
        [StringLength(100)] string tileMatrix,
        [StringLength(100)] string format = "image/png",
        [StringLength(50)] string tileMatrixSet = "EPSG:4326",
        [FromQuery(Name = "Z_FILTER"), StringLength(2048)]
        string filter = null, bool bordered = false,
        [FromQuery(Name = "request"), StringLength(30)] string request = "GetTile",
        [FromQuery(Name = "VERSION"), StringLength(20)] string version = "1.0.0",
        int? tileRow = null, int? tileCol = null)
    {
        var callerIdentity = await CallerContext.CaptureAsync(HttpContext);
        using var caller = CallerContext.Begin(callerIdentity);
        var cancellationToken = HttpContext.RequestAborted;
        try
        {
            if (string.Equals(request?.Trim(), "GetCapabilities", StringComparison.OrdinalIgnoreCase))
            {
                // 首版只生成 WMTS 1.0.0 能力文档；缺失或空版本仍按 1.0.0 处理，
                // 不把客户端版本字符串原样交给文档生成器。
                version = string.IsNullOrWhiteSpace(version) ? "1.0.0" : version.Trim();
                var capabilitiesGrain = clusterClient.GetGrain<IWMTSGrain>("capabilities");
                var capabilities = await capabilitiesGrain.GetCapabilitiesAsync(version, format,
                    new Dictionary<string, object>
                    {
                        { Defaults.TraceIdentifier, HttpContext.TraceIdentifier },
                        { "ServiceUrl", $"{Request.Scheme}://{Request.Host}{Request.Path}" }
                    }, cancellationToken);
                await HttpContext.WriteZServerResponseAsync(capabilities);
                return;
            }

            if (string.IsNullOrWhiteSpace(layers) || string.IsNullOrWhiteSpace(tileMatrix) ||
                string.IsNullOrWhiteSpace(tileMatrixSet) || !tileRow.HasValue || !tileCol.HasValue)
            {
                HttpContext.Response.StatusCode = 400;
                return;
            }

            var row = tileRow.Value;
            var col = tileCol.Value;
            // 别名（png8/jpg/mode=8bit）先规范化，使同一个瓦片落到同一个 grain 和缓存路径。
            if (ImageFormats.TryNormalize(format, out var normalizedFormat))
            {
                format = normalizedFormat;
            }

            var tuple = Utility.GetWmtsPath(layers, filter, format, tileMatrixSet, tileMatrix, row, col,
                bordered, style);

            logger.LogDebug(
                "[{TraceIdentifier}] Request wmts service {TileMatrix} {TileMatrixSet}  {TileCol}  {TileRow}",
                HttpContext.TraceIdentifier, tileMatrix, tileMatrixSet, col, row);

            // 同一个 Grid 使用同一个对象进行管理， 保证缓存文件在同一个 Silo 目录下
            var grain = clusterClient.GetGrain<IWMTSGrain>(tuple.IntervalPath);

            var result =
                await grain.GetTileAsync(layers, style, format, tileMatrixSet, tileMatrix, row, col,
                    filter,
                    new Dictionary<string, object>
                    {
                        { Defaults.TraceIdentifier, HttpContext.TraceIdentifier },
                        { "Bordered", bordered }
                    }, cancellationToken);

            await HttpContext.WriteZServerResponseAsync(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("[{TraceIdentifier}] 请求已取消", HttpContext.TraceIdentifier);
        }
    }
}
