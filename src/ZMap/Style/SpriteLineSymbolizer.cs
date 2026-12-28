namespace ZMap.Style;

/// <summary>Sprite 线符号器的 V2 迁移类型。</summary>
public class SpriteLineSymbolizer : LineSymbolizer
{
    /// <summary>线条使用的图像资源地址。</summary>
    public StyleValue<string> Uri { get; init; }
    /// <summary>复制 V2 Sprite 线符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Symbolizer Clone()
    {
        return new SpriteLineSymbolizer
        {
            GeometryApplicability = GeometryApplicability,
            VisibleLimit = VisibleLimit,
            Filter = Filter,
            Opacity = Opacity,
            Pattern = Pattern,
            Color = Color,
            Width = Width,
            DashArray = DashArray,
            DashOffset = DashOffset,
            LineJoin = LineJoin,
            LineCap = LineCap,
            Translate = Translate,
            TranslateAnchor = TranslateAnchor,
            GapWidth = GapWidth,
            Offset = Offset,
            Blur = Blur,
            Gradient = Gradient,
            Uri = Uri
        };
    }
}
