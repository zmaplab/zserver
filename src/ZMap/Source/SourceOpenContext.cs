using System;
using System.Collections.Immutable;
using System.Net.Http;
using ZMap.Model;

namespace ZMap.Source;

/// <summary>
/// 打开数据源时使用的宿主上下文，集中传递请求无关的共享资源。
/// </summary>
/// <param name="Connection">数据库连接档案；文件/远端数据源为 null。</param>
/// <param name="FilePolicy">文件访问策略；文件数据源必须使用。</param>
/// <param name="AllowedRemoteEndpoints">允许访问的远端端点；空集合拒绝全部远端访问。</param>
/// <param name="HttpClientFactory">远端数据源使用的 HTTP 客户端工厂；可为 null 表示不支持远端访问。</param>
/// <param name="RemoteEndpoint">远端端点档案；与远端数据源引用匹配时为非 null，旧版 URL 模板为 null。</param>
/// <remarks>
/// 该上下文由候选快照构建器创建一次并复用；Provider 不得修改其中的共享对象，
/// 请求级游标、事务与 HTTP 响应必须由 Reader 自行创建。
/// </remarks>
public sealed record SourceOpenContext(
    ResolvedConnectionProfile Connection,
    SourceFilePolicy FilePolicy,
    ImmutableArray<string> AllowedRemoteEndpoints,
    IHttpClientFactory HttpClientFactory,
    RemoteEndpointProfileDefinition RemoteEndpoint = null)
{
    /// <summary>
    /// 创建没有数据库连接与 HTTP 工厂的空上下文，用于单元测试或纯文件场景。
    /// </summary>
    /// <param name="filePolicy">文件访问策略；可为 null。</param>
    /// <returns>只包含文件策略的上下文。</returns>
    public static SourceOpenContext ForFiles(SourceFilePolicy filePolicy = null)
    {
        return new SourceOpenContext(null, filePolicy, ImmutableArray<string>.Empty, null);
    }
}
