using System.Collections.Generic;
using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Orleans;
using ZMap;
using ZMap.Extensions;
using ZMap.Ogc;
using ZMap.Ogc.Wms;
using ZServer.Interfaces;
using ZServer.Interfaces.WMS;
using ZServer.Runtime;

namespace ZServer.API.Controllers;

/// <summary>
/// WMTS 服务
/// </summary>
/// <param name="clusterClient"></param>
/// <param name="options"></param>
/// <param name="snapshots">配置版本管理器，用于本地请求固定版本。</param>
/// <param name="services">用于创建 WMS 服务的依赖容器。</param>
/// <param name="logger">取消与诊断日志。</param>
[ApiController]
[Route("[controller]")]
[Authorize(Policy = "default")]
// ReSharper disable once InconsistentNaming
public class WMSController(
    IClusterClient clusterClient,
    IOptions<ServerOptions> options,
    ConfigurationSnapshots snapshots,
    IServiceProvider services,
    ILogger<WMSController> logger) : ControllerBase
{
    // private static readonly Random Rnd = new();

    /// <summary>
    /// WMS 服务接口
    /// </summary>
    /// <param name="request"></param>
    /// <param name="layers">图层名称, 支持两种方式
    /// 1. 资源组图层: resourceGroup:layer
    /// 2. 直接访问图层: layer
    /// 通过 , 号分隔可以同时请求多个图层 resourceGroup1:layer1,resourceGroup1:layer2
    /// </param>
    /// <param name="styles">图层渲染样式名称列表（用逗号分隔，与 LAYERS 顺序对应，默认用默认样式）</param>
    /// <param name="srs">前端空间参考系统, EPSG:900913</param>
    /// <param name="bbox">地图地理范围（minX,minY,maxX,maxY）: 123.3984375,27.7734375,126.9140625,31.2890625</param>
    /// <param name="width">输出地图图像的宽度</param>
    /// <param name="height">输出地图图像的高度</param>
    /// <param name="format">输出图像格式，一般使用 PNG</param>
    /// <param name="transparent"></param>
    /// <param name="bgColor">图片背景色</param>
    /// <param name="time">请求的时间搓</param>
    /// <param name="filter">Z_FILTER，编写 SQL 后面的 WHERE 限制条件</param>
    /// <param name="formatOptions">格式化参数，参考 WMS 标准</param>
    /// <param name="featureCount"></param>
    /// <param name="exceptions">异常格式：XML 或者 JSON</param>
    /// <param name="infoFormat">GetFeatureInfo 响应格式；省略时使用服务默认 JSON。</param>
    /// <param name="x"></param>
    /// <param name="y"></param>
    /// <param name="buffer"></param>
    /// <param name="bordered"></param>
    /// <param name="sd">可选的视图比例尺分母；无效时使用请求范围中心计算。</param>
    /// <param name="version">请求的 WMS 版本；首版输出 1.1.1 兼容能力文档。</param>
    [HttpGet]
    public async Task GetAsync(
        [StringLength(25), Required] string request,
        // GetCapabilities 只要求 REQUEST；其余参数必须可省略，不能因为缺少 GetMap/GetFeatureInfo
        // 专用参数而在模型绑定阶段返回 400。
        [StringLength(255)] string layers = null,
        [StringLength(255)] string styles = null,
        [StringLength(15)] string srs = null,
        [StringLength(100)] string bbox = null,
        int width = 0,
        int height = 0,
        [StringLength(100)] string format = null,
        bool transparent = false,
        [StringLength(25)] string bgColor = null,
        int time = 0,
        [FromQuery(Name = "Z_FILTER"), StringLength(2048)]
        string filter = null,
        [FromQuery(Name = "FORMAT_OPTIONS"), StringLength(100)]
        string formatOptions = null,
        [StringLength(255)] string exceptions = null,
        [FromQuery(Name = "INFO_FORMAT"), StringLength(100)]
        string infoFormat = null,
        float x = 0, float y = 0, int featureCount = 1, int buffer = 0, bool bordered = false,
        [FromQuery(Name = "SD")] string sd = null, [FromQuery(Name = "VERSION")] string version = "1.1.1")
    {
        var callerIdentity = await CallerContext.CaptureAsync(HttpContext);
        using var caller = CallerContext.Begin(callerIdentity);
        var cancellationToken = HttpContext.RequestAborted;
        // var layerList = layers.Split(',', StringSplitOptions.RemoveEmptyEntries);
        // foreach (var layer in layerList)
        // {
        //     var permission = await permissionService.EnforceAsync("read", layer, PolicyEffect.Allow);
        //     if (permission)
        //     {
        //         continue;
        //     }
        //
        //     HttpContext.Response.StatusCode = 403;
        //     return;
        // }

        try
        {
            switch (request?.Trim().ToUpperInvariant())
            {
            case "GETMAP":
            {
                if (options.Value.WmsCluster)
                {
                    // comments by lewis at 20230923
                    // 还是应该使用集群模式， 不然无法分布式分担渲染、查询开销， 要依赖外部负载组件
                    var grain = clusterClient.GetGrain<IWMSGrain>(0);
                    var response =
                        await grain.GetMapAsync(layers, styles, srs, bbox, width, height, format,
                            transparent, bgColor, time,
                            formatOptions, filter,
                            new Dictionary<string, object>
                            {
                                { Defaults.TraceIdentifier, HttpContext.TraceIdentifier },
                                { "Bordered", bordered },
                                { "Buffer", buffer },
                                { "SD", sd }
                            }, cancellationToken);
                    await HttpContext.WriteZServerResponseAsync(response);
                }
                else
                {
                    var runtimeWms = services.GetService<RuntimeWmsRenderService>();
                    MapResult result;
                    if (options.Value.UseRuntimeWms && runtimeWms?.IsReady == true)
                    {
                        result = await runtimeWms.GetMapAsync(layers, styles, srs, bbox, width, height, format,
                            transparent, bgColor, filter, new Dictionary<string, object>
                            {
                                { Defaults.TraceIdentifier, HttpContext.TraceIdentifier },
                                { "Bordered", bordered },
                                { "Buffer", buffer },
                                { "SD", sd }
                            }, cancellationToken);
                    }
                    else
                    {
                        using var lease = snapshots.Acquire();
                        var wmsService = ActivatorUtilities.CreateInstance<WmsService>(services, lease.LayerQuery);
                        result = await wmsService.GetMapAsync(layers, styles, srs, bbox, width, height, format,
                            transparent, bgColor, time,
                            formatOptions, filter, new Dictionary<string, object>
                            {
                                { Defaults.TraceIdentifier, HttpContext.TraceIdentifier },
                                { "Bordered", bordered },
                                { "Buffer", buffer },
                                { "SD", sd }
                            }, cancellationToken);
                    }
                    if (!result.IsSuccess())
                    {
                        var response = ZServerResponseFactory.Failed(result.Message, result.Code, result.Locator);
                        await HttpContext.WriteZServerResponseAsync(response);
                        break;
                    }

                    await using var stream = result.Stream;
                    // var bytes = result.Stream.ToArray();
                    // response = ZServerResponseFactory.Ok(bytes, format);
                    HttpContext.Response.ContentType = result.ContentType ?? format;
                    HttpContext.Response.ContentLength = stream.Length;
                    await stream.CopyToAsync(HttpContext.Response.Body, cancellationToken);
                }

                break;
            }
            case "GETFEATUREINFO":
            {
                if (options.Value.WmsCluster)
                {
                    var friend = clusterClient.GetGrain<IWMSGrain>(0);
                    var result =
                        await friend.GetFeatureInfoAsync(layers, srs, bbox, width, height, infoFormat, featureCount, x, y,
                            new Dictionary<string, object>
                            {
                                { Defaults.TraceIdentifier, HttpContext.TraceIdentifier }
                            }, styles, filter, cancellationToken);
                    if (result.Exception == null && result.Body is not { Length: > 0 })
                    {
                        result = ZServerResponseFactory.Failed(
                            "The feature info request could not be completed.", "InternalError");
                    }

                    await HttpContext.WriteZServerResponseAsync(result);
                }
                else
                {
                    var runtimeFeatureInfo = services.GetService<RuntimeWmsFeatureInfoService>();
                    GetFeatureInfoResult result;
                    if (options.Value.UseRuntimeWms && runtimeFeatureInfo?.IsReady == true)
                    {
                        result = await runtimeFeatureInfo.GetFeatureInfoAsync(layers, srs, bbox, width, height,
                            infoFormat, featureCount, x, y, styles, filter, cancellationToken);
                    }
                    else
                    {
                        using var lease = snapshots.Acquire();
                        var wmsService = ActivatorUtilities.CreateInstance<WmsService>(services, lease.LayerQuery);
                        result = await wmsService.GetFeatureInfoAsync(layers, srs, bbox, width, height,
                            infoFormat, featureCount, x, y,
                            new Dictionary<string, object>
                            {
                                { Defaults.TraceIdentifier, HttpContext.TraceIdentifier }
                            }, styles, filter, cancellationToken);
                    }

                    if (!string.IsNullOrEmpty(result.Code) || result.Features == null)
                    {
                        var response = ZServerResponseFactory.Failed(
                            string.IsNullOrEmpty(result.Code)
                                ? "The feature info request could not be completed."
                                : result.Message,
                            string.IsNullOrEmpty(result.Code) ? "InternalError" : result.Code);
                        await HttpContext.WriteZServerResponseAsync(response);
                        break;
                    }

                    await HttpContext.WriteAsync(result.Features);
                }

                break;
            }
            case "GETCAPABILITIES":
            {
                // 首版固定生成 WMS 1.1.1 文档；缺失或空版本仍按 1.1.1 处理。
                version = string.IsNullOrWhiteSpace(version) ? "1.1.1" : version.Trim();
                if (options.Value.WmsCluster)
                {
                    var grain = clusterClient.GetGrain<IWMSGrain>(0);
                    var result = await grain.GetCapabilitiesAsync(version, format, new Dictionary<string, object>
                    {
                        { Defaults.TraceIdentifier, HttpContext.TraceIdentifier },
                        { "ServiceUrl", $"{Request.Scheme}://{Request.Host}{Request.Path}" }
                    }, cancellationToken);
                    await HttpContext.WriteZServerResponseAsync(result);
                }
                else
                {
                    var runtimeWms = services.GetService<RuntimeWmsRenderService>();
                    MapResult result;
                    var capabilityArguments = new Dictionary<string, object>
                    {
                        { Defaults.TraceIdentifier, HttpContext.TraceIdentifier },
                        { "ServiceUrl", $"{Request.Scheme}://{Request.Host}{Request.Path}" }
                    };
                    if (options.Value.UseRuntimeWms && runtimeWms?.IsReady == true)
                    {
                        result = await runtimeWms.GetCapabilitiesAsync(version, capabilityArguments,
                            cancellationToken);
                    }
                    else
                    {
                        using var lease = snapshots.Acquire();
                        var wmsService = ActivatorUtilities.CreateInstance<WmsService>(services, lease.LayerQuery);
                        result = await wmsService.GetCapabilitiesAsync(version, format, capabilityArguments,
                            cancellationToken);
                    }
                    if (!result.IsSuccess())
                    {
                        var response = ZServerResponseFactory.Failed(result.Message, result.Code, result.Locator);
                        await HttpContext.WriteZServerResponseAsync(response);
                        break;
                    }

                    var bytes = await result.Stream.ToArrayAsync(cancellationToken);
                    HttpContext.Response.ContentType = "application/vnd.ogc.wms_xml";
                    HttpContext.Response.ContentLength = bytes.Length;
                    await HttpContext.Response.BodyWriter.WriteAsync(bytes);
                }

                break;
            }
            default:
            {
                HttpContext.Response.StatusCode = 404;
                return;
            }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 客户端断开后不再写协议响应；租约、选择、流和图形目标已在各自 using/finally 中释放。
            logger.LogDebug("[{TraceIdentifier}] 请求已取消", HttpContext.TraceIdentifier);
        }
    }

    // private int GetLoadBalanceKey()
    // {
    //     var wmsActivationNum = configuration["wmsActivationNum"];
    //     return Rnd.Next(string.IsNullOrEmpty(wmsActivationNum) ? 96 : int.Parse(wmsActivationNum));
    // }
}
