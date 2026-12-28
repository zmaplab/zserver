using System.Collections.Immutable;
using ZMap.SLD;
using ZMap.SLD.Filter;

namespace ZMap.Style;

public class SldStyleVisitor : IStyleVisitor, IFilterVisitor
{
    private readonly Stack<dynamic> _stack = new();
    private object _ruleScope;

    private readonly List<StyleRule> _rules = new();

    /// <summary>按 SLD 顺序生成的 V2 规则。</summary>
    public IReadOnlyList<StyleRule> StyleRules => _rules;

    public void Push(dynamic obj)
    {
        _stack.Push(obj);
    }

    public dynamic Pop()
    {
        return _stack.Pop();
    }

    public object Visit(StyledLayerDescriptor sld, object data)
    {
        if (sld.Layers is { Count: > 1 } || sld.UseSldLibraries is { Count: > 0 })
            throw new NotSupportedException("Multiple SLD layers and external SLD libraries are not supported.");
        foreach (var styledLayer in sld.Layers ?? [])
        {
            switch (styledLayer)
            {
                case NamedLayer namedLayer:
                    namedLayer.Accept(this, data);
                    break;
                case UserLayer userLayer:
                    userLayer.Accept(this, data);
                    break;
                default:
                    throw new NotSupportedException("Unsupported SLD layer.");
            }
        }

        return null;
    }

    public object Visit(SLD.Style style, object data)
    {
        style.Accept(this, data);
        return null;
    }

    public object Visit(NamedStyle style, object data)
    {
        throw new NotSupportedException("SLD NamedStyle references are not supported.");
    }

    public object Visit(UserStyle style, object data)
    {
        if (style.OnlineResources is { Count: > 0 } || style.CoverageStyles is { Count: > 0 })
            throw new NotSupportedException("External and coverage SLD styles are not supported.");
        foreach (var featureTypeStyle in style.FeatureTypeStyles ?? [])
        {
            featureTypeStyle.Accept(this, data);
        }

        return null;
    }

    public object Visit(NamedLayer namedLayer, object data)
    {
        if (namedLayer.Styles is { Count: > 1 } || namedLayer.FeatureConstraints is { Count: > 0 })
            throw new NotSupportedException("Multiple SLD styles and feature constraints are not supported.");
        foreach (var style in namedLayer.Styles ?? [])
        {
            style.Accept(this, data);
        }

        return null;
    }

    public object Visit(UserLayer userLayer, object data)
    {
        throw new NotSupportedException("SLD UserLayer data sources and constraints are not supported.");
    }

    public object Visit(FeatureTypeConstraint featureTypeConstraint, object data)
    {
        throw new NotSupportedException("SLD feature type constraints are not supported.");
    }

    public object Visit(FeatureTypeStyle featureTypeStyle, object data)
    {
        if (!string.IsNullOrWhiteSpace(featureTypeStyle.FeatureTypeName) ||
            featureTypeStyle.SemanticTypeIdentifiers is { Count: > 0 } ||
            featureTypeStyle.OnlineResources is { Count: > 0 } || featureTypeStyle.VendorOptions is { Count: > 0 })
            throw new NotSupportedException("SLD feature type restrictions and external options are not supported.");
        _ruleScope = new object();
        foreach (var rule in featureTypeStyle.Rules ?? [])
        {
            rule.Accept(this, data);
        }

        return null;
    }

    public object Visit(Rule rule, object data)
    {
        if (rule.ElseFilter && rule.FilterType != null)
            throw new InvalidOperationException($"SLD rule '{rule.Name}' cannot have both Filter and ElseFilter.");
        StyleValue<bool?> filter = null;
        if (rule.FilterType != null)
        {
            rule.FilterType.Accept(this, data);
            if (_stack.Pop() is CSharpExpression filterExpression)
            {
                filter = filterExpression as CSharpExpression<bool?>
                    ?? throw new NotSupportedException($"Unsupported filter in SLD rule '{rule.Name}'.");
            }
            else
                throw new NotSupportedException($"Unsupported filter in SLD rule '{rule.Name}'.");
        }

        var stackCount = _stack.Count;
        var styles = new List<Symbolizer>();
        foreach (var symbolizer in rule.Symbolizers ?? [])
        {
            symbolizer.Accept(this, data);
            if (_stack.Count <= stackCount)
                throw new NotSupportedException($"Unsupported symbolizer in SLD rule '{rule.Name}'.");
            var generated = new List<Symbolizer>();
            while (_stack.Count > stackCount)
            {
                if (_stack.Pop() is not Symbolizer generatedStyle)
                    throw new NotSupportedException($"Unsupported symbolizer in SLD rule '{rule.Name}'.");
                generated.Add(generatedStyle);
            }
            generated.Reverse();
            styles.AddRange(generated);
        }

