using System;
using System.Collections.Immutable;
using System.Linq;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Runtime;

/// <summary>
/// V2 不可变运行时图层；不持有请求级数据源或 HTTP 客户端。
/// </summary>
public sealed class RuntimeLayer
{
    /// <summary>从 Engine-facing 运行时图层定义创建图层。</summary>
    /// <param name="definition">运行时图层定义；不得为 null。</param>
    /// <param name="defaultStyleApplicable">默认样式与数据源形态是否兼容。</param>
    public RuntimeLayer(RuntimeLayerDefinition definition, bool defaultStyleApplicable = true)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(definition.DataBinding);
        var source = definition.Source ?? throw new ArgumentNullException(nameof(definition.Source));
        ArgumentNullException.ThrowIfNull(source.Definition);
        ArgumentNullException.ThrowIfNull(source.OpenContext);
        ArgumentNullException.ThrowIfNull(source.Info);
        ArgumentNullException.ThrowIfNull(source.Provider);
        Id = definition.Id;
        Name = definition.Name;
        ResourceGroup = definition.ResourceGroup;
        DataBinding = definition.DataBinding;
        AvailableStyles = definition.AvailableStyles.IsDefaultOrEmpty
            ? ImmutableArray<StyleSheet>.Empty
            : definition.AvailableStyles.Select(style => style?.Sheet).ToImmutableArray();
        DefaultStyleSheet = definition.DefaultStyle?.Sheet;
        SourceBinding = source;
        DefaultStyleApplicable = defaultStyleApplicable;
        Envelope = definition.Envelope ?? source.Info.Extent;
        VisibleLimit = definition.VisibleLimit;
        Services = definition.Services ?? ImmutableHashSet<ServiceType>.Empty;
        Enabled = definition.Enabled;
        AuthorizationResourceId = string.IsNullOrWhiteSpace(definition.AuthorizationResourceId)
            ? definition.Id
            : definition.AuthorizationResourceId;
        RequestName = string.IsNullOrWhiteSpace(ResourceGroup?.Name)
            ? Name
            : ResourceGroup.Name + ":" + Name;
    }

    /// <summary>兼容候选配置对象构造运行时图层。</summary>
    /// <param name="definition">候选图层定义。</param>
    /// <param name="resourceGroup">候选资源分组定义。</param>
    /// <param name="dataBinding">图层数据绑定。</param>
    /// <param name="availableStyles">可用样式表。</param>
    /// <param name="defaultStyleSheet">默认样式表。</param>
    /// <param name="sourceDefinition">数据源定义。</param>
    /// <param name="sourceOpenContext">数据源打开上下文。</param>
    /// <param name="sourceInfo">数据源元数据。</param>
    /// <param name="sourceProvider">数据源 Provider。</param>
    /// <param name="defaultStyleApplicable">默认样式是否适用。</param>
    public RuntimeLayer(
        LayerDefinition definition,
        ResourceGroupDefinition resourceGroup,
        LayerDataBinding dataBinding,
        ImmutableArray<StyleSheet> availableStyles,
        StyleSheet defaultStyleSheet,
        SourceDefinition sourceDefinition,
        SourceOpenContext sourceOpenContext,
        SourceInfo sourceInfo,
        ISourceProvider sourceProvider,
        bool defaultStyleApplicable = true)
        : this(CreateDefinition(definition, resourceGroup, dataBinding, availableStyles, defaultStyleSheet,
            sourceDefinition, sourceOpenContext, sourceInfo, sourceProvider), defaultStyleApplicable)
    {
    }

    /// <summary>图层标识。</summary>
    public string Id { get; }

    /// <summary>全局唯一图层名称。</summary>
    public string Name { get; }

    /// <summary>运行时资源分组。</summary>
    public RuntimeResourceGroup ResourceGroup { get; }

    /// <summary>图层独立授权身份；不会被所属资源组身份替代。</summary>
    public string AuthorizationResourceId { get; }

    /// <summary>所属资源组的父级授权身份；无资源组时为空。</summary>
    public string ResourceGroupAuthorizationResourceId =>
        ResourceGroup == null ? null :
        (string.IsNullOrWhiteSpace(ResourceGroup.AuthorizationResourceId)
            ? ResourceGroup.Id : ResourceGroup.AuthorizationResourceId);

    /// <summary>数据绑定。</summary>
    public LayerDataBinding DataBinding { get; }

    /// <summary>已发布样式表。</summary>
    public ImmutableArray<StyleSheet> AvailableStyles { get; }

    /// <summary>默认样式表。</summary>
    public StyleSheet DefaultStyleSheet { get; }

    /// <summary>快照构建阶段计算的默认样式与数据源形态兼容性。</summary>
    public bool DefaultStyleApplicable { get; }

    /// <summary>运行时数据源绑定；请求路径优先使用该契约。</summary>
    public RuntimeSourceBinding SourceBinding { get; }

    /// <summary>不可变数据源定义。</summary>
    public SourceDefinition SourceDefinition => SourceBinding.Definition;

    /// <summary>打开 Reader 时使用的共享上下文。</summary>
    public SourceOpenContext SourceOpenContext => SourceBinding.OpenContext;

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
    public SourceInfo SourceInfo => SourceBinding.Info;

    /// <summary>数据源 Provider。</summary>
    public ISourceProvider SourceProvider => SourceBinding.Provider;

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
            : AvailableStyles.FirstOrDefault(x => string.Equals(x?.Id, id, StringComparison.Ordinal));
    }

    private static RuntimeLayerDefinition CreateDefinition(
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
        ArgumentNullException.ThrowIfNull(sourceDefinition);
        ArgumentNullException.ThrowIfNull(sourceOpenContext);
        ArgumentNullException.ThrowIfNull(sourceInfo);
        ArgumentNullException.ThrowIfNull(sourceProvider);
        var styles = availableStyles.IsDefaultOrEmpty
            ? ImmutableArray<RuntimeStyle>.Empty
            : availableStyles.Select(style => style == null ? null : new RuntimeStyle(style))
                .ToImmutableArray();
        return new RuntimeLayerDefinition(
            definition.Id,
            definition.Name,
            resourceGroup == null
                ? null
                : new RuntimeResourceGroup(resourceGroup.Id, resourceGroup.Name,
                    resourceGroup.AuthorizationResourceId, resourceGroup.Description),
            definition.AuthorizationResourceId,
            dataBinding,
            styles,
            defaultStyleSheet == null ? null : new RuntimeStyle(defaultStyleSheet),
            definition.Envelope,
            definition.VisibleLimit,
            definition.Services,
            definition.Enabled,
            new RuntimeSourceBinding(dataBinding.SourceId, sourceDefinition, sourceOpenContext, sourceInfo,
                sourceProvider));
    }
}
