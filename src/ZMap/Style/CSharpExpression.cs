namespace ZMap.Style;

/// <summary>
/// 兼容旧 SLD 表达式构建代码的 C# 表达式入口。
/// </summary>
public abstract partial class CSharpExpression
{
    private static readonly Regex TemplateRegex = new(@"^\s*\{\{(?<body>.*)\}\}\s*$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>
    /// 编译旧格式的 C# 表达式。
    /// </summary>
    /// <typeparam name="T">表达式结果类型。</typeparam>
    /// <param name="script">表达式或模板字符串。</param>
    /// <returns>兼容旧调用方的编译样式属性。</returns>
    public static CSharpExpression<T> Create<T>(string script)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return new CSharpExpression<T>(null);
        }

        var body = TemplateRegex.Match(script) is { Success: true } match
            ? match.Groups["body"].Value.Trim()
            : CreateLegacyLiteralBody<T>(script);
        var compiled = CSharpExpressionCompiler.CompileFeature<T>(body);
        return CSharpExpression<T>.FromCompiled(compiled.Evaluator, compiled.FuncName);
    }

    private static string CreateLegacyLiteralBody<T>(string script)
    {
        var type = typeof(T);
        if (type == typeof(string))
        {
            return $"\"{script.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
        }

        if (type.IsEnum)
        {
            if (!Enum.TryParse(type, script, out var value) || !Enum.IsDefined(type, value))
                throw new ArgumentException("The style enum value is invalid.", nameof(script));
            return $"{type.FullName}.{Enum.GetName(type, value)}";
        }

        return script;
    }
}

/// <summary>
/// 兼容旧代码的编译样式属性类型。新代码应使用 StyleValue&lt;T&gt;。
/// </summary>
/// <typeparam name="T">表达式结果类型。</typeparam>
public sealed class CSharpExpression<T> : StyleValue<T>
{
    private readonly Func<ExpressionContext, T> _evaluator;

    /// <summary>
    /// 创建接收 Feature 的兼容表达式。
    /// </summary>
    /// <param name="evaluator">无状态求值函数。</param>
    public CSharpExpression(Func<Feature, T> evaluator)
    {
        _evaluator = evaluator == null
            ? null
            : context => evaluator(context?.Feature);
        FuncName = evaluator == null
            ? null
            : $"{evaluator.Method.ReflectedType?.FullName}.{evaluator.Method.Name}";
    }

    private CSharpExpression(Func<ExpressionContext, T> evaluator, string funcName)
    {
        _evaluator = evaluator;
        FuncName = funcName;
    }

    internal static CSharpExpression<T> FromCompiled(
        Func<ExpressionContext, T> evaluator, string funcName)
    {
        return new CSharpExpression<T>(evaluator, funcName);
    }

    /// <inheritdoc />
    protected override bool TryEvaluate(ExpressionContext context, out T value)
    {
        if (_evaluator == null || context == null)
        {
            value = default;
            return false;
        }

        value = _evaluator(context);
        return true;
    }
}
