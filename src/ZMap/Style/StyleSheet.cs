using System.Collections.Immutable;

namespace ZMap.Style;

/// <summary>
/// V2 不可变样式表，保存有序规则并按 Scope 计算 Else 规则。
/// </summary>
public sealed class StyleSheet
{
    /// <summary>创建 V2 样式表。</summary>
    /// <param name="rules">有序规则；不得为 null。</param>
    /// <param name="id">样式表标识。</param>
    /// <param name="name">样式表名称。</param>
    /// <param name="description">样式表说明。</param>
    public StyleSheet(IEnumerable<object> rules, string id = null, string name = null, string description = null)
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
    /// 按顺序返回普通命中规则，并为未命中的 Scope 补充 Else 规则。
    /// </summary>
    /// <param name="context">当前表达式上下文；不得为 null。</param>
    /// <param name="zoom">当前缩放值。</param>
    /// <returns>按原配置顺序返回的规则。</returns>
    public ImmutableArray<StyleRule> MatchRules(ExpressionContext context, Zoom zoom)
    {
        ArgumentNullException.ThrowIfNull(context);
        var matched = new HashSet<StyleRule>();
        var scopes = new HashSet<object>();

        foreach (var rule in Rules)
        {
            if (rule.ElseRule && rule.Filter != null)
            {
                throw new InvalidOperationException($"Else rule '{rule.Name}' cannot have a filter.");
            }

            if (!rule.ElseRule && rule.IsVisible(zoom) && rule.Matches(context))
            {
                matched.Add(rule);
                scopes.Add(rule.LegacyScope ?? (object)(rule.Scope ?? string.Empty));
            }
        }

        var result = ImmutableArray.CreateBuilder<StyleRule>();
        foreach (var rule in Rules)
        {
            if (matched.Contains(rule) ||
                (rule.ElseRule && rule.IsVisible(zoom) &&
                 !scopes.Contains(rule.LegacyScope ?? (object)(rule.Scope ?? string.Empty))))
            {
                result.Add(rule);
            }
        }

        return result.ToImmutable();
    }

    private static IEnumerable<StyleRule> ConvertRules(IEnumerable<object> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var item in rules)
        {
            if (item is StyleRule rule)
            {
                yield return rule;
                continue;
            }

            if (item is not StyleGroup legacy)
            {
                throw new ArgumentException("Style sheet rules must not contain null.", nameof(rules));
            }

            var styles = legacy.Styles ?? [];
            yield return new StyleRule
            {
                Name = legacy.Name,
                Description = legacy.Description,
                SldLayerName = legacy.SldLayerName,
                Filter = legacy.Filter,
                MinZoom = legacy.MinZoom,
                MaxZoom = legacy.MaxZoom,
                ZoomUnit = legacy.ZoomUnit,
                ElseRule = legacy.IsElseRule,
                Scope = legacy.RuleScope?.ToString(),
                LegacyScope = legacy.RuleScope,
                Styles = styles,
                Symbolizers = styles.Cast<Symbolizer>().ToImmutableArray()
            };
        }
    }
}
