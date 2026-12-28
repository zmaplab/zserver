using Xunit;
using ZServer.Caching;

namespace ZServer.Tests;

public class UtilityTests
{
    [Fact]
    public void GetWmtsPath()
    {
        var b = new TileCacheKey("abcd", "Equal", "image/png", "ESPG:4326", "14", 1, 1, true);
        Assert.Equal("wmts:" + b.Digest, b.RoutingKey);
        Assert.DoesNotContain("/", b.RoutingKey);
        Assert.DoesNotContain("\\", b.RoutingKey);
        Assert.Equal(b.RoutingKey,
            new TileCacheKey("abcd", "Equal", "image/png", "ESPG:4326", "14", 1, 1, true).RoutingKey);
        Assert.NotEqual(b.RoutingKey,
            new TileCacheKey("abcd", "Equal", "image/png", "ESPG:4326", "14", 1, 2, true).RoutingKey);
    }

    [Fact]
    public void GetWmtsPathSeparatesStyleAndSanitizesSegments()
    {
        var path = new TileCacheKey(
            "group/../layer",
            "filter/with\\separators",
            "image/png",
            "EPSG:4326",
            "14",
            1,
            1,
            false,
            "style/one");

        Assert.DoesNotContain("..", path.RoutingKey);
        Assert.DoesNotContain(System.IO.Path.DirectorySeparatorChar + "..", path.RoutingKey);
        Assert.DoesNotContain("group", path.RoutingKey);
        Assert.DoesNotContain("style", path.RoutingKey);
    }
}
