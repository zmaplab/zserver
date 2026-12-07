namespace ZMap.Style;

public class StyleGroup : IVisibleLimit
{
    /// <summary>SLD NamedLayer 的原始名称；非 SLD 规则为空。</summary>
    public string SldLayerName { get; set; }
    /// <summary>是否仅在同一规则集合中没有普通规则命中时生效。</summary>
    public bool IsElseRule { get; set; }

    /// <summary>Else 规则所属的规则集合；空值表示默认集合。</summary>
    public object RuleScope { get; set; }

    public StyleValue<bool?> Filter { get; set; }

    /// <summary>
    /// 样式组名称
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// 描述
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// 最小显示范围
    /// </summary>
    public double MinZoom { get; set; }

    /// <summary>
    /// 最大显示范围
    /// </summary>
    public double MaxZoom { get; set; }

    /// <summary>
    /// 显示范围单位: 缩放级别、比例尺
    /// </summary>
    public ZoomUnits ZoomUnit { get; set; }

    /// <summary>
    /// 样式列表
    /// </summary>
    public List<Style> Styles { get; set; } = new();

    public StyleGroup Clone()
    {
        var styleGroup = new StyleGroup
        {
            Filter = Filter,
            Name = Name,
            Description = Description,
            MinZoom = MinZoom,
            MaxZoom = MaxZoom,
            ZoomUnit = ZoomUnit,
            IsElseRule = IsElseRule,
            RuleScope = RuleScope,
            SldLayerName = SldLayerName
        };

        foreach (var style in Styles)
        {
            styleGroup.Styles.Add(style.Clone());
        }

        return styleGroup;
    }

    /// <summary>
    /// 判断当前 Feature 是否满足样式组过滤条件。
    /// </summary>
    /// <param name="feature">待判断的 Feature。</param>
    /// <returns>过滤条件未配置或结果不是 false 时返回 true。</returns>
    public bool Matches(ExpressionContext context)
    {
        return Filter?.Evaluate(context) != false;
    }

    /// <summary>
    /// 使用 Feature 判断样式组是否匹配。
    /// </summary>
    /// <param name="feature">待判断的空间要素。</param>
    /// <returns>样式组过滤条件是否匹配。</returns>
    public bool Matches(Feature feature)
    {
        return Matches(new ExpressionContext(feature));
    }

}
