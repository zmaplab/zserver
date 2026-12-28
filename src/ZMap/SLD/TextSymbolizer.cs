namespace ZMap.SLD;

public class TextSymbolizer : Symbolizer
{
    public OnlineResource OnlineResource { get; set; }

    // /// <summary>
    // /// TODO: 可以支持表达式， 转换图形
    // /// </summary>
    // public Geometry Geometry { get; set; }

    /// <summary>
    /// 标签的文本内容。
    /// </summary>
    [XmlElement("Label")]
    public Label Label { get; set; }

    /// <summary>
    /// 标签的字体信息。
    /// </summary>
    [XmlArrayItem("SvgParameter", typeof(SvgParameter))]
    [XmlArrayItem("CssParameter", typeof(CssParameter))]
    public NamedParameter[] Font { get; set; } = Array.Empty<NamedParameter>();

    /// <summary>
    /// 设置标签相对于其关联几何图形的位置。
    /// </summary>
    [XmlElement("LabelPlacement")]
    public LabelPlacement LabelPlacement { get; set; }

    /// <summary>
    /// 在标签文本周围创建彩色背景，以提高可读性。
    /// </summary>
    [XmlElement("Halo")]
    public Halo Halo { get; set; }

    /// <summary>
    /// 标签文本的填充样式。
    /// </summary>
    [XmlElement("Fill")]
    public Fill Fill { get; set; }

    // /// <summary>
    // /// 要在标签文本后面显示的图形。
    // /// </summary>
    // public Graphic Graphic { get; set; }

    public override object Accept(IStyleVisitor visitor, object extraData)
    {
        if (Fill?.Parameters?.Any(parameter => parameter == null ||
                (parameter.Name != "fill" && parameter.Name != "fill-opacity")) == true)
            throw new NotSupportedException("Unsupported SLD text fill parameter.");

        var size = Font.GetOrDefault("font-size");
        var sizeExpression = size.BuildExpressionV2<int?>(visitor, extraData);

        var families = Font.Where(x => x.Name == "font-family").ToList();
        var fontList = new StringBuilder();
        fontList.Append("new List<string>() {");
        for (var i = 0; i < families.Count; ++i)
        {
            var family = families[i];
            family.Accept(visitor, extraData);

            if (visitor.Pop() is string value)
            {
                fontList.Append('"').Append(value).Append('"');
            }

            if (i < families.Count - 1)
            {
                fontList.Append(',');
            }
        }

        fontList.Append('}');
        var color = Fill?.Color?.BuildExpressionV2<string>(visitor, extraData) ??
            CSharpExpression.Create<string>("#000000");
        var opacity = Fill?.Opacity?.BuildExpressionV2<float?>(visitor, extraData) ??
            CSharpExpression.Create<float?>("1");
        var textStyle = new ZMap.Style.TextSymbolizer
        {
            Filter = CSharpExpression.Create<bool?>(null),
            Label = CSharpExpression.Create<string>($"{{{{ feature[\"{Label.PropertyName}\"] }}}}"),
            Offset = CSharpExpression.Create<float[]>("{{ default }}"),
            Color = color,
            Opacity = opacity,
            BackgroundColor = CSharpExpression.Create<string>(null),
            BackgroundOpacity = CSharpExpression.Create<float?>("1"),
            Radius = CSharpExpression.Create<float?>("0"),
            RadiusColor = CSharpExpression.Create<string>(null),
            RadiusOpacity = CSharpExpression.Create<float?>("0"),
            Weight = CSharpExpression.Create<string>(null),
            Align = CSharpExpression.Create<string>(null),
            Rotate = CSharpExpression.Create<float?>("0"),
            Transform = CSharpExpression.Create<TextTransform>("None"),
            OutlineSize = CSharpExpression.Create<int?>("0"),
            Size = sizeExpression,
            Font = CSharpExpression.Create<List<string>>(fontList.ToString())
        };
        visitor.Push(textStyle);
        return null;
    }
}
