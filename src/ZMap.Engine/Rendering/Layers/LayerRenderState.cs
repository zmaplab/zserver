using System.Threading;
using NetTopologySuite.Geometries;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Runtime;
using ZMap.Style;

namespace ZMap.Engine.Rendering.Layers;

/// <summary>单个图层渲染所需的共享请求状态。</summary>
internal readonly record struct LayerRenderState(
    RuntimeLayerSelection Selection,
    RenderContext Context,
    Zoom Zoom,
    Envelope SourceViewport,
    SourceInfo SourceInfo)
{
    public RenderRequest Request => Context.Request;

    public RuntimeLayer Layer => Selection.Layer;

    public StyleSheet StyleSheet => Selection.StyleSheet;

    public CancellationToken CancellationToken => Context.CancellationToken;

    public IRenderTarget Target => Context.Target;
}
