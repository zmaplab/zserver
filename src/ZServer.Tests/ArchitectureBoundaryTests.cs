using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ZServer.Tests;

/// <summary>验证运行时/配置/权限兼容接口与分层边界的架构约束。</summary>
public class ArchitectureBoundaryTests
{
    /// <summary>生产配置刷新路径只使用元数据与按版本内容读取，不重新组合完整配置快照。</summary>
    [Fact]
    public void ProductionRefreshPathUsesMetadataAndVersionedPayloadOnly()
    {
        var coordinator = ReadSource("src/ZServer/Configuration/Refresh/ConfigurationRefreshCoordinator.cs");
        Assert.Contains("GetMetadataAsync(", coordinator, StringComparison.Ordinal);
        Assert.Contains("GetPayloadAsync(", coordinator, StringComparison.Ordinal);
        Assert.DoesNotContain("GetPublishedAsync", coordinator, StringComparison.Ordinal);
        Assert.DoesNotContain("GetAsync(", coordinator, StringComparison.Ordinal);

        var orleansCoordinator =
            ReadSource("src/ZServer.Grains/Configuration/OrleansConfigurationCoordinator.cs");
        Assert.Contains("Grain.GetMetadataAsync(", orleansCoordinator, StringComparison.Ordinal);
        Assert.Contains("Grain.GetPayloadAsync(", orleansCoordinator, StringComparison.Ordinal);
        Assert.Contains("Grain.TryRenewLeaseAsync(", orleansCoordinator, StringComparison.Ordinal);
        Assert.DoesNotContain("Grain.GetAsync(", orleansCoordinator, StringComparison.Ordinal);
    }

    /// <summary>Engine 快照构建器不读取候选配置模型、数据源目录或配置字典。</summary>
    [Fact]
    public void SnapshotBuilderUsesEngineFacingRuntimeContractsOnly()
    {
        var builder = ReadSource("src/ZMap.Engine/Runtime/RuntimeSnapshotBuilder.cs");
        Assert.DoesNotContain("ConfigurationModel", builder, StringComparison.Ordinal);
        Assert.DoesNotContain("ZMap.Configuration", builder, StringComparison.Ordinal);
        Assert.DoesNotContain("SourceCatalog", builder, StringComparison.Ordinal);
        Assert.DoesNotContain("StyleSheets", builder, StringComparison.Ordinal);
        Assert.DoesNotContain("ResourceGroups", builder, StringComparison.Ordinal);
        Assert.Contains("RuntimeSnapshotDefinition", builder, StringComparison.Ordinal);
        Assert.Contains("RuntimeLayerDefinition", builder, StringComparison.Ordinal);
    }

    /// <summary>运行时快照契约不再暴露候选配置模型，生产请求路径也不得访问 Model。</summary>
    [Fact]
    public void RuntimeSnapshotContractsDoNotExposeCandidateModel()
    {
        var snapshot = ReadSource("src/ZMap.Engine/Runtime/RuntimeSnapshot.cs");
        Assert.DoesNotContain("ConfigurationModel", snapshot, StringComparison.Ordinal);
        var definition = ReadSource("src/ZMap/Runtime/RuntimeSnapshotDefinition.cs");
        Assert.DoesNotContain("ConfigurationModel", definition, StringComparison.Ordinal);
        Assert.DoesNotContain("DiagnosticModel", definition, StringComparison.Ordinal);

        var roots = new[]
        {
            "src/ZServer/Application",
            "src/ZServer/Configuration",
            "src/ZServer.API",
            "src/ZMap.Engine/Rendering",
            "src/ZMap.Engine/Capabilities",
            "src/ZMap.Engine/Query"
        };
        var files = roots.SelectMany(root => Directory.EnumerateFiles(Path.Combine(RepoRoot(), root), "*.cs",
            SearchOption.AllDirectories).Where(file => !IsBuildOutput(file))).ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var source = File.ReadAllText(file);
            Assert.DoesNotContain("snapshot.Model", source, StringComparison.Ordinal);
            Assert.DoesNotContain("Snapshot.Model", source, StringComparison.Ordinal);
        }
    }

    /// <summary>配置协调接口的新方法不能通过旧完整快照读取回退，兼容默认实现只能单向组合新方法。</summary>
    [Fact]
    public async Task ConfigurationCoordinatorCompatibilityDefaultsDoNotFallbackRecursively()
    {
        var metadataMethod = typeof(IConfigurationCoordinator).GetMethod(
            nameof(IConfigurationCoordinator.GetMetadataAsync));
        var payloadMethod = typeof(IConfigurationCoordinator).GetMethod(
            nameof(IConfigurationCoordinator.GetPayloadAsync));
        Assert.NotNull(metadataMethod);
        Assert.NotNull(payloadMethod);
        Assert.True(metadataMethod.IsAbstract);
        Assert.True(payloadMethod.IsAbstract);

        var coordinator = new MetadataPayloadOnlyCoordinator();
        var metadata = await coordinator.GetMetadataAsync();
        Assert.Equal(3, metadata.Version);
        var payload = await coordinator.GetPayloadAsync(3);
        Assert.Equal("[{}]", payload.ConfigurationJson);
#pragma warning disable CS0618
        var legacy = await ((IConfigurationCoordinator)coordinator).GetPublishedAsync();
#pragma warning restore CS0618
        Assert.Equal(3, legacy.Version);
        Assert.Equal("[{}]", legacy.ConfigurationJson);
        Assert.Equal("fp-3", legacy.Fingerprint);
    }

    private sealed class MetadataPayloadOnlyCoordinator : IConfigurationCoordinator
    {
        public bool IsEnabled => true;

        public Task<bool> TryAcquireManagerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<PublishedConfigurationMetadata> PublishAsync(ConfigurationPublication configuration,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PublishedConfigurationMetadata> GetMetadataAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PublishedConfigurationMetadata(3, "fp-3", "cfg-3", "manager", default));

        public Task<PublishedConfigurationContent> GetPayloadAsync(long version,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(version == 3
                ? new PublishedConfigurationContent(3, "[{}]", new Dictionary<string, byte[]>())
                : null);
    }

    /// <summary>Application 层不直接构造基础设施实现或依赖存储适配器。</summary>
    [Fact]
    public void ApplicationLayerDoesNotConstructInfrastructureImplementations()
    {
        var files = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src/ZServer/Application"), "*.cs",
            SearchOption.AllDirectories).Where(file => !IsBuildOutput(file)).ToList();
        Assert.NotEmpty(files);
        var forbidden = new[]
        {
            "new PermissionService", "new FileTileCache", "new FileJsonStoreProvider",
            "new SocoStoreProvider", "new EnvironmentSecretResolver", "new SourceRemoteClient",
            "using ZServer.Infrastructure"
        };
        foreach (var file in files)
        {
            var source = File.ReadAllText(file);
            foreach (var fragment in forbidden)
            {
                Assert.DoesNotContain(fragment, source, StringComparison.Ordinal);
            }
        }
    }

    private static string ReadSource(string relativePath)
    {
        return File.ReadAllText(Path.Combine(RepoRoot(), relativePath));
    }

    private static bool IsBuildOutput(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/obj/", StringComparison.Ordinal) ||
               normalized.Contains("/bin/", StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ZServer.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root containing ZServer.sln was not found.");
    }
}
