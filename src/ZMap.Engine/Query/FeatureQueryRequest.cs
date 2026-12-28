using System.Collections.Immutable;
using NetTopologySuite.Geometries;
using ZMap.Engine.Runtime;

namespace ZMap.Engine.Query;

/// <summary>通用空间要素查询请求，不绑定具体 OGC 协议。</summary>
/// <param name="Selections">已授权的运行时图层选择。</param>
/// <param name="QueryEnvelope">查询范围；使用 <paramref name="QuerySrid"/> 坐标系。</param>
/// <param name="QuerySrid">查询范围的空间参考标识。</param>
/// <param name="MaxFeatures">跨全部选择累计返回的最大要素数。</param>
/// <param name="LayerAttributeName">输出要素中标记来源图层名的属性名；为空时不写入。</param>
public sealed record FeatureQueryRequest(
    ImmutableArray<RuntimeLayerSelection> Selections,
    Envelope QueryEnvelope,
    int QuerySrid,
    int MaxFeatures,
    string LayerAttributeName = null);
