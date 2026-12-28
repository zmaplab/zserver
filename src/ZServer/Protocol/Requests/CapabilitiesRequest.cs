namespace ZServer.Protocol;

/// <summary>能力文档请求的强类型参数。</summary>
public sealed record CapabilitiesRequest
{
    /// <summary>请求版本。</summary>
    public string Version { get; init; }

    /// <summary>请求格式；仅用于兼容旧调用和诊断。</summary>
    public string Format { get; init; }

    /// <summary>能力文档中的服务地址。</summary>
    public string ServiceUrl { get; init; }

    /// <summary>请求跟踪标识，用于日志和兼容适配。</summary>
    public string TraceIdentifier { get; init; }
}
