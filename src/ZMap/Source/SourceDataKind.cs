namespace ZMap.Source;

/// <summary>
/// 数据源读取形态，用于选择 Provider 与渲染路径。
/// </summary>
public enum SourceDataKind
{
    /// <summary>矢量要素读取。</summary>
    Vector = 0,

    /// <summary>栅格影像读取。</summary>
    Raster = 1,

    /// <summary>预切片瓦片读取。</summary>
    Tile = 2
}
