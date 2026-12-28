using System.IO;
using System.Threading.Tasks;
using Xunit;
using ZMap.Extensions;
using ZMap.Renderer.SkiaSharp;
using ZMap.Style;

namespace ZServer.Tests;

public class CompositeStyleTests : BaseTests
{
    public float? F()
    {
        return 0.5f;
    }


    [Fact]
    public async Task StrokeAndFill()
    {
        var data = GetFeatures();

        var o = CSharpExpression.Create<float?>("0.5");
        var style1 = new FillSymbolizer
        {
            Antialias = true,
            Opacity = o,
            Color = CSharpExpression.Create<string>("#3ed53e")
        };
        var style2 = new LineSymbolizer
        {
            Opacity = CSharpExpression.Create<float?>("1"),
            Width = CSharpExpression.Create<int?>("2"),
            Color = CSharpExpression.Create<string>("#3ed53e"),
            DashArray = CSharpExpression.Create<float[]>("default"),
            DashOffset = CSharpExpression.Create<float?>("0"),
            LineCap = CSharpExpression.Create<string>("Round"),
            LineJoin = CSharpExpression.Create<string>("Round"),
            Offset = CSharpExpression.Create<int?>("0"),
            Blur = CSharpExpression.Create<int?>("0"),
            Gradient = CSharpExpression.Create<int?>("0")
        };

        var width = 1024;
        var height = 1024;

        var graphicsService =
            new SkiaGraphicsService(width, height);

        foreach (var feature in data)
        {
            var s1 = (FillSymbolizer)style1.Clone();
            graphicsService.Render(Extent, feature.Geometry, s1, feature);

            var s2 = (LineSymbolizer)style2.Clone();
            graphicsService.Render(Extent, feature.Geometry, s2, feature);
        }

        var stream = graphicsService.GetImage("image/png");
        var bytes = await stream.ToArrayAsync();
        await File.WriteAllBytesAsync($"images/StrokeAndFill.png", bytes);
    }

    [Fact]
    public async Task Hatching()
    {
        var data = GetFeatures();
        var style1 = new ResourceFillSymbolizer
        {
            Antialias = true,
            Opacity = CSharpExpression.Create<float?>("0.5f"),
            Color = CSharpExpression.Create<string>("#3ed53e"),
            Uri = CSharpExpression.Create<string>("shape://times")
        };
        var style2 = new LineSymbolizer
        {
            Opacity = CSharpExpression.Create<float?>("1"),
            Width = CSharpExpression.Create<int?>("2"),
            Color = CSharpExpression.Create<string>("#3ed53e"),

            DashArray = CSharpExpression.Create<float[]>("default"),
            DashOffset = CSharpExpression.Create<float?>("0"),
            LineCap = CSharpExpression.Create<string>("Round"),
            LineJoin = CSharpExpression.Create<string>("Round"),
            Offset = CSharpExpression.Create<int?>("0"),
            Blur = CSharpExpression.Create<int?>("0"),
            Gradient = CSharpExpression.Create<int?>("0")
        };
        var width = 1024;
        var height = 1024;

        var graphicsService =
            new SkiaGraphicsService(width, height);
        foreach (var feature in data)
        {
            graphicsService.Render(Extent, feature.Geometry, style1, feature);
            graphicsService.Render(Extent, feature.Geometry, style2, feature);
        }

        var stream = graphicsService.GetImage("image/png");
        await File.WriteAllBytesAsync($"images/Hatching.png", await stream.ToArrayAsync());
    }
}
