namespace ZMap;

/// <summary>
/// 渲染服务工厂。实现 <see cref="IImageBackendCapabilityProvider"/> 时声明输出格式和符号能力；
/// 未声明的外部实现按兼容模式工作。
/// </summary>
public interface IGraphicsServiceProvider
{
    /// <summary>
    /// 创建渲染服务
    /// </summary>
    /// <param name="width">输出宽度，须大于零。</param>
    /// <param name="height">输出高度，须大于零。</param>
    /// <returns>本次请求独占的图形目标。</returns>
    IGraphicsService Create(int width, int height);

    /// <summary>
    /// 创建带请求视口设置的渲染服务，用于应用透明背景和背景色。
    /// </summary>
    /// <param name="width">输出宽度，须大于零。</param>
    /// <param name="height">输出高度，须大于零。</param>
    /// <param name="viewport">请求视口，包含透明背景和背景色设置。</param>
    /// <returns>本次请求独占的图形目标；默认实现忽略视口并转发到两参数重载。</returns>
    /// <remarks>外部实现可重写此默认实现以支持背景语义；未重写时保持既有行为。</remarks>
    IGraphicsService Create(int width, int height, Viewport viewport) => Create(width, height);
}
