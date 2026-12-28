namespace ZMap.Style;

/// <summary>样式表达式求值失败时可安全记录或返回的错误类别。</summary>
public enum StyleEvaluationError
{
    /// <summary>表达式引用的属性不存在。</summary>
    MissingAttribute,
    /// <summary>表达式值无法转换为所需类型。</summary>
    TypeMismatch,
    /// <summary>表达式值的格式或数值无效。</summary>
    InvalidValue,
    /// <summary>表达式执行失败，未公开内部异常内容。</summary>
    ExpressionFailure
}

/// <summary>样式表达式的安全求值异常，不包含原始脚本或要素值。</summary>
public sealed class StyleEvaluationException : Exception
{
    /// <summary>创建带稳定错误类别的样式求值异常。</summary>
    /// <param name="code">调用方可用于分类的错误类别。</param>
    public StyleEvaluationException(StyleEvaluationError code)
        : base("Style expression evaluation failed.")
    {
        Code = code;
    }

    /// <summary>求值失败的稳定类别。</summary>
    public StyleEvaluationError Code { get; }
}
