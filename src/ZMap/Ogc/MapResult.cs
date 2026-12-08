namespace ZMap.Ogc;

/// <summary>协议操作的返回结果：成功时携带图像流和实际编码的媒体类型，失败时携带稳定的协议错误码。</summary>
/// <param name="Stream">成功时的图像流；失败时为 <see cref="Stream.Null"/>。</param>
/// <param name="Code">稳定的协议错误码；成功时为 null。</param>
/// <param name="Message">可返回给客户端的错误说明。</param>
/// <param name="Locator">OGC 异常定位信息。</param>
/// <param name="ContentType">成功时与 <paramref name="Stream"/> 字节一致的规范化媒体类型；失败时为 null。</param>
public record MapResult(Stream Stream, string Code, string Message, string Locator = null,
    string ContentType = null) : IDisposable
{
    public bool IsSuccess()
    {
        return Code is null or "" or "0" or "200";
    }

    public void Dispose()
    {
        Stream?.Dispose();
    }
}
