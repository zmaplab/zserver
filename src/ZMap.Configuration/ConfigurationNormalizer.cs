using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using ZMap.Configuration.Migration;
using ZMap.Model;
using ZMap.Source;

namespace ZMap.Configuration;

/// <summary>统一解析配置文档的旧格式转换、数据源语义、文件策略和依赖关系。</summary>
public static class ConfigurationNormalizer
{
    /// <summary>规范化配置及图层的引用关系，供指纹计算、模型构建与部分恢复共享。</summary>
    /// <param name="configurations">原始配置文档；不得为 null。</param>
    /// <param name="providers">已注册 Provider；用于解析数据源语义与文件依赖。</param>
    /// <returns>规范化配置。</returns>
    public static NormalizedConfiguration Normalize(IEnumerable<JObject> configurations,
        IEnumerable<ISourceProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        var providerList = providers?.Where(provider => provider != null).ToList() ?? [];
        var documents = LegacyLayerSourceNormalizer.Normalize(
            configurations.Where(document => document != null).ToList(), out var overridePaths);
        return NormalizeCore(documents, providerList, overridePaths);
    }

    /// <summary>为直接构建数据源目录的场景规范化配置，不移除未被图层引用的数据源。</summary>
    /// <param name="configurations">原始配置文档；不得为 null。</param>
    /// <param name="providers">已注册 Provider；用于解析数据源语义与文件依赖。</param>
    /// <returns>保留全部数据源的数据源目录规范化视图。</returns>
    internal static NormalizedConfiguration NormalizeForCatalog(IEnumerable<JObject> configurations,
        IEnumerable<ISourceProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        var providerList = providers?.Where(provider => provider != null).ToList() ?? [];
        var documents = configurations.Where(document => document != null)
            .Select(document => (JObject)document.DeepClone()).ToList();
        return NormalizeCore(documents, providerList,
            new Dictionary<string, (string Layer, string Source, Dictionary<string, string> Fields, JObject Original)>(
                StringComparer.Ordinal));
    }

