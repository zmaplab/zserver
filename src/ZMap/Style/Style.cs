namespace ZMap.Style;

/// <summary>
/// 旧版符号类型的迁移适配基类；新代码应使用 <see cref="Symbolizer"/>。
/// </summary>
[Obsolete("Use Symbolizer and its concrete V2 types.")]
public abstract class Style : Symbolizer
{
    /// <summary>
    /// 过滤表达式， 解析成一个 Func<Feature, bool> 方法
    /// 只有满足条件才会渲染
    /// </summary>
    /// <summary>
    /// 判断当前 Feature 是否满足样式过滤条件。
    /// </summary>
    /// <param name="feature">待判断的 Feature。</param>
    /// <returns>过滤条件未配置或结果不是 false 时返回 true。</returns>
    /// <summary>创建旧版样式副本。</summary>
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
