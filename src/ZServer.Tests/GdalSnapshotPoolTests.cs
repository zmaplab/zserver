using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace ZServer.Tests;

/// <summary>验证 GDAL 数据集池的引用计数释放行为，不依赖本机 GDAL 原生库或文件复制。</summary>
public class GdalSnapshotPoolTests
{
    [X64Fact]
    public void LastCloneReleaseDisposesDatasetCache()
    {
        VerifyPool();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VerifyPool()
    {
        var poolType = Assembly.Load("ZMap.Source.GDAL").GetType("ZMap.Source.GDAL.GDALSource")!
            .GetNestedType("DatasetPool", BindingFlags.NonPublic)!;
        Assert.Null(poolType.GetField("Files", BindingFlags.Instance | BindingFlags.NonPublic));
        var pool = Activator.CreateInstance(poolType, BindingFlags.Instance | BindingFlags.NonPublic,
            null, Array.Empty<object>(), null)!;
        var cache = poolType.GetField("Cache", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pool)!;
        var disposed = cache.GetType().GetField("_disposed", BindingFlags.Instance | BindingFlags.NonPublic)!;
        poolType.GetMethod("AddReference", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(pool, null);
        poolType.GetMethod("Release", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(pool, null);
        Assert.False((bool)disposed.GetValue(cache)!);
        poolType.GetMethod("Release", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(pool, null);
        Assert.True((bool)disposed.GetValue(cache)!);
    }

    private sealed class X64FactAttribute : FactAttribute
    {
        public X64FactAttribute()
        {
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
                Skip = "The project's GDAL managed package is x64-only.";
        }
    }
}
