using System.Collections.Immutable;
using ZMap.Model;
using ZMap.TileGrid;

namespace ZMap.Configuration;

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
    /// <param name="styleMigrationDiagnostics">旧样式的来源与身份映射；默认表示无迁移记录。</param>
    /// <param name="gridSets">与候选配置同版本的瓦片网格集合；为空时不携带自定义覆盖。</param>
    public ConfigurationModel(
        ImmutableDictionary<string, ResourceGroupDefinition> resourceGroups,
        SourceCatalog sources,
        ImmutableDictionary<string, StyleSheet> styleSheets,
        ImmutableDictionary<string, LayerDefinition> layers,
        ImmutableDictionary<string, LayerGroupDefinition> groups,
        ImmutableArray<StyleMigrationDiagnostic> styleMigrationDiagnostics = default,
        IReadOnlyCollection<GridSet> gridSets = null)
    {
        ResourceGroups = resourceGroups ?? throw new ArgumentNullException(nameof(resourceGroups));
        Sources = sources ?? throw new ArgumentNullException(nameof(sources));
        StyleSheets = styleSheets ?? throw new ArgumentNullException(nameof(styleSheets));
        Layers = layers ?? throw new ArgumentNullException(nameof(layers));
        Groups = groups ?? throw new ArgumentNullException(nameof(groups));
        StyleMigrationDiagnostics = styleMigrationDiagnostics.IsDefault
            ? ImmutableArray<StyleMigrationDiagnostic>.Empty : styleMigrationDiagnostics;
        GridSets = gridSets?.ToArray() ?? Array.Empty<GridSet>();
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

    /// <summary>样式导入和合并的有序来源记录，随候选配置及快照保留。</summary>
    public ImmutableArray<StyleMigrationDiagnostic> StyleMigrationDiagnostics { get; }

    /// <summary>候选配置解析出的瓦片网格集合；为空时由运行时快照使用默认网格。</summary>
    public IReadOnlyList<GridSet> GridSets { get; }

    /// <summary>样式资源复用的候选快照文件访问策略。</summary>
    public SourceFilePolicy StyleResourcePolicy => Sources.FilePolicy;
}
