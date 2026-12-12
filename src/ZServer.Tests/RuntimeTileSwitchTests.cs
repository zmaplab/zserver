using Xunit;
using ApiServerOptions = ZServer.API.ServerOptions;
using CoreServerOptions = ZServer.ServerOptions;

namespace ZServer.Tests;

/// <summary>验证 WMTS/XYZ 共享同一个 Runtime Tile 开关。</summary>
public class RuntimeTileSwitchTests
{
    /// <summary>瓦片 Runtime 路径默认关闭，避免旧缓存和协议行为被隐式改变。</summary>
    [Fact]
    public void RuntimeTilesAreOptInByDefault()
    {
        Assert.False(new ApiServerOptions().UseRuntimeWmts);
        Assert.False(new CoreServerOptions().UseRuntimeWmts);
    }
}
