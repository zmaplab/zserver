using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using Newtonsoft.Json.Linq;
using ZMap.SLD;
using ZMap.Style;

namespace ZServer.Store;

public class SldStore : ISldStore
{
    private ConcurrentDictionary<string, List<StyleGroup>> _cache = new();
    private readonly string _directory;

    /// <summary>创建 SLD 存储，默认从工作目录下的 sld 目录加载。</summary>
    /// <param name="directory">SLD 文件所在目录，不能为空。</param>
    /// <exception cref="ArgumentException">目录为空。</exception>
    public SldStore(string directory = "sld")
    {
        _directory = !string.IsNullOrWhiteSpace(directory)
            ? directory : throw new ArgumentException("SLD directory cannot be empty.", nameof(directory));
    }

    public Task<List<StyleGroup>> FindAsync(string name)
    {
        var result = Volatile.Read(ref _cache).GetValueOrDefault(name);
        return Task.FromResult(result);
    }

    public Task RefreshAsync(List<JObject> configurations)
    {
        return RefreshCaptured(CaptureFiles());
    }

    internal IReadOnlyDictionary<string, byte[]> CaptureFiles()
    {
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        if (!Directory.Exists(_directory))
        {
            return files;
        }
        foreach (var file in Directory.GetFiles(_directory))
            files.Add(Path.GetFileName(file), File.ReadAllBytes(file));
        return files;
    }

    internal Task RefreshCaptured(IReadOnlyDictionary<string, byte[]> files)
    {
        var next = new ConcurrentDictionary<string, List<StyleGroup>>();
        foreach (var file in files)
        {
            using var stream = new MemoryStream(file.Value, writable: false);
            var sld = StyledLayerDescriptor.Load(stream);
            ValidateStaticParameters(sld);
            var visitor = new SldStyleVisitor();
            sld.Accept(visitor, null);
            string layerName = null;
            if (sld.Layers?.SingleOrDefault() is NamedLayer namedLayer)
            {
                if (string.IsNullOrWhiteSpace(namedLayer.Name))
                    throw new InvalidOperationException($"SLD '{sld.Name}' has an empty NamedLayer name.");
                foreach (var rule in visitor.StyleGroups)
                    rule.SldLayerName = namedLayer.Name;
                layerName = namedLayer.Name;
            }

            if (string.IsNullOrWhiteSpace(sld.Name))
            {
                continue;
            }

            if (!next.TryAdd(sld.Name, new SldStyleGroups(layerName, visitor.StyleGroups)))
                throw new InvalidOperationException($"Duplicate SLD name '{sld.Name}'.");
        }
        Volatile.Write(ref _cache, next);

        return Task.CompletedTask;
    }

    // 仅转换有静态文本的 SLD 参数；无法正确构建的嵌套表达式明确拒绝。
    private static void ValidateStaticParameters(StyledLayerDescriptor descriptor)
    {
        foreach (var layer in descriptor.Layers ?? [])
        {
            if (layer is not NamedLayer namedLayer)
                continue;
            foreach (var style in (namedLayer.Styles ?? []).OfType<UserStyle>())
            foreach (var featureStyle in style.FeatureTypeStyles ?? [])
            foreach (var rule in featureStyle.Rules ?? [])
            foreach (var symbol in rule.Symbolizers ?? [])
            {
                if (symbol is PolygonSymbolizer polygon)
                {
                    ValidateParameters(polygon.Fill?.Parameters, false);
                    ValidateParameters(polygon.Stroke?.Parameters, true);
                }
                else if (symbol is ZMap.SLD.LineSymbolizer line)
                    ValidateParameters(line.Stroke?.Parameters, true);
                else if (symbol is ZMap.SLD.TextSymbolizer text)
                    ValidateTextSize(text.Font);
            }
        }
    }

    private static void ValidateParameters(NamedParameter[] parameters, bool stroke)
    {
        if (parameters == null)
            return;
        var properties = new JObject();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (parameter == null)
                throw new ArgumentException("SLD parameter cannot be null.");
            if (!names.Add(parameter.Name))
                throw new ArgumentException($"Duplicate SLD parameter '{parameter.Name}'.");
            if (parameter.Items is { Length: > 0 } || parameter.Text is not { Length: > 0 })
                throw new NotSupportedException($"SLD parameter '{parameter.Name}' must contain a text value.");
            // XmlSerializer may split text at whitespace; normalize before both validation and conversion.
            var text = (parameter.Name == "stroke-dasharray"
                ? string.Join(" ", parameter.Text)
                : string.Concat(parameter.Text)).Trim();
            parameter.Text = [text];
            var name = parameter.Name switch
            {
                "fill" or "stroke" => "color",
                "fill-opacity" or "stroke-opacity" => "opacity",
                "stroke-linejoin" => "lineJoin",
                "stroke-linecap" => "lineCap",
                "stroke-dasharray" => "dashArray",
                "stroke-width" => "width",
                _ => null
            };
            if (name == null)
                continue;
            if (name == "dashArray")
            {
                if (string.IsNullOrWhiteSpace(text))
                    throw new ArgumentException("SLD dash array cannot be empty.");
                properties[name] = new JArray(text.Split([' ', ',', '\t', '\r', '\n'],
                        StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => float.Parse(x, CultureInfo.InvariantCulture)));
            }
            else
                properties[name] = text;
        }
        StyleGroupStore.ValidateConstantProperties(properties, stroke ? "line" : "fill");
    }

    private static void ValidateTextSize(NamedParameter[] font)
    {
        foreach (var parameter in font ?? [])
        {
            if (parameter?.Name != "font-size")
                continue;
            if (parameter.Items is { Length: > 0 } || parameter.Text is not { Length: > 0 })
                throw new NotSupportedException("SLD font-size must contain a text value.");
            var text = string.Concat(parameter.Text).Trim();
            parameter.Text = [text];
            StyleGroupStore.ValidateConstantProperties(new JObject { ["size"] = text }, "text");
        }
    }

    // public Task Refresh(IEnumerable<IConfiguration> __)
    // {
    //     var dir = "sld";
    //     if (!Directory.Exists(dir))
    //     {
    //         return Task.CompletedTask;
    //     }
    //
    //     var existKeys = Cache.Keys.ToList();
    //     var keys = new List<string>();
    //
    //     var files = Directory.GetFiles(dir);
    //     foreach (var file in files)
    //     {
    //         var sld = StyledLayerDescriptor.Load(File.OpenRead(file));
    //         var visitor = new SldStyleVisitor();
    //         sld.Accept(visitor, null);
    //
    //         if (string.IsNullOrWhiteSpace(sld.Name))
    //         {
    //             continue;
    //         }
    //
    //         keys.Add(sld.Name);
    //         Cache.AddOrUpdate(sld.Name, visitor.StyleGroups, (_, _) => visitor.StyleGroups);
    //     }
    //
    //     var removedKeys = existKeys.Except(keys);
    //     foreach (var removedKey in removedKeys)
    //     {
    //         Cache.TryRemove(removedKey, out _);
    //     }
    //
    //     return Task.CompletedTask;
    // }
}
