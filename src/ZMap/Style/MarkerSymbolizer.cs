namespace ZMap.Style;

/// <summary>点标记符号器的 V2 迁移类型。</summary>
public class MarkerSymbolizer : SymbolStyle
{
    /// <summary>复制 V2 标记符号器，保持具体运行时类型。</summary>
    /// <returns>独立符号器副本。</returns>
    public override Style Clone()
    {
        return new MarkerSymbolizer
        {
            MaxZoom = MaxZoom,
            MinZoom = MinZoom,
            ZoomUnit = ZoomUnit,
            Filter = Filter,
            Size = Size,
            Uri = Uri,
            Opacity = Opacity,
            Rotation = Rotation
        };
    }
}
