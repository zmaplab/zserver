using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using ZMap.Infrastructure;
using ZMap.Ogc.Wmts;
using ZMap.TileGrid;
// ReSharper disable AutoPropertyCanBeMadeGetOnly.Global
// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace ZMap.Source.Wmts;

internal sealed partial class RemoteWmtsSource(string url) : IDisposable, IValidatedSource
{
    private readonly SnapshotCache _snapshotCache = new();
    private int _disposed;
    private bool _loaded;

    private sealed class SnapshotCache
    {
        public readonly string Id = Guid.NewGuid().ToString("N");
        public int References = 1;
        public string Folder;
    }

    private string _cacheFolder;
    public string Key { get; set; }
    public string Name { get; set; }
    public int Srid { get; set; }
    public CoordinateSystem CoordinateSystem { get; set; }
    public Envelope Envelope { get; set; }

    /// <summary>
    /// 
    /// </summary> 
    public string MatrixSet { get; set; }

    public GridSet GridSet { get; set; }

    /// <summary>V2 Provider 提供的严格能力文档网格解析器；旧入口不设置。</summary>
    internal Func<string, (GridSet GridSet, CoordinateSystem CoordinateSystem, Envelope Extent)> CapabilityGridParser
    {
        get;
        set;
    }

    public ISourceRemoteClient RemoteClient { get; set; }

    /// <summary>允许访问的 HTTP 端点；由配置加载器设置，空集合拒绝所有端点。</summary>
    public string[] AllowedEndpoints { get; set; } = [];

    /// <summary>校验远程瓦片模板所指向的允许端点。</summary>
    /// <param name="requireDataset">远程服务的端点在任一验证阶段均必须存在。</param>
    /// <exception cref="ArgumentException">URL 格式无效或端点未授权。</exception>
    public void ValidateDefinition(bool requireDataset)
    {
        try
        {
            ValidateEndpoint(string.Format(url, 0, 0, 0));
        }
        catch (Exception exception) when
            (exception is ArgumentException or InvalidOperationException or FormatException)
        {
            throw new ArgumentException("Remote WMTS endpoint is invalid or not allowed.", exception);
        }
    }

    public Task LoadAsync()
    {
        return LoadAsync(CancellationToken.None);
    }

