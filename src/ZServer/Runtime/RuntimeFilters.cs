using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZServer.Runtime;

/// <summary>组合已验证的图层固定过滤与请求过滤，交由 Provider 安全编译。</summary>
internal static class RuntimeFilters
{
    /// <summary>保留独立过滤，或使用 JSON 逻辑与组合两个过滤对象。</summary>
    /// <param name="fixedFilter">图层固定 JSON 过滤；可为空。</param>
    /// <param name="requestFilter">请求 JSON 过滤；可为空。</param>
    /// <returns>单个过滤或由 AND 连接的 JSON 对象；没有过滤时返回 null。</returns>
    /// <exception cref="JsonException">任一非空过滤不是 JSON 对象。</exception>
    internal static string Merge(string fixedFilter, string requestFilter)
    {
        if (string.IsNullOrWhiteSpace(fixedFilter)) return requestFilter;
        if (string.IsNullOrWhiteSpace(requestFilter)) return fixedFilter;
        return new JObject
        {
            ["Logic"] = "And",
            ["Filters"] = new JArray(JObject.Parse(fixedFilter), JObject.Parse(requestFilter))
        }.ToString(Formatting.None);
    }
}
