using System;
using SkiaSharp;
using Convert = System.Convert;

namespace ZMap.Renderer.SkiaSharp.Utilities;

public class ColorUtility
{
    private static readonly SKColor DefaultColor = SKColors.Black;

    public static SKColor GetColor(string hexString, float opacity = 1)
    {
        var color = DefaultColor;
        // 样式契约使用标准 CSS 颜色顺序 #RGB/#RGBA/#RRGGBB/#RRGGBBAA；
        // Skia 的八位/四位十六进制解析顺序分别是 #AARRGGBB/#ARGB，需要转换。
        var skiaColor = NormalizeHexColor(hexString);
        if (skiaColor != null && !SKColor.TryParse(skiaColor, out color))
        {
            throw new FormatException("Invalid color.");
        }

        if (!float.IsFinite(opacity) || opacity < 0 || opacity > 1)
            throw new ArgumentOutOfRangeException(nameof(opacity), "Opacity must be between 0 and 1.");
        var alpha = Convert.ToByte(Math.Round(opacity * color.Alpha, 0));
        return color.WithAlpha(alpha);
    }

    private static string NormalizeHexColor(string value)
    {
        if (value is not { Length: > 0 } || value[0] != '#')
        {
            return value;
        }

        return value.Length switch
        {
            // #RGBA -> #RRGGBBAA -> Skia #AARRGGBB
            5 => $"#{value[4]}{value[4]}{value[1]}{value[1]}{value[2]}{value[2]}{value[3]}{value[3]}",
            // #RRGGBBAA -> Skia #AARRGGBB
            9 => $"#{value.Substring(7, 2)}{value.Substring(1, 6)}",
            _ => value
        };
    }
}
