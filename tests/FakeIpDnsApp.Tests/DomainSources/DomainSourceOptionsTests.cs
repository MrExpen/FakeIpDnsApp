using System;
using System.Text.Json;
using FakeIpDnsApp.DomainSources;
using Xunit;

namespace FakeIpDnsApp.Tests.DomainSources;

/// <summary>
/// Корневые ключи dnsApp.config, которые описывают загрузку списков доменов: значения по умолчанию,
/// разрешение относительного domainCachePath и то, что режим загрузки общий для всех источников.
/// </summary>
public class DomainSourceOptionsTests
{
    private const string AppFolder = "/etc/dns-server/apps/FakeIpDnsApp";

    [Fact]
    public void Read_WithoutNewKeysGivesDefaults()
    {
        var options = Read("""{"configs": []}""");

        Assert.Equal(60, options.RefreshIntervalMinutes);
        Assert.Equal(DomainSourceOptions.DefaultRefreshIntervalMinutes, options.RefreshIntervalMinutes);
        Assert.Equal(DomainSourceOptions.DefaultTimeoutSeconds, options.TimeoutSeconds);
        Assert.Equal(DomainSourceOptions.DefaultMaxDomains, options.MaxDomains);
        Assert.False(options.FetchViaFakeRange);
        Assert.EndsWith("fakeip-domains", options.CachePath);
    }

    [Fact]
    public void Read_ParsesAllKeys()
    {
        var options = Read("""
            {
              "domainRefreshIntervalMinutes": 15,
              "domainSourceTimeoutSeconds": 30,
              "maxDomains": 50000,
              "domainCachePath": "/var/lib/fakeip-domains",
              "fetchViaFakeRange": true,
              "configs": []
            }
            """);

        Assert.Equal(15, options.RefreshIntervalMinutes);
        Assert.Equal(30, options.TimeoutSeconds);
        Assert.Equal(50000, options.MaxDomains);
        Assert.Equal("/var/lib/fakeip-domains", options.CachePath);
        Assert.True(options.FetchViaFakeRange);
    }

    [Fact]
    public void Read_FetchViaFakeRangeIsGlobalAndOffByDefault()
    {
        // ключ один и он в корне: у источника в configs[] своего режима нет
        var options = Read("""
            {
              "configs": [
                {
                  "domains": ["example.com"],
                  "domainSources": ["https://lists.example.org/list.lst"],
                  "fetchViaFakeRange": true
                }
              ]
            }
            """);

        Assert.False(options.FetchViaFakeRange);
    }

    [Fact]
    public void Read_RelativeDomainCachePathIsResolvedAgainstApplicationFolder()
    {
        var options = Read("""{"domainCachePath": "domain-lists", "configs": []}""");

        Assert.Equal(System.IO.Path.Combine(AppFolder, "domain-lists"), options.CachePath);
    }

    [Fact]
    public void Read_EmptyDomainCachePathFallsBackToDefaultFolder()
    {
        var options = Read("""{"domainCachePath": "  ", "configs": []}""");

        Assert.Equal(System.IO.Path.Combine(AppFolder, DomainSourceOptions.DefaultCacheFolderName), options.CachePath);
    }

    [Fact]
    public void Constructor_RejectsValuesThatCannotWork()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DomainSourceOptions(0, 10, 1000, "/tmp/lists"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DomainSourceOptions(60, 0, 1000, "/tmp/lists"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DomainSourceOptions(60, 10, 0, "/tmp/lists"));
        Assert.Throws<ArgumentException>(() => new DomainSourceOptions(60, 10, 1000, " "));
    }

    [Fact]
    public void FormatAge_IsHumanReadableForJournal()
    {
        Assert.Equal("меньше минуты", DomainSourceOptions.FormatAge(TimeSpan.FromSeconds(20)));
        Assert.Equal("5 мин", DomainSourceOptions.FormatAge(TimeSpan.FromMinutes(5)));
        Assert.Equal("2 ч 10 мин", DomainSourceOptions.FormatAge(TimeSpan.FromHours(2) + TimeSpan.FromMinutes(10)));
        Assert.Equal("3 сут 4 ч", DomainSourceOptions.FormatAge(TimeSpan.FromDays(3) + TimeSpan.FromHours(4)));
    }

    private static DomainSourceOptions Read(string json)
    {
        using var document = JsonDocument.Parse(json);

        return DomainSourceOptions.Read(document.RootElement, AppFolder);
    }
}
