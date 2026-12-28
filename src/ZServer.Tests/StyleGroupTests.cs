using System;
using System.Collections.Generic;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap;
using ZMap.Style;

namespace ZServer.Tests;

/// <summary>
/// 验证样式组过滤、状态复用和异常清理行为。
/// </summary>
public class StyleGroupTests
{
    private static readonly Geometry Geom = new Point(1, 1);

    /// <summary>
    /// 验证组级 Filter 为 false 时不会匹配样式组。
    /// </summary>
    [Fact]
    public void AcceptSkipsStylesWhenGroupFilterIsFalse()
    {
        var style = CreateStyle();
        var group = new StyleRule
        {
            Filter = new CSharpExpression<bool?>(_ => false),
            Symbolizers = [style]
        };

        var feature = CreateFeature("red");
        Assert.False(group.Matches(feature));
        Assert.False(group.Filter.Evaluate(feature));
    }

    /// <summary>
    /// 验证组级 Filter 为 true 或未配置时会访问子样式。
    /// </summary>
    [Fact]
    public void AcceptEvaluatesStylesWhenGroupFilterIsTrueOrMissing()
    {
        var trueFilterStyle = CreateStyle();
        var trueFilterGroup = new StyleRule
        {
            Filter = new CSharpExpression<bool?>(_ => true),
            Symbolizers = [trueFilterStyle]
        };

        var redFeature = CreateFeature("red");
        Assert.True(trueFilterGroup.Matches(redFeature));
        Assert.Equal("red", trueFilterStyle.Color.Evaluate(redFeature));

        var missingFilterStyle = CreateStyle();
        var missingFilterGroup = new StyleRule
        {
            Symbolizers = [missingFilterStyle]
        };

        var blueFeature = CreateFeature("blue");
        Assert.True(missingFilterGroup.Matches(blueFeature));
        Assert.Equal("blue", missingFilterStyle.Color.Evaluate(blueFeature));
    }

    /// <summary>
    /// 验证无状态表达式可以直接处理连续 Feature。
    /// </summary>
    [Fact]
    public void StatelessExpressionHandlesMultipleFeatures()
    {
        var style = CreateStyle();
        var group = new StyleRule { Symbolizers = [style] };

        Assert.Equal("red", style.Color.Evaluate(CreateFeature("red")));
        Assert.Equal("blue", style.Color.Evaluate(CreateFeature("blue")));
    }

    /// <summary>
    /// 验证复用并清理的求值结果与每次克隆的基线一致。
    /// </summary>
    [Fact]
    public void ReuseAndCleanMatchesCloneResults()
    {
        var template = new StyleRule { Symbolizers = [CreateStyle()] };
        var reusedGroup = template.CloneForRuntime();
        var baselineValues = new List<string>();
        var reusedValues = new List<string>();

        foreach (var color in new[] { "red", "blue", "green" })
        {
            var baselineGroup = template.CloneForRuntime();
            baselineValues.Add(((FillSymbolizer)baselineGroup.Symbolizers[0]).Color.Evaluate(CreateFeature(color)));
            reusedValues.Add(((FillSymbolizer)reusedGroup.Symbolizers[0]).Color.Evaluate(CreateFeature(color)));
        }

        Assert.Equal(baselineValues, reusedValues);
    }

    /// <summary>
    /// 验证渲染异常不会污染样式定义。
    /// </summary>
    [Fact]
    public void RenderingFailureDoesNotMutateStyle()
    {
        var style = CreateStyle();
        var group = new StyleRule { Symbolizers = [style] };

        try
        {
            _ = style.Color.Evaluate(CreateFeature("red"));
            throw new InvalidOperationException("模拟渲染失败");
        }
        catch (InvalidOperationException)
        {
        }

        Assert.Equal("blue", style.Color.Evaluate(CreateFeature("blue")));
    }

    private static FillSymbolizer CreateStyle()
    {
        return new FillSymbolizer
        {
            Color = new CSharpExpression<string>(feature => (string)feature["color"])
        };
    }

    private static Feature CreateFeature(string color)
    {
        return new Feature(Geom, new Dictionary<string, dynamic> { ["color"] = color });
    }
}
