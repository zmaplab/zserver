using System;
using System.IO;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap.Indexing;
using ZMap.Source.ShapeFile;

namespace ZServer.Tests;

public class SpatialIndexTests
{
    [Fact]
    public void SaveAndReload()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-spatial-index-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var shpPath = Path.Combine(directory, "osmbuildings.shp");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "shapes/osmbuildings.shp"), shpPath);
            using var reader = new BinaryReader(File.OpenRead(shpPath));
            SpatialIndexFactory.Create(shpPath, reader, SpatialIndexType.STRTree);
            var index = SpatialIndexFactory.Load(Path.ChangeExtension(shpPath, ".sidx"), SpatialIndexType.STRTree);
            var list = index.Query(new Envelope(-180, 180, -90, 90));
            Assert.Equal(1056, list.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
