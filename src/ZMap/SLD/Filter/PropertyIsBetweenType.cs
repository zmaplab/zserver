namespace ZMap.SLD.Filter;

/// <remarks/>
[Serializable]
[XmlType]
[XmlRoot("PropertyIsBetween")]
public class PropertyIsBetweenType : ComparisonOpsType
{
    [XmlElement("PropertyName", typeof(PropertyNameType))]
    public PropertyNameType Item { get; set; }

    /// <remarks/>
    public LowerBoundaryType LowerBoundary { get; set; }

    /// <remarks/>
    public UpperBoundaryType UpperBoundary { get; set; }

    public override object Accept(IFilterVisitor visitor, object extraData)
    {
        visitor.VisitObject(Item, extraData);
        var propertyExpression = (CSharpExpression)visitor.Pop();

        visitor.VisitObject(LowerBoundary, extraData);
        var lowerBoundaryExpression = (CSharpExpression)visitor.Pop();

        visitor.VisitObject(UpperBoundary, extraData);
        var upperBoundaryExpression = (CSharpExpression)visitor.Pop();

        visitor.Push(CSharpExpression.Create<bool>(
            $"{propertyExpression.FuncName}(feature) >= {lowerBoundaryExpression.FuncName}(feature) && {propertyExpression.FuncName}(feature) <= {upperBoundaryExpression.FuncName}(feature)"));

        return null;
    }

    [Serializable]
    public enum PropertyIsBetweenChoiceType
    {
        /// <remarks/>
        Add,

        /// <remarks/>
        Div,

        /// <remarks/>
        Function,

        /// <remarks/>
        Literal,

        /// <remarks/>
        Mul,

        /// <remarks/>
        PropertyName,

        /// <remarks/>
        Sub,
    }
}