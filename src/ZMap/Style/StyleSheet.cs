namespace ZMap.Style;

/// <summary>
/// 表示按配置顺序组合的样式规则，并为每次请求独立计算规则命中。
/// </summary>
public sealed class StyleSheet
{
    private readonly IReadOnlyList<StyleGroup> _rules;

    /// <summary>从既有样式组创建默认样式表，组的过滤、可见性和符号顺序保持不变。</summary>
    /// <param name="rules">按绘制顺序排列的规则，不能为 null。</param>
    /// <param name="id">发布标识，临时样式表可为空。</param>
    /// <param name="name">供展示和诊断使用的名称。</param>
    /// <param name="description">样式说明。</param>
    /// <exception cref="ArgumentNullException">规则列表为 null。</exception>
    public StyleSheet(IReadOnlyList<StyleGroup> rules, string id = null, string name = null, string description = null)
    {
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        Id = id;
        Name = name;
        Description = description;
    }

    /// <summary>发布标识；未发布的临时样式表可以为空。</summary>
    public string Id { get; }

    /// <summary>供诊断和展示使用的名称。</summary>
    public string Name { get; }

    /// <summary>样式表的说明。</summary>
    public string Description { get; }

    /// <summary>取得按原有顺序排列的规则。</summary>
    public IReadOnlyList<StyleGroup> Rules => _rules;

    /// <summary>计算可见的普通规则，以及对应集合中没有普通规则命中时的 Else 规则。</summary>
    /// <param name="context">当前要素的表达式上下文，不能为 null。</param>
    /// <param name="zoom">当前缩放级别或比例尺。</param>
    /// <returns>按配置顺序排列的命中规则，包括不含符号的普通规则。</returns>
    /// <exception cref="ArgumentNullException">上下文为 null。</exception>
    /// <exception cref="InvalidOperationException">Else 规则同时配置了过滤条件。</exception>
    public IReadOnlyList<StyleGroup> MatchRules(ExpressionContext context, Zoom zoom)
    {
        ArgumentNullException.ThrowIfNull(context);
        var matches = new HashSet<StyleGroup>();
        var matchedScopes = new HashSet<object>();
        var defaultScope = new object();

        foreach (var rule in _rules)
        {
            if (rule.IsElseRule && rule.Filter != null)
                throw new InvalidOperationException($"Else rule '{rule.Name}' cannot have a filter.");
            if (!rule.IsElseRule && rule.IsVisible(zoom) && rule.Matches(context))
            {
                matches.Add(rule);
                matchedScopes.Add(rule.RuleScope ?? defaultScope);
            }
        }

        var result = new List<StyleGroup>();
        foreach (var rule in _rules)
        {
            if (matches.Contains(rule) ||
                (rule.IsElseRule && rule.IsVisible(zoom) && !matchedScopes.Contains(rule.RuleScope ?? defaultScope)))
                result.Add(rule);
        }
        return result;
    }
}
