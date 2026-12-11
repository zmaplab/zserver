namespace ZMap.Style;

/// <summary>面填充符号器的 V2 迁移类型。</summary>
public class FillSymbolizer : FillStyle
{
    /// <summary>复制 V2 面符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Style Clone()
    {
        return new FillSymbolizer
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
            TranslateAnchor = TranslateAnchor
        };
    }
}
