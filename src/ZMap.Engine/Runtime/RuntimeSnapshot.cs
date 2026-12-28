using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using ZMap.Infrastructure;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.TileGrid;

namespace ZMap.Engine.Runtime;

/// <summary>
/// 带版本号的不可变运行时对象图；持有 Engine-facing 运行时契约与已构建图层/图层组。
/// </summary>
public sealed class RuntimeSnapshot : IDisposable
{
    private readonly object _resourceGate = new();
    private readonly List<IDisposable> _resources = [];
    private readonly ImmutableArray<IDisposable> _ownedResources;
    private readonly ImmutableArray<RuntimeGridSet> _runtimeGridSets;
    private readonly ImmutableDictionary<string, RuntimeGridSet> _runtimeGridSetsByName;
    private int _disposed;

    /// <summary>创建运行时快照。</summary>
    /// <param name="version">快照版本。</param>
    /// <param name="definition">Engine-facing 运行时定义。</param>
    /// <param name="layers">已构建的运行时图层。</param>
    /// <param name="groups">已构建的运行时图层组。</param>
    /// <param name="gridSets">可选网格集合覆盖；为空时使用定义携带的网格。</param>
    /// <param name="unavailableSources">候选构建期间隔离的数据源标识。</param>
    public RuntimeSnapshot(
        long version,
        RuntimeSnapshotDefinition definition,
        ImmutableDictionary<string, RuntimeLayer> layers,
        ImmutableDictionary<string, RuntimeLayerGroup> groups,
        IEnumerable<GridSet> gridSets = null,
        IEnumerable<string> unavailableSources = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Version = version;
        ResourcePolicy = definition.ResourcePolicy;
        StyleResourcePolicy = definition.ResourcePolicy?.FilePolicy;
        Layers = layers ?? throw new ArgumentNullException(nameof(layers));
        Groups = groups ?? throw new ArgumentNullException(nameof(groups));
        var effectiveGridSets = gridSets ?? (definition.GridSets is { Count: > 0 } ? definition.GridSets : null);
        GridSetDefinitions = (effectiveGridSets ?? DefaultGridSets.All)
            .Select(CloneGridSet)
            .ToImmutableDictionary(grid => grid.Name, StringComparer.Ordinal);
        _runtimeGridSets = GridSetDefinitions.Values.Select(grid => new RuntimeGridSet(grid)).ToImmutableArray();
        _runtimeGridSetsByName = _runtimeGridSets.ToImmutableDictionary(grid => grid.Name, StringComparer.Ordinal);
        _ownedResources = definition.OwnedResources.IsDefaultOrEmpty
            ? ImmutableArray<IDisposable>.Empty
            : definition.OwnedResources;
        UnavailableSources = unavailableSources?.ToImmutableHashSet(StringComparer.Ordinal) ??
                             ImmutableHashSet<string>.Empty;
    }

    /// <summary>快照版本。</summary>
    public long Version { get; }

    /// <summary>首次加载期间暂不可用的数据源标识；完整快照为空集合。</summary>
    public ImmutableHashSet<string> UnavailableSources { get; internal set; } = ImmutableHashSet<string>.Empty;

    /// <summary>运行时资源访问策略。</summary>
    public RuntimeResourcePolicy ResourcePolicy { get; }

    /// <summary>样式资源复用当前快照的数据源文件访问策略。</summary>
    public SourceFilePolicy StyleResourcePolicy { get; }

    /// <summary>运行时图层。</summary>
    public ImmutableDictionary<string, RuntimeLayer> Layers { get; }

    /// <summary>运行时图层组。</summary>
    public ImmutableDictionary<string, RuntimeLayerGroup> Groups { get; }

    /// <summary>已复制隔离的网格集合定义；仅用于构建只读网格视图。</summary>
    private ImmutableDictionary<string, GridSet> GridSetDefinitions { get; }

    /// <summary>获取按快照发布顺序排列的只读网格集视图。</summary>
    /// <returns>与快照同生命周期的只读网格集集合。</returns>
    public IReadOnlyList<RuntimeGridSet> GetGridSets() => _runtimeGridSets;

