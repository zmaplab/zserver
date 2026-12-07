using System.Threading;

namespace ZMap.Style;

/// <summary>
/// 管理 C# 样式表达式的编译和有界缓存。
/// </summary>
public static class CSharpExpressionCompiler
{
    private static readonly MemoryCache Cache = new(new MemoryCacheOptions
    {
        SizeLimit = 4 * 1024 * 1024,
        ExpirationScanFrequency = TimeSpan.FromMinutes(1)
    });

    private static readonly Lock CacheLock = new();

    /// <summary>
    /// 编译 C# 表达式并返回无状态求值函数。
    /// </summary>
    /// <typeparam name="T">表达式结果类型。</typeparam>
    /// <param name="script">C# 表达式正文。</param>
    /// <returns>接收表达式上下文的求值函数。</returns>
    public static Func<ExpressionContext, T> Compile<T>(string script)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return _ => default;
        }

        var key = new ExpressionCacheKey(typeof(T), script, true);
        Lazy<Func<ExpressionContext, T>> lazy;

        lock (CacheLock)
        {
            if (!Cache.TryGetValue(key, out lazy))
            {
                lazy = new Lazy<Func<ExpressionContext, T>>(
                    () => CSharpDynamicCompiler.GetOrCreateContextFuncWithoutCache<T>(script));

                using var entry = Cache.CreateEntry(key);
                entry.Value = lazy;
                entry.Size = Math.Max(1, script.Length);
                entry.SlidingExpiration = TimeSpan.FromMinutes(30);
            }
        }

        try
        {
            return lazy.Value;
        }
        catch
        {
            lock (CacheLock)
            {
                if (Cache.TryGetValue(key, out Lazy<Func<ExpressionContext, T>> cached) && ReferenceEquals(cached, lazy))
                    Cache.Remove(key);
            }
            throw;
        }
    }

    /// <summary>
    /// 编译只依赖 Feature 的兼容表达式。
    /// </summary>
    /// <typeparam name="T">表达式结果类型。</typeparam>
    /// <param name="script">C# 表达式正文。</param>
    /// <returns>接收表达式上下文的求值函数。</returns>
    internal static CompiledFunction<T> CompileFeature<T>(string script)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return new CompiledFunction<T>(_ => default, null);
        }

        var key = new ExpressionCacheKey(typeof(T), script, false);
        Lazy<CompiledFunction<T>> lazy;

        lock (CacheLock)
        {
            if (!Cache.TryGetValue(key, out lazy))
            {
                lazy = new Lazy<CompiledFunction<T>>(
                    () =>
                    {
                        var evaluator = CSharpDynamicCompiler.GetOrCreateFuncWithoutCache<T>(script);
                        var funcName = $"{evaluator.Method.ReflectedType?.FullName}.{evaluator.Method.Name}";
                        return new CompiledFunction<T>(
                            context => evaluator(context.Feature),
                            funcName);
                    });

                using var entry = Cache.CreateEntry(key);
                entry.Value = lazy;
                entry.Size = Math.Max(1, script.Length);
                entry.SlidingExpiration = TimeSpan.FromMinutes(30);
            }
        }

        try
        {
            return lazy.Value;
        }
        catch
        {
            lock (CacheLock)
            {
                if (Cache.TryGetValue(key, out Lazy<CompiledFunction<T>> cached) && ReferenceEquals(cached, lazy))
                    Cache.Remove(key);
            }
            throw;
        }
    }

    private readonly record struct ExpressionCacheKey(Type ResultType, string Script, bool UsesContext);

    internal readonly record struct CompiledFunction<T>(
        Func<ExpressionContext, T> Evaluator,
        string FuncName);
}
