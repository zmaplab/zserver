namespace ZMap.SLD.Filter;

/// <remarks/>
[Serializable]
[XmlType]
[XmlRoot("PropertyIsLessThanOrEqualTo")]
public class PropertyIsLessThanOrEqualTo
    : BinaryComparisonOpType
{
    public override object Accept(IFilterVisitor visitor, object extraData)
    {
        var left = Items[0];
        var right = Items[1];
        visitor.VisitObject(left, extraData);
        var leftExpression = (CSharpExpression)visitor.Pop();
        visitor.VisitObject(right, extraData);
        var rightExpression = (CSharpExpression)visitor.Pop();

        visitor.Push(CSharpExpression.Create<bool>(
            $"{(MatchCase ? string.Empty : "!")}({leftExpression.FuncName}(feature) <= {rightExpression.FuncName}(feature))"));

        return null;
    }
}