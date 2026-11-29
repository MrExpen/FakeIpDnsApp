using System;
using BenchmarkDotNet.Running;

namespace FakeIpDnsApp.Benchmarks;

/// <summary>
/// Точка входа сравнения: без аргументов — замеры BenchmarkDotNet, с <c>--memory</c> — таблица байт
/// на одну запись хранилища и <see cref="System.Collections.Concurrent.ConcurrentDictionary{TKey,TValue}"/>.
/// </summary>
public static class Program
{
    public static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--memory")
        {
            MemoryReport.Run();
            return;
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
    }
}
