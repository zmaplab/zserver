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

    /// <summary>异步释放资源；失败时记录异常类型并允许调用方继续清理其他资源。</summary>
    /// <param name="resource">需要异步释放的资源，允许为空。</param>
    /// <returns>资源释放或失败记录完成的任务。</returns>
    public static async ValueTask DisposeSafelyAsync(IAsyncDisposable resource)
    {
        if (resource == null) return;
        try { await resource.DisposeAsync(); }
        catch (Exception exception)
        {
            Logger.LogWarning("释放资源失败：{ExceptionType}", exception.GetType().Name);
        }
    }
}
