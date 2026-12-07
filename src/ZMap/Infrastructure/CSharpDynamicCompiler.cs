using System.Threading;

namespace ZMap.Infrastructure;

public abstract class CSharpDynamicCompiler
{
    private static CSharpDynamicCompiler _instance;

    protected abstract Func<ExpressionContext, T> BuildFunc<T>(string script);

    protected abstract Func<Feature, T> BuildFeatureFunc<T>(string script);

    protected abstract void Initialize();

    // private static readonly ConcurrentDictionary<string, dynamic>
    //     FuncCache;

    // static CSharpDynamicCompiler()
    // {
        // FuncCache = new ConcurrentDictionary<string, dynamic>();
    // }

    public static void Load<T>() where T : CSharpDynamicCompiler
    {
        if (Volatile.Read(ref _instance) != null)
        {
            return;
        }

        lock (typeof(CSharpDynamicCompiler))
        {
            if (_instance != null)
            {
                return;
            }

            var instance = Activator.CreateInstance<T>();
            instance.Initialize();
            Volatile.Write(ref _instance, instance);
        }
    }

    // public static Func<Feature, dynamic> GetOrCreateFunc(string expression)
    // {
    //     if (string.IsNullOrWhiteSpace(expression) || _instance == null)
    //     {
    //         return null;
    //     }
    //
    //     return FuncCache.GetOrAdd(expression.GetHashCode().ToString(), _ => _instance.BuildFunc(expression));
    // }

    // public static Func<Feature, T> GetOrCreateFunc<T>(string expression)
    // {
    //     if (string.IsNullOrWhiteSpace(expression) || _instance == null)
    //     {
    //         return null;
    //     }
    //
    //     return FuncCache.GetOrAdd($"{expression.GetHashCode()}:{typeof(T).FullName}",
    //         _ => _instance.BuildFunc<T>(expression));
    // }

    public static Func<ExpressionContext, T> GetOrCreateContextFuncWithoutCache<T>(string expression)
    {
        var compiler = Volatile.Read(ref _instance)
            ?? throw new InvalidOperationException("C# dynamic compiler has not been initialized.");
        return compiler.BuildFunc<T>(expression)
            ?? throw new InvalidOperationException("C# dynamic compiler returned no evaluator.");
    }

    /// <summary>
    /// 编译只接收 Feature 的兼容入口。
    /// </summary>
    /// <typeparam name="T">表达式结果类型。</typeparam>
    /// <param name="expression">C# 表达式正文。</param>
    /// <returns>接收 Feature 的求值函数。</returns>
    public static Func<Feature, T> GetOrCreateFuncWithoutCache<T>(string expression)
    {
        var compiler = Volatile.Read(ref _instance)
            ?? throw new InvalidOperationException("C# dynamic compiler has not been initialized.");
        return compiler.BuildFeatureFunc<T>(expression)
            ?? throw new InvalidOperationException("C# dynamic compiler returned no evaluator.");
    }
}
