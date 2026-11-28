using System;
using System.IO;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Временная папка под дисковую копию списков доменов: тесты пишут настоящие файлы, но только в ней,
/// и удаляют их при освобождении.
/// </summary>
public sealed class TempCacheDirectory : IDisposable
{
    public string Path { get; }

    public TempCacheDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "fakeip-domains-tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
        catch (IOException)
        {
            // временная папка переживёт тест-ран, но не повлияет на него
        }
    }
}
