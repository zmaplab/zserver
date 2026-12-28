namespace ZMap.Style;

/// <summary>
/// 样式配置阶段使用的颜色文本校验，不依赖具体图片后端。
/// </summary>
public static class StyleColorValidator
{
    private static readonly Regex HexColor = new(@"^#([0-9a-fA-F]{3}|[0-9a-fA-F]{4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.Compiled);
    private static readonly HashSet<string> NamedColors = new(StringComparer.OrdinalIgnoreCase)
    {
        "black", "white", "red", "green", "blue", "yellow", "cyan", "magenta", "gray", "grey",
        "orange", "purple", "brown", "pink", "lime", "navy", "teal", "olive", "maroon", "silver",
        "transparent"
    };

    /// <summary>判断颜色字符串是否为受支持的十六进制或常用名称颜色。</summary>
    /// <param name="value">待校验的颜色文本。</param>
    /// <returns>格式有效时返回 true。</returns>
    public static bool IsValid(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        return HexColor.IsMatch(text) || NamedColors.Contains(text);
    }
}
