using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ZMap.Configuration.Migration;

namespace ZServer.API.Controllers;

/// <summary>提供不依赖外部资源的旧配置转换接口。</summary>
[ApiController]
[Route("api/v1.0/tools")]
public sealed class ConfigurationMigrationController(ILogger<ConfigurationMigrationController> logger) : ControllerBase
{
    private const int MaximumJsonBytes = 4 * 1024 * 1024;
    private const int MaximumRequestBytes = MaximumJsonBytes + 64 * 1024;

    /// <summary>将上传的旧配置转换为 V2 JSON 文本。</summary>
    /// <param name="cancellationToken">客户端取消信号。</param>
    /// <returns>转换后的 JSON 或不包含原始配置值的纯文本错误。</returns>
    [AllowAnonymous]
    [HttpPost("migrate-config")]
    [DisableFormValueModelBinding]
    public async Task<IActionResult> ConvertConfiguration(CancellationToken cancellationToken)
    {
        try
        {
            if (!MediaTypeHeaderValue.TryParse(Request.ContentType, out var mediaType))
                return TextError(415, "Content-Type 必须为 application/json 或 multipart/form-data。");

            var body = await ReadBoundedAsync(Request.Body, MaximumRequestBytes, cancellationToken);
            byte[] json;
            if (string.Equals(mediaType.MediaType.Value, "application/json", StringComparison.OrdinalIgnoreCase))
            {
                json = body;
            }
            else if (string.Equals(mediaType.MediaType.Value, "multipart/form-data", StringComparison.OrdinalIgnoreCase))
            {
                var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
                if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 70)
                    return TextError(400, "multipart 边界无效，请重新上传文件。");
                await using var stream = new MemoryStream(body, writable: false);
                var multipart = new MultipartReader(boundary, stream) { BodyLengthLimit = MaximumJsonBytes };
                var section = await multipart.ReadNextSectionAsync(cancellationToken);
                if (section == null ||
                    !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                    !string.Equals(HeaderUtilities.RemoveQuotes(disposition.Name).Value, "file", StringComparison.Ordinal) ||
                    !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase) ||
                    !disposition.FileName.HasValue && !disposition.FileNameStar.HasValue)
                    return TextError(400, "请使用 multipart 文件字段 file 上传 JSON。");
                json = await ReadBoundedAsync(section.Body, MaximumJsonBytes, cancellationToken);
                if (await multipart.ReadNextSectionAsync(cancellationToken) != null)
                    return TextError(400, "请只上传一个 file 文件。");
            }
            else
            {
                return TextError(415, "Content-Type 必须为 application/json 或 multipart/form-data。");
            }

            if (json.Length > MaximumJsonBytes)
                return TextError(413, "JSON 文件超过 4 MiB 限制。");
            var text = new UTF8Encoding(false, true).GetString(json).TrimStart('\uFEFF');
            using var reader = new JsonTextReader(new StringReader(text))
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = 64
            };
            var token = JToken.Load(reader, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            if (reader.Read() || token is not JObject document)
                return TextError(400, "JSON 根节点必须是单个对象。");
            var converted = LegacyConfigurationConverter.Convert(document);
            return Content(converted.ToString(Formatting.Indented), "text/plain", Encoding.UTF8);
        }
        catch (LegacyConfigurationConversionException exception)
        {
            return TextError(400, $"{exception.Path}：{exception.Message}");
        }
        catch (JsonReaderException exception)
        {
            return TextError(400, $"JSON 格式错误（第 {exception.LineNumber} 行，第 {exception.LinePosition} 列），请检查语法或重复字段。");
        }
        catch (DecoderFallbackException)
        {
            return TextError(400, "JSON 必须使用 UTF-8 编码。");
        }
        catch (InvalidDataException)
        {
            return TextError(400, "上传内容格式无效或超过大小限制，请检查文件。");
        }
        catch (IOException)
        {
            return TextError(400, "上传内容不完整，请重新上传文件。");
        }
        catch (InputTooLargeException)
        {
            return TextError(413, "上传内容超过大小限制，JSON 最大为 4 MiB。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError("配置转换失败，异常类型：{ExceptionType}", exception.GetType().Name);
            return TextError(500, "配置转换失败，请检查输入格式并联系管理员。");
        }
    }

    private ContentResult TextError(int status, string message) => new()
    {
        StatusCode = status,
        ContentType = "text/plain; charset=utf-8",
        Content = message
    };

    private static async Task<byte[]> ReadBoundedAsync(Stream input, int limit, CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await input.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (output.Length + count > limit) throw new InputTooLargeException();
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }
        return output.ToArray();
    }

    private sealed class InputTooLargeException : Exception;
}

/// <summary>阻止 MVC 在有界读取前预先解析 multipart 请求体。</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class DisableFormValueModelBindingAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        for (var index = context.ValueProviderFactories.Count - 1; index >= 0; index--)
            if (context.ValueProviderFactories[index] is FormValueProviderFactory or
                FormFileValueProviderFactory or JQueryFormValueProviderFactory)
                context.ValueProviderFactories.RemoveAt(index);
    }

    public void OnResourceExecuted(ResourceExecutedContext context) { }
}
