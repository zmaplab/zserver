namespace ZMap.Style;

/// <summary>
/// 提供一次样式表达式求值所需的请求级上下文。
/// </summary>
public sealed class ExpressionContext
{
    /// <summary>
    /// 当前参与求值的空间要素。
    /// </summary>
    public Feature Feature { get; }

    /// <summary>
    /// 当前地图缩放级别。
    /// </summary>
    public double? Zoom { get; }

    /// <summary>
    /// 当前地图比例尺。
    /// </summary>
    public double? Scale { get; }

    /// <summary>
    /// 创建表达式求值上下文。
    /// </summary>
    /// <param name="feature">当前空间要素。</param>
    /// <param name="zoom">当前地图缩放级别。</param>
    /// <param name="scale">当前地图比例尺。</param>
    public ExpressionContext(Feature feature = null, double? zoom = null, double? scale = null)
    {
        Feature = feature;
        Zoom = zoom;
        Scale = scale;
    }
}
