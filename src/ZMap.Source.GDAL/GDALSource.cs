using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using OSGeo.GDAL;
using ZMap.Infrastructure;

namespace ZMap.Source.GDAL
{
    internal sealed class GDALSource : IDisposable, IFilePolicySource
    {
        /// <summary>源数据集的标识。</summary>
        public string Key { get; set; }
        /// <summary>源数据集的名称。</summary>
        public string Name { get; set; }
        /// <summary>源数据集的 EPSG 标识。</summary>
        public int Srid { get; set; }
        /// <summary>源数据集的坐标系统。</summary>
        public ProjNet.CoordinateSystems.CoordinateSystem CoordinateSystem { get; set; }
        /// <summary>读取栅格文件时使用的目录策略。</summary>
        public SourceFilePolicy FilePolicy { get; set; }
        private sealed class DatasetPool
        {
            internal readonly SnapshotFileSet Files;
            internal readonly ResourceCache<string, Dataset> Cache = new(
                32,
                TimeSpan.FromMinutes(5),
                OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal,
                protectActiveResources: true);
            private int _references = 1;
            internal DatasetPool(string file)
            {
                try
                {
                    Files = SnapshotFileSet.Create(file, [], [".prj"], [".aux.xml", ".ovr", ".msk"]);
                }
                catch
                {
                    Cache.Dispose();
                    throw;
                }
            }
            internal void AddReference() => Interlocked.Increment(ref _references);
            internal void Release()
            {
                if (Interlocked.Decrement(ref _references) == 0)
                {
                    try { Cache.Dispose(); }
                    finally { Files.Dispose(); }
                }
            }
        }
        private readonly DatasetPool _pool;
        private int _disposed;

        /// <summary>
        /// 文件路径
        /// </summary>
        public string File { get; }

        public string Type { get; }

        public RasterMetadata Metadata { get; private set; }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="file"></param>
        /// <exception cref="ArgumentException"></exception>
        public GDALSource(string file) : this(file, null, new DatasetPool(file))
        {
        }

        private GDALSource(string file, SourceFilePolicy filePolicy, DatasetPool pool)
        {
            _pool = pool;
            try
            {
                File = file;
                FilePolicy = filePolicy;
                ValidateFiles();
                if (!System.IO.File.Exists(File))
                {
                    throw new ArgumentException($"文件 {file} 不存在");
                }

                Type = Path.GetExtension(file);

                using var datasetLease = _pool.Cache.Acquire(_pool.Files.File, f =>
                {
                    var dataset = Gdal.Open(f, Access.GA_ReadOnly);
                    if (dataset == null)
                    {
                        throw new InvalidOperationException($"无法打开栅格文件 {f}");
                    }

                    return dataset;
                });

                var dataset = datasetLease.Resource;
                Metadata = CreateMetadata(dataset);
            }
            catch
            {
                _pool.Release();
                throw;
            }
        }

        private static RasterMetadata CreateMetadata(Dataset dataset)
        {
            var metadata = new RasterMetadata
            {
                Projection = dataset.GetProjectionRef()
            };
            using var p = new OSGeo.OSR.SpatialReference(null);
            var wkt = metadata.Projection;
            var res = p.ImportFromWkt(ref wkt);
            var srid = 0;
            if (res == 0)
            {
                if (metadata.Projection.StartsWith("PROJCS"))
                {
                    int.TryParse(p.GetAuthorityCode("PROJCS"), out srid);
                }
                else if (metadata.Projection.StartsWith("GEOGCS"))
                {
                    int.TryParse(p.GetAuthorityCode("GEOGCS"), out srid);
                }
                else
                {
                    srid = p.AutoIdentifyEPSG();
                }
            }

            var index = new STRtree<string>();
            Envelope envelope;

            var metadataDomainList = new HashSet<string>(dataset.GetMetadataDomainList());
            if (metadataDomainList.Contains("SUBDATASETS"))
            {
                throw new NotSupportedException("GDAL subdatasets require explicit sandbox support.");
            }
            else
            {
                envelope = GetEnvelope(dataset);
            }

            metadata.SRID = srid;
            metadata.Width = dataset.RasterXSize;
            metadata.Height = dataset.RasterYSize;
            metadata.Index = index;
            metadata.Extent = envelope;
            metadata.Bands = dataset.RasterCount;
            metadata.Transform = new GeoTransform(dataset);
            return metadata;
        }

