using System.IO.Compression;
using System.Net.Http;
using System.Threading;
using ZMap.Ogc.Wmts;
using ZMap.TileGrid;

// ReSharper disable AutoPropertyCanBeMadeGetOnly.Global
// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace ZMap.Source;

public partial class RemoteWmtsSource(string url) : ITiledSource, IRemoteHttpSource
{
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

    public IHttpClientFactory HttpClientFactory { get; set; }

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
        if (GridSet != null)
        {
            return;
        }

        _cacheFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, $"cache/wmts/remote/{Name}");

        var tuple = await Cache.GetOrCreateAsync($"{url}_Capabilities", async entry =>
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
                string xml;
                // 检查响应是否被 Gzip 压缩
                if (response.Content.Headers.ContentEncoding.Contains("gzip"))
                {
                    await using var responseStream =
                        await response.Content.ReadAsStreamAsync(cancellationToken);
                    await using var decompressionStream =
                        new GZipStream(responseStream, CompressionMode.Decompress);
                    using var reader = new StreamReader(decompressionStream, Encoding.UTF8);
                    xml = await reader.ReadToEndAsync(cancellationToken);
                }
                else
                {
                    // 如果响应未被压缩，直接读取内容
                    xml = await response.Content.ReadAsStringAsync(cancellationToken);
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
    /// <returns>瓦片图像；远程响应失败时返回空值。</returns>
    public async Task<ImageData> GetImageAsync(
        string matrix,
        int col,
        int row,
        CancellationToken cancellationToken)
    {
        var path = $"{_cacheFolder}/{matrix}_{row}_{col}.png";
        if (File.Exists(path))
        {
            var fileBytes = await File.ReadAllBytesAsync(path, cancellationToken);
            return new ImageData(fileBytes, ImageDataType.Image);
        }

        var requestUrl = string.Format(url, matrix, row, col);
        using var response = await SendAsync(requestUrl, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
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
                // 并发请求已完成发布，当前请求仍可返回自己下载的完整数据。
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
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate, br");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        request.Headers.TryAddWithoutValidation("Pragma", "no-cache");
        if (HttpClientFactory == null)
        {
            throw new InvalidOperationException(
                "Remote WMTS requires an IHttpClientFactory before it can make HTTP requests.");
        }

        var clientName = string.IsNullOrWhiteSpace(Name) ? "RemoteWmtsSource" : Name;
        var httpClient = HttpClientFactory.CreateClient(clientName);
        return await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
    }

    public void Dispose()
    {
    }

    public ISource Clone()
    {
        return (ISource)MemberwiseClone();
    }

    [GeneratedRegex("\\d+")]
    private static partial Regex SridRegex();
}
