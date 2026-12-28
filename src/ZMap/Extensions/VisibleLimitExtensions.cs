using ZMap.Model;

namespace ZMap.Extensions;

/// <summary>样式可见范围判断扩展。</summary>
public static class VisibleLimitExtensions
{
    /// <summary>根据规则的可选范围判断其是否可见。</summary>
    /// <param name="rule">非空样式规则。</param>
    /// <param name="zoom">非空请求缩放。</param>
    /// <returns>范围未设置或缩放位于半开范围内时返回 true。</returns>
    /// <exception cref="ArgumentNullException">规则或缩放为空。</exception>
    /// <exception cref="InvalidOperationException">范围与缩放单位不一致。</exception>
    public static bool IsVisible(this StyleRule rule, Zoom zoom)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(zoom);
        return IsStyleVisible(rule.VisibleLimit, zoom);
    }

    /// <summary>根据符号器的可选范围判断其是否可见。</summary>
    /// <param name="symbolizer">非空符号器。</param>
    /// <param name="zoom">非空请求缩放。</param>
    /// <returns>范围未设置或缩放位于半开范围内时返回 true。</returns>
    /// <exception cref="ArgumentNullException">符号器或缩放为空。</exception>
    /// <exception cref="InvalidOperationException">范围与缩放单位不一致。</exception>
    public static bool IsVisible(this Symbolizer symbolizer, Zoom zoom)
    {
        ArgumentNullException.ThrowIfNull(symbolizer);
        ArgumentNullException.ThrowIfNull(zoom);
        return IsStyleVisible(symbolizer.VisibleLimit, zoom);
    }

    private static bool IsStyleVisible(VisibleLimit? limit, Zoom zoom)
    {
        if (!limit.HasValue || (!limit.Value.MinValue.HasValue && !limit.Value.MaxValue.HasValue))
            return true;
        if ((int)limit.Value.Units != (int)zoom.Units)
            throw new InvalidOperationException("The style visible limit units do not match the request zoom units.");
        return limit.Value.IsVisible(zoom.Value);
    }

}
