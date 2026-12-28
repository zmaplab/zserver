using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.Style;

namespace ZServer.Tests;

/// <summary>验证旧图层配置转换为 Runtime 图层后的绑定、样式及并发访问。</summary>
public class LayerStoreTests
{
    /// <summary>旧范围、缓冲及样式属性进入运行时图层。</summary>
    /// <returns>异步配置验证任务。</returns>
    [Fact]
    public async Task LoadFromJson()
    {
        using var snapshot = await LayerGroupStoreTests.BuildSnapshotAsync();
        var layer = snapshot.Layers["berlin_db"];
        Assert.Equal("resourceGroup1:berlin_db", layer.RequestName);
        Assert.Equal(new ModelExtent(112.8, 21.4, 120.1, 23.2), layer.Envelope);
        Assert.Equal(32, Assert.Single(layer.DataBinding.Buffers).Size);
        Assert.True(string.IsNullOrEmpty(layer.DataBinding.FixedFilter));
        Assert.Equal("berlin_db", layer.DataBinding.SourceId);
        AssertStyles(layer);
    }

    /// <summary>并发读取同一快照时图层数据绑定保持一致。</summary>
    /// <returns>并发验证任务。</returns>
    [Fact]
    public async Task ParallelTest()
    {
        using var snapshot = await LayerGroupStoreTests.BuildSnapshotAsync();
        await Parallel.ForEachAsync(Enumerable.Range(0, 10000), (index, cancellationToken) =>
        {
            var layer = snapshot.Layers["berlin_db"];
            Assert.Equal("berlin_db", layer.DataBinding.SourceId);
        Assert.True(string.IsNullOrEmpty(layer.DataBinding.FixedFilter));
            return ValueTask.CompletedTask;
        });
    }

    /// <summary>文件图层保留源文件、坐标系、已发布服务及样式。</summary>
    /// <returns>异步配置验证任务。</returns>
    [Fact]
    public async Task GetShapeFileLayer()
    {
        using var snapshot = await LayerGroupStoreTests.BuildSnapshotAsync();
        var layer = snapshot.Layers["berlin_shp"];
        Assert.Equal("berlin_shp", layer.Name);
        Assert.Equal(2, layer.Services.Count);
        Assert.Contains(ServiceType.WMS, layer.Services);
        Assert.Contains(ServiceType.WMTS, layer.Services);
        var source = Assert.IsType<FileSourceDefinition>(layer.SourceDefinition);
        Assert.EndsWith("osmbuildings.shp", source.Uri);
        Assert.Equal(4326, layer.SourceInfo.Srid);
        AssertStyles(layer);
    }

    /// <summary>快照包含配置的两个图层。</summary>
    /// <returns>异步配置验证任务。</returns>
    [Fact]
    public async Task GetAllLayer()
    {
        using var snapshot = await LayerGroupStoreTests.BuildSnapshotAsync();
        Assert.Equal(2, snapshot.Layers.Count);
        Assert.Contains("berlin_db", snapshot.Layers.Keys);
        Assert.Contains("berlin_shp", snapshot.Layers.Keys);
    }

    // 验证从旧样式组转换后的规则和实际表达式值，避免只比较样式名称。
    private static void AssertStyles(RuntimeLayer layer)
    {
        var sheet = Assert.Single(layer.AvailableStyles);
        var rule = Assert.Single(sheet.Rules);
        Assert.Equal("style1", rule.Name);
        Assert.Equal(500, rule.VisibleLimit.Value.MinValue);
        Assert.Equal(128000, rule.VisibleLimit.Value.MaxValue);
        Assert.Equal(VisibleLimitUnits.Scale, rule.VisibleLimit.Value.Units);
        Assert.Equal(3, rule.Symbolizers.Length);
        var fill = Assert.IsAssignableFrom<FillSymbolizer>(rule.Symbolizers[0]);
        var line = Assert.IsAssignableFrom<LineSymbolizer>(rule.Symbolizers[1]);
        var text = Assert.IsAssignableFrom<TextSymbolizer>(rule.Symbolizers[2]);
        using var feature = new Feature(new Point(0, 0), new Dictionary<string, dynamic>());
        Assert.True(fill.Antialias);
        Assert.Equal(1, fill.Opacity.Evaluate(feature));
        Assert.Equal("#3ed53e", fill.Color.Evaluate(feature));
        Assert.Equal(1, line.Opacity.Evaluate(feature));
        Assert.Equal("#DC143C", line.Color.Evaluate(feature));
        Assert.Equal("city", text.Label.Evaluate(feature));
        Assert.Equal("#008000", text.Color.Evaluate(feature));
        Assert.Equal(new[] { "Open Sans Regular", "Arial Unicode MS Regular" }, text.Font.Evaluate(feature));
        Assert.Equal(16, text.Size.Evaluate(feature));
    }
}
