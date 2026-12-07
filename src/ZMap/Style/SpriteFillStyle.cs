namespace ZMap.Style;

public class SpriteFillStyle : ResourceFillStyle
{
    public override Style Clone()
    {
        return new SpriteFillStyle
        {
            MaxZoom = MaxZoom,
            MinZoom = MinZoom,
            ZoomUnit = ZoomUnit,
            Filter = Filter,
            Antialias = Antialias,
            Opacity = Opacity,
            Pattern = Pattern,
            Color = Color,
            Translate = Translate,
            TranslateAnchor = TranslateAnchor,
            Uri = Uri
        };
    }
}
