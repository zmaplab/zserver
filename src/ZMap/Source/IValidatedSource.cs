namespace ZMap.Source;

/// <summary>
/// 验证数据源的数据集定义，供配置加载及旧图层覆盖迁移时使用。
/// </summary>
public interface IValidatedSource
{
    /// <summary>验证当前配置，在数据集尚由旧图层指定时允许缺少表名。</summary>
    /// <param name="requireDataset">是否要求数据集标识完整。</param>
    /// <exception cref="ArgumentException">数据集配置无效或包含不支持的过滤表达式。</exception>
    void ValidateDefinition(bool requireDataset);
}
