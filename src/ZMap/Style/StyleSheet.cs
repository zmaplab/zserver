using System.Collections.Immutable;

namespace ZMap.Style;

/// <summary>
/// V2 样式表，保存有序规则；仅对 SLD 导入规则保留内部 Else 作用域。
/// </summary>
public sealed class StyleSheet
{
    /// <summary>创建 V2 样式表。</summary>
    /// <param name="rules">有序规则；不得为 null。</param>
    /// <param name="id">样式表标识。</param>
    /// <param name="name">样式表名称。</param>
    /// <param name="description">样式表说明。</param>
    /// <exception cref="ArgumentNullException">规则集合为 null。</exception>
    /// <exception cref="ArgumentException">规则类型或符号器无效。</exception>
    public StyleSheet(IEnumerable<StyleRule> rules, string id = null, string name = null, string description = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        Rules = ConvertRules(rules).ToImmutableArray();
        Id = id;
        Name = name;
        Description = description;
    }

    /// <summary>样式表标识。</summary>
    public string Id { get; }

    /// <summary>样式表名称。</summary>
    public string Name { get; }

    /// <summary>样式表说明。</summary>
    public string Description { get; }

    /// <summary>有序不可变规则集合。</summary>
    public ImmutableArray<StyleRule> Rules { get; }

    /// <summary>
    /// 按顺序返回命中的规则；SLD 导入规则按内部作用域兼容 ElseFilter。
    /// </summary>
    /// <param name="context">当前表达式上下文；不得为 null。</param>
    /// <param name="zoom">当前缩放值。</param>
    /// <returns>按原配置顺序返回的规则。</returns>
    public ImmutableArray<StyleRule> MatchRules(ExpressionContext context, Zoom zoom)
    {
        ArgumentNullException.ThrowIfNull(context);
        var matched = new HashSet<StyleRule>();
        var legacyScopes = new HashSet<object>();
        var ordinaryMatched = false;

        foreach (var rule in Rules)
        {
            if (!rule.ElseRule && rule.IsVisible(zoom))
            {
                bool matches;
                try
                {
                    matches = rule.Matches(context);
                }
                catch (StyleEvaluationException exception)
                {
                    throw new StyleRuleEvaluationException(rule.Id, exception.Code);
                }

                if (matches)
                {
                    matched.Add(rule);
                    if (rule.LegacyScope == null)
                        ordinaryMatched = true;
                    else
                        legacyScopes.Add(rule.LegacyScope);
                }
            }
        }

        var result = ImmutableArray.CreateBuilder<StyleRule>();
        foreach (var rule in Rules)
        {
            if (matched.Contains(rule) ||
                (rule.ElseRule && rule.IsVisible(zoom) &&
                 (rule.LegacyScope == null
                     ? !ordinaryMatched && legacyScopes.Count == 0
                     : !legacyScopes.Contains(rule.LegacyScope))))
            {
                result.Add(rule);
            }
        }

        return result.ToImmutable();
    }

    private static IEnumerable<StyleRule> ConvertRules(IEnumerable<StyleRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var rule in rules)
        {
            if (rule == null)
                throw new ArgumentException("Style sheet rules must not contain null.", nameof(rules));
            if (rule.ElseRule && rule.Filter != null)
                throw new InvalidOperationException($"Else rule '{rule.Name}' cannot have a filter.");
            if (rule.VisibleLimit.HasValue)
                Model.ModelValidation.ValidateVisibleLimit(rule.VisibleLimit.Value, $"rules[{rule.Id}].visibleLimit");
            var normalized = rule.Symbolizers.IsDefault
                ? rule.CopyWithSymbolizers(ImmutableArray<Symbolizer>.Empty)
                : rule;
            if (normalized.Symbolizers.Any(symbolizer => symbolizer == null))
                throw new ArgumentException("Style sheet rules must not contain null symbolizers.", nameof(rules));
            foreach (var symbolizer in normalized.Symbolizers)
            {
                if (symbolizer.VisibleLimit.HasValue)
                    Model.ModelValidation.ValidateVisibleLimit(symbolizer.VisibleLimit.Value, $"rules[{rule.Id}].symbolizer.visibleLimit");
            }
            yield return normalized;
        }
    }
}
