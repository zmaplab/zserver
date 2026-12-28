using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Configuration.Stores;

namespace ZServer.Tests;

public class GridSetStoreTests
{
    [Fact]
    public async Task LoadFromJson()
    {
        var json = JsonConvert.DeserializeObject(await File.ReadAllTextAsync("layers.json")) as JObject;
        var gridSets = GridSetStore.Build(new List<JObject> { json });
        Assert.NotEmpty(gridSets);
    }
}
