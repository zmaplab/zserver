using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZMap;

namespace ZServer.Caching;

/// <summary>WMTS 瓦片缓存的逻辑键，不包含磁盘路径或快照版本。</summary>
public sealed class TileCacheKey
{
    /// <summary>创建瓦片缓存键。</summary>
    /// <param name="layers">请求图层表达式。</param>
    /// <param name="filter">请求过滤表达式；可为空。</param>
    /// <param name="format">规范化后的图片媒体类型。</param>
    /// <param name="tileMatrixSet">瓦片矩阵集标识。</param>
    /// <param name="tileMatrix">瓦片矩阵标识。</param>
    /// <param name="tileRow">瓦片行号。</param>
    /// <param name="tileCol">瓦片列号。</param>
    /// <param name="bordered">是否附加边框。</param>
    /// <param name="styles">样式列表；可为空。</param>
    public TileCacheKey(string layers, string filter, string format, string tileMatrixSet, string tileMatrix,
        int tileRow, int tileCol, bool bordered, string styles = null)
    {
        Layers = layers;
        Filter = filter;
        Format = format;
        TileMatrixSet = tileMatrixSet;
        TileMatrix = tileMatrix;
        TileRow = tileRow;
        TileCol = tileCol;
        Bordered = bordered;
        Styles = styles;

        // 保留历史无版本键的散列布局，末位 null 占位；版本由缓存实现独立管理。
        var payload = JsonSerializer.Serialize(new object[]
        {
            layers, filter, format, tileMatrixSet, tileMatrix, tileRow, tileCol, bordered, styles, null
        });
        Digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        ImageExtension = GetImageExtension(format);
    }

    /// <summary>请求图层表达式。</summary>
    public string Layers { get; }

    /// <summary>请求过滤表达式。</summary>
    public string Filter { get; }

    /// <summary>规范化后的图片媒体类型。</summary>
    public string Format { get; }

    /// <summary>瓦片矩阵集标识。</summary>
    public string TileMatrixSet { get; }

    /// <summary>瓦片矩阵标识。</summary>
    public string TileMatrix { get; }

    /// <summary>瓦片行号。</summary>
    public int TileRow { get; }

    /// <summary>瓦片列号。</summary>
    public int TileCol { get; }

    /// <summary>是否附加边框。</summary>
    public bool Bordered { get; }

    /// <summary>样式列表。</summary>
    public string Styles { get; }

    /// <summary>请求内容摘要。</summary>
    public string Digest { get; }

    /// <summary>输出图片扩展名。</summary>
    public string ImageExtension { get; }

    /// <summary>用于 Orleans 路由的稳定逻辑键；不包含操作系统路径分隔符、磁盘路径或缓存版本。</summary>
    public string RoutingKey => $"wmts:{Digest}";

    private static string GetImageExtension(string format)
    {
        if (!ImageFormats.TryNormalize(format, out var mediaType))
        {
            return ".png";
        }

        return mediaType switch
        {
            "image/bmp" => ".bmp",
            "image/gif" => ".gif",
            "image/ico" => ".ico",
            ImageFormats.Jpeg => ".jpeg",
            ImageFormats.Png => ".png",
            "image/wbmp" => ".wbmp",
            ImageFormats.Webp => ".webp",
            "image/pkm" => ".pkm",
            "image/ktx" => ".ktx",
            "image/astc" => ".astc",
            "image/dng" => ".dng",
            "image/heif" => ".heif",
            "image/avif" => ".avif",
            _ => ".png"
        };
    }
}
