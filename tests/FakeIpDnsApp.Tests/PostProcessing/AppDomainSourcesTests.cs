using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FakeIpDnsApp.DomainSources;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.PostProcessing;

/// <summary>
/// Загрузка списков доменов whole приложением: <c>App.InitializeAsync</c> + <c>App.PostProcessAsync</c>.
///
/// Приложение настоящее, подменяется только HTTP-обмен с источником (<see cref="FakeDomainSourceDownloader"/>)
/// и IIpMap (<see cref="FakeIpMap"/>) - по образцу AppHarness. Диапазоны, аллокаторы и post-процессор
/// при этом работают как в DNS-сервере.
/// </summary>
public sealed class AppDomainSourcesTests : IDisposable
{
    private readonly TempCacheDirectory Directory = new();
    private readonly FakeDomainSourceDownloader Downloader = new();

    [Fact]
    public async Task InitializeAsync_DoesNotWaitForSlowSource()
    {
        Downloader.Delay = TimeSpan.FromSeconds(5);
        Downloader.Answer(DomainSourceTestKit.Url, "source.example.com");

        using var harness = await HarnessAsync();

        var config = DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: ["static.example.com"],
            domainSources: [DomainSourceTestKit.Url]);

        var watch = Stopwatch.StartNew();
        await harness.InitializeAsync(config);
        watch.Stop();