    /// <summary>
    /// 加载 WMTS 能力文档。
    /// </summary>
    /// <param name="cancellationToken">取消当前 HTTP 请求和 XML 读取。</param>
    /// <returns>异步加载任务。</returns>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        ValidateCacheComponent(Name, nameof(Name));
        ValidateEndpoint(string.Format(url, 0, 0, 0));
        // URL 模板包含图层、样式、格式和认证等影响远端结果的参数；只将摘要用于路径和缓存键。
        var datasetId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url + "\n" + _snapshotCache.Id)));
        _cacheFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", "wmts", "remote", datasetId);
        _snapshotCache.Folder = _cacheFolder;
        if (_loaded)
        {
            return;
        }

        var tuple = await Cache.GetOrCreateAsync($"RemoteWmtsCapabilities:{datasetId}", async entry =>
        {
            if (!Directory.Exists(_cacheFolder))
            {
                Directory.CreateDirectory(_cacheFolder);
            }

            var getCapabilitiesUrl = string.Format(url, 0, 0, 0).Replace("=GetTile", "=GetCapabilities");
            using var response = await SendAsync(getCapabilitiesUrl, cancellationToken);
            Capabilities capabilities = null;
            if (response.IsSuccessStatusCode)
            {
                await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                byte[] content;
                if (response.Content.Headers.ContentEncoding.Contains("gzip"))
                {
                    await using var decompressionStream =
                        new GZipStream(responseStream, CompressionMode.Decompress);
                    content = await ReadBoundedAsync(decompressionStream, cancellationToken);
                }
                else
                {
                    content = await ReadBoundedAsync(responseStream, cancellationToken);
                }

                var xml = Encoding.UTF8.GetString(content);
                if (CapabilityGridParser != null)
                {
                    var verified = CapabilityGridParser(xml);
                    entry.SetValue(verified);
                    entry.SetAbsoluteExpiration(TimeSpan.FromMinutes(30));
                    return verified;
                }

                capabilities = Capabilities.LoadFromXml(xml);
            }

            if (capabilities == null)
            {
                throw new ArgumentException("WMTS Capabilities 无法获取");
            }


            var firstTileMatrix = capabilities.Contents.TileMatrixSet.TileMatrices[0];
            var name = capabilities.Contents.TileMatrixSet.Identifier.Trim();
            var match = SridRegex().Match(capabilities.Contents.TileMatrixSet.SupportedCRS);
            if (!match.Success)
            {
                throw new ArgumentException("解析 Capabilities 失败： 空间标识符无法解析");
            }

            var crsNumber = int.Parse(match.Value);
            if (crsNumber == 900913)
            {
                crsNumber = 3857;
            }

            var upperCorner = capabilities.Contents.Layer.BoundingBox.UpperCorner.Split(' ').Select(double.Parse)
                .ToList();
            var lowerCorner = capabilities.Contents.Layer.BoundingBox.LowerCorner.Split(' ').Select(double.Parse)
                .ToList();

            var extent = new Envelope(lowerCorner[0], upperCorner[0], lowerCorner[1], upperCorner[1]);

            var crs = CoordinateReferenceSystem.Get(crsNumber);

            var gridSet = new GridSet
            {
                SRID = crsNumber,
                Name = name,
                TileWidth = firstTileMatrix.TileWidth,
                TileHeight = firstTileMatrix.TileHeight,
                ResolutionsPreserved = false,
                PixelSize = GridSetFactory.DefaultPixelSizeMeter,
                YBaseToggle = false,
                YCoordinateFirst = true
            };

            switch (crs)
            {
                // 地理坐标系（度）
                case GeographicCoordinateSystem:
                    gridSet.MetersPerUnit = GridSetFactory.Epsg4326ToMeters;
                    // TODO:
                    gridSet.Extent = GridSetFactory.GeographicWorld;
                    break;
                // 投影坐标系（米）
                case ProjectedCoordinateSystem:
                    gridSet.MetersPerUnit = GridSetFactory.Epsg3857ToMeters;
                    // TODO:
                    gridSet.Extent = GridSetFactory.ProjectedWorld;
                    break;
                default:
                    throw new ArgumentException("无法识别的坐标系");
            }

            foreach (var tileMatrix in capabilities.Contents.TileMatrixSet.TileMatrices)
            {
                var scaleDenominator = tileMatrix.ScaleDenominator;
                var resolution = gridSet.PixelSize * (scaleDenominator / gridSet.MetersPerUnit);
                var grid = new Grid(int.Parse(tileMatrix.Identifier))
                {
                    Name = tileMatrix.Identifier,
                    NumTilesWidth = tileMatrix.MatrixWidth,
                    NumTilesHeight = tileMatrix.MatrixHeight,
                    ScaleDenominator = scaleDenominator,
                    Resolution = resolution
                };
                gridSet.AppendGrid(grid);
            }

            (GridSet GridSet, CoordinateSystem CoordinateSystem, Envelope Extent ) tuple = (gridSet, crs, extent);
            entry.SetValue(tuple);
            entry.SetAbsoluteExpiration(TimeSpan.FromMinutes(30));
            return tuple;
        });

        GridSet = tuple.GridSet;
        if (GridSet == null)
        {
            throw new ArgumentException("无法获取 WMTS 的配置信息");
        }

        MatrixSet = GridSet.Name;
        CoordinateSystem = tuple.CoordinateSystem;
        Srid = GridSet.SRID;
        Envelope = tuple.Extent;
        _loaded = true;
    }

    public Task<ImageData> GetImageAsync(string matrix, int col, int row)
    {
        return GetImageAsync(matrix, col, row, CancellationToken.None);
    }

    /// <summary>
    /// 获取远程 WMTS 瓦片并写入本地文件缓存。
    /// </summary>
    /// <param name="matrix">瓦片矩阵标识。</param>
    /// <param name="col">瓦片列号。</param>
    /// <param name="row">瓦片行号。</param>
    /// <param name="cancellationToken">取消 HTTP 请求和文件读写。</param>
    /// <returns>瓦片图像；远程返回 404 时返回空值。</returns>
    /// <exception cref="HttpRequestException">远端返回非 404 的失败状态。</exception>
    public async Task<ImageData> GetImageAsync(
        string matrix,
        int col,
        int row,
        CancellationToken cancellationToken)
    {
        ValidateCacheComponent(matrix, nameof(matrix));
        var requestUrl = string.Format(url, matrix, row, col);
        ValidateEndpoint(requestUrl);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(_cacheFolder))
        {
            throw new InvalidOperationException("Remote WMTS must be loaded before reading tiles.");
        }

        var path = Path.Combine(_cacheFolder, $"{matrix}_{row}_{col}.png");
        if (File.Exists(path))
        {
            var fileBytes = await File.ReadAllBytesAsync(path, cancellationToken);
            return new ImageData(fileBytes, ImageDataType.Image);
        }

        using var response = await SendAsync(requestUrl, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Remote WMTS tile request failed.", null, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var bytes = await ReadBoundedAsync(stream, cancellationToken);
        if (bytes.Length == 0)
            throw new InvalidDataException("Remote WMTS returned an empty tile.");
        Directory.CreateDirectory(_cacheFolder);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, bytes, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporaryPath, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // 同一快照内并发下载可能得到不同内容；以首先发布的瓦片为准。
                bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        return new ImageData(bytes, ImageDataType.Image);
    }

    private async Task<HttpResponseMessage> SendAsync(
        string requestUrl,
        CancellationToken cancellationToken)
    {
        ValidateEndpoint(requestUrl);
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate, br");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        request.Headers.TryAddWithoutValidation("Pragma", "no-cache");
        if (RemoteClient == null)
        {
            throw new InvalidOperationException(
                "Remote WMTS requires a remote client before it can make HTTP requests.");
        }

        return await RemoteClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
    }

    private void ValidateEndpoint(string requestUrl)
    {
        if (!Uri.TryCreate(requestUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.Contains("%5c", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Remote WMTS requires an absolute HTTP or HTTPS URL.", nameof(requestUrl));
        }

        if (AllowedEndpoints == null || !AllowedEndpoints.Any(endpoint =>
                Uri.TryCreate(endpoint, UriKind.Absolute, out var allowed) &&
                string.Equals(allowed.Scheme, uri.Scheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(allowed.IdnHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase) &&
                allowed.Port == uri.Port &&
                (allowed.AbsolutePath == "/" ||
                 uri.AbsolutePath.Equals(allowed.AbsolutePath, StringComparison.Ordinal) ||
                 uri.AbsolutePath.StartsWith(allowed.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal))))
            throw new InvalidOperationException("Remote WMTS endpoint is not allowed.");
    }

    // 同时限制压缩响应解压后的大小，避免远端无限流耗尽内存。
    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken cancellationToken)
    {
        const int maxBytes = 16 * 1024 * 1024;
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (output.Length + count > maxBytes)
            {
                throw new InvalidDataException("Remote WMTS response exceeds the 16 MiB limit.");
            }

            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }

        return output.ToArray();
    }

    private static void ValidateCacheComponent(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value is "." or ".." ||
            value.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-' and not '.'))
        {
            throw new ArgumentException("Invalid WMTS cache path component.", parameterName);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0 ||
            Interlocked.Decrement(ref _snapshotCache.References) != 0)
            return;
        var datasetId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url + "\n" + _snapshotCache.Id)));
        Cache.Remove($"RemoteWmtsCapabilities:{datasetId}");
        if (_snapshotCache.Folder != null && Directory.Exists(_snapshotCache.Folder))
            Directory.Delete(_snapshotCache.Folder, recursive: true);
    }

    public RemoteWmtsSource Clone()
    {
        var clone = (RemoteWmtsSource)MemberwiseClone();
        clone._disposed = 0;
        Interlocked.Increment(ref _snapshotCache.References);
        return clone;
    }

    [GeneratedRegex("\\d+")]
    private static partial Regex SridRegex();
}