namespace ZMap.SLD;

public class PolygonSymbolizer : Symbolizer
{
    public OnlineResource OnlineResource { get; set; }

    /// <summary>
    /// 
    /// </summary>
    [XmlElement("Stroke")]
    public Stroke Stroke { get; set; }

    /// <summary>
    /// 
    /// </summary>
    [XmlElement("Fill")]
    public Fill Fill { get; set; }

    /// <summary>
    /// 
    /// </summary>
    [XmlElement("Displacement")]
    public Displacement Displacement { get; set; }

    public override object Accept(IStyleVisitor visitor, object extraData)
    {
        if (OnlineResource != null || Displacement != null || Stroke?.GraphicFill != null ||
            Stroke?.GraphicStroke != null || Fill?.GraphicFill != null)
            throw new NotSupportedException("Polygon external resources, displacement and graphics are not supported.");
        if (Fill != null)
        {
            visitor.Push(new FillSymbolizer
            {
                GeometryApplicability = GeometryApplicability.Polygon
            });
            visitor.Visit(Fill, extraData);
        }
        if (Stroke != null)
        {
            visitor.Push(new ZMap.Style.LineSymbolizer
            {
                GeometryApplicability = GeometryApplicability.Polygon
            });
            visitor.Visit(Stroke, extraData);
        }
        return null;
    }
}
