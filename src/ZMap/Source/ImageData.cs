namespace ZMap.Source;

/// <summary>影像数据及其可选的实际地理范围；范围使用数据源坐标系。</summary>
public class ImageData(Array data, ImageDataType type, int width = 0, int height = 0)
{
    public Array Data { get; private set; } = data;
    public int Width { get; private set; } = width;
    public int Height { get; private set; } = height;
    public ImageDataType Type { get; private set; } = type;
    public bool IsEmpty { get; private set; } = data == null || data.Length == 0;
    /// <summary>像素覆盖的实际范围；为空时调用方按请求范围解释。</summary>
    public NetTopologySuite.Geometries.Envelope Extent { get; init; }
}
