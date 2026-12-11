using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Extensions;
using ZMap.DynamicCompiler;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Renderer.SkiaSharp;
using ZMap.Source.Postgre;
using ZMap.Style;
using ZServer.Extensions;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证默认样式表的规则顺序、Else 语义和配置错误。</summary>
[Collection("Style configuration isolation")]
public class StyleSheetTests
{
    /// <summary>V2 规则使用不可变符号数组，并按 Scope 计算 Else 规则。</summary>
    [Fact]
    public void V2RulesMatchByScopeAndKeepSymbolizers()
    {
        var ordinary = new StyleRule
        {
            Id = "ordinary",
            Scope = "roads",
            ZoomUnit = ZoomUnits.Matrix,
            Symbolizers = [new FillSymbolizer()]
        };
        var otherwise = new StyleRule
        {
            Id = "else",
            Scope = "buildings",
            ElseRule = true,
            ZoomUnit = ZoomUnits.Matrix
        };
        var sheet = new StyleSheet([ordinary, otherwise]);

        var result = sheet.MatchRules(new ExpressionContext(), new Zoom(1, ZoomUnits.Matrix));

        Assert.Equal(["ordinary", "else"], result.Select(rule => rule.Id));
        Assert.Single(ordinary.Symbolizers);
        Assert.IsType<FillSymbolizer>(ordinary.Symbolizers[0]);
    }

    /// <summary>V2 Else 规则携带过滤条件时在匹配阶段拒绝。</summary>
    [Fact]
    public void V2ElseRuleWithFilterIsRejected()
    {
        var sheet = new StyleSheet([
            new StyleRule
            {
                ElseRule = true,
                Filter = StyleValueFactory.Constant<bool?>(true)
            }
        ]);

        Assert.Throws<InvalidOperationException>(() =>
            sheet.MatchRules(new ExpressionContext(), new Zoom(1, ZoomUnits.Matrix)));
    }

    /// <summary>多个普通规则按原序命中，空符号规则同样阻止 Else。</summary>
    [Fact]
    public void OrdinaryRulesMatchInOrderAndSuppressElse()
    {
        var first = new StyleGroup { ZoomUnit = ZoomUnits.Matrix };
        var otherwise = new StyleGroup { IsElseRule = true, ZoomUnit = ZoomUnits.Matrix };
        var second = new StyleGroup { Filter = StyleValueFactory.Constant<bool?>(true), ZoomUnit = ZoomUnits.Matrix };
        var sheet = new StyleSheet([first, otherwise, second]);
        Assert.Equal(new[] { first.Name, second.Name },
            sheet.MatchRules(new ExpressionContext(), new Zoom(1, ZoomUnits.Matrix)).Select(rule => rule.Name).ToArray());
    }

    /// <summary>不可见或未命中的普通规则不阻止同集合的 Else。</summary>
    [Fact]
    public void ElseUsesVisibleMatchesInItsOwnScope()
    {
        var scope = new object();
        var otherScope = new object();
        var invisible = new StyleGroup { RuleScope = scope, MinZoom = 10, MaxZoom = 20, ZoomUnit = ZoomUnits.Matrix };
        var unrelated = new StyleGroup { RuleScope = otherScope, ZoomUnit = ZoomUnits.Matrix };
        var otherwise = new StyleGroup { RuleScope = scope, IsElseRule = true, ZoomUnit = ZoomUnits.Matrix };
        var sheet = new StyleSheet([invisible, unrelated, otherwise]);
        Assert.Equal(new[] { unrelated.Name, otherwise.Name },
            sheet.MatchRules(new ExpressionContext(), new Zoom(1, ZoomUnits.Matrix)).Select(rule => rule.Name).ToArray());
        Assert.Same(scope, otherwise.Clone().RuleScope);
    }

    /// <summary>Else 不能同时包含显式过滤条件。</summary>
    [Fact]
    public void ElseWithFilterIsRejected()
    {
        var sheet = new StyleSheet([new StyleGroup { IsElseRule = true, Filter = StyleValueFactory.Constant<bool?>(true) }]);
        Assert.Throws<InvalidOperationException>(() => sheet.MatchRules(new ExpressionContext(), new Zoom(1, ZoomUnits.Matrix)));
    }

