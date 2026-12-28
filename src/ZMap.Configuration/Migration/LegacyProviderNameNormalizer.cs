using System;

namespace ZMap.Configuration.Migration;

/// <summary>将旧配置中的 Provider 类型名和别名迁移为稳定 Provider 标识。</summary>
internal static class LegacyProviderNameNormalizer
{
    internal static string Normalize(string providerText)
    {
        if (string.IsNullOrWhiteSpace(providerText))
        {
            return null;
        }

        var normalized = providerText.Trim();
        if (normalized.Contains("PostgreSource", StringComparison.OrdinalIgnoreCase))
        {
            return "postgis";
        }

        if (normalized.Contains("ShapeFileSource", StringComparison.OrdinalIgnoreCase))
        {
            return "shapefile";
        }

        if (normalized.Contains("COGGeoTiffSource", StringComparison.OrdinalIgnoreCase))
        {
            return "cog";
        }

        if (normalized.Contains("GDALSource", StringComparison.OrdinalIgnoreCase))
        {
            return "gdal";
        }

        if (normalized.Contains("RemoteWmtsSource", StringComparison.OrdinalIgnoreCase))
        {
            return "wmts";
        }

        var lower = normalized.ToLowerInvariant();
        return lower == "postgresql" ? "postgis" : lower;
    }
}
