namespace ZMap.Style;

public class TextStyle : VectorStyle
{
    public StyleValue<string> Label { get; set; }
    public StyleValue<string> Color { get; set; }
    public StyleValue<double[]> Translate { get; set; }
    public StyleValue<float?> Opacity { get; set; }
    public StyleValue<string> BackgroundColor { get; set; }
    public StyleValue<float?> BackgroundOpacity { get; set; }
    public StyleValue<float?> Radius { get; set; }
    public StyleValue<string> RadiusColor { get; set; }
    public StyleValue<float?> RadiusOpacity { get; set; }
    public StyleValue<List<string>> Font { get; set; }
    public StyleValue<int?> Size { get; set; }
    public StyleValue<string> Weight { get; set; }

    /// <summary>
    /// 斜体
    /// </summary>
    public StyleValue<string> Style { get; set; }

    public StyleValue<string> Align { get; set; }
    public StyleValue<float?> Rotate { get; set; }
    public StyleValue<TextTransform> Transform { get; set; }
    public StyleValue<float[]> Offset { get; set; }
    public StyleValue<int?> OutlineSize { get; set; }

    public override Style Clone()
    {
        return new TextStyle
        {
            MaxZoom = MaxZoom,
            MinZoom = MinZoom,
            ZoomUnit = ZoomUnit,
            Filter = Filter,
            Label = Label,
            Color = Color,
            Translate = Translate,
            Opacity = Opacity,
            BackgroundColor = BackgroundColor,
            BackgroundOpacity = BackgroundOpacity,
            Radius = Radius,
            RadiusColor = RadiusColor,
            RadiusOpacity = RadiusOpacity,
            Font = Font,
            Size = Size,
            Weight = Weight,
            Style = Style,
            Align = Align,
            Rotate = Rotate,
            Transform = Transform,
            Offset = Offset,
            OutlineSize = OutlineSize
        };
    }
}
