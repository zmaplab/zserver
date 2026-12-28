namespace ZMap.Style;

/// <summary>
/// 样式配置阶段使用的跨后端常量和本地图片资源校验。
/// </summary>
public static class StyleResourceValidator
{
    private static readonly HashSet<string> LineCaps = new(StringComparer.OrdinalIgnoreCase)
        { "Butt", "Round", "Square" };
    private static readonly HashSet<string> LineJoins = new(StringComparer.OrdinalIgnoreCase)
        { "Miter", "Round", "Bevel" };
    private static readonly HashSet<string> TextAligns = new(StringComparer.OrdinalIgnoreCase)
        { "Left", "Center", "Right" };

    /// <summary>判断线帽常量是否为受支持值。</summary>
    public static bool IsValidLineCap(string value) => !string.IsNullOrWhiteSpace(value) && LineCaps.Contains(value);

    /// <summary>判断线连接常量是否为受支持值。</summary>
    public static bool IsValidLineJoin(string value) => !string.IsNullOrWhiteSpace(value) && LineJoins.Contains(value);

    /// <summary>判断文本对齐常量是否为受支持值。</summary>
    public static bool IsValidTextAlign(string value) => !string.IsNullOrWhiteSpace(value) && TextAligns.Contains(value);

    /// <summary>判断本地图片是否具有可识别的 PNG、JPEG、GIF、WebP 或 BMP 头。</summary>
    public static bool IsValidImageFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        Span<byte> header = stackalloc byte[12];
        using var stream = File.OpenRead(path);
        var read = stream.Read(header);
        if (read >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
            header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
            return true;
        if (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            return true;
        if (read >= 6 && header[0] == 0x47 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x38)
            return true;
        if (read >= 12 && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
            header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x45 && header[11] == 0x50)
            return true;
        return read >= 2 && header[0] == 0x42 && header[1] == 0x4D;
    }
}
