namespace ZMap.Source;

/// <summary>验证请求附加过滤的语法和数据源支持范围；配置固定过滤不经过此接口。</summary>
public interface IRequestFilterValidator
{
    /// <summary>在鉴权、缓存和查询前验证请求过滤。</summary>
    /// <param name="filter">客户端提供的过滤表达式。</param>
    /// <exception cref="ArgumentException">过滤为空、结构不受支持或包含不安全的操作。</exception>
    void ValidateRequestFilter(string filter);
}
