using System;
using System.IO;
using FakeIpDnsApp.DomainSources;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.DomainSources;

/// <summary>
/// Дисковая копия источников: по файлу на источник, запись атомарная, битый файл не роняет приложение.
/// Тесты пишут в настоящую временную папку - nft для этого не нужен и сеть тоже.
/// </summary>
public class DomainSourceStoreTests : IDisposable
{
    private readonly TempCacheDirectory Directory = new();
    private readonly FakeLogger Logger = new();

    [Fact]
    public void SaveThenTryRead_RestoresHeadersAndDomains()
    {
        var store = new DomainSourceStore(Directory.Path, Logger);
        var fetchedAt = new DateTimeOffset(2026, 2, 14, 10, 20, 30, TimeSpan.Zero);

        store.Save(new DomainSourceEntry
        {
            Url = DomainSourceTestKit.Url,
            ETag = "\"abc123\"",
            LastModified = new DateTimeOffset(2026, 2, 14, 9, 0, 0, TimeSpan.Zero),
            FetchedAtUtc = fetchedAt,
            Domains = ["example.com", "ua"]
        });

        var entry = store.TryRead(DomainSourceTestKit.Url);

        Assert.NotNull(entry);
        Assert.Equal(DomainSourceTestKit.Url, entry.Url);
        Assert.Equal("\"abc123\"", entry.ETag);
        Assert.Equal(new DateTimeOffset(2026, 2, 14, 9, 0, 0, TimeSpan.Zero), entry.LastModified);
        Assert.Equal(fetchedAt, entry.FetchedAtUtc);
        Assert.Equal(["example.com", "ua"], entry.Domains);
    }

    [Fact]
    public void TryRead_WithoutCopyReturnsNull()
    {
        var store = new DomainSourceStore(Directory.Path, Logger);

        Assert.Null(store.TryRead(DomainSourceTestKit.Url));
        Assert.Empty(Logger.Messages);
    }

    [Fact]
    public void TryRead_BrokenCopyReturnsNullAndLogs()
    {
        var store = new DomainSourceStore(Directory.Path, Logger);
        File.WriteAllText(store.GetFilePath(DomainSourceTestKit.Url), "{ this is not json");

        Assert.Null(store.TryRead(DomainSourceTestKit.Url));
        Assert.Single(Logger.Messages);
        Assert.Contains("прочитать не удалось", Logger.Messages[0]);
    }

    [Fact]
    public void TryRead_CopyWithoutDomainsFieldIsEmptyList()
    {
        var store = new DomainSourceStore(Directory.Path, Logger);
        File.WriteAllText(store.GetFilePath(DomainSourceTestKit.Url), """{"url":"https://a.example/x.lst"}""");

        var entry = store.TryRead(DomainSourceTestKit.Url);

        Assert.NotNull(entry);
        Assert.Empty(entry.Domains);
    }

    [Fact]
    public void TryRead_CopyWithNullDomainsReturnsNull()
    {
        var store = new DomainSourceStore(Directory.Path, Logger);
        File.WriteAllText(store.GetFilePath(DomainSourceTestKit.Url), """{"url":"https://a.example/x.lst","domains":null}""");

        Assert.Null(store.TryRead(DomainSourceTestKit.Url));
        Assert.Contains(Logger.Messages, x => x.Contains("пуста"));
    }

    [Fact]
    public void GetFilePath_SameSourceIsRecognizedBetweenRestarts()
    {
        // имя файла выводится из URL, поэтому копия переживает перезапуск приложения и перечитывание конфига
        var first = new DomainSourceStore(Directory.Path, Logger);
        var second = new DomainSourceStore(Directory.Path, Logger);

        Assert.Equal(first.GetFilePath(DomainSourceTestKit.Url), second.GetFilePath(DomainSourceTestKit.Url));
        Assert.NotEqual(first.GetFilePath(DomainSourceTestKit.Url), first.GetFilePath(DomainSourceTestKit.Url + "?v=2"));
        Assert.Contains("lists.example.org", Path.GetFileName(first.GetFilePath(DomainSourceTestKit.Url)));
    }

    [Fact]
    public void Save_RewritesCopyAtomicallyWithoutLeftovers()
    {
        var store = new DomainSourceStore(Directory.Path, Logger);

        store.Save(new DomainSourceEntry { Url = DomainSourceTestKit.Url, Domains = ["old.example.com"] });
        store.Save(new DomainSourceEntry { Url = DomainSourceTestKit.Url, Domains = ["new.example.com"] });

        Assert.Single(DomainSourceTestKit.CopyFiles(Directory));
        Assert.Empty(DomainSourceTestKit.TempFiles(Directory));

        var entry = store.TryRead(DomainSourceTestKit.Url);

        Assert.NotNull(entry);
        Assert.Equal(["new.example.com"], entry.Domains);
    }

    [Fact]
    public void Save_DifferentSourcesGetDifferentFiles()
    {
        var store = new DomainSourceStore(Directory.Path, Logger);

        store.Save(new DomainSourceEntry { Url = DomainSourceTestKit.Url, Domains = ["a.example.com"] });
        store.Save(new DomainSourceEntry { Url = DomainSourceTestKit.ExcludeUrl, Domains = ["b.example.com"] });

        Assert.Equal(2, DomainSourceTestKit.CopyFiles(Directory).Length);
        Assert.Equal(["a.example.com"], store.TryRead(DomainSourceTestKit.Url)!.Domains);
        Assert.Equal(["b.example.com"], store.TryRead(DomainSourceTestKit.ExcludeUrl)!.Domains);
    }

    [Fact]
    public void Save_CreatesMissingCacheFolder()
    {
        var path = Path.Combine(Directory.Path, "nested", "fakeip-domains");
        var store = new DomainSourceStore(path, Logger);

        store.Save(new DomainSourceEntry { Url = DomainSourceTestKit.Url, Domains = ["example.com"] });

        Assert.True(System.IO.Directory.Exists(path));
        Assert.NotNull(store.TryRead(DomainSourceTestKit.Url));
    }

    public void Dispose()
    {
        Directory.Dispose();
    }
}
