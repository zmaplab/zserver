using System.Globalization;

namespace ZMap.Ogc.Wms;

public static class ParameterValidator
{
    private const int MaxMapWidth = 4096;
    private const int MaxMapHeight = 4096;

    public static ValidateResult VerifyAndBuildWmsGetMapArguments(
        string layers,
        string srs, string bbox,
        int width, int height, string format, string styles, string filter)
    {
        if (string.IsNullOrWhiteSpace(layers))
        {
            return new ValidateResult(null, "LayerNotDefined", "No layers have been requested");
        }

        if (string.IsNullOrWhiteSpace(format))
        {
            return new ValidateResult(null, "InvalidFormat", "No output map format requested");
        }

        if (string.IsNullOrWhiteSpace(srs))
        {
            return new ValidateResult(null, "InvalidSRS", "No srs requested");
        }

        if (!int.TryParse(srs.Replace("EPSG:", ""), out var srid))
        {
            return new ValidateResult(null, "InvalidSRS", "SRS is not valid");
        }

        if (string.IsNullOrWhiteSpace(bbox))
        {
            return new ValidateResult(null, "MissingBBox", "GetMap requests must include a BBOX parameter");
        }

        var points = bbox.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (points.Length != 4 || !float.TryParse(points[0], CultureInfo.InvariantCulture, out var x1) ||
            !float.TryParse(points[1], CultureInfo.InvariantCulture, out var y1)
            || !float.TryParse(points[2], CultureInfo.InvariantCulture, out var x2)
            || !float.TryParse(points[3], CultureInfo.InvariantCulture, out var y2))
        {
            return new ValidateResult(null, "InvalidBBox", $"The request bounding box is invalid: {bbox}");
        }

        if (x2 - x1 <= 0 || y2 - y1 <= 0)
        {
            return new ValidateResult(null, "InvalidBBox", $"The request bounding box has zero area: {bbox}");
        }

        if (width <= 0 || height <= 0 || width > MaxMapWidth || height > MaxMapHeight)
        {
            return new ValidateResult(
                null, "MissingOrInvalidParameter",
                $"Requested map size is invalid or exceeds the limit. WIDTH must be between 1 and {MaxMapWidth}, " +
                $"and HEIGHT must be between 1 and {MaxMapHeight}. " +
                $"Got WIDTH={width}, HEIGHT={height}");
        }

        var list = new List<(string Group, string Layer)>();
        var layerNames = layers.Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var layer in layerNames)
        {
            var layerQuery = layer.Split(':', StringSplitOptions.RemoveEmptyEntries);

            switch (layerQuery.Length)
            {
                case 2:
                    list.Add((layerQuery[0], layerQuery[1]));
                    break;
                case 1:
                    list.Add((null, layerQuery[0]));
                    break;
                default:
                {
                    return new ValidateResult(null, "LayerDefinedError", $"layer defined error {layers}");
                }
            }
        }

        if (list.Count == 0)
        {
            return new ValidateResult(null, "LayerNotDefined", $"can not find layer {layers}");
        }

        var filterList = string.IsNullOrEmpty(filter)
            ? []
            : filter.Split(';', StringSplitOptions.RemoveEmptyEntries);

        if (filterList.Length > 0 && filterList.Length != layerNames.Length)
        {
            return new ValidateResult(null, "FilterDefinedError", "filter count not match layer count");
        }

        var styleList = string.IsNullOrEmpty(styles)
            ? []
            : styles.Split(';', StringSplitOptions.RemoveEmptyEntries);

        if (styleList.Length > 0 && styleList.Length != layerNames.Length)
        {
            return new ValidateResult(null, "StyleDefinedError", "style count not match layer count");
        }

        var envelope = new Envelope(x1, x2, y1, y2);
        return new ValidateResult(new RequestParameters(envelope, srid, list, styleList, filterList), null, null);
    }

    public static ValidateResult VerifyAndBuildWmsGetFeatureInfoArguments(
        string layers, string srs, string bbox,
        int width, int height, double x, double y, int featureCount)
    {
        if (string.IsNullOrEmpty(layers))
        {
            return new ValidateResult(null, "LayerNotDefined", "No layers have been requested");
        }

        if (string.IsNullOrEmpty(srs))
        {
            return new ValidateResult(null, "InvalidSRS", "No srs requested");
        }

        if (!int.TryParse(srs.Replace("EPSG:", ""), out var srid))
        {
            return new ValidateResult(null, "InvalidSRS", "SRS is not valid");
        }

        if (string.IsNullOrEmpty(bbox))
        {
            return new ValidateResult(null, "MissingBBox", "GetFeatureInfo requests must include a BBOX parameter");
        }

        var points = bbox.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (points.Length != 4 || !float.TryParse(points[0], CultureInfo.InvariantCulture, out var x1) ||
            !float.TryParse(points[1], CultureInfo.InvariantCulture, out var y1)
            || !float.TryParse(points[2], CultureInfo.InvariantCulture, out var x2)
            || !float.TryParse(points[3], CultureInfo.InvariantCulture, out var y2))
        {
            return new ValidateResult(null, "InvalidBBox", $"The request bounding box is invalid: {bbox}");
        }

        if (x2 - x1 <= 0 || y2 - y1 <= 0)
        {
            return new ValidateResult(null, "InvalidBBox", $"The request bounding box has zero area: {bbox}");
        }

        if (width <= 0 || height <= 0 || width > MaxMapWidth || height > MaxMapHeight)
        {
            return new ValidateResult(null, "MissingOrInvalidParameter",
                $"Requested map size is invalid or exceeds the limit. WIDTH must be between 1 and {MaxMapWidth}, " +
                $"and HEIGHT must be between 1 and {MaxMapHeight}. " +
                $"Got WIDTH={width}, HEIGHT={height}");
        }

        // if (x < 0 || y < 0 || x > width || y > height)
        // {
        //     return new ModeState($"x, y is invalid", "InvalidXY");
        // }

        if (featureCount <= 0)
        {
            return new ValidateResult(null, "InvalidFeatureCount", "featureCount is invalid");
        }

        var list = new List<(string Group, string Layer)>();
        foreach (var layer in layers.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var layerQuery = layer.Split(':', StringSplitOptions.RemoveEmptyEntries);

            switch (layerQuery.Length)
            {
                case 2:
                    list.Add((layerQuery[0], layerQuery[1]));

                    break;
                case 1:
                    list.Add((null, layerQuery[0]));
                    break;
                default:
                {
                    // todo: 重新描述错误
                    return new ValidateResult(null, "LayerNotDefined", $"Could not find layer {layer}");
                }
            }
        }

        if (list.Count == 0)
        {
            return new ValidateResult(null, "LayerNotDefined", $"Could not find layer {layers}");
        }

        var envelope = new Envelope(x1, x2, y1, y2);
        return new ValidateResult(new RequestParameters(envelope, srid, list, null, null), null, null);
    }
}
