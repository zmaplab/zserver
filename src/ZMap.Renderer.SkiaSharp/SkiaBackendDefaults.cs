using System;
using SkiaSharp;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>Skia 后端共享的输出能力与画布背景解析规则。</summary>
internal static class SkiaBackendDefaults
{
    /// <summary>Skia 支持的输出格式及透明背景能力。</summary>
    internal static readonly ImageBackendCapabilities Capabilities = new()
    {
        Id = "skia",
        Formats = [ImageFormats.Png, ImageFormats.Jpeg, ImageFormats.Webp],
        TransparentFormats = [ImageFormats.Png, ImageFormats.Webp]
    };

    /// <summary>按 WMS 语义解析背景：透明请求保持透明，否则使用背景色或白色。</summary>
    /// <param name="transparent">请求是否要求透明背景。</param>
    /// <param name="backgroundColor">原始背景色配置（支持 0xRRGGBB 与 #RRGGBB）。</param>
    /// <returns>画布初始背景色。</returns>
    internal static SKColor ResolveBackground(bool transparent, string backgroundColor)
    {
        if (transparent)
        {
            return SKColors.Transparent;
        }

        var value = backgroundColor?.Trim();
        if (string.IsNullOrEmpty(value))
            return SKColors.White;

        // WMS 1.1.1 的 BGCOLOR 使用 0xRRGGBB；同时接受 #RRGGBB。
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            value = "#" + value[2..];

        return SKColor.TryParse(value, out var color) ? color : SKColors.White;
    }
}
