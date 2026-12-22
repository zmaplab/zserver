using System.Collections.Immutable;
using Xunit;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.Postgre;

namespace ZServer.Tests;

/// <summary>验证旧数据库列限制传递到 PostGIS 数据源，不需要连接数据库。</summary>
public class PostgreProjectionCompatibilityTests
{
    /// <summary>指定属性和 ID 时，数据源保留这些设置并使用受限列查询。</summary>
    [Fact]
    public void ProviderPreservesConfiguredSourceColumns()
    {
        var definition = new DatabaseSourceDefinition
        {
            Id = "roads", Name = "roads", ConnectionProfileId = "fixture", TableOrView = "roads",
            GeometryColumn = "geom", IdColumn = "gid", Properties = ["name", "kind"]
        };
        using var connection = new ResolvedConnectionProfile("fixture", "postgis",
            "Host=localhost;Database=fixture", true);
        var context = new SourceOpenContext(connection, null, ImmutableArray<string>.Empty, null);
        using var source = PostgreSourceProvider.CreateSource(definition, context, null);
        Assert.Equal("gid", source.Id);
        Assert.Contains("name", source.Properties);
        Assert.Contains("kind", source.Properties);
        var query = source.GetBaseSql();
        Assert.DoesNotContain("SELECT *", query);
        Assert.Contains("name", query);
        Assert.Contains("kind", query);
        Assert.Contains("gid", query);
    }
}
