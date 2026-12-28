using System.Collections.Immutable;

namespace ZMap.Model;

/// <summary>
/// V2 领域模型的集中静态校验。
/// </summary>
/// <remarks>
/// <para>
/// 每个方法只校验一个模型对象；配置加载器负责把 JSON 转换为模型后调用对应方法。
/// 校验失败立即抛出 <see cref="ModelValidationException"/>，错误包含配置路径与稳定错误码。
/// </para>
/// <para>
/// 异常消息不包含密码、完整连接串或过滤表达式原文；路径只使用配置字段名与资源标识。
/// </para>
/// </remarks>
public static class ModelValidation
{
    private static readonly Regex OrderByPattern = new(
        @"^[A-Za-z_][A-Za-z0-9_]*(\s+(asc|desc))?(\s*,\s*[A-Za-z_][A-Za-z0-9_]*(\s+(asc|desc))?)*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> SslModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Disable", "Allow", "Prefer", "Require", "VerifyCA", "VerifyFull"
    };

    /// <summary>
    /// 校验资源分组定义。
    /// </summary>
    /// <param name="value">待校验的资源分组；不得为 null。</param>
    /// <exception cref="ModelValidationException">标识或名称为空。</exception>
    public static void ValidateResourceGroup(ResourceGroupDefinition value)
    {
        var path = PathFor("resourceGroups", value?.Id);
        if (value == null)
        {
            throw Error(path, "required", "resource group is required.");
        }

        Required(value.Id, path, "id");
        path = PathFor("resourceGroups", value.Id);
        Required(value.Name, path, "name");
    }

    /// <summary>
    /// 校验数据库连接档案定义。
    /// </summary>
    /// <param name="value">待校验的连接档案；不得为 null。</param>
    /// <exception cref="ModelValidationException">必填字段缺失、端口/池/超时越界或 SSL 模式非法。</exception>
    public static void ValidateConnectionProfile(ConnectionProfileDefinition value)
    {
        var path = PathFor("connectionProfiles", value?.Id);
        if (value == null)
        {
            throw Error(path, "required", "connection profile is required.");
        }

        Required(value.Id, path, "id");
        path = PathFor("connectionProfiles", value.Id);
        Required(value.Provider, path, "provider");
        Required(value.Host, path, "host");
        if (value.Port is < 1 or > 65535)
        {
            throw Error($"{path}.port", "range", "port must be between 1 and 65535.");
        }

        Required(value.Database, path, "database");
        Required(value.Username, path, "username");
        Required(value.PasswordSecretRef, path, "passwordSecretRef");

        if (value.Pooling == null)
        {
            throw Error($"{path}.pooling", "required", "pooling options are required.");
        }

        if (value.Pooling.MinPoolSize is < 0)
        {
            throw Error($"{path}.pooling.minPoolSize", "range", "min pool size must be zero or greater.");
        }

        if (value.Pooling.MaxPoolSize is < 1)
        {
            throw Error($"{path}.pooling.maxPoolSize", "range", "max pool size must be greater than zero.");
        }

        if (value.Pooling.MinPoolSize.HasValue && value.Pooling.MaxPoolSize.HasValue &&
            value.Pooling.MinPoolSize.Value > value.Pooling.MaxPoolSize.Value)
        {
            throw Error($"{path}.pooling", "range", "min pool size must not exceed max pool size.");
        }

        ValidatePositiveTimeout(value.ConnectionTimeout, $"{path}.connectionTimeout");
        ValidatePositiveTimeout(value.CommandTimeout, $"{path}.commandTimeout");

        if (!string.IsNullOrWhiteSpace(value.SslMode) && !SslModes.Contains(value.SslMode))
        {
            throw Error($"{path}.sslMode", "invalid", "ssl mode is not supported.");
        }

        foreach (var pair in value.Options ?? ImmutableDictionary<string, string>.Empty)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                throw Error($"{path}.options", "invalid", "option keys must not be empty.");
            }

