using ZMap.Runtime;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Engine.Runtime;

/// <summary>按数据源读取形态判断发布样式是否可用于该图层。</summary>
internal static class RuntimeStyleCompatibility
{
    /// <summary>判断样式中的栅格和矢量符号是否与数据源形态兼容。</summary>
    /// <param name="layer">运行时图层，不能为 null。</param>
    /// <param name="sheet">待检查样式，不能为 null。</param>
    /// <returns>样式适用时为 true；缺少图层或样式时为 false。</returns>
    internal static bool IsApplicable(RuntimeLayer layer, StyleSheet sheet)
    {
        if (layer == null || sheet == null) return false;
        return IsApplicable(layer.SourceBinding.DataKind, sheet);
    }

    /// <summary>按已知数据源形态判断样式是否兼容。</summary>
    /// <param name="dataKind">数据源读取形态。</param>
    /// <param name="sheet">待检查样式。</param>
    /// <returns>样式适用时为 true。</returns>
    internal static bool IsApplicable(SourceDataKind dataKind, StyleSheet sheet)
    {
        if (sheet == null) return false;
        foreach (var rule in sheet.Rules)
        {
            if (rule.Symbolizers.IsDefault) return false;
            foreach (var symbol in rule.Symbolizers)
            {
                if (symbol == null || symbol.Kind is not (SymbolizerKind.Vector or SymbolizerKind.Raster))
                    return false;
                if (dataKind == SourceDataKind.Vector && symbol.Kind == SymbolizerKind.Raster)
                    return false;
                if (dataKind is SourceDataKind.Raster or SourceDataKind.Tile &&
                    symbol.Kind == SymbolizerKind.Vector)
                    return false;
            }
        }
        return true;
    }
}
