using System.Collections.Generic;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap;
using ZMap.DynamicCompiler;
using ZMap.Infrastructure;
using ZMap.Style;

namespace ZServer.Tests;

public class CSharpExpressionTests
{
    public CSharpExpressionTests()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
    }

    private static readonly Geometry Geom = new Point(1, 1);

    private CSharpExpression<T> Test<T>(string script, T expected, (string Key, dynamic Value) kv = default)
    {
        var exp = CSharpExpression.Create<T>(script);
        var feature = new Feature(Geom,
            kv == default ? null : new Dictionary<string, dynamic> { { kv.Key, kv.Value } });
        Assert.Equal(expected, exp.Evaluate(feature));
        return exp;
    }

    private void Test<T>(string script, T expected, (string Key, dynamic Value) kv, T defaultValue)
    {
        var exp = CSharpExpression.Create<T>(script);
        var feature = new Feature(Geom,
            kv == default ? null : new Dictionary<string, dynamic> { { kv.Key, kv.Value } });
        Assert.Equal(expected, exp.Evaluate(feature, defaultValue));
    }

    [Fact]
    public void BuildInBuild()
    {
        var exp = Test("11", 11);
        var script = $"{exp.FuncName}(feature)";
        var func = CSharpDynamicCompiler.GetOrCreateFuncWithoutCache<int>(script);

        var actual = func.Invoke(new Feature(Geom,
            new Dictionary<string, dynamic> { { "v", 20 } }));
        Assert.Equal(11, actual);
    }

    [Fact]
    public void Int()
    {
        Test("1", 1);
        Test("2", 2);
        Test("default", 0);
        Test("{{ default }}", 0);
        Test("", 23, default, 23);
        Test(null, 23, default, 23);
        Test("{{ feature[\"v\"] }}", 20, ("v", 20));
        Test("{{ feature[\"v\"] + 21 }}", 41, ("v", 20));

        Assert.Equal(StyleEvaluationError.ExpressionFailure,
            Assert.Throws<StyleEvaluationException>(() => { Test("{{ feature[\"v\"] }}", 1); }).Code);
        Assert.Equal(StyleEvaluationError.ExpressionFailure,
            Assert.Throws<StyleEvaluationException>(() => { Test("{{ feature[\"v\"] }}", 1, ("22", 22)); }).Code);
    }

    /// <summary>
    /// 验证表达式求值不会把结果写回表达式对象。
    /// </summary>
    [Fact]
    public void EvaluateDoesNotStoreValue()
    {
        var expression = new CSharpExpression<int>(_ => 42);

        var feature = new Feature(Geom, null);
        Assert.Equal(42, expression.Evaluate(feature));
        Assert.Equal(42, expression.Evaluate(feature, 7));
    }

    /// <summary>
    /// 验证引用类型表达式的结果只由调用方持有。
    /// </summary>
    [Fact]
    public void EvaluateReturnsReferenceValueWithoutStoringIt()
    {
        var expression = new CSharpExpression<float[]>(_ => [1, 2]);

        var result = expression.Evaluate(new Feature(Geom, null));
        Assert.Equal(new[] { 1f, 2f }, result);
    }

    [Fact]
    public void IntNullable()
    {
        Test<int?>("1", 1);
        Test<int?>("2", 2);
        Test<int?>("default", null);
        Test<int?>("{{ default }}", null);
        Test<int?>("null", null);
        Test<int?>("{{ null }}", null);
        Test<int?>("", 23, default, 23);
        Test<int?>(null, 23, default, 23);
        Test<int?>("{{ feature[\"v\"] }}", 20, ("v", 20));
        Test<int?>("{{ feature[\"v\"] }}", null, ("22", 22));
        Test<int?>("{{ feature[\"v\"] + 21 }}", 41, ("v", 20));
        Test<int?>("{{ feature[\"v\"] }}", null, ("22", 22));
        Test<int?>("{{ feature[\"v\"] + 21 }}", null, ("22", 22));
    }

    [Fact]
    public void Float()
    {
        Test("1", 1f);
        Test("2", 2f);
        Test("default", 0f);
        Test("{{ default }}", 0f);
        Test("", 23f, default, 23f);
        Test(null, 23f, default, 23f);
        Test("{{ feature[\"v\"] }}", 20f, ("v", 20f));
        Test("{{ feature[\"v\"] + 21 }}", 41f, ("v", 20f));

        Assert.Equal(StyleEvaluationError.ExpressionFailure,
            Assert.Throws<StyleEvaluationException>(() => { Test("{{ feature[\"v\"] }}", 1f); }).Code);
        Assert.Equal(StyleEvaluationError.ExpressionFailure,
            Assert.Throws<StyleEvaluationException>(() => { Test("{{ feature[\"v\"] }}", 1f, ("22", 22f)); }).Code);
    }

    [Fact]
    public void FloatNullable()
    {
        Test<float?>("1", 1f);
        Test<float?>("2", 2f);
        Test<float?>("default", null);
        Test<float?>("{{ default }}", null);
        Test<float?>("null", null);
        Test<float?>("{{ null }}", null);
        Test<float?>("", 23f, default, 23f);
        Test<float?>(null, 23f, default, 23f);
        Test<float?>("{{ feature[\"v\"] }}", 20f, ("v", 20f));
        Test<float?>("{{ feature[\"v\"] }}", null, ("22", 22f));
        Test<float?>("{{ feature[\"v\"] + 21 }}", 41f, ("v", 20f));
        Test<float?>("{{ feature[\"v\"] }}", null, ("22", 22f));
        Test<float?>("{{ feature[\"v\"] + 21 }}", null, ("22", 22f));
    }

    [Fact]
    public void Double()
    {
        Test("1", 1d);
        Test("2", 2d);
        Test("default", 0d);
        Test("{{ default }}", 0d);
        Test("", 23d, default, 23d);
        Test(null, 23f, default, 23d);
        Test("{{ feature[\"v\"] }}", 20d, ("v", 20d));
        Test("{{ feature[\"v\"] + 21 }}", 41d, ("v", 20d));

        Assert.Equal(StyleEvaluationError.ExpressionFailure,
            Assert.Throws<StyleEvaluationException>(() => { Test("{{ feature[\"v\"] }}", 1d); }).Code);
        Assert.Equal(StyleEvaluationError.ExpressionFailure,
            Assert.Throws<StyleEvaluationException>(() => { Test("{{ feature[\"v\"] }}", 1d, ("22", 22d)); }).Code);
    }

    [Fact]
    public void DoubleNullable()
    {
        var t = typeof(List<string>);

        Test<double?>("1", 1d);
        Test<double?>("2", 2d);
        Test<double?>("default", null);
        Test<double?>("{{ default }}", null);
        Test<double?>("null", null);
        Test<double?>("{{ null }}", null);
        Test<double?>("", 23d, default, 23d);
        Test<double?>(null, 23d, default, 23d);
        Test<double?>("{{ feature[\"v\"] }}", 20d, ("v", 20d));
        Test<double?>("{{ feature[\"v\"] }}", null, ("22", 22d));
        Test<double?>("{{ feature[\"v\"] + 21 }}", 41d, ("v", 20d));
        Test<double?>("{{ feature[\"v\"] }}", null, ("22", 22d));
        Test<double?>("{{ feature[\"v\"] + 21 }}", null, ("22", 22d));

        // 编译为 return (double?)abcd; 执行会出错
        // Test<double?>("abcd", null);
    }


    [Fact]
    public void String()
    {
        Test("1", "1");
        Test("2", "2");
        Test("default", "default");
        Test("null", "null");
        Test<string>("{{ null }}", null);
        Test<string>("{{ default }}", null);
        Test("", "23d", default, "23d");
        Test(null, "23d", default, "23d");
        Test("{{ feature[\"v\"] }}", "20d", ("v", "20d"));
        Test<string>("{{ feature[\"v\"] }}", null, ("22", "22d"));
        Test("{{ feature[\"v\"] + 21 }}", "20d21", ("v", "20d"));
        Test<string>("{{ feature[\"v\"] }}", null, ("22", "22d"));
        Test<string>("{{ feature[\"v\"] + 21 }}", null, ("22", "22d"));
    }
}