    /// <summary>结构错误的过滤器和未知符号类型必须报告错误。</summary>
    [Fact]
    public async Task InvalidConfigurationIsRejected()
    {
        Assert.Throws<ArgumentException>(() => JObject.Parse("{'filter': {}}").GetFilterExpressionV2());
        Assert.Throws<ArgumentException>(() => JObject.Parse("{'filter': ' '}").GetFilterExpressionV2());
        Assert.Throws<ArgumentException>(() => StyleValueFactory.FromScript<int>("{{ }}"));
        var store = new StyleGroupStore();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync(
            [JObject.Parse("{'styleGroups': {'bad': {'styles': [{'type': 'unknown'}]}}}")]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync(
            [JObject.Parse("{'styleGroups': {'bad': {'styles': [{'type': 'fill', 'width': 2}]}}}")]));
    }

    /// <summary>非法文字对齐在发布前失败，旧配置快照保持可用。</summary>
    [Fact]
    public async Task InvalidTextAlignmentKeepsPublishedStyle()
    {
        var store = new StyleGroupStore();
        await store.RefreshAsync([JObject.Parse(
            "{'styleGroups': {'published': {'styles': [{'type':'text','align':'center'}]}}}")]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync([JObject.Parse(
            "{'styleGroups': {'bad': {'styles': [{'type':'text','align':'diagonal'}]}}}")]));
        Assert.NotNull(await store.FindAsync("published"));
        Assert.Null(await store.FindAsync("bad"));
    }

