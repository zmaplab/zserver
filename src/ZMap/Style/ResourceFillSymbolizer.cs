namespace ZMap.Style;

/// <summary>资源填充符号器的 V2 迁移类型。</summary>
public class ResourceFillSymbolizer : FillSymbolizer
{
    /// <summary>填充使用的图像资源地址。</summary>
    public StyleValue<string> Uri { get; init; }
    /// <summary>复制 V2 资源填充符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Symbolizer Clone()
    {
        return new ResourceFillSymbolizer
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
