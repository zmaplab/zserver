namespace ZMap.SLD.Filter.Expression;

[XmlRoot("Mul")]
[XmlType]
[Serializable]
public class Mul : BinaryOperatorType
{
    public override object Accept(IExpressionVisitor visitor, object extraData)
    {
        base.Accept(visitor, extraData);

        var left = Items[0];
        visitor.Visit(left, extraData);
        var leftExpression = (CSharpExpression)visitor.Pop();

        var right = Items[1];
        visitor.Visit(right, extraData);
        var rightExpression = (CSharpExpression)visitor.Pop();

        visitor.Push(
            CSharpExpression.Create<dynamic>(
                $"{leftExpression.FuncName}(feature) * {rightExpression.FuncName}(feature)"));
        return null;
    }
}