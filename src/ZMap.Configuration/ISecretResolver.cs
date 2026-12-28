using System.Threading;
using System.Threading.Tasks;

namespace ZMap.Configuration;

/// <summary>
/// 密钥解析器：把配置中的稳定引用解析为运行时凭据值。
/// </summary>
/// <remarks>
/// 实现必须保证解析结果不写入日志、异常消息、缓存键或模型；调用方只应把结果传给驱动。
/// </remarks>
public interface ISecretResolver
{
    /// <summary>
    /// 解析密钥引用。
    /// </summary>
    /// <param name="secretRef">配置中的引用名；不得为空。</param>
    /// <param name="cancellationToken">解析取消信号。</param>
    /// <returns>密钥值；返回值不得记录。</returns>
    /// <exception cref="System.InvalidOperationException">引用为空或未配置。</exception>
    /// <exception cref="System.OperationCanceledException">解析被取消。</exception>
    Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default);
}
