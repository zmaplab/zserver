namespace ZMap.Style;

/// <summary>栅格符号器的 V2 迁移类型。</summary>
public class RasterSymbolizer : Symbolizer
{
    /// <summary>符号器适用于栅格影像和瓦片。</summary>
    public override SymbolizerKind Kind => SymbolizerKind.Raster;
    /// <summary>影像不透明度表达式。</summary>
    public StyleValue<float?> Opacity { get; init; }
    /// <summary>色相旋转角度表达式。</summary>
    public StyleValue<float?> HueRotate { get; init; }
    /// <summary>影像亮度下限表达式。</summary>
    public StyleValue<float?> BrightnessMin { get; init; }
    /// <summary>影像亮度上限表达式。</summary>
    public StyleValue<float?> BrightnessMax { get; init; }
    /// <summary>影像饱和度调整表达式。</summary>
    public StyleValue<float?> Saturation { get; init; }
    /// <summary>影像对比度调整表达式。</summary>
    public StyleValue<float?> Contrast { get; init; }
    /// <summary>复制 V2 栅格符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Symbolizer Clone()
    {
        return new RasterSymbolizer
        {
            GeometryApplicability = GeometryApplicability,
            VisibleLimit = VisibleLimit,
            Filter = Filter,
            Opacity = Opacity,
            HueRotate = HueRotate,
            BrightnessMin = BrightnessMin,
            BrightnessMax = BrightnessMax,
            Saturation = Saturation,
            Contrast = Contrast
        };
    }
}
