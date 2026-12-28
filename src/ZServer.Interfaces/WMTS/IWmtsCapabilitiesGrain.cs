using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Orleans;

namespace ZServer.Interfaces.WMTS;

/// <summary>
/// WMTS 能力文档 Grain 契约；与瓦片调度 Grain 分离，便于无状态并发构建能力文档。
/// </summary>
public interface IWmtsCapabilitiesGrain : IGrainWithStringKey
{
    /// <summary>生成仅包含已发布且已授权目标的 WMTS 能力文档。</summary>
    /// <param name="version">请求版本；首版输出 1.0.0 文档。</param>
    /// <param name="format">请求格式；仅用于诊断。</param>
    /// <param name="arguments">请求扩展参数。</param>
    /// <param name="cancellationToken">Orleans 调用取消信号；调用方断开时传播到文档生成。</param>
    /// <returns>XML 能力文档或协议错误。</returns>
    ValueTask<ZServerResponse> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default);
}
