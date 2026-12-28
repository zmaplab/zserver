using Microsoft.Extensions.Configuration;

namespace ZServer;

public static class EnvironmentVariables
{
    public static string OrleansHostIP;
    public static string Port = "8200";

    public static string GetValue(IConfiguration configuration, params string[] keys)
    {
        foreach (var key in keys)
        {
            var v = configuration[key];
            if (!string.IsNullOrEmpty(v))
            {
                return v;
            }
        }

        return null;
    }
}
