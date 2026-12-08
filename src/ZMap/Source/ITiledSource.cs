using System.Threading;
using ZMap.TileGrid;

namespace ZMap.Source;

public interface ITiledSource : ISource
{
    GridSet GridSet { get; set; }

    /// <summary>读取指定矩阵行列的瓦片。</summary>
    /// <param name="matrix">瓦片矩阵标识。</param>
    /// <param name="col">瓦片列号。</param>
    /// <param name="row">瓦片行号。</param>
    /// <returns>瓦片影像；越界或不存在时返回 null。</returns>
    Task<ImageData> GetImageAsync(string matrix, int col, int row);

    /// <summary>读取指定矩阵行列的瓦片，并在读取期间观察请求取消。</summary>
    /// <param name="matrix">瓦片矩阵标识。</param>
    /// <param name="col">瓦片列号。</param>
    /// <param name="row">瓦片行号。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>瓦片影像；越界或不存在时返回 null。</returns>
    /// <remarks>默认实现转发到无取消参数的重载，已有外部数据源实现保持兼容；实现应重写以支持取消。</remarks>
    Task<ImageData> GetImageAsync(string matrix, int col, int row, CancellationToken cancellationToken) =>
        GetImageAsync(matrix, col, row);
}
