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
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Renderer.SkiaSharp;
using ZMap.Source.ShapeFile;
using ZMap.Style;
using ZMap.Configuration.Extensions;
using ZMap.Configuration.Migration;
using ZMap.Configuration;
using ZMap.Configuration.Stores;
using ZServer.Secrets;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证默认样式表的规则顺序、Else 语义和配置错误。</summary>
[Collection("Style configuration isolation")]
public class StyleSheetTests
{
    /// <summary>V2 规则的公开 Scope 不影响样式表全局 Else。</summary>
    [Fact]
    public void V2RulesMatchGloballyAndKeepSymbolizers()
    {
        var ordinary = new StyleRule
        {
            Id = "ordinary",
            Scope = "roads",
            Symbolizers = [new FillSymbolizer()]
        };
        var otherwise = new StyleRule
        {
            Id = "else",
            Scope = "buildings",
            ElseRule = true
        };
        var sheet = new StyleSheet([ordinary, otherwise]);

        var result = sheet.MatchRules(new ExpressionContext(), new Zoom(1, ZoomUnits.Matrix));

        Assert.Equal(["ordinary"], result.Select(rule => rule.Id));
        Assert.Single(ordinary.Symbolizers);
        Assert.IsType<FillSymbolizer>(ordinary.Symbolizers[0]);
    }

    /// <summary>仅设置 V2 符号器的规则复制后仍保留符号顺序和独立状态。</summary>
    [Fact]
    public void ClonePreservesV2OnlySymbolizers()
    {
        var fill = new FillSymbolizer { VisibleLimit = new(VisibleLimitUnits.Scale, 2, null) };
        var original = new StyleRule { Id = "roads", Symbolizers = [fill, new LineSymbolizer()] };
        var clone = original.CloneForRuntime();

        Assert.Collection(clone.Symbolizers,
            symbol => Assert.IsType<FillSymbolizer>(symbol),
            symbol => Assert.IsType<LineSymbolizer>(symbol));
        Assert.NotSame(fill, clone.Symbolizers[0]);
        Assert.Equal(2, clone.Symbolizers[0].VisibleLimit.Value.MinValue);
    }

    /// <summary>无法安全复制的符号器会明确拒绝，而不是在新规则中丢失。</summary>
    [Fact]
    public void CloneRejectsUnsupportedSymbolizer()
    {
        var rule = new StyleRule { Symbolizers = [new UnsupportedSymbolizer()] };
        Assert.Throws<NotSupportedException>(() => rule.CloneForRuntime());
    }

    private sealed class UnsupportedSymbolizer : Symbolizer { }

    /// <summary>无需继承旧 Style 类型的 V2 符号器也可以提供独立复制。</summary>
    [Fact]
    public void CloneSupportsV2SymbolizerWithoutLegacyStyle()
    {
        var symbol = new CopyableSymbolizer { VisibleLimit = new(VisibleLimitUnits.Scale, 3, null) };
        var rule = new StyleRule { Symbolizers = [symbol] };
        var runtimeCopy = rule.CloneForRuntime();
        var copy = Assert.IsType<CopyableSymbolizer>(Assert.Single(runtimeCopy.Symbolizers));

        Assert.NotSame(symbol, copy);
        Assert.Equal(3, copy.VisibleLimit.Value.MinValue);
    }

    private sealed class CopyableSymbolizer : Symbolizer
    {
        protected internal override Symbolizer CloneForSnapshot() => new CopyableSymbolizer { VisibleLimit = VisibleLimit };
    }

    /// <summary>符号器复制实现返回原对象时必须拒绝共享可变状态。</summary>
    [Fact]
    public void CloneRejectsSharedSymbolizer()
    {
        var rule = new StyleRule { Symbolizers = [new SharedSymbolizer()] };
        Assert.Throws<InvalidOperationException>(() => rule.CloneForRuntime());
    }

    private sealed class SharedSymbolizer : Symbolizer
    {
        protected internal override Symbolizer CloneForSnapshot() => this;
    }

    /// <summary>V2 符号器集合包含空值时在样式表构建阶段拒绝。</summary>
    [Fact]
    public void V2RuleWithNullSymbolizerIsRejected()
    {
        var rule = new StyleRule { Symbolizers = [null] };
        Assert.Throws<ArgumentException>(() => new StyleSheet([rule]));
    }

