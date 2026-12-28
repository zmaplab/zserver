using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ZMap.Configuration;
using ZMap.Infrastructure;
using ZMap.Source;
using ZServer.Store;

namespace ZServer.Configuration.Refresh;

/// <summary>配置来源与 SLD 文件的同一批次读取结果，包含规范化后的配置语义。</summary>
/// <param name="Configuration">规范化配置，供指纹计算、候选构建和部分恢复共享。</param>
/// <param name="Json">用于集群发布和候选构建的规范化 JSON。</param>
/// <param name="SldFiles">按文件名排序的 SLD 文件内容。</param>
internal sealed record ConfigurationInput(
    NormalizedConfiguration Configuration,
    string Json,
    IReadOnlyDictionary<string, byte[]> SldFiles);

/// <summary>读取配置来源与 SLD 文件，并通过 ZMap.Configuration 统一解析配置语义。</summary>
internal sealed class ConfigurationInputLoader
{
    private readonly string _sldDirectory;
    private readonly ISourceProviderFactory _sourceProviderFactory;
    private bool _providerChecked;

    /// <summary>创建配置输入加载器。</summary>
    /// <param name="sldDirectory">非空 SLD 目录路径。</param>
    /// <param name="sourceProviderFactory">数据源 Provider 工厂；用于解析数据源语义和文件依赖，可为 null。</param>
    /// <exception cref="ArgumentException">目录为空白。</exception>
    internal ConfigurationInputLoader(string sldDirectory, ISourceProviderFactory sourceProviderFactory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sldDirectory);
        _sldDirectory = sldDirectory;
        _sourceProviderFactory = sourceProviderFactory;
    }

    /// <summary>读取当前配置来源和 SLD 目录，并规范化配置语义。</summary>
    /// <param name="jsonStoreProvider">配置来源；不得为 null。</param>
    /// <param name="cancellationToken">读取取消信号。</param>
    /// <returns>同一批次的规范化配置、JSON 和 SLD 内容。</returns>
    /// <exception cref="InvalidOperationException">配置来源未返回配置。</exception>
    internal async Task<ConfigurationInput> LoadAsync(IJsonStoreProvider jsonStoreProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jsonStoreProvider);
        if (!_providerChecked)
        {
            jsonStoreProvider.Check();
            _providerChecked = true;
        }

        var configurations = await jsonStoreProvider.GetConfigurationAsync()
            ?? throw new InvalidOperationException("Configuration provider returned no configuration.");
        cancellationToken.ThrowIfCancellationRequested();
        var json = new JArray(configurations).ToString(Formatting.None);
        var sldFiles = SldFileCapture.Capture(_sldDirectory);
        var configuration = Normalize(configurations);
        return new ConfigurationInput(configuration, json, sldFiles);
    }

    /// <summary>解析并规范化集群已发布的配置文档。</summary>
    /// <param name="json">集群发布的配置 JSON 数组。</param>
    /// <param name="cancellationToken">读取取消信号。</param>
    /// <returns>规范化配置。</returns>
    internal NormalizedConfiguration NormalizePublished(string json, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException("Cluster configuration payload is empty.");
        }

        var array = JArray.Parse(json);
        var documents = new List<JObject>(array.Count);
        foreach (var token in array)
        {
            if (token is not JObject document)
            {
                throw new InvalidOperationException("Cluster configuration payload contains an invalid document.");
            }

            documents.Add(document);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Normalize(documents);
    }

    private NormalizedConfiguration Normalize(IEnumerable<JObject> configurations)
    {
        var documents = configurations.Where(document => document != null).ToList();
        var providers = _sourceProviderFactory?.Create() ?? Array.Empty<ISourceProvider>();
        try
        {
            return ConfigurationNormalizer.Normalize(documents, providers);
        }
        finally
        {
            foreach (var provider in providers.OfType<IDisposable>().Distinct())
            {
                ResourceDisposal.DisposeSafely(provider);
            }
        }
    }
}
