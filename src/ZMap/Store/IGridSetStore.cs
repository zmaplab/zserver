using System.Collections.Generic;
using System.Threading.Tasks;
using ZMap.TileGrid;

namespace ZMap.Store;

public interface IGridSetStore : IRefresher
{
    /// <summary>按名称查找网格集。</summary>
    /// <param name="name">网格集标识。</param>
    /// <returns>网格集；不存在时为 null。</returns>
    Task<GridSet> FindAsync(string name);

    /// <summary>枚举当前快照已发布的网格集，供能力文档使用。</summary>
    /// <returns>网格集列表。</returns>
    Task<IReadOnlyList<GridSet>> GetAllAsync();
}