namespace ZMap.Style;

public class SpriteLineStyle : LineStyle
{
    public CSharpExpressionV2<string> Uri { get; set; }

    public override void Accept(IZMapStyleVisitor visitor, Feature feature)
    {
        base.Accept(visitor, feature);
        Uri?.Accept(feature);
    }

    /// <summary>
    /// 清理雪碧线样式本次 Feature 求值产生的状态。
    /// </summary>
    public override void Clean()
    {
        base.Clean();
        Uri?.Clean();
    }

    public override Style Clone()
    {
        return new SpriteLineStyle
        {
            MaxZoom = MaxZoom,
            MinZoom = MinZoom,
            ZoomUnit = ZoomUnit,
            Filter = Filter?.Clone(),
            Opacity = Opacity?.Clone(),
            Pattern = Pattern?.Clone(),
            Color = Color?.Clone(),
            Translate = Translate?.Clone(),
            TranslateAnchor = TranslateAnchor?.Clone(),
            Width = Width?.Clone(),
            DashArray = DashArray?.Clone(),
            DashOffset = DashOffset?.Clone(),
            LineJoin = LineJoin?.Clone(),
            LineCap = LineCap?.Clone(),
            GapWidth = GapWidth?.Clone(),
            Offset = Offset?.Clone(),
            Blur = Blur?.Clone(),
            Gradient = Gradient?.Clone(),
            Uri = Uri?.Clone()
        };
    }
}
