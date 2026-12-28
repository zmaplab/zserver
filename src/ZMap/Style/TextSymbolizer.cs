namespace ZMap.Style;

/// <summary>文字符号器的 V2 迁移类型。</summary>
public class TextSymbolizer : Symbolizer
{
    /// <summary>符号器适用于矢量数据。</summary>
    public override SymbolizerKind Kind => SymbolizerKind.Vector;
    /// <summary>标签文字表达式。</summary>
    public StyleValue<string> Label { get; init; }
    /// <summary>文字颜色表达式。</summary>
    public StyleValue<string> Color { get; init; }
    /// <summary>文字平移量表达式。</summary>
    public StyleValue<double[]> Translate { get; init; }
    /// <summary>文字不透明度表达式。</summary>
    public StyleValue<float?> Opacity { get; init; }
    /// <summary>标签背景颜色表达式。</summary>
    public StyleValue<string> BackgroundColor { get; init; }
    /// <summary>标签背景不透明度表达式。</summary>
    public StyleValue<float?> BackgroundOpacity { get; init; }
    /// <summary>标签圆角半径表达式。</summary>
    public StyleValue<float?> Radius { get; init; }
    /// <summary>标签圆角颜色表达式。</summary>
    public StyleValue<string> RadiusColor { get; init; }
    /// <summary>标签圆角不透明度表达式。</summary>
    public StyleValue<float?> RadiusOpacity { get; init; }
    /// <summary>按优先顺序选择的字体名称。</summary>
    public StyleValue<List<string>> Font { get; init; }
    /// <summary>文字字号表达式。</summary>
    public StyleValue<int?> Size { get; init; }
    /// <summary>文字字重表达式。</summary>
    public StyleValue<string> Weight { get; init; }
    /// <summary>文字字形样式表达式。</summary>
    public StyleValue<string> Style { get; init; }
    /// <summary>文字对齐方式表达式。</summary>
    public StyleValue<string> Align { get; init; }
    /// <summary>文字旋转角度表达式。</summary>
    public StyleValue<float?> Rotate { get; init; }
    /// <summary>文字大小写转换方式。</summary>
    public StyleValue<TextTransform> Transform { get; init; }
    /// <summary>文字位置偏移表达式。</summary>
    public StyleValue<float[]> Offset { get; init; }
    /// <summary>文字轮廓宽度表达式。</summary>
    public StyleValue<int?> OutlineSize { get; init; }
    /// <summary>复制 V2 文字符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Symbolizer Clone()
    {
        return new TextSymbolizer
        {
            GeometryApplicability = GeometryApplicability,
            VisibleLimit = VisibleLimit,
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
