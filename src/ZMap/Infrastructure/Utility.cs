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

    public static (string FullPath, string IntervalPath) GetTiffPath(string file, string tileMatrix, int tileRow,
        int tileCol, string version = null)
    {
        // group1:layer1,layer2 -> group1_layer1.group2_layer2
        var identity = string.IsNullOrEmpty(version) ? file : file + "\n" + version;
        var fileKey = CryptographyUtility.ComputeHash(Encoding.UTF8.GetBytes(identity));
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


}
