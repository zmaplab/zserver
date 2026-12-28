using System.Collections.Immutable;

namespace ZMap.Model;

/// <summary>
/// 数据源定义基类，只描述数据定位与逻辑标识，不持有连接、句柄或请求状态。
/// </summary>
/// <remarks>
/// 派生类型按 Provider 类型承载定位字段；运行时资源由 Provider 在打开 Reader 时创建。
/// </remarks>
public abstract record SourceDefinition
{
    /// <summary>
    /// 数据源标识；在全部配置文档中必须唯一且非空。
    /// </summary>
    public string Id { get; init; }

    /// <summary>
    /// 数据源名称；用于诊断与能力文档，必须非空。
    /// </summary>
    public string Name { get; init; }
}

/// <summary>
/// 数据库数据集定义，引用连接档案并描述表/视图与几何列。
/// </summary>
public sealed record DatabaseSourceDefinition : SourceDefinition
{
    /// <summary>
    /// 连接档案标识；必须非空且引用存在的 <see cref="ConnectionProfileDefinition"/>。
    /// </summary>
    public string ConnectionProfileId { get; init; }

    /// <summary>
    /// 模式名；可为空，交由 Provider 使用默认搜索路径。
    /// </summary>
    public string Schema { get; init; }

    /// <summary>
    /// 表名或视图名；必须非空。
    /// </summary>
    public string TableOrView { get; init; }

    /// <summary>
    /// 几何列名；可为空，交由 Provider 发现或使用默认列。
    /// </summary>
    public string GeometryColumn { get; init; }

    /// <summary>
    /// 要素 ID 列名；可为空。
    /// </summary>
    public string IdColumn { get; init; }

    /// <summary>数据源可读取的属性列；空集合保持旧版全部列语义。</summary>
    public ImmutableArray<string> Properties { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>
    /// 显式源 SRID；为 null 表示由 Provider 发现，非 null 时必须大于零且与发现结果一致。
    /// </summary>
    public int? SourceSrid { get; init; }

    /// <summary>
    /// 空间范围相交判定算子；仅支持 <c>&amp;&amp;</c> 与 <c>ST_Intersects</c>，默认 <c>&amp;&amp;</c>。
    /// </summary>
    public string OverlapOperator { get; init; } = "&&";
}

/// <summary>
/// 文件数据集定义，描述本地文件定位与格式。
/// </summary>
public sealed record FileSourceDefinition : SourceDefinition
{
    /// <summary>
    /// 文件路径或 URI；必须非空，并通过 <c>sourceSecurity.allowedFileRoots</c> 校验。
    /// </summary>
    public string Uri { get; init; }

    /// <summary>
    /// 文件格式标识；必须非空。
    /// </summary>
    public string Format { get; init; }

    /// <summary>
    /// 容器格式内部的图层名；非容器格式可为空。
    /// </summary>
    public string LayerName { get; init; }

    /// <summary>
    /// 文本编码名称；可为空，交由 Provider 使用默认编码。
    /// </summary>
    public string Encoding { get; init; }

    /// <summary>
    /// 显式源 SRID；为 null 表示由 Provider 发现，非 null 时必须大于零且优先覆盖文件元数据推断结果。
    /// </summary>
    public int? SourceSrid { get; init; }
}

/// <summary>
/// 远端数据源支持的协议。
/// </summary>
public enum RemoteSourceProtocol
{
    /// <summary>OGC WMTS。</summary>
    Wmts = 0,

    /// <summary>OGC WMS。</summary>
    Wms = 1,

    /// <summary>XYZ 瓦片。</summary>
    Xyz = 2
}

/// <summary>
/// 远端数据源定义，通过端点档案访问外部瓦片或地图服务。
/// </summary>
public sealed record RemoteSourceDefinition : SourceDefinition
{
    /// <summary>
    /// 远端端点档案标识；必须非空且引用存在的 <see cref="RemoteEndpointProfileDefinition"/>。
    /// </summary>
    public string EndpointProfileId { get; init; }

    /// <summary>
    /// 远端协议；用于确定必需参数集合。
    /// </summary>
    public RemoteSourceProtocol Protocol { get; init; }

    /// <summary>
    /// 远端图层名；WMTS/WMS 必填，XYZ 可为空。
    /// </summary>
    public string Layer { get; init; }

    /// <summary>
    /// 远端样式名；WMTS 必填，其余协议可为空。
    /// </summary>
    public string Style { get; init; }

    /// <summary>
    /// 瓦片矩阵集；WMTS 必填，其余协议可为空。
    /// </summary>
    public string MatrixSet { get; init; }

    /// <summary>
    /// 期望的响应格式；必须非空。
    /// </summary>
    public string Format { get; init; }

    /// <summary>
    /// 显式源 SRID；WMS 必填，其余协议可为空；非 null 时必须大于零。
    /// </summary>
    public int? SourceSrid { get; init; }

    /// <summary>
    /// 旧版 WMTS 瓦片 URL 模板；仅用于迁移期兼容，新配置应使用端点档案。
    /// </summary>
    /// <remarks>
    /// 模板中的 <c>{z}</c>/<c>{x}</c>/<c>{y}</c> 由 Provider 解释；该字段会被端点档案逐步替代。
    /// </remarks>
    public string Url { get; init; }
}
