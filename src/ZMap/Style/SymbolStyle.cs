namespace ZMap.Style;

[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global")]
public class SymbolStyle : VectorStyle
{
    public StyleValue<int?> Size { get; set; }
    public StyleValue<string> Uri { get; set; }
    public StyleValue<float?> Opacity { get; set; }
    public StyleValue<float?> Rotation { get; set; }

    public override Style Clone()
    {
        return new SymbolStyle
        {
            MaxZoom = MaxZoom,
            MinZoom = MinZoom,
            ZoomUnit = ZoomUnit,
            Filter = Filter,
            Size = Size,
            Uri = Uri,
            Opacity = Opacity,
            Rotation = Rotation
        };
    }
}
