using System.Threading;

namespace ZMap.Rendering;

/// <summary>图片渲染后端契约，不暴露具体画布或编码器类型。</summary>
public interface IImageRenderBackend
{
    /// <summary>稳定后端标识。</summary>
    string Id { get; }

    /// <summary>后端输出能力。</summary>
    ImageBackendCapabilities Capabilities { get; }

    /// <summary>判断格式与透明组合是否可编码。</summary>
    bool CanEncode(string format, bool transparent);

    /// <summary>判断后端是否支持指定的具体符号器类型。</summary>
    /// <param name="symbolizer">待检查的非空符号器。</param>
    /// <returns>后端明确支持该类型时为 true；未声明能力的后端默认拒绝。</returns>
    bool SupportsSymbolizer(Symbolizer symbolizer) => false;

    /// <summary>验证静态符号属性与后端效果能力。</summary>
    /// <param name="symbolizer">待验证的符号器。</param>
    /// <param name="resourcePolicy">允许的本地资源访问策略。</param>
    /// <param name="reason">安全的失败原因；成功时为空。</param>
    /// <returns>后端可以发布该符号器时为 true。</returns>
    bool ValidateSymbolizer(Symbolizer symbolizer, SourceFilePolicy resourcePolicy, out string reason)
    {
        reason = "The backend does not declare static symbolizer validation.";
        return false;
    }

    /// <summary>创建请求独占的渲染目标。</summary>
    IRenderTarget CreateTarget(RenderTargetDescriptor descriptor);
}

/// <summary>标记支持按输出像素将源栅格重投影到当前视口的已求值渲染目标。</summary>
public interface IProjectedRasterTarget : IEvaluatedRenderTarget
{
}

/// <summary>接收已求值、后端无关绘制参数的目标契约；样式表达式、可见性和几何适用性均由引擎完成。</summary>
public interface IEvaluatedRenderTarget
{
    /// <summary>提交已求值的矢量绘制动作。</summary>
    /// <param name="geometry">已完成视口坐标转换的几何。</param>
    /// <param name="symbolizer">已求值的矢量符号参数。</param>
    /// <param name="cancellationToken">渲染取消信号。</param>
    void Draw(Geometry geometry, EvaluatedSymbolizer symbolizer, CancellationToken cancellationToken);

    /// <summary>提交已求值的栅格绘制动作。</summary>
    /// <param name="extent">输出视口范围。</param>
    /// <param name="geometry">影像在输出坐标系中的范围。</param>
    /// <param name="image">源影像。</param>
    /// <param name="symbolizer">已求值的栅格参数。</param>
    /// <param name="cancellationToken">渲染取消信号。</param>
    void DrawRaster(Envelope extent, Envelope geometry, ImageData image,
        EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken);

    /// <summary>提交已求值的重投影栅格绘制动作。</summary>
    /// <param name="sourceExtent">影像在源坐标系中的范围。</param>
    /// <param name="sourceCrs">影像的源坐标系。</param>
    /// <param name="targetCrs">输出视口坐标系。</param>
    /// <param name="image">源影像。</param>
    /// <param name="symbolizer">已求值的栅格参数。</param>
    /// <param name="cancellationToken">渲染取消信号。</param>
    void DrawProjectedRaster(Envelope sourceExtent, CoordinateSystem sourceCrs,
        CoordinateSystem targetCrs, ImageData image, EvaluatedRasterSymbolizer symbolizer,
        CancellationToken cancellationToken);
}

/// <summary>请求独占的绘制与编码目标；渲染目标只消费引擎已求值参数，不执行样式表达式。</summary>
public interface IRenderTarget : IEvaluatedRenderTarget, IDisposable
{
    /// <summary>编码输出图片。</summary>
    /// <returns>
    /// 独立于目标生命周期的可读输出流，调用方拥有其所有权。
    /// 流可以是不可定位的；调用方只能在 <see cref="Stream.CanSeek"/> 为 true 时访问
    /// <see cref="Stream.Length"/> 或 <see cref="Stream.Position"/>。
    /// </returns>
    Stream Encode(string format, bool bordered, CancellationToken cancellationToken);
}
