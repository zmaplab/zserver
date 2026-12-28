using ZMap.Configuration;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Style;
using ZMap.TileGrid;

namespace ZServer.Tests;

/// <summary>验证 RuntimeSnapshot 的版本、租约和失败保留语义。</summary>
public class RuntimeSnapshotTests
{
    /// <summary>发布新版本后旧租约仍持有旧图，释放后旧图被清理。</summary>
    [Fact]
    public void LeasePinsPublishedVersion()
    {
        var oldProvider = new FakeProvider();
        var newProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots();
        Assert.True(snapshots.Publish(CreateSnapshot(snapshots.NextVersion(), oldProvider)));
        using var old = snapshots.Acquire();
        Assert.True(snapshots.Publish(CreateSnapshot(snapshots.NextVersion(), newProvider)));
        Assert.Equal(1, old.Snapshot.Version);
        using var current = snapshots.Acquire();
        Assert.Equal(2, current.Snapshot.Version);
        old.Dispose();
        Assert.Equal(1, oldProvider.DisposeCount);
        Assert.Equal(0, newProvider.DisposeCount);
    }

    /// <summary>请求取消时释放其租约，旧版本在最后一个租约结束后才释放资源。</summary>
    [Fact]
    public async Task CancelledRequestReleasesPinnedVersion()
    {
        var oldProvider = new FakeProvider();
        var newProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots();
        Assert.True(snapshots.Publish(CreateSnapshot(snapshots.NextVersion(), oldProvider)));
        using var otherLease = snapshots.Acquire();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = Task.Run(async () =>
        {
            using var lease = snapshots.Acquire();
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token);
        });
        await entered.Task;
        Assert.True(snapshots.Publish(CreateSnapshot(snapshots.NextVersion(), newProvider)));
        Assert.Equal(0, oldProvider.DisposeCount);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<System.OperationCanceledException>(() => request);
        Assert.Equal(0, oldProvider.DisposeCount);
        otherLease.Dispose();
        Assert.Equal(1, oldProvider.DisposeCount);
    }

    /// <summary>构建候选不会改变当前快照，丢弃后释放候选独占资源。</summary>
    [Fact]
    public void BuiltCandidateDoesNotPublishUntilPublished()
    {
        var oldProvider = new FakeProvider();
        var candidateProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots();
        Assert.True(snapshots.Publish(CreateSnapshot(snapshots.NextVersion(), oldProvider)));
        using var original = snapshots.Acquire();
        var candidate = CreateSnapshot(snapshots.NextVersion(), candidateProvider);
        using (var current = snapshots.Acquire())
        {
            Assert.Same(original.Snapshot, current.Snapshot);
            Assert.Equal(0, candidateProvider.DisposeCount);
        }
        candidate.Dispose();
        Assert.Equal(1, candidateProvider.DisposeCount);
        using var retained = snapshots.Acquire();
        Assert.Same(original.Snapshot, retained.Snapshot);
    }

    /// <summary>构建后的管理器关闭会阻止发布，候选资源仍会被清理。</summary>
    [Fact]
    public void BuiltCandidateCannotPublishAfterManagerDisposal()
    {
        var provider = new FakeProvider();
        var snapshots = new RuntimeSnapshots();
        var candidate = CreateSnapshot(snapshots.NextVersion(), provider);
        snapshots.Dispose();
        Assert.Throws<System.ObjectDisposedException>(() => snapshots.Publish(candidate));
        candidate.Dispose();
        Assert.Equal(1, provider.DisposeCount);
        Assert.False(snapshots.IsReady);
    }

    /// <summary>较慢完成的旧候选不会覆盖已发布的新版本，且其资源会被释放。</summary>
    [Fact]
    public async Task OlderCandidateCannotReplaceNewerSnapshot()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstProvider = new FakeProvider();
        var secondProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots();
        var firstVersion = snapshots.NextVersion();
        var firstBuild = Task.Run(async () =>
        {
            firstStarted.SetResult();
            await finishFirst.Task;
            return CreateSnapshot(firstVersion, firstProvider);
        });
        await firstStarted.Task;
        var secondVersion = snapshots.NextVersion();
        Assert.True(snapshots.Publish(CreateSnapshot(secondVersion, secondProvider)));
        finishFirst.SetResult();
        var firstSnapshot = await firstBuild;
        Assert.False(snapshots.Publish(firstSnapshot));

        using var lease = snapshots.Acquire();
        Assert.Equal(2, lease.Snapshot.Version);
        Assert.Equal(1, firstProvider.DisposeCount);
        Assert.Equal(0, secondProvider.DisposeCount);
    }

    /// <summary>构建完成后收到取消信号时，候选被释放且原快照仍可使用。</summary>
    [Fact]
    public void CancelledPublicationDisposesCandidateAndRetainsCurrent()
    {
        var currentProvider = new FakeProvider();
        var candidateProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots();
        Assert.True(snapshots.Publish(CreateSnapshot(snapshots.NextVersion(), currentProvider)));
        var candidate = CreateSnapshot(snapshots.NextVersion(), candidateProvider);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<System.OperationCanceledException>(() => snapshots.Publish(candidate, cancellation.Token));
        using var lease = snapshots.Acquire();
        Assert.Equal(1, lease.Snapshot.Version);
        Assert.Equal(1, candidateProvider.DisposeCount);
        Assert.Equal(0, currentProvider.DisposeCount);
    }

    /// <summary>管理器关闭后完成构建的候选不会发布，且其资源会被释放。</summary>
    [Fact]
    public async Task CandidateFinishingAfterDisposeIsReleased()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeProvider();
        var snapshots = new RuntimeSnapshots();
        var version = snapshots.NextVersion();
        var build = Task.Run(async () =>
        {
            started.SetResult();
            await finish.Task;
            return CreateSnapshot(version, provider);
        });
        await started.Task;
        snapshots.Dispose();
        finish.SetResult();
        var snapshot = await build;

        Assert.Throws<System.ObjectDisposedException>(() => snapshots.Publish(snapshot));
        Assert.Equal(1, provider.DisposeCount);
        Assert.False(snapshots.IsReady);
    }

    /// <summary>旧快照释放失败时新版本仍发布成功且可以被租约访问。</summary>
    [Fact]
    public void DisposalFailureDoesNotMakeSuccessfulPublicationFail()
    {
        var firstProvider = new FakeProvider { ThrowOnDispose = true };
        var secondProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots();
        Assert.True(snapshots.Publish(CreateSnapshot(snapshots.NextVersion(), firstProvider)));
        Assert.True(snapshots.Publish(CreateSnapshot(snapshots.NextVersion(), secondProvider)));

        using var lease = snapshots.Acquire();
        Assert.Equal(2, lease.Snapshot.Version);
        Assert.Equal(1, firstProvider.DisposeCount);
        Assert.Equal(0, secondProvider.DisposeCount);
    }

    /// <summary>重复发布同一快照实例不会释放当前已发布快照。</summary>
    [Fact]
    public void PublishingSameSnapshotTwiceDoesNotDisposeCurrent()
    {
        var provider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots();
        var snapshot = CreateSnapshot(snapshots.NextVersion(), provider);
        Assert.True(snapshots.Publish(snapshot));
        Assert.False(snapshots.Publish(snapshot));
        using var lease = snapshots.Acquire();
        Assert.Same(snapshot, lease.Snapshot);
        Assert.Equal(0, provider.DisposeCount);
    }

    /// <summary>重复发布已发布快照时收到取消信号，不能释放仍在使用的当前快照。</summary>
    [Fact]
    public void PublishingOwnedSnapshotWithCancellationDoesNotDisposeActiveSnapshot()
    {
        var provider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots();
        var snapshot = CreateSnapshot(snapshots.NextVersion(), provider);
        Assert.True(snapshots.Publish(snapshot));
        using var lease = snapshots.Acquire();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.False(snapshots.Publish(lease.Snapshot, cancellation.Token));

        Assert.Same(snapshot, lease.Snapshot);
        Assert.True(snapshots.IsReady);
        Assert.Equal(0, provider.DisposeCount);
        lease.Dispose();
        Assert.Equal(0, provider.DisposeCount);
        snapshots.Dispose();
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>管理器关闭后旧租约仍有效时，重复发布该快照不能释放租约持有的资源。</summary>
    [Fact]
    public void PublishingOwnedSnapshotAfterManagerDisposalDoesNotDisposeActiveLease()
    {
        var provider = new FakeProvider();
        var snapshots = new RuntimeSnapshots();
        var snapshot = CreateSnapshot(snapshots.NextVersion(), provider);
        Assert.True(snapshots.Publish(snapshot));
        var lease = snapshots.Acquire();
        snapshots.Dispose();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.False(snapshots.Publish(lease.Snapshot));
        Assert.False(snapshots.Publish(lease.Snapshot, cancellation.Token));

        Assert.Same(snapshot, lease.Snapshot);
        Assert.Equal(0, provider.DisposeCount);
        lease.Dispose();
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>快照直接暴露运行时所需的样式资源访问策略，避免请求路径穿透候选配置模型。</summary>
    [Fact]
    public void SnapshotExposesStyleResourcePolicyDirectly()
    {
        var provider = new FakeProvider();
        var policy = new SourceFilePolicy([System.IO.Path.GetTempPath()]);
        var model = CreateModel(CreateCatalog(provider, policy));
        var definition = ZServer.RuntimeSnapshotDefinitionFactory.Create(model);
        using var snapshot = new RuntimeSnapshot(1, definition,
            ImmutableDictionary<string, RuntimeLayer>.Empty,
            ImmutableDictionary<string, RuntimeLayerGroup>.Empty);

        Assert.Same(policy, snapshot.StyleResourcePolicy);
        Assert.Same(policy, snapshot.ResourcePolicy.FilePolicy);
    }

    /// <summary>快照通过只读网格门面提供矩阵和范围查询，修改外部源或返回值不影响快照。</summary>
    [Fact]
    public void SnapshotExposesReadOnlyGridSetFacade()
    {
        var source = new GridSet
        {
            Name = "custom",
            SRID = 3857,
            TileWidth = 256,
            TileHeight = 256,
            YBaseToggle = true,
            Extent = new Envelope(0, 10, 0, 10)
        };
        source.AppendGrid(new Grid(0)
        {
            Name = "0",
            NumTilesWidth = 1,
            NumTilesHeight = 1,
            Resolution = 1,
            ScaleDenominator = 1000
        });
        var definition = ZServer.RuntimeSnapshotDefinitionFactory.Create(
            CreateModel(CreateCatalog(new FakeProvider())));
        using var snapshot = new RuntimeSnapshot(1, definition,
            ImmutableDictionary<string, RuntimeLayer>.Empty,
            ImmutableDictionary<string, RuntimeLayerGroup>.Empty, [source]);
        source.Name = "mutated";
        source.Extent.ExpandBy(100);

        Assert.Single(snapshot.GetGridSets());
        Assert.True(snapshot.TryGetGridSet("custom", out var gridSet));
        Assert.Equal("custom", gridSet.Name);
        Assert.Equal(3857, gridSet.Srid);
        Assert.Equal(256, gridSet.TileWidth);
        Assert.True(gridSet.YBaseToggle);
        Assert.True(gridSet.TryGetMatrix("0", out var matrix));
        Assert.Equal(1, matrix.NumTilesWidth);
        Assert.Equal(1000, matrix.ScaleDenominator);
        Assert.False(gridSet.TryGetMatrix("missing", out _));
        Assert.Null(gridSet.GetEnvelope("missing", 0, 0));
        var tile = gridSet.GetEnvelope("0", 0, 0);
        Assert.NotNull(tile);
        Assert.Equal(0, tile.Extent.MinX);
        Assert.Equal(256, tile.Extent.MaxX);
        Assert.Equal(1000, tile.ScaleDenominator);

        var extentCopy = gridSet.Extent;
        extentCopy.ExpandBy(50);
        Assert.Equal(10, gridSet.Extent.MaxX);
        Assert.False(snapshot.TryGetGridSet("missing", out var missing));
        Assert.Null(missing);
        Assert.False(snapshot.TryGetGridSet(null, out _));
    }

    /// <summary>候选构建参数将隔离数据源集合固化到已发布快照。</summary>
    [Fact]
    public void SnapshotBuilderCarriesUnavailableSources()
    {
        var model = CreateModel(CreateCatalog(new FakeProvider()));
        using var snapshot = new RuntimeSnapshotBuilder().Build(model, 3,
            unavailableSources: ["offline-a", "offline-b"]);

        Assert.Equal(2, snapshot.UnavailableSources.Count);
        Assert.Contains("offline-a", snapshot.UnavailableSources);
        Assert.Contains("offline-b", snapshot.UnavailableSources);
    }

    /// <summary>快照仅由 Engine-facing 运行时契约构建并管理资源。</summary>
    [Fact]
    public void SnapshotBuilderUsesRuntimeContractsAndOwnsResources()
    {
        var provider = new FakeProvider();
        var model = CreateModel(CreateCatalog(provider));
        var definition = ZServer.RuntimeSnapshotDefinitionFactory.Create(model);
        var runtimeOnly = new RuntimeSnapshotDefinition(
            definition.Layers,
            definition.Groups,
            definition.ResourcePolicy,
            definition.GridSets,
            definition.OwnedResources);
        var snapshot = new RuntimeSnapshotBuilder().Build(runtimeOnly, 4);

        Assert.NotNull(snapshot.ResourcePolicy);
        Assert.NotNull(snapshot.Layers["roads"].SourceBinding);
        Assert.Equal(4326, snapshot.Layers["roads"].SourceBinding.Info.Srid);
        Assert.Equal("roads", snapshot.Layers["roads"].DefaultStyleSheet.Id);

        snapshot.Dispose();
        Assert.Equal(1, provider.DisposeCount);
    }

    private static RuntimeSnapshot CreateSnapshot(long version, FakeProvider provider)
    {
        var model = CreateModel(CreateCatalog(provider));
        return new RuntimeSnapshot(version, ZServer.RuntimeSnapshotDefinitionFactory.Create(model),
            ImmutableDictionary<string, RuntimeLayer>.Empty,
            ImmutableDictionary<string, RuntimeLayerGroup>.Empty);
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

    private static SourceCatalog CreateCatalog(FakeProvider provider, SourceFilePolicy filePolicy = null)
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
            filePolicy,
            [],
            null);
    }

    private sealed class FakeProvider : ISourceProvider, System.IDisposable
    {
        public int DisposeCount { get; private set; }
        public bool ThrowOnDispose { get; init; }
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;

        public void Dispose()
        {
            DisposeCount++;
            if (ThrowOnDispose) throw new System.InvalidOperationException("Simulated disposal failure.");
        }

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new System.NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new System.NotSupportedException();
    }
}
