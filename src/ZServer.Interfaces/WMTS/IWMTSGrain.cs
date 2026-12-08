using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Orleans;

namespace ZServer.Interfaces.WMTS;

/// <summary>
/// http://t0.tianditu.com/img_w/wmts
/// ?service=wmts&request=GetTile&version=1.0.0&LAYER=img&tileMatrixSet=w&TileMatrix={TileMatrix}&TileRow={TileRow}&TileCol={TileCol}&style=default&format=tiles
/// </summary>
// ReSharper disable once InconsistentNaming
public interface IWMTSGrain : IGrainWithStringKey
{
    /// <summary>生成仅包含已发布且已授权目标的 WMTS 能力文档。</summary>
    /// <param name="version">请求版本；首版输出 1.0.0 文档。</param>
    /// <param name="format">请求格式；仅用于诊断。</param>
    /// <param name="arguments">请求扩展参数。</param>
    /// <param name="cancellationToken">Orleans 调用取消信号；调用方断开时传播到文档生成。</param>
    /// <returns>XML 能力文档或协议错误。</returns>
    ValueTask<ZServerResponse> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default);

    /// <summary>读取或渲染一个 WMTS/XYZ 瓦片。</summary>
    /// <param name="layers">请求的图层目标。</param>
    /// <param name="styles">与目标对应的样式列表。</param>
    /// <param name="format">输出媒体类型；别名会被服务规范化，不透明格式按白色背景输出。</param>
    /// <param name="tileMatrixSet">网格集名称。</param>
    /// <param name="tileMatrix">瓦片矩阵标识。</param>
    /// <param name="tileRow">瓦片行号。</param>
    /// <param name="tileCol">瓦片列号。</param>
    /// <param name="cqlFilter">与目标对应的请求过滤。</param>
    /// <param name="arguments">请求扩展参数。</param>
    /// <param name="cancellationToken">Orleans 调用取消信号；取消的瓦片不会写入成功缓存。</param>
    /// <returns>成功瓦片字节或协议错误。</returns>
    ValueTask<ZServerResponse> GetTileAsync(string layers, string styles, string format,
        string tileMatrixSet, string tileMatrix, int tileRow, int tileCol, string cqlFilter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default
    );
}
