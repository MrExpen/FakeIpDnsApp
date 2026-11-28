using System.Collections.Generic;
using FakeIpDnsApp.DomainSources;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.DomainSources;

/// <summary>
/// Приоритеты множества доменов одного диапазона: статические <c>domains</c> плюс <c>domainSources</c>
/// плюс <c>includeDomains</c>, минус <c>excludeDomains</c> и минус списки <c>excludeSources</c>.
/// Плюс потолок maxDomains и то, что ключ уровня зоны накрывает всю зону.
/// </summary>
public class DomainSnapshotBuilderTests
{
    private readonly FakeLogger Logger = new();

    [Fact]
    public void Build_UnionsStaticDomainsSourcesAndIncludeDomains()
    {
        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules(
                staticDomains: ["static.example.com"],
                sourceUrls: [],
                includeDomains: ["included.example.com"])],
            [["from-source.example.com"]],
            null,
            ignoreCase: true,
            maxDomains: 100,
            Logger);

        Assert.Equal(3, snapshot.DomainCount);
        Assert.True(snapshot.DomainToRange.ContainsKey("static.example.com"));
        Assert.True(snapshot.DomainToRange.ContainsKey("from-source.example.com"));
        Assert.True(snapshot.DomainToRange.ContainsKey("included.example.com"));
    }

    [Fact]
    public void Build_ExcludeDomainsAndExcludeSourcesRemoveLoadedDomains()
    {
        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules(
                excludeDomains: ["deny.example.com"],
                excludeSourceUrls: [])],
            [["keep.example.com", "deny.example.com", "removed-by-source.example.com"]],
            [["removed-by-source.example.com", "not-loaded.example.com"]],
            ignoreCase: true,
            maxDomains: 100,
            Logger);

        // excludeSources вычитает свой список, но не отменяет остальные домены загруженного списка
        Assert.True(snapshot.DomainToRange.ContainsKey("keep.example.com"));
        Assert.False(snapshot.DomainToRange.ContainsKey("deny.example.com"));
        Assert.False(snapshot.DomainToRange.ContainsKey("removed-by-source.example.com"));
        Assert.Contains(Logger.Messages, x => x.Contains("убрали 2 доменов"));
    }

    [Fact]
    public void Build_StaticDomainsSurviveExcludeAndWarn()
    {
        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules(
                staticDomains: ["handwritten.example.com"],
                excludeDomains: ["handwritten.example.com"])],
            null,
            null,
            ignoreCase: true,
            maxDomains: 100,
            Logger);

        // статический домен авторитетен: exclude его не убирает
        Assert.True(snapshot.DomainToRange.ContainsKey("handwritten.example.com"));

        // но расхождение конфиг с конфигом должно быть видно в журнале
        Assert.Contains(Logger.Messages, x =>
            x.Contains("совпали со статическим domains") && x.Contains("handwritten.example.com"));
    }

    [Fact]
    public void Build_StaticDomainsAreNeverTruncatedByMaxDomains()
    {
        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules(staticDomains: ["a.static", "b.static"])],
            [["a.source", "b.source", "c.source"]],
            null,
            ignoreCase: true,
            maxDomains: 1,
            Logger);

        // потолок ограничивает то, что пришло из источников; руками написанное не обрезается
        Assert.Equal(2, snapshot.DomainCount);
        Assert.True(snapshot.DomainToRange.ContainsKey("a.static"));
        Assert.True(snapshot.DomainToRange.ContainsKey("b.static"));
        Assert.False(snapshot.DomainToRange.ContainsKey("a.source"));
        Assert.Contains(Logger.Messages, x => x.Contains("maxDomains=1") && x.Contains("не приняты 3"));
    }

    [Fact]
    public void Build_FirstRangeWinsForSameDomain()
    {
        // как и раньше: один домен в нескольких диапазонах - выигрывает первый элемент configs[]
        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range("198.18.0.0-198.18.0.255"), DomainSourceTestKit.Range("198.19.0.0-198.19.0.255")],
            [
                DomainSourceTestKit.Rules(staticDomains: ["shared.example.com"]),
                DomainSourceTestKit.Rules(staticDomains: ["shared.example.com", "second.example.com"])
            ],
            null,
            null,
            ignoreCase: true,
            maxDomains: 100,
            Logger);

        Assert.Equal(0, snapshot.DomainToRange["shared.example.com"]);
        Assert.Equal(1, snapshot.DomainToRange["second.example.com"]);
    }

    [Fact]
    public void Build_IgnoreCaseFalseKeepsOrdinalLookup()
    {
        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules(staticDomains: ["Example.com"])],
            null,
            null,
            ignoreCase: false,
            maxDomains: 100,
            Logger);

        Assert.True(snapshot.DomainToRange.ContainsKey("Example.com"));
        Assert.False(snapshot.DomainToRange.ContainsKey("example.com"));
    }

    [Fact]
    public void Build_MergesAllSourcesOfOneRange()
    {
        // обновитель объединяет домены всех domainSources диапазона в один список этого диапазона
        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules()],
            [["a.example.com", "b.example.com"]],
            null,
            ignoreCase: true,
            maxDomains: 100,
            Logger);

        Assert.Equal(2, snapshot.DomainCount);
    }

    [Fact]
    public void Build_ZoneKeyCoversWholeZone()
    {
        // ключ зоны из ".ua": накрывает и саму зону, и всё, что в ней (поиск по уровням имени)
        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules()],
            [["ua", "psi.ua"]],
            null,
            ignoreCase: true,
            maxDomains: 100,
            Logger);

        Assert.True(snapshot.TryGetRangeConfig("example.com.ua", out _));
        Assert.True(snapshot.TryGetRangeConfig("psi.ua", out _));
        Assert.True(snapshot.TryGetRangeConfig("ua", out _));

        // "uab.ru" - другое имя: уровень "ua" в нём не встречается
        Assert.False(snapshot.TryGetRangeConfig("uab.ru", out _));
        Assert.False(snapshot.TryGetRangeConfig("example.com.ru", out _));
    }

    [Fact]
    public void Build_LoadedSampleDomainsMatchQueries()
    {
        var parsed = DomainListParser.Parse(DomainSourceTestKit.ReadRawSample(), maxDomains: 10_000, lowerCase: true);

        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules()],
            [parsed.Domains],
            null,
            ignoreCase: true,
            maxDomains: 10_000,
            Logger);

        Assert.True(snapshot.TryGetRangeConfig("sub.example.org", out _));
        Assert.True(snapshot.TryGetRangeConfig("www.sub.example.org", out _));
        Assert.True(snapshot.TryGetRangeConfig("a.xn--e1aybc.xn--p1ai", out _));
        Assert.True(snapshot.TryGetRangeConfig("localhost", out _));
        Assert.False(snapshot.TryGetRangeConfig("not.example.net", out _));
    }

    [Fact]
    public void Build_WithoutSourcesAndStaticDomainsGivesEmptySnapshot()
    {
        var snapshot = DomainSnapshotBuilder.Build(
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules()],
            null,
            null,
            ignoreCase: true,
            maxDomains: 100,
            Logger);

        Assert.Equal(0, snapshot.DomainCount);
    }

    [Fact]
    public void Build_PreservesRangeObjectsForSnapshotSwap()
    {
        // тот же RangeConfig (и тот же аллокатор) в новом снапшоте: обновление списков не сбрасывает кольцо адресов
        var range = DomainSourceTestKit.Range();
        var configs = new List<RangeConfig> { range };

        var first = DomainSnapshotBuilder.Build(configs, [DomainSourceTestKit.Rules()], [["a.example.com"]], null, true, 100, Logger);
        var second = DomainSnapshotBuilder.Build(configs, [DomainSourceTestKit.Rules()], [["b.example.com"]], null, true, 100, Logger);

        Assert.Same(range, first.Configs[0]);
        Assert.Same(range, second.Configs[0]);
        Assert.Same(first.Configs[0].Ipv4Allocator, second.Configs[0].Ipv4Allocator);
    }
}
