namespace ZMap.Source;

/// <summary>标识批量数据集校验中的失败项及其配置字段。</summary>
public sealed class DatasetValidationException : ArgumentException
{
    /// <summary>创建指定数据集和字段的可定位校验错误。</summary>
    /// <param name="datasetIndex">数据集在批次中的零基序号。</param>
    /// <param name="field">无效配置字段。</param>
    /// <param name="message">不含连接凭据的错误说明。</param>
    public DatasetValidationException(int datasetIndex, string field, string message) : base(message, field)
    {
        DatasetIndex = datasetIndex;
    }

    /// <summary>失败数据集在输入批次中的零基序号。</summary>
    public int DatasetIndex { get; }
}
