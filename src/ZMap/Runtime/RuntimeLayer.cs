using System.Collections.Immutable;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Runtime;

/// <summary>
/// V2 不可变运行时图层；不持有请求级数据源或 HTTP 客户端。
/// </summary>
public sealed class RuntimeLayer
{
    /// <summary>创建运行时图层。</summary>
    public RuntimeLayer(
        LayerDefinition definition,
        ResourceGroupDefinition resourceGroup,
        LayerDataBinding dataBinding,
        ImmutableArray<StyleSheet> availableStyles,
        StyleSheet defaultStyleSheet,
        SourceDefinition sourceDefinition,
        SourceOpenContext sourceOpenContext,
        SourceInfo sourceInfo,
        ISourceProvider sourceProvider)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(dataBinding);
        ArgumentNullException.ThrowIfNull(sourceInfo);
        ArgumentNullException.ThrowIfNull(sourceProvider);
        Id = definition.Id;
        Name = definition.Name;
        ResourceGroup = resourceGroup;
        DataBinding = dataBinding;
        AvailableStyles = availableStyles;
        DefaultStyleSheet = defaultStyleSheet;
        SourceDefinition = sourceDefinition ?? throw new ArgumentNullException(nameof(sourceDefinition));
        SourceOpenContext = sourceOpenContext ?? throw new ArgumentNullException(nameof(sourceOpenContext));
        SourceInfo = sourceInfo;
        SourceProvider = sourceProvider;
        Envelope = definition.Envelope ?? sourceInfo.Extent;
        VisibleLimit = definition.VisibleLimit;
        Services = definition.Services;
        Enabled = definition.Enabled;
        RequestName = string.IsNullOrWhiteSpace(resourceGroup?.Name)
            ? Name
            : resourceGroup.Name + ":" + Name;
    }

    /// <summary>图层标识。</summary>
    public string Id { get; }

    /// <summary>全局唯一图层名称。</summary>
    public string Name { get; }

    /// <summary>资源组定义。</summary>
    public ResourceGroupDefinition ResourceGroup { get; }

    /// <summary>权限检查使用的资源标识，兼容旧配置中的资源组标识。</summary>
    public string AuthorizationResourceId => ResourceGroup == null ? Name :
        ResourceGroup.UsesLegacyAuthorizationId ? ResourceGroup.LegacyAuthorizationId ?? Name : ResourceGroup.Id;

    /// <summary>数据绑定。</summary>
    public LayerDataBinding DataBinding { get; }

    /// <summary>已发布样式表。</summary>
    public ImmutableArray<StyleSheet> AvailableStyles { get; }

    /// <summary>默认样式表。</summary>
    public StyleSheet DefaultStyleSheet { get; }

    /// <summary>不可变数据源定义。</summary>
    public SourceDefinition SourceDefinition { get; }

    /// <summary>打开 Reader 时使用的共享上下文。</summary>
    public SourceOpenContext SourceOpenContext { get; }

    /// <summary>图层范围。</summary>
    public ModelExtent? Envelope { get; }

    /// <summary>图层可见范围。</summary>
    public VisibleLimit? VisibleLimit { get; }

    /// <summary>服务白名单；空集合表示不限制。</summary>
    public ImmutableHashSet<ServiceType> Services { get; }

    /// <summary>是否启用。</summary>
    public bool Enabled { get; }

    /// <summary>协议请求名称。</summary>
    public string RequestName { get; }

    /// <summary>源发现元数据。</summary>
    public SourceInfo SourceInfo { get; }

    /// <summary>数据源 Provider。</summary>
    public ISourceProvider SourceProvider { get; }

    /// <summary>是否具备矢量查询能力。</summary>
    public bool Queryable => SourceProvider.DataKind == SourceDataKind.Vector;

    /// <summary>协议是否允许发布该图层。</summary>
    /// <param name="service">协议类型。</param>
    /// <returns>服务集合为空或包含指定服务时返回 true。</returns>
    public bool IsPublishedFor(ServiceType service)
    {
        return Services.IsEmpty || Services.Contains(service);
    }

    /// <summary>按样式标识查找已发布样式，找不到时返回空值。</summary>
    /// <param name="id">样式表标识。</param>
    /// <returns>已发布样式或 null。</returns>
    public StyleSheet FindStyle(string id)
    {
        return string.IsNullOrWhiteSpace(id)
            ? DefaultStyleSheet
            : AvailableStyles.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
    }
}