        /// <summary>
        /// 读取指定地理范围内的栅格像素。
        /// </summary>
        /// <param name="extent">图像地理范围。</param>
        /// <param name="cancellationToken">请求取消信号；原生读取不可中断，但在读取前后检查。</param>
        /// <returns>读取到的像素数据；范围不相交时返回空数据。</returns>
        public Task<ImageData> GetImageAsync(Envelope extent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = GetImageAsync(extent);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }

        /// <summary>
        /// 读取指定地理范围内的栅格像素。
        /// </summary>
        /// <param name="extent">图像地理范围。</param>
        /// <returns>读取到的像素数据；范围不相交时返回空数据。</returns>
        public Task<ImageData> GetImageAsync(Envelope extent)
        {
            ArgumentNullException.ThrowIfNull(extent);
            ValidateFiles();
            var transform = Metadata.Transform;
            if (transform.IsRotating || transform[1] <= 0 || transform[5] >= 0)
                throw new NotSupportedException("GDAL raster requires a north-up, non-rotated geotransform.");
            if (!Metadata.Extent.Intersects(extent) || extent.Width <= 0 || extent.Height <= 0)
            {
                return Task.FromResult<ImageData>(null);
            }

            var intersection = Metadata.Extent.Intersection(extent);
            if (intersection.Width <= 0 || intersection.Height <= 0)
                return Task.FromResult<ImageData>(null);
            var upperLeft = transform.GroundToImage(new Coordinate(intersection.MinX, intersection.MaxY));
            var lowerRight = transform.GroundToImage(new Coordinate(intersection.MaxX, intersection.MinY));
            var xOff = Math.Clamp((int)Math.Floor(upperLeft.X), 0, Metadata.Width);
            var yOff = Math.Clamp((int)Math.Floor(upperLeft.Y), 0, Metadata.Height);
            var xEnd = Math.Clamp((int)Math.Ceiling(lowerRight.X), 0, Metadata.Width);
            var yEnd = Math.Clamp((int)Math.Ceiling(lowerRight.Y), 0, Metadata.Height);
            var xSize = xEnd - xOff;
            var ySize = yEnd - yOff;
            if (xSize <= 0 || ySize <= 0) return Task.FromResult<ImageData>(null);

            using var datasetLease = _pool.Cache.Acquire(
                _pool.Files.File,
                static filePath => Gdal.Open(filePath, Access.GA_ReadOnly)
                    ?? throw new InvalidOperationException($"无法打开栅格文件 {filePath}"));
            var ds = datasetLease.Resource;
            if (ds.RasterCount != 1 && ds.RasterCount != 3 && ds.RasterCount != 4)
                throw new NotSupportedException("GDAL raster requires one, three or four byte bands.");
            var count = checked(xSize * ySize);
            var result = new byte[checked(count * 4)];
            for (var bandIndex = 0; bandIndex < ds.RasterCount; bandIndex++)
            {
                using var band = ds.GetRasterBand(bandIndex + 1);
                if (band.DataType != DataType.GDT_Byte)
                    throw new NotSupportedException("GDAL raster currently supports byte bands only.");
                var interpretation = band.GetRasterColorInterpretation();
                var expected = ds.RasterCount == 1
                    ? ColorInterp.GCI_GrayIndex
                    : bandIndex switch
                    {
                        0 => ColorInterp.GCI_RedBand,
                        1 => ColorInterp.GCI_GreenBand,
                        2 => ColorInterp.GCI_BlueBand,
                        _ => ColorInterp.GCI_AlphaBand
                    };
                if (interpretation != expected)
                    throw new NotSupportedException("GDAL raster band color interpretation is not supported.");
                // Alpha 派生掩膜已由第四波段表达；NoData 和独立掩膜不能被静默忽略。
                var maskFlags = band.GetMaskFlags();
                if ((maskFlags & 1) == 0 && !(ds.RasterCount == 4 && (maskFlags & 4) != 0 && (maskFlags & 8) == 0))
                    throw new NotSupportedException("GDAL raster NoData and independent masks are not supported.");
                var pixels = new byte[count];
                if (band.ReadRaster(xOff, yOff, xSize, ySize, pixels, xSize, ySize, 0, 0) != CPLErr.CE_None)
                    throw new InvalidOperationException("GDAL raster band read failed.");
                for (var pixel = 0; pixel < count; pixel++)
                {
                    if (ds.RasterCount == 1)
                        result[pixel * 4] = result[pixel * 4 + 1] = result[pixel * 4 + 2] = pixels[pixel];
                    else
                        result[pixel * 4 + bandIndex] = pixels[pixel];
                }
            }
            if (ds.RasterCount != 4)
                for (var pixel = 0; pixel < count; pixel++) result[pixel * 4 + 3] = 255;
            // Skia 的像素契约为预乘 alpha。
            if (ds.RasterCount == 4)
                for (var pixel = 0; pixel < count; pixel++)
                    for (var channel = 0; channel < 3; channel++)
                        result[pixel * 4 + channel] = (byte)((result[pixel * 4 + channel] * result[pixel * 4 + 3] + 127) / 255);

            return Task.FromResult<ImageData>(
                new ImageData(result, ImageDataType.Pixels, xSize, ySize)
                {
                    Extent = new Envelope(transform.ProjectedX(xOff, yOff), transform.ProjectedX(xEnd, yEnd),
                        transform.ProjectedY(xEnd, yEnd), transform.ProjectedY(xOff, yOff))
                });
        }

