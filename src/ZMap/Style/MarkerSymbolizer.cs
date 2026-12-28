namespace ZMap.Style;

/// <summary>点标记符号器的 V2 迁移类型。</summary>
public class MarkerSymbolizer : Symbolizer
{
    /// <summary>符号器适用于矢量数据。</summary>
    public override SymbolizerKind Kind => SymbolizerKind.Vector;
    /// <summary>标记尺寸表达式。</summary>
    public StyleValue<int?> Size { get; init; }
    /// <summary>标记图像地址表达式。</summary>
    public StyleValue<string> Uri { get; init; }
    /// <summary>标记不透明度表达式。</summary>
    public StyleValue<float?> Opacity { get; init; }
    /// <summary>标记旋转角度表达式。</summary>
    public StyleValue<float?> Rotation { get; init; }
    /// <summary>复制 V2 标记符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Symbolizer Clone()
    {
        return new MarkerSymbolizer
        {
            GeometryApplicability = GeometryApplicability,
            VisibleLimit = VisibleLimit,
            Filter = Filter,
            Size = Size,
            Uri = Uri,
            Opacity = Opacity,
            Rotation = Rotation
        };
    }
}
