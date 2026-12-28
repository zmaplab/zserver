using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ZServer.Caching;

/// <summary>服务器侧瓦片缓存契约；非文件实现可替换磁盘缓存。</summary>
public interface ITileCache
{
    /// <summary>创建新的版本标识；版本释放后其缓存条目可被回收。</summary>
    /// <returns>新的缓存版本。</returns>
    TileCacheVersion CreateVersion();

    /// <summary>尝试读取完整且非空的缓存瓦片。</summary>
    /// <param name="key">瓦片逻辑键。</param>
    /// <param name="version">当前快照关联的缓存版本。</param>
    /// <param name="stream">成功时返回调用方负责释放的读取流。</param>
    /// <returns>命中有效缓存时为 true。</returns>
    bool TryOpenRead(TileCacheKey key, TileCacheVersion version, out Stream stream);

    /// <summary>保存渲染结果并返回可再次读取的响应流。</summary>
    /// <param name="key">瓦片逻辑键。</param>
    /// <param name="version">当前快照关联的缓存版本。</param>
    /// <param name="image">渲染输出流；调用方转交所有权。</param>
    /// <param name="cancellationToken">写入取消信号。</param>
    /// <returns>成功时返回从头可读的流；失败时负责释放输入流。</returns>
    Task<Stream> SaveAsync(TileCacheKey key, TileCacheVersion version, Stream image,
        CancellationToken cancellationToken);
}