    /// <summary>SLD 静态参数与 UserLayer 不可用时拒绝新快照，保留已发布的规则。</summary>
    [Fact]
    public async Task SldInvalidConstantsAndUserLayerKeepPublishedSnapshot()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"zserver-sld-validation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "test.xml");
        try
        {
            CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
            var store = new SldStore(directory);
            const string prefix = "<StyledLayerDescriptor><Name>valid</Name><NamedLayer><Name>roads</Name>" +
                                  "<UserStyle><FeatureTypeStyle><Rule>";
            const string suffix = "</Rule></FeatureTypeStyle></UserStyle></NamedLayer></StyledLayerDescriptor>";
            await File.WriteAllTextAsync(path, prefix +
                "<LineSymbolizer><Stroke><SvgParameter name='stroke'>#ff0000</SvgParameter>" +
                "<SvgParameter name='stroke-dasharray'>1  2</SvgParameter>" +
                "</Stroke></LineSymbolizer>" + suffix);
            await store.RefreshAsync([]);
            var original = await store.FindAsync("valid");
            Assert.NotNull(original);
            var line = Assert.IsType<ZMap.Style.LineSymbolizer>(Assert.Single(Assert.Single(original).Styles));
            Assert.Equal(new[] { 1f, 2f }, line.DashArray.Evaluate(new ExpressionContext()));

            foreach (var (symbol, exceptionType) in new[]
                     {
                         ("<PolygonSymbolizer><Fill><SvgParameter name='fill'>not-a-color</SvgParameter></Fill></PolygonSymbolizer>", typeof(ArgumentException)),
                         ("<PolygonSymbolizer><Fill><SvgParameter name='fill-opacity'>1.5</SvgParameter></Fill></PolygonSymbolizer>", typeof(ArgumentOutOfRangeException)),
                         ("<LineSymbolizer><Stroke><SvgParameter name='stroke-linejoin'>diagonal</SvgParameter></Stroke></LineSymbolizer>", typeof(NotSupportedException)),
                         ("<LineSymbolizer><Stroke><SvgParameter name='stroke-linecap'>999</SvgParameter></Stroke></LineSymbolizer>", typeof(NotSupportedException)),
                         ("<LineSymbolizer><Stroke><SvgParameter name='stroke-width'>-1</SvgParameter></Stroke></LineSymbolizer>", typeof(ArgumentOutOfRangeException)),
                         ("<TextSymbolizer><Font><SvgParameter name='font-size'>0</SvgParameter></Font></TextSymbolizer>", typeof(ArgumentOutOfRangeException)),
                         ("<LineSymbolizer><Stroke><SvgParameter name='stroke-dasharray'>1 2 3</SvgParameter></Stroke></LineSymbolizer>", typeof(ArgumentException))
                     })
            {
                await File.WriteAllTextAsync(path, prefix + symbol + suffix);
                var exception = await Record.ExceptionAsync(() => store.RefreshAsync([]));
                Assert.NotNull(exception);
                Assert.True(exception.GetType() == exceptionType, $"{symbol}: {exception}");
                Assert.Same(original, await store.FindAsync("valid"));
            }

            await File.WriteAllTextAsync(path,
                "<StyledLayerDescriptor><Name>valid</Name><UserLayer><Name>roads</Name>" +
                "<UserStyle><FeatureTypeStyle><Rule /></FeatureTypeStyle></UserStyle>" +
                "</UserLayer></StyledLayerDescriptor>");
            await Assert.ThrowsAsync<NotSupportedException>(() => store.RefreshAsync([]));
            Assert.Same(original, await store.FindAsync("valid"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>空纹理字段不会改变纯色填充的类型。</summary>
    [Fact]
    public async Task EmptyTextureFieldsUseSolidFill()
    {
        var store = new StyleGroupStore();
        await store.RefreshAsync([JObject.Parse(
            "{'styleGroups': {'empty-texture-test': {'styles': [{'type': 'fill', 'pattern': '', 'resource': ''}]}}}")]);
        var group = await store.FindAsync("empty-texture-test");
        Assert.IsType<FillSymbolizer>(Assert.Single(group.Styles));
    }

    /// <summary>无界规则不受单位影响，单边范围只比较已配置的边界。</summary>
    [Fact]
    public void VisibilitySupportsUnboundedAndOneSidedRanges()
    {
        var rule = new StyleGroup { ZoomUnit = ZoomUnits.Scale };
        Assert.True(rule.IsVisible(new Zoom(2, ZoomUnits.Matrix)));
        rule.MinZoom = 10;
        Assert.False(rule.IsVisible(new Zoom(9, ZoomUnits.Scale)));
        Assert.True(rule.IsVisible(new Zoom(10, ZoomUnits.Scale)));
        Assert.False(rule.IsVisible(new Zoom(10, ZoomUnits.Matrix)));
    }

    /// <summary>调用方修改输入或求值结果不会影响后续请求。</summary>
    [Fact]
    public void MutableConstantsAreCopied()
    {
        var input = new[] { 1f, 2f };
        var constant = StyleValueFactory.Constant(input);
        input[0] = 9;
        var first = constant.Evaluate(new ExpressionContext());
        first[1] = 8;
        Assert.Equal(new[] { 1f, 2f }, constant.Evaluate(new ExpressionContext()));
        var list = StyleValueFactory.Constant(new List<string> { "font" });
        list.Evaluate(new ExpressionContext()).Add("changed");
        Assert.Single(list.Evaluate(new ExpressionContext()));
    }

    /// <summary>SLD 多边形同时产生填充和轮廓，顺序保持一致。</summary>
    [Fact]
    public void PolygonProducesFillAndStroke()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var visitor = new SldStyleVisitor();
        visitor.Visit(new ZMap.SLD.Rule
        {
            Symbolizers = [new ZMap.SLD.PolygonSymbolizer { Fill = new(), Stroke = new() }]
        }, null);
        Assert.Collection(Assert.Single(visitor.StyleGroups).Styles,
             style => Assert.IsType<ZMap.Style.FillSymbolizer>(style),
             style => Assert.IsType<ZMap.Style.LineSymbolizer>(style));
    }

    /// <summary>SLD 缺省填充和轮廓使用类型安全默认值，并能实际栅格化。</summary>
    [Fact]
    public async Task SldDefaultFillAndStrokeRasterize()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"zserver-sld-defaults-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "defaults.xml"),
                "<StyledLayerDescriptor><Name>defaults</Name><NamedLayer><Name>roads</Name>" +
                "<UserStyle><FeatureTypeStyle><Rule><PolygonSymbolizer><Fill/><Stroke/>" +
                "</PolygonSymbolizer></Rule></FeatureTypeStyle></UserStyle></NamedLayer></StyledLayerDescriptor>");
            var store = new SldStore(directory);
            await store.RefreshAsync([]);
            var rule = Assert.Single(await store.FindAsync("defaults"));
            var fill = Assert.IsType<ZMap.Style.FillSymbolizer>(rule.Styles[0]);
            var line = Assert.IsType<ZMap.Style.LineSymbolizer>(rule.Styles[1]);
            var context = new ExpressionContext();
            Assert.Equal("fallback", fill.Color.Evaluate(context, "fallback"));
            Assert.Equal("fallback", line.LineCap.Evaluate(context, "fallback"));
            Assert.Equal("fallback", line.LineJoin.Evaluate(context, "fallback"));
            var extent = new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10);

