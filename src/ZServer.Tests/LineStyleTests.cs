using System.IO;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap.Extensions;
using ZMap.Renderer.SkiaSharp;
using ZMap.Style;

namespace ZServer.Tests;

public class LineStyleTests : BaseTests
{
    [Fact]
    public async Task Stroke()
    {
        var data = GetFeatures();

        var style = new LineSymbolizer
        {
            Opacity = CSharpExpression.Create<float?>("1"),
            Width = CSharpExpression.Create<int?>("2"),
            Color = CSharpExpression.Create<string>("#3ed53e"),
            LineJoin = CSharpExpression.Create<string>("Round"),
            DashArray = CSharpExpression.Create<float[]>("default"),
            DashOffset = CSharpExpression.Create<float?>("0"),
            LineCap = CSharpExpression.Create<string>("Round"),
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
                graphicsService.Render(Extent, feature.Geometry, style, feature);
        }

        var stream = graphicsService.GetImage("image/png");
        await File.WriteAllBytesAsync($"images/Stroke.png", await stream.ToArrayAsync());
    }

    [Fact]
    public async Task MultiLine()
    {
        var data = GetFeatures("multiline.json");
        var e = data[0].Geometry.EnvelopeInternal;
        var envelope = new Envelope(e.MinX - 0.01, e.MaxX + 0.01, e.MinY - 0.01, e.MaxY + 0.01);
        var style = new LineSymbolizer
        {
            Opacity = CSharpExpression.Create<float?>("1"),
            Width = CSharpExpression.Create<int?>("2"),
            Color = CSharpExpression.Create<string>("#3ed53e"),
            LineJoin = CSharpExpression.Create<string>("Round"),
            DashArray = CSharpExpression.Create<float[]>("default"),
            DashOffset = CSharpExpression.Create<float?>("0"),
            LineCap = CSharpExpression.Create<string>("Round"),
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
                graphicsService.Render(envelope, feature.Geometry, style, feature);
        }

        var stream = graphicsService.GetImage("image/png");
        await File.WriteAllBytesAsync($"images/MultiLine.png", await stream.ToArrayAsync());
    }

    [Fact]
    public async Task Dash()
    {
        var data = GetFeatures();

        var style = new LineSymbolizer
        {
            Opacity = CSharpExpression.Create<float?>("1"),
            Width = CSharpExpression.Create<int?>("2"),
            Color = CSharpExpression.Create<string>("#3ed53e"),
            DashArray = CSharpExpression.Create<float[]>("new[] { 20, 20f }"),
            DashOffset = CSharpExpression.Create<float?>("20"),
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
                graphicsService.Render(Extent, feature.Geometry, style, feature);
        }

        var stream = graphicsService.GetImage("image/png");
        await File.WriteAllBytesAsync($"images/Dash.png", await stream.ToArrayAsync());
    }

    [Fact]
    public async Task Cap()
    {
        var data = GetFeatures();

        var style = new LineSymbolizer
        {
            Opacity = CSharpExpression.Create<float?>("1"),
            Width = CSharpExpression.Create<int?>("2"),
            Color = CSharpExpression.Create<string>("#3ed53e"),
            DashArray = CSharpExpression.Create<float[]>("new[] { 5, 5f }"),
            DashOffset = CSharpExpression.Create<float?>("10"),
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
                graphicsService.Render(Extent, feature.Geometry, style, feature);
        }

        var stream = graphicsService.GetImage("image/png");
        await File.WriteAllBytesAsync($"images/CapDash.png", await stream.ToArrayAsync());
    }
}
