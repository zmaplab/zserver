using System;
using System.Collections.Immutable;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;

namespace ZServer.Model;

/// <summary>
/// 候选配置模型，保存解析后的定义和数据源目录。
/// </summary>
public sealed class ConfigurationModel
{
    /// <summary>创建配置模型。</summary>
    /// <param name="resourceGroups">资源组定义。</param>
    /// <param name="sources">数据源目录。</param>
    /// <param name="styleSheets">样式表，按标识索引。</param>
    /// <param name="layers">图层定义，按标识索引。</param>
    /// <param name="groups">图层组定义，按标识索引。</param>
    public ConfigurationModel(
        ImmutableDictionary<string, ResourceGroupDefinition> resourceGroups,
        SourceCatalog sources,
        ImmutableDictionary<string, StyleSheet> styleSheets,
        ImmutableDictionary<string, LayerDefinition> layers,
        ImmutableDictionary<string, LayerGroupDefinition> groups)
    {
        ResourceGroups = resourceGroups ?? throw new ArgumentNullException(nameof(resourceGroups));
        Sources = sources ?? throw new ArgumentNullException(nameof(sources));
        StyleSheets = styleSheets ?? throw new ArgumentNullException(nameof(styleSheets));
        Layers = layers ?? throw new ArgumentNullException(nameof(layers));
        Groups = groups ?? throw new ArgumentNullException(nameof(groups));
    }

    /// <summary>资源组定义。</summary>
    public ImmutableDictionary<string, ResourceGroupDefinition> ResourceGroups { get; }

    /// <summary>数据源目录。</summary>
    public SourceCatalog Sources { get; }

    /// <summary>样式表定义。</summary>
    public ImmutableDictionary<string, StyleSheet> StyleSheets { get; }

    /// <summary>图层定义。</summary>
    public ImmutableDictionary<string, LayerDefinition> Layers { get; }

    /// <summary>图层组定义。</summary>
    public ImmutableDictionary<string, LayerGroupDefinition> Groups { get; }
}
