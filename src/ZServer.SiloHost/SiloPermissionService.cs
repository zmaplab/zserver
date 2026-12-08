using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using ZMap.Permission;

namespace ZServer.SiloHost;

/// <summary>为独立 silo 提供权限边界：未配置权限服务时兼容开放模式，配置后在身份传播实现前拒绝请求。</summary>
/// <param name="configuration">包含 PermissionApi 设置的主机配置。</param>
internal sealed class SiloPermissionService(IConfiguration configuration) : IPermissionService
{
    /// <summary>根据是否配置外部权限服务决定无请求身份时的访问结果。</summary>
    /// <param name="action">请求的操作。</param>
    /// <param name="resource">请求的资源。</param>
    /// <param name="policyEffect">请求的权限策略。</param>
    /// <returns>未配置权限服务时为 true，否则为 false。</returns>
    public ValueTask<bool> EnforceAsync(string action, string resource, PolicyEffect policyEffect) =>
        ValueTask.FromResult(string.IsNullOrEmpty(configuration["PermissionApi"]));
}
