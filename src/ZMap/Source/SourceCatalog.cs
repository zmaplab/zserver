using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Net.Http;
using System.Threading;
using ZMap.Infrastructure;
using ZMap.Model;

namespace ZMap.Source;

/// <summary>
/// 候选快照内的数据源目录：不可变定义、发现结果、连接档案与 Provider 注册表。
/// </summary>
/// <remarks>
/// <para>
/// 目录由 <c>SourceCatalogStore</c> 一次性构建；构建失败时调用方必须释放已创建资源。
/// 目录持有 Provider 与解析后的连接档案，最后一个引用释放时统一清理。
/// </para>
/// <para>
/// 目录不持有 Reader；每次请求通过 <see cref="CreateOpenContext"/> 与
/// <see cref="GetProvider(string)"/> 打开新 Reader。
/// </para>
/// </remarks>
public sealed class SourceCatalog : IDisposable
{
    private readonly ImmutableDictionary<string, ResolvedConnectionProfile> _connections;
    private readonly ImmutableDictionary<string, RemoteEndpointProfileDefinition> _remoteEndpoints;
    private readonly ImmutableDictionary<string, ISourceProvider> _sourceProviders;
    private readonly ImmutableArray<ISourceProvider> _providers;
    private int _disposed;

    /// <summary>
    /// 创建数据源目录。
    /// </summary>
    /// <param name="profiles">连接档案定义，按标识索引；不包含旧版连接字符串档案。</param>
    /// <param name="sources">数据源定义，按标识索引。</param>
    /// <param name="sourceInfos">发现结果，按数据源标识索引；必须覆盖全部数据源。</param>
    /// <param name="connections">解析后的连接档案，按档案标识索引；同一档案只能有一个实例。</param>
    /// <param name="remoteEndpoints">远端端点档案，按标识索引。</param>
    /// <param name="sourceProviders">每个数据源选定的 Provider，按数据源标识索引。</param>
    /// <param name="providers">本次构建使用的全部 Provider。</param>
    /// <param name="filePolicy">文件访问策略；可为 null。</param>
    /// <param name="allowedRemoteEndpoints">允许访问的远端端点。</param>
    /// <param name="httpClientFactory">HTTP 客户端工厂；可为 null。</param>
    /// <exception cref="ArgumentException">字典为 null 或缺少数据源对应的发现结果/Provider。</exception>
    public SourceCatalog(
        ImmutableDictionary<string, ConnectionProfileDefinition> profiles,
        ImmutableDictionary<string, SourceDefinition> sources,
        ImmutableDictionary<string, SourceInfo> sourceInfos,
        ImmutableDictionary<string, ResolvedConnectionProfile> connections,
        ImmutableDictionary<string, RemoteEndpointProfileDefinition> remoteEndpoints,
        ImmutableDictionary<string, ISourceProvider> sourceProviders,
        ImmutableArray<ISourceProvider> providers,
        SourceFilePolicy filePolicy,
        ImmutableArray<string> allowedRemoteEndpoints,
        IHttpClientFactory httpClientFactory)
    {
        Profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        Sources = sources ?? throw new ArgumentNullException(nameof(sources));
        SourceInfos = sourceInfos ?? throw new ArgumentNullException(nameof(sourceInfos));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _remoteEndpoints = remoteEndpoints ?? throw new ArgumentNullException(nameof(remoteEndpoints));
        _sourceProviders = sourceProviders ?? throw new ArgumentNullException(nameof(sourceProviders));
        _providers = providers.IsDefault ? ImmutableArray<ISourceProvider>.Empty : providers;
        FilePolicy = filePolicy;
        AllowedRemoteEndpoints = allowedRemoteEndpoints.IsDefault
            ? ImmutableArray<string>.Empty
            : allowedRemoteEndpoints;
        HttpClientFactory = httpClientFactory;

        foreach (var sourceId in Sources.Keys)
        {
            if (!SourceInfos.ContainsKey(sourceId))
            {
                throw new ArgumentException($"Source info is missing for '{sourceId}'.", nameof(sourceInfos));
            }

            if (!_sourceProviders.ContainsKey(sourceId))
            {
                throw new ArgumentException($"Source provider is missing for '{sourceId}'.", nameof(sourceProviders));
            }
        }
    }

