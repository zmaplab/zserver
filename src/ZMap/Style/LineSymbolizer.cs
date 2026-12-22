namespace ZMap.Style;

/// <summary>线符号器的 V2 迁移类型。</summary>
public class LineSymbolizer : Symbolizer
{
    /// <summary>符号器适用于矢量数据。</summary>
    public override SymbolizerKind Kind => SymbolizerKind.Vector;
    /// <summary>线不透明度表达式。</summary>
    public StyleValue<float?> Opacity { get; set; }
    /// <summary>线图案标识。</summary>
    public StyleValue<string> Pattern { get; set; }
    /// <summary>以像素为单位的线宽。</summary>
    public StyleValue<int?> Width { get; set; }
    /// <summary>线颜色表达式。</summary>
    public StyleValue<string> Color { get; set; }
    /// <summary>破折号和间隔长度序列。</summary>
    public StyleValue<float[]> DashArray { get; set; }
    /// <summary>虚线图案偏移。</summary>
    public StyleValue<float?> DashOffset { get; set; }
    /// <summary>线段连接方式。</summary>
    public StyleValue<string> LineJoin { get; set; }
    /// <summary>线端点样式。</summary>
    public StyleValue<string> LineCap { get; set; }
    /// <summary>以像素为单位的线偏移。</summary>
    public StyleValue<double[]> Translate { get; set; }
    /// <summary>线偏移所使用的锚点。</summary>
    public StyleValue<TranslateAnchor> TranslateAnchor { get; set; }
    /// <summary>线间隔宽度表达式。</summary>
    public StyleValue<int?> GapWidth { get; set; }
    /// <summary>线的侧向偏移表达式。</summary>
    public StyleValue<int?> Offset { get; set; }
    /// <summary>线模糊半径表达式。</summary>
    public StyleValue<int?> Blur { get; set; }
    /// <summary>线渐变效果表达式。</summary>
    public StyleValue<int?> Gradient { get; set; }
    /// <summary>复制 V2 线符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Symbolizer Clone()
    {
        return new LineSymbolizer
        {
            MaxZoom = MaxZoom,
            MinZoom = MinZoom,
            ZoomUnit = ZoomUnit,
            Filter = Filter,
            Opacity = Opacity,
            Pattern = Pattern,
            Width = Width,
            Color = Color,
            DashArray = DashArray,
            DashOffset = DashOffset,
            LineJoin = LineJoin,
            LineCap = LineCap,
            Translate = Translate,
            TranslateAnchor = TranslateAnchor,
            GapWidth = GapWidth,
            Offset = Offset,
            Blur = Blur,
            Gradient = Gradient
        };
    }
}
