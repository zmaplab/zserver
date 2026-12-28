using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using ZMap.Style;

namespace ZMap.Engine.Rendering.Styles;

/// <summary>样式规则匹配、符号器可见性检查和诊断异常转换。</summary>
internal static class StyleRuleEvaluator
{
    /// <summary>匹配样式表中的规则。</summary>
    /// <param name="sheet">样式表。</param>
    /// <param name="context">表达式上下文。</param>
    /// <param name="zoom">当前缩放。</param>
    /// <param name="request">原始渲染请求。</param>
    /// <returns>按顺序匹配的规则。</returns>
    public static ImmutableArray<StyleRule> MatchRules(StyleSheet sheet, ExpressionContext context,
        Zoom zoom, RenderRequest request)
    {
        try
        {
            return sheet.MatchRules(context, zoom);
        }
        catch (StyleRuleEvaluationException exception)
        {
            throw new StyleRenderDiagnosticException(request.SnapshotVersion, sheet.Id,
                exception.RuleId, null, "filter", "ExpressionFailure", exception.Error);
        }
    }

    /// <summary>判断符号器过滤条件是否匹配当前要素。</summary>
    /// <param name="symbolizer">符号器。</param>
    /// <param name="context">表达式上下文。</param>
    /// <param name="sheet">样式表。</param>
    /// <param name="rule">所属规则。</param>
    /// <param name="request">原始渲染请求。</param>
    /// <returns>匹配时为 true。</returns>
    public static bool Matches(Symbolizer symbolizer, ExpressionContext context,
        StyleSheet sheet, StyleRule rule, RenderRequest request)
    {
        try
        {
            return symbolizer.Matches(context);
        }
        catch (StyleEvaluationException exception)
        {
            throw new StyleRenderDiagnosticException(request.SnapshotVersion, sheet.Id, rule.Id,
                symbolizer.GetType().Name, "filter", "ExpressionFailure", exception.Code);
        }
    }

    /// <summary>取得规则已初始化的符号器集合。</summary>
    /// <param name="rule">样式规则。</param>
    /// <returns>符号器集合。</returns>
    /// <exception cref="InvalidOperationException">符号器集合未初始化。</exception>
    public static IEnumerable<Symbolizer> GetSymbolizers(StyleRule rule)
    {
        return rule.Symbolizers.IsDefault
            ? throw new InvalidOperationException("Style rule symbolizers are not initialized.")
            : rule.Symbolizers;
    }
}
