using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ZServer.API.Handlers;

namespace ZServer.API.Controllers;

/// <summary>WMTS 服务入口，负责 HTTP 参数绑定和调用协议处理器。</summary>
[ApiController]
[Route("[controller]")]
[Authorize(Policy = "default")]
// ReSharper disable once InconsistentNaming
public class WMTSController(WmtsRequestHandler handler) : ControllerBase
{
    /// <summary>执行 WMTS GetCapabilities 或 GetTile 请求。</summary>
    [HttpGet]
    public async Task GetAsync(
        [FromQuery(Name = "layer"), StringLength(100)] string layers,
        [StringLength(255)] string style,
        [StringLength(100)] string tileMatrix,
        [StringLength(100)] string format = "image/png",
        [StringLength(50)] string tileMatrixSet = "EPSG:4326",
        [FromQuery(Name = "Z_FILTER"), StringLength(2048)] string filter = null,
        bool bordered = false,
        [FromQuery(Name = "request"), StringLength(30)] string request = "GetTile",
        [FromQuery(Name = "VERSION"), StringLength(20)] string version = "1.0.0",
        int? tileRow = null,
        int? tileCol = null)
    {
        var callerIdentity = await CallerContext.CaptureAsync(HttpContext);
        using var caller = CallerContext.Begin(callerIdentity);
        var httpRequest = new WmtsHttpRequest
        {
            Request = request,
            Layers = layers,
            Styles = style,
            TileMatrix = tileMatrix,
            Format = format,
            TileMatrixSet = tileMatrixSet,
            Filter = filter,
            Bordered = bordered,
            Version = version,
            TileRow = tileRow,
            TileCol = tileCol
        };
        await handler.HandleAsync(HttpContext, httpRequest, HttpContext.RequestAborted);
    }
}
