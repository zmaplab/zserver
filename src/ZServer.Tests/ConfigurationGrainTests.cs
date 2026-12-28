using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Orleans;
using Orleans.Runtime;
using Xunit;
using ZServer.Grains.Configuration;
using ZServer.Interfaces.Configuration;

namespace ZServer.Tests;

/// <summary>验证集群配置 Grain 的管理权租约、元数据/内容分离、版本发布、持久化和 Orleans 协调器映射。</summary>
public class ConfigurationGrainTests
{
    /// <summary>同一时间只允许一个管理者；租约充足时重复续租不写入存储。</summary>
    [Fact]
    public async Task ManagerLeaseAllowsSingleOwnerAndSkipsFreshRenewalWrites()
    {
        var metadata = new TestPersistentState<ConfigurationMetadataState>();
        var payload = new TestPersistentState<ConfigurationPayloadState>();
        var grain = new ConfigurationGrain(metadata, payload);

        Assert.True(await grain.AcquireManagerAsync("manager-a", 30));
        Assert.True(await grain.AcquireManagerAsync("manager-a", 30));
        Assert.True(await grain.TryRenewLeaseAsync("manager-a", 30));
        Assert.False(await grain.AcquireManagerAsync("manager-b", 30));
        Assert.Equal(1, metadata.WriteCount);
        Assert.Equal(0, payload.WriteCount);
        Assert.True(await grain.AcquireManagerAsync("manager-a", 60));
        Assert.Equal(2, metadata.WriteCount);
        Assert.Equal(60, metadata.PersistedState.LeaseSeconds);
    }

    /// <summary>租约低于续租阈值时才更新轻量元数据，配置内容保持不变。</summary>
    [Fact]
    public async Task RenewalWritesOnlyMetadataAfterThreshold()
    {
        var metadata = new TestPersistentState<ConfigurationMetadataState>();
        var payload = new TestPersistentState<ConfigurationPayloadState>();
        var grain = new ConfigurationGrain(metadata, payload);
        Assert.True(await grain.TryRenewLeaseAsync("manager-a", 1));
        var initialExpiry = metadata.PersistedState.LeaseExpiresAtUtcTicks;

        Assert.True(await grain.TryRenewLeaseAsync("manager-a", 1));
        Assert.Equal(1, metadata.WriteCount);
        Assert.Equal(initialExpiry, metadata.PersistedState.LeaseExpiresAtUtcTicks);

        await Task.Delay(TimeSpan.FromMilliseconds(650));
        Assert.True(await grain.TryRenewLeaseAsync("manager-a", 1));
        Assert.Equal(2, metadata.WriteCount);
        Assert.True(metadata.PersistedState.LeaseExpiresAtUtcTicks > initialExpiry);
        Assert.Equal(0, payload.WriteCount);
    }

