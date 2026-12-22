using System.Threading;
using ProjNet.CoordinateSystems;
using ZMap.Style;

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

    /// <summary>创建请求独占的渲染目标。</summary>
    IRenderTarget CreateTarget(RenderTargetDescriptor descriptor);
}

/// <summary>支持按像素将源栅格重投影到当前输出视口的渲染目标。</summary>
public interface IProjectedRasterTarget
{
    /// <summary>将源范围内的影像按输出像素中心反向映射并绘制。</summary>
    /// <param name="sourceExtent">影像在源坐标系中的范围，不得为空。</param>
    /// <param name="sourceCrs">影像的源坐标系，不得为空。</param>
    /// <param name="targetCrs">输出视口的坐标系，不得为空。</param>
    /// <param name="image">源影像。</param>
    /// <param name="symbolizer">栅格符号及其透明度。</param>
    /// <param name="context">样式表达式上下文。</param>
    /// <param name="cancellationToken">渲染取消信号。</param>
    /// <exception cref="ArgumentException">影像或坐标范围无效。</exception>
    /// <exception cref="OperationCanceledException">渲染被取消。</exception>
    void DrawProjectedRaster(Envelope sourceExtent, CoordinateSystem sourceCrs, CoordinateSystem targetCrs,
        ImageData image, RasterSymbolizer symbolizer, ExpressionContext context, CancellationToken cancellationToken);
}

/// <summary>请求独占的绘制与编码目标。</summary>
public interface IRenderTarget : IDisposable
{
    /// <summary>绘制矢量几何与符号器。</summary>
    void Draw(Geometry geometry, Symbolizer symbolizer, ExpressionContext context, CancellationToken cancellationToken);

    /// <summary>绘制栅格影像。</summary>
    void DrawRaster(Envelope extent, Envelope geometry, ImageData image, RasterSymbolizer symbolizer,
        ExpressionContext context, CancellationToken cancellationToken);

    /// <summary>编码输出图片。</summary>
    /// <returns>独立于目标生命周期的输出流；调用方拥有其所有权。</returns>
    Stream Encode(string format, bool bordered, CancellationToken cancellationToken);
}
