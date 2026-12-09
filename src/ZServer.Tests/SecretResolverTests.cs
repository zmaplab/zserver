using System;
using System.Threading.Tasks;
using Xunit;
using ZServer.Secrets;

namespace ZServer.Tests;

/// <summary>
/// 验证环境变量密钥解析、引用归一化与错误消息脱敏。
/// </summary>
public class SecretResolverTests
{
    /// <summary>环境变量按原始引用命中。</summary>
    [Fact]
    public async Task ResolvesExactEnvironmentVariable()
    {
        var name = "ZSERVER_TEST_SECRET_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, "value-1");
        try
        {
            var resolver = new EnvironmentSecretResolver();
            Assert.Equal("value-1", await resolver.ResolveAsync(name));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    /// <summary>未命中原始名称时按归一化前缀查找。</summary>
    [Fact]
    public async Task ResolvesNormalizedPrefixedVariable()
    {
        var reference = "my/test-secret." + Guid.NewGuid().ToString("N");
        var name = "ZSERVER_SECRET_" + reference.ToUpperInvariant()
            .Replace('/', '_').Replace('-', '_').Replace('.', '_');
        Environment.SetEnvironmentVariable(name, "value-2");
        try
        {
            var resolver = new EnvironmentSecretResolver();
            Assert.Equal("value-2", await resolver.ResolveAsync(reference));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    /// <summary>缺失引用抛出只包含引用名的错误。</summary>
    [Fact]
    public async Task MissingSecretReportsReferenceWithoutValue()
    {
        var reference = "ZSERVER_MISSING_" + Guid.NewGuid().ToString("N");
        var resolver = new EnvironmentSecretResolver();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(reference));
        Assert.Contains(reference, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>空引用在查找环境变量前被拒绝。</summary>
    [Fact]
    public async Task EmptyReferenceIsRejected()
    {
        var resolver = new EnvironmentSecretResolver();
        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(" "));
    }

    /// <summary>已取消的解析请求立即失败。</summary>
    [Fact]
    public async Task CanceledResolutionThrows()
    {
        var resolver = new EnvironmentSecretResolver();
        using var source = new System.Threading.CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resolver.ResolveAsync("x", source.Token));
    }
}
