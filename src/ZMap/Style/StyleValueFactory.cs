using System.Text.Json.Serialization;

namespace ZMap.Style;

/// <summary>
/// 创建常量和动态样式属性。
/// </summary>
public static class StyleValueFactory
{
    private static readonly Regex TemplateRegex = new(@"^\s*\{\{(?<body>.*)\}\}\s*$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>
    /// 创建常量样式属性。
    /// </summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="value">常量值。</param>
    /// <returns>常量样式属性。</returns>
    public static StyleValue<T> Constant<T>(T value)
    {
        return new ConstantStyleValue<T>(value);
    }

    /// <summary>
    /// 编译 C# 样式表达式。
    /// </summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="script">C# 表达式正文。</param>
    /// <returns>编译后的样式属性。</returns>
    public static StyleValue<T> FromScript<T>(string script)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return new CSharpExpression<T>(null);
        }

        var body = UnwrapTemplate(script);
        if (string.IsNullOrWhiteSpace(body))
            throw new ArgumentException("Style expression template must not be empty.", nameof(script));
        var compiled = CSharpExpressionCompiler.Compile<T>(body);
        return new CompiledStyleValue<T>(compiled);
    }

    /// <summary>
    /// 从 Feature 求值函数创建动态样式属性。
    /// </summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="evaluator">接收空间要素的求值函数。</param>
    /// <returns>编译后的样式属性。</returns>
    public static StyleValue<T> FromFeatureEvaluator<T>(Func<Feature, T> evaluator)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        return new CompiledStyleValue<T>(context => evaluator(context.Feature));
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// 从 System.Text.Json 元素创建样式属性。普通 JSON 值作为常量，双大括号包裹的字符串作为 C# 表达式。
    /// </summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="element">配置 JSON 元素。</param>
    /// <returns>样式属性；元素未定义时返回 null。</returns>
    public static StyleValue<T> FromJson<T>(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return Constant<T>(default);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString();
            if (IsTemplate(text))
            {
                return FromScript<T>(text);
            }
        }

        return Constant(element.Deserialize<T>(JsonOptions));
    }

    /// <summary>
    /// 判断字符串是否使用动态表达式模板。
    /// </summary>
    /// <param name="value">待判断的字符串。</param>
    /// <returns>使用双大括号模板时返回 true。</returns>
    public static bool IsTemplate(string value)
    {
        return !string.IsNullOrWhiteSpace(value) && TemplateRegex.IsMatch(value);
    }

    private static string UnwrapTemplate(string script)
    {
        var match = TemplateRegex.Match(script);
        return match.Success ? match.Groups["body"].Value.Trim() : script;
    }
}
