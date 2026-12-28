using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using NetTopologySuite;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index;
using NetTopologySuite.IO;
using NetTopologySuite.IO.ShapeFile.Extended;
using ProjNet.CoordinateSystems;
using ZMap.Indexing;
using ZMap.Infrastructure;

namespace ZMap.Source.ShapeFile;

internal sealed class ShapeFileSource : IDisposable, IFilePolicySource
{
    /// <summary>数据源名称。</summary>
    public string Name { get; set; }
    /// <summary>数据源键。</summary>
    public string Key { get; set; }
    /// <summary>数据源的 EPSG 空间参考标识。</summary>
    public int Srid { get; set; }
    /// <summary>数据源的坐标参考系统。</summary>
    public CoordinateSystem CoordinateSystem { get; set; }
    /// <summary>读取主文件和配套文件时使用的目录策略。</summary>
    public SourceFilePolicy FilePolicy { get; set; }
    /// <summary>
    /// 文件路径
    /// </summary>
    public string File { get; }

    private static readonly CoordinateSystemFactory CoordinateSystemFactory = new();

    private readonly int? _configuredSrid;
    private GeometryFactory _geometryFactory;
    private SnapshotState _snapshot;
    private int _disposed;

    private sealed class SnapshotState(string file)
    {
        public readonly string File = file;

        // 同一数据源实例的几何有效性只计算一次并在克隆/请求间复用。
        public readonly ConcurrentDictionary<uint, bool> GeometryValidity = new();
        public int References = 1;
    }

    // ReSharper disable once InconsistentNaming
    public ShapeFileSource(string file, int? configuredSrid = null)
    {
        File = new FileInfo(file).FullName;
        _configuredSrid = configuredSrid is > 0 ? configuredSrid : null;
        if (_configuredSrid.HasValue)
        {
            // 配置文件中的 sourceSRID 优先，不依赖 .prj 的规范性。
            Srid = _configuredSrid.Value;
        }
        else
        {
            CoordinateSystem = GetCoordinateSystem(file);
            if (CoordinateSystem != null)
            {
                Srid = (int)CoordinateSystem.AuthorityCode;
            }
        }

        _geometryFactory =
            NtsGeometryServices.Instance.CreateGeometryFactory(new PrecisionModel(), Srid);
    }

    public ShapeFileSource Clone()
    {
        var clone = (ShapeFileSource)MemberwiseClone();
        clone._disposed = 0;
        if (_snapshot != null) Interlocked.Increment(ref _snapshot.References);
        return clone;
    }

    public Task LoadAsync()
    {
        if (_snapshot != null) return Task.CompletedTask;
        FilePolicy?.Validate(File);
        FilePolicy?.Validate(Path.ChangeExtension(File, ".dbf"));
        FilePolicy?.Validate(Path.ChangeExtension(File, ".shx"));
        FilePolicy?.Validate(Path.ChangeExtension(File, ".prj"));
        var snapshot = new SnapshotState(File);
        try
        {
            if (_configuredSrid.HasValue)
            {
                Srid = _configuredSrid.Value;
            }
            else
            {
                CoordinateSystem = GetCoordinateSystem(snapshot.File);
                if (CoordinateSystem != null) Srid = (int)CoordinateSystem.AuthorityCode;
            }

            _geometryFactory = NtsGeometryServices.Instance.CreateGeometryFactory(new PrecisionModel(), Srid);
            using var dbase = new DbaseReader(Path.ChangeExtension(snapshot.File, ".dbf"));
            // 同一原路径文件可能已被替换，重新建立对应空间索引，避免复用旧索引。
            Cache.Remove(snapshot.File);
            BuildSpatialIndex(snapshot);
            _snapshot = snapshot;
        }
        catch
        {
            Cache.Remove(snapshot.File);
            throw;
        }
        return Task.CompletedTask;
    }

