using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Newtonsoft.Json.Linq;
using ZMap.Model;
using ZMap.Source;

namespace ZMap.Configuration;

/// <summary>ZMap.Configuration 解析后的规范化数据源语义，供指纹计算和目录构建共享。</summary>
public sealed class NormalizedSource
{
    internal NormalizedSource(string id, string providerId, SourceStorageKind? storageKind,
        FileSourceDefinition file, string url, ImmutableArray<string> fileDependencies)
    {
        Id = id;
        ProviderId = providerId;
        StorageKind = storageKind;
        File = file;
        Url = url;
        FileDependencies = fileDependencies.IsDefault ? ImmutableArray<string>.Empty : fileDependencies;
    }

    /// <summary>数据源标识。</summary>
    public string Id { get; }

    /// <summary>解析到的已注册 Provider 标识；尚未注册或无法推导时为 null。</summary>
    public string ProviderId { get; }

    /// <summary>解析到的存储类型；Provider 未解析时为 null。</summary>
    public SourceStorageKind? StorageKind { get; }

    /// <summary>文件数据源的规范化定义；非文件源或文件字段无效时为 null。</summary>
    public FileSourceDefinition File { get; }

    /// <summary>远程数据源的 URL 模板；非远程源时为 null。</summary>
    public string Url { get; }

    /// <summary>文件数据源主文件及 Provider 声明的关联文件路径清单。</summary>
    public ImmutableArray<string> FileDependencies { get; }
}

/// <summary>
/// 配置语义规范化结果：原始 JSON 经旧配置转换和引用关系整理后，由指纹服务、模型构建和部分恢复共享。
/// </summary>
public sealed class NormalizedConfiguration
{
    private readonly Dictionary<string, (string Layer, string Source, Dictionary<string, string> Fields, JObject Original)>
        _overridePaths;

    internal NormalizedConfiguration(
        ImmutableArray<JObject> documents,
        SourceFilePolicy filePolicy,
        ImmutableArray<string> allowedRemoteEndpoints,
        ImmutableDictionary<string, NormalizedSource> sources,
        ImmutableDictionary<string, string> layerSources,
        Dictionary<string, (string Layer, string Source, Dictionary<string, string> Fields, JObject Original)>
            overridePaths)
    {
        Documents = documents;
        FilePolicy = filePolicy;
        AllowedRemoteEndpoints = allowedRemoteEndpoints;
        Sources = sources;
        LayerSources = layerSources;
        _overridePaths = overridePaths ?? new Dictionary<string, (string Layer, string Source,
            Dictionary<string, string> Fields, JObject Original)>(StringComparer.Ordinal);
    }

    /// <summary>规范化后的配置文档副本；供模型构建和候选恢复使用。</summary>
    public ImmutableArray<JObject> Documents { get; }

    /// <summary>根据 sourceSecurity 或旧配置推导出的文件访问策略。</summary>
    public SourceFilePolicy FilePolicy { get; }

    /// <summary>允许访问的远程端点。</summary>
    public ImmutableArray<string> AllowedRemoteEndpoints { get; }

    /// <summary>按数据源标识索引的规范化定义。</summary>
    public ImmutableDictionary<string, NormalizedSource> Sources { get; }

    /// <summary>按图层标识索引的规范化数据源引用关系。</summary>
    public ImmutableDictionary<string, string> LayerSources { get; }

    /// <summary>当前配置文档中是否仍包含至少一个图层。</summary>
    public bool HasLayers => Documents.Any(document =>
        document["layers"] is JObject layers && layers.HasValues);

    internal bool TryMapOverrideError(string path, out string fieldPath)
    {
        return Migration.LegacyLayerSourceNormalizer.TryMapOverrideError(path, _overridePaths, out fieldPath);
    }

    internal NormalizedConfiguration WithReducedDocuments(List<JObject> documents,
        ImmutableDictionary<string, NormalizedSource> sources)
    {
        var layerSources = ConfigurationNormalizer.BuildLayerSources(documents);
        return new NormalizedConfiguration(documents.ToImmutableArray(), FilePolicy, AllowedRemoteEndpoints,
            sources, layerSources, _overridePaths);
    }
}
