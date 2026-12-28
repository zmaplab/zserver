using ZMap.Model;

namespace ZMap.Style;

/// <summary>符号器适用的数据形态，用于发布样式与数据源之间的兼容性检查。</summary>
public enum SymbolizerKind
{
    /// <summary>未声明数据形态，运行时不能判断其与数据源的兼容性。</summary>
    Unspecified,
    /// <summary>适用于矢量要素。</summary>
    Vector,
    /// <summary>适用于栅格影像或影像瓦片。</summary>
    Raster
}

/// <summary>
/// 符号器适用的矢量几何类别。
/// </summary>
[Flags]
public enum GeometryApplicability
{
    /// <summary>点或多点几何。</summary>
    Point = 1,
    /// <summary>线、曲线或多线几何。</summary>
    Line = 2,
    /// <summary>面、曲面或多面几何。</summary>
    Polygon = 4,
    /// <summary>几何集合。</summary>
    Collection = 8
}

/// <summary>
/// 样式符号的不可变模型基类。
/// </summary>
public abstract class Symbolizer
{
    /// <summary>符号器适用的数据形态；自定义类型可重写此属性。</summary>
    public virtual SymbolizerKind Kind => SymbolizerKind.Unspecified;

    /// <summary>
    /// 符号器适用的几何类别；为空表示不限制几何类型。
    /// </summary>
    public GeometryApplicability? GeometryApplicability { get; init; }

    /// <summary>符号级过滤表达式。</summary>
    public StyleValue<bool?> Filter { get; init; }

    /// <summary>可选半开可见范围；未指定边界表示无界。</summary>
    public VisibleLimit? VisibleLimit { get; init; }

    /// <summary>判断符号是否匹配当前表达式上下文。</summary>
    /// <param name="context">当前表达式上下文；不得为 null。</param>
    /// <returns>没有过滤条件或过滤结果不是 false 时返回 true。</returns>
    public bool Matches(ExpressionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Filter?.Evaluate(context) != false;
    }

    /// <summary>判断符号是否匹配当前要素。</summary>
    /// <param name="feature">当前要素；不得为 null。</param>
    /// <returns>符号是否匹配。</returns>
    public bool Matches(Feature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        return Matches(new ExpressionContext(feature));
    }

    /// <summary>
    /// 判断符号器是否适用于指定矢量几何。
    /// </summary>
    /// <param name="geometry">待判断的几何；不得为 null。</param>
    /// <returns>未配置几何限制或几何类别命中时返回 true。</returns>
    public bool AppliesTo(Geometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        if (!GeometryApplicability.HasValue)
            return true;

        var category = GetGeometryCategory(geometry.OgcGeometryType);
        return category.HasValue && (GeometryApplicability.Value & category.Value) != 0;
    }

    /// <summary>创建具有相同渲染属性的独立符号器。</summary>
    /// <returns>可独立修改的符号器副本。</returns>
    /// <exception cref="NotSupportedException">具体符号器未实现复制。</exception>
    public virtual Symbolizer Clone() =>
        throw new NotSupportedException($"Symbolizer type '{GetType().Name}' cannot be copied.");

    /// <summary>创建可独立修改的符号器副本，供规则快照使用。</summary>
    /// <returns>包含相同渲染属性的独立非空符号器；不得返回当前对象。</returns>
    /// <exception cref="NotSupportedException">符号器类型尚未实现复制。</exception>
    protected internal virtual Symbolizer CloneForSnapshot()
    {
        return Clone();
    }

    private static GeometryApplicability? GetGeometryCategory(OgcGeometryType geometryType)
    {
        return geometryType switch
        {
            OgcGeometryType.Point or OgcGeometryType.MultiPoint => global::ZMap.Style.GeometryApplicability.Point,
            OgcGeometryType.LineString or OgcGeometryType.MultiLineString or
                OgcGeometryType.CircularString or OgcGeometryType.CompoundCurve or
                OgcGeometryType.Curve or OgcGeometryType.MultiCurve => global::ZMap.Style.GeometryApplicability.Line,
            OgcGeometryType.Polygon or OgcGeometryType.MultiPolygon or
                OgcGeometryType.CurvePolygon or OgcGeometryType.Surface or
                OgcGeometryType.PolyhedralSurface or OgcGeometryType.TIN or
                OgcGeometryType.MultiSurface => global::ZMap.Style.GeometryApplicability.Polygon,
            OgcGeometryType.GeometryCollection => global::ZMap.Style.GeometryApplicability.Collection,
            _ => null
        };
    }
}
