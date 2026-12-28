using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Configuration;
using ZMap.Engine.Runtime;
using ZServer.Secrets;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证集群模式下只有一个节点管理配置，其它节点只消费 ConfigurationGrain 发布的版本。</summary>
public class ClusterConfigurationTests
{
    /// <summary>管理者读取并发布配置，消费者不读取本地配置源且获得相同配置版本。</summary>
    [Fact]
    public async Task ManagerPublishesAndConsumerAppliesSameVersionWithoutReadingSource()
    {
        var cluster = new FakeClusterConfiguration();
        var managerRevisions = new List<int>();
        var consumerRevisions = new List<int>();
        using var managerSnapshots = CreateSnapshots(managerRevisions);
        using var consumerSnapshots = CreateSnapshots(consumerRevisions);
        var managerProvider = new FixedConfigurationProvider(Document(1));
        var consumerProvider = new ThrowingConfigurationProvider();
        using var managerServices = BuildServices(managerSnapshots,
            new FakeCoordinator(cluster, "manager", true));
        using var consumerServices = BuildServices(consumerSnapshots,
            new FakeCoordinator(cluster, "consumer", false));
        var manager = new RefreshConfigService(managerServices, "unconfigured-sld");
        var consumer = new RefreshConfigService(consumerServices, "unconfigured-sld");

        await manager.RefreshAsync(managerProvider, NullLogger.Instance);
        await consumer.RefreshAsync(consumerProvider, NullLogger.Instance);

        Assert.Equal(1, managerProvider.CheckCalls);
        Assert.Equal(1, managerProvider.GetCalls);
        Assert.Equal(1, cluster.Version);
        Assert.Equal(1, cluster.PublishCount);
        Assert.Equal("manager", cluster.ManagerId);
        Assert.Equal(1, manager.ClusterConfigurationVersion);
        Assert.Equal(1, consumer.ClusterConfigurationVersion);
        using (var lease = managerSnapshots.Acquire())
            Assert.Equal(1, lease.Snapshot.Version);
        using (var lease = consumerSnapshots.Acquire())
            Assert.Equal(1, lease.Snapshot.Version);
        Assert.Equal([1], managerRevisions);
        Assert.Equal([1], consumerRevisions);

        await manager.RefreshAsync(managerProvider, NullLogger.Instance);
        await consumer.RefreshAsync(consumerProvider, NullLogger.Instance);
        Assert.Equal(2, managerProvider.GetCalls);
        Assert.Equal(1, cluster.Version);
        Assert.Equal(1, cluster.PublishCount);
        Assert.Equal(1, cluster.PayloadGetCount);
        Assert.Equal([1], managerRevisions);
        Assert.Equal([1], consumerRevisions);
        using (var lease = consumerSnapshots.Acquire())
            Assert.Equal(1, lease.Snapshot.Version);

        managerProvider.Document = Document(2);
        await manager.RefreshAsync(managerProvider, NullLogger.Instance);
        await consumer.RefreshAsync(consumerProvider, NullLogger.Instance);
        Assert.Equal(2, cluster.Version);
        Assert.Equal(2, cluster.PublishCount);
        Assert.Equal(2, manager.ClusterConfigurationVersion);
        Assert.Equal(2, consumer.ClusterConfigurationVersion);
        Assert.Equal(2, cluster.PayloadGetCount);
        Assert.Equal([1, 2], managerRevisions);
        Assert.Equal([1, 2], consumerRevisions);
        using (var lease = consumerSnapshots.Acquire())
            Assert.Equal(2, lease.Snapshot.Version);
    }

    /// <summary>管理权释放后新节点接管并发布，旧管理者转为消费者。</summary>
    [Fact]
    public async Task ManagerTakeoverKeepsSingleConfigurationWriter()
    {
        var cluster = new FakeClusterConfiguration();
        var managerRevisions = new List<int>();
        var followerRevisions = new List<int>();
        using var managerSnapshots = CreateSnapshots(managerRevisions);
        using var followerSnapshots = CreateSnapshots(followerRevisions);
        var managerProvider = new FixedConfigurationProvider(Document(1));
        var followerProvider = new FixedConfigurationProvider(Document(2));
        using var managerServices = BuildServices(managerSnapshots,
            new FakeCoordinator(cluster, "manager", true));
        using var followerServices = BuildServices(followerSnapshots,
            new FakeCoordinator(cluster, "follower", true));
        var manager = new RefreshConfigService(managerServices, "unconfigured-sld");
        var follower = new RefreshConfigService(followerServices, "unconfigured-sld");

        await manager.RefreshAsync(managerProvider, NullLogger.Instance);
        await follower.RefreshAsync(followerProvider, NullLogger.Instance);
        Assert.Equal("manager", cluster.ManagerId);
        Assert.Equal(1, managerProvider.GetCalls);
        Assert.Equal(0, followerProvider.GetCalls);
        using (var lease = followerSnapshots.Acquire())
            Assert.Equal(1, lease.Snapshot.Version);

        cluster.ExpireManager();
        await follower.RefreshAsync(followerProvider, NullLogger.Instance);
        Assert.Equal("follower", cluster.ManagerId);
        Assert.Equal(1, followerProvider.GetCalls);
        Assert.Equal(2, cluster.Version);
        Assert.Equal(2, follower.ClusterConfigurationVersion);
        using (var lease = followerSnapshots.Acquire())
            Assert.Equal(2, lease.Snapshot.Version);

        await manager.RefreshAsync(managerProvider, NullLogger.Instance);
        Assert.Equal("follower", cluster.ManagerId);
        Assert.Equal(1, managerProvider.GetCalls);
        Assert.Equal(2, manager.ClusterConfigurationVersion);
        using (var lease = managerSnapshots.Acquire())
            Assert.Equal(2, lease.Snapshot.Version);
        Assert.Equal([1, 2], managerRevisions);
        Assert.Equal([1, 2], followerRevisions);
    }

