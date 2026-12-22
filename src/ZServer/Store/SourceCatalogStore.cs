using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Source;
using ZServer.Secrets;

namespace ZServer.Store;

/// <summary>
/// 从配置文档构建 V2 数据源目录：连接档案、数据源定义、Provider 与发现结果。
/// </summary>
/// <remarks>
/// <para>
/// 将兼容配置转换为运行时数据源目录；
/// 新目录由图层快照构建器消费。Provider 必须通过构造函数显式注册，
/// 不接受任意 CLR 类型名反射。
/// </para>
/// <para>
/// 构建失败时抛 <see cref="ModelValidationException"/> 或 <see cref="ArgumentException"/>，
/// 错误包含配置路径但不包含密码或完整连接串。
/// </para>
/// </remarks>
public sealed class SourceCatalogStore
{
    private readonly ImmutableDictionary<string, ISourceProvider> _providers;
    private readonly ISecretResolver _secretResolver;
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>
    /// 创建目录构建器。
    /// </summary>
    /// <param name="providers">已注册的 Provider；标识必须唯一且非空。</param>
    /// <param name="secretResolver">密钥解析器；不得为 null。</param>
    /// <param name="httpClientFactory">HTTP 客户端工厂；远端数据源需要，纯文件/数据库场景可为 null。</param>
    /// <exception cref="ArgumentException">Provider 列表为空、标识重复或包含 null。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="secretResolver"/> 为 null。</exception>
    public SourceCatalogStore(IEnumerable<ISourceProvider> providers, ISecretResolver secretResolver,
        IHttpClientFactory httpClientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(secretResolver);

        var builder = ImmutableDictionary.CreateBuilder<string, ISourceProvider>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            if (provider == null)
            {
                throw new ArgumentException("Provider list must not contain null.", nameof(providers));
            }

            if (string.IsNullOrWhiteSpace(provider.ProviderId))
            {
                throw new ArgumentException("Provider id is required.", nameof(providers));
            }

            if (!builder.TryAdd(provider.ProviderId, provider))
            {
                throw new ArgumentException($"Duplicate provider '{provider.ProviderId}'.", nameof(providers));
            }
        }

        if (builder.Count == 0)
        {
            throw new ArgumentException("At least one source provider is required.", nameof(providers));
        }

