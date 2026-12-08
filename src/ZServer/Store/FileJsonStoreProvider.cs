using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZServer.Store;

public class FileJsonStoreProvider(string path, ILogger<FileJsonStoreProvider> logger) : IJsonStoreProvider
{
    public string Path => path;

    public async Task<List<JObject>> GetConfigurationAsync()
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(path);
        var json = Encoding.UTF8.GetString(bytes).Replace("\uFEFF", "").Replace("\u200B", "");

        var result = JsonConvert.DeserializeObject(json) as JObject;
        return [result];
    }

    public void Check()
    {
        if (File.Exists(Path))
        {
            logger.LogInformation("ZServer 发现配置文件 {ConfigurationPath} ",
                Path);
        }
        else
        {
            logger.LogError("ZServer 未发现配置文件 {ConfigurationPath}", Path);
        }
    }
}