    /// <summary>管理节点在集群提交失败时不得发布本地候选，下一次刷新可重新提交。</summary>
    [Fact]
    public async Task ManagerClusterCommitFailureDoesNotPublishLocalCandidate()
    {
        var cluster = new FakeClusterConfiguration();
        var revisions = new List<int>();
        var resources = new List<TrackingResource>();
        using var snapshots = CreateSnapshots(revisions, resources);
        var provider = new FixedConfigurationProvider(Document(1));
        using var services = BuildServices(snapshots,
            new FakeCoordinator(cluster, "manager", true));
        var manager = new RefreshConfigService(services, "unconfigured-sld");
        cluster.PublishExceptionBeforeCommit = new TimeoutException("cluster commit failed");

        await Assert.ThrowsAsync<TimeoutException>(() =>
            manager.RefreshAsync(provider, NullLogger.Instance));

        Assert.Equal([1], revisions);
        Assert.True(Assert.Single(resources).Disposed);
        Assert.Throws<InvalidOperationException>(() => snapshots.Acquire());
        Assert.Null(cluster.Current);
        Assert.Equal(0, cluster.Version);
        Assert.True(manager.LastRefreshFailed);
        Assert.Null(manager.ClusterConfigurationVersion);
        Assert.Null(manager.UnappliedClusterConfigurationVersion);

        cluster.PublishExceptionBeforeCommit = null;
        await manager.RefreshAsync(provider, NullLogger.Instance);

        Assert.Equal([1, 1], revisions);
        Assert.Equal(1, cluster.Version);
        Assert.NotNull(cluster.Current);
        Assert.Equal(1, manager.ClusterConfigurationVersion);
        Assert.Null(manager.UnappliedClusterConfigurationVersion);
        Assert.False(manager.LastRefreshFailed);
        using var lease = snapshots.Acquire();
        Assert.Equal(2, lease.Snapshot.Version);
    }

    /// <summary>集群提交超时但实际已提交时保留旧本地快照，下一次刷新按相同指纹幂等恢复。</summary>
    [Fact]
    public async Task ManagerUnknownClusterCommitOutcomeKeepsLocalSnapshotAndRetries()
    {
        var cluster = new FakeClusterConfiguration();
        var revisions = new List<int>();
        var resources = new List<TrackingResource>();
        using var snapshots = CreateSnapshots(revisions, resources);
        var provider = new FixedConfigurationProvider(Document(1));
        using var services = BuildServices(snapshots,
            new FakeCoordinator(cluster, "manager", true));
        var manager = new RefreshConfigService(services, "unconfigured-sld");
        cluster.PublishExceptionAfterCommit = new TimeoutException("cluster commit timed out");

        await Assert.ThrowsAsync<TimeoutException>(() =>
            manager.RefreshAsync(provider, NullLogger.Instance));

        Assert.Equal(1, cluster.Version);
        Assert.NotNull(cluster.Current);
        Assert.True(Assert.Single(resources).Disposed);
        Assert.Throws<InvalidOperationException>(() => snapshots.Acquire());
        Assert.True(manager.LastRefreshFailed);
        Assert.Null(manager.ClusterConfigurationVersion);
        Assert.Null(manager.UnappliedClusterConfigurationVersion);

        cluster.PublishExceptionAfterCommit = null;
        await manager.RefreshAsync(provider, NullLogger.Instance);

        Assert.Equal(1, cluster.Version);
        Assert.Equal([1, 1], revisions);
        Assert.Equal(1, manager.ClusterConfigurationVersion);
        Assert.Null(manager.UnappliedClusterConfigurationVersion);
        Assert.False(manager.LastRefreshFailed);
        using var lease = snapshots.Acquire();
        Assert.Equal(2, lease.Snapshot.Version);
    }