    /// <summary>未初始化的符号器集合按空规则发布，避免运行时读取旧视图。</summary>
    [Fact]
    public void DefaultSymbolizerArrayIsNormalizedToEmpty()
    {
        var original = new StyleRule { Symbolizers = default };
        var sheet = new StyleSheet([original]);
        Assert.False(Assert.Single(sheet.Rules).Symbolizers.IsDefault);
        Assert.Empty(sheet.Rules[0].Symbolizers);
        Assert.True(original.Symbolizers.IsDefault);
    }

    /// <summary>V2 Else 规则携带过滤条件时在构建阶段拒绝。</summary>
    [Fact]
    public void V2ElseRuleWithFilterIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() => new StyleSheet([
            new StyleRule
            {
                ElseRule = true,
                Filter = StyleValueFactory.Constant<bool?>(true)
            }
        ]));
    }

    /// <summary>多个普通规则按原序命中，空符号规则同样阻止 Else。</summary>
    [Fact]
    public void OrdinaryRulesMatchInOrderAndSuppressElse()
    {
        var first = new StyleRule { Name = "first" };
        var otherwise = new StyleRule { Name = "else", ElseRule = true };
        var second = new StyleRule { Name = "second", Filter = StyleValueFactory.Constant<bool?>(true) };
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
        var invisible = new StyleRule { Name = "invisible", LegacyScope = scope, VisibleLimit = new(VisibleLimitUnits.Matrix, 10, 20) };
        var unrelated = new StyleRule { Name = "unrelated", LegacyScope = otherScope };
        var otherwise = new StyleRule { Name = "else", LegacyScope = scope, ElseRule = true };
        var sheet = new StyleSheet([invisible, unrelated, otherwise]);
        Assert.Equal(new[] { unrelated.Name, otherwise.Name },
            sheet.MatchRules(new ExpressionContext(), new Zoom(1, ZoomUnits.Matrix)).Select(rule => rule.Name).ToArray());
        Assert.Same(scope, otherwise.CloneForRuntime().LegacyScope);
    }

    /// <summary>Else 不能同时包含显式过滤条件。</summary>
    [Fact]
    public void ElseWithFilterIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new StyleSheet([new StyleRule { ElseRule = true, Filter = StyleValueFactory.Constant<bool?>(true) }]));
    }

    /// <summary>规则过滤表达式失败时只保留稳定的规则身份和错误类别。</summary>
    [Fact]
    public void RuleFilterFailureCarriesSafeRuleContext()
    {
        var sheet = new StyleSheet([
            new StyleRule
            {
                Id = "rule-7",
                Filter = new CompiledStyleValue<bool?>(_ => throw new KeyNotFoundException())
            }
        ]);

        var exception = Assert.Throws<StyleRuleEvaluationException>(() =>
            sheet.MatchRules(new ExpressionContext(), new Zoom(1, ZoomUnits.Matrix)));

        Assert.Equal("rule-7", exception.RuleId);
        Assert.Equal(StyleEvaluationError.MissingAttribute, exception.Error);
        Assert.DoesNotContain("rule-7", exception.Message);
    }

    /// <summary>结构错误的过滤器和未知符号类型必须报告错误。</summary>
    [Fact]
    public async Task InvalidConfigurationIsRejected()
    {
        Assert.Throws<ArgumentException>(() => JObject.Parse("{'filter': {}}").GetFilterExpression());
        Assert.Throws<ArgumentException>(() => JObject.Parse("{'filter': ' '}").GetFilterExpression());
        Assert.Throws<ArgumentException>(() => StyleValueFactory.FromScript<int>("{{ }}"));
        var store = new StyleRuleStore();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync(
            [JObject.Parse("{'styleGroups': {'bad': {'styles': [{'type': 'unknown'}]}}}")]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync(
            [JObject.Parse("{'styleGroups': {'bad': {'styles': [{'type': 'fill', 'width': 2}]}}}")]));
    }

    /// <summary>非法文字对齐在发布前失败，旧配置快照保持可用。</summary>
    [Fact]
    public async Task InvalidTextAlignmentKeepsPublishedStyle()
    {
        var store = new StyleRuleStore();
        await store.RefreshAsync([JObject.Parse(
            "{'styleGroups': {'published': {'styles': [{'type':'text','align':'center'}]}}}")]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync([JObject.Parse(
            "{'styleGroups': {'bad': {'styles': [{'type':'text','align':'diagonal'}]}}}")]));
        Assert.NotNull(await store.FindAsync("published"));
        Assert.Null(await store.FindAsync("bad"));
    }

    /// <summary>V2 规则刷新失败时保留原顺序，调用方修改副本不会影响已发布规则。</summary>
    [Fact]
    public async Task RuleStoreRetainsPublishedRulesAndReturnsIndependentCopies()
    {
        var store = new StyleRuleStore();
        await store.RefreshAsync([JObject.Parse("""
            {"styleGroups":{"first":{"styles":[{"type":"fill","color":"#ffffff"}]},
                            "second":{"styles":[]}}}
            """)]);
        var first = await store.FindAsync("first");
        Assert.NotNull(first);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync(
            [JObject.Parse("""{"styleGroups":{"bad":{"styles":[{"type":"unknown"}]}}}""")]));
        var rules = await store.GetAllAsync();
        Assert.Equal(new[] { "first", "second" }, rules.Select(rule => rule.Name));
        Assert.Single(rules[0].Symbolizers);
        Assert.Null(rules[0].Symbolizers[0].VisibleLimit);
        Assert.Null(await store.FindAsync("bad"));
    }

    /// <summary>旧样式 JSON 转换后保留规则范围、符号顺序及常量值。</summary>
    [Fact]
    public async Task LegacyJsonParsesExpectedStyleRules()
    {
        var configuration = JObject.Parse("""
            {"styleGroups":{"roads":{"minZoom":2,"maxZoom":12,"zoomUnit":"matrix",
              "styles":[{"type":"fill","color":"#123456","opacity":0.5},
                        {"type":"line","color":"#abcdef","width":3}]}}}
            """);
        var runtimeStore = new StyleRuleStore();
        await runtimeStore.RefreshAsync([configuration]);

        var runtime = await runtimeStore.FindAsync("roads");
        Assert.Equal("roads", runtime.Name);
        Assert.Equal(2, runtime.VisibleLimit.Value.MinValue);
        Assert.Equal(12, runtime.VisibleLimit.Value.MaxValue);
        Assert.Equal(VisibleLimitUnits.Matrix, runtime.VisibleLimit.Value.Units);
        Assert.Equal(2, runtime.Symbolizers.Length);
        var runtimeFill = Assert.IsType<FillSymbolizer>(runtime.Symbolizers[0]);
        var runtimeLine = Assert.IsType<LineSymbolizer>(runtime.Symbolizers[1]);
        var context = new ExpressionContext();
        Assert.Equal("#123456", runtimeFill.Color.Evaluate(context));
        Assert.Equal(0.5f, runtimeFill.Opacity.Evaluate(context));
        Assert.Equal("#abcdef", runtimeLine.Color.Evaluate(context));
        Assert.Equal(3, runtimeLine.Width.Evaluate(context));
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
            var root = Path.Combine(AppContext.BaseDirectory, "shapes");
            var configuration = new JObject
            {
                ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(root) },
                ["sources"] = new JObject
                {
                    ["roads"] = new JObject
                    {
                        ["provider"] = "shapefile",
                        ["file"] = Path.Combine(root, "osmbuildings.shp")
                    }
                },
                ["layers"] = new JObject
                {
                    ["roads"] = new JObject { ["source"] = "roads", ["styleGroups"] = new JArray("valid") }
                }
            };
            using var snapshots = new TestRuntimeSnapshots(async (configurations, version, files, cancellationToken) =>
            {
                var store = new ConfigurationModelStore([new ShapeFileSourceProvider()], new EnvironmentSecretResolver());
                var model = await store.BuildAsync(configurations, cancellationToken, files);
                return new RuntimeSnapshotBuilder().Build(model, version);
            });
            async Task<TestRuntimeSnapshots.Candidate> PrepareAsync() => await snapshots.PrepareAsync(
                [configuration], default, new Dictionary<string, byte[]> { ["test.xml"] = await File.ReadAllBytesAsync(path) });
            const string prefix = "<StyledLayerDescriptor><Name>valid</Name><NamedLayer><Name>roads</Name>" +
                                  "<UserStyle><FeatureTypeStyle><Rule>";
            const string suffix = "</Rule></FeatureTypeStyle></UserStyle></NamedLayer></StyledLayerDescriptor>";
            await File.WriteAllTextAsync(path, prefix +
                "<LineSymbolizer><Stroke><SvgParameter name='stroke'>#ff0000</SvgParameter>" +
                "<SvgParameter name='stroke-dasharray'>1  2</SvgParameter>" +
                "</Stroke></LineSymbolizer>" + suffix);
            using (var candidate = await PrepareAsync()) Assert.True(candidate.Commit(default));
            using var original = snapshots.Acquire();
            var rules = original.Snapshot.Layers["roads"].DefaultStyleSheet.Rules;
            var line = Assert.IsType<LineSymbolizer>(Assert.Single(Assert.Single(rules).Symbolizers));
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
                var exception = await Record.ExceptionAsync(async () =>
                {
                    using var candidate = await PrepareAsync();
                });
                Assert.NotNull(exception);
                Assert.True(exception.GetType() == exceptionType, $"{symbol}: {exception}");
                using var current = snapshots.Acquire();
                Assert.Same(original.Snapshot, current.Snapshot);
            }

            await File.WriteAllTextAsync(path,
                "<StyledLayerDescriptor><Name>valid</Name><UserLayer><Name>roads</Name>" +
                "<UserStyle><FeatureTypeStyle><Rule /></FeatureTypeStyle></UserStyle>" +
                "</UserLayer></StyledLayerDescriptor>");
            await Assert.ThrowsAsync<NotSupportedException>(async () =>
            {
                using var candidate = await PrepareAsync();
            });
            using var retained = snapshots.Acquire();
            Assert.Same(original.Snapshot, retained.Snapshot);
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
        var store = new StyleRuleStore();
        await store.RefreshAsync([JObject.Parse(
            "{'styleGroups': {'empty-texture-test': {'styles': [{'type': 'fill', 'pattern': '', 'resource': ''}]}}}")]);
        var group = await store.FindAsync("empty-texture-test");
        Assert.IsType<FillSymbolizer>(Assert.Single(group.Symbolizers));
    }

    /// <summary>无界规则不受单位影响，单边范围只比较已配置的边界。</summary>
    [Fact]
    public void VisibilitySupportsUnboundedAndOneSidedRanges()
    {
        Assert.True(new StyleRule().IsVisible(new Zoom(2, ZoomUnits.Matrix)));
        var rule = new StyleRule { VisibleLimit = new(VisibleLimitUnits.Scale, 10, null) };
        Assert.False(rule.IsVisible(new Zoom(9, ZoomUnits.Scale)));
        Assert.True(rule.IsVisible(new Zoom(10, ZoomUnits.Scale)));
        Assert.Throws<InvalidOperationException>(() => rule.IsVisible(new Zoom(10, ZoomUnits.Matrix)));
    }

    /// <summary>显式零边界与无界不同，克隆后仍保持半开区间。</summary>
    [Fact]
    public void ExplicitVisibleBoundsArePreserved()
    {
        var rule = new StyleRule
        {
            VisibleLimit = new VisibleLimit(VisibleLimitUnits.Matrix, 0, 10),
            Symbolizers = [new FillSymbolizer
            {
                VisibleLimit = new VisibleLimit(VisibleLimitUnits.Matrix, null, 0)
            }]
        };
        var copy = rule.CloneForRuntime();
        Assert.True(copy.IsVisible(new Zoom(0, ZoomUnits.Matrix)));
        Assert.False(copy.IsVisible(new Zoom(10, ZoomUnits.Matrix)));
        Assert.False(copy.Symbolizers[0].IsVisible(new Zoom(0, ZoomUnits.Matrix)));
        Assert.Throws<InvalidOperationException>(() => copy.IsVisible(new Zoom(1, ZoomUnits.Scale)));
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
        Assert.Collection(Assert.Single(visitor.StyleRules).Symbolizers,
             style => Assert.IsType<FillSymbolizer>(style),
              style => Assert.IsType<LineSymbolizer>(style));
    }

    /// <summary>规则视图提前获取后，后续 SLD 规则仍按顺序加入视图。</summary>
    [Fact]
    public void SldVisitorKeepsEarlyRuleViewInSync()
    {
        var visitor = new SldStyleVisitor();
        var rules = visitor.StyleRules;
        visitor.Visit(new ZMap.SLD.Rule { Name = "roads", MinScaleDenominator = 100 }, null);

        Assert.Same(rules, visitor.StyleRules);
        Assert.Equal("roads", Assert.Single(rules).Name);
        var rule = Assert.Single(visitor.StyleRules);
        Assert.Equal("roads", rule.Id);
        Assert.Equal(100, rule.VisibleLimit.Value.MinValue);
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
            var parsed = LegacySldParser.Parse(SldFileCapture.Capture(directory));
            var rule = Assert.Single(parsed["defaults"].Rules);
            var fill = Assert.IsType<FillSymbolizer>(rule.Symbolizers[0]);
            var line = Assert.IsType<LineSymbolizer>(rule.Symbolizers[1]);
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

    /// <summary>SLD 文本填充颜色能转换为文本规则，并保持访问器栈平衡。</summary>
    [Fact]
    public async Task SldTextFillIsConvertedWithoutStackUnderflow()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"zserver-sld-text-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "text.xml"),
                "<StyledLayerDescriptor><Name>text</Name><NamedLayer><Name>roads</Name>" +
                "<UserStyle><FeatureTypeStyle><Rule><TextSymbolizer><Label>" +
                "<PropertyName>name</PropertyName></Label><Font>" +
                "<SvgParameter name=\"font-size\">12</SvgParameter></Font>" +
                "<Fill><CssParameter name=\"fill\">#ff0000</CssParameter>" +
                "<CssParameter name=\"fill-opacity\">0.5</CssParameter></Fill>" +
                "</TextSymbolizer></Rule></FeatureTypeStyle></UserStyle>" +
                "</NamedLayer></StyledLayerDescriptor>");

            var parsed = LegacySldParser.Parse(SldFileCapture.Capture(directory));
            var symbolizer = Assert.IsType<TextSymbolizer>(
                Assert.Single(parsed["text"].Rules).Symbolizers[0]);
            var context = new ExpressionContext();
            Assert.Equal("#ff0000", symbolizer.Color.Evaluate(context, "fallback"));
            Assert.Equal(0.5f, symbolizer.Opacity.Evaluate(context, 1f));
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

    /// <summary>颜色十六进制按标准 CSS RGBA 解析，默认 opacity=1 与颜色 alpha 相乘。</summary>
    [Theory]
    [InlineData("#ff000080", 1f, 255, 0, 0, 128)]
    [InlineData("#ff000080", 0.5f, 255, 0, 0, 64)]
    [InlineData("#f008", 1f, 255, 0, 0, 136)]
    [InlineData("#f008", 0.5f, 255, 0, 0, 68)]
    [InlineData("#f00", 1f, 255, 0, 0, 255)]
    [InlineData("#f00f", 1f, 255, 0, 0, 255)]
    [InlineData("#ff0000ff", 1f, 255, 0, 0, 255)]
    public void ColorUsesStandardRgbaHexOrder(string color, float opacity,
        byte red, byte green, byte blue, byte alpha)
    {
        var parsed = ColorUtility.GetColor(color, opacity);
        Assert.Equal(red, parsed.Red);
        Assert.Equal(green, parsed.Green);
        Assert.Equal(blue, parsed.Blue);
        Assert.Equal(alpha, parsed.Alpha);
    }

    /// <summary>颜色自带透明度与样式透明度相乘，并保留实际输出像素。</summary>
    [Fact]
    public void FillMultipliesColorAlphaByOpacity()
    {
        var extent = new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10);
        var polygon = new NetTopologySuite.Geometries.GeometryFactory().ToGeometry(extent);
        var fill = new FillSymbolizer
        {
            Color = StyleValueFactory.Constant("#ff000080"),
            Opacity = StyleValueFactory.Constant<float?>(0.5f)
        };
        using var graphics = new SkiaGraphicsService(16, 16);
        graphics.Render(extent, polygon, fill, new ExpressionContext());
        using var stream = graphics.GetImage("image/png");
        using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
        var pixel = bitmap.GetPixel(8, 8);
        Assert.Equal(64, pixel.Alpha);
        Assert.Equal(255, pixel.Red);
        Assert.Equal(0, pixel.Green);
        Assert.Equal(0, pixel.Blue);
    }

    /// <summary>动态填充图案未受支持时不得退化为纯色。</summary>
    [Fact]
    public void DynamicFillPatternIsRejected()
    {
        var extent = new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10);
        var polygon = new NetTopologySuite.Geometries.GeometryFactory().ToGeometry(extent);
        var fill = new FillSymbolizer
        {
            Pattern = new CompiledStyleValue<string>(_ => "unsupported")
        };
        using var graphics = new SkiaGraphicsService(16, 16);
        Assert.Throws<UnsupportedRenderingEffectException>(() =>
            graphics.Render(extent, polygon, fill, new ExpressionContext()));
    }

    /// <summary>动态参数在绘制前校验，枚举数值不能绕过能力检查。</summary>
    [Fact]
    public void InvalidDynamicLineAndTextValuesAreRejected()
    {
        var extent = new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10);
        var point = new NetTopologySuite.Geometries.Point(5, 5);
        var line = new LineSymbolizer
        {
            Width = new CompiledStyleValue<int?>(_ => -1)
        };
        Assert.Throws<UnsupportedRenderingEffectException>(() => new TestLineRenderer(line).Paint());
        line = new LineSymbolizer
        {
            Width = StyleValueFactory.Constant<int?>(1),
            LineCap = new CompiledStyleValue<string>(_ => "999")
        };
        Assert.Throws<UnsupportedRenderingEffectException>(() => new TestLineRenderer(line).Paint());
        var text = new TextSymbolizer
        {
            Label = StyleValueFactory.Constant("text"),
            Size = new CompiledStyleValue<int?>(_ => 0)
        };
        using var graphics = new SkiaGraphicsService(16, 16);
        Assert.Throws<UnsupportedRenderingEffectException>(() =>
            graphics.Render(extent, point, text, new ExpressionContext()));
    }

    /// <summary>默认标记图像的源透明度与动态透明度相乘。</summary>
    [Fact]
    public void MarkerOpacityAffectsOutputAlpha()
    {
        var extent = new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10);
        var marker = new MarkerSymbolizer
        {
            Size = StyleValueFactory.Constant<int?>(8),
            Opacity = new CompiledStyleValue<float?>(_ => 0.5f)
        };
        using var graphics = new SkiaGraphicsService(16, 16);
        graphics.Render(extent, new NetTopologySuite.Geometries.Point(5, 5), marker, new ExpressionContext());
        using var stream = graphics.GetImage("image/png");
        using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
        Assert.Equal(128, bitmap.GetPixel(8, 8).Alpha);
    }

    /// <summary>SLD 批量加载中不支持的约束必须向调用方报告。</summary>
    [Fact]
    public void SldParserReportsUnsupportedFixture()
    {
        Assert.Throws<NotSupportedException>(() => LegacySldParser.Parse(SldFileCapture.Capture("sld")));
    }

    /// <summary>样式表保留标识及说明，克隆后规则互不影响。</summary>
    [Fact]
    public void StyleSheetClonePreservesMetadataAndCopiesRules()
    {
        var sheet = new StyleSheet([new StyleRule { Name = "original", Symbolizers = [] }],
            "night", "Night", "Dark map");
        var clone = new StyleSheet(sheet.Rules.Select(rule => rule.CloneForRuntime()),
            sheet.Id, sheet.Name, sheet.Description);
        Assert.Equal("night", clone.Id);
        Assert.Equal("Night", clone.Name);
        Assert.Equal("Dark map", clone.Description);
        Assert.NotSame(sheet.Rules[0], clone.Rules[0]);
        Assert.Equal("original", sheet.Rules[0].Name);
    }

    /// <summary>不支持的线条选项和非法虚线应报错，偶数长度虚线可使用。</summary>
    [Fact]
    public void DashAndUnsupportedLineOptionsAreValidated()
    {
        var style = new LineSymbolizer { DashArray = StyleValueFactory.Constant(new[] { 1f, 2f, 3f, 4f }) };
        using (var paint = new TestLineRenderer(style).Paint())
            Assert.NotNull(paint.PathEffect);
        style = new LineSymbolizer { DashArray = StyleValueFactory.Constant(new[] { 1f, 2f, 3f }) };
        // 动态非法值和不支持的效果使用同一个客户端错误分类。
        Assert.Throws<UnsupportedRenderingEffectException>(() => new TestLineRenderer(style).Paint());
        style = new LineSymbolizer { GapWidth = StyleValueFactory.Constant<int?>(1) };
        Assert.Throws<UnsupportedRenderingEffectException>(() => new TestLineRenderer(style).Paint());
    }

    /// <summary>旧配置的 rotate 继续通过字体倾斜产生实际像素变化。</summary>
    [Fact]
    public void LegacyTextRotateChangesPixels()
    {
        var style = new TextSymbolizer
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
        style = new TextSymbolizer
        {
            Label = StyleValueFactory.Constant("Label"),
            Size = StyleValueFactory.Constant<int?>(24),
            Rotate = StyleValueFactory.Constant<float?>(0)
        };
        new TextRenderer(style).Render(plainCanvas, geometry, extent, 128, 64, new ExpressionContext());
        Assert.Contains(skewed.Pixels, color => color.Alpha > 0);
        Assert.False(skewed.Pixels.SequenceEqual(plain.Pixels));
    }

    /// <summary>有序样式引用从配置加载，默认项和 SLD 的目标图层都必须有效。</summary>
    [Fact]
    public async Task ExplicitStylesAndSldBindingLoadFromConfiguration()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var root = Path.Combine(AppContext.BaseDirectory, "shapes");
        var config = new JObject
        {
            ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(root) },
            ["sources"] = new JObject
            {
                ["roads"] = new JObject { ["provider"] = "shapefile", ["file"] = Path.Combine(root, "osmbuildings.shp") }
            },
            ["styleGroups"] = JObject.Parse("""{"style1":{"styles":[{"type":"fill","color":"#ffffff"}]}}"""),
            ["styleSheets"] = JObject.Parse(
                """{"day":{"name":"Day","rules":["style1","binding"]},"night":{"name":"Night","description":"Dark map","rules":["style1"]}}"""),
            ["layers"] = JObject.Parse(
                """{"roads":{"source":"roads","availableStyles":["night","day"],"defaultStyle":"day"}}""")
        };
        var sld = "<StyledLayerDescriptor><Name>binding</Name><NamedLayer><Name>roads</Name>" +
                  "<UserStyle><FeatureTypeStyle><Rule><Name>one</Name></Rule></FeatureTypeStyle>" +
                  "</UserStyle></NamedLayer></StyledLayerDescriptor>";
        using var snapshots = new TestRuntimeSnapshots(async (configurations, version, files, cancellationToken) =>
        {
            var store = new ConfigurationModelStore([new ShapeFileSourceProvider()], new EnvironmentSecretResolver());
            var model = await store.BuildAsync(configurations, cancellationToken, files);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        async Task<TestRuntimeSnapshots.Candidate> PrepareAsync() => await snapshots.PrepareAsync(
            [config], default, new Dictionary<string, byte[]> { ["binding.xml"] = System.Text.Encoding.UTF8.GetBytes(sld) });
        using (var candidate = await PrepareAsync()) Assert.True(candidate.Commit(default));
        using var original = snapshots.Acquire();
        var layer = original.Snapshot.Layers["roads"];
        Assert.Equal(new[] { "night", "day" }, layer.AvailableStyles.Select(style => style.Id));
        Assert.Equal("Night", layer.AvailableStyles[0].Name);
        Assert.Equal("Dark map", layer.AvailableStyles[0].Description);
        Assert.Equal("day", layer.DefaultStyleSheet.Id);
        Assert.Equal(new[] { "style1", "one" }, layer.DefaultStyleSheet.Rules.Select(rule => rule.Name));

        var layerConfig = (JObject)config["layers"]["roads"];
        layerConfig["defaultStyle"] = "missing";
        var missing = await Assert.ThrowsAsync<ModelValidationException>(async () =>
        {
            using var candidate = await PrepareAsync();
        });
        Assert.Equal("layers.roads.defaultStyle", missing.Path);
        using (var retained = snapshots.Acquire()) Assert.Same(original.Snapshot, retained.Snapshot);

        layerConfig["defaultStyle"] = "day";
        config["layers"] = new JObject { ["other"] = layerConfig.DeepClone() };
        var mismatch = await Assert.ThrowsAsync<ModelValidationException>(async () =>
        {
            using var candidate = await PrepareAsync();
        });
        Assert.Equal("layers.other.availableStyles", mismatch.Path);
        using (var retained = snapshots.Acquire()) Assert.Same(original.Snapshot, retained.Snapshot);

        config["layers"] = new JObject { ["roads"] = layerConfig.DeepClone() };
        sld = "<StyledLayerDescriptor><Name>binding</Name><NamedLayer><Name>roads</Name>" +
              "<UserStyle><FeatureTypeStyle /></UserStyle></NamedLayer></StyledLayerDescriptor>";
        var empty = await Assert.ThrowsAsync<ModelValidationException>(async () =>
        {
            using var candidate = await PrepareAsync();
        });
        Assert.Equal("styleSheets.day.rules", empty.Path);
        using var current = snapshots.Acquire();
        Assert.Same(original.Snapshot, current.Snapshot);
    }

    /// <summary>多个规则及符号按顺序覆盖像素，并发求值保持请求隔离。</summary>
    [Fact]
    public void RuleAndSymbolOrderDrawsInOrderAndEvaluatesConcurrently()
    {
        var red = new FillSymbolizer { Color = StyleValueFactory.Constant("#ff0000") };
        var green = new FillSymbolizer { Color = StyleValueFactory.Constant("#00ff00") };
        var blue = new FillSymbolizer { Color = StyleValueFactory.Constant("#0000ff") };
        var sheet = new StyleSheet([new StyleRule { Symbolizers = [red, green] }, new StyleRule { Symbolizers = [blue] }]);
        var geometry = new NetTopologySuite.Geometries.GeometryFactory().ToGeometry(
            new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10));
        var context = new ExpressionContext();
        using var graphics = new SkiaGraphicsService(32, 32);
        var expected = new[] { SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Lime, SkiaSharp.SKColors.Blue };
        var index = 0;
        foreach (var rule in sheet.MatchRules(context, new Zoom(1, ZoomUnits.Matrix)))
            foreach (var symbol in rule.Symbolizers)
            {
                graphics.Render(new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10),
                    geometry, symbol, context);
                using var stream = graphics.GetImage("image/png");
                using var image = SkiaSharp.SKBitmap.Decode(stream);
                Assert.Equal(expected[index++], image.GetPixel(16, 16));
            }
        Assert.Equal(expected.Length, index);

        var value = StyleValueFactory.FromFeatureEvaluator(feature => (string)feature["color"]);
        var requestStyles = new[]
        {
            new StyleSheet([new StyleRule { Symbolizers = [new FillSymbolizer { Color = value }] }], "day"),
            new StyleSheet([new StyleRule { Symbolizers = [new FillSymbolizer { Color = value }] }], "night")
        };
        Parallel.For(0, 200, i =>
        {
            using var feature = new Feature(new NetTopologySuite.Geometries.Point(0, 0),
                new Dictionary<string, dynamic> { ["color"] = i % 2 == 0 ? "#ff0000" : "#0000ff" });
            var requestContext = new ExpressionContext(feature);
            using var renderer = new SkiaGraphicsService(8, 8);
            var selected = requestStyles[i % 2].MatchRules(requestContext, new Zoom(1, ZoomUnits.Matrix));
            renderer.Render(new NetTopologySuite.Geometries.Envelope(0, 10, 0, 10),
                geometry, selected[0].Symbolizers[0], requestContext);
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
        var store = new StyleRuleStore();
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

    private sealed class TestLineRenderer(LineSymbolizer style) : LineRenderer(style)
    {
        public SkiaSharp.SKPaint Paint() => CreatePaint(new ExpressionContext());
    }
}

/// <summary>样式配置测试修改进程级存储缓存，须与其他测试隔离执行。</summary>
[CollectionDefinition("Style configuration isolation", DisableParallelization = true)]
public class StyleConfigurationCollection;
