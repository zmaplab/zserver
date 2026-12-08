using System;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ZServer.API;
using ZServer.Store;

namespace ZServer.Tests;

public class WebApplicationFactoryFixture : IDisposable, IAsyncDisposable
{
    public WebApplicationFactory<Program> Instance { get; private set; } = new WebApplicationFactory<Program>()
        .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IJsonStoreProvider>();
            services.AddSingleton<IJsonStoreProvider>(new BaseTests.TestFileConfigurationProvider(
                new FileJsonStoreProvider("conf/zserver.json", NullLogger<FileJsonStoreProvider>.Instance)));
            services.RemoveAll<ISldStore>();
            services.AddScoped<ISldStore>(_ => new SldStore("sld-unconfigured-for-api-tests"));
            services.RemoveAll<IHttpClientFactory>();
            services.AddSingleton<IHttpClientFactory, BaseTests.FixtureHttpClientFactory>();
            services.Replace(ServiceDescriptor.Singleton(provider => new ConfigurationSnapshots(
                provider, () => new GridSetStore(), () => new SldStore("sld-unconfigured-for-api-tests"),
                (_, _) => Task.CompletedTask)));
        }));

    public void Dispose()
    {
        Instance?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Instance != null) await Instance.DisposeAsync();
    }
}

[CollectionDefinition("WebApplication collection")]
public class WebApplicationFactoryCollection : ICollectionFixture<WebApplicationFactoryFixture>
{
    // This class has no code, and is never created. Its purpose is simply
    // to be the place to apply [CollectionDefinition] and all the
    // ICollectionFixture<> interfaces.
}
