using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Configuration;
using ZMap.Configuration.Stores;
using ZMap.Model;
using ZMap.Source;

namespace ZServer.Tests;

/// <summary>验证 Provider 描述符提供的别名和默认文件格式扩展点。</summary>
public class ProviderDescriptorExtensionTests
{
    /// <summary>配置名称可通过 Provider 别名解析，文件源未声明 format 时使用描述符默认值。</summary>
    [Fact]
    public async Task ResolvesProviderAliasesAndUsesDescriptorDefaultFileFormat()
    {
        using var provider = new DescriptorProvider();
        Assert.Same(provider, SourceProviderNameResolver.Resolve([provider], "legacy-custom"));

        var store = new SourceCatalogStore([provider], new FixedSecretResolver());
        using var catalog = await store.BuildAsync(
        [
            JObject.Parse("""
                {
                  "sourceSecurity": { "allowedFileRoots": ["/"] },
                  "sources": {
                    "data": { "provider": "legacy-custom", "file": "/tmp/descriptor-data.bin" }
                  }
                }
                """)
        ]);

        var source = Assert.IsType<FileSourceDefinition>(catalog.Sources["data"]);
        Assert.Equal("custom-format", source.Format);
        Assert.Equal(4326, catalog.SourceInfos["data"].Srid);
    }

    private sealed class DescriptorProvider : ISourceProvider, IDisposable
    {
        public string ProviderId => "descriptor";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public SourceStorageKind StorageKind => SourceStorageKind.File;
        public System.Collections.Generic.IReadOnlyCollection<string> Aliases => ["legacy-custom"];
        public string DefaultFileFormat => "custom-format";

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new SourceInfo
            {
                Srid = 4326,
                Format = DefaultFileFormat,
                Extent = new ModelExtent(0, 0, 1, 1)
            });
        }

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public void Dispose()
        {
        }
    }

    private sealed class FixedSecretResolver : ISecretResolver
    {
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default) =>
            Task.FromResult("test");
    }
}
