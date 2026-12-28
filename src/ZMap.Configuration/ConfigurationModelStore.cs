using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using ZMap.Configuration.Builders;
using ZMap.Infrastructure;
using ZMap.Configuration.Migration;
using ZMap.Configuration.Stores;
using ZMap.Model;
using ZMap.Source;

namespace ZMap.Configuration;

/// <summary>
/// 从新旧混合 JSON 配置构建候选配置模型。
/// </summary>
public sealed class ConfigurationModelStore
{
    private readonly SourceCatalogStore _sourceStore;
    private readonly IStyleRuleStore _styleStore;
    private readonly ImmutableArray<ISourceProvider> _providers;
    private int _buildStarted;

    /// <summary>创建配置模型 Store。</summary>
    /// <param name="providers">候选专用的数据源 Provider；构建开始后由候选或失败清理负责释放。</param>
    /// <param name="secretResolver">连接密钥解析器。</param>
    /// <param name="remoteClient">远端数据源请求端口；本地数据源可为 null。</param>
    public ConfigurationModelStore(IEnumerable<ISourceProvider> providers, ISecretResolver secretResolver,
        ISourceRemoteClient remoteClient = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToImmutableArray();
        _sourceStore = new SourceCatalogStore(_providers, secretResolver, remoteClient);
        _styleStore = new StyleRuleStore();

    }

    /// <summary>
    /// 解析配置并构建候选模型。
    /// </summary>
    /// <param name="configurations">按优先顺序排列的 JSON 文档。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <param name="sldFiles">与配置指纹对应的已捕获 SLD 文件；为 null 时不加载 SLD。</param>
    /// <returns>完整候选模型；调用方负责释放其中的数据源目录。</returns>
    /// <exception cref="ArgumentNullException">配置文档集合为 null。</exception>
    /// <exception cref="InvalidOperationException">同一构建器已开始构建候选。</exception>
    public async Task<ConfigurationModel> BuildAsync(IEnumerable<JObject> configurations,
        CancellationToken cancellationToken = default, IReadOnlyDictionary<string, byte[]> sldFiles = null)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        EnsureSingleBuild();
        NormalizedConfiguration configuration;
        try
        {
            configuration = ConfigurationNormalizer.Normalize(configurations.Where(x => x != null).ToList(),
                _providers);
        }
        catch
        {
            DisposeProviders();
            throw;
        }

