namespace ZMap.Style;

/// <summary>Sprite 填充符号器的 V2 迁移类型。</summary>
public class SpriteFillSymbolizer : ResourceFillSymbolizer
{
    /// <summary>复制 V2 Sprite 填充符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Symbolizer Clone()
    {
        return new SpriteFillSymbolizer
        {
            GeometryApplicability = GeometryApplicability,
            VisibleLimit = VisibleLimit,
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