        _rules.Add(new StyleRule
        {
            VisibleLimit = new Model.VisibleLimit(
                Model.VisibleLimitUnits.Scale,
                rule.MinScaleDenominator == 0 ? null : rule.MinScaleDenominator,
                rule.MaxScaleDenominator == 0 ? null : rule.MaxScaleDenominator),
            Id = rule.Name,
            Name = rule.Name,
            Description = rule.Description?.Title,
            ElseRule = rule.ElseFilter,
            LegacyScope = _ruleScope,
            Filter = filter,
            Symbolizers = styles.ToImmutableArray()
        });
        return null;
    }

    public object Visit(SLD.Symbolizer symbolizer, object data)
    {
        symbolizer.Accept(this, data);
        return null;
    }

    public object Visit(PolygonSymbolizer polygonSymbolizer, object data)
    {
        return null;
    }

    public object Visit(SLD.LineSymbolizer lineSymbolizer, object data)
    {
        lineSymbolizer.Accept(this, data);
        return null;
    }

    public object Visit(Fill fill, object data)
    {
        fill.Accept(this, data);
        return null;
    }

    public object Visit(Stroke stroke, object data)
    {
        stroke.Accept(this, data);
        return null;
    }

    public object Visit(Graphic graphic, object data)
    {
        graphic.Accept(this, data);
        return null;
    }

    public object Visit(Halo halo, object data)
    {
        halo.Accept(this, data);
        return null;
    }

    public object Visit(LinePlacement linePlacement, object data)
    {
        throw new NotImplementedException();
    }

    public object Visit(Mark mark, object data)
    {
        throw new NotImplementedException();
    }

    public object Visit(PointPlacement pointPlacement, object data)
    {
        throw new NotImplementedException();
    }

    public object Visit(ParameterValue parameterValue, object data)
    {
        return parameterValue?.Accept(this, data);
    }

    public object Visit(NilExpression expression, object extraData)
    {
        return null;
    }

    public object Visit(Add expression, object extraData)
    {
        expression.Accept(this, extraData);
        return null;
    }

    public object Visit(Div expression, object extraData)
    {
        expression.Accept(this, extraData);
        return null;
    }

    public object Visit(FunctionType1 expression, object extraData)
    {
        throw new NotImplementedException();
    }

    // public object Visit(Function expression, object extraData)
    // {
    //     expression.Accept(this, expression);
    //     return null;
    // }

    public object Visit(LiteralType literal, object data)
    {
        literal.Accept(this, data);
        return null;
    }

    public object Visit(Mul expression, object extraData)
    {
        expression.Accept(this, extraData);
        return null;
    }

    public object Visit(PropertyNameType expression, object extraData)
    {
        expression.Accept(this, expression);
        return null;
    }

    public object Visit(Sub expression, object extraData)
    {
        expression.Accept(this, extraData);
        return null;
    }

    public object Visit(PropertyIsEqualToType filter, object data)
    {
        filter.Accept(this, data);
        return null;
    }

    public object Visit(LogicOpsType logicOpsType, object data)
    {
        logicOpsType.Accept(this, data);
        return null;
    }

    public object Visit(ComparisonOpsType comparisonOpsType, object data)
    {
        comparisonOpsType.Accept(this, data);
        return null;
    }

    public object Visit(UpperBoundaryType upperBoundaryType, object data)
    {
        upperBoundaryType.Accept(this, data);
        return null;
    }

    public object Visit(And and, object data)
    {
        and.Accept(this, data);
        return null;
    }

    public object Visit(PropertyIsGreaterThanOrEqualTo filter, object data)
    {
        filter.Accept(this, data);
        return null;
    }

    public object Visit(PropertyIsLessThan filter, object data)
    {
        filter.Accept(this, data);
        return null;
    }

    public object VisitObject(object obj, object extraData)
    {
        switch (obj)
        {
            case LogicOpsType logicOpsType:
                Visit(logicOpsType, extraData);
                break;
            case ComparisonOpsType comparisonOpsType:
                Visit(comparisonOpsType, extraData);
                break;
            case UpperBoundaryType upperBoundaryType:
                Visit(upperBoundaryType, extraData);
                break;
            case ExpressionType expressionType:
                Visit(expressionType, extraData);
                break;
            default:
                throw new NotImplementedException();
        }

        return null;
    }

    public object Visit(ExpressionType expression, object data)
    {
        expression.Accept(this, data);
        return null;
    }
}
