using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Store;
using ZMap.Style;
using ZMap.TileGrid;
using ZServer.Model;
using ZServer.Rendering;
using ZServer.Runtime;

namespace ZServer.Tests;

/// <summary>验证 Runtime WMTS 能力文档只广告授权目标和可编码格式。</summary>
public class RuntimeWmtsCapabilitiesTests
{
    /// <summary>能力文档包含 Runtime 图层、样式、格式和矩阵。</summary>
    [Fact]
    public async Task EmitsRuntimeLayerAndTileMatrix()
    {
        var provider = new FakeProvider();
        var model = CreateModel(provider);
        using var snapshots = new RuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version)));
        await snapshots.PublishAsync([]);
        var backend = new FakeBackend();
        var service = new RuntimeWmtsRenderService(
            snapshots,
            new RenderService(backend),
            new AllowAllPermissionService(),
            new FakeGridSetStore());

        using var result = await service.GetCapabilitiesAsync(new Dictionary<string, object>(),
            CancellationToken.None);
        using var reader = new StreamReader(result.Stream);
        var xml = await reader.ReadToEndAsync();

        Assert.Contains("roads", xml, StringComparison.Ordinal);
        Assert.Contains("roads-style", xml, StringComparison.Ordinal);
        Assert.Contains("image/png", xml, StringComparison.Ordinal);
        Assert.Contains("EPSG:4326", xml, StringComparison.Ordinal);
        Assert.Contains("<ows:Identifier>0</ows:Identifier>", xml, StringComparison.Ordinal);
    }

    private static ConfigurationModel CreateModel(FakeProvider provider)
    {
        var source = new DatabaseSourceDefinition
        {
            Id = "roads",
            Name = "roads",
            ConnectionProfileId = "legacy",
            TableOrView = "roads"
        };
        var catalog = new SourceCatalog(
            ImmutableDictionary<string, ConnectionProfileDefinition>.Empty,
            ImmutableDictionary<string, SourceDefinition>.Empty.Add("roads", source),
            ImmutableDictionary<string, SourceInfo>.Empty.Add("roads", new SourceInfo
            {
                Srid = 4326,
                Format = "postgis",
                Extent = new ModelExtent(0, 0, 1, 1)
            }),
            ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
            ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
            ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider),
            [provider], null, [], null);
        return new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty.Add("default",
                new ResourceGroupDefinition { Id = "default", Name = "default" }),
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads-style",
                new StyleSheet([new StyleRule { Id = "rule", Name = "rule" }], "roads-style")),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", new LayerDefinition
            {
                Id = "roads",
                Name = "roads",
                ResourceGroupId = "default",
                DataBinding = new LayerDataBinding { SourceId = "roads" },
                AvailableStyles = ["roads-style"],
                DefaultStyleSheetId = "roads-style",
                Services = ImmutableHashSet<ServiceType>.Empty.Add(ServiceType.WMTS),
                Enabled = true
            }),
            ImmutableDictionary<string, LayerGroupDefinition>.Empty);
    }

    private sealed class FakeProvider : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeGridSetStore : IGridSetStore
    {
        private readonly GridSet _gridSet = CreateGridSet();

        public Task RefreshAsync(List<JObject> configurations) => Task.CompletedTask;
        public Task<GridSet> FindAsync(string name) => Task.FromResult(
            string.Equals(name, "EPSG:4326", StringComparison.OrdinalIgnoreCase) ? _gridSet : null);
        public Task<IReadOnlyList<GridSet>> GetAllAsync() =>
            Task.FromResult<IReadOnlyList<GridSet>>([_gridSet]);

        private static GridSet CreateGridSet()
        {
            var gridSet = new GridSet
            {
                Name = "EPSG:4326",
                SRID = 4326,
                TileWidth = 256,
                TileHeight = 256,
                Extent = new NetTopologySuite.Geometries.Envelope(-180, 180, -90, 90)
            };
            gridSet.AppendGrid(new Grid(0)
            {
                Name = "0",
                NumTilesWidth = 1,
                NumTilesHeight = 1,
                ScaleDenominator = 1000,
                Resolution = 1
            });
            return gridSet;
        }
    }

    private sealed class FakeBackend : IImageRenderBackend
    {
        public string Id => "fake";
        public ImageBackendCapabilities Capabilities => new()
        {
            Id = "fake",
            Formats = [ImageFormats.Png],
            TransparentFormats = [ImageFormats.Png]
        };
        public bool CanEncode(string format, bool transparent) => true;
        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor) => throw new NotSupportedException();
    }
}
