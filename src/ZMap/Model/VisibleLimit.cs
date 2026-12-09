namespace ZMap.Model;

/// <summary>
/// 可见范围使用的计量单位。
/// </summary>
public enum VisibleLimitUnits
{
    /// <summary>按比例尺分母计量。</summary>
    Scale = 0,

    /// <summary>按瓦片矩阵级别计量。</summary>
    Matrix = 1
}

/// <summary>
/// 不可变的可见范围值，使用半开区间判断当前比例尺或层级是否可见。
/// </summary>
/// <param name="Units">计量单位。</param>
/// <param name="MinValue">包含下界；为 null 表示负无穷。</param>
/// <param name="MaxValue">排除上界；为 null 表示正无穷。</param>
/// <remarks>
/// 可见区间为 <c>[MinValue, MaxValue)</c>。构造本身不校验边界，
/// 配置加载后必须调用 <see cref="ModelValidation.ValidateVisibleLimit"/>，
/// 以便错误包含配置路径。
/// </remarks>
public readonly record struct VisibleLimit(VisibleLimitUnits Units, double? MinValue, double? MaxValue)
{
    /// <summary>
    /// 判断给定值是否落在当前可见区间内。
    /// </summary>
    /// <param name="current">当前比例尺分母或矩阵级别；非有限值一律视为不可见。</param>
    /// <returns>值位于半开区间 <c>[MinValue, MaxValue)</c> 时返回 true。</returns>
    public bool IsVisible(double current)
    {
        if (!double.IsFinite(current))
        {
            return false;
        }

        var min = MinValue ?? double.NegativeInfinity;
        var max = MaxValue ?? double.PositiveInfinity;
        return current >= min && current < max;
    }

    /// <summary>
    /// 创建无上下界的可见范围。
    /// </summary>
    /// <param name="units">计量单位。</param>
    /// <returns>上下界均为 null 的可见范围。</returns>
    public static VisibleLimit Unbounded(VisibleLimitUnits units)
    {
        return new VisibleLimit(units, null, null);
    }
}
