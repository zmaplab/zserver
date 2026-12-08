namespace ZMap;

/// <summary>
/// 图片渲染后端声明的输出格式能力。请求期用它显式拒绝后端不支持的格式，
/// 避免后端把未知格式回退成其他格式。
/// </summary>
/// <remarks>
/// 后端通过 <see cref="IImageBackendCapabilityProvider"/> 声明能力。未声明能力的第三方
/// <see cref="IGraphicsServiceProvider"/> 视为兼容模式：接受任意可规范化的非空格式，并按传统行为只广告 image/png。
/// 静态样式与效果由发布期按当前渲染器的既有规则校验，这里不再重复声明，避免出现只被测试读取、
/// 与真实发布校验脱节的“能力”字段。
/// </remarks>
public sealed record ImageBackendCapabilities
{
    /// <summary>兼容模式：未声明能力的后端接受任意可规范化的非空格式，能力文档只广告 image/png。</summary>
    public static readonly ImageBackendCapabilities Unrestricted = new()
    {
        Id = "unrestricted",
        Formats = []
    };

    /// <summary>稳定的后端标识，用于诊断和缓存身份；不能为空。</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>可作为输出媒体类型精确匹配的格式；空集合表示未限制（兼容模式）。</summary>
    public IReadOnlyList<string> Formats { get; init; } = [];

    /// <summary>支持透明背景的输出格式；空集合表示未声明限制（兼容模式）。</summary>
    public IReadOnlyList<string> TransparentFormats { get; init; } = [];

    /// <summary>能力文档实际广告的格式；未声明格式时回退为 image/png。</summary>
    public IReadOnlyList<string> AdvertisedFormats => Formats.Count == 0 ? [ImageFormats.Png] : Formats;

    /// <summary>判断请求格式是否被当前后端接受。</summary>
    /// <param name="format">请求的媒体类型；会先按 <see cref="ImageFormats.TryNormalize"/> 规范化。</param>
    /// <returns>格式可被规范化，且后端未声明格式限制或已声明该格式时为 true。</returns>
    public bool SupportsFormat(string format)
    {
        if (!ImageFormats.TryNormalize(format, out var mediaType))
        {
            return false;
        }

        if (Formats.Count == 0)
        {
            return true;
        }

        foreach (var supported in Formats)
        {
            if (ImageFormats.TryNormalize(supported, out var supportedMediaType) &&
                string.Equals(supportedMediaType, mediaType, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>判断指定格式是否能够保留透明背景。</summary>
    /// <param name="format">输出媒体类型；会先按 <see cref="ImageFormats.TryNormalize"/> 规范化。</param>
    /// <returns>兼容模式、未声明透明格式限制或已声明支持时为 true。</returns>
    public bool SupportsTransparentBackground(string format)
    {
        if (TransparentFormats.Count == 0)
        {
            return true;
        }

        if (!ImageFormats.TryNormalize(format, out var mediaType))
        {
            return false;
        }

        return TransparentFormats.Any(x =>
            ImageFormats.TryNormalize(x, out var supportedMediaType) &&
            string.Equals(supportedMediaType, mediaType, StringComparison.Ordinal));
    }
}

/// <summary>由图片渲染后端实现，声明稳定的输出格式能力。</summary>
public interface IImageBackendCapabilityProvider
{
    /// <summary>当前部署后端的能力声明；不能返回 null。</summary>
    ImageBackendCapabilities Capabilities { get; }
}

/// <summary>读取图片后端能力声明的辅助方法。</summary>
public static class GraphicsServiceProviderExtensions
{
    /// <summary>读取后端能力声明；未实现声明的外部后端按兼容模式处理。</summary>
    /// <param name="provider">图形服务工厂，不能为 null。</param>
    /// <returns>后端声明的能力，或兼容模式能力。</returns>
    /// <exception cref="ArgumentNullException">provider 为 null。</exception>
    public static ImageBackendCapabilities GetCapabilities(this IGraphicsServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider is IImageBackendCapabilityProvider declared
            ? declared.Capabilities ?? ImageBackendCapabilities.Unrestricted
            : ImageBackendCapabilities.Unrestricted;
    }
}
