namespace ZMap.Style;

/// <summary>面填充符号器的 V2 迁移类型。</summary>
public class FillSymbolizer : Symbolizer
{
    /// <summary>符号器适用于矢量数据。</summary>
    public override SymbolizerKind Kind => SymbolizerKind.Vector;
    /// <summary>是否对填充边缘抗锯齿，默认为 true。</summary>
    public bool Antialias { get; init; } = true;
    /// <summary>填充不透明度表达式，默认完全不透明。</summary>
    public StyleValue<float?> Opacity { get; init; }
    /// <summary>填充图案标识，未指定时使用颜色。</summary>
    public StyleValue<string> Pattern { get; init; }
    /// <summary>填充颜色表达式。</summary>
    public StyleValue<string> Color { get; init; }
    /// <summary>以像素为单位的填充偏移。</summary>
    public StyleValue<double[]> Translate { get; init; }
    /// <summary>填充偏移所使用的锚点。</summary>
    public StyleValue<TranslateAnchor?> TranslateAnchor { get; init; }
    /// <summary>复制 V2 面符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Symbolizer Clone()
    {
        return new FillSymbolizer
        {
            GeometryApplicability = GeometryApplicability,
            VisibleLimit = VisibleLimit,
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
