using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Style;
using ZMap.Configuration.Stores;

namespace ZServer.Tests;

/// <summary>
/// 验证 V2 StyleRuleStore 从旧 JSON 适配到新 Rule/Symbolizer 模型。
/// </summary>
public class StyleRuleStoreTests
{
    /// <summary>旧 styleGroups 顺序和具体 V2 符号器类型保持不变。</summary>
    [Fact]
    public async Task ConvertsLegacyJsonToV2Rule()
    {
        var store = new StyleRuleStore();
        await store.RefreshAsync(new List<JObject>
        {
            JObject.Parse("""
                {
                  "styleGroups": {
                    "roads": {
                      "description": "Roads",
                      "styles": [
                        { "type": "fill", "color": "#ffffff" },
                        { "type": "line", "width": 2 }
                      ]
                    }
                  }
                }
                """)
        });

        var rule = await store.FindAsync("roads");

        Assert.NotNull(rule);
        Assert.Equal("roads", rule.Id);
        Assert.Equal("Roads", rule.Description);
        Assert.Equal(2, rule.Symbolizers.Length);
        Assert.IsType<FillSymbolizer>(rule.Symbolizers[0]);
        Assert.IsType<LineSymbolizer>(rule.Symbolizers[1]);
    }
}
