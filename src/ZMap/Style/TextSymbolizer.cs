namespace ZMap.Style;

/// <summary>文字符号器的 V2 迁移类型。</summary>
public class TextSymbolizer : TextStyle
{
    /// <summary>复制 V2 文字符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Style Clone()
    {
        return new TextSymbolizer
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
