using System;
using System.Collections.Immutable;
using System.Linq;
using NetTopologySuite.Geometries;
using ZMap.TileGrid;

namespace ZMap.Engine.Runtime;

/// <summary>
/// 运行时快照网格集的只读查询门面，避免调用方接触内部可变的 <see cref="GridSet"/> 对象。
/// </summary>
public sealed class RuntimeGridSet
{
    private readonly Envelope _extent;
    private readonly ImmutableDictionary<string, RuntimeGridMatrix> _matricesByName;

    internal RuntimeGridSet(GridSet source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Name = source.Name;
        Srid = source.SRID;
        TileWidth = source.TileWidth;
        TileHeight = source.TileHeight;
        YBaseToggle = source.YBaseToggle;
        YCoordinateFirst = source.YCoordinateFirst;
        _extent = source.Extent?.Copy() ?? new Envelope();
        Matrices = source.GridLevels.Values
            .OrderBy(grid => grid.Index)
            .Select(grid => new RuntimeGridMatrix(grid.Index, grid.Name, grid.NumTilesWidth,
                grid.NumTilesHeight, grid.Resolution, grid.ScaleDenominator))
            .ToImmutableArray();
        _matricesByName = Matrices.ToImmutableDictionary(matrix => matrix.Name, StringComparer.Ordinal);
    }

    /// <summary>网格集名称。</summary>
    public string Name { get; }

    /// <summary>网格集空间参考标识。</summary>
    public int Srid { get; }

    /// <summary>瓦片像素宽度。</summary>
    public int TileWidth { get; }

    /// <summary>瓦片像素高度。</summary>
    public int TileHeight { get; }

    /// <summary>纵坐标是否从顶部开始。</summary>
    public bool YBaseToggle { get; }

    /// <summary>输出坐标是否先纵后横。</summary>
    public bool YCoordinateFirst { get; }

    /// <summary>只读矩阵元数据集合，按矩阵序号升序排列。</summary>
    public ImmutableArray<RuntimeGridMatrix> Matrices { get; }

    /// <summary>获取网格集范围的副本，修改返回值不会影响快照。</summary>
    public Envelope Extent => _extent.Copy();

    /// <summary>按名称查找矩阵元数据。</summary>
    /// <param name="name">矩阵标识；为空或不存在时返回 false。</param>
    /// <param name="matrix">匹配的只读矩阵元数据；未找到时为 null。</param>
    /// <returns>矩阵存在时为 true。</returns>
    public bool TryGetMatrix(string name, out RuntimeGridMatrix matrix)
    {
        if (string.IsNullOrEmpty(name))
        {
            matrix = null;
            return false;
        }

        return _matricesByName.TryGetValue(name, out matrix);
    }

    /// <summary>按比例尺分母选择最接近的矩阵元数据。</summary>
    /// <param name="scaleDenominator">目标比例尺分母。</param>
    /// <returns>最接近的矩阵；网格集无矩阵时返回 null。</returns>
    public RuntimeGridMatrix GetNearestMatrix(double scaleDenominator)
    {
        RuntimeGridMatrix nearest = null;
        var nearestDistance = double.MaxValue;
        foreach (var matrix in Matrices)
        {
            var distance = Math.Abs(matrix.ScaleDenominator - scaleDenominator);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = matrix;
            }
        }

        return nearest;
    }

    /// <summary>按输出坐标与矩阵计算瓦片行列号。</summary>
    /// <param name="x">输出坐标系横坐标。</param>
    /// <param name="y">输出坐标系纵坐标。</param>
    /// <param name="matrixName">矩阵标识。</param>
    /// <returns>矩阵标识及瓦片行列号。</returns>
    /// <exception cref="ArgumentException">矩阵不存在。</exception>
    public (string Z, int X, int Y) GetTileCoordinate(double x, double y, string matrixName)
    {
        if (!TryGetMatrix(matrixName, out var matrix))
        {
            throw new ArgumentException($"Grid matrix '{matrixName}' does not exist.", nameof(matrixName));
        }

        var originX = _extent.MinX;
        var originY = YBaseToggle ? _extent.MinY : _extent.MaxY;
        var tileCoordX = (x - originX) / matrix.Resolution / TileWidth;
        var tileCoordY = (YBaseToggle ? y - originY : originY - y) / matrix.Resolution / TileHeight;
        var roundedX = Math.Floor(Math.Round(tileCoordX, 10));
        var roundedY = Math.Floor(Math.Round(tileCoordY, 10));
        return (matrixName, (int)roundedX, (int)roundedY);
    }

    /// <summary>按矩阵、列和行计算瓦片范围及比例尺。</summary>
    /// <param name="matrixName">矩阵标识。</param>
    /// <param name="tileX">瓦片列号。</param>
    /// <param name="tileY">瓦片行号。</param>
    /// <returns>瓦片范围与比例尺；矩阵不存在时返回 null。</returns>
    public TileEnvelope GetEnvelope(string matrixName, long tileX, long tileY)
    {
        if (!TryGetMatrix(matrixName, out var matrix))
        {
            return null;
        }

        var tileLength = matrix.Resolution * TileWidth;
        var tileHeight = matrix.Resolution * TileHeight;
        var minX = _extent.MinX + tileX * tileLength;
        var maxX = minX + tileLength;
        double minY, maxY;
        if (YBaseToggle)
        {
            minY = _extent.MinY + tileY * tileHeight;
            maxY = minY + tileHeight;
        }
        else
        {
            maxY = _extent.MaxY - tileY * tileHeight;
            minY = maxY - tileHeight;
        }

        return new TileEnvelope
        {
            Extent = new Envelope(minX, maxX, minY, maxY),
            ScaleDenominator = matrix.ScaleDenominator
        };
    }
}
