namespace ZMap.Style;

/// <summary>规则过滤表达式失败时携带安全规则定位信息的内部异常。</summary>
public sealed class StyleRuleEvaluationException : Exception
{
    /// <summary>创建规则过滤求值异常。</summary>
    /// <param name="ruleId">规则标识。</param>
    /// <param name="error">表达式错误类别。</param>
    public StyleRuleEvaluationException(string ruleId, StyleEvaluationError error)
        : base("Style rule evaluation failed.")
    {
        RuleId = ruleId;
        Error = error;
    }

    /// <summary>规则标识。</summary>
    public string RuleId { get; }

    /// <summary>表达式错误类别。</summary>
    public StyleEvaluationError Error { get; }
}