    /// <summary>管理节点集群提交后本地提交失败时标记未应用版本，保留旧快照并可重试恢复。</summary>
    [Fact]
    public async Task ManagerLocalCommitFailureMarksUnappliedClusterVersionAndRetainsOldSnapshot()
    {
        var cluster = new FakeClusterConfiguration();
        var revisions = new List<int>();
        var resources = new List<TrackingResource>();
        using var snapshots = CreateSnapshots(revisions, resources);
        var provider = new FixedConfigurationProvider(Document(1));
        using var services = BuildServices(snapshots,
            new FakeCoordinator(cluster, "manager", true));
        var manager = new RefreshConfigService(services, "unconfigured-sld");
        await manager.RefreshAsync(provider, NullLogger.Instance);
        using var original = snapshots.Acquire();

        provider.Document = Document(2);
        snapshots.PublishOverride = (_, _) => throw new InvalidOperationException("local publish failed");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.RefreshAsync(provider, NullLogger.Instance));

        Assert.Equal(2, cluster.Version);
        Assert.NotNull(cluster.Current);
        Assert.Equal(2, resources.Count);
        Assert.True(resources[1].Disposed);
        using (var retained = snapshots.Acquire())
            Assert.Same(original.Snapshot, retained.Snapshot);
        Assert.Equal(1, manager.ClusterConfigurationVersion);
        Assert.Equal(2, manager.UnappliedClusterConfigurationVersion);
        Assert.True(manager.LastRefreshFailed);

        snapshots.PublishOverride = null;
        await manager.RefreshAsync(provider, NullLogger.Instance);