    /// <summary>按名称查找只读网格集视图。</summary>
    /// <param name="name">网格集名称；为空或不存在时返回 false。</param>
    /// <param name="gridSet">匹配的只读网格集；未找到时为 null。</param>
    /// <returns>网格集存在时为 true。</returns>
    public bool TryGetGridSet(string name, out RuntimeGridSet gridSet)
    {
        if (string.IsNullOrEmpty(name))
        {
            gridSet = null;
            return false;
        }

        return _runtimeGridSetsByName.TryGetValue(name, out gridSet);
    }

    // GridSet、Grid 和 Envelope 均可变；发布前复制，避免外部引用修改快照。
    private static GridSet CloneGridSet(GridSet source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var copy = new GridSet
        {
            Name = source.Name,
            SRID = source.SRID,
            TileWidth = source.TileWidth,
            TileHeight = source.TileHeight,
            YBaseToggle = source.YBaseToggle,
            YCoordinateFirst = source.YCoordinateFirst,
            ScaleWarning = source.ScaleWarning,
            MetersPerUnit = source.MetersPerUnit,
            PixelSize = source.PixelSize,
            Extent = source.Extent?.Copy(),
            ResolutionsPreserved = source.ResolutionsPreserved
        };
        foreach (var grid in source.GridLevels.Values)
        {
            copy.AppendGrid(new Grid(grid.Index)
            {
                Name = grid.Name,
                NumTilesWidth = grid.NumTilesWidth,
                NumTilesHeight = grid.NumTilesHeight,
                Resolution = grid.Resolution,
                ScaleDenominator = grid.ScaleDenominator,
                Height = grid.Height,
                Width = grid.Width
            });
        }
        return copy;
    }

    /// <summary>为快照附加由调用方拥有的资源；资源在最后一个租约释放快照时释放。</summary>
    /// <param name="resource">随快照生命周期释放的资源；不得为 null。</param>
    /// <exception cref="ArgumentNullException">资源为 null。</exception>
    /// <exception cref="ObjectDisposedException">快照已经释放。</exception>
    public void AttachResource(IDisposable resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        lock (_resourceGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                ResourceDisposal.DisposeSafely(resource);
                throw new ObjectDisposedException(nameof(RuntimeSnapshot));
            }

            _resources.Add(resource);
        }
    }

    /// <summary>取得快照上指定类型的资源；未附加时返回空值。</summary>
    /// <typeparam name="T">资源类型。</typeparam>
    /// <returns>匹配的资源或 null。</returns>
    public T GetResource<T>() where T : class
    {
        lock (_resourceGate)
        {
            foreach (var resource in _resources)
            {
                if (resource is T typed)
                {
                    return typed;
                }
            }

            return null;
        }
    }

    /// <summary>取得或创建快照资源；创建失败时不会留下半初始化资源。</summary>
    /// <typeparam name="T">资源类型。</typeparam>
    /// <param name="factory">资源工厂；仅在不存在对应资源时调用一次。</param>
    /// <returns>快照关联的资源。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> 为 null。</exception>
    /// <exception cref="InvalidOperationException">工厂返回 null。</exception>
    /// <exception cref="ObjectDisposedException">快照已经释放。</exception>
    public T GetOrAddResource<T>(Func<T> factory) where T : class, IDisposable
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (_resourceGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(RuntimeSnapshot));
            }

            foreach (var resource in _resources)
            {
                if (resource is T typed)
                {
                    return typed;
                }
            }

            var created = factory() ?? throw new InvalidOperationException("Snapshot resource factory returned null.");
            _resources.Add(created);
            return created;
        }
    }

    /// <summary>释放快照持有的运行时资源及附加资源。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                foreach (var resource in _ownedResources)
                {
                    ResourceDisposal.DisposeSafely(resource);
                }
            }
            finally
            {
                List<IDisposable> resources;
                lock (_resourceGate)
                {
                    resources = _resources.ToList();
                    _resources.Clear();
                }

                for (var index = resources.Count - 1; index >= 0; index--)
                {
                    ResourceDisposal.DisposeSafely(resources[index]);
                }
            }
        }
    }
}
