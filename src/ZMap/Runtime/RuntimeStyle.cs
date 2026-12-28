using ZMap.Style;

namespace ZMap.Runtime;

/// <summary>运行时发布样式绑定。</summary>
/// <param name="Sheet">已校验并固化的不可变样式表。</param>
public sealed record RuntimeStyle(StyleSheet Sheet)
{
    /// <summary>样式表标识。</summary>
    public string Id => Sheet?.Id;

    /// <summary>样式表名称。</summary>
    public string Name => Sheet?.Name;
}
