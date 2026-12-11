using System.Collections.Immutable;

namespace ZMap.Style;

/// <summary>
/// V2 不可变样式规则的迁移实现。
/// </summary>
/// <remarks>
/// <see cref="Styles"/> 是旧渲染路径的兼容视图；新渲染路径使用
/// <see cref="Symbolizers"/>，并在后续阶段移除旧视图。
/// </remarks>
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

    /// <summary>旧代码使用的 ElseRule 别名。</summary>
    [Obsolete("Use ElseRule.")]
    public bool IsElseRule
    {
        get => ElseRule;
        init => ElseRule = value;
    }

    /// <summary>旧代码使用的作用域别名。</summary>
    [Obsolete("Use Scope.")]
    public object RuleScope
    {
        get => Scope;
        init => Scope = value?.ToString();
    }

    /// <summary>旧渲染路径读取的可变样式列表视图。</summary>
    [Obsolete("Use Symbolizers.")]
    public List<Style> Styles { get; set; } = [];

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

    /// <summary>返回旧渲染路径使用的符号列表。</summary>
    internal IReadOnlyList<Style> GetLegacyStyles()
    {
        return Styles;
    }

    /// <summary>把迁移规则转换为旧图层使用的规则对象。</summary>
    /// <returns>包含兼容样式列表的旧规则。</returns>
    [Obsolete("Use StyleRule directly.")]
    internal StyleGroup ToLegacy()
    {
        return new StyleGroup
        {
            SldLayerName = SldLayerName,
            IsElseRule = ElseRule,
            RuleScope = LegacyScope ?? Scope,
            Filter = Filter,
            Name = Name,
            Description = Description,
            MinZoom = MinZoom,
            MaxZoom = MaxZoom,
            ZoomUnit = ZoomUnit,
            Styles = Styles
        };
    }

    /// <summary>兼容旧图层复制流程，复制规则及其旧符号状态。</summary>
    /// <returns>独立的规则副本。</returns>
    [Obsolete("Use shared immutable StyleRule instances.")]
    public StyleRule Clone()
    {
        var styles = Styles.Select(style => style.Clone()).ToList();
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
            Styles = styles,
            Symbolizers = styles.Cast<Symbolizer>().ToImmutableArray()
        };
    }
}
