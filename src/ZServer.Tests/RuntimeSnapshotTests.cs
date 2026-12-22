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

    /// <summary>请求取消时释放其租约，旧版本在最后一个租约结束后才释放资源。</summary>
    [Fact]
    public async Task CancelledRequestReleasesPinnedVersion()
    {
        var oldProvider = new FakeProvider();
        var newProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots((_, version, _) =>
            Task.FromResult(CreateSnapshot(version, version == 1 ? oldProvider : newProvider)));
        await snapshots.PublishAsync([]);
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
        await snapshots.PublishAsync([]);
        Assert.Equal(0, oldProvider.DisposeCount);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<System.OperationCanceledException>(() => request);
        Assert.Equal(0, oldProvider.DisposeCount);
        otherLease.Dispose();
        Assert.Equal(1, oldProvider.DisposeCount);
    }

    /// <summary>构建候选不会改变当前快照，丢弃后释放候选独占资源。</summary>
    [Fact]
    public async Task PreparedCandidateDoesNotPublishUntilCommit()
    {
        var oldProvider = new FakeProvider();
        var candidateProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots((_, version, _) =>
            Task.FromResult(CreateSnapshot(version, version == 1 ? oldProvider : candidateProvider)));
        await snapshots.PublishAsync([]);
        using var original = snapshots.Acquire();
        using (await snapshots.PrepareAsync([], CancellationToken.None))
        {
            using var current = snapshots.Acquire();
            Assert.Same(original.Snapshot, current.Snapshot);
            Assert.Equal(0, candidateProvider.DisposeCount);
        }
        Assert.Equal(1, candidateProvider.DisposeCount);
        using var retained = snapshots.Acquire();
        Assert.Same(original.Snapshot, retained.Snapshot);
    }

    /// <summary>准备后的管理器关闭会阻止提交，释放候选仍会清理其资源。</summary>
    [Fact]
    public async Task PreparedCandidateCannotCommitAfterManagerDisposal()
    {
        var provider = new FakeProvider();
        var snapshots = new RuntimeSnapshots((_, version, _) =>
            Task.FromResult(CreateSnapshot(version, provider)));
        using var candidate = await snapshots.PrepareAsync([], CancellationToken.None);
        snapshots.Dispose();
        Assert.Throws<System.ObjectDisposedException>(() => candidate.Commit(CancellationToken.None));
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
        using var snapshots = new RuntimeSnapshots(async (_, version, _) =>
        {
            if (version == 1)
            {
                firstStarted.SetResult();
                await finishFirst.Task;
            }

            return CreateSnapshot(version, version == 1 ? firstProvider : secondProvider);
        });

        var first = snapshots.PublishAsync([]);
        await firstStarted.Task;
        await snapshots.PublishAsync([]);
        finishFirst.SetResult();
        await first;

        using var lease = snapshots.Acquire();
        Assert.Equal(2, lease.Snapshot.Version);
        Assert.Equal(1, firstProvider.DisposeCount);
        Assert.Equal(0, secondProvider.DisposeCount);
    }

    /// <summary>构建完成后收到取消信号时，候选被释放且原快照仍可使用。</summary>
    [Fact]
    public async Task CancelledCandidateIsDisposedAndCurrentRetained()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var currentProvider = new FakeProvider();
        var candidateProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots(async (_, version, _) =>
        {
            if (version == 2)
            {
                started.SetResult();
                await finish.Task;
            }

            return CreateSnapshot(version, version == 1 ? currentProvider : candidateProvider);
        });
        await snapshots.PublishAsync([]);
        using var cancellation = new CancellationTokenSource();
        var publish = snapshots.PublishAsync([], cancellation.Token);
        await started.Task;
        cancellation.Cancel();
        finish.SetResult();

        await Assert.ThrowsAnyAsync<System.OperationCanceledException>(() => publish);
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
        var snapshots = new RuntimeSnapshots(async (_, version, _) =>
        {
            started.SetResult();
            await finish.Task;
            return CreateSnapshot(version, provider);
        });
        var publish = snapshots.PublishAsync([]);
        await started.Task;
        snapshots.Dispose();
        finish.SetResult();

        await Assert.ThrowsAsync<System.ObjectDisposedException>(() => publish);
        Assert.Equal(1, provider.DisposeCount);
        Assert.False(snapshots.IsReady);
    }

    /// <summary>旧快照释放失败时新版本仍发布成功且可以被租约访问。</summary>
    [Fact]
    public async Task DisposalFailureDoesNotMakeSuccessfulPublicationFail()
    {
        var firstProvider = new FakeProvider { ThrowOnDispose = true };
        var secondProvider = new FakeProvider();
        using var snapshots = new RuntimeSnapshots((_, version, _) =>
            Task.FromResult(CreateSnapshot(version, version == 1 ? firstProvider : secondProvider)));
        await snapshots.PublishAsync([]);
        await snapshots.PublishAsync([]);

        using var lease = snapshots.Acquire();
        Assert.Equal(2, lease.Snapshot.Version);
        Assert.Equal(1, firstProvider.DisposeCount);
        Assert.Equal(0, secondProvider.DisposeCount);
    }

    private static RuntimeSnapshot CreateSnapshot(long version, FakeProvider provider)
    {
        return new RuntimeSnapshot(version, CreateModel(CreateCatalog(provider)),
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
