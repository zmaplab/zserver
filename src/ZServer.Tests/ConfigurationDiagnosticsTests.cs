using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Configuration;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证后台配置刷新失败时输出可定位且包含迁移指引的日志。</summary>
public class ConfigurationDiagnosticsTests
{
    [Fact]
    public async Task BackgroundRefreshLogsSourceOverlapOperatorMigrationGuidance()
    {
        var logs = new ConcurrentQueue<string>();
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddLogging(builder => builder.AddProvider(new CaptureLoggerProvider(logs, observed)));
            services.AddSingleton<IJsonStoreProvider, InvalidConfigurationProvider>();
            var snapshots = new TestRuntimeSnapshots((_, _, _) =>
                throw new InvalidOperationException("Invalid configuration must fail before snapshot build."));
            services.AddTestSnapshots(snapshots);
            services.AddSingleton(provider => new RefreshConfigService(provider, "unconfigured-sld"));
            services.AddHostedService(provider => provider.GetRequiredService<RefreshConfigService>());
        }).Build();

        await host.StartAsync();
        try
        {
            await observed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await host.StopAsync();
            host.Dispose();
        }

        Assert.Contains(logs, message =>
            message.Contains("layers.roads.sourceOverlapOperator", StringComparison.Ordinal) &&
            message.Contains("sources.roads.overlapOperator", StringComparison.Ordinal) &&
            message.Contains("ST_Intersects", StringComparison.Ordinal));
    }

    private sealed class InvalidConfigurationProvider : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync() => Task.FromResult(new List<JObject>
        {
            JObject.Parse("""
                {
                  "sources": {
                    "roads": { "provider": "postgis", "connectionString": "Host=test", "tableOrView": "roads" }
                  },
                  "layers": {
                    "roads": { "source": "roads", "sourceOverlapOperator": "ST_Intersects" }
                  }
                }
                """)
        });

        public void Check()
        {
        }
    }

    private sealed class CaptureLoggerProvider(ConcurrentQueue<string> logs, TaskCompletionSource observed)
        : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(logs, observed);

        public void Dispose()
        {
        }
    }

    private sealed class CaptureLogger(ConcurrentQueue<string> logs, TaskCompletionSource observed) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
            Func<TState, Exception, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var message = formatter(state, exception);
            logs.Enqueue(message);
            if (message.Contains("layers.roads.sourceOverlapOperator", StringComparison.Ordinal))
                observed.TrySetResult();
        }
    }
}
