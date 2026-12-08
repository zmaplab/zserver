using System;
using SkiaSharp;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>
/// SkiaSharp 图片渲染后端。声明输出格式能力，并按请求创建独立画布。
/// </summary>
public class GraphicsServiceProvider : IGraphicsServiceProvider, IImageBackendCapabilityProvider
{
    /// <summary>
    /// 当前 SkiaSharp 后端声明的输出格式与透明能力。
    /// </summary>
    /// <remarks>
    /// 符号/效果支持不在能力声明中重复维护：静态样式属性在候选配置发布时由
    /// StyleGroupStore/SldStore 按当前渲染器的既有规则拒绝，运行时动态值由渲染器抛出
    /// <see cref="UnsupportedRenderingEffectException"/>。
    /// </remarks>
    public static readonly ImageBackendCapabilities SkiaCapabilities = new()
    {
        Id = "skia",
        Formats = [ImageFormats.Png, ImageFormats.Jpeg, ImageFormats.Webp],
        TransparentFormats = [ImageFormats.Png, ImageFormats.Webp]
    };

    /// <inheritdoc />
    public ImageBackendCapabilities Capabilities => SkiaCapabilities;

    /// <inheritdoc />
    public IGraphicsService Create(int width, int height)
    {
        return new SkiaGraphicsService(width, height);
    }

    /// <inheritdoc />
    public IGraphicsService Create(int width, int height, Viewport viewport)
    {
        return new SkiaGraphicsService(width, height, ResolveBackground(viewport));
    }

    /// <summary>按 WMS 语义解析背景：透明请求保持透明，否则使用 BGCOLOR 或白色。</summary>
    /// <param name="viewport">请求视口；空值按透明处理。</param>
    /// <returns>画布初始背景色。</returns>
    private static SKColor ResolveBackground(Viewport viewport)
    {
        if (viewport == null || viewport.Transparent)
        {
            return SKColors.Transparent;
        }

        var value = viewport.BackgroundColor?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return SKColors.White;
        }

        // WMS 1.1.1 的 BGCOLOR 使用 0xRRGGBB；同时接受 #RRGGBB。
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            value = "#" + value[2..];
        }

        return SKColor.TryParse(value, out var color) ? color : SKColors.White;
    }
}
