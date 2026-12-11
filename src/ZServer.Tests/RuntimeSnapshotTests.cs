using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Style;
using ZServer.Model;
using ZServer.Runtime;

namespace ZServer.Tests;

/// <summary>验证 RuntimeSnapshot 的版本、租约和失败保留语义。</summary>
public class RuntimeSnapshotTests
{
    /// <summary>发布新版本后旧租约仍持有旧图，释放后旧图被清理。</summary>
    [Fact]
    public async Task LeasePinsPublishedVersion()
    {
        var provider = new FakeProvider();
        var snapshots = new RuntimeSnapshots((_, version, _) =>
        {
            var model = CreateModel(CreateCatalog(provider));
            var layer = new RuntimeLayer(
                model.Layers["roads"],
                null,
                model.Layers["roads"].DataBinding,
                [model.StyleSheets["roads"]],
                model.StyleSheets["roads"],
                model.Sources.Sources["roads"],
                model.Sources.CreateOpenContext("roads"),
                model.Sources.SourceInfos["roads"],
                model.Sources.GetProvider("roads"));
            return Task.FromResult<RuntimeSnapshot>(new RuntimeSnapshot(version, model,
                ImmutableDictionary<string, RuntimeLayer>.Empty.Add("roads", layer),
                ImmutableDictionary<string, RuntimeLayerGroup>.Empty));
        });

        await snapshots.PublishAsync([]);
        using var old = snapshots.Acquire();
        await snapshots.PublishAsync([]);
        Assert.Equal(1, old.Snapshot.Version);
        using var current = snapshots.Acquire();
        Assert.Equal(2, current.Snapshot.Version);
        old.Dispose();
        Assert.Equal(1, provider.DisposeCount);
        snapshots.Dispose();
    }

    private static ConfigurationModel CreateModel(SourceCatalog catalog)
    {
        var style = new StyleSheet([new StyleRule { Id = "roads", Name = "roads" }], "roads");
        var source = new DatabaseSourceDefinition
        {
            Id = "roads",
            Name = "roads",
            ConnectionProfileId = "legacy",
            TableOrView = "roads"
        };
        var layer = new LayerDefinition
        {
            Id = "roads",
            Name = "roads",
            ResourceGroupId = null,
            DataBinding = new LayerDataBinding { SourceId = "roads" },
            AvailableStyles = ["roads"],
            DefaultStyleSheetId = "roads",
            Enabled = true
        };
        return new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty,
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads", style),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", layer),
            ImmutableDictionary<string, LayerGroupDefinition>.Empty);
    }

    private static SourceCatalog CreateCatalog(FakeProvider provider)
    {
        return new SourceCatalog(
            ImmutableDictionary<string, ConnectionProfileDefinition>.Empty,
            ImmutableDictionary<string, SourceDefinition>.Empty.Add("roads", new DatabaseSourceDefinition
            {
                Id = "roads", Name = "roads", ConnectionProfileId = "legacy", TableOrView = "roads"
            }),
            ImmutableDictionary<string, SourceInfo>.Empty.Add("roads",
                new SourceInfo { Srid = 4326, Format = "postgis" }),
            ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
            ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
            ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider),
            [provider],
            null,
            [],
            null);
    }

    private sealed class FakeProvider : ISourceProvider, System.IDisposable
    {
        public int DisposeCount { get; private set; }
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;

        public void Dispose()
        {
            DisposeCount++;
        }

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new System.NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new System.NotSupportedException();
    }
}