    /// <summary>加载文件快照前观察取消。</summary>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>文件加载任务。</returns>
    /// <exception cref="OperationCanceledException">加载前请求已取消。</exception>
    public Task LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LoadAsync();
    }

    public async IAsyncEnumerable<Feature> GetFeaturesAsync(
        Envelope extent,
        string fitler,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(fitler))
            throw new NotSupportedException("ShapeFile request filtering is not supported.");
        FilePolicy?.Validate(File);
        FilePolicy?.Validate(Path.ChangeExtension(File, ".dbf"));
        FilePolicy?.Validate(Path.ChangeExtension(File, ".shx"));
        if (_snapshot == null) await LoadAsync();
        var file = _snapshot.File;
        if (Srid == -1)
        {
            yield break;
        }

        // TODO:
        // var predicate = Filter?.ToPredicate();
        var spatialIndex = BuildSpatialIndex(_snapshot);

        var spatialIndexItems = GetObjectIDsInView(spatialIndex, extent);
        if (spatialIndexItems.Count == 0)
        {
            yield break;
        }

        using var mapping = MemoryMappedFileCache.Shared.Acquire(file);
        await using var streamReader = mapping.CreateViewStream();
        using var binaryReader = new BinaryReader(streamReader, Encoding.Unicode);
        using var dbaseFile = new DbaseReader(Path.ChangeExtension(file, ".dbf"));

        foreach (var spatialIndexItem in spatialIndexItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var feature = GetOrCreate(extent, binaryReader, dbaseFile, spatialIndexItem);

            // TODO:
            // if (predicate != null)
            // {
            //     if (predicate(feature))
            //     {
            //         features.Add(feature);
            //     }
            // }
            // else
            {
                if (feature != null)
                {
                    yield return feature;
                }
            }
        }
    }

    // 每个私有文件版本维护独立索引，构建失败时不能发布候选。
    private static ISpatialIndex<SpatialIndexItem> BuildSpatialIndex(SnapshotState snapshot)
    {
        var file = snapshot.File;
        lock (typeof(ShapeFileSource))
        {
            return Cache.GetOrCreate(file, entry =>
            {
                using var mapping = MemoryMappedFileCache.Shared.Acquire(file);
                using var stream = mapping.CreateViewStream();
                using var reader = new BinaryReader(stream, Encoding.Unicode);
                var result = SpatialIndexFactory.Create(file, reader, SpatialIndexType.STRTree);
                entry.SetValue(result);
                entry.SetSlidingExpiration(TimeSpan.FromDays(365));
                return result;
            });
        }
    }

    public Envelope Envelope => null;

    public override string ToString()
    {
        return $"Path: {File}";
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0 || _snapshot == null ||
            Interlocked.Decrement(ref _snapshot.References) != 0)
            return;
    }

    // public Func<Feature, bool> Predicate { get; set; }

    private Feature GetOrCreate(Envelope queryExtent, BinaryReader binaryReader, DbaseReader dbaseFile,
        SpatialIndexItem spatialIndexItem)
    {
        var attributes = GetAttribute(dbaseFile, (int)spatialIndexItem.Index);
        var geometry = ReadGeometry(spatialIndexItem, binaryReader);

        if (geometry == null
            || !IsValidGeometry(spatialIndexItem.Index, geometry)
            || !queryExtent.Intersects(geometry.EnvelopeInternal))
        {
            return null;
        }

        var dict = new Dictionary<string, object>();
        foreach (var name in attributes.GetNames())
        {
            var value = attributes[name];
            if (value is string v)
            {
                value = v.Replace("\0", "").Trim();
            }

            dict.Add(name, value);
        }

        var feature = new Feature(geometry, dict);
        return feature;
    }

    private bool IsValidGeometry(uint index, Geometry geometry)
    {
        return _snapshot.GeometryValidity.GetOrAdd(index, _ => geometry.IsValid);
    }

    private IAttributesTable GetAttribute(DbaseReader dbaseFile, int index)
    {
        return dbaseFile.ReadEntry(index);
    }

    private CoordinateSystem GetCoordinateSystem(string path)
    {
        var projPath = path.Replace(".shp", ".prj");
        if (!System.IO.File.Exists(projPath))
        {
            return null;
        }

        var coordinateSystem =
            CoordinateSystemFactory.CreateFromWkt(System.IO.File.ReadAllText(Path.Combine(projPath)));
        return coordinateSystem;
    }

    private List<SpatialIndexItem> GetObjectIDsInView(ISpatialIndex<SpatialIndexItem> tree, Envelope bbox)
    {
        //Use the spatial index to get a list of features whose boundingBox intersects bbox
        var res = tree.Query(bbox);

        /*Sort oids so we get a forward only read of the shapefile*/
        var ret = new List<SpatialIndexItem>(res);
        ret.Sort((a, b) => (int)(a.Index - b.Index));

        return ret;
    }

    private Geometry ReadGeometry(SpatialIndexItem item, BinaryReader reader)
    {
        var diff = item.Offset - reader.BaseStream.Position;
        reader.BaseStream.Seek(diff, SeekOrigin.Current);

        //Skip record number
        reader.BaseStream.Seek(8, SeekOrigin.Current);

        var bytes = reader.ReadBytes(item.Length);
        using var geometryReader = new BigEndianBinaryReader(new MemoryStream(bytes));

        var typeValue = geometryReader.ReadInt32();
        if (typeValue == 0)
        {
            return null;
        }

        var type = (ShapeGeometryType)typeValue;
        var handler = Shapefile.GetShapeHandler(type);

        geometryReader.BaseStream.Seek(0, 0);

        var geometry = handler.Read(geometryReader, item.Length, _geometryFactory);
        return geometry;
    }
}