        _providers = builder.ToImmutable();
        _secretResolver = secretResolver;
        _httpClientFactory = httpClientFactory;
    }

    /// <summary>
    /// 从配置文档构建候选数据源目录。
    /// </summary>
    /// <param name="configurations">按加载顺序排列的配置文档；不得为 null。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>不可变数据源目录；调用方负责释放。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configurations"/> 为 null。</exception>
    /// <exception cref="ModelValidationException">配置字段缺失、冲突或 Provider 不支持。</exception>
    /// <exception cref="OperationCanceledException">构建被取消。</exception>
    public async Task<SourceCatalog> BuildAsync(IEnumerable<JObject> configurations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        var documents = configurations.Where(document => document != null).ToList();

        var security = documents.Select(document => document["sourceSecurity"]).OfType<JObject>().LastOrDefault();
        var rootArray = security?["allowedFileRoots"]?.ToObject<string[]>() ?? [Directory.GetCurrentDirectory()];
        var endpointsArray = security?["allowedRemoteEndpoints"]?.ToObject<string[]>() ?? [];
        ValidateFileRoots(rootArray);
        var filePolicy = new SourceFilePolicy(rootArray);
        var endpoints = ValidateRemoteEndpoints(endpointsArray);

        var profiles = ParseConnectionProfiles(documents);
        var endpointProfiles = ParseRemoteEndpointProfiles(documents);

        var connections = new Dictionary<string, ResolvedConnectionProfile>(StringComparer.Ordinal);
        var sources = ImmutableDictionary.CreateBuilder<string, SourceDefinition>(StringComparer.Ordinal);
        var infos = ImmutableDictionary.CreateBuilder<string, SourceInfo>(StringComparer.Ordinal);
        var sourceProviders = ImmutableDictionary.CreateBuilder<string, ISourceProvider>(StringComparer.Ordinal);
        var sourceConnections = new Dictionary<string, ResolvedConnectionProfile>(StringComparer.Ordinal);
        var pending = new List<PendingSource>();
        var sourceIds = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (var document in documents)
            {
                if (document.SelectToken("sources") is not { } token)
                {
                    continue;
                }

                if (token is not JObject sections)
                {
                    throw new ModelValidationException("sources", "invalid", "sources must be an object.");
                }

                foreach (var section in sections.Properties())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(section.Name) || section.Value is not JObject definition)
                    {
                        throw new ModelValidationException($"sources.{section.Name}", "invalid",
                            "source definition must be an object.");
                    }

                    if (!sourceIds.Add(section.Name))
                    {
                        throw new ModelValidationException($"sources.{section.Name}", "duplicate",
                            "source ids must be unique.");
                    }

                    var parsed = await ParseSourceAsync(section.Name, definition, profiles, endpointProfiles,
                        connections, endpoints, cancellationToken);
                    ModelValidation.ValidateSource(parsed.Definition);

                    if (!_providers.TryGetValue(parsed.ProviderId, out var provider))
                    {
                        throw new ModelValidationException($"sources.{section.Name}.provider", "invalid",
                            $"provider '{parsed.ProviderId}' is not registered.");
                    }

                    if (parsed.Definition is DatabaseSourceDefinition && provider.DataKind != SourceDataKind.Vector)
                    {
                        throw new ModelValidationException($"sources.{section.Name}.provider", "invalid",
                            "database sources require a vector provider.");
                    }
                    if (parsed.Definition is DatabaseSourceDefinition databaseDefinition &&
                        (!string.IsNullOrWhiteSpace(databaseDefinition.IdColumn) || !databaseDefinition.Properties.IsDefaultOrEmpty) &&
                        !provider.SupportsSourceProperties)
                        throw new ModelValidationException($"sources.{section.Name}." +
                            (databaseDefinition.Properties.IsDefaultOrEmpty ? "idColumn" : "properties"), "unsupported",
                            "the source provider cannot preserve configured ID or property columns.");

                    var remoteEndpoint = parsed.Definition is RemoteSourceDefinition remoteDefinition &&
                                         endpointProfiles.TryGetValue(remoteDefinition.EndpointProfileId, out var profile)
                        ? profile
                        : null;
                    var context = new SourceOpenContext(parsed.Connection, filePolicy, endpoints, _httpClientFactory,
                        remoteEndpoint);
                    pending.Add(new PendingSource(section.Name, parsed.Definition, provider, context,
                        parsed.Connection));
                }
            }

            foreach (var group in pending.GroupBy(item => item.Provider is IBatchSourceProvider
                         ? (item.Provider, item.Connection?.Identity ?? string.Empty)
                         : (item.Provider, item.SourceId)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var provider = group.First().Provider;
                IReadOnlyDictionary<string, SourceInfo> discovered;
                if (provider is IBatchSourceProvider batchProvider)
                {
                    try
                    {
                        discovered = await batchProvider.DiscoverBatchAsync(group
                            .Select(item => new SourceDiscoveryRequest(item.SourceId, item.Definition, item.Context))
                            .ToArray(), cancellationToken);
                    }
                    catch (DatasetValidationException exception)
                    {
                        var items = group.ToArray();
                        var item = exception.DatasetIndex >= 0 && exception.DatasetIndex < items.Length
                            ? items[exception.DatasetIndex] : items[0];
                        var field = exception.ParamName is "Table" or "Geometry" or "Id" or "Properties" or "Where"
                            ? "." + exception.ParamName : string.Empty;
                        throw new ModelValidationException(
                            $"sources.{item.SourceId}{field}", "invalid", "source dataset validation failed.");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (ModelValidationException)
                    {
                        throw;
                    }
                    catch (NotSupportedException)
                    {
                        throw new ModelValidationException($"sources.{group.First().SourceId}.provider",
                            "unsupported", "source discovery is unsupported.");
                    }
                    catch (ArgumentException)
                    {
                        throw new ModelValidationException($"sources.{group.First().SourceId}", "invalid",
                            "source discovery arguments are invalid.");
                    }
                    catch (Exception)
                    {
                        throw new ModelValidationException($"sources.{group.First().SourceId}", "invalid",
                            "source discovery failed.");
                    }
                }
                else
                {
                    var single = new Dictionary<string, SourceInfo>(StringComparer.Ordinal);
                    foreach (var item in group)
                        single[item.SourceId] = await DiscoverSingleAsync(item, cancellationToken);
                    discovered = single;
                }

                foreach (var item in group)
                {
                    if (discovered == null || !discovered.TryGetValue(item.SourceId, out var info) || info == null)
                        throw new ModelValidationException($"sources.{item.SourceId}", "invalid",
                            "source discovery returned no metadata.");
                    info = NormalizeSourceInfo(item, info);
                    ModelValidation.ValidateSourceInfo(info, $"sources.{item.SourceId}");
                    sources.Add(item.SourceId, item.Definition);
                    infos.Add(item.SourceId, info);
                    sourceProviders.Add(item.SourceId, item.Provider);
                    if (item.Connection != null)
                        sourceConnections.Add(item.SourceId, item.Connection);
                }
            }

            return new SourceCatalog(profiles, sources.ToImmutable(), infos.ToImmutable(),
                sourceConnections.ToImmutableDictionary(StringComparer.Ordinal), endpointProfiles,
                sourceProviders.ToImmutable(), _providers.Values.ToImmutableArray(), filePolicy, endpoints,
                _httpClientFactory);
        }
        catch
        {
            foreach (var connection in connections.Values.Distinct())
            {
                ResourceDisposal.DisposeSafely(connection);
            }

            throw;
        }

        async Task<SourceInfo> DiscoverSingleAsync(PendingSource item, CancellationToken token)
        {
            try
            {
                return await item.Provider.DiscoverAsync(item.Definition, item.Context, token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ModelValidationException)
            {
                throw;
            }
            catch (NotSupportedException exception)
            {
                throw new ModelValidationException($"sources.{item.SourceId}.provider", "unsupported",
                    exception.Message);
            }
            catch (ArgumentException exception)
            {
                throw new ModelValidationException($"sources.{item.SourceId}", "invalid", exception.Message);
            }
            catch (Exception)
            {
                throw new ModelValidationException($"sources.{item.SourceId}", "invalid",
                    "source discovery failed.");
            }
        }

        static SourceInfo NormalizeSourceInfo(PendingSource item, SourceInfo info)
        {
            var expectedSrid = item.Definition switch
            {
                DatabaseSourceDefinition database => database.SourceSrid,
                FileSourceDefinition file => file.SourceSrid,
                RemoteSourceDefinition remote => remote.SourceSrid,
                _ => null
            };
            if (expectedSrid.HasValue && info.Srid.HasValue && expectedSrid.Value != info.Srid.Value)
                throw new ModelValidationException($"sources.{item.SourceId}.sourceSrid", "invalid",
                    "configured SRID conflicts with discovered SRID.");
            return !info.Srid.HasValue && expectedSrid.HasValue
                ? info with { Srid = expectedSrid.Value }
                : info;
        }
    }

    /// <summary>
    /// 基于原数据集生成图层覆盖定义；共享连接档案，不复制物理连接。
    /// </summary>
    /// <param name="source">原数据库数据源；不得为 null。</param>
    /// <param name="tableOrView">覆盖后的表名或视图名；不得为空。</param>
    /// <param name="sourceSrid">覆盖后的 SRID；可为 null。</param>
    /// <returns>新的数据库数据源定义，连接档案标识与原定义相同。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> 为 null。</exception>
    /// <exception cref="ArgumentException">源不是数据库数据源或表名为空。</exception>
    public static DatabaseSourceDefinition BuildDatasetOverride(DatabaseSourceDefinition source,
        string tableOrView, int? sourceSrid)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(tableOrView))
        {
            throw new ArgumentException("Dataset table or view is required.", nameof(tableOrView));
        }

        return source with
        {
            TableOrView = tableOrView,
            SourceSrid = sourceSrid ?? source.SourceSrid
        };
    }

    private static ImmutableDictionary<string, ConnectionProfileDefinition> ParseConnectionProfiles(
        IEnumerable<JObject> documents)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, ConnectionProfileDefinition>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document.SelectToken("connectionProfiles") is not { } token)
            {
                continue;
            }

            if (token is not JObject sections)
            {
                throw new ModelValidationException("connectionProfiles", "invalid",
                    "connectionProfiles must be an object.");
            }

            foreach (var section in sections.Properties())
            {
                if (string.IsNullOrWhiteSpace(section.Name) || section.Value is not JObject definition)
                {
                    throw new ModelValidationException($"connectionProfiles.{section.Name}", "invalid",
                        "connection profile must be an object.");
                }

                if (builder.ContainsKey(section.Name))
                {
                    throw new ModelValidationException($"connectionProfiles.{section.Name}", "duplicate",
                        "connection profile ids must be unique.");
                }

                var profile = ParseConnectionProfile(section.Name, definition);
                ModelValidation.ValidateConnectionProfile(profile);
                builder.Add(section.Name, profile);
            }
        }

        return builder.ToImmutable();
    }

    private static ConnectionProfileDefinition ParseConnectionProfile(string id, JObject section)
    {
        EnsureKnownFields(section, $"connectionProfiles.{id}",
            "provider", "host", "port", "database", "username", "passwordSecretRef",
            "connectionTimeout", "commandTimeout", "sslMode", "pooling", "options");

        var provider = section.Value<string>("provider")?.ToLowerInvariant();
        if (provider is not ("postgis" or "postgresql"))
        {
            throw new ModelValidationException($"connectionProfiles.{id}.provider", "invalid",
                "only postgis/postgresql profiles are supported.");
        }

        provider = "postgis";
        var pooling = new PoolingOptions();
        if (section["pooling"] is JObject poolingSection)
        {
            EnsureKnownFields(poolingSection, $"connectionProfiles.{id}.pooling",
                "enabled", "minPoolSize", "maxPoolSize");
            pooling = new PoolingOptions
            {
                Enabled = poolingSection.Value<bool?>("enabled") ?? true,
                MinPoolSize = poolingSection.Value<int?>("minPoolSize"),
                MaxPoolSize = poolingSection.Value<int?>("maxPoolSize")
            };
        }

        var options = ImmutableDictionary<string, string>.Empty;
        if (section["options"] is JObject optionSection)
        {
            options = optionSection.Properties().ToImmutableDictionary(
                property => property.Name,
                property => property.Value.Value<string>() ?? string.Empty,
                StringComparer.Ordinal);
        }

        return new ConnectionProfileDefinition
        {
            Id = id,
            Provider = provider,
            Host = section.Value<string>("host"),
            Port = section.Value<int?>("port") ?? 5432,
            Database = section.Value<string>("database"),
            Username = section.Value<string>("username"),
            PasswordSecretRef = section.Value<string>("passwordSecretRef"),
            Pooling = pooling,
            ConnectionTimeout = Seconds(section, "connectionTimeout"),
            CommandTimeout = Seconds(section, "commandTimeout"),
            SslMode = section.Value<string>("sslMode"),
            Options = options
        };
    }

    private static ImmutableDictionary<string, RemoteEndpointProfileDefinition> ParseRemoteEndpointProfiles(
        IEnumerable<JObject> documents)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, RemoteEndpointProfileDefinition>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document.SelectToken("remoteEndpointProfiles") is not { } token)
            {
                continue;
            }

            if (token is not JObject sections)
            {
                throw new ModelValidationException("remoteEndpointProfiles", "invalid",
                    "remoteEndpointProfiles must be an object.");
            }

            foreach (var section in sections.Properties())
            {
                if (string.IsNullOrWhiteSpace(section.Name) || section.Value is not JObject definition)
                {
                    throw new ModelValidationException($"remoteEndpointProfiles.{section.Name}", "invalid",
                        "remote endpoint profile must be an object.");
                }

                if (builder.ContainsKey(section.Name))
                {
                    throw new ModelValidationException($"remoteEndpointProfiles.{section.Name}", "duplicate",
                        "remote endpoint profile ids must be unique.");
                }

                var profile = ParseRemoteEndpointProfile(section.Name, definition);
                ModelValidation.ValidateRemoteEndpointProfile(profile);
                builder.Add(section.Name, profile);
            }
        }

        return builder.ToImmutable();
    }

    private static RemoteEndpointProfileDefinition ParseRemoteEndpointProfile(string id, JObject section)
    {
        EnsureKnownFields(section, $"remoteEndpointProfiles.{id}",
            "baseUri", "authentication", "connectTimeout", "requestTimeout", "maxConnectionsPerServer",
            "retryPolicy", "proxy", "cachePolicy", "headers");

        var baseUri = section.Value<string>("baseUri");
        if (!Uri.TryCreate(baseUri, UriKind.Absolute, out var uri))
        {
            throw new ModelValidationException($"remoteEndpointProfiles.{id}.baseUri", "invalid",
                "base URI must be an absolute URI.");
        }

        RemoteAuthentication authentication = null;
        if (section["authentication"] is JObject authSection)
        {
            EnsureKnownFields(authSection, $"remoteEndpointProfiles.{id}.authentication", "scheme", "secretRef");
            authentication = new RemoteAuthentication
            {
                Scheme = authSection.Value<string>("scheme"),
                SecretRef = authSection.Value<string>("secretRef")
            };
        }

        var retry = new RemoteRetryPolicy();
        if (section["retryPolicy"] is JObject retrySection)
        {
            EnsureKnownFields(retrySection, $"remoteEndpointProfiles.{id}.retryPolicy",
                "maxAttempts", "initialDelay", "retryNotFound");
            retry = new RemoteRetryPolicy
            {
                MaxAttempts = retrySection.Value<int?>("maxAttempts") ?? 1,
                InitialDelay = Milliseconds(retrySection, "initialDelay") ?? TimeSpan.Zero,
                RetryNotFound = retrySection.Value<bool?>("retryNotFound") ?? false
            };
        }

        var cache = new RemoteCachePolicy();
        if (section["cachePolicy"] is JObject cacheSection)
        {
            EnsureKnownFields(cacheSection, $"remoteEndpointProfiles.{id}.cachePolicy", "enabled", "ttl");
            cache = new RemoteCachePolicy
            {
                Enabled = cacheSection.Value<bool?>("enabled") ?? false,
                Ttl = Seconds(cacheSection, "ttl")
            };
        }

        var headers = ImmutableDictionary<string, string>.Empty;
        if (section["headers"] is JObject headerSection)
        {
            headers = headerSection.Properties().ToImmutableDictionary(
                property => property.Name,
                property => property.Value.Value<string>() ?? string.Empty,
                StringComparer.OrdinalIgnoreCase);
        }

        return new RemoteEndpointProfileDefinition
        {
            Id = id,
            BaseUri = uri,
            Authentication = authentication,
            ConnectTimeout = Seconds(section, "connectTimeout"),
            RequestTimeout = Seconds(section, "requestTimeout"),
            MaxConnectionsPerServer = section.Value<int?>("maxConnectionsPerServer"),
            RetryPolicy = retry,
            Proxy = section.Value<string>("proxy"),
            CachePolicy = cache,
            Headers = headers
        };
    }

    private async Task<ParsedSource> ParseSourceAsync(string id, JObject section,
        ImmutableDictionary<string, ConnectionProfileDefinition> profiles,
        ImmutableDictionary<string, RemoteEndpointProfileDefinition> endpointProfiles,
        IDictionary<string, ResolvedConnectionProfile> connections,
        ImmutableArray<string> endpoints,
        CancellationToken cancellationToken)
    {
        var path = $"sources.{id}";
        var profileRef = ReadProfileReference(path, section);
        var connectionString = section.Value<string>("connectionString");
        if (profileRef != null && connectionString != null)
        {
            throw new ModelValidationException($"{path}.connectionString", "invalid",
                "connectionString cannot be combined with a profile.");
        }

        var endpointRef = section.Value<string>("endpointProfileId");
        var providerText = section.Value<string>("provider") ?? section.Value<string>("type");
        var providerId = ResolveProviderId(path, providerText, profileRef, endpointRef, profiles, connectionString);
        if (!_providers.TryGetValue(providerId, out var provider))
        {
            throw new ModelValidationException($"{path}.provider", "invalid",
                $"provider '{providerId}' is not registered.");
        }

        var storage = GetStorageKind(providerId, provider.DataKind);
        EnsureStorageFields(storage, section, path);

        if (profileRef != null)
        {
            if (!profiles.TryGetValue(profileRef, out var profile))
            {
                if (endpointProfiles.ContainsKey(profileRef))
                {
                    if (storage != SourceStorageKind.Remote)
                    {
                        throw new ModelValidationException($"{path}.provider", "invalid",
                            "provider is incompatible with a remote endpoint profile.");
                    }

                    return ParseRemote(id, section, profileRef, endpointProfiles, providerId, endpoints);
                }

                throw new ModelValidationException($"{path}.profile", "invalid", "profile does not exist.");
            }

            if (storage != SourceStorageKind.Database)
            {
                throw new ModelValidationException($"{path}.provider", "invalid",
                    "provider is incompatible with a connection profile.");
            }

            var connection = await ResolveProfileAsync(profile, connections, cancellationToken);
            return new ParsedSource(ParseDatabase(id, section, profileRef), providerId, connection);
        }

        switch (storage)
        {
            case SourceStorageKind.Database:
                if (connectionString == null)
                {
                    throw new ModelValidationException($"{path}.connectionString", "required",
                        "database sources require a profile or connectionString.");
                }

                var legacy = new ResolvedConnectionProfile($"legacy:{id}", providerId, connectionString, true);
                connections[$"legacy:{id}"] = legacy;
                return new ParsedSource(ParseDatabase(id, section, $"legacy:{id}"), providerId, legacy);

            case SourceStorageKind.File:
                return new ParsedSource(ParseFile(id, section, providerId), providerId, null);

            case SourceStorageKind.Remote:
                return ParseRemote(id, section, null, endpointProfiles, providerId, endpoints);

            default:
                throw new ModelValidationException($"{path}.provider", "invalid",
                    "provider data kind is not supported.");
        }
    }

    private static void EnsureStorageFields(SourceStorageKind storage, JObject section, string path)
    {
        switch (storage)
        {
            case SourceStorageKind.Database:
                EnsureKnownFields(section, path, "provider", "type", "profile", "connectionProfileId",
                    "connectionString", "name", "tableOrView", "table", "schema", "geometryColumn",
                    "geometry", "idColumn", "id", "properties", "sourceSrid", "srid");
                break;
            case SourceStorageKind.File:
                EnsureKnownFields(section, path, "provider", "type", "name", "file", "uri", "format",
                    "layerName", "encoding", "sourceSrid", "srid");
                break;
            case SourceStorageKind.Remote:
                EnsureKnownFields(section, path, "provider", "type", "profile", "connectionProfileId",
                    "endpointProfileId", "protocol", "name", "layer", "style", "matrixSet", "format",
                    "sourceSrid", "srid", "url");
                break;
        }
    }

    private static SourceStorageKind GetStorageKind(string providerId, SourceDataKind dataKind)
    {
        return providerId switch
        {
            "postgis" or "postgresql" => SourceStorageKind.Database,
            "shapefile" or "cog" or "gdal" => SourceStorageKind.File,
            "wmts" => SourceStorageKind.Remote,
            _ => dataKind switch
            {
                SourceDataKind.Vector => SourceStorageKind.Database,
                SourceDataKind.Raster => SourceStorageKind.File,
                SourceDataKind.Tile => SourceStorageKind.Remote,
                _ => SourceStorageKind.Database
            }
        };
    }

    private static string ReadProfileReference(string path, JObject section)
    {
        var profile = section.Value<string>("profile");
        var connectionProfile = section.Value<string>("connectionProfileId");
        if (profile != null && connectionProfile != null && profile != connectionProfile)
        {
            throw new ModelValidationException($"{path}.connectionProfileId", "invalid",
                "conflicting profile references.");
        }

        var result = profile ?? connectionProfile;
        if (result != null && string.IsNullOrWhiteSpace(result))
        {
            throw new ModelValidationException($"{path}.profile", "invalid", "profile reference must not be empty.");
        }

        return result;
    }

    private string ResolveProviderId(string path, string providerText, string profileRef,
        string endpointRef, ImmutableDictionary<string, ConnectionProfileDefinition> profiles,
        string connectionString)
    {
        if (providerText != null)
        {
            var mapped = MapProviderText(providerText);
            if (mapped == null)
            {
                throw new ModelValidationException($"{path}.provider", "invalid",
                    "provider is not supported by the V2 source catalog.");
            }

            return mapped;
        }

        if (profileRef != null && profiles.TryGetValue(profileRef, out var profile))
        {
            return profile.Provider == "postgresql" ? "postgis" : profile.Provider;
        }

        if (connectionString != null)
        {
            return "postgis";
        }

        if (profileRef != null || endpointRef != null)
        {
            return "wmts";
        }

        throw new ModelValidationException($"{path}.provider", "required", "provider is required.");
    }

    /// <summary>将支持的新旧 Provider 名称映射到 V2 稳定标识；未知名称返回 null。</summary>
    /// <param name="providerText">非空的配置 Provider 名称或旧 CLR 类型名。</param>
    /// <returns>稳定标识；不支持的名称返回 null。</returns>
    internal static string MapProviderText(string providerText)
    {
        var normalized = providerText.Trim();
        if (normalized.Contains("PostgreSource", StringComparison.OrdinalIgnoreCase))
        {
            return "postgis";
        }

        if (normalized.Contains("ShapeFileSource", StringComparison.OrdinalIgnoreCase))
        {
            return "shapefile";
        }

        if (normalized.Contains("COGGeoTiffSource", StringComparison.OrdinalIgnoreCase))
        {
            return "cog";
        }

        if (normalized.Contains("GDALSource", StringComparison.OrdinalIgnoreCase))
        {
            return "gdal";
        }

        if (normalized.Contains("RemoteWmtsSource", StringComparison.OrdinalIgnoreCase))
        {
            return "wmts";
        }

        return normalized.ToLowerInvariant() switch
        {
            "postgis" or "postgresql" => "postgis",
            "shapefile" => "shapefile",
            "cog" => "cog",
            "gdal" => "gdal",
            "wmts" => "wmts",
            _ => null
        };
    }

    private static DatabaseSourceDefinition ParseDatabase(string id, JObject section, string profileId)
    {
        var path = $"sources.{id}";
        var table = section.Value<string>("tableOrView") ?? section.Value<string>("table");
        if (string.IsNullOrWhiteSpace(table))
        {
            throw new ModelValidationException($"{path}.tableOrView", "required", "table or view is required.");
        }
        var propertiesToken = section["properties"];
        if (propertiesToken != null && propertiesToken.Type != JTokenType.Null &&
            (propertiesToken is not JArray array || array.Any(value => value.Type != JTokenType.String)))
            throw new ModelValidationException($"{path}.properties", "invalid", "source properties must be a string array.");

        return new DatabaseSourceDefinition
        {
            Id = id,
            Name = section.Value<string>("name") ?? id,
            ConnectionProfileId = profileId,
            Schema = section.Value<string>("schema"),
            TableOrView = table,
            GeometryColumn = section.Value<string>("geometryColumn") ?? section.Value<string>("geometry"),
            IdColumn = section.Value<string>("idColumn") ?? section.Value<string>("id"),
            Properties = propertiesToken is JArray properties
                ? properties.Select(value => value.Value<string>()).ToImmutableArray()
                : ImmutableArray<string>.Empty,
            SourceSrid = section.Value<int?>("sourceSrid") ?? section.Value<int?>("srid")
        };
    }

    private static FileSourceDefinition ParseFile(string id, JObject section, string providerId)
    {
        var path = $"sources.{id}";
        var uri = section.Value<string>("file") ?? section.Value<string>("uri");
        if (string.IsNullOrWhiteSpace(uri))
        {
            throw new ModelValidationException($"{path}.file", "required", "file or uri is required.");
        }

        return new FileSourceDefinition
        {
            Id = id,
            Name = section.Value<string>("name") ?? id,
            Uri = uri,
            Format = section.Value<string>("format") ?? providerId,
            LayerName = section.Value<string>("layerName"),
            Encoding = section.Value<string>("encoding"),
            SourceSrid = section.Value<int?>("sourceSrid") ?? section.Value<int?>("srid")
        };
    }

    private ParsedSource ParseRemote(string id, JObject section, string profileId,
        ImmutableDictionary<string, RemoteEndpointProfileDefinition> endpointProfiles, string providerId,
        ImmutableArray<string> endpoints)
    {
        var path = $"sources.{id}";
        var endpointRef = section.Value<string>("endpointProfileId") ?? profileId;
        var url = section.Value<string>("url") ?? section.Value<string>("uri");
        if (endpointRef == null && string.IsNullOrWhiteSpace(url))
        {
            throw new ModelValidationException($"{path}.url", "required",
                "remote sources require an endpoint profile or url template.");
        }

        RemoteEndpointProfileDefinition endpointProfile = null;
        if (endpointRef != null && !endpointProfiles.TryGetValue(endpointRef, out endpointProfile))
        {
            throw new ModelValidationException($"{path}.endpointProfileId", "invalid",
                "remote endpoint profile does not exist.");
        }

        if (endpointProfile != null)
        {
            EnsureEndpointAllowed($"{path}.endpointProfileId", endpointProfile.BaseUri.ToString(), endpoints);
        }

        var protocolText = section.Value<string>("protocol");
        var protocol = protocolText?.ToLowerInvariant() switch
        {
            null or "wmts" => RemoteSourceProtocol.Wmts,
            "wms" => RemoteSourceProtocol.Wms,
            "xyz" => RemoteSourceProtocol.Xyz,
            _ => throw new ModelValidationException($"{path}.protocol", "invalid", "remote protocol is not supported.")
        };
        if (protocol != RemoteSourceProtocol.Wmts)
        {
            throw new ModelValidationException($"{path}.protocol", "unsupported",
                "only WMTS remote sources are supported in the first version.");
        }

        if (url != null && endpointRef != null)
        {
            throw new ModelValidationException($"{path}.url", "invalid",
                "url template cannot be combined with an endpoint profile.");
        }

        if (!string.IsNullOrWhiteSpace(url))
        {
            EnsureEndpointAllowed($"{path}.url", url, endpoints);
        }

        return new ParsedSource(new RemoteSourceDefinition
        {
            Id = id,
            Name = section.Value<string>("name") ?? id,
            EndpointProfileId = endpointRef ?? $"legacy:{id}",
            Protocol = protocol,
            Layer = section.Value<string>("layer"),
            Style = section.Value<string>("style"),
            MatrixSet = section.Value<string>("matrixSet"),
            Format = section.Value<string>("format") ?? "png",
            SourceSrid = section.Value<int?>("sourceSrid") ?? section.Value<int?>("srid"),
            Url = url
        }, providerId, null);
    }

    private async Task<ResolvedConnectionProfile> ResolveProfileAsync(ConnectionProfileDefinition profile,
        IDictionary<string, ResolvedConnectionProfile> connections, CancellationToken cancellationToken)
    {
        if (connections.TryGetValue(profile.Id, out var existing))
        {
            return existing;
        }

        if (profile.Options.Count > 0)
        {
            throw new ModelValidationException($"connectionProfiles.{profile.Id}.options", "unsupported",
                "provider-specific connection options are not supported in the first version.");
        }

        string password;
        try
        {
            password = await _secretResolver.ResolveAsync(profile.PasswordSecretRef, cancellationToken);
        }
        catch (InvalidOperationException exception)
        {
            throw new ModelValidationException($"connectionProfiles.{profile.Id}.passwordSecretRef", "required",
                exception.Message);
        }

        var connectionString = BuildConnectionString(profile, password);
        var connection = new ResolvedConnectionProfile(profile.Id, profile.Provider, connectionString, false,
            profile.Pooling, profile.ConnectionTimeout, profile.CommandTimeout, profile.SslMode);
        connections.Add(profile.Id, connection);
        return connection;
    }

    private static string BuildConnectionString(ConnectionProfileDefinition profile, string password)
    {
        var builder = new DbConnectionStringBuilder
        {
            ["Host"] = profile.Host,
            ["Port"] = profile.Port,
            ["Database"] = profile.Database,
            ["Username"] = profile.Username,
            ["Password"] = password
        };

        if (profile.ConnectionTimeout.HasValue)
        {
            builder["Timeout"] = ((int)profile.ConnectionTimeout.Value.TotalSeconds)
                .ToString(CultureInfo.InvariantCulture);
        }

        if (profile.CommandTimeout.HasValue)
        {
            builder["Command Timeout"] = ((int)profile.CommandTimeout.Value.TotalSeconds)
                .ToString(CultureInfo.InvariantCulture);
        }

        if (!string.IsNullOrWhiteSpace(profile.SslMode))
        {
            builder["SSL Mode"] = profile.SslMode;
        }

        if (!profile.Pooling.Enabled)
        {
            builder["Pooling"] = "false";
        }

        if (profile.Pooling.MinPoolSize.HasValue)
        {
            builder["Minimum Pool Size"] = profile.Pooling.MinPoolSize.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (profile.Pooling.MaxPoolSize.HasValue)
        {
            builder["Maximum Pool Size"] = profile.Pooling.MaxPoolSize.Value.ToString(CultureInfo.InvariantCulture);
        }

        return builder.ConnectionString;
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

    private static void EnsureEndpointAllowed(string path, string candidate, ImmutableArray<string> endpoints)
    {
        if (string.IsNullOrWhiteSpace(candidate) || !Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.Contains("%5c", StringComparison.OrdinalIgnoreCase))
        {
            throw new ModelValidationException(path, "invalid",
                "remote source requires an absolute HTTP or HTTPS URI without credentials.");
        }

        var allowed = endpoints.Any(endpoint =>
            Uri.TryCreate(endpoint, UriKind.Absolute, out var allowedUri) &&
            string.Equals(allowedUri.Scheme, uri.Scheme, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(allowedUri.IdnHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase) &&
            allowedUri.Port == uri.Port &&
            (allowedUri.AbsolutePath == "/" || uri.AbsolutePath.Equals(allowedUri.AbsolutePath, StringComparison.Ordinal) ||
             uri.AbsolutePath.StartsWith(allowedUri.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal)));
        if (!allowed)
        {
            throw new ModelValidationException(path, "forbidden", "remote endpoint is not allowed.");
        }
    }

    private static TimeSpan? Seconds(JObject section, string field)
    {
        var value = section.Value<double?>(field);
        return value.HasValue ? TimeSpan.FromSeconds(value.Value) : null;
    }

    private static TimeSpan? Milliseconds(JObject section, string field)
    {
        var value = section.Value<double?>(field);
        return value.HasValue ? TimeSpan.FromMilliseconds(value.Value) : null;
    }

    private static void EnsureKnownFields(JObject section, string path, params string[] allowed)
    {
        var names = new HashSet<string>(allowed, StringComparer.Ordinal);
        foreach (var property in section.Properties())
        {
            if (!names.Contains(property.Name))
            {
                throw new ModelValidationException($"{path}.{property.Name}", "unsupported",
                    "configuration field is not supported in the first version.");
            }
        }
    }

    private enum SourceStorageKind
    {
        Database,
        File,
        Remote
    }

    private sealed record ParsedSource(SourceDefinition Definition, string ProviderId,
        ResolvedConnectionProfile Connection);

    private sealed record PendingSource(string SourceId, SourceDefinition Definition,
        ISourceProvider Provider, SourceOpenContext Context, ResolvedConnectionProfile Connection);
}
