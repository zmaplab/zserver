using ZMap.Model;

namespace ZMap.Rendering;

/// <summary>创建一次渲染目标所需的后端无关描述。</summary>
public sealed record RenderTargetDescriptor(
    int Width,
    int Height,
    ModelExtent Extent,
    int Srid,
    string Format,
    bool Transparent,
    string BackgroundColor,
    double PixelRatio);
