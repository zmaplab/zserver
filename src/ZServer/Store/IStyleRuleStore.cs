using System.Collections.Generic;
using System.Threading.Tasks;
using ZMap.Store;
using ZMap.Style;

namespace ZServer.Store;

/// <summary>
/// V2 样式规则 Store 契约；JSON 段名仍由兼容实现读取。
/// </summary>
public interface IStyleRuleStore : IRefresher
{
    /// <summary>按规则标识获取不可变 V2 规则。</summary>
    /// <param name="name">规则标识；不得为空。</param>
    /// <returns>规则；不存在时返回空值。</returns>
    ValueTask<StyleRule> FindAsync(string name);

    /// <summary>获取当前发布的全部 V2 规则。</summary>
    /// <returns>不可变规则对象列表。</returns>
    ValueTask<List<StyleRule>> GetAllAsync();
}
