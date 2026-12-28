using System;
using System.IO;
using Microsoft.Extensions.Logging;
using ZMap;
using ZMap.Ogc;
using ZMap.Style;

namespace ZServer.Runtime;

/// <summary>将运行时渲染异常转换为不暴露内部信息的协议错误，并记录异常类型。</summary>
internal static class RuntimeRenderFailure
{
    /// <summary>根据渲染异常生成兼容的 WMS 或 WMTS 错误结果。</summary>
    /// <param name="exception">渲染或缓存异常；不得为 null。</param>
    /// <param name="logger">用于记录异常类型的日志器，可为空。</param>
    /// <returns>调用方负责释放的协议错误结果。</returns>
    /// <exception cref="ArgumentNullException">异常为 null。</exception>
    internal static MapResult Create(Exception exception, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is ImageFormatNotSupportedException)
        {
            logger?.LogWarning("请求的图片格式不受支持");
            return new MapResult(Stream.Null, "InvalidFormat", "The requested output format is not supported.");
        }
        if (exception is UnsupportedRenderingEffectException)
        {
            logger?.LogWarning("请求的渲染效果不受支持");
            return new MapResult(Stream.Null, "OperationNotSupported", "The requested rendering feature is not supported.");
        }
        if (exception is StyleRenderDiagnosticException diagnostic)
        {
            logger?.LogWarning(
                "样式渲染失败 SnapshotVersion={SnapshotVersion}, StyleSheet={StyleSheetId}, Rule={RuleId}, Symbolizer={SymbolizerType}, Property={Property}, Category={Category}, EvaluationError={EvaluationError}",
                diagnostic.SnapshotVersion,
                diagnostic.StyleSheetId,
                diagnostic.RuleId,
                diagnostic.SymbolizerType,
                diagnostic.Property,
                diagnostic.Category,
                diagnostic.EvaluationError);
            return diagnostic.Category == "UnsupportedEffect"
                ? new MapResult(Stream.Null, "OperationNotSupported",
                    "The requested rendering feature is not supported.")
                : new MapResult(Stream.Null, "InternalError", "The request could not be completed.");
        }
        // 异常消息可能包含连接信息或过滤条件，日志只记录异常类型。
        logger?.LogError("运行时渲染失败，异常类型：{ExceptionType}", exception.GetType().Name);
        return new MapResult(Stream.Null, "InternalError", "The request could not be completed.");
    }
}
