using System.Collections.Generic;
using System.Text.Json;
using NetTopologySuite.Geometries;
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
    /// <summary>表达式错误分类保留语义，但不向调用方泄露异常内容。</summary>
    [Fact]
    public void ExpressionErrorsAreClassifiedAndSanitized()
    {
        var value = new CompiledStyleValue<string>(_ =>
            throw new KeyNotFoundException("secret attribute"));
        var error = Assert.Throws<StyleEvaluationException>(() => value.Evaluate(new ExpressionContext()));
        Assert.Equal(StyleEvaluationError.MissingAttribute, error.Code);
        Assert.DoesNotContain("secret", error.ToString());
        Assert.Null(error.InnerException);
    }

    /// <summary>取消请求时不得将取消异常转成样式求值错误。</summary>
    [Fact]
    public void ExpressionCancellationIsPreserved()
    {
        var value = new CompiledStyleValue<string>(_ => throw new System.OperationCanceledException());
        Assert.Throws<System.OperationCanceledException>(() => value.Evaluate(new ExpressionContext()));
    }

    /// <summary>旧格式枚举常量非法时不得静默退回默认值。</summary>
    [Theory]
    [InlineData("unrecognized")]
    [InlineData("999")]
    public void LegacyEnumLiteralRejectsInvalidValues(string value)
    {
        Assert.Throws<System.ArgumentException>(() => CSharpExpression.Create<TextTransform>(value));
    }

    /// <summary>动态求值返回的集合不得与表达式持有的集合共享。</summary>
    [Fact]
    public void DynamicCollectionsAreCopied()
    {
        var source = new float[] { 1, 2 };
        var value = new CompiledStyleValue<float[]>(_ => source);
        var first = value.Evaluate(new ExpressionContext());
        first[0] = 99;
        Assert.Equal(1, value.Evaluate(new ExpressionContext())[0]);
        Assert.Equal(1, source[0]);
    }

    static StyleValueTests()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
    }

    [Fact]
    public void JsonLiteralCreatesConstantWithoutCompilation()
    {
        var value = StyleValueFactory.FromJson<string>(JsonSerializer.SerializeToElement("#3ed53e"));

        Assert.IsType<ConstantStyleValue<string>>(value);
        Assert.Equal("#3ed53e", value.Evaluate(new ExpressionContext()));
    }

    [Fact]
    public void TemplateCreatesCompiledValueAndReadsFeature()
    {
        var value = StyleValueFactory.FromJson<int>(
            JsonSerializer.SerializeToElement("{{ feature[\"population\"] }}"));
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
