namespace ZMap;

/// <summary>
/// 单次图片渲染的尺寸上限。请求参数校验和 <see cref="Map"/> 直接调用共用同一组限制，
/// 避免通过非 HTTP 入口创建超大画布或让 WMS 参数校验与渲染层结论不一致。
/// </summary>
public static class RenderLimits
{
    /// <summary>单边最大像素数。</summary>
    public const int MaxWidth = 4096;

    /// <summary>单边最大像素数。</summary>
    public const int MaxHeight = 4096;

    /// <summary>单幅图像的最大像素总数（宽度 × 高度）。</summary>
    public const long MaxPixels = (long)MaxWidth * MaxHeight;

    /// <summary>判断请求的尺寸是否在允许范围内。</summary>
    /// <param name="width">图像宽度。</param>
    /// <param name="height">图像高度。</param>
    /// <returns>宽高均为正数且像素总数不超过上限时为 true。</returns>
    public static bool IsValidSize(int width, int height)
        => width > 0 && height > 0 && width <= MaxWidth && height <= MaxHeight &&
           (long)width * height <= MaxPixels;

    /// <summary>渲染尺寸非法时抛出明确的参数异常。</summary>
    /// <param name="width">图像宽度。</param>
    /// <param name="height">图像高度。</param>
    /// <param name="parameterName">调用方参数名，用于异常定位。</param>
    /// <exception cref="ArgumentException">尺寸非正、超过单边上限或像素总数超过上限。</exception>
    public static void ValidateSize(int width, int height, string parameterName)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException(
                $"A positive image size is required. Got WIDTH={width}, HEIGHT={height}.", parameterName);
        }

        if (!IsValidSize(width, height))
        {
            throw new ArgumentException(
                $"The requested image size exceeds the limit. WIDTH must be between 1 and {MaxWidth}, " +
                $"HEIGHT must be between 1 and {MaxHeight}, and WIDTH*HEIGHT must not exceed {MaxPixels}. " +
                $"Got WIDTH={width}, HEIGHT={height}.", parameterName);
        }
    }
}
