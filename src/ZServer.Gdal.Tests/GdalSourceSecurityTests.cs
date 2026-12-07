using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;
using ZMap.Source;
using ZMap.Source.GDAL;

namespace ZServer.Gdal.Tests;

/// <summary>验证 GDAL 数据源克隆的文件访问边界。</summary>
public class GdalSourceSecurityTests
{
    /// <summary>克隆在打开文件前必须沿用原数据源策略，拒绝指向根目录外的符号链接。</summary>
    [Fact]
    public void CloneRejectsSymbolicLinkBeforeOpening()
    {
        var temp = OperatingSystem.IsMacOS() && Path.GetTempPath().StartsWith("/var/", StringComparison.Ordinal)
            ? "/private" + Path.GetTempPath() : Path.GetTempPath();
        var sandbox = Path.Combine(temp, "zserver-gdal-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(sandbox, "root");
        var outside = Path.Combine(sandbox, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        try
        {
            var link = Path.Combine(root, "link");
            Directory.CreateSymbolicLink(link, outside);
            var source = (GDALSource)RuntimeHelpers.GetUninitializedObject(typeof(GDALSource));
            typeof(GDALSource).GetField("<File>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(source, Path.Combine(link, "map.tif"));
            source.FilePolicy = new SourceFilePolicy([root]);
            Assert.Throws<ArgumentException>(() => source.Clone());
        }
        finally
        {
            Directory.Delete(sandbox, true);
        }
    }
}
