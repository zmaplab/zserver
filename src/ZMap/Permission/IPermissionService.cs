using System.Threading;

namespace ZMap.Permission;

/// <summary>运行时资源授权端口。</summary>
public interface IPermissionService
{
    /// <summary>判断当前调用者是否可访问指定资源。</summary>
    /// <param name="resource">资源标识。</param>
    /// <returns>允许时为 true。</returns>
    ValueTask<bool> EnforceAsync(string resource);

    /// <summary>判断当前调用者是否可访问指定资源，并传播请求取消信号。</summary>
    /// <param name="resource">资源标识。</param>
    /// <param name="cancellationToken">单资源授权取消信号。</param>
    /// <returns>允许时为 true。</returns>
    async ValueTask<bool> EnforceAsync(string resource, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await EnforceAsync(resource);
    }

    /// <summary>批量判断当前调用者是否可访问多个资源。</summary>
    /// <param name="resources">待授权资源集合。</param>
    /// <param name="cancellationToken">批量授权取消信号。</param>
    /// <returns>按资源标识映射的授权结果。</returns>
    /// <remarks>默认实现对去重后的资源逐个调用 <see cref="EnforceAsync"/>；支持批量协议的实现应覆盖本方法。</remarks>
    async Task<IReadOnlyDictionary<string, bool>> EnforceBatchAsync(
        IReadOnlyCollection<string> resources,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        var results = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var resource in resources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (results.ContainsKey(resource))
            {
                continue;
            }

            results[resource] = await EnforceAsync(resource, cancellationToken);
        }

        return results;
    }
}