            using var fillGraphics = new SkiaGraphicsService(64, 64);
            var polygon = new NetTopologySuite.Geometries.GeometryFactory().ToGeometry(
                new NetTopologySuite.Geometries.Envelope(2, 8, 2, 8));
            fillGraphics.Render(extent, polygon, fill, context);
            using var fillStream = fillGraphics.GetImage("image/png");
            using var fillBitmap = SkiaSharp.SKBitmap.Decode(fillStream);
            Assert.Equal(SkiaSharp.SKColors.Black, fillBitmap.GetPixel(32, 32));

            using var lineGraphics = new SkiaGraphicsService(64, 64);
            var geometry = new NetTopologySuite.Geometries.LineString([
                new NetTopologySuite.Geometries.Coordinate(2, 5),
                new NetTopologySuite.Geometries.Coordinate(8, 5)]);
            lineGraphics.Render(extent, geometry, line, context);
            using var lineStream = lineGraphics.GetImage("image/png");
            using var lineBitmap = SkiaSharp.SKBitmap.Decode(lineStream);
            Assert.True(lineBitmap.GetPixel(32, 32).Alpha > 0);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>不支持的 SLD 约束和不合法的颜色必须明确失败。</summary>
    [Fact]
    public void UnsupportedSldConstraintsAndInvalidColorsFail()
    {
        var visitor = new SldStyleVisitor();
        Assert.Throws<NotSupportedException>(() => visitor.Visit(new ZMap.SLD.FeatureTypeConstraint(), null));
        Assert.Throws<FormatException>(() => ColorUtility.GetColor("not-a-color"));
    }

    /// <summary>SLD 批量加载中不支持的约束必须向调用方报告。</summary>
    [Fact]
    public async Task SldStoreReportsUnsupportedFixture()
    {
        var store = new SldStore("sld");
        await Assert.ThrowsAsync<NotSupportedException>(() => store.RefreshAsync([]));
    }

    /// <summary>备选样式保留标识及说明，克隆后规则互不影响。</summary>
    [Fact]
    public void PublishedStylesHaveUniqueIdsAndCloneRules()
    {
        var layer = new Layer(null, [], "roads", new PostgreSource("Host=localhost"), [new StyleGroup()]);
        var alternative = new StyleSheet([new StyleGroup { Name = "original" }], "night", "Night", "Dark map");
        layer.PublishStyle(alternative);
        Assert.Equal("roads-default", layer.AvailableStyles[0].Id);
        Assert.Equal("Dark map", layer.AvailableStyles[1].Description);
        Assert.Throws<ArgumentException>(() => layer.PublishStyle(alternative));
        Assert.Throws<ArgumentException>(() => layer.PublishStyle(new StyleSheet([], "roads-default")));
        var clone = layer.Clone();
        clone.AvailableStyles[1].Rules[0].Name = "changed";
        Assert.Equal("original", layer.AvailableStyles[1].Rules[0].Name);
    }

    /// <summary>不支持的线条选项和非法虚线应报错，偶数长度虚线可使用。</summary>
    [Fact]
    public void DashAndUnsupportedLineOptionsAreValidated()
    {
        var style = new LineStyle { DashArray = StyleValueFactory.Constant(new[] { 1f, 2f, 3f, 4f }) };
        using (var paint = new TestLineRenderer(style).Paint())
            Assert.NotNull(paint.PathEffect);
        style.DashArray = StyleValueFactory.Constant(new[] { 1f, 2f, 3f });
        // 动态非法值和不支持的效果使用同一个客户端错误分类。
        Assert.Throws<UnsupportedRenderingEffectException>(() => new TestLineRenderer(style).Paint());
        style.DashArray = null;
        style.GapWidth = StyleValueFactory.Constant<int?>(1);
        Assert.Throws<UnsupportedRenderingEffectException>(() => new TestLineRenderer(style).Paint());
    }

