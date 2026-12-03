using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using NetTopologySuite.Geometries;
using ZMap;
using ZMap.Style;

namespace ZServer.Benchmark;

/// <summary>
/// 比较每个 Feature 深克隆样式与请求内复用样式并清理求值状态的运行时开销。
/// </summary>
[MemoryDiagnoser]
public class StyleEvaluationBenchmark
{
    private readonly Geometry _geometry = new Point(1, 1);
    private readonly IZMapStyleVisitor _visitor = new ZMapStyleVisitor();
    private List<Feature> _features;
    private StyleGroup _template;
    private StyleGroup _reusedGroup;

    /// <summary>
    /// 单次渲染请求中的 Feature 数量。
    /// </summary>
    [Params(1, 100, 1000)]
    public int FeatureCount { get; set; }

    /// <summary>
    /// 初始化固定样式和 Feature，避免把配置解析、动态编译和输入创建计入测量结果。
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        _features = new List<Feature>(FeatureCount);
        for (var i = 0; i < FeatureCount; i++)
        {
            _features.Add(new Feature(
                _geometry,
                new Dictionary<string, dynamic> { ["value"] = i }));
        }

        _template = CreateStyleGroup();
        _reusedGroup = _template.Clone();
    }

    /// <summary>
    /// 当前实现：每个 Feature 创建完整的 StyleGroup 深副本。
    /// </summary>
    /// <returns>用于防止测试结果被优化掉的确定性校验值。</returns>
    [Benchmark(Baseline = true)]
    public int ClonePerFeature()
    {
        var checksum = 0;

        foreach (var feature in _features)
        {
            var group = _template.Clone();
            group.Accept(_visitor, feature);
            checksum += GetChecksum(group);
        }

        return checksum;
    }

    /// <summary>
    /// 优化实现：复用请求级 StyleGroup，并在每个 Feature 完成后清理表达式状态。
    /// </summary>
    /// <returns>用于防止测试结果被优化掉的确定性校验值。</returns>
    [Benchmark]
    public int ReuseAndClean()
    {
        var checksum = 0;

        foreach (var feature in _features)
        {
            try
            {
                _reusedGroup.Accept(_visitor, feature);
                checksum += GetChecksum(_reusedGroup);
            }
            finally
            {
                _reusedGroup.Clean();
            }
        }

        return checksum;
    }

    private static StyleGroup CreateStyleGroup()
    {
        return new StyleGroup
        {
            Styles =
            [
                new FillStyle
                {
                    Opacity = new CSharpExpressionV2<float?>(_ => 1),
                    Pattern = new CSharpExpressionV2<string>(_ => "pattern"),
                    Color = new CSharpExpressionV2<string>(feature => feature["value"].ToString()),
                    Translate = new CSharpExpressionV2<double[]>( _ => [1, 1]),
                    TranslateAnchor = new CSharpExpressionV2<TranslateAnchor?>(_ => TranslateAnchor.Map)
                },
                new LineStyle
                {
                    Opacity = new CSharpExpressionV2<float?>(_ => 1),
                    Pattern = new CSharpExpressionV2<string>(_ => "pattern"),
                    Width = new CSharpExpressionV2<int?>(_ => 2),
                    Color = new CSharpExpressionV2<string>(_ => "#000000"),
                    DashArray = new CSharpExpressionV2<float[]>(_ => [5, 5]),
                    DashOffset = new CSharpExpressionV2<float?>(_ => 0),
                    LineJoin = new CSharpExpressionV2<string>(_ => "Round"),
                    LineCap = new CSharpExpressionV2<string>(_ => "Round"),
                    Translate = new CSharpExpressionV2<double[]>(_ => [1, 1]),
                    TranslateAnchor = new CSharpExpressionV2<TranslateAnchor>(_ => TranslateAnchor.Map),
                    GapWidth = new CSharpExpressionV2<int?>(_ => 10),
                    Offset = new CSharpExpressionV2<int?>(_ => 0),
                    Blur = new CSharpExpressionV2<int?>(_ => 0),
                    Gradient = new CSharpExpressionV2<int?>(_ => 0)
                },
                new TextStyle
                {
                    Label = new CSharpExpressionV2<string>(feature => feature["value"].ToString()),
                    Color = new CSharpExpressionV2<string>(_ => "#000000"),
                    Translate = new CSharpExpressionV2<double[]>(_ => [1, 1]),
                    Opacity = new CSharpExpressionV2<float?>(_ => 1),
                    BackgroundColor = new CSharpExpressionV2<string>(_ => "#FFFFFF"),
                    BackgroundOpacity = new CSharpExpressionV2<float?>(_ => 1),
                    Radius = new CSharpExpressionV2<float?>(_ => 0),
                    RadiusColor = new CSharpExpressionV2<string>(_ => "#000000"),
                    RadiusOpacity = new CSharpExpressionV2<float?>(_ => 1),
                    Font = new CSharpExpressionV2<List<string>>(_ => ["Arial"]),
                    Size = new CSharpExpressionV2<int?>(_ => 12),
                    Weight = new CSharpExpressionV2<string>(_ => "Normal"),
                    Style = new CSharpExpressionV2<string>(_ => "Normal"),
                    Align = new CSharpExpressionV2<string>(_ => "Center"),
                    Rotate = new CSharpExpressionV2<float?>(_ => 0),
                    Transform = new CSharpExpressionV2<TextTransform>(_ => TextTransform.None),
                    Offset = new CSharpExpressionV2<float[]>(_ => [0, 0]),
                    OutlineSize = new CSharpExpressionV2<int?>(_ => 1)
                }
            ]
        };
    }

    private static int GetChecksum(StyleGroup group)
    {
        var fill = (FillStyle)group.Styles[0];
        var line = (LineStyle)group.Styles[1];
        var text = (TextStyle)group.Styles[2];

        return (fill.Color.Value?.Length ?? 0)
            + (line.Width.Value ?? 0)
            + (text.Label.Value?.Length ?? 0);
    }
}
