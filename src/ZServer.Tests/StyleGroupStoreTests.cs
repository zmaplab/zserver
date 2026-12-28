using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.DynamicCompiler;
using ZMap.Infrastructure;
using ZMap.Style;
using ZMap.Configuration.Stores;

namespace ZServer.Tests;

/// <summary>验证旧 JSON 样式规则转换为 V2 符号器后的表达式及属性。</summary>
public class StyleGroupStoreTests
{
    /// <summary>读取旧样式 JSON 并验证转换后的规则。</summary>
    /// <returns>异步验证任务。</returns>
    [Fact]
    public async Task LoadFromJson()
    {
        Enum.TryParse("Scale", out ZoomUnits scale);
        Enum.TryParse("Matrix", out ZoomUnits matrix);
        Assert.Equal(ZoomUnits.Scale, scale);
        Assert.Equal(ZoomUnits.Matrix, matrix);
        await Test(await CreateStoreAsync());
    }

    /// <summary>按名称读取 V2 规则并验证样式表达式。</summary>
    /// <returns>异步验证任务。</returns>
    [Fact]
    public async Task FindByName()
    {
        await Test(await CreateStoreAsync());
    }

    private static async Task<StyleRuleStore> CreateStoreAsync()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var store = new StyleRuleStore();
        var configuration = JObject.Parse(await File.ReadAllTextAsync("layers.json"));
        await store.RefreshAsync([configuration]);
        return store;
    }

    private static async Task Test(StyleRuleStore store)
    {
        var styleGroup = await store.FindAsync("DI_规划道路中线");

        Assert.NotNull(styleGroup);
        Assert.Equal("DI_规划道路中线", styleGroup.Name);
        Assert.Equal("DI_规划道路中线 description", styleGroup.Description);
        Assert.Equal(500, styleGroup.VisibleLimit.Value.MinValue);
        Assert.Equal(128000, styleGroup.VisibleLimit.Value.MaxValue);
        Assert.Equal(ZMap.Model.VisibleLimitUnits.Scale, styleGroup.VisibleLimit.Value.Units);
        Assert.Equal(3, styleGroup.Symbolizers.Length);
        var fillStyle = Assert.IsType<FillSymbolizer>(styleGroup.Symbolizers[0]);
        var lineStyle = Assert.IsAssignableFrom<LineSymbolizer>(styleGroup.Symbolizers[1]);
        var textStyle = Assert.IsAssignableFrom<TextSymbolizer>(styleGroup.Symbolizers[2]);

        var feature = new Feature(new Point(1, 1), new Dictionary<string, dynamic>
        {
            { "height", 11 },
            { "color", "#3ed53e" },
            { "translateAnchor", "Viewport" },
            { "gapWidth", 1 },
            { "offset", 2 },
            { "blur", 3 },
            { "gradient", 4 },
            {"sprite-pattern","sprite pattern"}
            
        });
        Assert.True(fillStyle.Filter.Evaluate(feature));
        Assert.True(lineStyle.Filter.Evaluate(feature) is not null);

        CSharpExpression<bool?> c = null;
        Assert.Null(c);

        Assert.False(textStyle.Filter.Evaluate(feature));
        Assert.True(fillStyle.Antialias);
        Assert.Equal(1, fillStyle.Opacity.Evaluate(feature, 1));
        Assert.Equal("#3ed53e", fillStyle.Color.Evaluate(feature));
        Assert.NotNull(fillStyle.Translate.Evaluate(feature));
        Assert.Equal(2, fillStyle.Translate.Evaluate(feature).Length);
        Assert.Equal(0, fillStyle.Translate.Evaluate(feature)[0]);
        Assert.Equal(0, fillStyle.Translate.Evaluate(feature)[1]);
        Assert.Equal(TranslateAnchor.Viewport, fillStyle.TranslateAnchor.Evaluate(feature));
        Assert.Equal("", fillStyle.Pattern.Evaluate(feature));

        Assert.Equal(1, lineStyle.Opacity.Evaluate(feature, 1));
        Assert.Equal(1, lineStyle.Width.Evaluate(feature, 1));
        Assert.Equal("#3ed53e", lineStyle.Color.Evaluate(feature));
        Assert.Equal(2, lineStyle.DashArray.Evaluate(feature).Length);
        Assert.Equal(1.0f, lineStyle.DashArray.Evaluate(feature)[0]);
        Assert.Equal(1.0f, lineStyle.DashArray.Evaluate(feature)[1]);
        Assert.Equal(10f, lineStyle.DashOffset.Evaluate(feature));
        Assert.Equal("round", lineStyle.LineJoin.Evaluate(feature));
        Assert.Equal(2, lineStyle.Translate.Evaluate(feature).Length);
        //Assert.Equal("feature[\"translate\"]", lineStyle.Translate.Script);
        Assert.Equal(0d, lineStyle.Translate.Evaluate(feature)[0]);
        Assert.Equal(0d, lineStyle.Translate.Evaluate(feature)[1]);
        Assert.Equal(TranslateAnchor.Viewport, lineStyle.TranslateAnchor.Evaluate(feature));
        Assert.Equal(1, lineStyle.GapWidth.Evaluate(feature));
        Assert.Equal(2, lineStyle.Offset.Evaluate(feature));
        Assert.Equal(3, lineStyle.Blur.Evaluate(feature));
        Assert.Equal(4, lineStyle.Gradient.Evaluate(feature));
        Assert.Equal("sprite pattern", lineStyle.Pattern.Evaluate(feature));

        Assert.Equal("property expression", textStyle.Label.Evaluate(feature));
        Assert.Equal("center", textStyle.Align.Evaluate(feature));
        Assert.Equal(2, textStyle.Font.Evaluate(feature).Count);
        Assert.Equal("Open Sans Regular", textStyle.Font.Evaluate(feature)[0]);
        Assert.Equal("Arial Unicode MS Regular", textStyle.Font.Evaluate(feature)[1]);
        Assert.Equal("#3ed53e", textStyle.Color.Evaluate(feature));
        Assert.Equal(16, textStyle.Size.Evaluate(feature));
        Assert.Equal(10f, textStyle.Rotate.Evaluate(feature));
        Assert.Equal(TextTransform.None, textStyle.Transform.Evaluate(feature));
        Assert.Equal(2, textStyle.Offset.Evaluate(feature).Length);
        Assert.Equal(90, textStyle.Offset.Evaluate(feature)[0]);
        Assert.Equal(90, textStyle.Offset.Evaluate(feature)[1]);
    }
}
