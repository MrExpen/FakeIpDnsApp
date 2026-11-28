using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FakeIpDnsApp.DomainSources;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.DomainSources;

/// <summary>
/// Обновитель списков доменов: старт с дисковой копии, условный GET, 304, недоступный источник,
/// протухшая копия, потолок maxDomains, фоновый цикл и два режима загрузки (fetchViaFakeRange).
///
/// Сеть подменяется <see cref="FakeDomainSourceDownloader"/> (по образцу FakeNftRunner): парсер,
/// дисковая копия, приоритеты и публикация снапшота при этом настоящие.
/// </summary>
public class DomainSourceUpdaterTests : IDisposable
{
    private readonly TempCacheDirectory Directory = new();
    private readonly FakeLogger Logger = new();
    private readonly FakeDomainSourceDownloader Downloader = new();

    private readonly List<DomainSnapshot> Published = [];

    [Fact]
    public void LoadFromDisk_WorksFromDiskCopyWithoutTouchingNetwork()
    {
        DomainSourceTestKit.SeedDiskCopy(Directory, Logger, DomainSourceTestKit.Url, ["cached.example.com"]);

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]));

        var snapshot = updater.LoadFromDisk();

        Assert.True(snapshot.DomainToRange.ContainsKey("cached.example.com"));
        Assert.Equal(0, Downloader.FetchCount);
    }

    [Fact]
    public void LoadFromDisk_WithoutCopyGivesOnlyStaticDomains()
    {
        var updater = Updater(DomainSourceTestKit.Rules(
            staticDomains: ["static.example.com"],
            sourceUrls: [DomainSourceTestKit.Url]));

        var snapshot = updater.LoadFromDisk();

        Assert.Equal(["static.example.com"], [.. snapshot.DomainToRange.Keys]);
    }

    [Fact]
    public async Task Refresh_AddsLoadedDomainsAndSavesDiskCopy()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com\nb.example.com", etag: "\"v1\"");

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]));
        updater.LoadFromDisk();

        var snapshot = await updater.RefreshAsync();

        Assert.True(snapshot.DomainToRange.ContainsKey("a.example.com"));
        Assert.True(snapshot.DomainToRange.ContainsKey("b.example.com"));

        // копия сохранена так, как её же приложение и прочитает после перезапуска
        var copy = new DomainSourceStore(Directory.Path, Logger).TryRead(DomainSourceTestKit.Url);

        Assert.NotNull(copy);
        Assert.Equal("\"v1\"", copy.ETag);
        Assert.Equal(["a.example.com", "b.example.com"], copy.Domains);
        Assert.Single(DomainSourceTestKit.CopyFiles(Directory));
        Assert.Empty(DomainSourceTestKit.TempFiles(Directory));
    }

    [Fact]
    public async Task Refresh_SendsSavedETagAndLastModifiedOnNextCycle()
    {
        var lastModified = new DateTimeOffset(2026, 2, 14, 9, 0, 0, TimeSpan.Zero);

        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com", etag: "\"v1\"", lastModified: lastModified);

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]));
        await updater.RefreshAsync();

        Downloader.AnswerNotModified(DomainSourceTestKit.Url);
        await updater.RefreshAsync();

        Assert.Equal(2, Downloader.FetchCount);

        // второй запрос условный: по заголовкам из дисковой копии
        Assert.Equal("\"v1\"", Downloader.Requests[1].ETag);
        Assert.Equal(lastModified, Downloader.Requests[1].LastModified);
    }

    [Fact]
    public async Task Refresh_304KeepsPreviousSnapshotWithoutRebuild()
    {
        DomainSourceTestKit.SeedDiskCopy(Directory, Logger, DomainSourceTestKit.Url, ["cached.example.com"]);

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]));
        var before = updater.LoadFromDisk();

        Downloader.AnswerNotModified(DomainSourceTestKit.Url);
        var after = await updater.RefreshAsync();

        // пересборки нет: тот же снапшот той же ссылкой
        Assert.Same(before, after);
        Assert.True(after.DomainToRange.ContainsKey("cached.example.com"));
        Assert.Contains(Logger.Messages, x => x.Contains("не изменился (304)"));
        Assert.DoesNotContain(Logger.Messages, x => x.Contains("пересобран по загруженным спискам"));
    }

    [Fact]
    public async Task Refresh_SourceUnavailableWorksFromStaleCopyAndWarnsAge()
    {
        DomainSourceTestKit.SeedDiskCopy(
            Directory,
            Logger,
            DomainSourceTestKit.Url,
            ["cached.example.com"],
            fetchedAtUtc: DateTimeOffset.UtcNow.AddDays(-30));

        Downloader.AnswerFailure(DomainSourceTestKit.Url, "unable to resolve host");

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]));
        updater.LoadFromDisk();

        var snapshot = await updater.RefreshAsync();

        // копия работает неограниченно: списки не обрываются из-за недоступного источника
        Assert.True(snapshot.DomainToRange.ContainsKey("cached.example.com"));

        var warning = Assert.Single(Logger.Messages, x => x.Contains("работаем по дисковой копии"));

        Assert.Contains("unable to resolve host", warning);
        Assert.Contains("30 сут", warning);
    }

    [Fact]
    public async Task Refresh_SourceUnavailableWithoutCopyGivesNoDomainsOfIt()
    {
        Downloader.AnswerFailure(DomainSourceTestKit.Url, "connection refused");

        var updater = Updater(DomainSourceTestKit.Rules(
            staticDomains: ["static.example.com"],
            sourceUrls: [DomainSourceTestKit.Url]));

        var snapshot = await updater.RefreshAsync();

        Assert.Equal(["static.example.com"], [.. snapshot.DomainToRange.Keys]);
        Assert.Contains(Logger.Messages, x => x.Contains("сохранённой копии нет"));
    }

    [Fact]
    public async Task Refresh_BrokenBodyKeepsPreviousListOfSource()
    {
        DomainSourceTestKit.SeedDiskCopy(Directory, Logger, DomainSourceTestKit.Url, ["cached.example.com"]);

        Downloader.Answer(DomainSourceTestKit.Url, """{"domains": [""");

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]));
        updater.LoadFromDisk();

        var snapshot = await updater.RefreshAsync();

        Assert.True(snapshot.DomainToRange.ContainsKey("cached.example.com"));
        Assert.Contains(Logger.Messages, x => x.Contains("неразбираемое содержимое"));
    }

    [Fact]
    public async Task Refresh_CapsSourceAtMaxDomains()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com\nb.example.com\nc.example.com\nd.example.com");

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]), maxDomains: 2);
        var snapshot = await updater.RefreshAsync();

        Assert.Equal(2, snapshot.DomainCount);
        Assert.Contains(Logger.Messages, x => x.Contains("обрезано потолком maxDomains"));
    }

    [Fact]
    public async Task Refresh_ExcludeSourceRemovesItsDomainsFromTheRange()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "keep.example.com\ndeny.example.com");
        Downloader.Answer(DomainSourceTestKit.ExcludeUrl, "deny.example.com");

        var updater = Updater(DomainSourceTestKit.Rules(
            sourceUrls: [DomainSourceTestKit.Url],
            excludeSourceUrls: [DomainSourceTestKit.ExcludeUrl]));

        var snapshot = await updater.RefreshAsync();

        Assert.True(snapshot.DomainToRange.ContainsKey("keep.example.com"));
        Assert.False(snapshot.DomainToRange.ContainsKey("deny.example.com"));
    }

    [Fact]
    public async Task Refresh_StaticDomainSurvivesExcludeSource()
    {
        Downloader.Answer(DomainSourceTestKit.ExcludeUrl, "static.example.com");

        var updater = Updater(DomainSourceTestKit.Rules(
            staticDomains: ["static.example.com"],
            excludeSourceUrls: [DomainSourceTestKit.ExcludeUrl]));

        var snapshot = await updater.RefreshAsync();

        Assert.True(snapshot.DomainToRange.ContainsKey("static.example.com"));
        Assert.Contains(Logger.Messages, x => x.Contains("совпали со статическим domains"));
    }

    [Fact]
    public async Task Refresh_LoadsOneSharedSourceOncePerCycle()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "shared.example.com");

        // один и тот же URL у двух диапазонов загружается один раз за цикл
        var updater = new DomainSourceUpdater(
            DomainSourceTestKit.Options(Directory),
            [DomainSourceTestKit.Range(), DomainSourceTestKit.Range()],
            [
                DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]),
                DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url])
            ],
            ignoreCase: true,
            Logger,
            Downloader,
            Published.Add,
            TimeSpan.FromMilliseconds(20));

        var snapshot = await updater.RefreshAsync();

        Assert.Equal(1, Downloader.FetchCount);
        Assert.Equal(0, snapshot.DomainToRange["shared.example.com"]);
    }

    [Fact]
    public async Task Refresh_PublishesSnapshotToApplicationAndKeepsRangeObjects()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com");

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]));
        var fromDisk = updater.LoadFromDisk();

        var refreshed = await updater.RefreshAsync();

        // приложение получает каждый новый снапшот через callback
        Assert.Contains(Published, x => ReferenceEquals(x, refreshed));
        Assert.Same(refreshed, updater.Current);

        // тот же RangeConfig с тем же аллокатором: кольцо адресов не сбрасывается
        Assert.Same(fromDisk.Configs[0], refreshed.Configs[0]);
        Assert.Same(fromDisk.Configs[0].Ipv4Allocator, refreshed.Configs[0].Ipv4Allocator);
    }

    [Fact]
    public async Task FetchDirect_ModeDoesNotChooseFakeAddress()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com", connectedTo: "185.199.108.153");

        // статический домен совпадает с хостом источника, но режим direct не должен на него идти
        var updater = Updater(DomainSourceTestKit.Rules(
            staticDomains: ["lists.example.org"],
            sourceUrls: [DomainSourceTestKit.Url]));

        await updater.RefreshAsync();

        Assert.Null(Downloader.Requests[0].FakeRangeAddress);
        Assert.Contains(Logger.Messages, x => x.Contains("direct -> 185.199.108.153"));
    }

    [Fact]
    public async Task FetchViaFakeRange_ConnectsToFakeAddressOfSourceHost()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com", connectedTo: "198.18.0.0");

        var gateway = new FakeFakeRangeGateway { Address = "198.18.0.0" };

        var updater = Updater(
            DomainSourceTestKit.Rules(staticDomains: ["lists.example.org"], sourceUrls: [DomainSourceTestKit.Url]),
            fetchViaFakeRange: true,
            fakeRange: gateway);

        await updater.RefreshAsync();

        // фейковый адрес берётся из диапазона, которому принадлежит источник (gateway.GetFakeAddressAsync)
        Assert.Equal("198.18.0.0", Downloader.Requests[0].FakeRangeAddress);
        Assert.Equal("lists.example.org", gateway.Calls[0].Domain);
        Assert.Contains(Logger.Messages, x => x.Contains("via fake range -> 198.18.0.0"));
    }

    [Fact]
    public async Task FetchViaFakeRange_UsesRangeOfTheSourceOwnConfigsEntry()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com", connectedTo: "198.18.0.0");
        Downloader.Answer(DomainSourceTestKit.ExcludeUrl, "b.example.com", connectedTo: "10.0.0.0");

        var gateway = new FakeFakeRangeGateway { Address = "198.18.0.0" };
        var firstRange = DomainSourceTestKit.Range("198.18.0.0-198.18.0.255");
        var secondRange = DomainSourceTestKit.Range("10.0.0.0-10.0.0.255");

        var updater = DomainSourceTestKit.Updater(
            DomainSourceTestKit.Options(Directory, fetchViaFakeRange: true),
            [firstRange, secondRange],
            [
                DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]),
                DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.ExcludeUrl])
            ],
            Logger,
            Downloader,
            Published.Add,
            fakeRange: gateway);

        await updater.RefreshAsync();

        // каждый источник получает адрес своего диапазона, а не первого попавшегося
        Assert.Same(firstRange, gateway.Calls[0].Range);
        Assert.Same(secondRange, gateway.Calls[1].Range);
    }

    [Fact]
    public async Task FetchViaFakeRange_NoFakeAddressSkipsSourceAndUsesDiskCopy()
    {
        DomainSourceTestKit.SeedDiskCopy(Directory, Logger, DomainSourceTestKit.Url, ["cached.example.com"]);

        var gateway = new FakeFakeRangeGateway { Address = null };

        var updater = Updater(
            DomainSourceTestKit.Rules(staticDomains: ["other.example.com"], sourceUrls: [DomainSourceTestKit.Url]),
            fetchViaFakeRange: true,
            fakeRange: gateway);

        updater.LoadFromDisk();

        var snapshot = await updater.RefreshAsync();

        // разрешения не дали адресной записи: источник пропускается, работает дисковая копия
        Assert.Equal(0, Downloader.FetchCount);
        Assert.True(snapshot.DomainToRange.ContainsKey("cached.example.com"));
        Assert.Contains(Logger.Messages, x =>
            x.Contains("fetchViaFakeRange") && x.Contains("no fake-ip address"));
    }

    [Fact]
    public async Task FetchViaFakeRange_WithoutGatewaySkipsSource()
    {
        var updater = Updater(
            DomainSourceTestKit.Rules(staticDomains: ["lists.example.org"], sourceUrls: [DomainSourceTestKit.Url]),
            fetchViaFakeRange: true);

        await updater.RefreshAsync();

        Assert.Equal(0, Downloader.FetchCount);
        Assert.Contains(Logger.Messages, x =>
            x.Contains("fetchViaFakeRange") && x.Contains("no fake-ip gateway"));
    }

    [Fact]
    public async Task FetchViaFakeRange_IpLiteralSourceIsFailedWithoutDownload()
    {
        var url = "https://185.199.108.153/list.lst";

        var gateway = new FakeFakeRangeGateway { Address = "198.18.0.0" };

        var updater = Updater(
            DomainSourceTestKit.Rules(staticDomains: ["lists.example.org"], sourceUrls: [url]),
            fetchViaFakeRange: true,
            fakeRange: gateway);

        await updater.RefreshAsync();

        // IP-литерал в фейковую таблицу не попадает: такой источник пропускается, а не резолвится
        Assert.Equal(0, Downloader.FetchCount);
        Assert.Empty(gateway.Calls);
        Assert.Contains(Logger.Messages, x => x.Contains("no fake-ip mapping"));
    }

    [Fact]
    public async Task FetchViaFakeRange_GatewayFailureFailsOnlyThisSource()
    {
        // второй источник - другой хост: gateway падает только на первом
        var otherUrl = "https://other.example.org/allow-raw.lst";

        Downloader.Answer(otherUrl, "b.example.com");

        var gateway = new FakeFakeRangeGateway
        {
            Address = "198.18.0.0",
            FailWith = new TimeoutException("source host resolution timed out"),
            FailForDomain = "lists.example.org"
        };

        var updater = DomainSourceTestKit.Updater(
            DomainSourceTestKit.Options(Directory, fetchViaFakeRange: true),
            [DomainSourceTestKit.Range(), DomainSourceTestKit.Range()],
            [
                DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]),
                DomainSourceTestKit.Rules(sourceUrls: [otherUrl])
            ],
            Logger,
            Downloader,
            Published.Add,
            fakeRange: gateway);

        var snapshot = await updater.RefreshAsync();

        // первое обращение упало на разрешении имени, но цикл дошёл до второго источника: фоновый цикл
        // не останавливается из-за одной ошибки источника
        Assert.Contains(Logger.Messages, x => x.Contains("timed out"));
        Assert.Equal(1, Downloader.FetchCount);
        Assert.True(snapshot.DomainToRange.ContainsKey("b.example.com"));
    }

    [Fact]
    public async Task Loop_RefreshesPeriodicallyAndDisposeStopsIt()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com");

        var options = new DomainSourceOptions(
            TimeSpan.FromMilliseconds(80),
            DomainSourceOptions.DefaultTimeoutSeconds,
            DomainSourceOptions.DefaultMaxDomains,
            Directory.Path);

        var updater = new DomainSourceUpdater(
            options,
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url])],
            ignoreCase: true,
            Logger,
            Downloader,
            Published.Add,
            initialDelay: TimeSpan.FromMilliseconds(10));

        updater.LoadFromDisk();
        updater.Start();

        Assert.True(await WaitForAsync(() => Downloader.FetchCount >= 3), "фоновый цикл не обновляет списки");

        var countAfterLoop = Downloader.FetchCount;

        updater.Dispose();
        updater.Dispose();

        Assert.True(updater.IsLoopStopped);
        Assert.True(await WaitForAsync(() => updater.IsLoopStopped));

        await Task.Delay(200);

        // после Dispose новых обращений нет: двух фоновых циклов не осталось
        Assert.Equal(countAfterLoop, Downloader.FetchCount);
        Assert.True(countAfterLoop >= 3);
    }

    [Fact]
    public async Task Start_TwiceDoesNotCreateSecondLoop()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com");

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]));

        updater.Start();
        updater.Start();

        Assert.True(await WaitForAsync(() => Downloader.FetchCount >= 1));

        await Task.Delay(200);

        // период по умолчанию - 60 мин: второе обращение за 200 мс означало бы второй цикл
        Assert.Equal(1, Downloader.FetchCount);
    }

    [Fact]
    public async Task Dispose_AfterRefreshIsSafeAndKeepsLastSnapshot()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com");

        var updater = Updater(DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url]));
        var snapshot = await updater.RefreshAsync();

        updater.Dispose();

        Assert.Same(snapshot, await updater.RefreshAsync());
        Assert.Same(snapshot, updater.Current);
    }

    [Fact]
    public async Task SnapshotSwap_ReadersAlwaysSeeConsistentSnapshot()
    {
        // тело на 4000 доменов: пересборка заметная, читатель успевает поймать и старый, и новый снапшот
        var body = string.Join('\n', Enumerable.Range(0, 4000).Select(x => $"d{x}.example.com"));

        Downloader.Answer(DomainSourceTestKit.Url, body);

        var options = new DomainSourceOptions(
            TimeSpan.FromMilliseconds(15),
            DomainSourceOptions.DefaultTimeoutSeconds,
            DomainSourceOptions.DefaultMaxDomains,
            Directory.Path);

        var updater = new DomainSourceUpdater(
            options,
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules(sourceUrls: [DomainSourceTestKit.Url])],
            ignoreCase: true,
            Logger,
            Downloader,
            Published.Add,
            initialDelay: TimeSpan.Zero);

        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var inconsistent = new List<string>();

        var refreshTask = Task.Run(() => updater.RefreshAsync(stop.Token));

        // post-процессор читает снапшот без локов всё время, пока его подменяют
        while (!stop.IsCancellationRequested)
        {
            var snapshot = updater.Current;

            if (snapshot.DomainCount != snapshot.DomainToRange.Count)
            {
                inconsistent.Add("DomainCount не совпадает со словарём");
                break;
            }

            foreach (var pair in snapshot.DomainToRange)
            {
                if (pair.Value < 0 || pair.Value >= snapshot.Configs.Count)
                {
                    inconsistent.Add($"{pair.Key} -> индекс {pair.Value} вне диапазона");
                    break;
                }
            }

            if (inconsistent.Count > 0)
            {
                break;
            }
        }

        await refreshTask;
        updater.Dispose();

        Assert.Empty(inconsistent);
        Assert.Equal(4000, updater.Current.DomainCount);
    }

    private DomainSourceUpdater Updater(
        DomainSourceConfig rules,
        int maxDomains = DomainSourceOptions.DefaultMaxDomains,
        bool fetchViaFakeRange = false,
        IFakeRangeGateway? fakeRange = null)
    {
        return DomainSourceTestKit.Updater(
            DomainSourceTestKit.Options(Directory, maxDomains, fetchViaFakeRange: fetchViaFakeRange),
            [DomainSourceTestKit.Range()],
            [rules],
            Logger,
            Downloader,
            Published.Add,
            fakeRange: fakeRange);
    }

    /// <summary>Ждать выполнения условия с ограничением по времени - вместо бессмысленного Task.Delay.</summary>
    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var watch = Stopwatch.StartNew();

        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(10);
        }

        return condition();
    }

    public void Dispose()
    {
        Directory.Dispose();
    }
}
