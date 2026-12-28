using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Configuration;

namespace ZServer.Secrets;

/// <summary>
/// 从进程环境变量解析密钥。
/// </summary>
/// <remarks>
/// <para>
/// 先按配置中的原始名称查找，兼容既有部署；未命中时按
/// <c>ZSERVER_SECRET_&lt;归一化引用&gt;</c> 查找，归一化会把非字母数字字符替换为下划线并转大写。
/// </para>
/// <para>
/// 缺失或空值只抛出包含引用名的错误，不包含任何候选环境变量值。
/// </para>
/// </remarks>
public sealed class EnvironmentSecretResolver : ISecretResolver
{
    private const string Prefix = "ZSERVER_SECRET_";

    /// <summary>
    /// 解析环境变量中的密钥。
    /// </summary>
    /// <param name="secretRef">环境变量名或密钥引用；不得为空。</param>
    /// <param name="cancellationToken">解析取消信号。</param>
    /// <returns>环境变量值。</returns>
    /// <exception cref="InvalidOperationException">引用为空或环境变量缺失/为空。</exception>
    /// <exception cref="OperationCanceledException">解析被取消。</exception>
    public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(secretRef))
        {
            throw new InvalidOperationException("A secret reference is required.");
        }

        var value = Environment.GetEnvironmentVariable(secretRef);
        if (string.IsNullOrEmpty(value))
        {
            value = Environment.GetEnvironmentVariable(Prefix + Normalize(secretRef));
        }

        if (string.IsNullOrEmpty(value))
        {
            throw new InvalidOperationException($"Secret '{secretRef}' is not configured.");
        }

        return Task.FromResult(value);
    }

    private static string Normalize(string secretRef)
    {
        var builder = new StringBuilder(secretRef.Length);
        foreach (var character in secretRef)
        {
            builder.Append(char.IsLetterOrDigit(character) ? char.ToUpperInvariant(character) : '_');
        }

        return builder.ToString();
    }
}
