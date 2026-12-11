namespace ZMap.Style;

/// <summary>栅格符号器的 V2 迁移类型。</summary>
public class RasterSymbolizer : RasterStyle
{
    /// <summary>复制 V2 栅格符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Style Clone()
    {
        return new RasterSymbolizer
        {
            MaxZoom = MaxZoom,
            MinZoom = MinZoom,
            ZoomUnit = ZoomUnit,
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
