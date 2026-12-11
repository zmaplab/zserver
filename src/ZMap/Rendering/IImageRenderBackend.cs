using System.Threading;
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
