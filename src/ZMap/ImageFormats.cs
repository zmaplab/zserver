namespace ZMap;

/// <summary>
/// 输出图像媒体类型的规范化与历史别名处理。请求入口先用本类得到唯一的媒体类型，
/// 能力校验、编码器选择和 HTTP <c>Content-Type</c> 都使用同一个规范化结果，
/// 避免出现“返回 PNG 字节却声明 image/jpg”之类的不一致。
/// </summary>
/// <remarks>
/// 兼容首版之前已经可用的别名：<c>image/png8</c> 与带 <c>mode=8bit</c>/<c>mode=24bit</c>
/// 参数的 PNG 统一按 <c>image/png</c> 输出；<c>image/jpg</c> 按 <c>image/jpeg</c> 输出。
/// 其它参数（例如未知的 <c>dpi=96</c>）会改变输出语义，无法确认后端支持，因此显式拒绝。
/// 媒体类型大小写不敏感。
/// </remarks>
public static class ImageFormats
{
    /// <summary>PNG 媒体类型。</summary>
    public const string Png = "image/png";

    /// <summary>JPEG 媒体类型。</summary>
    public const string Jpeg = "image/jpeg";

    /// <summary>WebP 媒体类型。</summary>
    public const string Webp = "image/webp";

    /// <summary>把请求格式规范化为唯一的、小写的媒体类型。</summary>
    /// <param name="format">客户端请求的格式，例如 <c>image/png; mode=8bit</c>。</param>
    /// <param name="mediaType">规范化后的媒体类型；解析失败时为 null。</param>
    /// <returns>格式可被安全地交给后端编码时为 true，否则为 false。</returns>
    /// <remarks>只接受已知别名和已知参数；空白值、缺少媒体类型或未知参数都返回 false。</remarks>
    public static bool TryNormalize(string format, out string mediaType)
    {
        mediaType = null;
        if (string.IsNullOrWhiteSpace(format))
        {
            return false;
        }

        var segments = format.Split(';');
        var type = segments[0].Trim().ToLowerInvariant();
        if (type.Length == 0)
        {
            return false;
        }

        // 首版之前的别名：image/png8 与 image/jpg 曾由后端按 PNG 回退输出。
        type = type switch
        {
            "image/png8" => Png,
            "image/jpg" => Jpeg,
            _ => type
        };

        for (var i = 1; i < segments.Length; i++)
        {
            var parameter = segments[i].Trim();
            if (parameter.Length == 0)
            {
                // 容忍末尾多余的分号，客户端工具经常附加它。
                continue;
            }

            var pair = parameter.Split('=', 2);
            if (pair.Length != 2 || !pair[0].Trim().Equals("mode", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var mode = pair[1].Trim();
            if (!mode.Equals("8bit", StringComparison.OrdinalIgnoreCase) &&
                !mode.Equals("24bit", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        mediaType = type;
        return true;
    }
}
