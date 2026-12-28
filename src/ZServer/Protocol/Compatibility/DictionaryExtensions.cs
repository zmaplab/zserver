using System;
using System.Collections.Generic;

namespace ZServer.Protocol;

/// <summary>服务端协议扩展参数字典的访问辅助。</summary>
public static class DictionaryExtensions
{
    /// <summary>读取请求追踪标识；缺省时生成新的追踪标识。</summary>
    /// <param name="dict">协议扩展参数字典；不得为 null。</param>
    /// <returns>请求追踪标识。</returns>
    public static string GetTraceIdentifier(this IDictionary<string, object> dict)
    {
        ArgumentNullException.ThrowIfNull(dict);
        return dict.TryGetValue(ProtocolDefaults.TraceIdentifier, out var result) && result != null
            ? result.ToString()
            : Guid.NewGuid().ToString("N");
    }
}