    /// <summary>
    /// 连接档案定义，按标识索引；旧版连接字符串不在此集合中。
    /// </summary>
    public ImmutableDictionary<string, ConnectionProfileDefinition> Profiles { get; }

    /// <summary>
    /// 数据源定义，按标识索引。
    /// </summary>
    public ImmutableDictionary<string, SourceDefinition> Sources { get; }

    /// <summary>
    /// 数据源发现结果，按数据源标识索引。
    /// </summary>
    public ImmutableDictionary<string, SourceInfo> SourceInfos { get; }

    /// <summary>
    /// 远端端点档案，按标识索引；旧版 URL 模板不会进入该集合。
    /// </summary>
    public ImmutableDictionary<string, RemoteEndpointProfileDefinition> RemoteEndpointProfiles => _remoteEndpoints;

    /// <summary>
    /// 本次构建使用的全部 Provider。
    /// </summary>
    public IReadOnlyCollection<ISourceProvider> Providers => _providers;

    /// <summary>
    /// 文件访问策略。
    /// </summary>
    public SourceFilePolicy FilePolicy { get; }

    /// <summary>
    /// 允许访问的远端端点。
    /// </summary>
    public ImmutableArray<string> AllowedRemoteEndpoints { get; }

    /// <summary>
    /// HTTP 客户端工厂。
    /// </summary>
    public IHttpClientFactory HttpClientFactory { get; }

    /// <summary>
    /// 按数据源标识获取选定的 Provider。
    /// </summary>
    /// <param name="sourceId">数据源标识；不得为空。</param>
    /// <returns>该数据源的 Provider。</returns>
    /// <exception cref="ArgumentException">数据源不存在。</exception>
    public ISourceProvider GetProvider(string sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || !_sourceProviders.TryGetValue(sourceId, out var provider))
        {
            throw new ArgumentException($"Source '{sourceId}' does not exist.", nameof(sourceId));
        }

        return provider;
    }

    /// <summary>
    /// 按数据源定义获取选定的 Provider。
    /// </summary>
    /// <param name="definition">数据源定义；不得为 null。</param>
    /// <returns>该数据源的 Provider。</returns>
    /// <exception cref="ArgumentException">定义不存在或未注册 Provider。</exception>
    public ISourceProvider GetProvider(SourceDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return GetProvider(definition.Id);
    }

    /// <summary>
    /// 按数据源标识获取解析后的连接档案。
    /// </summary>
    /// <param name="sourceId">数据源标识；不得为空。</param>
    /// <returns>数据库数据源的连接档案；文件/远端数据源返回 null。</returns>
    /// <exception cref="ArgumentException">数据源不存在。</exception>
    public ResolvedConnectionProfile ResolveConnection(string sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || !Sources.ContainsKey(sourceId))
        {
            throw new ArgumentException($"Source '{sourceId}' does not exist.", nameof(sourceId));
        }

        return _connections.TryGetValue(sourceId, out var connection) ? connection : null;
    }

    /// <summary>
    /// 为指定数据源创建打开上下文。
    /// </summary>
    /// <param name="sourceId">数据源标识；不得为空。</param>
    /// <returns>包含该数据源连接与共享策略的上下文。</returns>
    /// <exception cref="ArgumentException">数据源不存在。</exception>
    public SourceOpenContext CreateOpenContext(string sourceId)
    {
        var definition = Sources.TryGetValue(sourceId, out var source) ? source : null;
        var endpoint = definition is RemoteSourceDefinition remote &&
                       _remoteEndpoints.TryGetValue(remote.EndpointProfileId, out var profile)
            ? profile
            : null;
        return new SourceOpenContext(ResolveConnection(sourceId), FilePolicy, AllowedRemoteEndpoints,
            HttpClientFactory, endpoint);
    }

    /// <summary>
    /// 释放 Provider、连接档案与目录持有的资源；重复调用无效。
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var connections = new HashSet<ResolvedConnectionProfile>();
        foreach (var connection in _connections.Values)
        {
            if (connections.Add(connection))
            {
                ResourceDisposal.DisposeSafely(connection);
            }
        }

        var providers = new HashSet<ISourceProvider>();
        foreach (var provider in _providers.Concat(_sourceProviders.Values))
        {
            if (providers.Add(provider) && provider is IDisposable disposable)
            {
                ResourceDisposal.DisposeSafely(disposable);
            }
        }
    }
}
