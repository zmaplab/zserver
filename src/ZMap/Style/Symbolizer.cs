namespace ZMap.Style;

/// <summary>
/// 样式符号的不可变模型基类。
/// </summary>
/// <remarks>
/// 旧版 <see cref="Style"/> 暂时继承此类型作为迁移适配；旧类型删除前，
/// 具体符号属性会逐步迁移为 init-only 属性。
/// </remarks>
public abstract class Symbolizer : IVisibleLimit
{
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
}
