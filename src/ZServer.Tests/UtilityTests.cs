using Xunit;
using System.IO;
using ZMap.Infrastructure;

namespace ZServer.Tests;

public class UtilityTests
{
    [Fact]
    public void GetWmtsPath()
    {
        var b = Utility.GetWmtsPath("abcd", "Equal", "image/png", "ESPG:4326", "14", 1, 1, true);
        Assert.Equal("wmts/abcd/ESPG4326/14/1/1_9E99C9ED45EEBADF2C20E0A2A0DEC417.png", b.IntervalPath);
    }

    [Fact]
    public void GetWmtsPathSeparatesStyleAndSanitizesSegments()
    {
        var path = Utility.GetWmtsPath(
            "group/../layer",
            "filter/with\\separators",
            "image/png",
            "EPSG:4326",
            "14",
            1,
            1,
            false,
            "style/one");

        Assert.DoesNotContain("..", path.IntervalPath);
        Assert.DoesNotContain(Path.DirectorySeparatorChar + "..", path.IntervalPath);
        Assert.Contains("key_", path.IntervalPath);
    }
}
