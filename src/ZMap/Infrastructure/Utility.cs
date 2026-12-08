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
    /// <param name="configurationVersion">已发布配置的唯一版本，可为空。</param>
    /// <returns></returns>
    public static PathInfo GetWmtsPath(string layers, string filter, string format,
        string tileMatrixSet,
        string tileMatrix, int tileRow,
        int tileCol, bool bordered, string styles = null, string configurationVersion = null)
    {
        // 序列化原始字段保留 null、分隔符和顺序，再用摘要作为安全的单一路径段。
        var key = JsonSerializer.Serialize(new object[]
        {
            layers, filter, format, tileMatrixSet, tileMatrix, tileRow, tileCol,
            bordered, styles, configurationVersion
        });
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var imageExtension = GetImageExtension(format);
        var versionParts = configurationVersion?.Split('-');
        var managed = versionParts is { Length: 2 } &&
                      Guid.TryParseExact(versionParts[0], "N", out _) &&
                      Guid.TryParseExact(versionParts[1], "N", out _);
        var intervalPath = managed
            ? Path.Combine("wmts", "versions", versionParts[0], versionParts[1], digest[..2], digest + imageExtension)
            : Path.Combine("wmts", digest[..2], digest + imageExtension);
        var fullPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", intervalPath);
        return new PathInfo(fullPath, intervalPath);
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
    /// 获取输出格式对应的缓存文件扩展名。历史别名先规范化，避免 png8/jpg 生成与内容不一致的扩展名。
    /// </summary>
    /// <param name="format">请求的输出媒体类型；为空或无法识别时回退 .png。</param>
    /// <returns>带点号的扩展名。</returns>
    public static string GetImageExtension(string format)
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
