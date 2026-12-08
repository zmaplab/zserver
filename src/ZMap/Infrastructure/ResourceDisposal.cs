namespace ZMap.Infrastructure;

/// <summary>逐个释放请求或配置资源，并在释放失败时继续清理其余资源。</summary>
public static class ResourceDisposal
{
    private static readonly ILogger Logger = Log.CreateLogger(nameof(ResourceDisposal));

    /// <summary>尝试释放资源；失败时记录不包含敏感参数的日志。</summary>
    /// <param name="resource">需要释放的资源，允许为空。</param>
    public static void DisposeSafely(IDisposable resource)
    {
        if (resource == null) return;
        try { resource.Dispose(); }
        catch (Exception exception)
        {
            Logger.LogWarning("释放资源失败：{ExceptionType}", exception.GetType().Name);
        }
    }
}
