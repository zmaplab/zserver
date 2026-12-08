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
        Assert.StartsWith("wmts" + Path.DirectorySeparatorChar, b.IntervalPath);
        Assert.EndsWith(".png", b.IntervalPath);
        Assert.Equal(b.IntervalPath, Utility.GetWmtsPath("abcd", "Equal", "image/png", "ESPG:4326", "14", 1, 1, true).IntervalPath);
        Assert.NotEqual(b.IntervalPath, Utility.GetWmtsPath("abcd", "Equal", "image/png", "ESPG:4326", "14", 1, 2, true).IntervalPath);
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
        Assert.DoesNotContain("group", path.IntervalPath);
        Assert.DoesNotContain("style", path.IntervalPath);
    }
}