        private void ValidateFiles()
        {
            if (FilePolicy == null) return;
            FilePolicy.Validate(File);
            foreach (var suffix in new[] { ".aux.xml", ".ovr", ".msk" })
                FilePolicy.Validate(File + suffix);
            FilePolicy.Validate(Path.ChangeExtension(File, ".prj"));
        }

        /// <summary>
        /// 当前栅格的地理范围。
        /// </summary>
        public Envelope Envelope => Metadata?.Extent;

        /// <summary>
        /// 元数据在构造阶段已经加载，无需额外操作。
        /// </summary>
        public Task LoadAsync()
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// GDAL 元数据在构造阶段同步读取，此方法只检查进入时的取消。
        /// </summary>
        /// <param name="cancellationToken">请求取消信号。</param>
        /// <returns>已完成的任务。</returns>
        /// <remarks>没有可中断的异步读取，不宣称支持加载期间取消。</remarks>
        /// <exception cref="OperationCanceledException">进入方法时请求已取消。</exception>
        public Task LoadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        /// <summary>
        /// 创建使用同一栅格文件的新数据源实例。
        /// </summary>
        /// <returns>新的 GDAL 数据源。</returns>
        public GDALSource Clone()
        {
            ValidateFiles();
            _pool.AddReference();
            return new GDALSource(File, FilePolicy, _pool)
            {
                Key = Key,
                Name = Name,
                Srid = Srid,
                CoordinateSystem = CoordinateSystem
            };
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            try { Metadata?.Dispose(); }
            finally { _pool.Release(); }
        }

        public override string ToString()
        {
            return $"{File} {Type}";
        }

