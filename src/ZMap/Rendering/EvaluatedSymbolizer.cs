namespace ZMap.Rendering;

/// <summary>一次绘制动作中已经完成样式表达式求值的符号参数。</summary>
public abstract record EvaluatedSymbolizer;

/// <summary>已求值的面填充参数。</summary>
public sealed record EvaluatedFillSymbolizer(
    string Color,
    float Opacity,
    bool Antialias,
    string Pattern,
    double[] Translate,
    TranslateAnchor? TranslateAnchor,
    string ResourceUri,
    bool UsesResource) : EvaluatedSymbolizer;

/// <summary>已求值的线参数。</summary>
public sealed record EvaluatedLineSymbolizer(
    string Color,
    float Opacity,
    int Width,
    float[] DashArray,
    float DashOffset,
    string LineJoin,
    string LineCap,
    double[] Translate,
    TranslateAnchor TranslateAnchor,
    int GapWidth,
    int Offset,
    int Blur,
    int Gradient,
    string Pattern) : EvaluatedSymbolizer;

/// <summary>已求值的文字参数。</summary>
public sealed record EvaluatedTextSymbolizer(
    string Label,
    string Color,
    double[] Translate,
    float Opacity,
    string BackgroundColor,
    float BackgroundOpacity,
    float Radius,
    string RadiusColor,
    float RadiusOpacity,
    IReadOnlyList<string> Font,
    int Size,
    string Weight,
    string Style,
    string Align,
    float Rotate,
    TextTransform Transform,
    float[] Offset,
    int OutlineSize) : EvaluatedSymbolizer;

/// <summary>已求值的点标记参数。</summary>
public sealed record EvaluatedMarkerSymbolizer(
    int Size,
    string Uri,
    float Opacity,
    float Rotation) : EvaluatedSymbolizer;

/// <summary>已求值的栅格参数。</summary>
public sealed record EvaluatedRasterSymbolizer(
    float Opacity,
    float HueRotate,
    float BrightnessMin,
    float BrightnessMax,
    float Saturation,
    float Contrast) : EvaluatedSymbolizer;
