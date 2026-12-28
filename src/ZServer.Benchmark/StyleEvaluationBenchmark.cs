using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using NetTopologySuite.Geometries;
using ZMap;
using ZMap.Style;

namespace ZServer.Benchmark;

/// <summary>
    /// 比较每个 Feature 克隆样式与请求内复用样式的运行时开销。
/// </summary>
[MemoryDiagnoser]
public class StyleEvaluationBenchmark
{
    private readonly Geometry _geometry = new Point(1, 1);
    private List<Feature> _features;
    private StyleRule _template;
    private StyleRule _reusedGroup;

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
        _reusedGroup = _template.CloneForRuntime();
    }

    /// <summary>
    /// 每个 Feature 创建完整的样式规则深副本。
    /// </summary>
    /// <returns>用于防止测试结果被优化掉的确定性校验值。</returns>
    [Benchmark(Baseline = true)]
    public int ClonePerFeature()
    {
        var checksum = 0;

        foreach (var feature in _features)
        {
            var group = _template.CloneForRuntime();
            checksum += GetChecksum(group, feature);
        }

        return checksum;
    }

    /// <summary>
    /// 复用请求级样式规则；表达式本身无 Feature 求值状态。
    /// </summary>
    /// <returns>用于防止测试结果被优化掉的确定性校验值。</returns>
    [Benchmark]
    public int ReuseStateless()
    {
        var checksum = 0;

        foreach (var feature in _features)
        {
            checksum += GetChecksum(_reusedGroup, feature);
        }

        return checksum;
    }

    private static StyleRule CreateStyleGroup()
    {
        return new StyleRule
        {
            Symbolizers =
            [
                new FillSymbolizer
                {
                    Opacity = new CSharpExpression<float?>(_ => 1),
                    Pattern = new CSharpExpression<string>(_ => "pattern"),
                    Color = new CSharpExpression<string>(feature => feature["value"].ToString()),
                    Translate = new CSharpExpression<double[]>( _ => [1, 1]),
                    TranslateAnchor = new CSharpExpression<TranslateAnchor?>(_ => TranslateAnchor.Map)
                },
                new LineSymbolizer
                {
                    Opacity = new CSharpExpression<float?>(_ => 1),
                    Pattern = new CSharpExpression<string>(_ => "pattern"),
                    Width = new CSharpExpression<int?>(_ => 2),
                    Color = new CSharpExpression<string>(_ => "#000000"),
                    DashArray = new CSharpExpression<float[]>(_ => [5, 5]),
                    DashOffset = new CSharpExpression<float?>(_ => 0),
                    LineJoin = new CSharpExpression<string>(_ => "Round"),
                    LineCap = new CSharpExpression<string>(_ => "Round"),
                    Translate = new CSharpExpression<double[]>(_ => [1, 1]),
                    TranslateAnchor = new CSharpExpression<TranslateAnchor>(_ => TranslateAnchor.Map),
                    GapWidth = new CSharpExpression<int?>(_ => 10),
                    Offset = new CSharpExpression<int?>(_ => 0),
                    Blur = new CSharpExpression<int?>(_ => 0),
                    Gradient = new CSharpExpression<int?>(_ => 0)
                },
                new TextSymbolizer
                {
                    Label = new CSharpExpression<string>(feature => feature["value"].ToString()),
                    Color = new CSharpExpression<string>(_ => "#000000"),
                    Translate = new CSharpExpression<double[]>(_ => [1, 1]),
                    Opacity = new CSharpExpression<float?>(_ => 1),
                    BackgroundColor = new CSharpExpression<string>(_ => "#FFFFFF"),
                    BackgroundOpacity = new CSharpExpression<float?>(_ => 1),
                    Radius = new CSharpExpression<float?>(_ => 0),
                    RadiusColor = new CSharpExpression<string>(_ => "#000000"),
                    RadiusOpacity = new CSharpExpression<float?>(_ => 1),
                    Font = new CSharpExpression<List<string>>(_ => ["Arial"]),
                    Size = new CSharpExpression<int?>(_ => 12),
                    Weight = new CSharpExpression<string>(_ => "Normal"),
                    Style = new CSharpExpression<string>(_ => "Normal"),
                    Align = new CSharpExpression<string>(_ => "Center"),
                    Rotate = new CSharpExpression<float?>(_ => 0),
                    Transform = new CSharpExpression<TextTransform>(_ => TextTransform.None),
                    Offset = new CSharpExpression<float[]>(_ => [0, 0]),
                    OutlineSize = new CSharpExpression<int?>(_ => 1)
                }
            ]
        };
    }

    private static int GetChecksum(StyleRule group, Feature feature)
    {
        var fill = (FillSymbolizer)group.Symbolizers[0];
        var line = (LineSymbolizer)group.Symbolizers[1];
        var text = (TextSymbolizer)group.Symbolizers[2];

        return (fill.Color?.Evaluate(feature)?.Length ?? 0)
            + (line.Width?.Evaluate(feature) ?? 0)
            + (text.Label?.Evaluate(feature)?.Length ?? 0);
    }
}