        return await BuildCoreAsync(configuration, sldFiles, cancellationToken);
    }

    /// <summary>从规范化配置构建候选模型，避免重复解析配置语义。</summary>
    /// <param name="configuration">规范化配置；不得为 null。</param>
    /// <param name="sldFiles">与配置指纹对应的已捕获 SLD 文件；为 null 时不加载 SLD。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>完整候选模型；调用方负责释放其中的数据源目录。</returns>
    public async Task<ConfigurationModel> BuildAsync(NormalizedConfiguration configuration,
        IReadOnlyDictionary<string, byte[]> sldFiles = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        EnsureSingleBuild();
        return await BuildCoreAsync(configuration, sldFiles, cancellationToken);
    }

    private void EnsureSingleBuild()
    {
        if (Interlocked.Exchange(ref _buildStarted, 1) != 0)
        {
            throw new InvalidOperationException("A configuration model store can build only one candidate.");
        }
    }

    private void DisposeProviders()
    {
        foreach (var provider in _providers.Distinct())
        {
            ResourceDisposal.DisposeSafely(provider as IDisposable);
        }
    }

    private async Task<ConfigurationModel> BuildCoreAsync(NormalizedConfiguration configuration,
        IReadOnlyDictionary<string, byte[]> sldFiles, CancellationToken cancellationToken)
    {
        SourceCatalog sources = null;
        try
        {
            var documents = configuration.Documents;
            var documentList = documents.ToList();
            var resources = ParseResourceGroups(documents);
            if (!resources.ContainsKey("default"))
            {
                resources = resources.Add("default", new ResourceGroupDefinition
                {
                    Id = "default",
                    Name = "default"
                });
            }
            var gridSets = GridSetStore.Build(documents);
            try { sources = await _sourceStore.BuildAsync(configuration, cancellationToken); }
            catch (ModelValidationException exception) when (configuration.TryMapOverrideError(exception.Path, out var fieldPath))
            {
                throw new ModelValidationException(fieldPath, exception.Code,
                    "the source override is invalid, unsupported, or could not be validated.");
            }
            await _styleStore.RefreshAsync(documentList, sources.FilePolicy);
            var rules = await _styleStore.GetAllAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var sldRules = LegacySldParser.Parse(sldFiles ?? new Dictionary<string, byte[]>());
            var styleDiagnostics = ImmutableArray.CreateBuilder<StyleMigrationDiagnostic>();
            var sheets = StyleSheetModelBuilder.Build(documents, rules, sources, sldRules, styleDiagnostics, cancellationToken);
            var layers = LayerGraphModelBuilder.ParseLayers(documents, resources, sources, sheets);
            var groups = LayerGraphModelBuilder.ParseGroups(documents, resources, layers);
            ModelReferenceValidator.Validate(resources, sheets, layers, groups);
            foreach (var layer in layers.Values)
            {
                var sourceProvider = sources.GetProvider(layer.DataBinding.SourceId);
                if (!sources.SourceInfos[layer.DataBinding.SourceId].Srid.HasValue)
                    throw new ModelValidationException($"sources.{layer.DataBinding.SourceId}.sourceSrid", "required",
                        "the source coordinate reference system is required for rendering.");
                if (!string.IsNullOrWhiteSpace(layer.DataBinding.QueryOptions.OrderBy) &&
                    !sourceProvider.SupportsOrderBy)
                    throw new ModelValidationException($"layers.{layer.Id}.orderBy", "unsupported",
                        "the source provider does not support ordered reads.");
            }
            ValidateFixedFilters(sources, layers, cancellationToken);
            await ValidateTileReadersAsync(sources, layers.Values, cancellationToken);
            return new ConfigurationModel(resources, sources, sheets, layers, groups,
                styleDiagnostics.ToImmutable(), gridSets);
        }
        catch
        {
            if (sources != null)
            {
                ResourceDisposal.DisposeSafely(sources);
            }
            else
            {
                DisposeProviders();
            }
            throw;
        }
    }

    // 验证已解析的固定过滤；请求过滤在请求选择阶段验证。
    private static void ValidateFixedFilters(SourceCatalog sources,
        ImmutableDictionary<string, LayerDefinition> layers, CancellationToken cancellationToken)
    {
        foreach (var (layerId, layer) in layers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(layer.DataBinding.FixedFilter))
                continue;

            var provider = sources.GetProvider(layer.DataBinding.SourceId);
            var info = sources.SourceInfos[layer.DataBinding.SourceId];
            var path = $"layers.{layerId}.sourceWhere";
            if (!provider.SupportsFixedFilter)
            {
                throw new ModelValidationException(path, "unsupported",
                    "the source provider cannot safely execute fixed filtering.");
            }
            try { provider.ValidateFixedFilter(layer.DataBinding.FixedFilter, info); }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                throw new ModelValidationException(path, "invalid",
                    "the fixed filter is invalid, unsupported, or refers to unreadable fields.");
            }
        }
    }

    // 提前验证请求渲染必需的网格与坐标系，避免候选发布后才发现无法定位源瓦片。
    private static async Task ValidateTileReadersAsync(SourceCatalog sources, IEnumerable<LayerDefinition> layers,
        CancellationToken cancellationToken)
    {
        foreach (var sourceId in layers.Select(layer => layer.DataBinding.SourceId).Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var provider = sources.GetProvider(sourceId);
            if (provider.DataKind != SourceDataKind.Tile) continue;
            var path = $"sources.{sourceId}";
            ISourceReader reader = null;
            try
            {
                var info = sources.SourceInfos[sourceId];
                reader = await provider.OpenAsync(sources.Sources[sourceId], info,
                    sources.CreateOpenContext(sourceId), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (reader is not ISpatialTileReader spatial || spatial.GridSet == null)
                    throw new ModelValidationException($"{path}.provider", "unsupported",
                        "tile source must expose its source grid.");
                var grid = spatial.GridSet;
                var declaredCrs = info.Srid is { } srid ? CoordinateReferenceSystem.Get(srid) : null;
                if (declaredCrs == null ||
                    (spatial.CoordinateSystem != null && !spatial.CoordinateSystem.EqualParams(declaredCrs)))
                    throw new ModelValidationException($"{path}.sourceSrid", "invalid",
                        "tile source coordinate system must match a supported EPSG identifier.");
                if (grid.Extent == null || grid.Extent.IsNull ||
                    !double.IsFinite(grid.Extent.MinX) || !double.IsFinite(grid.Extent.MaxX) ||
                    !double.IsFinite(grid.Extent.MinY) || !double.IsFinite(grid.Extent.MaxY) ||
                    grid.Extent.Width <= 0 || grid.Extent.Height <= 0 ||
                    grid.TileWidth <= 0 || grid.TileHeight <= 0 || grid.SRID != info.Srid ||
                    grid.GridLevels.Count == 0 || grid.ScaleDenominators.Count != grid.GridLevels.Count ||
                    grid.GridLevels.Any(entry => entry.Value == null ||
                        !string.Equals(entry.Key, entry.Value.Name, StringComparison.Ordinal) ||
                        entry.Value.NumTilesWidth <= 0 || entry.Value.NumTilesHeight <= 0 ||
                        !double.IsFinite(entry.Value.Resolution) || entry.Value.Resolution <= 0 ||
                        !double.IsFinite(entry.Value.ScaleDenominator) || entry.Value.ScaleDenominator <= 0 ||
                        !grid.ScaleDenominators.TryGetValue(entry.Value.ScaleDenominator, out var indexed) ||
                        !ReferenceEquals(indexed, entry.Value)))
                    throw new ModelValidationException($"{path}.gridSet", "invalid",
                        "tile source grid must contain an extent and usable matrix levels.");
            }
            catch (OperationCanceledException) { throw; }
            catch (ModelValidationException) { throw; }
            catch (Exception exception)
            {
                throw new ModelValidationException($"{path}.provider", "invalid",
                    $"tile source reader validation failed ({exception.GetType().Name}).");
            }
            finally
            {
                await ResourceDisposal.DisposeSafelyAsync(reader);
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static ImmutableDictionary<string, ResourceGroupDefinition> ParseResourceGroups(
        IEnumerable<JObject> documents)
    {
        var result = ImmutableDictionary.CreateBuilder<string, ResourceGroupDefinition>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document["resourceGroups"] is not JObject sections)
            {
                continue;
            }

            foreach (var property in sections.Properties())
            {
                if (property.Value is not JObject value || !result.TryAdd(property.Name,
                        new ResourceGroupDefinition
                        {
                            Id = property.Name,
                            Name = property.Name,
                            AuthorizationResourceId = value.Value<string>("authorizationResourceId") ??
                                value.Value<string>("authorizationId"),
                            Description = value.Value<string>("description")
                        }))
                {
                    throw new ModelValidationException($"resourceGroups.{property.Name}", "duplicate",
                        "resource group ids must be unique.");
                }
            }
        }

        return result.ToImmutable();
    }
}
