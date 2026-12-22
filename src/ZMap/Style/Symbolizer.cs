namespace ZMap.Style;

/// <summary>符号器适用的数据形态，用于发布样式与数据源之间的兼容性检查。</summary>
public enum SymbolizerKind
{
    /// <summary>未声明数据形态，运行时不能判断其与数据源的兼容性。</summary>
    Unspecified,
    /// <summary>适用于矢量要素。</summary>
    Vector,
    /// <summary>适用于栅格影像或影像瓦片。</summary>
    Raster
}

/// <summary>
/// 样式符号的不可变模型基类。
/// </summary>
public abstract class Symbolizer : IVisibleLimit
{
    /// <summary>符号器适用的数据形态；自定义类型可重写此属性。</summary>
    public virtual SymbolizerKind Kind => SymbolizerKind.Unspecified;

    /// <summary>符号级过滤表达式。</summary>
    public StyleValue<bool?> Filter { get; set; }

    /// <summary>最小显示范围。</summary>
    public double MinZoom { get; set; }

    /// <summary>最大显示范围。</summary>
    public double MaxZoom { get; set; }

    /// <summary>显示范围单位。</summary>
    public ZoomUnits ZoomUnit { get; set; }

    /// <summary>判断符号是否匹配当前表达式上下文。</summary>
    /// <param name="context">当前表达式上下文；不得为 null。</param>
    /// <returns>没有过滤条件或过滤结果不是 false 时返回 true。</returns>
    public bool Matches(ExpressionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Filter?.Evaluate(context) != false;
    }

    /// <summary>判断符号是否匹配当前要素。</summary>
    /// <param name="feature">当前要素；不得为 null。</param>
    /// <returns>符号是否匹配。</returns>
    public bool Matches(Feature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        return Matches(new ExpressionContext(feature));
    }

    /// <summary>创建具有相同渲染属性的独立符号器。</summary>
    /// <returns>可独立修改的符号器副本。</returns>
    /// <exception cref="NotSupportedException">具体符号器未实现复制。</exception>
    public virtual Symbolizer Clone() =>
        throw new NotSupportedException($"Symbolizer type '{GetType().Name}' cannot be copied.");

    /// <summary>创建可独立修改的符号器副本，供规则快照使用。</summary>
    /// <returns>包含相同渲染属性的独立非空符号器；不得返回当前对象。</returns>
    /// <exception cref="NotSupportedException">符号器类型尚未实现复制。</exception>
    protected internal virtual Symbolizer CloneForSnapshot()
    {
        return Clone();
    }
}
