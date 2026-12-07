using System.Collections.Generic;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using ZMap;
using ZMap.DynamicCompiler;
using ZMap.Infrastructure;
using ZMap.Style;
using Xunit;

namespace ZServer.Tests;

/// <summary>
/// 验证样式值的常量、动态表达式、上下文和编译缓存行为。
/// </summary>
public class StyleValueTests
{
    static StyleValueTests()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
    }

    [Fact]
    public void JsonLiteralCreatesConstantWithoutCompilation()
    {
        var value = StyleValueFactory.FromToken<string>(new JValue("#3ed53e"));

        Assert.IsType<ConstantStyleValue<string>>(value);
        Assert.Equal("#3ed53e", value.Evaluate(new ExpressionContext()));
    }

    [Fact]
    public void TemplateCreatesCompiledValueAndReadsFeature()
    {
        var value = StyleValueFactory.FromToken<int>(
            new JValue("""{{ feature["population"] }}"""));
        var feature = new Feature(
            new Point(0, 0),
            new Dictionary<string, dynamic> { ["population"] = 42 });

        Assert.IsType<CompiledStyleValue<int>>(value);
        Assert.Equal(42, value.Evaluate(new ExpressionContext(feature)));
    }

    [Fact]
    public void ExpressionContextExposesZoom()
    {
        const string script = "(int)(context.Zoom ?? 0)";
        var direct = CSharpDynamicCompiler.GetOrCreateContextFuncWithoutCache<int>(script);
        Assert.Equal(12, direct(new ExpressionContext(zoom: 12)));

        var value = StyleValueFactory.FromScript<int>(script);
        Assert.Equal(12, value.Evaluate(new ExpressionContext(zoom: 12)));
    }

    [Fact]
    public void CompilerReusesCachedContextDelegate()
    {
        const string script = "(int)(context.Zoom ?? 0)";

        var first = CSharpExpressionCompiler.Compile<int>(script);
        var second = CSharpExpressionCompiler.Compile<int>(script);

        Assert.Same(first, second);
    }

    [Fact]
    public void MissingExpressionUsesCallerDefault()
    {
        var value = StyleValueFactory.FromScript<int>(null);

        Assert.Equal(23, value.Evaluate(new ExpressionContext(), 23));
    }
}
