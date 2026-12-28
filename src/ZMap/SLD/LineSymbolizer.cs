namespace ZMap.SLD;

public class LineSymbolizer : Symbolizer
{
    /// <summary>
    /// 
    /// </summary>
    [XmlElement("OnlineResource")]
    public OnlineResource OnlineResource { get; set; }

    /// <summary>
    /// 
    /// </summary>
    public Stroke Stroke { get; set; }

    /// <summary>
    /// 
    /// </summary>
    public PerpendicularOffset PerpendicularOffset { get; set; }

    public override object Accept(IStyleVisitor visitor, object extraData)
    {
        if (OnlineResource != null || PerpendicularOffset != null || Stroke?.GraphicFill != null ||
            Stroke?.GraphicStroke != null)
            throw new NotSupportedException("SLD line resources, offset and graphics are not supported.");
        var lineStyle = new ZMap.Style.LineSymbolizer
        {
            GeometryApplicability = GeometryApplicability.Line
        };
        visitor.Push(lineStyle);
        if (Stroke != null)
            visitor.Visit(Stroke, extraData);
        return null;
    }
}