    /// <summary>旧配置的 rotate 继续通过字体倾斜产生实际像素变化。</summary>
    [Fact]
    public void LegacyTextRotateChangesPixels()
    {
        var style = new TextStyle
        {
            Label = StyleValueFactory.Constant("Label"),
            Size = StyleValueFactory.Constant<int?>(24),
            Rotate = StyleValueFactory.Constant<float?>(0.6f)
        };
        using var skewed = new SkiaSharp.SKBitmap(128, 64);
        using var plain = new SkiaSharp.SKBitmap(128, 64);
        using var skewCanvas = new SkiaSharp.SKCanvas(skewed);
        using var plainCanvas = new SkiaSharp.SKCanvas(plain);
        var geometry = new NetTopologySuite.Geometries.Point(1, 1);
        var extent = new NetTopologySuite.Geometries.Envelope(0, 2, 0, 2);
        new TextRenderer(style).Render(skewCanvas, geometry, extent, 128, 64, new ExpressionContext());
        style.Rotate = StyleValueFactory.Constant<float?>(0);
        new TextRenderer(style).Render(plainCanvas, geometry, extent, 128, 64, new ExpressionContext());
        Assert.Contains(skewed.Pixels, color => color.Alpha > 0);
        Assert.False(skewed.Pixels.SequenceEqual(plain.Pixels));
    }

