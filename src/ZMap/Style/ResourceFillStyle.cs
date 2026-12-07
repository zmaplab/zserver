namespace ZMap.Style;

public class ResourceFillStyle : FillStyle
{
    public StyleValue<string> Uri { get; set; }

    public override Style Clone()
    {
        return new ResourceFillStyle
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
