using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using ZMap.Style;

namespace ZServer.Store;

/// <summary>
/// V2 样式规则 Store 适配器。
/// </summary>
/// <remarks>
/// 当前阶段复用旧 JSON 校验和解析器，再在发布边界转换为不可变
/// <see cref="StyleRule"/>；Layer 迁移完成后将删除内部旧 Store 依赖。
/// </remarks>
public sealed class StyleRuleStore : IStyleRuleStore
{
    private readonly StyleGroupStore _legacyStore = new();

    /// <summary>刷新旧 JSON 并发布 V2 规则快照。</summary>
    /// <param name="configurations">配置文档集合；不得为 null。</param>
    /// <returns>完成的刷新任务。</returns>
    public async Task RefreshAsync(List<JObject> configurations)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        await _legacyStore.RefreshAsync(configurations);
    }

    /// <summary>按名称获取 V2 规则。</summary>
    /// <param name="name">规则名称；不得为空。</param>
    /// <returns>转换后的 V2 规则；不存在时返回空值。</returns>
    public async ValueTask<StyleRule> FindAsync(string name)
    {
        var legacy = await _legacyStore.FindAsync(name);
        return legacy == null ? null : Convert(legacy);
    }

    /// <summary>获取全部 V2 规则。</summary>
    /// <returns>转换后的 V2 规则列表。</returns>
    public async ValueTask<List<StyleRule>> GetAllAsync()
    {
        var legacy = await _legacyStore.GetAllAsync();
        return legacy.Select(Convert).ToList();
    }

    private static StyleRule Convert(StyleGroup legacy)
    {
        var styles = legacy.Styles ?? [];
        var symbolizers = styles.Cast<Symbolizer>().ToImmutableArray();
        return new StyleRule
        {
            Id = legacy.Name,
            Name = legacy.Name,
            Description = legacy.Description,
            SldLayerName = legacy.SldLayerName,
            Filter = legacy.Filter,
            MinZoom = legacy.MinZoom,
            MaxZoom = legacy.MaxZoom,
            ZoomUnit = legacy.ZoomUnit,
            ElseRule = legacy.IsElseRule,
            Scope = legacy.RuleScope?.ToString(),
            Symbolizers = symbolizers,
            Styles = styles
        };
    }
}
