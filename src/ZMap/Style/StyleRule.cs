using System.Collections.Immutable;

namespace ZMap.Style;

/// <summary>
/// V2 不可变样式规则的迁移实现。
/// </summary>
public sealed class StyleRule : IVisibleLimit
{
    /// <summary>规则标识。</summary>
    public string Id { get; set; }

    /// <summary>规则名称。</summary>
    public string Name { get; set; }

    /// <summary>规则说明。</summary>
    public string Description { get; set; }

    /// <summary>SLD NamedLayer 原始名称。</summary>
    public string SldLayerName { get; set; }

    /// <summary>规则级过滤表达式。</summary>
    public StyleValue<bool?> Filter { get; set; }

    /// <summary>最小显示范围。</summary>
    public double MinZoom { get; set; }

    /// <summary>最大显示范围。</summary>
    public double MaxZoom { get; set; }

    /// <summary>显示范围单位。</summary>
    public ZoomUnits ZoomUnit { get; set; }

    /// <summary>几何类型元数据。</summary>
    public string GeometryKind { get; set; }

    /// <summary>是否为 Else 规则。</summary>
    public bool ElseRule { get; set; }

    /// <summary>规则作用域；空值为默认作用域。</summary>
    public string Scope { get; set; }

    /// <summary>旧 SLD/JSON 作用域对象的迁移期身份。</summary>
    internal object LegacyScope { get; set; }

    /// <summary>按配置顺序保存的不可变符号器集合。</summary>
    public ImmutableArray<Symbolizer> Symbolizers { get; set; } = ImmutableArray<Symbolizer>.Empty;

    /// <summary>判断规则是否匹配当前上下文。</summary>
    /// <param name="context">表达式上下文；不得为 null。</param>
    /// <returns>规则是否匹配。</returns>
    public bool Matches(ExpressionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Filter?.Evaluate(context) != false;
    }

    /// <summary>判断规则是否匹配当前要素。</summary>
    /// <param name="feature">空间要素；不得为 null。</param>
    /// <returns>规则是否匹配。</returns>
    public bool Matches(Feature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        return Matches(new ExpressionContext(feature));
    }

    /// <summary>复制规则和有序符号器。</summary>
    /// <returns>独立的规则副本。</returns>
    /// <exception cref="InvalidOperationException">符号器为空或复制实现未返回独立对象。</exception>
    /// <exception cref="NotSupportedException">符号器不支持创建独立副本。</exception>
    [Obsolete("Use shared immutable StyleRule instances.")]
    public StyleRule Clone()
    {
        return CloneForRuntime();
    }

    /// <summary>复制已规范化的运行时规则，仅保留 V2 符号器集合。</summary>
    /// <returns>与原规则互不共享符号器对象的 V2 副本。</returns>
    /// <exception cref="InvalidOperationException">符号器未初始化或复制结果不合法。</exception>
    /// <exception cref="NotSupportedException">符号器不支持创建独立副本。</exception>
    internal StyleRule CloneForRuntime()
    {
        if (Symbolizers.IsDefault)
            throw new InvalidOperationException("Style rule symbolizers are not initialized.");
        return CopyWithSymbolizers(Symbolizers.Select(CloneSymbolizer).ToImmutableArray());
    }

    private StyleRule CopyWithSymbolizers(ImmutableArray<Symbolizer> symbols)
    {
        // 规则级过滤、可见范围和作用域保持不变，符号器由调用方提供独立副本。
        return new StyleRule
        {
            Id = Id,
            Name = Name,
            Description = Description,
            SldLayerName = SldLayerName,
            Filter = Filter,
            MinZoom = MinZoom,
            MaxZoom = MaxZoom,
            ZoomUnit = ZoomUnit,
            GeometryKind = GeometryKind,
            ElseRule = ElseRule,
            Scope = Scope,
            LegacyScope = LegacyScope,
            Symbolizers = symbols
        };
    }

    private static Symbolizer CloneSymbolizer(Symbolizer symbolizer)
    {
        if (symbolizer == null)
            throw new InvalidOperationException("A style rule contains a null symbolizer.");
        var clone = symbolizer.CloneForSnapshot();
        if (clone == null || ReferenceEquals(clone, symbolizer))
            throw new InvalidOperationException("A symbolizer clone must be a distinct non-null object.");
        return clone;
    }
}
