using System.Collections.Generic;
using ZMap.Style;

namespace ZServer.Store;

/// <summary>SLD 规则集合及其命名图层绑定，空规则集合也保留目标名称。</summary>
public sealed class SldStyleGroups : List<StyleGroup>
{
    /// <summary>创建带目标名称的规则集合。</summary>
    /// <param name="layerName">SLD NamedLayer 名称；UserLayer 可为空。</param>
    /// <param name="rules">按顺序排列的规则。</param>
    public SldStyleGroups(string layerName, IEnumerable<StyleGroup> rules) : base(rules)
    {
        LayerName = layerName;
    }

    /// <summary>SLD 命名图层名称。</summary>
    public string LayerName { get; }
}
