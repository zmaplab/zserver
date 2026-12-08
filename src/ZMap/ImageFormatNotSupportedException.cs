namespace ZMap;

/// <summary>请求的输出格式未被当前图片渲染后端支持；调用方应返回协议格式错误而不是回退编码。</summary>
public sealed class ImageFormatNotSupportedException : NotSupportedException
{
    /// <summary>创建一个格式拒绝异常。</summary>
    /// <param name="format">请求的媒体类型。</param>
    /// <param name="capabilities">当前后端的能力声明，用于诊断。</param>
    /// <exception cref="ArgumentNullException">capabilities 为 null。</exception>
    public ImageFormatNotSupportedException(string format, ImageBackendCapabilities capabilities)
        : base($"The image format '{format}' is not supported by backend '{capabilities?.Id}'.")
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        Format = format;
        BackendId = capabilities.Id;
        SupportedFormats = capabilities.AdvertisedFormats;
    }

    /// <summary>请求的媒体类型。</summary>
    public string Format { get; }

    /// <summary>当前图片后端标识。</summary>
    public string BackendId { get; }

    /// <summary>后端广告的可用格式，不会包含请求中的未支持格式。</summary>
    public IReadOnlyList<string> SupportedFormats { get; }
}
