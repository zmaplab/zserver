using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;
using ZMap.Infrastructure;

namespace ZServer.Tests;

/// <summary>验证 GDAL 数据集池实际使用的版本文件和引用计数，不依赖本机 GDAL 原生库。</summary>
public class GdalSnapshotPoolTests
{
    [X64Fact]
    public void ReplacementUsesPrivateFilesAndLastCloneReleasesPool()
    {
        VerifyPool();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VerifyPool()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-gdal-pool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var original = Path.Combine(directory, "source.tif");
            File.WriteAllText(original, "old");
            var poolType = Assembly.Load("ZMap.Source.GDAL").GetType("ZMap.Source.GDAL.GDALSource")!
                .GetNestedType("DatasetPool", BindingFlags.NonPublic)!;
            object CreatePool() => Activator.CreateInstance(poolType, BindingFlags.Instance | BindingFlags.NonPublic,
                null, [original], null)!;
            var oldPool = CreatePool();
            var oldFiles = (SnapshotFileSet)poolType.GetField("Files", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(oldPool)!;
            var cache = poolType.GetField("Cache", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(oldPool)!;
            var disposed = cache.GetType().GetField("_disposed", BindingFlags.Instance | BindingFlags.NonPublic)!;
            poolType.GetMethod("AddReference", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(oldPool, null);
            File.WriteAllText(original, "new");
            var newPool = CreatePool();
            var newFiles = (SnapshotFileSet)poolType.GetField("Files", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(newPool)!;
            try
            {
                Assert.Equal("old", File.ReadAllText(oldFiles.File));
                Assert.Equal("new", File.ReadAllText(newFiles.File));
                poolType.GetMethod("Release", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(oldPool, null);
                Assert.True(File.Exists(oldFiles.File));
                Assert.False((bool)disposed.GetValue(cache)!);
                poolType.GetMethod("Release", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(oldPool, null);
                Assert.False(File.Exists(oldFiles.File));
                Assert.True((bool)disposed.GetValue(cache)!);
            }
            finally
            {
                poolType.GetMethod("Release", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(newPool, null);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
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
