using System.Collections.Generic;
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
    /// <returns>XML 能力文档或协议错误。</returns>
    ValueTask<ZServerResponse> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments);

    ValueTask<ZServerResponse> GetTileAsync(string layers, string styles, string format,
        string tileMatrixSet, string tileMatrix, int tileRow, int tileCol, string cqlFilter,
        IDictionary<string, object> arguments
    );
}