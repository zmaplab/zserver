namespace ZMap.Style;

public abstract class Style : IVisibleLimit
{
    /// <summary>
    /// 过滤表达式， 解析成一个 Func<Feature, bool> 方法
    /// 只有满足条件才会渲染
    /// </summary>
    public StyleValue<bool?> Filter { get; set; }

    /// <summary>
    /// 最小显示范围
    /// </summary>
    public double MinZoom { get; set; }

    /// <summary>
    /// 最大显示范围
    /// </summary>
    public double MaxZoom { get; set; }

    /// <summary>
    /// 显示范围单位: 缩放级别、比例尺
    /// </summary>
    public ZoomUnits ZoomUnit { get; set; }

    /// <summary>
    /// 判断当前 Feature 是否满足样式过滤条件。
    /// </summary>
    /// <param name="feature">待判断的 Feature。</param>
    /// <returns>过滤条件未配置或结果不是 false 时返回 true。</returns>
    public bool Matches(ExpressionContext context)
    {
        return Filter?.Evaluate(context) != false;
    }

    /// <summary>
    /// 使用 Feature 判断样式是否匹配。
    /// </summary>
    /// <param name="feature">待判断的空间要素。</param>
    /// <returns>样式过滤条件是否匹配。</returns>
    public bool Matches(Feature feature)
    {
        return Matches(new ExpressionContext(feature));
    }

    public abstract Style Clone();

    // protected T GetOrDefault<T>(Func<Feature, T> func, Feature feature, T defaultValue = default)
    // {
    //     if (func == null)
    //     {
    //         return defaultValue;
    //     }
    //
    //     return func.Invoke(feature) ?? defaultValue;
    // }
}
