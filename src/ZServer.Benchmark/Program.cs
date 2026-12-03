using System;
using BenchmarkDotNet.Running;

namespace ZServer.Benchmark;

class Program
{
    static void Main(string[] args)
    {
//             var testClass = new RendererTest();
//             testClass.DrawAllStyle256OneTime();
// #if !DEBUG
//             BenchmarkDotNet.Running.BenchmarkRunner.Run<RendererTest>();
// #endif
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        Console.WriteLine("Bye!");
    }
}
