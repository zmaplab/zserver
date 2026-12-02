namespace ZMap.Infrastructure;

/// <summary>
/// 地理空间计算相关的方法
/// </summary>
public static class GeographicUtility
{
    /// <summary>
    /// 按 EPSG:4326 请求范围中心计算局部地面比例尺，假设图像宽高相等。
    /// </summary>
    /// <param name="envelope">经纬度范围。</param>
    /// <param name="width">图像宽度，须大于零。</param>
    /// <param name="dpi">输出 DPI，须为正的有限数。</param>
    /// <returns>请求中心的局部比例尺分母。</returns>
    /// <exception cref="ArgumentException">范围、图像尺寸或 DPI 无效。</exception>
    [SuppressMessage("ReSharper", "InconsistentNaming")]
    public static double CalculateOGCScale(Envelope envelope, int width, double dpi)
    {
        return CalculateLocalScale(envelope, 4326, width, width, dpi);
    }

    /// <summary>
    /// 按请求范围中心计算局部地面比例尺，假设图像宽高相等。
    /// </summary>
    /// <param name="envelope">请求范围。</param>
    /// <param name="srid">空间参考的 EPSG 编号。</param>
    /// <param name="width">图像宽度和假定高度，须大于零。</param>
    /// <param name="dpi">输出 DPI，须为正的有限数。</param>
    /// <returns>请求中心的局部比例尺分母。</returns>
    /// <exception cref="ArgumentException">范围、图像尺寸、DPI 或坐标系无效。</exception>
    [SuppressMessage("ReSharper", "InconsistentNaming")]
    public static double CalculateOGCScale(Envelope envelope, int srid, int width, double dpi)
    {
        return CalculateLocalScale(envelope, srid, width, width, dpi);
    }

    /// <summary>计算请求中心处水平及垂直像素地面长度的平均值对应的比例尺分母。</summary>
    /// <param name="envelope">请求范围，坐标顺序为横轴、纵轴。</param>
    /// <param name="srid">请求范围的 EPSG 空间参考编号。</param>
    /// <param name="width">图像宽度，必须大于零。</param>
    /// <param name="height">图像高度，必须大于零。</param>
    /// <param name="dpi">输出 DPI，必须为正的有限数。</param>
    /// <returns>请求中心的局部地面比例尺分母。</returns>
    /// <exception cref="ArgumentException">范围、尺寸、DPI 或坐标系无效。</exception>
    public static double CalculateLocalScale(Envelope envelope, int srid, int width, int height, double dpi)
    {
        if (envelope == null || envelope.IsNull || width <= 0 || height <= 0 ||
            !double.IsFinite(dpi) || dpi <= 0)
        {
            throw new ArgumentException("地图范围、图像尺寸或 DPI 无效");
        }

        var crs = CoordinateReferenceSystem.Get(srid);
        if (crs is not GeographicCoordinateSystem && crs is not ProjectedCoordinateSystem)
        {
            throw new ArgumentException($"不支持空间参考 EPSG:{srid}");
        }

        var x = (envelope.MinX + envelope.MaxX) / 2;
        var y = (envelope.MinY + envelope.MaxY) / 2;
        var dx = envelope.Width / width / 2;
        var dy = envelope.Height / height / 2;
        var transformation = srid == 4326 ? null : CoordinateReferenceSystem.CreateTransformation(srid, 4326);
        if (srid != 4326 && transformation == null)
        {
            throw new ArgumentException($"无法将 EPSG:{srid} 转换为 EPSG:4326");
        }

        (double x, double y) ToGeographic(double px, double py) =>
            transformation == null ? (px, py) : transformation.MathTransform.Transform(px, py);

        var left = ToGeographic(x - dx, y);
        var right = ToGeographic(x + dx, y);
        var bottom = ToGeographic(x, y - dy);
        var top = ToGeographic(x, y + dy);
        var resolution = (SphericalDistance(left, right) + SphericalDistance(bottom, top)) / 2;
        return resolution * dpi / 0.0254;
    }

    private static double SphericalDistance((double x, double y) first, (double x, double y) second)
    {
        const double radius = 6371008.8;
        var lat1 = first.y * Math.PI / 180;
        var lat2 = second.y * Math.PI / 180;
        var dLat = lat2 - lat1;
        var dLon = (second.x - first.x) * Math.PI / 180;
        var a = Math.Pow(Math.Sin(dLat / 2), 2) +
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2) * Math.Cos(lat1) * Math.Cos(lat2);
        return 2 * radius * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }

    /// <summary>
    /// Calculate the Representative Fraction Scale for a Lat/Long map.
    /// </summary>
    /// <param name="lon1">LowerLeft Longitude</param>
    /// <param name="lon2">LowerRight Longitude</param>
    /// <param name="lat">LowerLeft Latitude</param>
    /// <param name="widthPage">The width of the display area</param>
    /// <param name="dpi">DPI used to render the map</param>
    /// <returns></returns>
    public static double CalculateScaleLatLong(double lon1, double lon2, double lat, double widthPage, int dpi)
    {
        var distance = GreatCircleDistanceReflex(lon1, lon2, lat);
        var scale = CalculateScaleNonLatLong(distance, widthPage, 1, dpi);
        return scale;
    }

    public static double GreatCircleDistanceReflex(double lon1, double lon2, double lat)
    {
        var lonDistance = Math.Abs(lon2 - lon1);
        lat = Math.Abs(lat);
        if (lat >= 90.0)
        {
            lat = 89.999;
        }

        var distance = Math.Cos(lat * Defaults.DegToRad) * Defaults.MetersPerDegreeAtEquator * lonDistance;
        return distance;
    }

    public static double CalculateScaleNonLatLong(double mapWidthMeters, double mapSizeWidth, double mapUnitFactor,
        int dpi)
    {
        var pixelPerInch = dpi;
        double ratio;

        if (mapSizeWidth <= 0)
        {
            return 0.0;
        }

        var mapWidth = mapWidthMeters * mapUnitFactor;
        try
        {
            // todo: 去掉 try?
            var pageWidth = mapSizeWidth / pixelPerInch * 0.0254;
            ratio = Math.Abs(mapWidth / pageWidth);
        }
        catch
        {
            ratio = 0.0;
        }

        return ratio;
    }

    public static (double Lat, double Lon) CalculateLatLongFromGrid(Envelope bbox, double pixelWidth,
        double pixelHeight, int x, int y)
    {
        var lon = (float)bbox.MinX + pixelWidth * x;
        var lat = (float)bbox.MinY + pixelHeight * y;
        return (lat, lon);
    }
}
