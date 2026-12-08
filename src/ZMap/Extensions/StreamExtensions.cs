using System.Threading;

namespace ZMap.Extensions;

public static class StreamExtensions
{
    /// <summary>
    /// 把 Stream 转换成 byte[]
    /// </summary>
    /// <param name="stream"></param>
    /// <param name="cancellationToken">读取期间的取消信号。</param>
    /// <returns>完整读取的字节数组。</returns>
    public static async Task<byte[]> ToArrayAsync(this Stream stream, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (stream is MemoryStream ms)
        {
            return ms.ToArray();
        }

        if (stream.Length == 0)
        {
            return Array.Empty<byte>();
        }

        var bytes = new byte[stream.Length];
        var read = 0;
        while (read < bytes.Length)
        {
            var count = await stream.ReadAsync(bytes.AsMemory(read, bytes.Length - read), cancellationToken);
            if (count == 0)
            {
                break;
            }

            read += count;
        }

        return read == bytes.Length ? bytes : bytes[..read];
    }
}
