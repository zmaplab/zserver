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
    /// 验证组级 Filter 为 false 时不会访问子样式。
    /// </summary>
    [Fact]
    public void AcceptSkipsStylesWhenGroupFilterIsFalse()
    {
        var style = CreateStyle();
        var group = new StyleGroup
        {
            Filter = new CSharpExpressionV2<bool?>(_ => false),
            Styles = [style]
        };

        group.Accept(new ZMapStyleVisitor(), CreateFeature("red"));

        Assert.Null(style.Color.Value);
        Assert.False(group.Filter.Value);
    }

    /// <summary>
    /// 验证组级 Filter 为 true 或未配置时会访问子样式。
    /// </summary>
    [Fact]
    public void AcceptEvaluatesStylesWhenGroupFilterIsTrueOrMissing()
    {
        var trueFilterStyle = CreateStyle();
        var trueFilterGroup = new StyleGroup
        {
            Filter = new CSharpExpressionV2<bool?>(_ => true),
            Styles = [trueFilterStyle]
        };

        trueFilterGroup.Accept(new ZMapStyleVisitor(), CreateFeature("red"));
        Assert.Equal("red", trueFilterStyle.Color.Value);

        var missingFilterStyle = CreateStyle();
        var missingFilterGroup = new StyleGroup
        {
            Styles = [missingFilterStyle]
        };

        missingFilterGroup.Accept(new ZMapStyleVisitor(), CreateFeature("blue"));
        Assert.Equal("blue", missingFilterStyle.Color.Value);
    }

    /// <summary>
    /// 验证同一个样式组清理后可以安全处理下一个 Feature。
    /// </summary>
    [Fact]
    public void CleanAllowsOneStyleGroupToBeReusedAcrossFeatures()
    {
        var style = CreateStyle();
        var group = new StyleGroup { Styles = [style] };

        group.Accept(new ZMapStyleVisitor(), CreateFeature("red"));
        Assert.Equal("red", style.Color.Value);

        group.Clean();

        Assert.Null(style.Color.Value);
        group.Accept(new ZMapStyleVisitor(), CreateFeature("blue"));
        Assert.Equal("blue", style.Color.Value);

        group.Clean();

        Assert.Null(style.Color.Value);
    }

    /// <summary>
    /// 验证复用并清理的求值结果与每次克隆的基线一致。
    /// </summary>
    [Fact]
    public void ReuseAndCleanMatchesCloneResults()
    {
        var template = new StyleGroup { Styles = [CreateStyle()] };
        var reusedGroup = template.Clone();
        var baselineValues = new List<string>();
        var reusedValues = new List<string>();

        foreach (var color in new[] { "red", "blue", "green" })
        {
            var baselineGroup = template.Clone();
            baselineGroup.Accept(new ZMapStyleVisitor(), CreateFeature(color));
            baselineValues.Add(((FillStyle)baselineGroup.Styles[0]).Color.Value);

            reusedGroup.Accept(new ZMapStyleVisitor(), CreateFeature(color));
            reusedValues.Add(((FillStyle)reusedGroup.Styles[0]).Color.Value);
            reusedGroup.Clean();
        }

        Assert.Equal(baselineValues, reusedValues);
    }

    /// <summary>
    /// 验证渲染异常后执行清理可以移除已求值状态。
    /// </summary>
    [Fact]
    public void CleanRestoresStateWhenRenderingFails()
    {
        var style = CreateStyle();
        var group = new StyleGroup { Styles = [style] };

        try
        {
            group.Accept(new ZMapStyleVisitor(), CreateFeature("red"));
            throw new InvalidOperationException("模拟渲染失败");
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            group.Clean();
        }

        Assert.Null(style.Color.Value);
    }

    private static FillStyle CreateStyle()
    {
        return new FillStyle
        {
            Color = new CSharpExpressionV2<string>(feature => (string)feature["color"])
        };
    }

    private static Feature CreateFeature(string color)
    {
        return new Feature(Geom, new Dictionary<string, dynamic> { ["color"] = color });
    }
}
