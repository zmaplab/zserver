using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using ZMap.Configuration;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Rendering;
using ZMap.Source;

namespace ZServer;

/// <summary>
/// 从原始 JSON 配置和 SLD 文件构建运行时快照。
/// </summary>
public sealed class RuntimeSnapshotFactory : IRuntimeSnapshotFactory
{
    private readonly ISourceProviderFactory _providerFactory;
    private readonly ISecretResolver _secretResolver;
    private readonly ISourceRemoteClient _remoteClient;
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>创建运行时快照工厂。</summary>
    /// <param name="providerFactory">候选级数据源 Provider 工厂；不得为 null。</param>
    /// <param name="secretResolver">连接密钥解析器；不得为 null。</param>
    /// <param name="remoteClient">远端数据源请求端口；不得为 null。</param>
    /// <param name="scopeFactory">用于解析渲染后端校验器的服务作用域工厂；不得为 null。</param>
    /// <exception cref="ArgumentNullException">必要依赖为 null。</exception>
    public RuntimeSnapshotFactory(ISourceProviderFactory providerFactory, ISecretResolver secretResolver,
        ISourceRemoteClient remoteClient, IServiceScopeFactory scopeFactory)
    {
        _providerFactory = providerFactory ?? throw new ArgumentNullException(nameof(providerFactory));
        _secretResolver = secretResolver ?? throw new ArgumentNullException(nameof(secretResolver));
        _remoteClient = remoteClient ?? throw new ArgumentNullException(nameof(remoteClient));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    /// <inheritdoc />
    public async Task<RuntimeSnapshot> BuildAsync(List<JObject> configurations, long version,
        IReadOnlyDictionary<string, byte[]> sldFiles, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        var providers = _providerFactory.Create();
        var modelStore = new ConfigurationModelStore(providers, _secretResolver, _remoteClient);
        var model = await modelStore.BuildAsync(configurations, cancellationToken, sldFiles);
        return BuildSnapshot(model, version);
    }

    /// <inheritdoc />
    public Task<RuntimeSnapshot> BuildAsync(NormalizedConfiguration configuration, long version,
        IReadOnlyDictionary<string, byte[]> sldFiles, CancellationToken cancellationToken)
    {
        return BuildAsync(configuration, version, sldFiles, null, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RuntimeSnapshot> BuildAsync(NormalizedConfiguration configuration, long version,
        IReadOnlyDictionary<string, byte[]> sldFiles, IReadOnlyCollection<string> unavailableSources,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var providers = _providerFactory.Create();
        var modelStore = new ConfigurationModelStore(providers, _secretResolver, _remoteClient);
        var model = await modelStore.BuildAsync(configuration, sldFiles, cancellationToken);
        return BuildSnapshot(model, version, unavailableSources);
    }

    private RuntimeSnapshot BuildSnapshot(ConfigurationModel model, long version,
        IReadOnlyCollection<string> unavailableSources = null)
    {
        try
        {
            using var validationScope = _scopeFactory.CreateScope();
            var backend = validationScope.ServiceProvider.GetService<IImageRenderBackend>();
            var definition = RuntimeSnapshotDefinitionFactory.Create(model);
            return new RuntimeSnapshotBuilder().Build(definition, version, backend: backend,
                unavailableSources: unavailableSources);
        }
        catch
        {
            ResourceDisposal.DisposeSafely(model.Sources);
            throw;
        }
    }
}
