using System;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp.Internal;
using ZMap.Rendering;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>
/// SkiaSharp 图片后端，为每次请求创建独占的 Skia 渲染目标。
/// </summary>
public sealed class SkiaImageRenderBackend : IImageRenderBackend
{
    /// <summary>稳定后端标识。</summary>
    public string Id => "skia";

    /// <summary>Skia 输出能力。</summary>
    public ImageBackendCapabilities Capabilities => SkiaBackendDefaults.Capabilities;

    /// <summary>判断 Skia 是否支持格式和透明组合。</summary>
    public bool CanEncode(string format, bool transparent)
    {
        return Capabilities.SupportsFormat(format) &&
               (!transparent || Capabilities.SupportsTransparentBackground(format));
    }

    /// <summary>判断 Skia 是否实现指定具体符号器的绘制。</summary>
    /// <param name="symbolizer">非空待检查符号器。</param>
    /// <returns>类型受支持时为 true；自定义或 Sprite 类型返回 false。</returns>
    public bool SupportsSymbolizer(Symbolizer symbolizer)
    {
        return SkiaSymbolizerCatalog.Supports(symbolizer);
    }

    /// <summary>拒绝 Skia 当前明确不支持的静态效果和资源配置。</summary>
    /// <param name="symbolizer">待检查符号器。</param>
    /// <param name="resourcePolicy">本地资源允许根目录。</param>
    /// <param name="reason">安全的失败原因。</param>
    /// <returns>静态配置可以发布时为 true。</returns>
    public bool ValidateSymbolizer(Symbolizer symbolizer, SourceFilePolicy resourcePolicy, out string reason)
    {
        return SkiaSymbolizerCatalog.Validate(symbolizer, resourcePolicy, out reason);
    }

    /// <summary>创建请求独占 Skia 目标。</summary>
    /// <param name="descriptor">非空的输出尺寸、范围和背景描述。</param>
    /// <returns>调用方负责释放的渲染目标。</returns>
    /// <exception cref="ArgumentNullException">描述为空。</exception>
    public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var graphics = new SkiaGraphicsService(descriptor.Width, descriptor.Height,
            SkiaBackendDefaults.ResolveBackground(descriptor.Transparent, descriptor.BackgroundColor),
            descriptor.ResourcePolicy, descriptor.SnapshotVersion);
        try
        {
            return new SkiaRenderTarget(graphics, descriptor);
        }
        catch
        {
            ResourceDisposal.DisposeSafely(graphics);
            throw;
        }
    }
}
