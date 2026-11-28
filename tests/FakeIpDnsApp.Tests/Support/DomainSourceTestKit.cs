using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using FakeIpDnsApp;
using FakeIpDnsApp.Allocators;
using FakeIpDnsApp.DomainSources;
using FakeIpDnsApp.Services;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Строительные детали тестов загрузки доменов: опции обновителя, ключи источников одного configs[],
/// готовый диапазон, образец raw-списка и предзаполненная дисковая копия.
/// </summary>
public static class DomainSourceTestKit
{
    /// <summary>URL источника по умолчанию - выдуманный, сеть тестам не нужна.</summary>
    public const string Url = "https://lists.example.org/allow-raw.lst";

    public const string ExcludeUrl = "https://lists.example.org/deny-raw.lst";

    /// <summary>Диапазон по умолчанию: 256 адресов, кольцо начинается с 198.18.0.0.</summary>
    public const string Ipv4Range = "198.18.0.0-198.18.0.255";

    /// <summary>Опции обновителя с дисковой копией во временной папке.</summary>
    public static DomainSourceOptions Options(
        TempCacheDirectory directory,
        int maxDomains = DomainSourceOptions.DefaultMaxDomains,
        int refreshIntervalMinutes = DomainSourceOptions.DefaultRefreshIntervalMinutes,
        int timeoutSeconds = DomainSourceOptions.DefaultTimeoutSeconds,
        bool fetchViaFakeRange = false)
    {
        return new DomainSourceOptions(refreshIntervalMinutes, timeoutSeconds, maxDomains, directory.Path, fetchViaFakeRange);
    }

    /// <summary>Ключи источников одного элемента configs[].</summary>
    public static DomainSourceConfig Rules(
        string[]? staticDomains = null,
        string[]? sourceUrls = null,
        string[]? excludeSourceUrls = null,
        string[]? includeDomains = null,
        string[]? excludeDomains = null)
    {
        return new DomainSourceConfig(
            staticDomains ?? [],
            sourceUrls ?? [],
            excludeSourceUrls ?? [],
            includeDomains ?? [],
            excludeDomains ?? []);
    }

    /// <summary>IPv4-диапазон с аллокатором - такой же, какие создаёт App.</summary>
    public static RangeConfig Range(string ipv4Range = Ipv4Range)
    {
        return new RangeConfig(
            new Ipv4AllocatorFactory().Create(ipv4Range),
            null,
            1,
            1);
    }

    /// <summary>
    /// Обновитель с короткой стартовой задержкой: тестам не нужно ждать 2 с реального старта фона.
    /// </summary>
    public static DomainSourceUpdater Updater(
        DomainSourceOptions options,
        IReadOnlyList<RangeConfig> configs,
        IReadOnlyList<DomainSourceConfig> rules,
        ILogger logger,
        IDomainSourceDownloader downloader,
        Action<DomainSnapshot>? publish = null,
        bool ignoreCase = true,
        IFakeRangeGateway? fakeRange = null)
    {
        var updater = new DomainSourceUpdater(
            options,
            configs,
            rules,
            ignoreCase,
            logger,
            downloader,
            publish,
            TimeSpan.FromMilliseconds(20),
            fakeRange);

        return updater;
    }

    /// <summary>Записывает дисковую копию источника так, как это делает само приложение.</summary>
    public static DomainSourceEntry SeedDiskCopy(
        TempCacheDirectory directory,
        ILogger logger,
        string url,
        string[] domains,
        string? etag = null,
        DateTimeOffset? fetchedAtUtc = null,
        DateTimeOffset? lastModified = null)
    {
        var entry = new DomainSourceEntry
        {
            Url = url,
            ETag = etag,
            LastModified = lastModified,
            FetchedAtUtc = fetchedAtUtc ?? DateTimeOffset.UtcNow,
            Domains = [.. domains]
        };

        new DomainSourceStore(directory.Path, logger).Save(entry);

        return entry;
    }

    /// <summary>Сколько файлов копии лежит в папке (временные огрызки считаются отдельно).</summary>
    public static string[] CopyFiles(TempCacheDirectory directory)
    {
        return Directory.GetFiles(directory.Path, "*.json");
    }

    /// <summary>Файлы временных записей, которые должны исчезнуть после атомарной подмены.</summary>
    public static string[] TempFiles(TempCacheDirectory directory)
    {
        return Directory.GetFiles(directory.Path, "*.tmp");
    }

    /// <summary>
    /// Текст образца raw-списка (тот же формат, что у itdoginfo/allow-domains Russia/inside-raw.lst):
    /// по домену на строку, зона через ведущую точку, плюс мусорные строки.
    /// </summary>
    public static string ReadRawSample()
    {
        return File.ReadAllText(SamplePath("RussiaInsideRawSample.lst"));
    }

    /// <summary>Текст образца JSON-списка: массив объектов с полем domain.</summary>
    public static string ReadJsonSample()
    {
        return File.ReadAllText(SamplePath("DomainsSample.json"));
    }

    /// <summary>
    /// Готовый dnsApp.config с ключами загрузки списков - для тестов whole приложения через App.InitializeAsync.
    /// domainCachePath указывается абсолютным, чтобы тесты не писали в папку приложения.
    /// </summary>
    public static string AppConfig(
        TempCacheDirectory directory,
        string[] staticDomains,
        string[]? domainSources = null,
        string[]? excludeSources = null,
        string[]? includeDomains = null,
        string[]? excludeDomains = null,
        bool fetchViaFakeRange = false,
        bool logging = true,
        int maxDomains = DomainSourceOptions.DefaultMaxDomains,
        int refreshIntervalMinutes = DomainSourceOptions.DefaultRefreshIntervalMinutes,
        string ipv4Range = Ipv4Range)
    {
        var range = new Dictionary<string, object>
        {
            ["domains"] = staticDomains,
            ["maxIpv4AddressesPerDomain"] = 1,
            ["maxIpv6AddressesPerDomain"] = 1,
            ["ipV4Range"] = ipv4Range
        };

        if (domainSources is not null)
        {
            range["domainSources"] = domainSources;
        }

        if (excludeSources is not null)
        {
            range["excludeSources"] = excludeSources;
        }

        if (includeDomains is not null)
        {
            range["includeDomains"] = includeDomains;
        }

        if (excludeDomains is not null)
        {
            range["excludeDomains"] = excludeDomains;
        }

        var config = new Dictionary<string, object>
        {
            ["disabled"] = false,
            ["cache"] = true,
            ["ignoreCase"] = true,
            ["maxTtl"] = 3600,
            ["logging"] = logging,
            ["domainCachePath"] = directory.Path,
            ["domainRefreshIntervalMinutes"] = refreshIntervalMinutes,
            ["maxDomains"] = maxDomains,
            ["fetchViaFakeRange"] = fetchViaFakeRange,
            ["configs"] = new List<object> { range }
        };

        return JsonSerializer.Serialize(config);
    }

    private static string SamplePath(string fileName)
    {
        return Path.Combine(AppContext.BaseDirectory, "SampleData", fileName);
    }
}
