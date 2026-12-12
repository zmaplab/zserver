using Xunit;
using ApiServerOptions = ZServer.API.ServerOptions;
using CoreServerOptions = ZServer.ServerOptions;

namespace ZServer.Tests;

/// <summary>
/// 验证 Runtime WMS 只通过显式配置启用，避免运行时快照未就绪时改变默认协议路径。
/// </summary>
public class RuntimeWmsSwitchTests
{
    /// <summary>API 和 Silo 使用的两套选项默认都关闭 Runtime WMS。</summary>
    [Fact]
    public void RuntimeWmsIsOptInByDefault()
    {
        Assert.False(new ApiServerOptions().UseRuntimeWms);
        Assert.False(new CoreServerOptions().UseRuntimeWms);
        Assert.False(new ApiServerOptions().UseRuntimeWmts);
        Assert.False(new CoreServerOptions().UseRuntimeWmts);
    }
}
