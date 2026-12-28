using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ZServer.API.Handlers;

namespace ZServer.API.Controllers;

/// <summary>WMS 服务入口，负责 HTTP 参数绑定和调用协议处理器。</summary>
[ApiController]
[Route("[controller]")]
[Authorize(Policy = "default")]
// ReSharper disable once InconsistentNaming
public class WMSController(WmsRequestHandler handler) : ControllerBase
{
    /// <summary>执行 WMS GetCapabilities、GetMap 或 GetFeatureInfo 请求。</summary>
    [HttpGet]
    public async Task GetAsync(
        [StringLength(25), Required] string request,
        [StringLength(255)] string layers = null,
        [StringLength(255)] string styles = null,
        [StringLength(15)] string srs = null,
        [FromQuery(Name = "CRS"), StringLength(15)] string crs = null,
        [StringLength(100)] string bbox = null,
        int width = 0,
        int height = 0,
        [StringLength(100)] string format = null,
        bool transparent = false,
        [StringLength(25)] string bgColor = null,
        int time = 0,
        [FromQuery(Name = "Z_FILTER"), StringLength(2048)] string filter = null,
        [FromQuery(Name = "FORMAT_OPTIONS"), StringLength(100)] string formatOptions = null,
        [StringLength(255)] string exceptions = null,
        [FromQuery(Name = "INFO_FORMAT"), StringLength(100)] string infoFormat = null,
        float x = 0,
        float y = 0,
        int featureCount = 1,
        int buffer = 0,
        bool bordered = false,
        [FromQuery(Name = "SD")] string sd = null,
        [FromQuery(Name = "VERSION")] string version = "1.1.1",
        [FromQuery(Name = "I")] float? i = null,
        [FromQuery(Name = "J")] float? j = null)
    {
        var callerIdentity = await CallerContext.CaptureAsync(HttpContext);
        using var caller = CallerContext.Begin(callerIdentity);
        var httpRequest = new WmsHttpRequest
        {
            Request = request,
            Layers = layers,
            Styles = styles,
            Srs = srs,
            Crs = crs,
            BoundingBox = bbox,
            Width = width,
            Height = height,
            Format = format,
            Transparent = transparent,
            BackgroundColor = bgColor,
            Time = time,
            Filter = filter,
            FormatOptions = formatOptions,
            Exceptions = exceptions,
            InfoFormat = infoFormat,
            X = x,
            Y = y,
            FeatureCount = featureCount,
            Buffer = buffer,
            Bordered = bordered,
            ScaleDenominator = sd,
            Version = version,
            I = i,
            J = j
        };
        await handler.HandleAsync(HttpContext, httpRequest, HttpContext.RequestAborted);
    }
}
