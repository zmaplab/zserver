using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using Xunit;
using ZMap;
using ZMap.Model;

namespace ZServer.Tests;

/// <summary>
/// 验证 V2 领域模型的不可变性、静态校验路径与可见范围语义。
/// </summary>
public class ModelCoreTests
{
    /// <summary>合法资源分组通过校验。</summary>
    [Fact]
    public void ValidResourceGroupPasses()
    {
        ModelValidation.ValidateResourceGroup(new ResourceGroupDefinition
        {
            Id = "main",
            Name = "Main"
        });
    }

    /// <summary>资源分组名称为空时报告字段路径。</summary>
    [Fact]
    public void ResourceGroupWithoutNameReportsPath()
    {
        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateResourceGroup(new ResourceGroupDefinition { Id = "main" }));

        Assert.Equal("resourceGroups.main.name", exception.Path);
        Assert.Equal("required", exception.Code);
    }

    /// <summary>资源分组标识为空时报告字段路径。</summary>
    [Fact]
    public void ResourceGroupWithoutIdReportsPath()
    {
        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateResourceGroup(new ResourceGroupDefinition { Name = "Main" }));

        Assert.Equal("resourceGroups.id", exception.Path);
        Assert.Equal("required", exception.Code);
    }

    /// <summary>合法连接档案通过校验，端口、池与超时边界可用。</summary>
    [Fact]
    public void ValidConnectionProfilePasses()
    {
        ModelValidation.ValidateConnectionProfile(CreateProfile());
    }

    /// <summary>端口越界时报告连接档案字段路径。</summary>
    [Fact]
    public void ConnectionProfilePortOutOfRangeReportsPath()
    {
        var profile = CreateProfile() with { Port = 70000 };

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateConnectionProfile(profile));

        Assert.Equal("connectionProfiles.db.port", exception.Path);
        Assert.Equal("range", exception.Code);
    }

    /// <summary>最小池大小大于最大池大小时拒绝。</summary>
    [Fact]
    public void ConnectionProfilePoolRangeIsValidated()
    {
        var profile = CreateProfile() with
        {
            Pooling = new PoolingOptions { MinPoolSize = 10, MaxPoolSize = 5 }
        };

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateConnectionProfile(profile));

        Assert.Equal("connectionProfiles.db.pooling", exception.Path);
        Assert.Equal("range", exception.Code);
    }

    /// <summary>非正超时被拒绝并报告具体字段。</summary>
    [Fact]
    public void ConnectionProfileNonPositiveTimeoutIsRejected()
    {
        var profile = CreateProfile() with { ConnectionTimeout = TimeSpan.Zero };

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateConnectionProfile(profile));

        Assert.Equal("connectionProfiles.db.connectionTimeout", exception.Path);
    }

    /// <summary>连接档案缺少必填字段时报告各自配置路径。</summary>
    [Theory]
    [InlineData("provider")]
    [InlineData("host")]
    [InlineData("database")]
    [InlineData("username")]
    [InlineData("passwordSecretRef")]
    public void ConnectionProfileRequiredFieldsReportPath(string field)
    {
        var profile = field switch
        {
            "provider" => CreateProfile() with { Provider = null },
            "host" => CreateProfile() with { Host = " " },
            "database" => CreateProfile() with { Database = null },
            "username" => CreateProfile() with { Username = null },
            _ => CreateProfile() with { PasswordSecretRef = null }
        };

        AssertValidationError(() => ModelValidation.ValidateConnectionProfile(profile),
            $"connectionProfiles.db.{field}", "required");
    }

    /// <summary>不支持的 SSL 模式被拒绝。</summary>
    [Fact]
    public void ConnectionProfileUnsupportedSslModeIsRejected()
    {
        var profile = CreateProfile() with { SslMode = "Bogus" };

        AssertValidationError(() => ModelValidation.ValidateConnectionProfile(profile),
            "connectionProfiles.db.sslMode", "invalid");
    }

    /// <summary>负的最小连接池大小被拒绝。</summary>
    [Fact]
    public void ConnectionProfileNegativeMinPoolSizeIsRejected()
    {
        var profile = CreateProfile() with { Pooling = new PoolingOptions { MinPoolSize = -1 } };

        AssertValidationError(() => ModelValidation.ValidateConnectionProfile(profile),
            "connectionProfiles.db.pooling.minPoolSize", "range");
    }

    /// <summary>附加连接选项的值不得为空。</summary>
    [Fact]
    public void ConnectionProfileOptionValueMustNotBeEmpty()
    {
        var profile = CreateProfile() with
        {
            Options = ImmutableDictionary<string, string>.Empty.Add("Timeout", " ")
        };

        AssertValidationError(() => ModelValidation.ValidateConnectionProfile(profile),
            "connectionProfiles.db.options.Timeout", "invalid");
    }

    /// <summary>连接档案不暴露密码属性，默认文本不含密码引用值。</summary>
    [Fact]
    public void ConnectionProfileDoesNotExposePassword()
    {
        var profile = CreateProfile() with { PasswordSecretRef = "super-secret-value" };

        Assert.Null(typeof(ConnectionProfileDefinition).GetProperty("Password",
            BindingFlags.Public | BindingFlags.Instance));
        Assert.DoesNotContain("super-secret-value", profile.ToString());
    }

    /// <summary>合法远程端点档案通过校验。</summary>
    [Fact]
    public void ValidRemoteEndpointProfilePasses()
    {
        ModelValidation.ValidateRemoteEndpointProfile(CreateRemoteProfile());
    }

    /// <summary>相对地址被拒绝。</summary>
    [Fact]
    public void RemoteEndpointRelativeUriIsRejected()
    {
        var profile = CreateRemoteProfile() with { BaseUri = new Uri("/tiles", UriKind.Relative) };

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateRemoteEndpointProfile(profile));

        Assert.Equal("remoteEndpointProfiles.remote.baseUri", exception.Path);
        Assert.Equal("invalid", exception.Code);
    }

    /// <summary>请求头包含换行时被拒绝。</summary>
    [Fact]
    public void RemoteEndpointHeaderLineBreakIsRejected()
    {
        var profile = CreateRemoteProfile() with
        {
            Headers = ImmutableDictionary<string, string>.Empty.Add("X-Token", "a\r\nb")
        };

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateRemoteEndpointProfile(profile));

        Assert.Equal("remoteEndpointProfiles.remote.headers.X-Token", exception.Path);
    }

    /// <summary>非 http/https 的绝对基地址被拒绝。</summary>
    [Fact]
    public void RemoteEndpointNonHttpSchemeIsRejected()
    {
        var profile = CreateRemoteProfile() with { BaseUri = new Uri("ftp://tiles.example.org") };

        AssertValidationError(() => ModelValidation.ValidateRemoteEndpointProfile(profile),
            "remoteEndpointProfiles.remote.baseUri", "invalid");
    }

    /// <summary>每个服务器的最大连接数必须为正。</summary>
    [Fact]
    public void RemoteEndpointMaxConnectionsMustBePositive()
    {
        var profile = CreateRemoteProfile() with { MaxConnectionsPerServer = 0 };

        AssertValidationError(() => ModelValidation.ValidateRemoteEndpointProfile(profile),
            "remoteEndpointProfiles.remote.maxConnectionsPerServer", "range");
    }

    /// <summary>重试次数必须至少为一次。</summary>
    [Fact]
    public void RemoteEndpointRetryAttemptsMustBePositive()
    {
        var profile = CreateRemoteProfile() with { RetryPolicy = new RemoteRetryPolicy { MaxAttempts = 0 } };

        AssertValidationError(() => ModelValidation.ValidateRemoteEndpointProfile(profile),
            "remoteEndpointProfiles.remote.retryPolicy.maxAttempts", "range");
    }

    /// <summary>首次重试延迟不得为负。</summary>
    [Fact]
    public void RemoteEndpointRetryDelayMustNotBeNegative()
    {
        var profile = CreateRemoteProfile() with
        {
            RetryPolicy = new RemoteRetryPolicy { InitialDelay = TimeSpan.FromMilliseconds(-1) }
        };

        AssertValidationError(() => ModelValidation.ValidateRemoteEndpointProfile(profile),
            "remoteEndpointProfiles.remote.retryPolicy.initialDelay", "range");
    }

    /// <summary>缓存关闭时忽略 TTL，允许保留旧的零值配置。</summary>
    [Fact]
    public void RemoteCacheTtlIsIgnoredWhenDisabled()
    {
        var profile = CreateRemoteProfile() with
        {
            CachePolicy = new RemoteCachePolicy { Enabled = false, Ttl = TimeSpan.Zero }
        };

        ModelValidation.ValidateRemoteEndpointProfile(profile);
    }

    /// <summary>缓存启用时 TTL 必须为正。</summary>
    [Fact]
    public void RemoteCacheTtlMustBePositiveWhenEnabled()
    {
        var profile = CreateRemoteProfile() with
        {
            CachePolicy = new RemoteCachePolicy { Enabled = true, Ttl = TimeSpan.Zero }
        };

        AssertValidationError(() => ModelValidation.ValidateRemoteEndpointProfile(profile),
            "remoteEndpointProfiles.remote.cachePolicy.ttl", "range");
    }

    /// <summary>诊断文本不包含认证引用、请求头值、代理凭据或基地址用户信息。</summary>
    [Fact]
    public void RemoteEndpointToStringRedactsSecrets()
    {
        var profile = CreateRemoteProfile() with
        {
            BaseUri = new Uri("https://user:pass@tiles.example.org/wmts?token=abc"),
            Authentication = new RemoteAuthentication { Scheme = "Bearer", SecretRef = "REMOTE_TOKEN_REF" },
            Headers = ImmutableDictionary<string, string>.Empty.Add("Authorization", "Bearer header-secret"),
            Proxy = "http://user:pass@proxy.example.org"
        };

        var text = profile.ToString();

        Assert.DoesNotContain("REMOTE_TOKEN_REF", text);
        Assert.DoesNotContain("header-secret", text);
        Assert.DoesNotContain("user:pass", text);
        Assert.DoesNotContain("token=abc", text);
        Assert.Contains("Bearer", text);
    }

    /// <summary>认证对象的诊断文本不包含密钥引用值。</summary>
    [Fact]
    public void RemoteAuthenticationToStringRedactsSecretReference()
    {
        var authentication = new RemoteAuthentication { Scheme = "Bearer", SecretRef = "REMOTE_TOKEN_REF" };

        Assert.DoesNotContain("REMOTE_TOKEN_REF", authentication.ToString());
    }

    /// <summary>合法数据库数据集通过校验。</summary>
    [Fact]
    public void ValidDatabaseSourcePasses()
    {
        ModelValidation.ValidateSource(CreateDatabaseSource());
    }

    /// <summary>数据库数据集缺少连接档案时报告路径。</summary>
    [Fact]
    public void DatabaseSourceWithoutProfileReportsPath()
    {
        var source = CreateDatabaseSource() with { ConnectionProfileId = null };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateSource(source));

        Assert.Equal("sources.roads.profile", exception.Path);
        Assert.Equal("required", exception.Code);
    }

    /// <summary>源 SRID 非正数时拒绝。</summary>
    [Fact]
    public void SourceSridMustBePositive()
    {
        var source = CreateDatabaseSource() with { SourceSrid = 0 };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateSource(source));

        Assert.Equal("sources.roads.sourceSrid", exception.Path);
        Assert.Equal("range", exception.Code);
    }

    /// <summary>数据库数据集缺少表或视图时报告路径。</summary>
    [Fact]
    public void DatabaseSourceWithoutTableReportsPath()
    {
        var source = CreateDatabaseSource() with { TableOrView = " " };

        AssertValidationError(() => ModelValidation.ValidateSource(source),
            "sources.roads.tableOrView", "required");
    }

    /// <summary>文件数据集缺少路径或格式时报告路径。</summary>
    [Theory]
    [InlineData("uri", "sources.roads.uri")]
    [InlineData("format", "sources.roads.format")]
    public void FileSourceRequiredFieldsReportPath(string field, string expectedPath)
    {
        var source = CreateFileSource();
        source = field == "uri" ? source with { Uri = null } : source with { Format = null };

        AssertValidationError(() => ModelValidation.ValidateSource(source), expectedPath, "required");
    }

    /// <summary>XYZ 数据源只要求格式，允许空图层与样式。</summary>
    [Fact]
    public void XyzSourceRequiresFormatOnly()
    {
        var source = new RemoteSourceDefinition
        {
            Id = "xyz",
            Name = "XYZ",
            EndpointProfileId = "remote",
            Protocol = RemoteSourceProtocol.Xyz,
            Format = "png",
            SourceSrid = 3857
        };

        ModelValidation.ValidateSource(source);
    }

    /// <summary>XYZ 数据源缺少格式时报告路径。</summary>
    [Fact]
    public void XyzSourceWithoutFormatIsRejected()
    {
        var source = new RemoteSourceDefinition
        {
            Id = "xyz",
            Name = "XYZ",
            EndpointProfileId = "remote",
            Protocol = RemoteSourceProtocol.Xyz
        };

        AssertValidationError(() => ModelValidation.ValidateSource(source),
            "sources.xyz.format", "required");
    }

    /// <summary>WMS 数据源声明 SRID 后通过校验。</summary>
    [Fact]
    public void WmsSourceWithSridPasses()
    {
        var source = new RemoteSourceDefinition
        {
            Id = "wms",
            Name = "WMS",
            EndpointProfileId = "remote",
            Protocol = RemoteSourceProtocol.Wms,
            Layer = "base",
            Format = "png",
            SourceSrid = 4326
        };

        ModelValidation.ValidateSource(source);
    }

    /// <summary>未定义的远端协议被拒绝。</summary>
    [Fact]
    public void RemoteSourceUnknownProtocolIsRejected()
    {
        var source = new RemoteSourceDefinition
        {
            Id = "remote",
            Name = "Remote",
            EndpointProfileId = "remote",
            Protocol = (RemoteSourceProtocol)99,
            Format = "png"
        };

        AssertValidationError(() => ModelValidation.ValidateSource(source),
            "sources.remote.protocol", "invalid");
    }

    /// <summary>WMTS 数据源缺少矩阵集时拒绝。</summary>
    [Fact]
    public void WmtsSourceRequiresMatrixSet()
    {
        var source = new RemoteSourceDefinition
        {
            Id = "remote",
            Name = "Remote",
            EndpointProfileId = "remote",
            Protocol = RemoteSourceProtocol.Wmts,
            Layer = "base",
            Style = "default",
            Format = "png"
        };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateSource(source));

        Assert.Equal("sources.remote.matrixSet", exception.Path);
    }

    /// <summary>WMS 数据源必须显式声明 SRID。</summary>
    [Fact]
    public void WmsSourceRequiresSrid()
    {
        var source = new RemoteSourceDefinition
        {
            Id = "remote",
            Name = "Remote",
            EndpointProfileId = "remote",
            Protocol = RemoteSourceProtocol.Wms,
            Layer = "base",
            Format = "png"
        };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateSource(source));

        Assert.Equal("sources.remote.sourceSrid", exception.Path);
        Assert.Equal("required", exception.Code);
    }

    /// <summary>合法发现结果通过校验。</summary>
    [Fact]
    public void ValidSourceInfoPasses()
    {
        ModelValidation.ValidateSourceInfo(CreateSourceInfo());
    }

    /// <summary>缺失的发现元数据按未知处理，允许空字段集合。</summary>
    [Fact]
    public void SourceInfoAllowsUnknownMetadata()
    {
        var info = new SourceInfo
        {
            Fields = [],
            Format = "cog"
        };

        ModelValidation.ValidateSourceInfo(info);
    }

    /// <summary>字段重名被拒绝。</summary>
    [Fact]
    public void SourceInfoDuplicateFieldsAreRejected()
    {
        var info = CreateSourceInfo() with
        {
            Fields =
            [
                new SourceField { Name = "id", Type = "int" },
                new SourceField { Name = "id", Type = "int" }
            ]
        };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateSourceInfo(info));

        Assert.Equal("sourceInfo.fields", exception.Path);
        Assert.Equal("duplicate", exception.Code);
    }

    /// <summary>字段数组未初始化时拒绝，避免调用方误用 default。</summary>
    [Fact]
    public void SourceInfoDefaultFieldsAreRejected()
    {
        var info = CreateSourceInfo() with { Fields = default };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateSourceInfo(info));

        Assert.Equal("sourceInfo.fields", exception.Path);
        Assert.Equal("required", exception.Code);
    }

    /// <summary>源 SRID 必须为正。</summary>
    [Fact]
    public void SourceInfoSridMustBePositive()
    {
        var info = CreateSourceInfo() with { Srid = 0 };

        AssertValidationError(() => ModelValidation.ValidateSourceInfo(info),
            "sourceInfo.srid", "range");
    }

    /// <summary>栅格波段数必须为正。</summary>
    [Fact]
    public void SourceInfoBandsMustBePositive()
    {
        var info = CreateSourceInfo() with { Bands = 0 };

        AssertValidationError(() => ModelValidation.ValidateSourceInfo(info),
            "sourceInfo.bands", "range");
    }

    /// <summary>退化或非有限的范围被拒绝。</summary>
    [Theory]
    [InlineData(0, 0, 0, 1)]
    [InlineData(0, 0, 1, 0)]
    public void SourceInfoExtentMustBeValid(double minX, double minY, double maxX, double maxY)
    {
        var info = CreateSourceInfo() with { Extent = new ModelExtent(minX, minY, maxX, maxY) };

        AssertValidationError(() => ModelValidation.ValidateSourceInfo(info),
            "sourceInfo.extent", "range");
    }

    /// <summary>未定义的几何类型被拒绝。</summary>
    [Fact]
    public void SourceInfoUndefinedGeometryTypeIsRejected()
    {
        var info = CreateSourceInfo() with { GeometryType = (SourceGeometryType)99 };

        AssertValidationError(() => ModelValidation.ValidateSourceInfo(info),
            "sourceInfo.geometryType", "invalid");
    }

    /// <summary>数据格式必须非空。</summary>
    [Fact]
    public void SourceInfoFormatIsRequired()
    {
        var info = CreateSourceInfo() with { Format = null };

        AssertValidationError(() => ModelValidation.ValidateSourceInfo(info),
            "sourceInfo.format", "required");
    }

    /// <summary>字段名或字段类型不得为空。</summary>
    [Theory]
    [InlineData("name", "sourceInfo.fields[0].name")]
    [InlineData("type", "sourceInfo.fields[0].type")]
    public void SourceInfoFieldNameAndTypeAreRequired(string field, string expectedPath)
    {
        var sourceField = field == "name"
            ? new SourceField { Name = " ", Type = "int" }
            : new SourceField { Name = "id", Type = null };
        var info = CreateSourceInfo() with { Fields = [sourceField] };

        AssertValidationError(() => ModelValidation.ValidateSourceInfo(info), expectedPath, "required");
    }

    /// <summary>合法数据绑定通过校验。</summary>
    [Fact]
    public void ValidLayerDataBindingPasses()
    {
        ModelValidation.ValidateLayerDataBinding(CreateBinding());
    }

    /// <summary>数据绑定的不可变数组按内容参与记录相等性和哈希计算。</summary>
    [Fact]
    public void LayerDataBindingEqualityUsesCollectionContents()
    {
        var first = CreateBinding() with
        {
            Fields = ["name", "status"],
            Buffers =
            [
                new BufferRule
                {
                    VisibleLimit = new VisibleLimit(VisibleLimitUnits.Matrix, 0, 10),
                    Size = 64
                }
            ]
        };
        var second = CreateBinding() with
        {
            Fields = ["name", "status"],
            Buffers =
            [
                new BufferRule
                {
                    VisibleLimit = new VisibleLimit(VisibleLimitUnits.Matrix, 0, 10),
                    Size = 64
                }
            ]
        };

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    /// <summary>数据源元数据的字段列表按内容参与记录相等性和哈希计算。</summary>
    [Fact]
    public void SourceInfoEqualityUsesFieldContents()
    {
        var first = CreateSourceInfo() with
        {
            Fields =
            [
                new SourceField { Name = "id", Type = "int" },
                new SourceField { Name = "name", Type = "text" }
            ]
        };
        var second = CreateSourceInfo() with
        {
            Fields =
            [
                new SourceField { Name = "id", Type = "int" },
                new SourceField { Name = "name", Type = "text" }
            ]
        };

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, second with
        {
            Fields =
            [
                new SourceField { Name = "name", Type = "text" },
                new SourceField { Name = "id", Type = "int" }
            ]
        });
    }

    /// <summary>图层定义的不可变集合按内容参与记录相等性和哈希计算。</summary>
    [Fact]
    public void LayerDefinitionEqualityUsesCollectionContents()
    {
        var first = CreateLayer("roads") with
        {
            AvailableStyles = ["day", "night"],
            Services = ImmutableHashSet.Create(ServiceType.WMS, ServiceType.WMTS)
        };
        var second = CreateLayer("roads") with
        {
            AvailableStyles = ["day", "night"],
            Services = ImmutableHashSet.Create(ServiceType.WMTS, ServiceType.WMS)
        };

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, second with { AvailableStyles = ["night", "day"] });
        Assert.NotEqual(first, second with { Services = ImmutableHashSet.Create(ServiceType.WMS) });
    }

    /// <summary>空字段集合与空缓冲列表合法，表示不限制字段且不扩大读取范围。</summary>
    [Fact]
    public void DataBindingAllowsUnrestrictedFieldsAndNoBuffers()
    {
        var binding = new LayerDataBinding
        {
            SourceId = "roads",
            QueryOptions = new QueryOptions()
        };

        ModelValidation.ValidateLayerDataBinding(binding);
    }

    /// <summary>数据绑定缺少数据源标识时报告路径。</summary>
    [Fact]
    public void DataBindingRequiresSourceId()
    {
        var binding = CreateBinding() with { SourceId = null };

        AssertValidationError(() => ModelValidation.ValidateLayerDataBinding(binding),
            "layerDataBinding.sourceId", "required");
    }

    /// <summary>字段或缓冲数组未初始化时拒绝，避免误用 default。</summary>
    [Fact]
    public void DataBindingDefaultCollectionsAreRejected()
    {
        var fields = CreateBinding() with { Fields = default };
        var buffers = CreateBinding() with { Buffers = default };

        AssertValidationError(() => ModelValidation.ValidateLayerDataBinding(fields),
            "layerDataBinding.fields", "required");
        AssertValidationError(() => ModelValidation.ValidateLayerDataBinding(buffers),
            "layerDataBinding.buffers", "required");
    }

    /// <summary>字段白名单不得包含空项。</summary>
    [Fact]
    public void DataBindingFieldsMustNotContainBlankNames()
    {
        var binding = CreateBinding() with { Fields = ["name", " "] };

        AssertValidationError(() => ModelValidation.ValidateLayerDataBinding(binding),
            "layerDataBinding.fields[1]", "invalid");
    }

    /// <summary>查询选项不得缺少。</summary>
    [Fact]
    public void QueryOptionsAreRequired()
    {
        var binding = CreateBinding() with { QueryOptions = null };

        AssertValidationError(() => ModelValidation.ValidateLayerDataBinding(binding),
            "layerDataBinding.queryOptions", "required");
    }

    /// <summary>最大要素数必须为正。</summary>
    [Fact]
    public void QueryOptionsMaxFeaturesMustBePositive()
    {
        var binding = CreateBinding() with { QueryOptions = new QueryOptions { MaxFeatures = 0 } };

        AssertValidationError(() => ModelValidation.ValidateLayerDataBinding(binding),
            "layerDataBinding.queryOptions.maxFeatures", "range");
    }

    /// <summary>查询超时必须为正。</summary>
    [Fact]
    public void QueryOptionsTimeoutMustBePositive()
    {
        var binding = CreateBinding() with { QueryOptions = new QueryOptions { Timeout = TimeSpan.Zero } };

        AssertValidationError(() => ModelValidation.ValidateLayerDataBinding(binding),
            "layerDataBinding.queryOptions.timeout", "range");
    }

    /// <summary>缓冲规则的可见范围被校验并包含规则索引。</summary>
    [Fact]
    public void BufferVisibleLimitIsValidated()
    {
        var binding = CreateBinding() with
        {
            Buffers =
            [
                new BufferRule
                {
                    VisibleLimit = new VisibleLimit(VisibleLimitUnits.Matrix, -1, 10),
                    Size = 16
                }
            ]
        };

        AssertValidationError(() => ModelValidation.ValidateLayerDataBinding(binding, "layers.roads.dataBinding"),
            "layers.roads.dataBinding.buffers[0].visibleLimit.min", "range");
    }

    /// <summary>重复字段被拒绝。</summary>
    [Fact]
    public void DuplicateBindingFieldsAreRejected()
    {
        var binding = CreateBinding() with { Fields = ["name", "name"] };

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateLayerDataBinding(binding));

        Assert.Equal("layerDataBinding.fields", exception.Path);
        Assert.Equal("duplicate", exception.Code);
    }

    /// <summary>负缓冲大小被拒绝并包含规则索引。</summary>
    [Fact]
    public void NegativeBufferSizeIsRejected()
    {
        var binding = CreateBinding() with
        {
            Buffers =
            [
                new BufferRule
                {
                    VisibleLimit = VisibleLimit.Unbounded(VisibleLimitUnits.Matrix), Size = -1
                }
            ]
        };

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateLayerDataBinding(binding, "layers.roads.dataBinding"));

        Assert.Equal("layers.roads.dataBinding.buffers[0].size", exception.Path);
        Assert.Equal("range", exception.Code);
    }

    /// <summary>排序表达式只允许受控字段与方向。</summary>
    [Theory]
    [InlineData("roads name asc")]
    [InlineData("name; drop table")]
    [InlineData("name asc,")]
    public void UnsupportedOrderByIsRejected(string orderBy)
    {
        var binding = CreateBinding() with { QueryOptions = new QueryOptions { OrderBy = orderBy } };

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateLayerDataBinding(binding));

        Assert.Equal("layerDataBinding.queryOptions.orderBy", exception.Path);
    }

    /// <summary>受控排序表达式允许大小写方向。</summary>
    [Theory]
    [InlineData("name")]
    [InlineData("name ASC")]
    [InlineData("name desc, id asc")]
    public void SupportedOrderByPasses(string orderBy)
    {
        var binding = CreateBinding() with { QueryOptions = new QueryOptions { OrderBy = orderBy } };

        ModelValidation.ValidateLayerDataBinding(binding);
    }

    /// <summary>合法图层定义通过校验。</summary>
    [Fact]
    public void ValidLayerPasses()
    {
        ModelValidation.ValidateLayer(CreateLayer("roads"));
    }

    /// <summary>图层缺少名称或资源分组时报告路径。</summary>
    [Theory]
    [InlineData("name")]
    [InlineData("resourceGroupId")]
    public void LayerRequiredFieldsReportPath(string field)
    {
        var layer = field == "name"
            ? CreateLayer("roads") with { Name = " " }
            : CreateLayer("roads") with { ResourceGroupId = null };

        AssertValidationError(() => ModelValidation.ValidateLayer(layer),
            $"layers.roads.{field}", "required");
    }

    /// <summary>图层缺少数据绑定时报告路径。</summary>
    [Fact]
    public void LayerRequiresDataBinding()
    {
        var layer = CreateLayer("roads") with { DataBinding = null };

        AssertValidationError(() => ModelValidation.ValidateLayer(layer),
            "layers.roads.dataBinding", "required");
    }

    /// <summary>发布样式数组未初始化时拒绝。</summary>
    [Fact]
    public void LayerAvailableStylesMustBeInitialized()
    {
        var layer = CreateLayer("roads") with { AvailableStyles = default };

        AssertValidationError(() => ModelValidation.ValidateLayer(layer),
            "layers.roads.availableStyles", "required");
    }

    /// <summary>发布样式标识不得重复。</summary>
    [Fact]
    public void AvailableStylesMustBeUnique()
    {
        var layer = CreateLayer("roads") with
        {
            AvailableStyles = ["roads-default", "roads-default"]
        };

        AssertValidationError(() => ModelValidation.ValidateLayer(layer),
            "layers.roads.availableStyles", "duplicate");
    }

    /// <summary>发布样式标识不得为空。</summary>
    [Fact]
    public void AvailableStylesMustNotContainEmptyIds()
    {
        var layer = CreateLayer("roads") with
        {
            AvailableStyles = ["roads-default", " "]
        };

        AssertValidationError(() => ModelValidation.ValidateLayer(layer),
            "layers.roads.availableStyles[1]", "invalid");
    }

    /// <summary>默认样式标识不得为空。</summary>
    [Fact]
    public void DefaultStyleIsRequired()
    {
        var layer = CreateLayer("roads") with { DefaultStyleSheetId = null };

        AssertValidationError(() => ModelValidation.ValidateLayer(layer),
            "layers.roads.defaultStyle", "required");
    }

    /// <summary>图层范围必须有限且非退化。</summary>
    [Fact]
    public void LayerInvalidEnvelopeIsRejected()
    {
        var layer = CreateLayer("roads") with { Envelope = new ModelExtent(10, 0, 0, 1) };

        AssertValidationError(() => ModelValidation.ValidateLayer(layer),
            "layers.roads.envelope", "range");
    }

    /// <summary>图层可见范围被校验。</summary>
    [Fact]
    public void LayerInvalidVisibleLimitIsRejected()
    {
        var layer = CreateLayer("roads") with
        {
            VisibleLimit = new VisibleLimit(VisibleLimitUnits.Scale, -1, 10)
        };

        AssertValidationError(() => ModelValidation.ValidateLayer(layer),
            "layers.roads.visibleLimit.min", "range");
    }

    /// <summary>未定义的服务类型被拒绝。</summary>
    [Fact]
    public void LayerUnsupportedServiceTypeIsRejected()
    {
        var layer = CreateLayer("roads") with
        {
            Services = ImmutableHashSet<ServiceType>.Empty.Add((ServiceType)99)
        };

        AssertValidationError(() => ModelValidation.ValidateLayer(layer),
            "layers.roads.services", "invalid");
    }

    /// <summary>默认样式不在发布列表时拒绝。</summary>
    [Fact]
    public void DefaultStyleMustBePublished()
    {
        var layer = CreateLayer("roads") with { DefaultStyleSheetId = "missing" };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateLayer(layer));

        Assert.Equal("layers.roads.defaultStyle", exception.Path);
        Assert.Equal("invalid", exception.Code);
    }

    /// <summary>发布样式列表为空时拒绝。</summary>
    [Fact]
    public void AvailableStylesMustNotBeEmpty()
    {
        var layer = CreateLayer("roads") with { AvailableStyles = [], DefaultStyleSheetId = null };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateLayer(layer));

        Assert.Equal("layers.roads.availableStyles", exception.Path);
        Assert.Equal("required", exception.Code);
    }

    /// <summary>服务集合为 null 时拒绝，空集合表示不限制。</summary>
    [Fact]
    public void ServicesMustBeInitialized()
    {
        var layer = CreateLayer("roads") with { Services = null };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateLayer(layer));

        Assert.Equal("layers.roads.services", exception.Path);
        Assert.Equal("required", exception.Code);
    }

    /// <summary>合法图层组通过校验。</summary>
    [Fact]
    public void ValidLayerGroupPasses()
    {
        ModelValidation.ValidateLayerGroup(CreateGroup("group", "roads"));
    }

    /// <summary>独立集合的图层组按列表顺序与协议集合内容比较。</summary>
    [Fact]
    public void LayerGroupEqualityUsesCollectionContents()
    {
        var first = CreateGroup("group", "roads", "water") with
        {
            CoordinateSystems = [4326, 3857],
            Services = ImmutableHashSet.Create(ServiceType.WMS, ServiceType.WMTS)
        };
        var second = CreateGroup("group", "roads", "water") with
        {
            CoordinateSystems = [4326, 3857],
            Services = ImmutableHashSet.Create(ServiceType.WMTS, ServiceType.WMS)
        };

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, second with { LayerIds = ["water", "roads"] });
        Assert.NotEqual(first, second with { CoordinateSystems = [3857, 4326] });
        Assert.NotEqual(first, second with { Services = ImmutableHashSet.Create(ServiceType.WMS) });
        Assert.NotEqual(first, second with { Services = null });
        Assert.NotEqual(first, second with { LayerIds = default });
        _ = (second with { LayerIds = default, CoordinateSystems = default }).GetHashCode();
    }

    /// <summary>图层组缺少名称或资源分组时报告路径。</summary>
    [Theory]
    [InlineData("name")]
    [InlineData("resourceGroupId")]
    public void LayerGroupRequiredFieldsReportPath(string field)
    {
        var group = field == "name"
            ? CreateGroup("group", "roads") with { Name = null }
            : CreateGroup("group", "roads") with { ResourceGroupId = " " };

        AssertValidationError(() => ModelValidation.ValidateLayerGroup(group),
            $"layerGroups.group.{field}", "required");
    }

    /// <summary>成员列表为 default 时按未初始化拒绝。</summary>
    [Fact]
    public void LayerGroupDefaultMembersAreRejected()
    {
        var group = CreateGroup("group", "roads") with { LayerIds = default };

        AssertValidationError(() => ModelValidation.ValidateLayerGroup(group),
            "layerGroups.group.layers", "required");
    }

    /// <summary>成员标识不得为空。</summary>
    [Fact]
    public void LayerGroupBlankMemberIsRejected()
    {
        var group = CreateGroup("group", "roads") with { LayerIds = ["roads", " "] };

        AssertValidationError(() => ModelValidation.ValidateLayerGroup(group),
            "layerGroups.group.layers[1]", "invalid");
    }

    /// <summary>服务集合未初始化时拒绝。</summary>
    [Fact]
    public void LayerGroupServicesMustBeInitialized()
    {
        var group = CreateGroup("group", "roads") with { Services = null };

        AssertValidationError(() => ModelValidation.ValidateLayerGroup(group),
            "layerGroups.group.services", "required");
    }

    /// <summary>组范围必须有限且非退化。</summary>
    [Fact]
    public void LayerGroupInvalidEnvelopeIsRejected()
    {
        var group = CreateGroup("group", "roads") with { Envelope = new ModelExtent(0, 0, 0, 1) };

        AssertValidationError(() => ModelValidation.ValidateLayerGroup(group),
            "layerGroups.group.envelope", "range");
    }

    /// <summary>坐标系统标识必须为正。</summary>
    [Fact]
    public void LayerGroupCoordinateSystemsMustBePositive()
    {
        var group = CreateGroup("group", "roads") with { CoordinateSystems = [0] };

        AssertValidationError(() => ModelValidation.ValidateLayerGroup(group),
            "layerGroups.group.coordinateSystems[0]", "range");
    }

    /// <summary>组可见范围被校验。</summary>
    [Fact]
    public void LayerGroupInvalidVisibleLimitIsRejected()
    {
        var group = CreateGroup("group", "roads") with
        {
            VisibleLimit = new VisibleLimit(VisibleLimitUnits.Matrix, 5, 2)
        };

        AssertValidationError(() => ModelValidation.ValidateLayerGroup(group),
            "layerGroups.group.visibleLimit", "range");
    }

    /// <summary>成员列表为空时拒绝。</summary>
    [Fact]
    public void LayerGroupRequiresMembers()
    {
        var group = CreateGroup("group", "roads") with { LayerIds = [] };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateLayerGroup(group));

        Assert.Equal("layerGroups.group.layers", exception.Path);
        Assert.Equal("required", exception.Code);
    }

    /// <summary>重复坐标系统被拒绝。</summary>
    [Fact]
    public void LayerGroupDuplicateCoordinateSystemsAreRejected()
    {
        var group = CreateGroup("group", "roads") with { CoordinateSystems = [4326, 4326] };

        var exception = Assert.Throws<ModelValidationException>(() => ModelValidation.ValidateLayerGroup(group));

        Assert.Equal("layerGroups.group.coordinateSystems", exception.Path);
        Assert.Equal("duplicate", exception.Code);
    }

    /// <summary>跨资源分组重名被拒绝，错误指向后出现的图层定义。</summary>
    [Fact]
    public void DuplicateLayerNamesAcrossGroupsAreRejected()
    {
        var first = CreateLayer("roads", "group-a");
        var second = CreateLayer("roads", "group-b") with { Id = "roads-copy" };

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateUniqueLayerNames([first, second]));

        Assert.Equal("layers.roads-copy.name", exception.Path);
        Assert.Equal("duplicate", exception.Code);
        Assert.Contains("roads", exception.Message);
    }

    /// <summary>名称唯一的图层集合通过图级校验。</summary>
    [Fact]
    public void UniqueLayerNamesPass()
    {
        ModelValidation.ValidateUniqueLayerNames([CreateLayer("roads"), CreateLayer("landuse")]);
    }

    /// <summary>图层组引用的图层都存在时通过。</summary>
    [Fact]
    public void LayerGroupReferencesResolve()
    {
        var group = CreateGroup("transport", "roads", "landuse");

        ModelValidation.ValidateLayerGroupReferences([group],
            [CreateLayer("roads"), CreateLayer("landuse")]);
    }

    /// <summary>图层组引用不存在的图层时拒绝。</summary>
    [Fact]
    public void LayerGroupReferenceMustExist()
    {
        var group = CreateGroup("group", "missing");

        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateLayerGroupReferences([group], [CreateLayer("roads")]));

        Assert.Equal("layerGroups.group.layers", exception.Path);
        Assert.Equal("invalid", exception.Code);
    }

    /// <summary>可见范围使用半开区间：包含下界、排除上界。</summary>
    [Fact]
    public void VisibleLimitUsesHalfOpenInterval()
    {
        var limit = new VisibleLimit(VisibleLimitUnits.Matrix, 1, 3);

        Assert.True(limit.IsVisible(1));
        Assert.True(limit.IsVisible(2.999));
        Assert.False(limit.IsVisible(3));
        Assert.False(limit.IsVisible(0.999));
        Assert.False(limit.IsVisible(double.NaN));
    }

    /// <summary>无界可见范围接受任意有限值。</summary>
    [Fact]
    public void UnboundedVisibleLimitAcceptsFiniteValues()
    {
        var limit = VisibleLimit.Unbounded(VisibleLimitUnits.Scale);

        Assert.True(limit.IsVisible(0));
        Assert.True(limit.IsVisible(double.MaxValue));
        Assert.False(limit.IsVisible(double.PositiveInfinity));
    }

    /// <summary>未定义的可见范围单位被拒绝。</summary>
    [Fact]
    public void VisibleLimitRejectsUndefinedUnits()
    {
        var limit = new VisibleLimit((VisibleLimitUnits)99, 0, 10);

        AssertValidationError(() => ModelValidation.ValidateVisibleLimit(limit, "layers.roads.visibleLimit"),
            "layers.roads.visibleLimit.units", "invalid");
    }

    /// <summary>可见范围下界不得为负。</summary>
    [Fact]
    public void VisibleLimitRejectsNegativeMinimum()
    {
        var limit = new VisibleLimit(VisibleLimitUnits.Scale, -1, 10);

        AssertValidationError(() => ModelValidation.ValidateVisibleLimit(limit, "layers.roads.visibleLimit"),
            "layers.roads.visibleLimit.min", "range");
    }

    /// <summary>可见范围下界不得为非有限值。</summary>
    [Fact]
    public void VisibleLimitRejectsNonFiniteMinimum()
    {
        var limit = new VisibleLimit(VisibleLimitUnits.Scale, double.NegativeInfinity, 10);

        AssertValidationError(() => ModelValidation.ValidateVisibleLimit(limit, "layers.roads.visibleLimit"),
            "layers.roads.visibleLimit.min", "range");
    }

    /// <summary>可见范围上界不得为负数。</summary>
    [Fact]
    public void VisibleLimitRejectsNegativeMaximum()
    {
        var limit = new VisibleLimit(VisibleLimitUnits.Matrix, null, -1);

        AssertValidationError(() => ModelValidation.ValidateVisibleLimit(limit, "layers.roads.visibleLimit"),
            "layers.roads.visibleLimit.max", "range");
    }

    /// <summary>零上界合法，仍保持上界不包含的语义。</summary>
    [Fact]
    public void VisibleLimitAcceptsZeroMaximum()
    {
        var limit = new VisibleLimit(VisibleLimitUnits.Matrix, null, 0);
        ModelValidation.ValidateVisibleLimit(limit, "layers.roads.visibleLimit");
        Assert.False(limit.IsVisible(0));
        Assert.True(limit.IsVisible(-1));
    }

    /// <summary>可见范围上界不得为非有限值。</summary>
    [Fact]
    public void VisibleLimitRejectsNonFiniteMaximum()
    {
        var limit = new VisibleLimit(VisibleLimitUnits.Scale, 0, double.PositiveInfinity);

        AssertValidationError(() => ModelValidation.ValidateVisibleLimit(limit, "layers.roads.visibleLimit"),
            "layers.roads.visibleLimit.max", "range");
    }

    /// <summary>零下界合法，表示从最小值开始包含。</summary>
    [Fact]
    public void VisibleLimitAcceptsZeroMinimum()
    {
        ModelValidation.ValidateVisibleLimit(new VisibleLimit(VisibleLimitUnits.Matrix, 0, 10),
            "layers.roads.visibleLimit");
    }

    /// <summary>无界可见范围通过校验。</summary>
    [Fact]
    public void UnboundedVisibleLimitPassesValidation()
    {
        ModelValidation.ValidateVisibleLimit(VisibleLimit.Unbounded(VisibleLimitUnits.Scale),
            "layers.roads.visibleLimit");
    }

    /// <summary>下界不小于上界时拒绝。</summary>
    [Fact]
    public void VisibleLimitRequiresAscendingBounds()
    {
        var exception = Assert.Throws<ModelValidationException>(() =>
            ModelValidation.ValidateVisibleLimit(new VisibleLimit(VisibleLimitUnits.Scale, 2, 2), "layers.roads.visibleLimit"));

        Assert.Equal("layers.roads.visibleLimit", exception.Path);
        Assert.Equal("range", exception.Code);
    }

    /// <summary>模型集合属性使用不可变类型，外部列表修改不影响已构造模型。</summary>
    [Fact]
    public void ModelCollectionsAreImmutable()
    {
        var fields = new List<string> { "name" };
        var binding = new LayerDataBinding
        {
            SourceId = "roads",
            Fields = [.. fields],
            QueryOptions = new QueryOptions()
        };
        fields.Add("secret");

        Assert.Equal(typeof(ImmutableArray<string>),
            typeof(LayerDataBinding).GetProperty(nameof(LayerDataBinding.Fields))!.PropertyType);
        Assert.Single(binding.Fields);
        Assert.Equal("name", binding.Fields[0]);
        Assert.Equal(typeof(ImmutableHashSet<ServiceType>),
            typeof(LayerDefinition).GetProperty(nameof(LayerDefinition.Services))!.PropertyType);
    }

    /// <summary>模型属性只暴露不可变集合，且所有公开设置器均为 init。</summary>
    [Fact]
    public void ModelTypesExposeOnlyImmutableCollectionsAndInitSetters()
    {
        var immutableCollections = new[]
        {
            typeof(ImmutableArray<>),
            typeof(ImmutableHashSet<>),
            typeof(ImmutableDictionary<,>)
        };

        foreach (var type in ModelTypes())
        {
            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            foreach (var property in properties)
            {
                var setter = property.SetMethod;
                Assert.True(setter == null || IsInitOnlySetter(setter),
                    $"{type.Name}.{property.Name} must not expose a mutable setter.");

                if (property.PropertyType == typeof(string) ||
                    !typeof(System.Collections.IEnumerable).IsAssignableFrom(property.PropertyType))
                {
                    continue;
                }

                var definition = property.PropertyType.IsGenericType
                    ? property.PropertyType.GetGenericTypeDefinition()
                    : property.PropertyType;
                Assert.Contains(definition, immutableCollections);
            }
        }
    }

    /// <summary>模型类型不引用宿主、HTTP 或绘图基础设施。</summary>
    [Fact]
    public void ModelTypesDoNotReferenceRuntimeInfrastructure()
    {
        var forbiddenNamespaces = new[]
        {
            "Microsoft.AspNetCore",
            "Microsoft.Extensions.DependencyInjection",
            "System.Net.Http",
            "SkiaSharp"
        };
        var forbiddenTypes = new[]
        {
            "System.IServiceProvider",
            "Microsoft.AspNetCore.Http.HttpContext",
            "System.Net.Http.IHttpClientFactory"
        };

        foreach (var type in ModelTypes())
        {
            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            foreach (var property in properties)
            {
                AssertDoesNotReference(property.PropertyType, forbiddenNamespaces, forbiddenTypes,
                    $"{type.Name}.{property.Name}");
            }

            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance |
                                         BindingFlags.Static | BindingFlags.DeclaredOnly);
            foreach (var method in methods)
            {
                AssertDoesNotReference(method.ReturnType, forbiddenNamespaces, forbiddenTypes,
                    $"{type.Name}.{method.Name} return");
                foreach (var parameter in method.GetParameters())
                {
                    AssertDoesNotReference(parameter.ParameterType, forbiddenNamespaces, forbiddenTypes,
                        $"{type.Name}.{method.Name}({parameter.Name})");
                }
            }
        }
    }

    private static IEnumerable<Type> ModelTypes()
    {
        return typeof(LayerDefinition).Assembly.GetTypes()
            .Where(type => type.Namespace == "ZMap.Model" && type.IsPublic);
    }

    private static bool IsInitOnlySetter(MethodInfo setter)
    {
        return setter.ReturnParameter.GetRequiredCustomModifiers()
            .Any(modifier => modifier == typeof(System.Runtime.CompilerServices.IsExternalInit));
    }

    private static void AssertDoesNotReference(Type type, IReadOnlyList<string> forbiddenNamespaces,
        IReadOnlyList<string> forbiddenTypes, string member)
    {
        foreach (var referenced in EnumerateTypes(type))
        {
            Assert.DoesNotContain(referenced.FullName, forbiddenTypes);
            foreach (var prefix in forbiddenNamespaces)
            {
                Assert.False(referenced.FullName?.StartsWith(prefix, StringComparison.Ordinal) == true,
                    $"{member} references {referenced.FullName}.");
            }
        }
    }

    private static IEnumerable<Type> EnumerateTypes(Type type)
    {
        if (type.IsArray)
        {
            var elementType = type.GetElementType();
            if (elementType != null)
            {
                foreach (var item in EnumerateTypes(elementType))
                {
                    yield return item;
                }
            }

            yield break;
        }

        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying != null)
        {
            type = underlying;
        }

        yield return type;
        if (!type.IsGenericType)
        {
            yield break;
        }

        foreach (var argument in type.GetGenericArguments())
        {
            foreach (var item in EnumerateTypes(argument))
            {
                yield return item;
            }
        }
    }

    private static void AssertValidationError(Action action, string expectedPath, string expectedCode)
    {
        var exception = Assert.Throws<ModelValidationException>(action);
        Assert.Equal(expectedPath, exception.Path);
        Assert.Equal(expectedCode, exception.Code);
    }

    private static ConnectionProfileDefinition CreateProfile()
    {
        return new ConnectionProfileDefinition
        {
            Id = "db",
            Provider = "postgis",
            Host = "localhost",
            Port = 5432,
            Database = "maps",
            Username = "reader",
            PasswordSecretRef = "DB_PASSWORD",
            Pooling = new PoolingOptions { Enabled = true, MinPoolSize = 0, MaxPoolSize = 20 },
            ConnectionTimeout = TimeSpan.FromSeconds(15),
            CommandTimeout = TimeSpan.FromSeconds(30),
            SslMode = "Require"
        };
    }

    private static RemoteEndpointProfileDefinition CreateRemoteProfile()
    {
        return new RemoteEndpointProfileDefinition
        {
            Id = "remote",
            BaseUri = new Uri("https://tiles.example.org/wmts"),
            RetryPolicy = new RemoteRetryPolicy { MaxAttempts = 2, InitialDelay = TimeSpan.FromMilliseconds(100) },
            CachePolicy = new RemoteCachePolicy { Enabled = true, Ttl = TimeSpan.FromMinutes(5) },
            RequestTimeout = TimeSpan.FromSeconds(30)
        };
    }

    private static DatabaseSourceDefinition CreateDatabaseSource()
    {
        return new DatabaseSourceDefinition
        {
            Id = "roads",
            Name = "Roads",
            ConnectionProfileId = "db",
            Schema = "public",
            TableOrView = "roads",
            GeometryColumn = "geom",
            IdColumn = "id",
            SourceSrid = 4326
        };
    }

    private static FileSourceDefinition CreateFileSource()
    {
        return new FileSourceDefinition
        {
            Id = "roads",
            Name = "Roads",
            Uri = "/data/roads.shp",
            Format = "shapefile",
            Encoding = "utf-8",
            SourceSrid = 4326
        };
    }

    private static SourceInfo CreateSourceInfo()
    {
        return new SourceInfo
        {
            Srid = 4326,
            Extent = new ModelExtent(-180, -90, 180, 90),
            GeometryType = SourceGeometryType.LineString,
            Fields = [new SourceField { Name = "id", Type = "int" }],
            Format = "postgis"
        };
    }

    private static LayerDataBinding CreateBinding()
    {
        return new LayerDataBinding
        {
            SourceId = "roads",
            Fields = ["name", "status"],
            Buffers =
            [
                new BufferRule
                {
                    VisibleLimit = new VisibleLimit(VisibleLimitUnits.Matrix, 0, 10),
                    Size = 64
                }
            ],
            QueryOptions = new QueryOptions { MaxFeatures = 1000, Timeout = TimeSpan.FromSeconds(10) }
        };
    }

    private static LayerDefinition CreateLayer(string id, string resourceGroupId = "main")
    {
        return new LayerDefinition
        {
            Id = id,
            Name = id,
            ResourceGroupId = resourceGroupId,
            DataBinding = CreateBinding(),
            AvailableStyles = [$"{id}-default"],
            DefaultStyleSheetId = $"{id}-default",
            Envelope = new ModelExtent(-180, -90, 180, 90),
            Services = ImmutableHashSet<ServiceType>.Empty.Add(ServiceType.WMS),
            Enabled = true
        };
    }

    private static LayerGroupDefinition CreateGroup(string id, params string[] layerIds)
    {
        return new LayerGroupDefinition
        {
            Id = id,
            Name = id,
            ResourceGroupId = "main",
            LayerIds = [.. layerIds],
            CoordinateSystems = [4326],
            Services = ImmutableHashSet<ServiceType>.Empty,
            Enabled = true
        };
    }
}
