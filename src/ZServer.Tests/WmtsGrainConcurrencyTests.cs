using System.Reflection;
using Orleans.Concurrency;
using Xunit;
using ZServer.Grains.WMTS;

namespace ZServer.Tests;

/// <summary>验证 WMTS 瓦片调度与能力文档并发策略保持分离。</summary>
public class WmtsGrainConcurrencyTests
{
    /// <summary>瓦片 Grain 必须保持普通非重入调度，避免同一瓦片并发渲染击穿缓存。</summary>
    [Fact]
    public void WmtsTileGrainUsesSerializedScheduling()
    {
        var type = typeof(WMTSGrain);
        Assert.Null(type.GetCustomAttribute<ReentrantAttribute>());
        Assert.Null(type.GetCustomAttribute<StatelessWorkerAttribute>());
    }

    /// <summary>能力文档 Grain 无状态，声明重入和无状态 worker 以支持并发构建。</summary>
    [Fact]
    public void WmtsCapabilitiesGrainIsReentrantStatelessWorker()
    {
        var type = typeof(WmtsCapabilitiesGrain);
        Assert.NotNull(type.GetCustomAttribute<ReentrantAttribute>());
        Assert.NotNull(type.GetCustomAttribute<StatelessWorkerAttribute>());
    }
}
