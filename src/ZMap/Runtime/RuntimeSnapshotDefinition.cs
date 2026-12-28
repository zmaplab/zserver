using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using ZMap.TileGrid;

namespace ZMap.Runtime;

/// <summary>
/// 候选构建层交付给 Engine 的不可变运行时定义；不暴露候选配置字典或数据源目录。
/// </summary>
public sealed class RuntimeSnapshotDefinition
{
    /// <summary>创建运行时快照定义。</summary>
    /// <param name="layers">按标识索引的运行时图层定义。</param>
    /// <param name="groups">按标识索引的运行时图层组定义。</param>
    /// <param name="resourcePolicy">运行时资源访问策略；可为空。</param>
    /// <param name="gridSets">候选携带的网格集合；为空时使用默认网格。</param>
    /// <param name="ownedResources">随快照生命周期释放的资源。</param>
    public RuntimeSnapshotDefinition(
        ImmutableDictionary<string, RuntimeLayerDefinition> layers,
        ImmutableDictionary<string, RuntimeLayerGroupDefinition> groups,
        RuntimeResourcePolicy resourcePolicy = null,
        IReadOnlyCollection<GridSet> gridSets = null,
        IEnumerable<IDisposable> ownedResources = null)
    {
        Layers = layers ?? throw new ArgumentNullException(nameof(layers));
        Groups = groups ?? throw new ArgumentNullException(nameof(groups));
        ResourcePolicy = resourcePolicy;
        GridSets = gridSets ?? Array.Empty<GridSet>();
        OwnedResources = ownedResources == null
            ? ImmutableArray<IDisposable>.Empty
            : ownedResources.ToImmutableArray();
    }

    /// <summary>运行时图层定义。</summary>
    public ImmutableDictionary<string, RuntimeLayerDefinition> Layers { get; }

    /// <summary>运行时图层组定义。</summary>
    public ImmutableDictionary<string, RuntimeLayerGroupDefinition> Groups { get; }

    /// <summary>运行时样式资源访问策略。</summary>
    public RuntimeResourcePolicy ResourcePolicy { get; }

    /// <summary>候选配置携带的网格集合覆盖。</summary>
    public IReadOnlyCollection<GridSet> GridSets { get; }

    /// <summary>随快照释放的资源集合。</summary>
    public ImmutableArray<IDisposable> OwnedResources { get; }
}
