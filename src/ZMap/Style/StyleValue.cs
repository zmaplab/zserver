namespace ZMap.Style;

/// <summary>
/// 样式属性的非泛型基类，供样式表达式组合使用。
/// </summary>
public abstract partial class CSharpExpressionV2
{
    /// <summary>
    /// 动态编译器生成的表达式函数名称。
    /// </summary>
    public string FuncName { get; protected init; }
}

/// <summary>
/// 表示一个可以在请求上下文中求值的样式属性。
/// </summary>
/// <typeparam name="T">样式属性的结果类型。</typeparam>
public abstract class StyleValue<T> : CSharpExpressionV2
{
    /// <summary>
    /// 使用请求上下文计算样式属性。
    /// </summary>
    /// <param name="context">当前请求的表达式上下文。</param>
    /// <param name="defaultValue">结果为空时返回的默认值。</param>
    /// <returns>样式属性的计算结果。</returns>
    public T Evaluate(ExpressionContext context, T defaultValue = default)
    {
        if (!TryEvaluate(context, out var value) || value == null)
        {
            return defaultValue;
        }

        return value;
    }

    /// <summary>
    /// 使用空间要素计算样式属性。
    /// </summary>
    /// <param name="feature">当前空间要素。</param>
    /// <param name="defaultValue">结果为空时返回的默认值。</param>
    /// <returns>样式属性的计算结果。</returns>
    public T Evaluate(Feature feature, T defaultValue = default)
    {
        return Evaluate(new ExpressionContext(feature), defaultValue);
    }

    /// <summary>
    /// 执行具体样式属性的求值。
    /// </summary>
    /// <param name="context">当前请求的表达式上下文。</param>
    /// <returns>原始计算结果。</returns>
    protected abstract bool TryEvaluate(ExpressionContext context, out T value);
}

/// <summary>
/// 表示不需要动态编译的常量样式属性。
/// </summary>
/// <typeparam name="T">样式属性的结果类型。</typeparam>
public sealed class ConstantStyleValue<T> : StyleValue<T>
{
    /// <summary>
    /// 常量值。
    /// </summary>
    public T Value => Copy(_value);
    private readonly T _value;

    /// <summary>
    /// 创建常量样式属性。
    /// </summary>
    /// <param name="value">常量值。</param>
    public ConstantStyleValue(T value)
    {
        _value = Copy(value);
    }

    /// <inheritdoc />
    protected override bool TryEvaluate(ExpressionContext context, out T value)
    {
        value = Copy(_value);
        return true;
    }

    private static T Copy(T value)
    {
        if (value is Array array)
        {
            var elementType = array.GetType().GetElementType();
            if (elementType == null || (!elementType.IsValueType && elementType != typeof(string)))
                throw new NotSupportedException("Mutable reference elements in style constants are not supported.");
            return (T)(object)array.Clone();
        }
        if (value is List<string> list)
            return (T)(object)new List<string>(list);
        if (value != null && value is not string && !value.GetType().IsValueType)
            throw new NotSupportedException($"Mutable style constant type '{value.GetType().FullName}' is not supported.");
        return value;
    }
}

/// <summary>
/// 表示已经编译完成的动态样式属性。
/// </summary>
/// <typeparam name="T">样式属性的结果类型。</typeparam>
public sealed class CompiledStyleValue<T> : StyleValue<T>
{
    private readonly Func<ExpressionContext, T> _evaluator;

    /// <summary>
    /// 创建编译后的样式属性。
    /// </summary>
    /// <param name="evaluator">无状态求值函数。</param>
    /// <param name="funcName">编译器生成的函数名称。</param>
    public CompiledStyleValue(Func<ExpressionContext, T> evaluator, string funcName = null)
    {
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
        FuncName = funcName;
    }

    /// <inheritdoc />
    protected override bool TryEvaluate(ExpressionContext context, out T value)
    {
        ArgumentNullException.ThrowIfNull(context);
        value = _evaluator(context);
        return true;
    }
}
