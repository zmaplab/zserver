using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using ZMap.Configuration;
using ZMap.Engine.Runtime;

namespace ZServer.Tests;

/// <summary>测试用快照管理器与配置构建器组合，便于验证刷新流程而不暴露生产管理器格式知识。</summary>
internal sealed class TestRuntimeSnapshots : IRuntimeSnapshotManager, IRuntimeSnapshotFactory, IDisposable
{
    private readonly RuntimeSnapshots _manager = new();
    private readonly Func<List<JObject>, long, IReadOnlyDictionary<string, byte[]>, CancellationToken, Task<RuntimeSnapshot>> _builder;

    public TestRuntimeSnapshots(Func<List<JObject>, long, CancellationToken, Task<RuntimeSnapshot>> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _builder = (configurations, version, _, cancellationToken) => builder(configurations, version, cancellationToken);
    }

    public TestRuntimeSnapshots(
        Func<List<JObject>, long, IReadOnlyDictionary<string, byte[]>, CancellationToken, Task<RuntimeSnapshot>> builder)
    {
        _builder = builder ?? throw new ArgumentNullException(nameof(builder));
    }

    public bool IsReady => _manager.IsReady;

    public long? CurrentVersion => _manager.CurrentVersion;

    public RuntimeSnapshotLease Acquire() => _manager.Acquire();

    public long NextVersion() => _manager.NextVersion();

    /// <summary>测试用发布拦截器；返回 true 表示已发布，抛出或返回 false 时按管理器契约释放快照。</summary>
    public Func<RuntimeSnapshot, CancellationToken, bool> PublishOverride { get; set; }

    public bool Publish(RuntimeSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        if (PublishOverride == null)
        {
            return _manager.Publish(snapshot, cancellationToken);
        }

        var published = false;
        try
        {
            return published = PublishOverride(snapshot, cancellationToken);
        }
        finally
        {
            if (!published)
            {
                snapshot.Dispose();
            }
        }
    }

    public Task<RuntimeSnapshot> BuildAsync(List<JObject> configurations, long version,
        IReadOnlyDictionary<string, byte[]> sldFiles, CancellationToken cancellationToken) =>
        _builder(configurations, version, sldFiles, cancellationToken);

    public async Task<RuntimeSnapshot> BuildAsync(NormalizedConfiguration configuration, long version,
        IReadOnlyDictionary<string, byte[]> sldFiles, IReadOnlyCollection<string> unavailableSources,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var snapshot = await _builder(configuration.Documents.ToList(), version, sldFiles, cancellationToken);
        snapshot.UnavailableSources = unavailableSources?.ToImmutableHashSet(StringComparer.Ordinal) ??
                                      ImmutableHashSet<string>.Empty;
        return snapshot;
    }

    public async Task PublishAsync(List<JObject> configurations, CancellationToken cancellationToken = default)
    {
        var version = _manager.NextVersion();
        var snapshot = await _builder(configurations, version, null, cancellationToken);
        _manager.Publish(snapshot, cancellationToken);
    }

    public async Task<Candidate> PrepareAsync(List<JObject> configurations,
        CancellationToken cancellationToken = default, IReadOnlyDictionary<string, byte[]> sldFiles = null)
    {
        var version = _manager.NextVersion();
        var snapshot = await _builder(configurations, version, sldFiles, cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new Candidate(_manager, snapshot);
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    public void Dispose() => _manager.Dispose();

    internal sealed class Candidate : IDisposable
    {
        private readonly RuntimeSnapshots _manager;
        private RuntimeSnapshot _snapshot;

        internal Candidate(RuntimeSnapshots manager, RuntimeSnapshot snapshot)
        {
            _manager = manager;
            _snapshot = snapshot;
        }

        public long Version => _snapshot?.Version ?? throw new ObjectDisposedException(nameof(Candidate));

        public bool Commit(CancellationToken cancellationToken = default)
        {
            var snapshot = _snapshot ?? throw new ObjectDisposedException(nameof(Candidate));
            var published = _manager.Publish(snapshot, cancellationToken);
            _snapshot = null;
            return published;
        }

        public void Dispose()
        {
            var snapshot = Interlocked.Exchange(ref _snapshot, null);
            snapshot?.Dispose();
        }
    }
}

internal static class TestRuntimeSnapshotServiceCollectionExtensions
{
    public static IServiceCollection AddTestSnapshots(this IServiceCollection services,
        TestRuntimeSnapshots snapshots)
    {
        services.AddSingleton<IRuntimeSnapshotManager>(snapshots);
        services.AddSingleton<IRuntimeSnapshotFactory>(snapshots);
        return services;
    }
}
