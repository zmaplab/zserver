namespace ZMap.Style;

public class SpriteLineStyle : LineStyle
{
    public StyleValue<string> Uri { get; set; }

    public override Style Clone()
    {
        return new SpriteLineStyle
        {
            MaxZoom = MaxZoom,
            MinZoom = MinZoom,
            ZoomUnit = ZoomUnit,
            Filter = Filter,
            Opacity = Opacity,
            Pattern = Pattern,
            Color = Color,
            Translate = Translate,
            TranslateAnchor = TranslateAnchor,
            Width = Width,
            DashArray = DashArray,
            DashOffset = DashOffset,
            LineJoin = LineJoin,
            LineCap = LineCap,
            GapWidth = GapWidth,
            Offset = Offset,
            Blur = Blur,
            Gradient = Gradient,
            Uri = Uri
        };
    }
}
