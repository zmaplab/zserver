namespace ZMap.Engine.Runtime;

/// <summary>运行时快照网格集中的只读矩阵元数据。</summary>
/// <param name="Index">矩阵序号，用于按原始配置顺序输出。</param>
/// <param name="Name">矩阵标识。</param>
/// <param name="NumTilesWidth">横向瓦片数。</param>
/// <param name="NumTilesHeight">纵向瓦片数。</param>
/// <param name="Resolution">每像素地面分辨率。</param>
/// <param name="ScaleDenominator">比例尺分母。</param>
public sealed record RuntimeGridMatrix(
    int Index,
    string Name,
    int NumTilesWidth,
    int NumTilesHeight,
    double Resolution,
    double ScaleDenominator);
