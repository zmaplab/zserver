namespace ZMap.Ogc.Wms;

/// <summary>解析 WMS 比例尺，优先采用客户端指定值，否则按视口和 DPI 计算。</summary>
public static class WmsScale
{
    /// <summary>解析有效的客户端比例尺或计算视口中心的地面比例尺。</summary>
    /// <param name="arguments">请求扩展参数，可包含字符串形式的 SD。</param>
    /// <param name="envelope">请求视口范围；不得为 null。</param>
    /// <param name="srid">视口的 EPSG 编号。</param>
    /// <param name="width">输出宽度，须大于零。</param>
    /// <param name="height">输出高度，须大于零。</param>
    /// <param name="dpi">计算比例尺使用的正有限 DPI。</param>
    /// <returns>有效的比例尺分母。</returns>
    /// <exception cref="ArgumentException">需要计算比例尺但视口或 DPI 参数无效。</exception>
    public static double Resolve(IDictionary<string, object> arguments, Envelope envelope,
        int srid, int width, int height, double dpi)
    {
        return Resolve(arguments != null && arguments.TryGetValue("SD", out var sd) ? sd as string : null,
            envelope, srid, width, height, dpi);
    }

    /// <summary>解析有效的客户端比例尺，或按视口和 DPI 计算地面比例尺。</summary>
    /// <param name="scaleDenominator">客户端指定的比例尺分母；可为空或无效值。</param>
    /// <param name="envelope">请求视口范围；不得为 null。</param>
    /// <param name="srid">视口的 EPSG 编号。</param>
    /// <param name="width">输出宽度，须大于零。</param>
    /// <param name="height">输出高度，须大于零。</param>
    /// <param name="dpi">计算比例尺使用的正有限 DPI。</param>
    /// <returns>有效的比例尺分母。</returns>
    /// <exception cref="ArgumentException">需要计算比例尺但视口或 DPI 参数无效。</exception>
    public static double Resolve(string scaleDenominator, Envelope envelope,
        int srid, int width, int height, double dpi)
    {
        if (double.TryParse(scaleDenominator, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var requestedScale) &&
            double.IsFinite(requestedScale) && requestedScale > 0)
        {
            return requestedScale;
        }
        return GeographicUtility.CalculateLocalScale(envelope, srid, width, height, dpi);
    }
}
