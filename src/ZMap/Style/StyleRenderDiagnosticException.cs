namespace ZMap.Style;

/// <summary>
/// 样式绘制阶段的安全诊断异常。
/// </summary>
/// <remarks>
/// 只保存稳定的定位字段和错误类别，不保存脚本、要素属性、文件路径或原始异常消息。
/// </remarks>
public sealed class StyleRenderDiagnosticException : Exception
{
    /// <summary>创建样式绘制诊断异常。</summary>
    /// <param name="snapshotVersion">请求使用的快照版本。</param>
    /// <param name="styleSheetId">样式表标识。</param>
    /// <param name="ruleId">规则标识。</param>
    /// <param name="symbolizerType">符号器类型名称。</param>
    /// <param name="property">失败属性名称。</param>
    /// <param name="category">稳定错误类别。</param>
    /// <param name="evaluationError">表达式求值类别；非表达式错误时为空。</param>
    public StyleRenderDiagnosticException(long snapshotVersion, string styleSheetId, string ruleId,
        string symbolizerType, string property, string category,
        StyleEvaluationError? evaluationError = null)
        : base("Style rendering failed.")
    {
        SnapshotVersion = snapshotVersion;
        StyleSheetId = styleSheetId;
        RuleId = ruleId;
        SymbolizerType = symbolizerType;
        Property = property;
        Category = category;
        EvaluationError = evaluationError;
    }

    /// <summary>快照版本。</summary>
    public long SnapshotVersion { get; }

    /// <summary>样式表标识。</summary>
    public string StyleSheetId { get; }

    /// <summary>规则标识。</summary>
    public string RuleId { get; }

    /// <summary>符号器类型名称。</summary>
    public string SymbolizerType { get; }

    /// <summary>失败属性名称。</summary>
    public string Property { get; }

    /// <summary>稳定错误类别。</summary>
    public string Category { get; }

    /// <summary>表达式求值错误类别。</summary>
    public StyleEvaluationError? EvaluationError { get; }
}
