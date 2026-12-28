using System.Collections.Generic;
using ZMap.Ogc.Wms;

namespace ZServer.Protocol;

/// <summary>在公开 Orleans WMS 参数与内部强类型请求之间转换兼容参数。</summary>
public static class WmsGrainCompatibility
{
    /// <summary>把 Orleans GetMap 参数转换为强类型请求。</summary>
    public static WmsGetMapRequest ToGetMapRequest(string layers, string styles, string srs, string bbox,
        int width, int height, string format, bool transparent, string bgColor, int time,
        string formatOptions, string filter, IDictionary<string, object> arguments)
    {
        return new WmsGetMapRequest
        {
            Layers = layers,
            Styles = styles,
            Srs = srs,
            BoundingBox = bbox,
            Width = width,
            Height = height,
            Format = format,
            Transparent = transparent,
            BackgroundColor = bgColor,
            Time = time,
            FormatOptions = formatOptions,
            Filter = filter,
            Bordered = GetBordered(arguments),
            Buffer = GetInt(arguments, "Buffer"),
            ScaleDenominator = GetString(arguments, "SD"),
            Version = GetMapVersion(arguments),
            TraceIdentifier = GetString(arguments, ProtocolDefaults.TraceIdentifier)
        };
    }

    /// <summary>把 Orleans GetFeatureInfo 参数转换为强类型请求。</summary>
    public static WmsFeatureInfoRequest ToFeatureInfoRequest(string layers, string srs, string bbox,
        int width, int height, string infoFormat, int featureCount, double x, double y,
        string styles, string filter, IDictionary<string, object> arguments)
    {
        return new WmsFeatureInfoRequest
        {
            Layers = layers,
            Srs = srs,
            BoundingBox = bbox,
            Width = width,
            Height = height,
            InfoFormat = infoFormat,
            FeatureCount = featureCount,
            X = x,
            Y = y,
            Styles = styles,
            Filter = filter,
            Version = GetFeatureInfoVersion(arguments),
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

    /// <summary>把强类型 GetMap 请求转换为 Orleans 兼容参数字典。</summary>
    public static IDictionary<string, object> ToArguments(WmsGetMapRequest request)
    {
        return new Dictionary<string, object>
        {
            { ProtocolDefaults.TraceIdentifier, request.TraceIdentifier },
            { "Bordered", request.Bordered },
            { "Buffer", request.Buffer },
            { "SD", request.ScaleDenominator },
            { "WmsVersion", request.Version }
        };
    }

    /// <summary>把强类型 GetFeatureInfo 请求转换为 Orleans 兼容参数字典。</summary>
    public static IDictionary<string, object> ToArguments(WmsFeatureInfoRequest request)
    {
        return new Dictionary<string, object>
        {
            { ProtocolDefaults.TraceIdentifier, request.TraceIdentifier },
            { "WmsVersion", request.Version }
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

    private static int GetInt(IDictionary<string, object> arguments, string key) =>
        arguments != null && arguments.TryGetValue(key, out var value) && value is int result ? result : 0;

    private static string GetString(IDictionary<string, object> arguments, string key)
    {
        return arguments != null && arguments.TryGetValue(key, out var value) ? value as string : null;
    }

    private static string GetMapVersion(IDictionary<string, object> arguments)
    {
        return arguments != null && arguments.TryGetValue("WmsVersion", out var value)
            ? value as string
            : WmsVersion.V111;
    }

    private static string GetFeatureInfoVersion(IDictionary<string, object> arguments)
    {
        return arguments != null && arguments.TryGetValue("WmsVersion", out var value)
            ? value as string ?? WmsVersion.V111
            : WmsVersion.V111;
    }
}
