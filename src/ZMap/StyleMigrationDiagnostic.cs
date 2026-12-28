namespace ZMap.Configuration;

/// <summary>候选配置中旧样式来源与生成样式表的身份映射。</summary>
/// <param name="StyleSheetId">生成或引用该来源的样式表标识。</param>
/// <param name="SourceId">旧样式组或 SLD 的引用标识。</param>
/// <param name="Kind">来源类别：styleGroup、sldUserStyle 或 sldFeatureTypeStyle。</param>
/// <param name="Name">来源声明的名称，可为空。</param>
/// <param name="Title">来源声明的标题，可为空。</param>
/// <param name="Description">来源声明的说明，可为空。</param>
public sealed record StyleMigrationDiagnostic(
    string StyleSheetId,
    string SourceId,
    string Kind,
    string Name,
    string Title,
    string Description);
