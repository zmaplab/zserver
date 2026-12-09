using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Model;
using ZMap.Source;

namespace ZMap.Source.Providers;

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
    private readonly object _sync = new();
    private int _disposed;

    /// <summary>
    /// Provider 标识。
    /// </summary>
    public string ProviderId => "wmts";

    /// <summary>
    /// 数据读取形态。
    /// </summary>
    public SourceDataKind DataKind => SourceDataKind.Tile;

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
        if (remote.Protocol != RemoteSourceProtocol.Wmts)
        {
            throw new NotSupportedException("Only WMTS remote sources are supported in the first version.");
        }

        ValidateEndpointPolicy(context?.RemoteEndpoint);
        var url = BuildUrlTemplate(remote, context);
        if (context?.HttpClientFactory == null)
        {
            throw new ArgumentException("WMTS provider requires an IHttpClientFactory.", nameof(context));
        }

        var source = new RemoteWmtsSource(url)
        {
            Name = SafeName(remote.Id),
            AllowedEndpoints = context.AllowedRemoteEndpoints.IsDefaultOrEmpty
                ? []
                : context.AllowedRemoteEndpoints.ToArray(),
            HttpClientFactory = context.HttpClientFactory
        };
        try
        {
            source.ValidateDefinition(false);
            await source.LoadAsync(cancellationToken);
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
            source.Dispose();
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
        RemoteWmtsSource prototype;
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(WmtsSourceProvider));
            }

            if (!_prototypes.TryGetValue(definition.Id, out prototype))
            {
                throw new ArgumentException($"Source '{definition.Id}' was not discovered.", nameof(definition));
            }
        }

        var clone = (RemoteWmtsSource)prototype.Clone();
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
                prototype.Dispose();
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
            ValidateLegacyEndpoint(remote.Url);
            return remote.Url
                .Replace("{z}", "{0}", StringComparison.OrdinalIgnoreCase)
                .Replace("{y}", "{1}", StringComparison.OrdinalIgnoreCase)
                .Replace("{x}", "{2}", StringComparison.OrdinalIgnoreCase);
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

    private sealed class WmtsTileReader : ITileReader
    {
        private readonly RemoteWmtsSource _source;
        private int _disposed;

        internal WmtsTileReader(RemoteWmtsSource source, SourceInfo info)
        {
            _source = source;
            Info = info;
        }

        public SourceInfo Info { get; }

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
