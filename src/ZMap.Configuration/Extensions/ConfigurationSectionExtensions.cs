using System;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using ZMap.Style;

namespace ZMap.Configuration.Extensions;

public static class ConfigurationSectionExtensions
{
    public static StyleValue<T> GetExpression<T>(this JToken section, string name)
    {
        var targetSection = section[name];
        return targetSection switch
        {
            null => null,
            JValue or JArray => StyleValueFactory.FromJson<T>(ToJsonElement(targetSection)),
            _ => throw new ArgumentException(
                "Invalid expression name: " + name + ", value: " + targetSection)
        };
    }

    public static StyleValue<bool?> GetFilterExpression(this JObject section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var token = section["filter"];
        if (token == null || token.Type == JTokenType.Null)
        {
            // 未配置过滤器则默认为 true
            return StyleValueFactory.Constant<bool?>(true);
        }

        if (token is not JValue filterToken)
            throw new ArgumentException($"Invalid filter: {token}");

        if (filterToken.Value is bool value)
        {
            return StyleValueFactory.Constant<bool?>(value);
        }

        var expression = filterToken.Value.ToString();
        if (string.IsNullOrWhiteSpace(expression))
            throw new ArgumentException("A configured filter cannot be empty.");
        return bool.TryParse(expression, out var result)
            ? StyleValueFactory.Constant<bool?>(result)
            : StyleValueFactory.FromScript<bool?>(expression);
    }

    private static JsonElement ToJsonElement(JToken token)
    {
        using var document = JsonDocument.Parse(token.ToString(Newtonsoft.Json.Formatting.None));
        return document.RootElement.Clone();
    }
}