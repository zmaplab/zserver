using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using ZMap.Infrastructure;
using ZMap.TileGrid;

namespace ZMap.Configuration.Stores;

/// <summary>
/// 自定义栅格金字塔集合
/// </summary>
public static class GridSetStore
{
    /// <summary>由配置构建候选网格集，自定义名称覆盖同名内置网格。</summary>
    /// <param name="configurations">候选配置文档，不能为 null。</param>
    /// <returns>供快照复制的网格集合。</returns>
    public static IReadOnlyCollection<GridSet> Build(IEnumerable<JObject> configurations)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        var grids = DefaultGridSets.All.ToDictionary(grid => grid.Name, StringComparer.Ordinal);
        var configuredNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var configuration in configurations)
        {
            var sections = configuration.SelectToken("gridSets");
            if (sections == null)
            {
                continue;
            }

            if (sections is not JObject)
                throw new ArgumentException("gridSets must be an object.");

            foreach (var section in sections.Children<JProperty>())
            {
                var name = section.Name;
                if (string.IsNullOrWhiteSpace(name) || section.Value is not JObject || !configuredNames.Add(name))
                    throw new ArgumentException($"Invalid or duplicate grid set '{name}'.");

                var entity = section.Value.ToObject<GridSetEntity>();

                var crs = CoordinateReferenceSystem.Get(entity.SRID);
                if (crs == null)
                {
                    throw new Exception("SRID is not exists or supported");
                }

                if (entity.Extent == null || entity.Extent.Length != 4)
                {
                    throw new ArgumentException("GridSet extent should be 4 numbers");
                }

                var extent = new Envelope(entity.Extent[0], entity.Extent[1], entity.Extent[2],
                    entity.Extent[3]);

                int tileWidth;
                int tileHeight;
                if (entity.TileSize == null)
                {
                    tileWidth = 256;
                    tileHeight = 256;
                }
                else if (entity.TileSize.Length == 1)
                {
                    if (entity.TileSize[0] <= 0)
                    {
                        throw new ArgumentException("Tile width/height in grid set should large than 0");
                    }

                    tileWidth = entity.TileSize[0];
                    tileHeight = tileWidth;
                }
                else
                {
                    if (entity.TileSize[0] <= 0)
                    {
                        throw new ArgumentException("Tile width in grid set should large than 0");
                    }

                    if (entity.TileSize[1] <= 0)
                    {
                        throw new ArgumentException("Tile height in grid set should large than 0");
                    }

                    tileWidth = entity.TileSize[0];
                    tileHeight = entity.TileSize[1];
                }

                GridSet g;
                if (entity.Levels == null)
                {
                    g = GridSetFactory.CreateGridSet(
                        name,
                        entity.SRID,
                        extent,
                        entity.AlignTopLeft,
                        entity.Resolutions == null || entity.Resolutions.Length == 0 ? null : entity.Resolutions,
                        entity.ScaleDenominators == null || entity.ScaleDenominators.Length == 0
                            ? null
                            : entity.ScaleDenominators,
                        entity.MetersPerUnit,
                        entity.PixelSize ?? GridSetFactory.DefaultPixelSizeMeter,
                        null,
                        tileWidth,
                        tileHeight,
                        entity.YCoordinateFirst);
                }
                else
                {
                    g = GridSetFactory.CreateGridSet(
                        name,
                        entity.SRID,
                        extent,
                        entity.AlignTopLeft,
                        entity.Levels.Value,
                        entity.MetersPerUnit,
                        entity.PixelSize ?? GridSetFactory.DefaultPixelSizeMeter,
                        tileWidth,
                        tileHeight,
                        entity.YCoordinateFirst);
                }

                grids[name] = g;
            }
        }

        return grids.Values.ToArray();
    }

    [SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Local")]
    private class GridSetEntity
    {
        public int SRID { get; set; }
        public int[] Extent { get; set; }
        public bool AlignTopLeft { get; set; }
        public int? Levels { get; set; }
        public double? PixelSize { get; set; }
        public double? MetersPerUnit { get; set; }
        public int[] TileSize { get; set; }
        public bool YCoordinateFirst { get; set; }
        public double[] Resolutions { get; set; }
        public double[] ScaleDenominators { get; set; }
    }
}