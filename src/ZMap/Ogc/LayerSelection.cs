namespace ZMap.Ogc;

/// <summary>请求级图层选择，记录原始目标、发布样式、附加过滤和去重状态。</summary>
public sealed class LayerSelection
{
    /// <summary>创建一个不修改共享 Layer/Source 的请求选择。</summary>
    /// <param name="layer">本次请求独有的图层副本。</param>
    /// <param name="targetIndex">原始协议目标下标，用于对齐 STYLES/Z_FILTER。</param>
    /// <param name="target">原始目标文本，用于诊断。</param>
    /// <param name="styleId">本次选择的已发布样式标识。</param>
    /// <param name="filter">本次请求附加过滤；无过滤时为空。</param>
    /// <param name="isGroupMember">是否由图层组展开。</param>
    /// <param name="isDuplicate">同名图层是否已在更早位置出现。</param>
    /// <exception cref="ArgumentNullException">图层为空。</exception>
    public LayerSelection(Layer layer, int targetIndex, string target, string styleId, string filter,
        bool isGroupMember, bool isDuplicate)
    {
        Layer = layer ?? throw new ArgumentNullException(nameof(layer));
        TargetIndex = targetIndex;
        Target = target;
        StyleId = styleId;
        Filter = filter;
        IsGroupMember = isGroupMember;
        IsDuplicate = isDuplicate;
    }

    /// <summary>本次请求独有的图层副本。</summary>
    public Layer Layer { get; }

    /// <summary>原始协议目标下标。</summary>
    public int TargetIndex { get; }

    /// <summary>原始目标文本。</summary>
    public string Target { get; }

    /// <summary>本次选择的已发布样式标识。</summary>
    public string StyleId { get; }

    /// <summary>本次请求附加过滤；未提供时为 null。</summary>
    public string Filter { get; }

    /// <summary>是否由图层组展开。</summary>
    public bool IsGroupMember { get; }

    /// <summary>同名图层是否已在更早位置出现，因此不参与绘制。</summary>
    public bool IsDuplicate { get; }
}

/// <summary>一次请求的图层展开、去重和结果所有权；调用方在请求结束时释放。</summary>
public sealed class LayerSelectionResult : IDisposable
{
    private readonly IReadOnlyList<LayerSelection> _expanded;
    private readonly IReadOnlyList<LayerSelection> _drawn;
    private readonly IReadOnlyList<Layer> _layers;
    private HashSet<Layer> _detached;
    private bool _disposed;

    private LayerSelectionResult(IReadOnlyList<LayerSelection> expanded, string code, string message)
    {
        _expanded = expanded ?? [];
        _drawn = _expanded.Where(x => !x.IsDuplicate).ToList();
        _layers = _drawn.Select(x => x.Layer).ToList();
        Code = code;
        Message = message;
    }

    /// <summary>全部展开项，按原始目标与组成员顺序排列，包含后续同名项。</summary>
    public IReadOnlyList<LayerSelection> Expanded => _expanded;

    /// <summary>参与绘制的首次出现项，保持展开顺序。</summary>
    public IReadOnlyList<LayerSelection> Drawn => _drawn;

    /// <summary>参与绘制的图层，保持展开顺序。</summary>
    public IReadOnlyList<Layer> Layers => _layers;

    /// <summary>展开项数，包含后续同名项与组内重复。</summary>
    public int ExpandedCount => _expanded.Count;

    /// <summary>最终绘制图层数。</summary>
    public int DrawnCount => _drawn.Count;

    /// <summary>协议错误代码；成功时为空。</summary>
    public string Code { get; }

    /// <summary>协议错误消息；不包含未授权成员或配置细节。</summary>
    public string Message { get; }

    /// <summary>是否完成发布、服务、样式、过滤和权限校验。</summary>
    public bool IsSuccess => string.IsNullOrEmpty(Code);

    /// <summary>创建失败结果，调用方不会得到任何可绘制图层。</summary>
    /// <param name="code">协议错误代码。</param>
    /// <param name="message">对外错误消息。</param>
    /// <returns>不拥有资源的失败结果。</returns>
    public static LayerSelectionResult Failure(string code, string message) => new([], code, message);

    /// <summary>创建成功结果并转移全部展开项的所有权。</summary>
    /// <param name="expanded">按展开顺序排列的选择。</param>
    /// <returns>拥有展开项数据源的结果。</returns>
    /// <exception cref="ArgumentNullException">展开列表为空。</exception>
    public static LayerSelectionResult Success(IReadOnlyList<LayerSelection> expanded)
    {
        ArgumentNullException.ThrowIfNull(expanded);
        return new LayerSelectionResult(expanded, null, null);
    }

    /// <summary>取出参与绘制的图层并保留后续同名项的所有权，供兼容查询接口使用。</summary>
    /// <returns>首次出现的绘制图层；调用方负责释放其 Source。</returns>
    public IReadOnlyList<Layer> DetachDrawnLayers()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _detached = new HashSet<Layer>(_layers, ReferenceEqualityComparer.Instance);
        return _layers;
    }

    /// <summary>释放所有未转移的请求图层数据源；重复的对象只释放一次。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var disposedSources = new HashSet<ISource>(ReferenceEqualityComparer.Instance);
        foreach (var selection in _expanded)
        {
            var layer = selection.Layer;
            if (_detached != null && _detached.Contains(layer)) continue;
            if (layer.Source == null || !disposedSources.Add(layer.Source)) continue;
            ResourceDisposal.DisposeSafely(layer.Source);
        }
    }
}
