using System.Diagnostics;
using System.Threading;
using MessagePack;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using TagImageFileFormat;
using ZMap.Infrastructure;
using ZMap.TileGrid;
using ArgumentException = System.ArgumentException;

namespace ZMap.Source.CloudOptimizedGeoTIFF;

/// <summary>
/// gdal_translate world.tif world_webmerc_cog.tif -co TILED=YES -of COG -co TILING_SCHEME=GoogleMapsCompatible -co COMPRESS=JPEG -co BIGTIFF=YES
/// gdal_translate 前童镇_DOM.tif 前童镇_DOM_webmerc_cog2.tif -co TILED=YES -co COMPRESS=JPEG -co BIGTIFF=YES  -co  TILING_SCHEME=GoogleMapsCompatible
/// rio cogeo create 北仑区.tif 北仑区_webmerc_cog.tif --blocksize 256
/// 
/// </summary>
internal sealed class COGGeoTiffSource : IDisposable, IFilePolicySource
{
    /// <summary>读取影像时使用的目录策略。</summary>
    public SourceFilePolicy FilePolicy { get; set; }
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<COGGeoTiffSource>);

    // private static readonly object StreamLocker = new();
    // private static readonly Dictionary<string, Tiff> OpenedTiffDict = new();

    private readonly string _file;
    private SnapshotState _snapshot;
    private int _disposed;

    private sealed class SnapshotState(SnapshotFileSet files)
    {
        public readonly SnapshotFileSet Files = files;
        public TIFF Tiff;
        public int References = 1;
    }
    public string Key { get; set; }
    public string Name { get; set; }
    public int Srid { get; set; }
    public CoordinateSystem CoordinateSystem { get; set; }
    public Envelope Envelope { get; set; }
    public GridSet GridSet { get; set; }
    public int MaxZoom { get; set; }

    static COGGeoTiffSource()
    {
        // Tiff.SetErrorHandler(new EmptyTiffErrorHandler());
    }

    /// <summary>
    /// 
    /// </summary>
    /// <param name="file"></param>
    public COGGeoTiffSource(string file)
    {
        _file = file;
    }

    public Task LoadAsync()
    {
        FilePolicy?.Validate(_file);
        if (_snapshot != null) return Task.CompletedTask;
        var state = new SnapshotState(SnapshotFileSet.Create(_file, [], []));
        try
        {
            using var stream = File.OpenRead(state.Files.File);
            var tuple = TIFFUtility.ReadTiffInfo(stream);
            GridSet = tuple.GridSet ?? throw new ArgumentException("无法获取栅格配置信息");
            state.Tiff = tuple.Tiff;
            CoordinateSystem = tuple.CoordinateSystem;
            Srid = GridSet.SRID;
            Envelope = GridSet.Extent;
            MaxZoom = tuple.MaxZoom;
            _snapshot = state;
        }
        catch
        {
            state.Files.Dispose();
            throw;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 初始化 TIFF 快照，并在进入和完成时观察请求取消。
    /// </summary>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>初始化任务。</returns>
    /// <remarks>
    /// TIFF 头解析和文件打开是同步原生读取，本身不可中断；取消只在开始前和完成后检查。
    /// 完成后的取消不会回滚已建立的快照，快照仍由数据源生命周期管理。
    /// </remarks>
    /// <exception cref="OperationCanceledException">进入或完成初始化时请求已取消。</exception>
    public Task LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var task = LoadAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return task;
    }

    /// <summary>
    /// 读取指定矩阵行列的瓦片，并在读取和写缓存期间观察请求取消。
    /// </summary>
    /// <param name="matrix">瓦片矩阵标识。</param>
    /// <param name="col">瓦片列号。</param>
    /// <param name="row">瓦片行号。</param>
    /// <returns>瓦片影像；越界或不存在时返回 null。</returns>
    public Task<ImageData> GetImageAsync(string matrix, int col, int row)
    {
        return GetImageAsync(matrix, col, row, CancellationToken.None);
    }

    /// <summary>
    /// 读取指定矩阵行列的瓦片，并在读取前后与写缓存期间观察请求取消。
    /// </summary>
    /// <param name="matrix">瓦片矩阵标识。</param>
    /// <param name="col">瓦片列号。</param>
    /// <param name="row">瓦片行号。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>瓦片影像；越界或不存在时返回 null。</returns>
    /// <remarks>TIFF 解码是同步原生读取，本身不可中断；取消在开始前、解码后和写缓存期间检查。</remarks>
    /// <exception cref="OperationCanceledException">请求已取消；不会发布未完成的缓存文件。</exception>
    public async Task<ImageData> GetImageAsync(string matrix, int col, int row, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FilePolicy?.Validate(_file);
        var stopwatch = Stopwatch.StartNew();
        stopwatch.Start();

        var z = int.Parse(matrix);
        if (z > MaxZoom)
        {
            return null;
        }

        if (!GridSet.GridLevels.TryGetValue(matrix, out var grid))
        {
            return null;
        }

        if (col >= grid.NumTilesWidth || row >= grid.NumTilesHeight)
        {
            return null;
        }

        var tuple = Utility.GetTiffPath(_snapshot.Files.File, matrix, row, col);

#if !DEBUG
        if (File.Exists(tuple.FullPath))
        {
            stopwatch.Stop();
            Logger.Value.LogInformation("GetImage {TileRow} {TileCol} {TileMatrix}: {ElapsedMilliseconds}ms, CACHED",
                row,
                col,
                matrix, stopwatch.ElapsedMilliseconds);
            var cachedBytes = await File.ReadAllBytesAsync(tuple.FullPath, cancellationToken);
            var array = MessagePackSerializer.Deserialize<int[]>(cachedBytes);
            return new ImageData(array, ImageDataType.Pixels, GridSet.TileWidth, GridSet.TileHeight);
        }
#else
        Logger.Value.LogInformation("GetImage {TileRow} {TileCol} {TileMatrix}: {ElapsedMilliseconds}ms",
            row,
            col,
            matrix, stopwatch.ElapsedMilliseconds);
#endif

        var tileNumber = (short)grid.Index;

        // using var tiff2 = Tiff.Open(_file, "r");
        //
        // try
        // {
        //     tiff2.SetDirectory(tileNumber);
        // }
        // catch (Exception e)
        // {
        //     Logger.Value.LogError(e, "SetDirectory {TileRow} {TileCol} {TileMatrix}", row, col, matrix);
        //     return null;
        // }
        //
        // //
        // var pixelX = col * GridSet.TileWidth;
        // var pixelY = row * GridSet.TileHeight;
        //
        // var tileBuffer1 = new int[GridSet.TileWidth * GridSet.TileHeight];
        // if (!tiff2.ReadRGBATile(pixelX, pixelY, tileBuffer1))
        // {
        //     return null;
        // }
        //
        // if (GridSet.YCoordinateFirst)
        // {
        //     LibTiffUtility.FlipImageVertically(tileBuffer1, GridSet.TileWidth, GridSet.TileHeight);
        // }

        using var mapping = _snapshot.Files.Mappings.Acquire(_snapshot.Files.File);
        using var accessor = mapping.CreateViewAccessor();
        var byteAccessor = new MemoryMappedViewByteAccessor(accessor);

        var tiff = _snapshot.Tiff;
        var ifd = tiff.ImageFileDirectories.ElementAt(tileNumber);
        var bytes = await tiff.GetBytesAsync(byteAccessor, tileNumber, col, row);
        cancellationToken.ThrowIfCancellationRequested();
        int[] tileBuffer;
        if (tiff.ImageFileDirectories.ElementAt(0).Compression == 5)
        {
            var m = new MemoryStream();
            LzwCompressionAlgorithm.Instance.Decompress(bytes.AsSpan(), m);
            var bytes1 = m.ToArray();
            tileBuffer = GetImage(bytes1, ifd);
            // LibTiffUtility.FlipImageVertically(tileBuffer, GridSet.TileWidth, GridSet.TileHeight);
        }
        else
        {
            tileBuffer = await tiff.GetTileAsync(byteAccessor, tileNumber, col, row);
        }


        stopwatch.Stop();
        // Logger.Value.LogDebug("ReadRGBATile {TileRow} {TileCol} {TileMatrix}: {ElapsedMilliseconds}ms", row, col,
        //     matrix, stopwatch.ElapsedMilliseconds);

        if (!string.IsNullOrEmpty(tuple.FullPath) && !File.Exists(tuple.FullPath))
        {
            var directory = Path.GetDirectoryName(tuple.FullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var data = MessagePackSerializer.Serialize(tileBuffer);
            var temporaryPath = $"{tuple.FullPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllBytesAsync(temporaryPath, data, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, tuple.FullPath);
            }
            catch (IOException) when (File.Exists(tuple.FullPath))
            {
                // Another request completed the same cache entry first.
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        return new ImageData(tileBuffer, ImageDataType.Pixels, GridSet.TileWidth, GridSet.TileHeight);
    }


    public int[] GetImage(byte[] bytes, ImageFileDirectory ifd)
    {
        var data = new int[ifd.TileWidth * ifd.TileLength];
        var samplesPerPixel = ifd.SamplesPerPixel;
        var numbers = bytes.Length / samplesPerPixel;
        for (var i = 0; i < numbers; i++)
        {
            var start = i * samplesPerPixel;
            var rgba = new byte[] { 0, 0, 0, 0 };
            for (var j = 0; j < samplesPerPixel; ++j)
            {
                rgba[j] = bytes[start + j];
            }

            data[i] = BitConverter.ToInt32(rgba, 0);
        }

        return data;
    }

    public COGGeoTiffSource Clone()
    {
        var clone = (COGGeoTiffSource)MemberwiseClone();
        clone._disposed = 0;
        if (_snapshot != null) Interlocked.Increment(ref _snapshot.References);
        return clone;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0 || _snapshot == null ||
            Interlocked.Decrement(ref _snapshot.References) != 0)
            return;
        var cache = Utility.GetTiffPath(_snapshot.Files.File, "0", 0, 0);
        try
        {
            var directory = Path.GetDirectoryName(cache.FullPath);
            if (directory != null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        finally
        {
            _snapshot.Files.Dispose();
        }
    }
}
