using System.Collections.Generic;

namespace ZServer.Protocol;

/// <summary>在公开 Orleans WMTS 参数与内部强类型请求之间转换兼容参数。</summary>
public static class WmtsGrainCompatibility
{
    /// <summary>把 Orleans GetTile 参数转换为强类型请求。</summary>
    public static WmtsGetTileRequest ToRequest(string layers, string styles, string format,
        string tileMatrixSet, string tileMatrix, int tileRow, int tileCol, string cqlFilter,
        IDictionary<string, object> arguments)
    {
        return new WmtsGetTileRequest
        {
            Layers = layers,
            Styles = styles,
            Format = format,
            TileMatrixSet = tileMatrixSet,
            TileMatrix = tileMatrix,
            TileRow = tileRow,
            TileCol = tileCol,
            Filter = cqlFilter,
            Bordered = GetBordered(arguments),
            TraceIdentifier = GetString(arguments, ProtocolDefaults.TraceIdentifier)
        };
    }

    /// <summary>把 Orleans GetCapabilities 参数转换为强类型请求。</summary>
    public static CapabilitiesRequest ToCapabilitiesRequest(string version, string format,
        IDictionary<string, object> arguments)
    {
        return new CapabilitiesRequest
        {
            Version = version,
            Format = format,
            ServiceUrl = GetString(arguments, "ServiceUrl"),
            TraceIdentifier = GetString(arguments, ProtocolDefaults.TraceIdentifier)
        };
    }

    /// <summary>把强类型瓦片请求转换为 Orleans 兼容参数字典。</summary>
    public static IDictionary<string, object> ToArguments(WmtsGetTileRequest request)
    {
        return new Dictionary<string, object>
        {
            { ProtocolDefaults.TraceIdentifier, request.TraceIdentifier },
            { "Bordered", request.Bordered }
        };
    }

    /// <summary>把强类型能力文档请求转换为 Orleans 兼容参数字典。</summary>
    public static IDictionary<string, object> ToArguments(CapabilitiesRequest request)
    {
        return new Dictionary<string, object>
        {
            { ProtocolDefaults.TraceIdentifier, request.TraceIdentifier },
            { "ServiceUrl", request.ServiceUrl }
        };
    }

    private static bool GetBordered(IDictionary<string, object> arguments) =>
        arguments != null && arguments.TryGetValue("Bordered", out var value) && value is true;

    private static string GetString(IDictionary<string, object> arguments, string key)
    {
        return arguments != null && arguments.TryGetValue(key, out var value) ? value as string : null;
    }
}