    internal static ImmutableDictionary<string, string> BuildLayerSources(IEnumerable<JObject> documents)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document["layers"] is not JObject layers) continue;
            foreach (var layer in layers.Properties())
            {
                if (layer.Value is not JObject definition) continue;
                var sourceId = definition.Value<string>("source");
                if (!string.IsNullOrWhiteSpace(sourceId))
                {
                    builder[layer.Name] = sourceId;
                }
            }
        }

        return builder.ToImmutable();
    }

    private static NormalizedConfiguration NormalizeCore(List<JObject> documents,
        IReadOnlyList<ISourceProvider> providers,
        Dictionary<string, (string Layer, string Source, Dictionary<string, string> Fields, JObject Original)>
            overridePaths)
    {
        var connectionProfiles = ReadConnectionProfileProviders(documents);
        var sourceBuilder = ImmutableDictionary.CreateBuilder<string, NormalizedSource>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document["sources"] is not JObject sources) continue;
            foreach (var property in sources.Properties())
            {
                if (property.Value is not JObject definition) continue;
                sourceBuilder[property.Name] = BuildSource(property.Name, definition, providers,
                    connectionProfiles);
            }
        }

        var normalizedSources = sourceBuilder.ToImmutable();
        var security = documents.Select(document => document["sourceSecurity"]).OfType<JObject>().LastOrDefault();
        var rootArray = security?["allowedFileRoots"]?.ToObject<string[]>();
        if (rootArray == null)
        {
            rootArray = security == null
                ? InferLegacyFileRoots(normalizedSources)
                : [Directory.GetCurrentDirectory()];
        }

        ValidateFileRoots(rootArray);
        var filePolicy = new SourceFilePolicy(rootArray);

        var endpointsArray = security?["allowedRemoteEndpoints"]?.ToObject<string[]>();
        if (endpointsArray == null)
        {
            endpointsArray = security == null
                ? InferLegacyRemoteEndpoints(normalizedSources)
                : [];
        }

        var endpoints = ValidateRemoteEndpoints(endpointsArray);
        return new NormalizedConfiguration(documents.ToImmutableArray(), filePolicy, endpoints,
            normalizedSources, BuildLayerSources(documents), overridePaths);
    }

    private static NormalizedSource BuildSource(string id, JObject definition,
        IReadOnlyList<ISourceProvider> providers,
        IReadOnlyDictionary<string, string> connectionProfiles)
    {
        var provider = ResolveProvider(definition, providers, connectionProfiles);
        if (provider == null)
        {
            return new NormalizedSource(id, null, null, null, null, ImmutableArray<string>.Empty);
        }

        if (provider.StorageKind == SourceStorageKind.File)
        {
            var file = definition.Value<string>("file") ?? definition.Value<string>("uri");
            if (string.IsNullOrWhiteSpace(file))
            {
                return new NormalizedSource(id, provider.ProviderId, provider.StorageKind, null, null,
                    ImmutableArray<string>.Empty);
            }

            var fileDefinition = new FileSourceDefinition
            {
                Id = id,
                Name = definition.Value<string>("name") ?? id,
                Uri = file,
                Format = definition.Value<string>("format") ?? provider.DefaultFileFormat,
                LayerName = definition.Value<string>("layerName"),
                Encoding = definition.Value<string>("encoding"),
                SourceSrid = definition.Value<int?>("sourceSrid") ?? definition.Value<int?>("srid")
            };
            var paths = new List<string> { file };
            if (provider is IFileSourceDependencies dependencies)
            {
                paths.AddRange(dependencies.GetDependentFiles(fileDefinition)
                    .Where(path => !string.IsNullOrWhiteSpace(path)));
            }

            return new NormalizedSource(id, provider.ProviderId, provider.StorageKind, fileDefinition, null,
                paths.Distinct(StringComparer.Ordinal).ToImmutableArray());
        }

        var url = provider.StorageKind == SourceStorageKind.Remote
            ? definition.Value<string>("url") ?? definition.Value<string>("uri")
            : null;
        return new NormalizedSource(id, provider.ProviderId, provider.StorageKind, null, url,
            ImmutableArray<string>.Empty);
    }

    private static ISourceProvider ResolveProvider(JObject definition,
        IReadOnlyList<ISourceProvider> providers,
        IReadOnlyDictionary<string, string> connectionProfiles)
    {
        var providerText = definition.Value<string>("provider") ?? definition.Value<string>("type");
        if (providerText != null)
        {
            return SourceProviderNameResolver.Resolve(providers, providerText);
        }

        var profileRef = definition.Value<string>("profile") ?? definition.Value<string>("connectionProfileId");
        var endpointRef = definition.Value<string>("endpointProfileId");
        var connectionString = definition.Value<string>("connectionString");
        if (profileRef != null && connectionProfiles.TryGetValue(profileRef, out var profileProvider))
        {
            return SourceProviderNameResolver.Resolve(providers, profileProvider);
        }

        if (connectionString != null)
        {
            return SourceProviderNameResolver.Resolve(providers, "postgis");
        }

        if (profileRef != null || endpointRef != null)
        {
            return SourceProviderNameResolver.Resolve(providers, "wmts");
        }

        return null;
    }

    private static Dictionary<string, string> ReadConnectionProfileProviders(IEnumerable<JObject> documents)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document["connectionProfiles"] is not JObject profiles) continue;
            foreach (var profile in profiles.Properties())
            {
                if (profile.Value is not JObject section) continue;
                var provider = section.Value<string>("provider");
                if (!string.IsNullOrWhiteSpace(provider))
                {
                    result[profile.Name] = provider;
                }
            }
        }

        return result;
    }

    private static string[] InferLegacyFileRoots(IReadOnlyDictionary<string, NormalizedSource> sources)
    {
        var roots = new HashSet<string>(StringComparer.Ordinal)
        {
            Directory.GetCurrentDirectory()
        };
        foreach (var source in sources.Values)
        {
            if (source.StorageKind != SourceStorageKind.File || source.File == null) continue;
            var file = source.File.Uri;
            if (string.IsNullOrWhiteSpace(file) ||
                Uri.TryCreate(file, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                continue;
            }

            roots.Add(Path.GetDirectoryName(Path.GetFullPath(file)) ?? Directory.GetCurrentDirectory());
        }

        return roots.ToArray();
    }

    private static string[] InferLegacyRemoteEndpoints(IReadOnlyDictionary<string, NormalizedSource> sources)
    {
        var endpoints = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources.Values)
        {
            if (source.StorageKind != SourceStorageKind.Remote || string.IsNullOrWhiteSpace(source.Url) ||
                !TryCreateLegacyUri(source.Url, out var uri))
            {
                continue;
            }

            endpoints.Add(uri.GetLeftPart(UriPartial.Path));
        }

        return endpoints.ToArray();
    }

    private static bool TryCreateLegacyUri(string url, out Uri uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var template = url
            .Replace("{z}", "{0}", StringComparison.OrdinalIgnoreCase)
            .Replace("{y}", "{1}", StringComparison.OrdinalIgnoreCase)
            .Replace("{x}", "{2}", StringComparison.OrdinalIgnoreCase);
        return Uri.TryCreate(string.Format(template, 0, 0, 0), UriKind.Absolute, out uri);
    }

    private static void ValidateFileRoots(IEnumerable<string> roots)
    {
        var count = 0;
        foreach (var root in roots)
        {
            count++;
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            {
                throw new ModelValidationException("sourceSecurity.allowedFileRoots", "invalid",
                    "file roots must be absolute paths.");
            }
        }

        if (count == 0)
        {
            throw new ModelValidationException("sourceSecurity.allowedFileRoots", "required",
                "at least one file root is required.");
        }
    }

    private static ImmutableArray<string> ValidateRemoteEndpoints(IEnumerable<string> endpoints)
    {
        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (var endpoint in endpoints)
        {
            if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(uri.UserInfo))
            {
                throw new ModelValidationException("sourceSecurity.allowedRemoteEndpoints", "invalid",
                    "remote endpoints must be absolute HTTP or HTTPS URIs without credentials.");
            }

            builder.Add(uri.ToString());
        }

        return builder.ToImmutable();
    }
}
