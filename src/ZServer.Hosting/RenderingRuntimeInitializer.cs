using System.Text;
using ZMap.DynamicCompiler;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp.Utilities;

namespace ZServer.Hosting;

/// <summary>API、SiloHost 共享的渲染和动态表达式运行时初始化。</summary>
public static class RenderingRuntimeInitializer
{
    /// <summary>注册代码页编码、字体和动态 C# 编译器。</summary>
    public static void Initialize()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        FontUtility.Load();
    }
}
