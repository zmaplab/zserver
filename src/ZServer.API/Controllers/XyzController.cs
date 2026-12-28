using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ZServer.API.Handlers;
using ZServer.Protocol;

namespace ZServer.API.Controllers;

/// <summary>XYZ 瓦片服务入口，将路径参数转换为 WMTS 瓦片请求。</summary>
[ApiController]
[Route("[controller]")]
[Authorize(Policy = "default")]
[Microsoft.AspNetCore.Components.Route("[controller]")]
public class XyzController(TileDispatcher tileDispatcher) : ControllerBase
{
    /// <summary>按 XYZ 行列号和级别请求瓦片。</summary>
    /// <param name="layers">图层目标。</param>
    /// <param name="x">瓦片列号。</param>
    /// <param name="y">瓦片行号。</param>
    /// <param name="z">瓦片矩阵和级别。</param>
    /// <param name="filter">请求过滤。</param>
    /// <param name="format">输出格式。</param>
    /// <param name="tileMatrixSet">坐标系编号，默认 3857。</param>
    /// <param name="style">样式列表。</param>
    /// <param name="bordered">是否绘制边框。</param>
    [HttpGet("{layers}")]
    public async Task GetAsync([FromRoute, Required, StringLength(100)] string layers,
        [FromQuery] int x, [FromQuery] int y, [FromQuery, StringLength(100)] string z,
        [FromQuery(Name = "Z_FILTER"), StringLength(2048)]
        string filter = null,
        [StringLength(20)] string format = "image/png", [StringLength(12)] string tileMatrixSet = "3857",
        [StringLength(255)] string style = null, bool bordered = false)
    {
        var callerIdentity = await CallerContext.CaptureAsync(HttpContext);
        using var caller = CallerContext.Begin(callerIdentity);
        // XYZ 是瓦片请求的另一种参数表达方式，统一转换为 WMTS 瓦片请求。
        var request = new WmtsGetTileRequest
        {
            Layers = layers,
            Styles = style,
            Format = format,
            TileMatrixSet = $"EPSG:{tileMatrixSet}",
            TileMatrix = z,
            TileRow = y,
            TileCol = x,
            Filter = filter,
            Bordered = bordered,
            TraceIdentifier = HttpContext.TraceIdentifier
        };
        await tileDispatcher.HandleAsync(HttpContext, request, HttpContext.RequestAborted);
    }
}
