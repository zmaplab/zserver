using System;
using System.Security.Cryptography;
using SkiaSharp;

namespace ZServer.Tests;

/// <summary>将解码后的 RGBA 像素规范化后计算基线摘要，避免依赖 PNG 编码细节。</summary>
internal static class PixelBaseline
{
    /// <summary>计算按行排列的图像 RGBA 像素摘要。</summary>
    /// <param name="bitmap">待比较的非空图像。</param>
    /// <returns>大写十六进制摘要。</returns>
    /// <exception cref="ArgumentNullException">图像为 null。</exception>
    internal static string Digest(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var pixels = new byte[checked(bitmap.Width * bitmap.Height * 4)];
        var offset = 0;
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
        {
            var color = bitmap.GetPixel(x, y);
            pixels[offset++] = color.Red;
            pixels[offset++] = color.Green;
            pixels[offset++] = color.Blue;
            pixels[offset++] = color.Alpha;
        }
        return Convert.ToHexString(SHA256.HashData(pixels));
    }
}
