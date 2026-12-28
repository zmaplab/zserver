namespace ZMap.Ogc.Wms;

/// <summary>WMS 协议版本边界处理。</summary>
public static class WmsVersion
{
    /// <summary>WMS 1.1.1。</summary>
    public const string V111 = "1.1.1";

    /// <summary>WMS 1.3.0。</summary>
    public const string V130 = "1.3.0";

    /// <summary>规范化并验证 WMS 版本。</summary>
    /// <param name="version">请求版本；为空时使用 1.1.1。</param>
    /// <param name="normalized">规范化后的版本。</param>
    /// <returns>版本受支持时为 true。</returns>
    public static bool TryNormalize(string version, out string normalized)
    {
        normalized = string.IsNullOrWhiteSpace(version) ? V111 : version.Trim();
        if (string.Equals(normalized, V111, StringComparison.Ordinal) ||
            string.Equals(normalized, V130, StringComparison.Ordinal))
        {
            return true;
        }

        normalized = null;
        return false;
    }

    /// <summary>判断版本是否使用 WMS 1.3.0 的轴顺序和参数名。</summary>
    /// <param name="version">已规范化或原始版本。</param>
    /// <returns>为 1.3.0 时返回 true。</returns>
    public static bool Is130(string version) =>
        string.Equals(version?.Trim(), V130, StringComparison.Ordinal);
}
