using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using ZMap.Infrastructure;
using ZMap.Source;

namespace ZServer.Store;

/// <summary>
/// 
/// </summary>
public class SourceStore : ISourceStore
{
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<SourceStore>());
    private static ConcurrentDictionary<string, ISource> Cache = new();

    private static readonly ConcurrentDictionary<Type, ParameterInfo[]>
        StorageTypeCache =
            new();

    /// <summary>
    /// 不需要缓存，Source 直接存于 Layer 中，Layer 会缓存
    /// </summary>
    /// <param name="name"></param>
    /// <returns></returns>
    public ValueTask<ISource> FindAsync(string name)
    {
        return Volatile.Read(ref Cache).TryGetValue(name, out var item)
            ? new ValueTask<ISource>(item.Clone())
            : new ValueTask<ISource>();
        // comments: 必须复制对像，不然并发情况会异常
    }

    public ValueTask<List<ISource>> GetAllAsync()
    {
        var items = Volatile.Read(ref Cache).Values.Select(x => x.Clone()).ToList();
        return new ValueTask<List<ISource>>(items);
    }

    public Task RefreshAsync(List<JObject> configurations)
    {
        var security = configurations.Select(configuration => configuration["sourceSecurity"])
            .OfType<JObject>().LastOrDefault();
        var roots = security?["allowedFileRoots"]?.ToObject<string[]>() ?? [Directory.GetCurrentDirectory()];
        var filePolicy = new SourceFilePolicy(roots);
        var remoteEndpoints = security?["allowedRemoteEndpoints"]?.ToObject<string[]>() ?? [];
        var profiles = new Dictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var configuration in configurations)
        {
            if (configuration["connectionProfiles"] is not JObject definitions) continue;
            foreach (var profile in definitions.Properties())
            {
                if (profile.Value is not JObject definition || !profiles.TryAdd(profile.Name, definition))
                    throw new ArgumentException($"connectionProfiles.{profile.Name}: invalid or duplicate profile.");
            }
        }
        var candidate = new Dictionary<string, ISource>(StringComparer.Ordinal);

        foreach (var configuration in configurations)
        {
            var sections = configuration.SelectToken("sources");
            if (sections == null)
            {
                continue;
            }

            foreach (var section in sections.Children<JProperty>())
            {
                var source = Get(section.Name, section.Value, profiles, filePolicy, remoteEndpoints);
                if (source == null)
                {
                    continue;
                }

                source.Name = section.Name;
                if (!candidate.TryAdd(source.Name, source))
                    throw new ArgumentException($"sources.{source.Name}: duplicate source.");
            }
        }

        Volatile.Write(ref Cache, new ConcurrentDictionary<string, ISource>(candidate, StringComparer.Ordinal));

        return Task.CompletedTask;
    }

    // public Task Refresh(IEnumerable<IConfiguration> configurations)
    // {
    //     var existKeys = Cache.Keys.ToList();
    //     var keys = new List<string>();
    //
    //     foreach (var configuration in configurations)
    //     {
    //         var sections = configuration.GetSection("sources");
    //         foreach (var section in sections.GetChildren())
    //         {
    //             var source = Get(section);
    //             if (source == null)
    //             {
    //                 continue;
    //             }
    //
    //             source.Name = section.Key;
    //             keys.Add(source.Name);
    //             Cache.AddOrUpdate(source.Name, source, (_, _) => source);
    //         }
    //     }
    //
    //     var removedKeys = existKeys.Except(keys);
    //     foreach (var removedKey in removedKeys)
    //     {
    //         Cache.TryRemove(removedKey, out _);
    //     }
    //
    //     return Task.CompletedTask;
    // }

    // private ISource Get(IConfigurationSection section)
    // {
    //     var provider = section.GetSection("provider").Get<string>();
    //     if (string.IsNullOrWhiteSpace(provider))
    //     {
    //         Logger.LogError("数据源 {Name} 不存在或驱动为空", section.Key);
    //         return null;
    //     }
    //
    //     var type = Type.GetType(provider);
    //     if (type == null)
    //     {
    //         Logger.LogError("数据源 {Name} 的驱动 {Provider} 不存在", section.Key, provider);
    //         return null;
    //     }
    //
    //     var parameterInfos = StorageTypeCache.GetOrAdd(type, x =>
    //     {
    //         if (!typeof(IVectorSource).IsAssignableFrom(x))
    //         {
    //             Logger.LogError("数据源 {Name} 的驱动 {Provider} 不是有效的驱动", section.Key, provider);
    //             return null;
    //         }
    //
    //         var result = x.GetConstructors()[0].GetParameters();
    //
    //         return result;
    //     });
    //
    //     ISource source;
    //
    //     if (parameterInfos.Length == 0)
    //     {
    //         source = (ISource)Activator.CreateInstance(type);
    //     }
    //     else
    //     {
    //         var args = new object[parameterInfos.Length];
    //         for (var i = 0; i < args.Length; ++i)
    //         {
    //             var name = parameterInfos[i].Name;
    //             if (string.IsNullOrEmpty(name))
    //             {
    //                 continue;
    //             }
    //
    //             args[i] = section.GetSection(name).Get(parameterInfos[i].ParameterType);
    //         }
    //
    //         try
    //         {
    //             source = (ISource)Activator.CreateInstance(type, args);
    //         }
    //         catch (Exception e)
    //         {
    //             Logger.LogError("创建数据源 {Name} 的驱动 {Provider} 失败: {Exception}", section.Key, provider,
    //                 e.ToString());
    //             return null;
    //         }
    //     }
    //
    //     return source;
    // }

    private ISource Get(string sourceName, JToken section, IReadOnlyDictionary<string, JObject> profiles,
        SourceFilePolicy filePolicy, string[] remoteEndpoints)
    {
        var profileId = section.Value<string>("profile");
        var connectionProfileId = section.Value<string>("connectionProfileId");
        if (profileId != null && connectionProfileId != null && profileId != connectionProfileId)
            throw new ArgumentException($"sources.{sourceName}.connectionProfileId: conflicting profile references.");
        profileId ??= connectionProfileId;
        if (profileId != null && string.IsNullOrWhiteSpace(profileId))
            throw new ArgumentException($"sources.{sourceName}.profile: profile reference must not be empty.");
        if (profileId != null && section["connectionString"] != null)
            throw new ArgumentException($"sources.{sourceName}.connectionString: cannot combine with a profile.");
        JObject profile = null;
        if (!string.IsNullOrWhiteSpace(profileId) && !profiles.TryGetValue(profileId, out profile))
            throw new ArgumentException($"sources.{sourceName}.profile: profile does not exist.");
        var provider = section.Value<string>("provider");
        if (profile != null)
        {
            if (!string.Equals(profile.Value<string>("provider"), "postgis", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(profile.Value<string>("provider"), "postgresql", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"connectionProfiles.{profileId}.provider: unsupported provider.");
            provider ??= "ZMap.Source.Postgre.PostgreSource, ZMap.Source.Postgre";
        }
        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new ArgumentException($"sources.{sourceName}.provider: provider is required.");
        }

        var type = Type.GetType(provider);
        if (type == null)
        {
            throw new ArgumentException($"sources.{sourceName}.provider: provider could not be loaded.");
        }
        if (profile != null && type.FullName != "ZMap.Source.Postgre.PostgreSource")
            throw new ArgumentException($"sources.{sourceName}.provider: provider is incompatible with the profile.");

        var parameterInfos = StorageTypeCache.GetOrAdd(type, x =>
        {
            // if (!typeof(IVectorSource).IsAssignableFrom(x))
            // {
            //     Logger.LogError("数据源 {Name} 的驱动 {Provider} 不是有效的驱动", sourceName, provider);
            //     return null;
            // }

            var result = x.GetConstructors()[0].GetParameters();

            return result;
        });

        ISource source;

        if (parameterInfos.Length == 0)
        {
            source = (ISource)Activator.CreateInstance(type);
        }
        else
        {
            var args = new object[parameterInfos.Length];
            for (var i = 0; i < args.Length; ++i)
            {
                var name = parameterInfos[i].Name;
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                if (profile != null && name.Equals("connectionString", StringComparison.OrdinalIgnoreCase))
                    args[i] = BuildConnectionString(profileId, profile);
                else
                    args[i] = section[name]?.ToObject(parameterInfos[i].ParameterType)
                        ?? throw new ArgumentException($"sources.{sourceName}.{name}: required constructor argument is missing.");
                if (name.Equals("file", StringComparison.OrdinalIgnoreCase) &&
                    typeof(IFilePolicySource).IsAssignableFrom(type))
                {
                    try
                    {
                        var file = filePolicy.Validate((string)args[i]);
                        if (type.Name == "ShapeFileSource")
                        {
                            filePolicy.Validate(Path.ChangeExtension(file, ".prj"));
                            filePolicy.Validate(Path.ChangeExtension(file, ".dbf"));
                            filePolicy.Validate(Path.ChangeExtension(file, ".shx"));
                        }
                        if (type.Name == "GDALSource" && !new[] { ".tif", ".tiff" }.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                            throw new ArgumentException("Only local GeoTIFF is supported by the GDAL file policy.");
                        if (type.Name == "GDALSource")
                        {
                            foreach (var suffix in new[] { ".aux.xml", ".ovr", ".msk" })
                                filePolicy.Validate(file + suffix);
                            filePolicy.Validate(Path.ChangeExtension(file, ".prj"));
                        }
                        args[i] = file;
                    }
                    catch (ArgumentException e)
                    {
                        throw new ArgumentException($"sources.{sourceName}.file: file access denied.", e);
                    }
                }
            }

            try
            {
                source = (ISource)Activator.CreateInstance(type, args);
            }
            catch (Exception)
            {
                throw new ArgumentException($"sources.{sourceName}: source construction failed.");
            }
        }

        if (profileId != null)
        {
            if (source is not SpatialDatabaseSource database)
                throw new ArgumentException($"sources.{sourceName}.profile: profiles require a database source.");
            database.ProfileId = profileId;
        }
        if (source is IFilePolicySource fileSource) fileSource.FilePolicy = filePolicy;
        if (source is RemoteWmtsSource remoteSource) remoteSource.AllowedEndpoints = remoteEndpoints;
        // 构造参数描述物理连接；其余可写属性描述独立的数据集。
        foreach (var property in type.GetProperties().Where(property =>
                     property.CanWrite && property.Name is not nameof(IFilePolicySource.FilePolicy)
                         and not nameof(RemoteWmtsSource.AllowedEndpoints) and not nameof(SpatialDatabaseSource.ProfileId)))
        {
            var value = section[property.Name];
            if (value == null && section is JObject obj)
            {
                value = obj.GetValue(property.Name, StringComparison.OrdinalIgnoreCase);
            }
            if (value != null && value.Type != JTokenType.Null)
            {
                property.SetValue(source, value.ToObject(property.PropertyType));
            }
        }

        if (source is SpatialDatabaseSource databaseSource)
        {
            ApplyDatabaseAliases(sourceName, section, databaseSource);
        }
        if (source is IValidatedSource validated)
        {
            try
            {
                validated.ValidateDefinition(false);
            }
            catch (ArgumentException exception)
            {
                var field = exception.ParamName?.ToLowerInvariant() ?? "source";
                throw new ArgumentException($"sources.{sourceName}.{field}: invalid or unsupported dataset definition.", exception);
            }
        }
        return source;
    }

    private static void ApplyDatabaseAliases(string sourceName, JToken section, SpatialDatabaseSource source)
    {
        var table = section.Value<string>("tableOrView");
        var schema = section.Value<string>("schema");
        if (table != null || schema != null)
        {
            if (table == null || !string.IsNullOrEmpty(source.Table))
                throw new ArgumentException($"sources.{sourceName}.tableOrView: missing or conflicting dataset table.");
            source.Table = string.IsNullOrWhiteSpace(schema) ? table : schema + "." + table;
        }
        ApplyAlias("geometryColumn", nameof(source.Geometry), value => source.Geometry = value);
        ApplyAlias("idColumn", nameof(source.Id), value => source.Id = value);
        if (section["sourceSrid"] != null)
        {
            if (section["srid"] != null || section["Srid"] != null)
                throw new ArgumentException($"sources.{sourceName}.sourceSrid: conflicting SRID fields.");
            source.Srid = section.Value<int>("sourceSrid");
        }

        void ApplyAlias(string field, string legacy, Action<string> apply)
        {
            var value = section.Value<string>(field);
            if (value == null) return;
            if (section[legacy] != null || section[char.ToLowerInvariant(legacy[0]) + legacy[1..]] != null)
                throw new ArgumentException($"sources.{sourceName}.{field}: conflicting column fields.");
            apply(value);
        }
    }

    // 配置只解析已支持的连接选项，避免将未知选项或凭据写入诊断消息。
    private static string BuildConnectionString(string profileId, JObject profile)
    {
        var allowedFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "provider", "host", "port", "database", "username", "passwordSecretRef",
            "connectionTimeout", "commandTimeout", "sslMode", "pooling"
        };
        foreach (var field in profile.Properties())
        {
            if (!allowedFields.Contains(field.Name))
                throw new ArgumentException($"connectionProfiles.{profileId}.{field.Name}: unsupported option.");
        }
        foreach (var field in new[] { "host", "database", "username" })
        {
            if (string.IsNullOrWhiteSpace(profile.Value<string>(field)))
                throw new ArgumentException($"connectionProfiles.{profileId}.{field}: value is required.");
        }
        if (profile["port"] != null && (profile.Value<int>("port") is < 1 or > 65535))
            throw new ArgumentException($"connectionProfiles.{profileId}.port: invalid port.");
        foreach (var field in new[] { "connectionTimeout", "commandTimeout" })
        {
            if (profile[field] != null && profile.Value<int>(field) <= 0)
                throw new ArgumentException($"connectionProfiles.{profileId}.{field}: value must be positive.");
        }
        var builder = new DbConnectionStringBuilder();
        foreach (var (field, key) in new[]
                 {
                     ("host", "Host"), ("port", "Port"), ("database", "Database"),
                     ("username", "Username"), ("connectionTimeout", "Timeout"),
                     ("commandTimeout", "Command Timeout"), ("sslMode", "SSL Mode")
                 })
        {
            if (profile[field] is JValue value && value.Type != JTokenType.Null)
                builder[key] = value.Value;
        }
        if (profile["passwordSecretRef"] is JValue secret)
        {
            var name = secret.Value<string>();
            var password = string.IsNullOrWhiteSpace(name) ? null : Environment.GetEnvironmentVariable(name);
            if (password == null)
                throw new ArgumentException($"connectionProfiles.{profileId}.passwordSecretRef: environment secret not found.");
            builder["Password"] = password;
        }
        if (profile["pooling"] is JObject pooling)
        {
            foreach (var field in pooling.Properties())
                if (field.Name is not ("enabled" or "minPoolSize" or "maxPoolSize"))
                    throw new ArgumentException($"connectionProfiles.{profileId}.pooling.{field.Name}: unsupported option.");
            var minimum = pooling.Value<int?>("minPoolSize") ?? 0;
            var maximum = pooling.Value<int?>("maxPoolSize") ?? 100;
            if (minimum < 0 || maximum <= 0 || minimum > maximum)
                throw new ArgumentException($"connectionProfiles.{profileId}.pooling: invalid pool size.");
            if (pooling["enabled"] is JValue enabled) builder["Pooling"] = enabled.Value;
            if (pooling["minPoolSize"] is JValue min) builder["Minimum Pool Size"] = min.Value;
            if (pooling["maxPoolSize"] is JValue max) builder["Maximum Pool Size"] = max.Value;
        }
        return builder.ConnectionString;
    }
}
