using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using Xunit;
using ZMap;
using ZMap.Source;

namespace ZServer.Tests;

/// <summary>验证复制资源图失败时已经复制的数据源仍会被全部释放。</summary>
public class LayerCloneCleanupTests
{
    [Fact]
    public void GroupCloneFailureReleasesEarlierClonesEvenWhenOneDisposeThrows()
    {
        var disposed = 0;
        var group = new LayerGroup
        {
            Name = "group",
            Layers =
            [
                NewLayer("first", new ProbeSource(() => disposed++, throwOnDispose: true)),
                NewLayer("second", new ProbeSource(() => disposed++)),
                NewLayer("third", new ProbeSource(() => disposed++, failClone: true))
            ]
        };
        Assert.Throws<InvalidOperationException>(() => group.Clone());
        Assert.Equal(2, disposed);
    }

    private static Layer NewLayer(string name, ISource source) =>
        new(null, [], name, source, [], new Envelope(0, 1, 0, 1));

    // 模拟克隆中途失败和资源释放异常，以验证所有已获得的资源均被尝试清理。
    private sealed class ProbeSource(Action onDispose, bool failClone = false, bool throwOnDispose = false) : ISource
    {
        /// <summary>图层使用的请求键。</summary>
        public string Key { get; set; }
        /// <summary>数据源名称。</summary>
        public string Name { get; set; }
        /// <summary>测试数据源坐标系编号。</summary>
        public int Srid => 4326;
        /// <summary>测试没有具体投影对象。</summary>
        public CoordinateSystem CoordinateSystem => null;
        /// <summary>测试通过图层显式指定范围。</summary>
        public Envelope Envelope => null;
        /// <summary>测试资源不需要加载。</summary>
        /// <returns>已完成的任务。</returns>
        public Task LoadAsync() => Task.CompletedTask;
        /// <summary>创建测试副本，或按测试条件报告失败。</summary>
        /// <returns>独立测试副本。</returns>
        /// <exception cref="InvalidOperationException">测试要求克隆失败时抛出。</exception>
        public ISource Clone() => failClone
            ? throw new InvalidOperationException("Simulated clone failure.")
            : new ProbeSource(onDispose, throwOnDispose: throwOnDispose);
        /// <summary>记录清理尝试，并按测试条件模拟释放失败。</summary>
        /// <exception cref="InvalidOperationException">测试要求释放失败时抛出。</exception>
        public void Dispose()
        {
            onDispose();
            if (throwOnDispose) throw new InvalidOperationException("Simulated disposal failure.");
        }
    }
}
