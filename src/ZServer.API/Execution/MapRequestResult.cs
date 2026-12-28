using System;
using System.IO;

namespace ZServer.API.Execution;

/// <summary>应用层 WMS 请求执行结果，支持流式响应、JSON 对象响应和协议错误。</summary>
public sealed class MapRequestResult : IDisposable
{
    private MapRequestResult()
    {
    }

    /// <summary>成功时的二进制或文本响应流；由结果持有并在释放时释放。</summary>
    public Stream Stream { get; private init; }

    /// <summary>需要由 HTTP 宿主按 JSON 选项序列化的对象；没有时为 null。</summary>
    public object JsonContent { get; private init; }

    /// <summary>响应媒体类型；为空时由处理器使用协议默认值。</summary>
    public string ContentType { get; private init; }

    /// <summary>成功时为空；失败时为协议错误码。</summary>
    public string ErrorCode { get; private init; }

    /// <summary>失败时的公开错误消息。</summary>
    public string ErrorMessage { get; private init; }

    /// <summary>失败时的 OGC 异常定位信息。</summary>
    public string ErrorLocator { get; private init; }

    /// <summary>是否执行成功。</summary>
    public bool IsSuccess => string.IsNullOrEmpty(ErrorCode);

    /// <summary>创建携带响应流的成功结果；调用方转移流的所有权。</summary>
    /// <param name="stream">响应流；不得为 null。</param>
    /// <param name="contentType">响应媒体类型；可为空。</param>
    /// <returns>成功结果。</returns>
    public static MapRequestResult Success(Stream stream, string contentType)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new MapRequestResult
        {
            Stream = stream,
            ContentType = contentType
        };
    }

    /// <summary>创建由 HTTP 宿主序列化为 JSON 的成功结果。</summary>
    /// <param name="content">待序列化对象；不得为 null。</param>
    /// <returns>成功结果。</returns>
    public static MapRequestResult Json(object content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new MapRequestResult
        {
            JsonContent = content
        };
    }

    /// <summary>创建协议错误结果。</summary>
    /// <param name="code">协议错误码。</param>
    /// <param name="message">公开错误消息。</param>
    /// <param name="locator">OGC 异常定位信息；可为空。</param>
    /// <returns>失败结果。</returns>
    public static MapRequestResult Failure(string code, string message, string locator = null)
    {
        return new MapRequestResult
        {
            ErrorCode = code,
            ErrorMessage = message,
            ErrorLocator = locator
        };
    }

    /// <summary>释放响应流。</summary>
    public void Dispose()
    {
        Stream?.Dispose();
    }
}