    /// <summary>有序样式引用从配置加载，默认项和 SLD 的目标图层都必须有效。</summary>
    [Fact]
    public async Task ExplicitStylesAndSldBindingLoadFromConfiguration()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var directory = Path.Combine(Path.GetTempPath(), $"zserver-sld-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "binding.xml"),
                "<StyledLayerDescriptor><Name>binding</Name><NamedLayer><Name>berlin_db</Name>" +
                "<UserStyle><FeatureTypeStyle><Rule><Name>one</Name></Rule></FeatureTypeStyle>" +
                "</UserStyle></NamedLayer></StyledLayerDescriptor>");
            var config = JObject.Parse(await File.ReadAllTextAsync("layers.json"));
            var layerConfig = (JObject)config["layers"]["berlin_db"];
            config["layers"] = new JObject { ["berlin_db"] = layerConfig.DeepClone() };
            layerConfig = (JObject)config["layers"]["berlin_db"];
            layerConfig.Remove("styleGroups");
            layerConfig["availableStyles"] = new JArray("night", "day");
            layerConfig["defaultStyle"] = "day";
            config["styleSheets"] = JObject.Parse(
                "{'day': {'name':'Day','rules':['style1','binding']}, 'night': {'rules':['style1']}}");
            var styles = new StyleGroupStore();
            var resources = new ResourceGroupStore();
            var sources = new SourceStore();
            var slds = new SldStore(directory);
            await styles.RefreshAsync([config]);
            await resources.RefreshAsync([config]);
            await sources.RefreshAsync([config]);
            await slds.RefreshAsync([config]);
            var store = new LayerStore(styles, resources, sources, slds);
            await store.RefreshAsync([config]);
            var layer = await store.FindAsync("berlin_db");
            Assert.Equal(new[] { "night", "day" }, layer.AvailableStyles.Select(x => x.Id));
            Assert.Equal("day", layer.DefaultStyleSheetId);
            Assert.Equal(new[] { "style1", "one" }, layer.DefaultStyleSheet.Rules.Select(x => x.Name));
            layerConfig["defaultStyle"] = "missing";
            await Assert.ThrowsAsync<ArgumentException>(() => store.RefreshAsync([config]));
            Assert.Equal("day", (await store.FindAsync("berlin_db")).DefaultStyleSheetId);
            layerConfig["defaultStyle"] = "day";
            config["layers"] = new JObject { ["other"] = layerConfig.DeepClone() };
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync([config]));
            await File.WriteAllTextAsync(Path.Combine(directory, "binding.xml"),
                "<StyledLayerDescriptor><Name>binding</Name><NamedLayer><Name>berlin_db</Name>" +
                "<UserStyle><FeatureTypeStyle /></UserStyle></NamedLayer></StyledLayerDescriptor>");
            await slds.RefreshAsync([config]);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync([config]));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>多个规则及符号按顺序覆盖像素，并发求值保持请求隔离。</summary>
    [Fact]
    public void RuleAndSymbolOrderDrawsInOrderAndEvaluatesConcurrently()
    {
        var red = new FillStyle { Color = StyleValueFactory.Constant("#ff0000") };
        var green = new FillStyle { Color = StyleValueFactory.Constant("#00ff00") };
        var blue = new FillStyle { Color = StyleValueFactory.Constant("#0000ff") };
        var sheet = new StyleSheet([new StyleGroup { Styles = [red, green] }, new StyleGroup { Styles = [blue] }]);
        var geometry = new NetTopologySuite.Geometries.GeometryFactory().ToGeometry(
            new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10));
        var context = new ExpressionContext();
        using var graphics = new SkiaGraphicsService(32, 32);
        var expected = new[] { SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Lime, SkiaSharp.SKColors.Blue };
        var index = 0;
        foreach (var rule in sheet.MatchRules(context, new Zoom(1, ZoomUnits.Matrix)))
            foreach (var symbol in rule.Styles)
            {
                graphics.Render(new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10),
                    geometry, (VectorStyle)symbol, context);
                using var stream = graphics.GetImage("image/png");
                using var image = SkiaSharp.SKBitmap.Decode(stream);
                Assert.Equal(expected[index++], image.GetPixel(16, 16));
            }
        Assert.Equal(expected.Length, index);

        var value = StyleValueFactory.FromFeatureEvaluator<string>(feature => (string)feature["color"]);
        var requestStyles = new[]
        {
            new StyleSheet([new StyleGroup { Styles = [new FillStyle { Color = value }] }], "day"),
            new StyleSheet([new StyleGroup { Styles = [new FillStyle { Color = value }] }], "night")
        };
        System.Threading.Tasks.Parallel.For(0, 200, i =>
        {
            using var feature = new Feature(new NetTopologySuite.Geometries.Point(0, 0),
                new Dictionary<string, dynamic> { ["color"] = i % 2 == 0 ? "#ff0000" : "#0000ff" });
            var requestContext = new ExpressionContext(feature);
            using var renderer = new SkiaGraphicsService(8, 8);
            var selected = requestStyles[i % 2].MatchRules(requestContext, new Zoom(1, ZoomUnits.Matrix));
            renderer.Render(new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10),
                geometry, (VectorStyle)selected[0].Styles[0], requestContext);
            using var stream = renderer.GetImage("image/png");
            using var image = SkiaSharp.SKBitmap.Decode(stream);
            Assert.Equal(i % 2 == 0 ? SkiaSharp.SKColors.Red : SkiaSharp.SKColors.Blue,
                image.GetPixel(4, 4));
        });
    }

    /// <summary>发布阶段拒绝无法呈现的常量，同时允许中性的栅格设置。</summary>
    [Fact]
    public async Task PublicationValidatesConstantsAndResources()
    {
        var store = new StyleGroupStore();
        await store.RefreshAsync([JObject.Parse(
            "{'styleGroups':{'published':{'styles':[{'type':'line','width':0},{'type':'text','size':1},{'type':'symbol','size':1}]}}}")]);
        foreach (var style in new[] {
                     "{'type':'fill','color':'invalid-color'}",
                     "{'type':'line','dashArray':[1,2,3]}",
                     "{'type':'line','width':-1}",
                     "{'type':'text','size':0}",
                     "{'type':'symbol','size':-1}",
                     "{'type':'fill','pattern':'sprite'}",
                     "{'type':'fill','uri':'file:///unused.png'}",
                     "{'type':'fill','resource':'file:///does-not-exist.png'}",
                     "{'type':'Raster','contrast':1}" })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync(
                [JObject.Parse("{'styleGroups':{'bad':{'styles':[" + style + "]}}}")]));
            Assert.NotNull(await store.FindAsync("published"));
            Assert.Null(await store.FindAsync("bad"));
        }
        await store.RefreshAsync([JObject.Parse(
            "{'styleGroups':{'neutral':{'styles':[{'type':'Raster','hueRotate':0,'brightnessMin':0,'brightnessMax':1,'saturation':0,'contrast':0}]}}}")]);
        Assert.NotNull(await store.FindAsync("neutral"));
    }

    private sealed class TestLineRenderer(LineStyle style) : LineRenderer(style)
    {
        public SkiaSharp.SKPaint Paint() => CreatePaint(new ExpressionContext());
    }
}

/// <summary>样式配置测试修改进程级存储缓存，须与其他测试隔离执行。</summary>
[CollectionDefinition("Style configuration isolation", DisableParallelization = true)]
public class StyleConfigurationCollection;
