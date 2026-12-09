using System;

namespace ZMap.Model;

/// <summary>
/// 模型或配置校验失败异常，携带配置路径与稳定错误码。
/// </summary>
/// <remarks>
/// 异常消息包含字段路径与原因，但不得包含密码、完整连接串或过滤表达式原文。
/// </remarks>
public sealed class ModelValidationException : Exception
{
    /// <summary>
    /// 创建模型校验异常。
    /// </summary>
    /// <param name="path">配置字段路径，例如 <c>layers.roads.availableStyles</c>；不得为 null。</param>
    /// <param name="code">稳定错误码，例如 <c>required</c>、<c>range</c>、<c>duplicate</c>、<c>invalid</c>。</param>
    /// <param name="message">不含敏感值的错误说明。</param>
    public ModelValidationException(string path, string code, string message)
        : base($"{path}: {message}")
    {
        Path = path;
        Code = code;
    }

    /// <summary>
    /// 失败字段的配置路径。
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// 稳定错误码，供运维文档与测试匹配；不随本地化变化。
    /// </summary>
    public string Code { get; }
}
