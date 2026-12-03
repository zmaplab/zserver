namespace ZMap.Infrastructure;

/// <summary>
/// 常用的方法
/// </summary>
// ReSharper disable once PartialTypeWithSinglePart
public static partial class Utility
{
    public static void PrintInfo()
    {
        var info = """
                    ______ _____
                   |___  // ____|
                      / /| (___   ___ _ ____   _____ _ __
                     / /  \___ \ / _ \ '__\ \ / / _ \ '__|
                    / /__ ____) |  __/ |   \ V /  __/ |
                   /_____|_____/ \___|_|    \_/ \___|_|
                   :: zserver ::             (v0.9.0.beta)

                   """;
        Console.WriteLine(info);
    }

    public static string SubstituteEnv(string text)
    {
        return Regex.Replace(text, @"\$\{(?<k>.*?)\}", m =>
        {
            var key = m.Groups["k"].Value.Trim();
            return Environment.GetEnvironmentVariable(key) ?? m.Value;
        });
    }

    /// <summary>
    /// WMTS 缓存文件的 Key
    /// </summary>
    /// <param name="layers"></param>
    /// <param name="filter"></param>
    /// <param name="format"></param>
    /// <param name="tileMatrixSet"></param>
    /// <param name="tileMatrix"></param>
    /// <param name="tileRow"></param>
    /// <param name="tileCol"></param>
    /// <param name="bordered"></param>
    /// <param name="styles">样式列表，用于区分同一瓦片的不同渲染结果。</param>
    /// <returns></returns>
    public static PathInfo GetWmtsPath(string layers, string filter, string format,
        string tileMatrixSet,
        string tileMatrix, int tileRow,
        int tileCol, bool bordered, string styles = null)
    {
        // group1:layer1,layer2 -> group1_layer1.group2_layer2
        var layerKey = CreateSafePathSegment(layers?.Replace(',', '.').Replace(':', '_'));
        var tileMatrixSetPath = CreateSafePathSegment(tileMatrixSet?.Replace(":", ""));
        var groupText = styles == null
            ? $"{filter}_{bordered}"
            : $"{filter}_{styles}_{bordered}";
        var group = CryptographyUtility.ComputeHash(Encoding.UTF8.GetBytes(groupText));

        var imageExtension = GetImageExtension(format);

        var intervalPath = string.IsNullOrEmpty(group)
            ? $"wmts{Path.DirectorySeparatorChar}{layerKey}{Path.DirectorySeparatorChar}{tileMatrixSetPath}{Path.DirectorySeparatorChar}{tileMatrix}{Path.DirectorySeparatorChar}{tileRow}{Path.DirectorySeparatorChar}{tileCol}{imageExtension}"
            : $"wmts{Path.DirectorySeparatorChar}{layerKey}{Path.DirectorySeparatorChar}{tileMatrixSetPath}{Path.DirectorySeparatorChar}{tileMatrix}{Path.DirectorySeparatorChar}{tileRow}{Path.DirectorySeparatorChar}{tileCol}_{group}{imageExtension}";
        var fullPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", intervalPath);
        return new PathInfo(fullPath, intervalPath);
    }

    private static string CreateSafePathSegment(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "empty";
        }

        if (value is "." or ".." ||
            value.Any(char.IsControl) ||
            value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            value.Contains(Path.DirectorySeparatorChar) ||
            value.Contains(Path.AltDirectorySeparatorChar))
        {
            return $"key_{CryptographyUtility.ComputeHash(Encoding.UTF8.GetBytes(value))}";
        }

        return value;
    }

    public static (string FullPath, string IntervalPath) GetTiffPath(string file, string tileMatrix, int tileRow,
        int tileCol)
    {
        // group1:layer1,layer2 -> group1_layer1.group2_layer2
        var fileKey = CryptographyUtility.ComputeHash(Encoding.UTF8.GetBytes(file));
        var fileName = Path.GetFileNameWithoutExtension(file);
        var intervalPath =
            $"geotif{Path.DirectorySeparatorChar}{fileName}_{fileKey}{Path.DirectorySeparatorChar}{tileMatrix}_{tileRow}_{tileCol}.dat";
        var fullPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", intervalPath);
        return (fullPath, intervalPath);
    }

    // public static string GetWmtsKey(string layers, string tileMatrix, int tileRow,
    //     int tileCol)
    // {
    //     var layerKey = layers.Replace(',', '_');
    //     return $"{layerKey}/{tileMatrix}/{tileRow}/{tileCol}";
    // }

    /// <summary>从 WMS FORMAT_OPTIONS 读取正的有限 DPI；无效或缺失时使用标准像素尺寸。</summary>
    /// <param name="formatOptions">以分号分隔的格式选项，例如 dpi:90.5；可为 null。</param>
    /// <returns>有效的 DPI，或 0.28 毫米像素对应的默认 DPI。</returns>
    public static double GetDpi(string formatOptions)
    {
        const double defaultDpi = 0.0254 / TileGrid.GridSetFactory.DefaultPixelSizeMeter;
        if (string.IsNullOrWhiteSpace(formatOptions))
        {
            return defaultDpi;
        }

        foreach (var option in formatOptions.Split(';'))
        {
            var parts = option.Split(':', 2);
            if (parts.Length == 2 && parts[0].Trim().Equals("dpi", StringComparison.OrdinalIgnoreCase))
            {
                return double.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out var dpi) &&
                       double.IsFinite(dpi) && dpi > 0 ? dpi : defaultDpi;
            }
        }

        return defaultDpi;
    }

    /// <summary>
    /// 
    /// </summary>
    /// <param name="format"></param>
    /// <returns></returns>
    public static string GetImageExtension(string format)
    {
        return format switch
        {
            "image/bmp" => ".bmp",
            "image/gif" => ".gif",
            "image/ico" => ".ico",
            "image/jpeg" => ".jpeg",
            "image/png" => ".png",
            "image/wbmp" => ".wbmp",
            "image/webp" => ".webp",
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