            if (string.IsNullOrWhiteSpace(pair.Value))
            {
                throw Error($"{path}.options.{pair.Key}", "invalid", "option values must not be empty.");
            }
        }
    }

    /// <summary>
    /// 校验远程端点档案定义。
    /// </summary>
    /// <param name="value">待校验的端点档案；不得为 null。</param>
    /// <exception cref="ModelValidationException">基地址、超时、重试、缓存或请求头非法。</exception>
    public static void ValidateRemoteEndpointProfile(RemoteEndpointProfileDefinition value)
    {
        var path = PathFor("remoteEndpointProfiles", value?.Id);
        if (value == null)
        {
            throw Error(path, "required", "remote endpoint profile is required.");
        }

        Required(value.Id, path, "id");
        path = PathFor("remoteEndpointProfiles", value.Id);

        if (value.BaseUri is not { IsAbsoluteUri: true } ||
            !string.Equals(value.BaseUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(value.BaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw Error($"{path}.baseUri", "invalid", "base URI must be an absolute http or https URI.");
        }

        if (value.Authentication != null)
        {
            Required(value.Authentication.Scheme, $"{path}.authentication", "scheme");
            Required(value.Authentication.SecretRef, $"{path}.authentication", "secretRef");
        }

        ValidatePositiveTimeout(value.ConnectTimeout, $"{path}.connectTimeout");
        ValidatePositiveTimeout(value.RequestTimeout, $"{path}.requestTimeout");

        if (value.MaxConnectionsPerServer is < 1)
        {
            throw Error($"{path}.maxConnectionsPerServer", "range", "max connections must be greater than zero.");
        }

        if (value.RetryPolicy == null)
        {
            throw Error($"{path}.retryPolicy", "required", "retry policy is required.");
        }

        if (value.RetryPolicy.MaxAttempts < 1)
        {
            throw Error($"{path}.retryPolicy.maxAttempts", "range", "max attempts must be at least one.");
        }

        if (value.RetryPolicy.InitialDelay < TimeSpan.Zero)
        {
            throw Error($"{path}.retryPolicy.initialDelay", "range", "initial delay must not be negative.");
        }

        if (value.CachePolicy == null)
        {
            throw Error($"{path}.cachePolicy", "required", "cache policy is required.");
        }

        if (value.CachePolicy.Enabled)
        {
            ValidatePositiveTimeout(value.CachePolicy.Ttl, $"{path}.cachePolicy.ttl");
        }

        if (!string.IsNullOrWhiteSpace(value.Proxy) &&
            (value.Proxy.Contains('\r') || value.Proxy.Contains('\n')))
        {
            throw Error($"{path}.proxy", "invalid", "proxy must not contain line breaks.");
        }

        foreach (var pair in value.Headers ?? ImmutableDictionary<string, string>.Empty)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                throw Error($"{path}.headers", "invalid", "header names must not be empty.");
            }

            if (string.IsNullOrEmpty(pair.Value) || pair.Value.Contains('\r') || pair.Value.Contains('\n'))
            {
                throw Error($"{path}.headers.{pair.Key}", "invalid", "header values must not be empty or contain line breaks.");
            }
        }
    }

    /// <summary>
    /// 校验数据源定义（数据库、文件或远端）。
    /// </summary>
    /// <param name="value">待校验的数据源定义；不得为 null。</param>
    /// <exception cref="ModelValidationException">类型未知、必填定位字段缺失或 SRID 非法。</exception>
    public static void ValidateSource(SourceDefinition value)
    {
        var path = PathFor("sources", value?.Id);
        if (value == null)
        {
            throw Error(path, "required", "source definition is required.");
        }

        Required(value.Id, path, "id");
        path = PathFor("sources", value.Id);
        Required(value.Name, path, "name");

        switch (value)
        {
            case DatabaseSourceDefinition database:
                Required(database.ConnectionProfileId, path, "profile");
                Required(database.TableOrView, path, "tableOrView");
                ValidateOptionalText(database.Schema, $"{path}.schema");
                ValidateOptionalText(database.GeometryColumn, $"{path}.geometryColumn");
                ValidateOptionalText(database.IdColumn, $"{path}.idColumn");
                if (database.Properties.IsDefault)
                    throw Error($"{path}.properties", "required", "source properties must be initialized.");
                if (!database.Properties.IsEmpty)
                {
                    Required(database.IdColumn, path, "idColumn");
                    var properties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var property in database.Properties)
                    {
                        if (string.IsNullOrWhiteSpace(property) || !properties.Add(property))
                            throw Error($"{path}.properties", "invalid", "source properties must be nonempty and unique.");
                    }
                }
                ValidateSourceSrid(database.SourceSrid, path);
                if (!IsSupportedOverlapOperator(database.OverlapOperator))
                {
                    throw Error($"{path}.overlapOperator", "invalid",
                        "overlapOperator must be '&&' or 'ST_Intersects'.");
                }

                break;

            case FileSourceDefinition file:
                Required(file.Uri, path, "uri");
                Required(file.Format, path, "format");
                ValidateOptionalText(file.LayerName, $"{path}.layerName");
                ValidateOptionalText(file.Encoding, $"{path}.encoding");
                ValidateSourceSrid(file.SourceSrid, path);
                break;

            case RemoteSourceDefinition remote:
                Required(remote.EndpointProfileId, path, "endpointProfileId");
                Required(remote.Format, path, "format");
                if (!Enum.IsDefined(remote.Protocol))
                {
                    throw Error($"{path}.protocol", "invalid", "remote protocol is not supported.");
                }

                ValidateSourceSrid(remote.SourceSrid, path);
                if (remote.Protocol == RemoteSourceProtocol.Wmts)
                {
                    Required(remote.Layer, path, "layer");
                    Required(remote.Style, path, "style");
                    Required(remote.MatrixSet, path, "matrixSet");
                }
                else if (remote.Protocol == RemoteSourceProtocol.Wms)
                {
                    Required(remote.Layer, path, "layer");
                    if (remote.SourceSrid is null)
                    {
                        throw Error($"{path}.sourceSrid", "required", "WMS sources require an explicit SRID.");
                    }
                }

                break;

            default:
                throw Error(path, "invalid", "source definition type is not supported.");
        }
    }

    /// <summary>
    /// 校验数据源发现结果。
    /// </summary>
    /// <param name="value">待校验的发现结果；不得为 null。</param>
    /// <param name="path">配置/发现结果路径；为 null 时使用 <c>sourceInfo</c>。</param>
    /// <exception cref="ModelValidationException">格式缺失、字段重复/空名、范围或波段非法。</exception>
    public static void ValidateSourceInfo(SourceInfo value, string path = null)
    {
        path ??= "sourceInfo";
        if (value == null)
        {
            throw Error(path, "required", "source info is required.");
        }

        Required(value.Format, path, "format");

        if (value.Srid is < 1)
        {
            throw Error($"{path}.srid", "range", "source SRID must be greater than zero.");
        }

        if (value.Extent.HasValue)
        {
            ValidateExtent(value.Extent.Value, $"{path}.extent");
        }

        if (value.GeometryType.HasValue && !Enum.IsDefined(value.GeometryType.Value))
        {
            throw Error($"{path}.geometryType", "invalid", "geometry type is not supported.");
        }

        if (value.Bands is < 1)
        {
            throw Error($"{path}.bands", "range", "band count must be greater than zero.");
        }

        if (value.Fields.IsDefault)
        {
            throw Error($"{path}.fields", "required", "fields must be initialized; use an empty array when unknown.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < value.Fields.Length; index++)
        {
            var field = value.Fields[index];
            if (field == null)
            {
                throw Error($"{path}.fields[{index}]", "required", "source field is required.");
            }

            if (string.IsNullOrWhiteSpace(field.Name))
            {
                throw Error($"{path}.fields[{index}].name", "required", "field name is required.");
            }

            if (string.IsNullOrWhiteSpace(field.Type))
            {
                throw Error($"{path}.fields[{index}].type", "required", "field type is required.");
            }

            if (!names.Add(field.Name))
            {
                throw Error($"{path}.fields", "duplicate", "field names must be unique.");
            }
        }
    }

    /// <summary>
    /// 校验图层数据绑定。
    /// </summary>
    /// <param name="value">待校验的数据绑定；不得为 null。</param>
    /// <param name="path">配置路径；为 null 时使用 <c>layerDataBinding</c>。</param>
    /// <exception cref="ModelValidationException">数据源缺失、字段重复、缓冲或查询选项非法。</exception>
    public static void ValidateLayerDataBinding(LayerDataBinding value, string path = null)
    {
        path ??= "layerDataBinding";
        if (value == null)
        {
            throw Error(path, "required", "layer data binding is required.");
        }

        Required(value.SourceId, path, "sourceId");

        if (value.Fields.IsDefault)
        {
            throw Error($"{path}.fields", "required", "fields must be initialized; use an empty array when unrestricted.");
        }

        var fields = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < value.Fields.Length; index++)
        {
            var field = value.Fields[index];
            if (string.IsNullOrWhiteSpace(field))
            {
                throw Error($"{path}.fields[{index}]", "invalid", "field names must not be empty.");
            }

            if (!fields.Add(field))
            {
                throw Error($"{path}.fields", "duplicate", "field names must be unique.");
            }
        }

        if (value.Buffers.IsDefault)
        {
            throw Error($"{path}.buffers", "required", "buffers must be initialized; use an empty array when not configured.");
        }

        for (var index = 0; index < value.Buffers.Length; index++)
        {
            var buffer = value.Buffers[index];
            if (buffer == null)
            {
                throw Error($"{path}.buffers[{index}]", "required", "buffer rule is required.");
            }

            ValidateVisibleLimit(buffer.VisibleLimit, $"{path}.buffers[{index}].visibleLimit");
            if (!double.IsFinite(buffer.Size) || buffer.Size < 0)
            {
                throw Error($"{path}.buffers[{index}].size", "range", "buffer size must be finite and zero or greater.");
            }
        }

        if (value.QueryOptions == null)
        {
            throw Error($"{path}.queryOptions", "required", "query options are required.");
        }

        if (value.QueryOptions.MaxFeatures is < 1)
        {
            throw Error($"{path}.queryOptions.maxFeatures", "range", "max features must be greater than zero.");
        }

        if (!string.IsNullOrWhiteSpace(value.QueryOptions.OrderBy) &&
            !OrderByPattern.IsMatch(value.QueryOptions.OrderBy))
        {
            throw Error($"{path}.queryOptions.orderBy", "invalid", "order by must be a controlled field list with optional asc/desc.");
        }

        ValidatePositiveTimeout(value.QueryOptions.Timeout, $"{path}.queryOptions.timeout");
    }

    /// <summary>
    /// 校验图层定义。
    /// </summary>
    /// <param name="value">待校验的图层定义；不得为 null。</param>
    /// <exception cref="ModelValidationException">标识/名称/资源组缺失、样式列表非法或数据绑定非法。</exception>
    public static void ValidateLayer(LayerDefinition value)
    {
        var path = PathFor("layers", value?.Id);
        if (value == null)
        {
            throw Error(path, "required", "layer definition is required.");
        }

        Required(value.Id, path, "id");
        path = PathFor("layers", value.Id);
        Required(value.Name, path, "name");
        Required(value.ResourceGroupId, path, "resourceGroupId");

        if (value.DataBinding == null)
        {
            throw Error($"{path}.dataBinding", "required", "data binding is required.");
        }

        ValidateLayerDataBinding(value.DataBinding, $"{path}.dataBinding");

        if (value.AvailableStyles.IsDefault)
        {
            throw Error($"{path}.availableStyles", "required", "available styles must be initialized.");
        }

        if (value.AvailableStyles.Length == 0)
        {
            throw Error($"{path}.availableStyles", "required", "at least one style sheet must be published.");
        }

        var styles = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < value.AvailableStyles.Length; index++)
        {
            var style = value.AvailableStyles[index];
            if (string.IsNullOrWhiteSpace(style))
            {
                throw Error($"{path}.availableStyles[{index}]", "invalid", "style sheet ids must not be empty.");
            }

            if (!styles.Add(style))
            {
                throw Error($"{path}.availableStyles", "duplicate", "style sheet ids must be unique.");
            }
        }

        Required(value.DefaultStyleSheetId, path, "defaultStyle");
        if (!styles.Contains(value.DefaultStyleSheetId))
        {
            throw Error($"{path}.defaultStyle", "invalid", "default style must be one of the available styles.");
        }

        if (value.Envelope.HasValue)
        {
            ValidateExtent(value.Envelope.Value, $"{path}.envelope");
        }

        if (value.VisibleLimit.HasValue)
        {
            ValidateVisibleLimit(value.VisibleLimit.Value, $"{path}.visibleLimit");
        }

        if (value.Services == null)
        {
            throw Error($"{path}.services", "required", "services must be initialized; use an empty set for unrestricted.");
        }

        ValidateServiceTypes(value.Services, $"{path}.services");
    }

    /// <summary>
    /// 校验图层组定义。
    /// </summary>
    /// <param name="value">待校验的图层组；不得为 null。</param>
    /// <exception cref="ModelValidationException">标识/名称/资源组缺失、成员列表为空或元数据非法。</exception>
    public static void ValidateLayerGroup(LayerGroupDefinition value)
    {
        var path = PathFor("layerGroups", value?.Id);
        if (value == null)
        {
            throw Error(path, "required", "layer group definition is required.");
        }

        Required(value.Id, path, "id");
        path = PathFor("layerGroups", value.Id);
        Required(value.Name, path, "name");
        Required(value.ResourceGroupId, path, "resourceGroupId");

        if (value.LayerIds.IsDefault || value.LayerIds.Length == 0)
        {
            throw Error($"{path}.layers", "required", "a layer group must contain at least one layer.");
        }

        for (var index = 0; index < value.LayerIds.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(value.LayerIds[index]))
            {
                throw Error($"{path}.layers[{index}]", "invalid", "layer ids must not be empty.");
            }
        }

        if (value.Services == null)
        {
            throw Error($"{path}.services", "required", "services must be initialized; use an empty set for unrestricted.");
        }

        ValidateServiceTypes(value.Services, $"{path}.services");

        if (value.Envelope.HasValue)
        {
            ValidateExtent(value.Envelope.Value, $"{path}.envelope");
        }

        if (value.CoordinateSystems.IsDefault)
        {
            throw Error($"{path}.coordinateSystems", "required", "coordinate systems must be initialized.");
        }

        var coordinateSystems = new HashSet<int>();
        for (var index = 0; index < value.CoordinateSystems.Length; index++)
        {
            var srid = value.CoordinateSystems[index];
            if (srid < 1)
            {
                throw Error($"{path}.coordinateSystems[{index}]", "range", "coordinate system ids must be greater than zero.");
            }

            if (!coordinateSystems.Add(srid))
            {
                throw Error($"{path}.coordinateSystems", "duplicate", "coordinate system ids must be unique.");
            }
        }

        if (value.VisibleLimit.HasValue)
        {
            ValidateVisibleLimit(value.VisibleLimit.Value, $"{path}.visibleLimit");
        }
    }

    /// <summary>
    /// 校验可见范围值。
    /// </summary>
    /// <param name="value">待校验的可见范围。</param>
    /// <param name="path">配置路径；为 null 或空白时使用 <c>visibleLimit</c>。</param>
    /// <exception cref="ModelValidationException">单位未定义、边界非有限/越界或下界不小于上界。</exception>
    public static void ValidateVisibleLimit(VisibleLimit value, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            path = "visibleLimit";
        }

        if (!Enum.IsDefined(value.Units))
        {
            throw Error($"{path}.units", "invalid", "visible limit units are not supported.");
        }

        if (value.MinValue.HasValue)
        {
            if (!double.IsFinite(value.MinValue.Value) || value.MinValue.Value < 0)
            {
                throw Error($"{path}.min", "range", "visible limit minimum must be finite and non-negative.");
            }
        }

        if (value.MaxValue.HasValue)
        {
            if (!double.IsFinite(value.MaxValue.Value) || value.MaxValue.Value < 0)
            {
                throw Error($"{path}.max", "range", "visible limit maximum must be finite and non-negative.");
            }
        }

        if (value.MinValue.HasValue && value.MaxValue.HasValue && value.MinValue.Value >= value.MaxValue.Value)
        {
            throw Error(path, "range", "visible limit minimum must be less than maximum.");
        }
    }

    /// <summary>
    /// 校验图层名称在全部资源分组中全局唯一。
    /// </summary>
    /// <param name="layers">待校验的图层集合；不得为 null。</param>
    /// <exception cref="ArgumentNullException"><paramref name="layers"/> 为 null。</exception>
    /// <exception cref="ModelValidationException">出现重复图层名称。</exception>
    public static void ValidateUniqueLayerNames(IEnumerable<LayerDefinition> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            if (layer == null || string.IsNullOrWhiteSpace(layer.Name))
            {
                continue;
            }

            if (names.TryGetValue(layer.Name, out var existingId))
            {
                var path = string.IsNullOrWhiteSpace(layer.Id) ? "layers.name" : $"layers.{layer.Id}.name";
                var message = string.IsNullOrWhiteSpace(existingId)
                    ? "layer names must be unique across all resource groups."
                    : $"layer name conflicts with layer '{existingId}'.";
                throw Error(path, "duplicate", message);
            }

            names[layer.Name] = layer.Id ?? string.Empty;
        }
    }

    /// <summary>
    /// 校验图层组成员引用的图层存在。
    /// </summary>
    /// <param name="groups">待校验的图层组集合；不得为 null。</param>
    /// <param name="layers">可引用的图层集合；不得为 null。</param>
    /// <exception cref="ArgumentNullException">任一参数为 null。</exception>
    /// <exception cref="ModelValidationException">图层组引用了不存在的图层标识。</exception>
    public static void ValidateLayerGroupReferences(IEnumerable<LayerGroupDefinition> groups,
        IEnumerable<LayerDefinition> layers)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(layers);

        var layerIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            if (layer?.Id != null)
            {
                layerIds.Add(layer.Id);
            }
        }

        foreach (var group in groups)
        {
            if (group == null || group.LayerIds.IsDefault)
            {
                continue;
            }

            var path = PathFor("layerGroups", group.Id);
            foreach (var layerId in group.LayerIds)
            {
                if (!layerIds.Contains(layerId))
                {
                    throw Error($"{path}.layers", "invalid", $"referenced layer '{layerId}' does not exist.");
                }
            }
        }
    }

    private static void ValidateExtent(ModelExtent value, string path)
    {
        if (!value.IsValid)
        {
            throw Error(path, "range", "extent must be finite and have a positive width and height.");
        }
    }

    private static bool IsSupportedOverlapOperator(string value)
    {
        return string.IsNullOrWhiteSpace(value) || value == "&&" ||
               string.Equals(value, "ST_Intersects", StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateSourceSrid(int? sourceSrid, string path)
    {
        if (sourceSrid is < 1)
        {
            throw Error($"{path}.sourceSrid", "range", "source SRID must be greater than zero.");
        }
    }

    private static void ValidateServiceTypes(ImmutableHashSet<ServiceType> services, string path)
    {
        foreach (var service in services)
        {
            if (!Enum.IsDefined(service))
            {
                throw Error(path, "invalid", "service type is not supported.");
            }
        }
    }

    private static void ValidatePositiveTimeout(TimeSpan? value, string path)
    {
        if (value.HasValue && value.Value <= TimeSpan.Zero)
        {
            throw Error(path, "range", "timeout must be greater than zero.");
        }
    }

    private static void ValidateOptionalText(string value, string path)
    {
        if (value != null && string.IsNullOrWhiteSpace(value))
        {
            throw Error(path, "invalid", "value must not be empty when provided.");
        }
    }

    private static void Required(string value, string path, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw Error($"{path}.{field}", "required", $"{field} is required.");
        }
    }

    private static string PathFor(string prefix, string id)
    {
        return string.IsNullOrWhiteSpace(id) ? prefix : $"{prefix}.{id}";
    }

    private static ModelValidationException Error(string path, string code, string message)
    {
        return new ModelValidationException(path, code, message);
    }
}