        /// <summary>
        /// Read raster data from band
        /// </summary>
        /// <param name="band">Band of raster</param>
        /// <param name="xOff">Pixel offset at x axis</param>
        /// <param name="yOff">Pixel offset at y axis</param>
        /// <param name="xSize">Pixel width</param>
        /// <param name="ySize">Pixel height</param>
        /// <param name="bufXSize">Pixel width of readed out image</param>
        /// <param name="bufYSize">Pixel height of readed out image</param>
        /// <param name="pixelSpace"></param>
        /// <param name="lineSpace"></param>
        /// <returns>Raster data</returns>
        private static IEnumerable<byte> Read(Band band, int xOff, int yOff, int xSize, int ySize, int bufXSize,
            int bufYSize,
            int pixelSpace, int lineSpace)
        {
            byte[] result = null;
            var dataType = band.DataType;

            switch (dataType)
            {
                case DataType.GDT_Byte:
                {
                    var byteBuffer = new byte[xSize * ySize];
                    band.ReadRaster(xOff, yOff, xSize, ySize, byteBuffer, bufXSize, bufYSize, pixelSpace, lineSpace);

                    result = byteBuffer;
                    break;
                }
                case DataType.GDT_UInt16:
                case DataType.GDT_Int16:
                {
                    var shortBuffer = new short[xSize * ySize];
                    band.ReadRaster(xOff, yOff, xSize, ySize, shortBuffer, bufXSize, bufYSize, pixelSpace, lineSpace);

                    result = ToByteArray(shortBuffer);
                    break;
                }
                case DataType.GDT_UInt32:
                case DataType.GDT_Int32:
                {
                    var intBuffer = new int[xSize * ySize];
                    band.ReadRaster(xOff, yOff, xSize, ySize, intBuffer, bufXSize, bufYSize, pixelSpace, lineSpace);

                    result = ToByteArray(intBuffer);
                    break;
                }
                case DataType.GDT_Float32:
                {
                    var singleBuffer = new Single[xSize * ySize];
                    band.ReadRaster(xOff, yOff, xSize, ySize, singleBuffer, bufXSize, bufYSize, pixelSpace, lineSpace);

                    result = ToByteArray(singleBuffer);
                    break;
                }
                case DataType.GDT_Float64:
                {
                    var floatBuffer = new Single[xSize * ySize];
                    band.ReadRaster(xOff, yOff, xSize, ySize, floatBuffer, bufXSize, bufYSize, pixelSpace, lineSpace);
                    result = ToByteArray(floatBuffer);
                    break;
                }
                case DataType.GDT_Unknown:
                    break;
                case DataType.GDT_CInt16:
                    break;
                case DataType.GDT_CInt32:
                    break;
                case DataType.GDT_CFloat32:
                    break;
                case DataType.GDT_CFloat64:
                    break;
                case DataType.GDT_TypeCount:
                    break;
                default:
                    //todo See https://blog.csdn.net/zhuimengshizhe87/article/details/19427323
                    throw new NotSupportedException("GDT_Unkonwn or complex type(eg CInt CFloat) not supported now.");
            }

            return result;
        }

        private static byte[] ToByteArray<T>(T[] arr) where T : struct
        {
            var type = typeof(T);
            int typeSize;

            if (type == typeof(short))
            {
                typeSize = sizeof(short);
            }
            else if (type == typeof(int))
            {
                typeSize = sizeof(int);
            }
            else if (type == typeof(Single))
            {
                typeSize = sizeof(Single);
            }
            else if (type == typeof(float))
            {
                typeSize = sizeof(float);
            }
            else
            {
                throw new NotSupportedException("Only support short,int,single,float now.");
            }

            var result = new byte[arr.Length * typeSize];
            Buffer.BlockCopy(arr, 0, result, 0, result.Length);

            return result;
        }

        private static Envelope GetEnvelope(Dataset dataset)
        {
            // no rotation...use default transform
            var geoTransform = new GeoTransform(dataset);
            if (geoTransform.IsIdentity)
                geoTransform = new GeoTransform(-0.5, dataset.RasterYSize + 0.5);

            // image pixels
            double dblW = dataset.RasterXSize;
            double dblH = dataset.RasterYSize;

            var left = geoTransform.EnvelopeLeft(dblW, dblH);
            var right = geoTransform.EnvelopeRight(dblW, dblH);
            var top = geoTransform.EnvelopeTop(dblW, dblH);
            var bottom = geoTransform.EnvelopeBottom(dblW, dblH);

            return new Envelope(left, right, bottom, top);
        }

        /// <summary>
        /// Caculate origin,width and height in pixel space when reading raster image with a 2D BBox
        /// </summary>
        /// <param name="extent">Image extent(geo space)</param>
        /// <returns>Image origin, width and height in pixel space</returns>
        private (int xOff, int yOff, int xSize, int ySize) GroundToImage(Envelope extent)
        {
            var leftUpPixel = Metadata.Transform.GroundToImage(new Coordinate(extent.MinX, extent.MaxY));
            var rightDownPixel = Metadata.Transform.GroundToImage(new Coordinate(extent.MaxX, extent.MinY));

            var xSize = Math.Abs((int)(rightDownPixel.X - leftUpPixel.X));
            var ySize = Math.Abs((int)(leftUpPixel.Y - rightDownPixel.Y));
            var xOff = (int)leftUpPixel.X;
            var yOff = (int)leftUpPixel.Y;

            return (xOff, yOff, xSize, ySize);
        }
    }
}