        // InitializeAsync не ждёт источник: фоновый цикл догонит его позже
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"InitializeAsync ждал источник {watch.Elapsed}");

        var updater = DomainSourceApp.PeekUpdater(harness.Application);

        Assert.NotNull(updater);
        Assert.True(updater.IsRunning);

        // пока источник молчит, работает то, что написано в конфиге
        harness.SetUpstreamIpv4("static.example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("static.example.com", DnsResourceRecordType.A);

        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.0")], outcome.Addresses);
    }

    [Fact]
    public async Task InitializeAsync_StartsWorkingFromDiskCopyOfSource()
    {
        DomainSourceTestKit.SeedDiskCopy(Directory, new FakeLogger(), DomainSourceTestKit.Url, ["cached.example.com"]);

        using var harness = await HarnessAsync();

        // источник в этом запуске вообще молчит: списки берутся с диска
        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: [],
            domainSources: [DomainSourceTestKit.Url]));

        harness.SetUpstreamIpv4("cached.example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("cached.example.com", DnsResourceRecordType.A);

        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.0")], outcome.Addresses);

        // списки были готовы до первого обращения к сети
        Assert.True(DomainSourceApp.PeekSnapshot(harness.Application).DomainToRange.ContainsKey("cached.example.com"));
    }

    [Fact]
    public async Task Refresh_ReplacesDomainsDownloadedFromSource()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "source.example.com", connectedTo: "185.199.108.153");

        using var harness = await HarnessAsync();

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: [],
            domainSources: [DomainSourceTestKit.Url]));

        await DomainSourceApp.PeekUpdater(harness.Application)!.RefreshAsync();

        harness.SetUpstreamIpv4("source.example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("source.example.com", DnsResourceRecordType.A);

        Assert.False(outcome.IsUnchanged);
        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.0")], outcome.Addresses);

        // в журнал попадает и режим загрузки, и адрес, куда реально ушёл запрос
        Assert.Contains(harness.Server.LogMessages, x => x.Contains("direct -> 185.199.108.153"));
    }

    [Fact]
    public async Task FetchViaFakeRange_ConfigKeySendsRequestToFakeAddressOfSourceHost()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "source.example.com");

        using var harness = await HarnessAsync();

        harness.SetUpstreamIpv4("lists.example.org", "93.184.216.34");

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: ["lists.example.org"],
            domainSources: [DomainSourceTestKit.Url],
            fetchViaFakeRange: true));

        await DomainSourceApp.PeekUpdater(harness.Application)!.RefreshAsync();

        // за списком приложение пошло на фейковый адрес источника из собственного диапазона
        var request = Assert.Single(Downloader.Requests);

        Assert.NotNull(request.FakeRangeAddress);
        Assert.Contains(harness.Server.LogMessages, x => x.Contains($"via fake range -> {request.FakeRangeAddress}"));

        // и само создало пару фейковый -> реальный: без неё правила nft это соединение не транслируют
        Assert.Equal(
            [new KeyValuePair<System.Net.IPAddress, System.Net.IPAddress>(
                System.Net.IPAddress.Parse(request.FakeRangeAddress),
                System.Net.IPAddress.Parse("93.184.216.34"))],
            harness.IpMap.Mappings);

        // статический домен хоста источника по-прежнему подменяется клиенту
        var outcome = await harness.QueryAsync("lists.example.org", DnsResourceRecordType.A);

        Assert.False(outcome.IsUnchanged);
    }

    [Fact]
    public async Task InitializeAsync_WithoutSourceKeysCreatesNoUpdater()
    {
        using var harness = await HarnessAsync();

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: ["static.example.com"]));

        Assert.Null(DomainSourceApp.PeekUpdater(harness.Application));

        harness.SetUpstreamIpv4("static.example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("static.example.com", DnsResourceRecordType.A);

        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.0")], outcome.Addresses);
    }

    [Fact]
    public async Task InitializeAsync_SkipsSourceThatIsNeitherUrlNorPath()
    {
        using var harness = await HarnessAsync();

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: ["static.example.com"],
            domainSources: ["not a url at all"]));

        // мусорный источник не роняет конфиг: он пропущен с предупреждением, цикла обновления нет
        Assert.Null(DomainSourceApp.PeekUpdater(harness.Application));
        Assert.Contains(harness.Server.LogMessages, x => x.Contains("не URL и не путь к файлу"));

        harness.SetUpstreamIpv4("static.example.com", "93.184.216.34");

        Assert.False((await harness.QueryAsync("static.example.com", DnsResourceRecordType.A)).IsUnchanged);
    }

    [Fact]
    public async Task ExcludeDomains_RemovesSourceDomainFromReplacement()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "keep.example.com\ndeny.example.com");

        using var harness = await HarnessAsync();

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: [],
            domainSources: [DomainSourceTestKit.Url],
            excludeDomains: ["deny.example.com"]));

        await DomainSourceApp.PeekUpdater(harness.Application)!.RefreshAsync();

        harness.SetUpstreamIpv4("keep.example.com", "93.184.216.34");
        harness.SetUpstreamIpv4("deny.example.com", "93.184.216.35");

        Assert.False((await harness.QueryAsync("keep.example.com", DnsResourceRecordType.A)).IsUnchanged);
        Assert.True((await harness.QueryAsync("deny.example.com", DnsResourceRecordType.A)).IsUnchanged);
    }

    [Fact]
    public async Task MaxDomainsKey_LimitsSourceDomainsOfWholeConfig()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "a.example.com\nb.example.com\nc.example.com");

        using var harness = await HarnessAsync();

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: [],
            domainSources: [DomainSourceTestKit.Url],
            maxDomains: 1));

        await DomainSourceApp.PeekUpdater(harness.Application)!.RefreshAsync();

        var snapshot = DomainSourceApp.PeekSnapshot(harness.Application);

        Assert.Equal(1, snapshot.DomainCount);
        Assert.Contains(harness.Server.LogMessages, x => x.Contains("maxDomains"));

        // из трёх доменов источника подменяется ровно один
        var replaced = 0;

        foreach (var domain in new[] { "a.example.com", "b.example.com", "c.example.com" })
        {
            harness.SetUpstreamIpv4(domain, "93.184.216.34");

            if (!(await harness.QueryAsync(domain, DnsResourceRecordType.A)).IsUnchanged)
            {
                replaced++;
            }
        }

        Assert.Equal(1, replaced);
    }

    [Fact]
    public async Task DomainRefreshDoesNotResetAddressRing()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "late.example.com");

        using var harness = await HarnessAsync();

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: ["early.example.com"],
            domainSources: [DomainSourceTestKit.Url]));

        harness.SetUpstreamIpv4("early.example.com", "93.184.216.34");

        var first = await harness.QueryAsync("early.example.com", DnsResourceRecordType.A);

        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.0")], first.Addresses);

        await DomainSourceApp.PeekUpdater(harness.Application)!.RefreshAsync();

        harness.SetUpstreamIpv4("late.example.com", "93.184.216.35");

        var second = await harness.QueryAsync("late.example.com", DnsResourceRecordType.A);

        // новый снапшот носит те же аллокаторы: кольцо продолжает с 198.18.0.1, а не начинается заново
        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.1")], second.Addresses);
    }

    [Fact]
    public async Task ConfigReload_StopsPreviousUpdaterAndTakesNewLists()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "first.example.com");

        using var harness = await HarnessAsync();

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: [],
            domainSources: [DomainSourceTestKit.Url]));

        var firstUpdater = DomainSourceApp.PeekUpdater(harness.Application)!;
        await firstUpdater.RefreshAsync();

        Assert.True(DomainSourceApp.PeekSnapshot(harness.Application).DomainToRange.ContainsKey("first.example.com"));

        Downloader.ClearAnswers();
        Downloader.Answer(DomainSourceTestKit.ExcludeUrl, "second.example.com");

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: [],
            domainSources: [DomainSourceTestKit.ExcludeUrl]));

        var secondUpdater = DomainSourceApp.PeekUpdater(harness.Application)!;

        // прежний цикл освобождён: двух фоновых циклов не осталось
        Assert.NotSame(firstUpdater, secondUpdater);
        Assert.True(firstUpdater.IsLoopStopped);

        await secondUpdater.RefreshAsync();

        var snapshot = DomainSourceApp.PeekSnapshot(harness.Application);

        Assert.True(snapshot.DomainToRange.ContainsKey("second.example.com"));
        Assert.False(snapshot.DomainToRange.ContainsKey("first.example.com"));
    }

    [Fact]
    public async Task LateRefreshByReplacedUpdaterDoesNotReplaceCurrentSnapshot()
    {
        Downloader.Answer(DomainSourceTestKit.Url, "first.example.com");

        using var harness = await HarnessAsync();

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: [],
            domainSources: [DomainSourceTestKit.Url]));

        var oldUpdater = DomainSourceApp.PeekUpdater(harness.Application)!;
        await oldUpdater.RefreshAsync();

        Downloader.ClearAnswers();
        Downloader.Answer(DomainSourceTestKit.ExcludeUrl, "second.example.com");

        await harness.InitializeAsync(DomainSourceTestKit.AppConfig(
            Directory,
            staticDomains: [],
            domainSources: [DomainSourceTestKit.ExcludeUrl]));

        var currentUpdater = DomainSourceApp.PeekUpdater(harness.Application)!;
        await currentUpdater.RefreshAsync();

        // запоздалое обновление прежнего обновителя не должно менять то, что приложение использует сейчас
        await oldUpdater.RefreshAsync();

        var snapshot = DomainSourceApp.PeekSnapshot(harness.Application);

        Assert.True(snapshot.DomainToRange.ContainsKey("second.example.com"));
        Assert.False(snapshot.DomainToRange.ContainsKey("first.example.com"));
    }

    /// <summary>
    /// Каркас с подменённым загрузчиком: у App его поле ставится до InitializeAsync, поэтому первый прогон
    /// делает конфиг без источников, а рабочий конфиг читается вторым InitializeAsync - ровно так,
    /// как перечитывает конфиг DNS-сервер.
    /// </summary>
    private async Task<AppHarness> HarnessAsync()
    {
        var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(domainsJson: "[]"));

        DomainSourceApp.SetDownloader(harness.Application, Downloader);

        return harness;
    }

    public void Dispose()
    {
        Directory.Dispose();
    }
}
