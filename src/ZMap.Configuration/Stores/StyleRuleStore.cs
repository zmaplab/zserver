using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using ZMap.Configuration.Migration;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Configuration.Stores;

/// <summary>
/// V2 样式规则 Store 适配器。
/// </summary>
/// <remarks>
/// 旧 JSON 使用临时解析器校验并转换；发布后只保留 V2 规则，
/// 失败的刷新不会替换已发布的规则集合。
/// </remarks>
public sealed class StyleRuleStore : IStyleRuleStore
{
    private sealed record RuleSnapshot(
        ImmutableArray<StyleRule> Ordered,
        ImmutableDictionary<string, StyleRule> ByName);

    private RuleSnapshot _rules = new(ImmutableArray<StyleRule>.Empty,
        ImmutableDictionary.Create<string, StyleRule>(StringComparer.Ordinal));

    /// <summary>刷新旧 JSON 并发布 V2 规则快照。</summary>
    /// <param name="configurations">配置文档集合；不得为 null。</param>
    /// <returns>完成的刷新任务。</returns>
    /// <exception cref="ArgumentNullException">配置文档集合为 null。</exception>
    /// <exception cref="InvalidOperationException">旧样式规则无法解析或校验。</exception>
    public async Task RefreshAsync(List<JObject> configurations)
    {
        await RefreshAsync(configurations, null);
    }

    /// <summary>使用候选配置共享的文件访问策略刷新旧样式。</summary>
    /// <param name="configurations">配置文档集合。</param>
    /// <param name="resourcePolicy">样式资源文件访问策略。</param>
    public async Task RefreshAsync(List<JObject> configurations, SourceFilePolicy resourcePolicy)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        var parser = new LegacyStyleJsonParser(resourcePolicy);
        var parsed = await parser.ParseAsync(configurations);
        var ordered = parsed.Select(rule => rule.CloneForRuntime()).ToImmutableArray();
        var next = new RuleSnapshot(ordered,
            ordered.ToImmutableDictionary(rule => rule.Name, StringComparer.Ordinal));
        Volatile.Write(ref _rules, next);
    }

    /// <summary>按名称获取 V2 规则。</summary>
    /// <param name="name">规则名称；不得为空。</param>
    /// <returns>转换后的 V2 规则；不存在时返回空值。</returns>
    /// <exception cref="ArgumentNullException">规则名称为 null。</exception>
    public ValueTask<StyleRule> FindAsync(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var rules = Volatile.Read(ref _rules);
        return new ValueTask<StyleRule>(rules.ByName.TryGetValue(name, out var rule) ? rule.CloneForRuntime() : null);
    }

    /// <summary>获取全部 V2 规则。</summary>
    /// <returns>转换后的 V2 规则列表。</returns>
    public ValueTask<List<StyleRule>> GetAllAsync()
    {
        var rules = Volatile.Read(ref _rules);
        return new ValueTask<List<StyleRule>>(rules.Ordered.Select(rule => rule.CloneForRuntime()).ToList());
    }

}