    /// <summary>相同指纹复用版本且不重写内容；不同指纹递增版本并可按版本读取内容。</summary>
    [Fact]
    public async Task PublishReusesFingerprintAndRejectsNonManager()
    {
        var metadata = new TestPersistentState<ConfigurationMetadataState>();
        var payload = new TestPersistentState<ConfigurationPayloadState>();
        var grain = new ConfigurationGrain(metadata, payload);
        Assert.True(await grain.AcquireManagerAsync("manager-a", 30));
        var publication = new ClusterConfigurationPayload
        {
            Fingerprint = "fingerprint-1",
            ConfigurationHash = "config-1",
            ConfigurationJson = "[{}]",
            SldFiles = [new ClusterConfigurationFile { Name = "a.sld", Content = [1, 2] }]
        };

        var first = await grain.PublishAsync("manager-a", publication);
        Assert.Equal(1, first.Version);
        Assert.Equal("fingerprint-1", first.Fingerprint);
        Assert.Equal("config-1", first.ConfigurationHash);
        Assert.Equal("manager-a", first.ManagerId);
        Assert.True(first.LeaseExpiresAt > DateTimeOffset.UtcNow);
        Assert.Equal(1, payload.WriteCount);
        Assert.Equal(2, metadata.WriteCount);
        var firstContent = await grain.GetPayloadAsync(1);
        Assert.Equal(1, firstContent.Version);
        Assert.Equal("[{}]", firstContent.ConfigurationJson);
        var firstFile = Assert.Single(firstContent.SldFiles);
        Assert.Equal("a.sld", firstFile.Name);
        Assert.Equal(new byte[] { 1, 2 }, firstFile.Content);
        firstFile.Content[0] = 99;
        Assert.Equal(new byte[] { 1, 2 }, Assert.Single((await grain.GetPayloadAsync(1)).SldFiles).Content);

        var same = await grain.PublishAsync("manager-a", publication with { ConfigurationJson = "[{\"ignored\":1}]" });
        Assert.Equal(1, same.Version);
        Assert.Equal(1, payload.WriteCount);
        Assert.Equal(2, metadata.WriteCount);
        Assert.Equal("[{}]", (await grain.GetPayloadAsync(1)).ConfigurationJson);

        var second = await grain.PublishAsync("manager-a", publication with
        {
            Fingerprint = "fingerprint-2",
            ConfigurationHash = "config-2",
            ConfigurationJson = "[{\"revision\":2}]"
        });
        Assert.Equal(2, second.Version);
        Assert.Equal(2, payload.WriteCount);
        Assert.Equal(3, metadata.WriteCount);
        var current = await grain.GetMetadataAsync();
        Assert.Equal(2, current.Version);
        Assert.Equal("fingerprint-2", current.Fingerprint);
        Assert.Equal("config-2", current.ConfigurationHash);
        Assert.Equal("[{\"revision\":2}]", (await grain.GetPayloadAsync(2)).ConfigurationJson);
        Assert.Equal("[{}]", (await grain.GetPayloadAsync(1)).ConfigurationJson);
        Assert.Null(await grain.GetPayloadAsync(3));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await grain.PublishAsync("manager-b", publication));
    }

    /// <summary>管理权租约过期后可被新管理者接管，旧管理者发布被拒绝。</summary>
    [Fact]
    public async Task ExpiredLeaseCanBeAcquiredByNewManager()
    {
        var grain = new ConfigurationGrain(new TestPersistentState<ConfigurationMetadataState>(),
            new TestPersistentState<ConfigurationPayloadState>());
        Assert.True(await grain.AcquireManagerAsync("manager-a", 1));
        var payload = new ClusterConfigurationPayload
        {
            Fingerprint = "fingerprint-1",
            ConfigurationHash = "config-1",
            ConfigurationJson = "[{}]"
        };
        await Task.Delay(TimeSpan.FromMilliseconds(1100));

        Assert.True(await grain.AcquireManagerAsync("manager-b", 30));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await grain.PublishAsync("manager-a", payload));
        var published = await grain.PublishAsync("manager-b", payload);
        Assert.Equal(1, published.Version);
    }

    /// <summary>Grain 重建后可分别恢复元数据、配置内容、SLD 和管理权租约。</summary>
    [Fact]
    public async Task PersistedStateSurvivesGrainReactivation()
    {
        var metadata = new TestPersistentState<ConfigurationMetadataState>();
        var payload = new TestPersistentState<ConfigurationPayloadState>();
        var grain = new ConfigurationGrain(metadata, payload);
        Assert.True(await grain.AcquireManagerAsync("manager-a", 30));
        var publication = new ClusterConfigurationPayload
        {
            Fingerprint = "fingerprint-1",
            ConfigurationHash = "config-1",
            ConfigurationJson = "[{\"revision\":1}]",
            SldFiles = [new ClusterConfigurationFile { Name = "a.sld", Content = [1, 2, 3] }]
        };
        var published = await grain.PublishAsync("manager-a", publication);
        Assert.Equal(1, published.Version);
        Assert.Equal(1, payload.WriteCount);
        Assert.Equal(2, metadata.WriteCount);

        var reloadedMetadata = metadata.Reload();
        var reloadedPayload = payload.Reload();
        var reloaded = new ConfigurationGrain(reloadedMetadata, reloadedPayload);
        var current = await reloaded.GetMetadataAsync();
        Assert.Equal(1, current.Version);
        Assert.Equal("fingerprint-1", current.Fingerprint);
        Assert.Equal("config-1", current.ConfigurationHash);
        var content = await reloaded.GetPayloadAsync(1);
        Assert.Equal("[{\"revision\":1}]", content.ConfigurationJson);
        var file = Assert.Single(content.SldFiles);
        Assert.Equal("a.sld", file.Name);
        Assert.Equal(new byte[] { 1, 2, 3 }, file.Content);
        Assert.False(await reloaded.AcquireManagerAsync("manager-b", 30));

        var second = await reloaded.PublishAsync("manager-a", publication with
        {
            Fingerprint = "fingerprint-2",
            ConfigurationJson = "[{\"revision\":2}]"
        });
        Assert.Equal(2, second.Version);
        Assert.Equal(1, payload.WriteCount);
        Assert.Equal(1, reloadedPayload.WriteCount);
        Assert.Equal(1, reloadedMetadata.WriteCount);

        var finalMetadata = reloadedMetadata.Reload();
        var finalPayload = reloadedPayload.Reload();
        var finalGrain = new ConfigurationGrain(finalMetadata, finalPayload);
        var final = await finalGrain.GetMetadataAsync();
        Assert.Equal(2, final.Version);
        Assert.Equal("fingerprint-2", final.Fingerprint);
        Assert.Equal("[{\"revision\":2}]", (await finalGrain.GetPayloadAsync(2)).ConfigurationJson);
        Assert.Equal("[{\"revision\":1}]", (await finalGrain.GetPayloadAsync(1))?.ConfigurationJson);
    }

    /// <summary>相同指纹发布不重写内容；仅当租约不足阈值时更新元数据租约。</summary>
    [Fact]
    public async Task FingerprintReuseRefreshesLeaseWithoutRewritingPayload()
    {
        var metadata = new TestPersistentState<ConfigurationMetadataState>();
        var payload = new TestPersistentState<ConfigurationPayloadState>();
        var grain = new ConfigurationGrain(metadata, payload);
        Assert.True(await grain.AcquireManagerAsync("manager-a", 30));
        var initialExpiry = metadata.PersistedState.LeaseExpiresAtUtcTicks;
        await Task.Delay(TimeSpan.FromMilliseconds(20));

        Assert.True(await grain.AcquireManagerAsync("manager-a", 60));
        Assert.Equal(60, metadata.PersistedState.LeaseSeconds);
        Assert.True(metadata.PersistedState.LeaseExpiresAtUtcTicks > initialExpiry);

        var publication = new ClusterConfigurationPayload
        {
            Fingerprint = "fingerprint-1",
            ConfigurationHash = "config-1",
            ConfigurationJson = "[{\"revision\":1}]",
            SldFiles = [new ClusterConfigurationFile { Name = "a.sld", Content = [1] }]
        };
        await grain.PublishAsync("manager-a", publication);
        var publishedExpiry = metadata.PersistedState.LeaseExpiresAtUtcTicks;
        var metadataWrites = metadata.WriteCount;
        var payloadWrites = payload.WriteCount;
        await Task.Delay(TimeSpan.FromMilliseconds(20));

        var same = await grain.PublishAsync("manager-a", publication with
        {
            ConfigurationHash = "ignored",
            ConfigurationJson = "[{\"revision\":99}]"
        });
        Assert.Equal(1, same.Version);
        Assert.Equal("config-1", same.ConfigurationHash);
        Assert.Equal("[{\"revision\":1}]", (await grain.GetPayloadAsync(1)).ConfigurationJson);
        Assert.Equal(metadataWrites, metadata.WriteCount);
        Assert.Equal(payloadWrites, payload.WriteCount);
        Assert.Equal(publishedExpiry, metadata.PersistedState.LeaseExpiresAtUtcTicks);

        metadata.State.LeaseExpiresAtUtcTicks = DateTimeOffset.UtcNow.AddSeconds(1).UtcTicks;
        await grain.PublishAsync("manager-a", publication with { ConfigurationJson = "[{\"revision\":98}]" });
        Assert.Equal(metadataWrites + 1, metadata.WriteCount);
        Assert.Equal(payloadWrites, payload.WriteCount);
        Assert.True(metadata.PersistedState.LeaseExpiresAtUtcTicks > publishedExpiry);
        Assert.Equal("[{\"revision\":1}]", (await grain.GetPayloadAsync(1)).ConfigurationJson);
    }

    /// <summary>元数据写入失败时恢复旧内存版本，持久化内容仍能按旧元数据版本读取。</summary>
    [Fact]
    public async Task MetadataWriteFailureRestoresPreviousVersionAssociation()
    {
        var metadata = new TestPersistentState<ConfigurationMetadataState>();
        var payload = new TestPersistentState<ConfigurationPayloadState>();
        var grain = new ConfigurationGrain(metadata, payload);
        Assert.True(await grain.AcquireManagerAsync("manager-a", 30));
        var publication = new ClusterConfigurationPayload
        {
            Fingerprint = "fingerprint-1",
            ConfigurationHash = "config-1",
            ConfigurationJson = "[{}]"
        };
        await grain.PublishAsync("manager-a", publication);
        metadata.WriteException = new InvalidOperationException("storage unavailable");

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await grain.PublishAsync("manager-a", publication with { Fingerprint = "fingerprint-2" }));

        var current = await grain.GetMetadataAsync();
        Assert.Equal(1, current.Version);
        Assert.Equal("fingerprint-1", current.Fingerprint);
        Assert.Equal(1, metadata.State.Version);
        Assert.Equal("fingerprint-1", metadata.State.Fingerprint);
        Assert.Equal("[{}]", (await grain.GetPayloadAsync(1)).ConfigurationJson);

        var reloaded = new ConfigurationGrain(metadata.Reload(), payload.Reload());
        Assert.Equal(1, (await reloaded.GetMetadataAsync()).Version);
        Assert.Equal("[{}]", (await reloaded.GetPayloadAsync(1)).ConfigurationJson);
    }

    /// <summary>内容写入失败时元数据和已发布版本保持不变。</summary>
    [Fact]
    public async Task PayloadWriteFailureDoesNotAdvanceMetadata()
    {
        var metadata = new TestPersistentState<ConfigurationMetadataState>();
        var payload = new TestPersistentState<ConfigurationPayloadState>();
        var grain = new ConfigurationGrain(metadata, payload);
        Assert.True(await grain.AcquireManagerAsync("manager-a", 30));
        var publication = new ClusterConfigurationPayload
        {
            Fingerprint = "fingerprint-1",
            ConfigurationHash = "config-1",
            ConfigurationJson = "[{}]"
        };
        await grain.PublishAsync("manager-a", publication);
        var metadataWrites = metadata.WriteCount;
        var payloadWrites = payload.WriteCount;
        payload.WriteException = new InvalidOperationException("storage unavailable");

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await grain.PublishAsync("manager-a", publication with { Fingerprint = "fingerprint-2" }));

        var current = await grain.GetMetadataAsync();
        Assert.Equal(1, current.Version);
        Assert.Equal("fingerprint-1", current.Fingerprint);
        Assert.Equal(metadataWrites, metadata.WriteCount);
        Assert.Equal(payloadWrites, payload.WriteCount);
        Assert.Equal("[{}]", (await grain.GetPayloadAsync(1)).ConfigurationJson);
    }

    /// <summary>Orleans 协调器仅在集群模式启用，并分别映射元数据与按版本内容。</summary>
    [Fact]
    public async Task OrleansCoordinatorPublishesAndFetchesClusterConfigurationByVersion()
    {
        var grain = new ConfigurationGrain(new TestPersistentState<ConfigurationMetadataState>(),
            new TestPersistentState<ConfigurationPayloadState>());
        var proxy = DispatchProxy.Create<IGrainFactory, FakeGrainFactoryProxy>();
        ((FakeGrainFactoryProxy)(object)proxy).Grain = grain;
        var configuration = BuildConfiguration(("standalone", "false"), ("ConfigurationManagerLeaseSeconds", "60"));
        var manager = new OrleansConfigurationCoordinator(proxy, configuration);
        var follower = new OrleansConfigurationCoordinator(proxy, configuration);

        Assert.True(manager.IsEnabled);
        Assert.True(await manager.TryAcquireManagerAsync());
        Assert.False(await follower.TryAcquireManagerAsync());
        var published = await manager.PublishAsync(new ConfigurationPublication("fp-1", "cfg-1", "[{}]",
            new Dictionary<string, byte[]> { ["b.xml"] = [2], ["a.xml"] = [1] }));

        Assert.Equal(1, published.Version);
        Assert.Equal("fp-1", published.Fingerprint);
        Assert.Equal("cfg-1", published.ConfigurationHash);
        Assert.NotNull(published.ManagerId);
        Assert.True(published.LeaseExpiresAt > DateTimeOffset.UtcNow);
        var metadata = await follower.GetMetadataAsync();
        Assert.Equal(1, metadata.Version);
        Assert.Equal("fp-1", metadata.Fingerprint);
        Assert.Equal("cfg-1", metadata.ConfigurationHash);
        Assert.Null(await follower.GetPayloadAsync(2));
        var content = await follower.GetPayloadAsync(1);
        Assert.Equal(1, content.Version);
        Assert.Equal("[{}]", content.ConfigurationJson);
        Assert.Equal(new[] { "a.xml", "b.xml" }, content.SldFiles.Keys);
        Assert.Equal(new byte[] { 1 }, content.SldFiles["a.xml"]);
        Assert.Equal(new byte[] { 2 }, content.SldFiles["b.xml"]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => follower.PublishAsync(
            new ConfigurationPublication("fp-2", "cfg-2", "[{}]", new Dictionary<string, byte[]>())));
    }

    /// <summary>单机配置下 Orleans 协调器保持禁用，刷新继续走本地路径。</summary>
    [Fact]
    public async Task OrleansCoordinatorIsDisabledInStandaloneMode()
    {
        var proxy = DispatchProxy.Create<IGrainFactory, FakeGrainFactoryProxy>();
        var coordinator = new OrleansConfigurationCoordinator(proxy,
            BuildConfiguration(("standalone", "true")));

        Assert.False(coordinator.IsEnabled);
        Assert.False(await coordinator.TryAcquireManagerAsync());
        Assert.Null(await coordinator.GetMetadataAsync());
        Assert.Null(await coordinator.GetPayloadAsync(1));
#pragma warning disable CS0618
        Assert.Null(await coordinator.GetPublishedAsync());
#pragma warning restore CS0618
    }

    private static IConfiguration BuildConfiguration(params (string Key, string Value)[] values)
    {
        var collection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            collection[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(collection).Build();
    }

    private class FakeGrainFactoryProxy : DispatchProxy
    {
        public IConfigurationGrain Grain { get; set; }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name == nameof(IGrainFactory.GetGrain) && targetMethod.IsGenericMethod &&
                targetMethod.GetGenericArguments()[0] == typeof(IConfigurationGrain) &&
                args is { Length: > 0 } && Equals(args[0], 0L))
            {
                return Grain;
            }

            throw new NotSupportedException(targetMethod.Name);
        }
    }

    private sealed class TestPersistentState<T> : IPersistentState<T> where T : class, new()
    {
        public TestPersistentState(T initialState = null)
        {
            State = initialState ?? new T();
        }

        public T State { get; set; }
        public string Etag { get; private set; }
        public bool RecordExists { get; private set; }
        public int WriteCount { get; private set; }
        public Exception WriteException { get; set; }
        public T PersistedState { get; private set; }

        public Task ClearStateAsync() => ClearStateAsync(CancellationToken.None);

        public Task ClearStateAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            State = new T();
            PersistedState = null;
            Etag = null;
            RecordExists = false;
            return Task.CompletedTask;
        }

        public Task ReadStateAsync() => ReadStateAsync(CancellationToken.None);

        public Task ReadStateAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (PersistedState != null)
            {
                State = Clone(PersistedState);
            }

            return Task.CompletedTask;
        }

        public Task WriteStateAsync() => WriteStateAsync(CancellationToken.None);

        public Task WriteStateAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WriteException != null)
            {
                return Task.FromException(WriteException);
            }

            WriteCount++;
            RecordExists = true;
            Etag = WriteCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            PersistedState = Clone(State);
            return Task.CompletedTask;
        }

        public TestPersistentState<T> Reload()
        {
            var reloaded = new TestPersistentState<T>(
                PersistedState == null ? null : Clone(PersistedState))
            {
                Etag = Etag,
                RecordExists = RecordExists,
                PersistedState = PersistedState == null ? null : Clone(PersistedState)
            };
            return reloaded;
        }

        private static T Clone(T value) =>
            JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value));
    }
}
