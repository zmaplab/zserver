using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using ZMap.Extensions;
using ZMap.Renderer.SkiaSharp;
using ZMap.Style;

namespace ZServer.Tests;

public class TextStyleTests : BaseTests
{
    [Fact]
    public async Task Text()
    {
        var data = GetFeatures();
        var label = CSharpExpression.Create<string>("name");
        var style = new TextSymbolizer
        {
            Align = CSharpExpression.Create<string>("center"),
            Label = label,
            Font = CSharpExpression.Create<List<string>>("new List<string> { \"宋体\" }"),
            Size = CSharpExpression.Create<int?>("12"),
            Rotate = CSharpExpression.Create<float?>("0"),
            Transform = CSharpExpression.Create<TextTransform>("Uppercase"),
            Offset = CSharpExpression.Create<float[]>(""),
            BackgroundColor = CSharpExpression.Create<string>("#FFFFFF"),
            OutlineSize = CSharpExpression.Create<int?>("1")
        };
        var width = 603 * 2;
        var height = 450 * 2;

        var graphicsService =
            new SkiaGraphicsService(width, height);

        foreach (var feature in data)
        {
            graphicsService.Render(Extent, feature.Geometry, style, feature);
        }

        var stream = graphicsService.GetImage("image/png");
        await File.WriteAllBytesAsync($"images/{GetType().Name}_Label.png", await stream.ToArrayAsync());
    }
}
