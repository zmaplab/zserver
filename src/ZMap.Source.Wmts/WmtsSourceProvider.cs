using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.TileGrid;
namespace ZMap.Source.Wmts;

/// <summary>
/// WMTS 远端数据源 Provider：包装现有 <see cref="RemoteWmtsSource"/>。
/// </summary>
/// <remarks>
/// 首版只支持匿名 GET 瓦片；端点档案中的认证、代理、重试与响应缓存尚未接入引擎，
/// 出现非默认配置时在候选阶段拒绝，避免静默忽略安全策略。
/// </remarks>
public sealed class WmtsSourceProvider : ISourceProvider, IDisposable
{
    private readonly Dictionary<string, RemoteWmtsSource> _prototypes = new(StringComparer.Ordinal);
    private readonly Lock _sync = new();
    private int _disposed;

    /// <summary>
    /// Provider 标识。
    /// </summary>
    public string ProviderId => "wmts";

    /// <summary>
    /// 数据读取形态。
    /// </summary>
    public SourceDataKind DataKind => SourceDataKind.Tile;

    /// <summary>配置存储类型。</summary>
    public SourceStorageKind StorageKind => SourceStorageKind.Remote;

    /// <summary>
    /// 加载远端 WMTS 能力文档并发现矩阵集、范围与 SRID。
    /// </summary>
    /// <param name="definition">远端数据源定义；协议必须为 WMTS。</param>
    /// <param name="context">包含端点档案、允许端点与 HTTP 工厂的打开上下文。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>不含 URL 与认证值的元数据。</returns>
    /// <exception cref="ArgumentException">参数或端点不合法。</exception>
    /// <exception cref="NotSupportedException">端点使用首版不支持的访问策略。</exception>
    /// <exception cref="OperationCanceledException">发现被取消。</exception>
    public async Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
        CancellationToken cancellationToken)
    {
        var remote = GetRemote(definition);
        if (remote.MatrixSet != null && string.IsNullOrWhiteSpace(remote.MatrixSet))
            throw new ModelValidationException($"sources.{remote.Id}.matrixSet", "invalid",
                "configured matrix set must not be empty.");
        if (remote.Protocol != RemoteSourceProtocol.Wmts)
        {
            throw new NotSupportedException("Only WMTS remote sources are supported in the first version.");
        }

        ValidateEndpointPolicy(context?.RemoteEndpoint);
        var url = BuildUrlTemplate(remote, context);
        var urlMatrixSet = ReadUrlParameter(url, remote.Id, "TILEMATRIXSET");
        if (!string.IsNullOrWhiteSpace(remote.Url) && urlMatrixSet == null)
            throw new ModelValidationException($"sources.{remote.Id}.url", "unsupported",
                "legacy WMTS URLs must specify a fixed TILEMATRIXSET query parameter.");
        if (!string.IsNullOrWhiteSpace(remote.MatrixSet) && urlMatrixSet != null &&
            !string.Equals(remote.MatrixSet, urlMatrixSet, StringComparison.Ordinal))
            throw new ModelValidationException($"sources.{remote.Id}.url", "invalid",
                "URL matrix set conflicts with the configured matrix set.");
        ValidateUrlParameter(url, remote, "LAYER", remote.Layer, StringComparison.Ordinal);
        ValidateUrlParameter(url, remote, "STYLE", remote.Style, StringComparison.Ordinal);
        ValidateUrlParameter(url, remote, "FORMAT", remote.Format, StringComparison.OrdinalIgnoreCase);
        if (context?.RemoteClient == null)
        {
            throw new ArgumentException("WMTS provider requires a remote client.", nameof(context));
        }

        var source = new RemoteWmtsSource(url)
        {
            Name = SafeName(remote.Id),
            AllowedEndpoints = context.AllowedRemoteEndpoints.IsDefaultOrEmpty
                ? []
                : context.AllowedRemoteEndpoints.ToArray(),
            RemoteClient = context.RemoteClient,
            CapabilityGridParser = xml => ParseCapabilityGrid(xml, remote, urlMatrixSet)
        };
        try
        {
            source.ValidateDefinition(false);
            await source.LoadAsync(cancellationToken);
            var requestedMatrixSet = remote.MatrixSet ?? urlMatrixSet;
            if (!string.IsNullOrWhiteSpace(requestedMatrixSet) &&
                !string.Equals(requestedMatrixSet, source.GridSet?.Name, StringComparison.Ordinal))
                throw new ModelValidationException($"sources.{remote.Id}.{(remote.MatrixSet == null ? "url" : "matrixSet")}", "unsupported",
                    "configured matrix set does not match the capability metadata selected by this provider.");
            AddPrototype(definition.Id, source);
            return new SourceInfo
            {
                Srid = source.Srid > 0 ? source.Srid : null,
                Extent = source.Envelope?.ToModelExtent(),
                Fields = [],
                Format = remote.Format,
                GridSet = source.GridSet?.Name
            };
        }
        catch
        {
            ResourceDisposal.DisposeSafely(source);
            throw;
        }
    }

    /// <summary>
    /// 为单次请求打开独立 Reader；Reader 克隆已加载原型。
    /// </summary>
    /// <param name="definition">远端数据源定义。</param>
    /// <param name="info">候选阶段发现的元数据。</param>
    /// <param name="context">打开上下文。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>调用方负责释放的瓦片 Reader。</returns>
    /// <exception cref="ArgumentException">定义或 Provider 状态不合法。</exception>
    /// <exception cref="OperationCanceledException">打开被取消。</exception>
    public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info, SourceOpenContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(info);
        RemoteWmtsSource clone;
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(WmtsSourceProvider));
            }

            if (!_prototypes.TryGetValue(definition.Id, out var prototype))
            {
                throw new ArgumentException($"Source '{definition.Id}' was not discovered.", nameof(definition));
            }
            // 克隆引用必须在锁内取得，避免原型同时被替换或释放。
            clone = prototype.Clone();
        }

        return Task.FromResult<ISourceReader>(new WmtsTileReader(clone, info));
    }

    /// <summary>
    /// 释放已加载原型与共享远端缓存。
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_sync)
        {
            foreach (var prototype in _prototypes.Values)
            {
                ResourceDisposal.DisposeSafely(prototype);
            }

            _prototypes.Clear();
        }
    }

    private void AddPrototype(string id, RemoteWmtsSource source)
    {
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(WmtsSourceProvider));
            }

            // 重复构建同一数据源时替换旧原型，旧原型连接池由引用计数安全释放。
            if (_prototypes.Remove(id, out var previous))
            {
                previous.Dispose();
            }

            _prototypes[id] = source;
        }
    }

    private static RemoteSourceDefinition GetRemote(SourceDefinition definition)
    {
        return definition as RemoteSourceDefinition
               ?? throw new ArgumentException("WMTS provider requires a remote source definition.",
                   nameof(definition));
    }

    private static (GridSet GridSet, CoordinateSystem CoordinateSystem, Envelope Extent) ParseCapabilityGrid(
        string xml, RemoteSourceDefinition remote, string urlMatrixSet)
    {
        try { return WmtsCapabilityGrid.Parse(xml, remote.Id, remote.Layer, remote.MatrixSet ?? urlMatrixSet,
            remote.Style, remote.Format); }
        catch (ModelValidationException exception) when (remote.MatrixSet == null &&
            exception.Path == $"sources.{remote.Id}.matrixSet")
        {
            throw new ModelValidationException($"sources.{remote.Id}.url", exception.Code,
                "the matrix set selected by the URL is missing, ambiguous, or unsupported.");
        }
    }

    private static void ValidateEndpointPolicy(RemoteEndpointProfileDefinition endpoint)
    {
        if (endpoint == null)
        {
            return;
        }

        if (endpoint.Authentication != null || endpoint.Headers is { Count: > 0 } ||
            !string.IsNullOrWhiteSpace(endpoint.Proxy) || endpoint.ConnectTimeout.HasValue ||
            endpoint.RequestTimeout.HasValue || endpoint.MaxConnectionsPerServer.HasValue ||
            endpoint.RetryPolicy.MaxAttempts != 1 || endpoint.RetryPolicy.RetryNotFound ||
            endpoint.CachePolicy.Enabled)
        {
            throw new NotSupportedException(
                "Remote endpoint authentication, headers, proxy, timeouts, retry and cache are not supported in the first version.");
        }
    }

    private static string BuildUrlTemplate(RemoteSourceDefinition remote, SourceOpenContext context)
    {
        if (!string.IsNullOrWhiteSpace(remote.Url))
        {
            var template = remote.Url
                .Replace("{z}", "{0}", StringComparison.OrdinalIgnoreCase)
                .Replace("{y}", "{1}", StringComparison.OrdinalIgnoreCase)
                .Replace("{x}", "{2}", StringComparison.OrdinalIgnoreCase);
            ValidateLegacyEndpoint(template);
            return template;
        }

        var endpoint = context?.RemoteEndpoint
                       ?? throw new ArgumentException("WMTS source requires a remote endpoint profile.",
                           nameof(context));
        var baseUrl = endpoint.BaseUri.GetComponents(
            UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);
        var builder = new StringBuilder(baseUrl);
        builder.Append(baseUrl.Contains('?') ? '&' : '?');
        builder.Append("SERVICE=WMTS&REQUEST=GetTile&VERSION=1.0.0");
        AppendParameter(builder, "LAYER", remote.Layer);
        AppendParameter(builder, "STYLE", remote.Style);
        AppendParameter(builder, "TILEMATRIXSET", remote.MatrixSet);
        AppendParameter(builder, "FORMAT", remote.Format);
        builder.Append("&TILECOL={2}&TILEROW={1}&TILEMATRIX={0}");
        return builder.ToString();
    }

    // 查询参数可能重复或包含转义字符；明确拒绝歧义和动态矩阵集，避免校验与实际请求不一致。
    private static string ReadUrlParameter(string template, string sourceId, string parameter)
    {
        if (!Uri.TryCreate(template, UriKind.Absolute, out var uri))
            throw new ModelValidationException($"sources.{sourceId}.url", "invalid", "remote URL is invalid.");
        string result = null;
        foreach (var component in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = component.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
            if (!string.Equals(key, parameter, StringComparison.OrdinalIgnoreCase)) continue;
            var value = pair.Length == 2 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : string.Empty;
            if (result != null || string.IsNullOrWhiteSpace(value) || value.Contains('{') || value.Contains('}'))
                throw new ModelValidationException($"sources.{sourceId}.url", "invalid",
                    "URL must specify each checked parameter once with a fixed, nonempty value.");
            result = value;
        }
        return result;
    }

    private static void ValidateUrlParameter(string template, RemoteSourceDefinition remote, string parameter,
        string configured, StringComparison comparison)
    {
        var actual = ReadUrlParameter(template, remote.Id, parameter);
        if (string.IsNullOrWhiteSpace(configured)) return;
        if (actual == null || !string.Equals(actual, configured, comparison))
            throw new ModelValidationException($"sources.{remote.Id}.url", "unsupported",
                $"URL must contain the configured {parameter} value.");
    }

    private static void AppendParameter(StringBuilder builder, string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"WMTS parameter '{name}' is required.");
        }

        builder.Append('&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
    }

    private static void ValidateLegacyEndpoint(string url)
    {
        if (!Uri.TryCreate(string.Format(url, 0, 0, 0), UriKind.Absolute, out _))
        {
            throw new ArgumentException("WMTS URL template is invalid.");
        }
    }

    private static string SafeName(string id)
    {
        var builder = new StringBuilder(id.Length);
        foreach (var character in id)
        {
            builder.Append(char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' ? character : '_');
        }

        var name = builder.ToString();
        return name.Length == 0 || name is "." or ".." ? "wmts" : name;
    }

    private sealed class WmtsTileReader : ISpatialTileReader
    {
        private readonly RemoteWmtsSource _source;
        private int _disposed;

        internal WmtsTileReader(RemoteWmtsSource source, SourceInfo info)
        {
            _source = source;
            Info = info;
        }

        public SourceInfo Info { get; }

        /// <summary>获取当前远端 Reader 持有的源瓦片网格。</summary>
        public GridSet GridSet => _source.GridSet;

        /// <summary>获取远端 WMTS 数据源使用的坐标系。</summary>
        public CoordinateSystem CoordinateSystem => _source.CoordinateSystem;

        public Task<ImageData> ReadAsync(TileReadRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (string.IsNullOrWhiteSpace(request.Matrix))
            {
                throw new ArgumentException("Tile matrix is required.", nameof(request));
            }

            if (request.Column is < 0 or > int.MaxValue || request.Row is < 0 or > int.MaxValue)
            {
                throw new ArgumentException("WMTS tile column and row are out of range.", nameof(request));
            }

            return _source.GetImageAsync(request.Matrix, (int)request.Column, (int)request.Row, cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _source.Dispose();
            }

            return ValueTask.CompletedTask;
        }
    }
}