using System;
using SkiaSharp;
using Convert = System.Convert;

namespace ZMap.Renderer.SkiaSharp.Utilities;

public class ColorUtility
{
    private static readonly SKColor DefaultColor = SKColors.Black;

    public static SKColor GetColor(string hexString, float opacity = 1)
    {
        if (hexString == null)
        {
            return DefaultColor;
        }

        if (!SKColor.TryParse(hexString, out var color))
        {
            throw new FormatException($"Invalid color '{hexString}'.");
        }

        if (!float.IsFinite(opacity) || opacity < 0 || opacity > 1)
            throw new ArgumentOutOfRangeException(nameof(opacity), "Opacity must be between 0 and 1.");
        var alpha = Convert.ToByte(Math.Round(opacity * 255, 0));
        return color.WithAlpha(alpha);
    }
}
