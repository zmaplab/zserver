namespace ZMap.Model;

/// <summary>
/// 不可变的地理范围值，用于领域模型内部传递范围而不依赖可变的 NTS 对象。
/// </summary>
/// <param name="MinX">最小 X 坐标；必须为有限值且小于 <paramref name="MaxX"/>。</param>
/// <param name="MinY">最小 Y 坐标；必须为有限值且小于 <paramref name="MaxY"/>。</param>
/// <param name="MaxX">最大 X 坐标；必须为有限值。</param>
/// <param name="MaxY">最大 Y 坐标；必须为有限值。</param>
/// <remarks>
/// 该值只表示数值范围，不携带坐标参考系；SRID 由调用方单独保存。
/// 模型层校验由 <see cref="ModelValidation"/> 执行，构造本身不抛异常。
/// </remarks>
public readonly record struct ModelExtent(double MinX, double MinY, double MaxX, double MaxY)
{
    /// <summary>
    /// 判断范围是否为有限且非退化的矩形。
    /// </summary>
    /// <returns>四个坐标均为有限值，且 X、Y 方向的最小值严格小于最大值时返回 true。</returns>
    public bool IsValid =>
        double.IsFinite(MinX) && double.IsFinite(MinY) &&
        double.IsFinite(MaxX) && double.IsFinite(MaxY) &&
        MinX < MaxX && MinY < MaxY;

    /// <summary>
    /// 返回便于日志定位的范围文本。
    /// </summary>
    /// <returns>形如 (minX,minY,maxX,maxY) 的字符串。</returns>
    public override string ToString()
    {
        return $"({MinX},{MinY},{MaxX},{MaxY})";
    }
}