        Assert.Equal(2, cluster.Version);
        Assert.Equal(2, manager.ClusterConfigurationVersion);
        Assert.Null(manager.UnappliedClusterConfigurationVersion);
        Assert.False(manager.LastRefreshFailed);
        Assert.Equal([1, 2, 2], revisions);
        using var current = snapshots.Acquire();
        Assert.NotSame(original.Snapshot, current.Snapshot);
        Assert.Equal(3, current.Snapshot.Version);
    }

    /// <summary>消费者本地应用集群版本失败时保留旧快照并标记未应用版本，下次刷新重试。</summary>
    [Fact]
    public async Task FollowerLocalCommitFailureMarksUnappliedVersionAndRetainsOldSnapshot()
    {
        var cluster = new FakeClusterConfiguration();
        var managerRevisions = new List<int>();
        var followerRevisions = new List<int>();
        var followerResources = new List<TrackingResource>();
        using var managerSnapshots = CreateSnapshots(managerRevisions);
        using var followerSnapshots = CreateSnapshots(followerRevisions, followerResources);
        var managerProvider = new FixedConfigurationProvider(Document(1));
        using var managerServices = BuildServices(managerSnapshots,
            new FakeCoordinator(cluster, "manager", true));
        using var followerServices = BuildServices(followerSnapshots,
            new FakeCoordinator(cluster, "follower", false));
        var manager = new RefreshConfigService(managerServices, "unconfigured-sld");
        var follower = new RefreshConfigService(followerServices, "unconfigured-sld");
        await manager.RefreshAsync(managerProvider, NullLogger.Instance);
        await follower.RefreshAsync(new ThrowingConfigurationProvider(), NullLogger.Instance);
        using var original = followerSnapshots.Acquire();

        managerProvider.Document = Document(2);
        await manager.RefreshAsync(managerProvider, NullLogger.Instance);
        followerSnapshots.PublishOverride = (_, _) => throw new InvalidOperationException("local publish failed");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            follower.RefreshAsync(new ThrowingConfigurationProvider(), NullLogger.Instance));

        Assert.Equal(2, cluster.Version);
        Assert.True(followerResources[1].Disposed);
        using (var retained = followerSnapshots.Acquire())
            Assert.Same(original.Snapshot, retained.Snapshot);
        Assert.Equal(1, follower.ClusterConfigurationVersion);
        Assert.Equal(2, follower.UnappliedClusterConfigurationVersion);
        Assert.True(follower.LastRefreshFailed);

        followerSnapshots.PublishOverride = null;
        await follower.RefreshAsync(new ThrowingConfigurationProvider(), NullLogger.Instance);

        Assert.Equal(2, follower.ClusterConfigurationVersion);
        Assert.Null(follower.UnappliedClusterConfigurationVersion);
        Assert.False(follower.LastRefreshFailed);
        Assert.Equal([1, 2, 2], followerRevisions);
        using var current = followerSnapshots.Acquire();
        Assert.NotSame(original.Snapshot, current.Snapshot);
        Assert.Equal(3, current.Snapshot.Version);
    }

    private static TestRuntimeSnapshots CreateSnapshots(List<int> revisions,
        List<TrackingResource> resources = null)
    {
        return new TestRuntimeSnapshots(async (documents, version, cancellationToken) =>
        {
            revisions.Add(documents[0]?["revision"]?.Value<int>() ?? 0);
            var store = new ConfigurationModelStore([new ZMap.Source.Wmts.WmtsSourceProvider()],
                new EnvironmentSecretResolver());
            var model = await store.BuildAsync([new JObject()], cancellationToken);
            var snapshot = new RuntimeSnapshotBuilder().Build(model, version);
            if (resources != null)
            {
                var resource = new TrackingResource();
                resources.Add(resource);
                snapshot.AttachResource(resource);
            }

            return snapshot;
        });
    }

    private static ServiceProvider BuildServices(TestRuntimeSnapshots snapshots, IConfigurationCoordinator coordinator)
    {
        var registrations = new ServiceCollection();
        registrations.AddTestSnapshots(snapshots);
        registrations.AddSingleton(coordinator);
        return registrations.BuildServiceProvider();
    }

    private static JObject Document(int revision) =>
        new() { ["revision"] = revision };

    private sealed class TrackingResource : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeClusterConfiguration
    {
        private readonly Dictionary<long, PublishedConfigurationContent> _payloads = [];

        public string ManagerId { get; private set; }
        public long Version { get; private set; }
        public PublishedConfigurationMetadata Current { get; private set; }
        public int MetadataGetCount { get; private set; }
        public int PayloadGetCount { get; private set; }
        public int PublishCount { get; private set; }
        public Exception PublishExceptionBeforeCommit { get; set; }
        public Exception PublishExceptionAfterCommit { get; set; }

        public bool Acquire(string managerId)
        {
            if (ManagerId == null)
            {
                ManagerId = managerId;
                return true;
            }

            return string.Equals(ManagerId, managerId, StringComparison.Ordinal);
        }

        public void ExpireManager() => ManagerId = null;

        public PublishedConfigurationMetadata Publish(string managerId,
            ConfigurationPublication configuration)
        {
            PublishCount++;
            if (!string.Equals(ManagerId, managerId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The node does not hold configuration management.");
            }

            if (PublishExceptionBeforeCommit != null)
            {
                throw PublishExceptionBeforeCommit;
            }

            if (Current != null && string.Equals(Current.Fingerprint, configuration.Fingerprint,
                    StringComparison.Ordinal))
            {
                return Current;
            }

            Version++;
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (configuration.SldFiles != null)
            {
                foreach (var pair in configuration.SldFiles)
                {
                    files[pair.Key] = pair.Value;
                }
            }

            _payloads[Version] = new PublishedConfigurationContent(Version,
                configuration.ConfigurationJson, files);
            Current = new PublishedConfigurationMetadata(Version, configuration.Fingerprint,
                configuration.ConfigurationHash, managerId, DateTimeOffset.UtcNow.AddMinutes(5));
            if (PublishExceptionAfterCommit != null)
            {
                throw PublishExceptionAfterCommit;
            }

            return Current;
        }

        public PublishedConfigurationMetadata GetMetadata()
        {
            MetadataGetCount++;
            return Current;
        }

        public PublishedConfigurationContent GetPayload(long version)
        {
            PayloadGetCount++;
            return Current != null && Current.Version == version &&
                   _payloads.TryGetValue(version, out var payload)
                ? payload
                : null;
        }
    }

    private sealed class FakeCoordinator(FakeClusterConfiguration cluster, string managerId,
        bool canBecomeManager) : IConfigurationCoordinator
    {
        public bool IsEnabled => true;

        public Task<bool> TryAcquireManagerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(canBecomeManager && cluster.Acquire(managerId));

        public Task<PublishedConfigurationMetadata> PublishAsync(ConfigurationPublication configuration,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(cluster.Publish(managerId, configuration));

        public Task<PublishedConfigurationMetadata> GetMetadataAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(cluster.GetMetadata());

        public Task<PublishedConfigurationContent> GetPayloadAsync(long version,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(cluster.GetPayload(version));
    }

    private sealed class FixedConfigurationProvider(JObject document) : IJsonStoreProvider
    {
        public JObject Document { get; set; } = document;
        public int CheckCalls { get; private set; }
        public int GetCalls { get; private set; }

        public Task<List<JObject>> GetConfigurationAsync()
        {
            GetCalls++;
            return Task.FromResult(new List<JObject> { (JObject)Document.DeepClone() });
        }

        public void Check() => CheckCalls++;
    }

    private sealed class ThrowingConfigurationProvider : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync() =>
            throw new InvalidOperationException("Consumer must not read the local configuration source.");

        public void Check() =>
            throw new InvalidOperationException("Consumer must not inspect the local configuration source.");
    }
}
