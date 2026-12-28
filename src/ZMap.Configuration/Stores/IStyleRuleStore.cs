using System.Collections.Generic;
using System.Threading.Tasks;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Configuration.Stores;

/// <summary>
/// V2 样式规则 Store 契约；JSON 段名仍由兼容实现读取。
/// </summary>
public interface IStyleRuleStore
{
    /// <summary>使用候选配置共享的文件访问策略刷新旧样式。</summary>
    /// <param name="configurations">配置文档集合。</param>
    /// <param name="resourcePolicy">样式资源文件访问策略。</param>
    Task RefreshAsync(List<Newtonsoft.Json.Linq.JObject> configurations, SourceFilePolicy resourcePolicy);

    /// <summary>获取当前发布的全部 V2 规则。</summary>
    /// <returns>不可变规则对象列表。</returns>
    ValueTask<List<StyleRule>> GetAllAsync();
}
