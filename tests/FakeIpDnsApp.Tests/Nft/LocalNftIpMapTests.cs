using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FakeIpDnsApp.Services;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.Nft;

/// <summary>
/// <see cref="LocalNftIpMap"/> поверх фейкового <see cref="FakeNftRunner"/>: сколько запусков <c>nft</c>
/// выходит на один вызов маппинга, какой скрипт в них уходит и как приложение ведёт себя, когда ключ map
/// уже занят или таблицы нет.
/// </summary>
public sealed class LocalNftIpMapTests
{
    [Fact]
    public async Task CreateMappingsAsync_UsesOneRunForWholeLease()
    {
        var runner = new FakeNftRunner();
        var map = CreateMap(runner);

        await CreateMappingsAsync(map,
            ("198.18.0.0", "93.184.216.34"),
            ("198.18.0.1", "93.184.216.35"));

        // вся аренда — одна команда add element со списком элементов, без поштучных delete
        Assert.Equal(
            ["add element ip vpn fakeip_map { 198.18.0.0 : 93.184.216.34, 198.18.0.1 : 93.184.216.35 }"],
            runner.Scripts);
    }

    [Fact]
    public async Task LongLease_DoesNotRunOneProcessPerAddress()
    {
        var runner = new FakeNftRunner();
        var map = CreateMap(runner);

        var pairs = Enumerable.Range(0, 32)
            .Select(x => ($"198.18.0.{x}", $"192.0.2.{x}"))
            .ToArray();

        await CreateMappingsAsync(map, pairs);

        Assert.Equal(1, runner.RunCount);

        var script = runner.Scripts[0];

        Assert.Equal(32, pairs.Count(x => script.Contains(x.Item1, StringComparison.Ordinal) &&
                                           script.Contains(x.Item2, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Ipv6Lease_UsesIpv6FamilyWithIpv6TableAndMap()
    {
        var runner = new FakeNftRunner();
        var map = CreateMap(runner);

        await CreateMappingsAsync(map, ("fc00::10", "2001:db8::1"));

        Assert.Equal(["add element ip6 vpn fakeip6_map { fc00::10 : 2001:db8::1 }"], runner.Scripts);
    }

    [Fact]
    public async Task TableNameAndMapNameFromConfig_GoIntoScript()
    {
        var runner = new FakeNftRunner();
        var map = new LocalNftIpMap(new FakeLogger(), "fakeip4", "fakeip6", "v4map", "v6map", runner);

        await CreateMappingsAsync(map, ("198.18.0.0", "1.1.1.1"), ("fc00::10", "2001:db8::1"));

        Assert.Contains("add element ip fakeip4 v4map { 198.18.0.0 : 1.1.1.1 }", runner.Scripts);
        Assert.Contains("add element ip6 fakeip6 v6map { fc00::10 : 2001:db8::1 }", runner.Scripts);
    }

    [Fact]
    public async Task MixedFamilies_UseSeparateRunPerFamily()
    {
        var runner = new FakeNftRunner();
        var map = CreateMap(runner);

        await CreateMappingsAsync(map, ("198.18.0.0", "1.1.1.1"), ("fc00::10", "2001:db8::1"));

        // у IPv4 и IPv6 разные таблицы и карты: один скрипт на оба семейства nft не собрал бы
        Assert.Equal(2, runner.RunCount);
        Assert.Contains(runner.Scripts, x => x.StartsWith("add element ip vpn fakeip_map ", StringComparison.Ordinal));
        Assert.Contains(runner.Scripts, x => x.StartsWith("add element ip6 vpn fakeip6_map ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TtlIsNotSentToNft()
    {
        var runner = new FakeNftRunner();
        var map = CreateMap(runner);

        await CreateMappingsAsync(map, 60, ("198.18.0.0", "1.1.1.1"));

        // время жизни элемента map здесь не задаётся: ttl ограничивает только TTL ответа
        Assert.DoesNotContain("timeout", runner.Scripts[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EmptyMappings_RunNoNft()
    {
        var runner = new FakeNftRunner();
        var map = CreateMap(runner);

        await map.CreateMappingsAsync([], 3600, CancellationToken.None);

        Assert.Equal(0, runner.RunCount);
    }

    [Fact]
    public async Task BusyFakeAddress_IsFreedByDeleteThenAddedAgain()
    {
        var runner = new FakeNftRunner();
        // адрес уже в map и указывает на другой реальный адрес: add отбивается с File exists
        runner.Enqueue(FakeNftRunner.ElementBusy);

        var map = CreateMap(runner);

        await CreateMappingsAsync(map, ("198.18.0.0", "1.1.1.1"), ("198.18.0.1", "2.2.2.2"));

        // занятый ключ освобождается одним запуском nft на адрес, затем вся аренда добавляется снова
        Assert.Equal(
            [
                "add element ip vpn fakeip_map { 198.18.0.0 : 1.1.1.1, 198.18.0.1 : 2.2.2.2 }",
                "delete element ip vpn fakeip_map { 198.18.0.0 }",
                "delete element ip vpn fakeip_map { 198.18.0.1 }",
                "add element ip vpn fakeip_map { 198.18.0.0 : 1.1.1.1, 198.18.0.1 : 2.2.2.2 }",
            ],
            runner.Scripts);
    }

    [Fact]
    public async Task MixedLease_PartKeysBusyPartMissing_IsMappedAfterPerKeyDelete()
    {
        var runner = new FakeNftRunner();
        // типичный переход после оборота кольца: 198.18.0.0 занят другим реальным адресом,
        // 198.18.0.1 отсутствует. Общий add отбивается целиком, удаление отсутствующего ключа
        // тоже ошибочно, но маппинг создан быть обязан.
        runner.Enqueue(
            FakeNftRunner.ElementBusy,
            new NftRunResult(0, ""),           // delete занятого 198.18.0.0
            FakeNftRunner.NoSuchTable);        // delete отсутствующего 198.18.0.1

        var map = CreateMap(runner);

        await CreateMappingsAsync(map, ("198.18.0.0", "1.1.1.1"), ("198.18.0.1", "2.2.2.2"));

        // ошибка одиночного delete не оборвала попытку: оба ключа удалены разными запусками,
        // а завершающий add добавлен и создал маппинг (вызов не бросил исключение)
        Assert.Equal(
            [
                "add element ip vpn fakeip_map { 198.18.0.0 : 1.1.1.1, 198.18.0.1 : 2.2.2.2 }",
                "delete element ip vpn fakeip_map { 198.18.0.0 }",
                "delete element ip vpn fakeip_map { 198.18.0.1 }",
                "add element ip vpn fakeip_map { 198.18.0.0 : 1.1.1.1, 198.18.0.1 : 2.2.2.2 }",
            ],
            runner.Scripts);

        Assert.Equal(4, runner.RunCount);
        // отсутствующий ключ нельзя подмешивать в список к занятому: он отменил бы всю транзакцию delete
        Assert.DoesNotContain(runner.Scripts,
            x => x.StartsWith("delete element ip vpn fakeip_map { 198.18.0.0, ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailedDeleteIsIgnoredWhenAddFinallySucceeds()
    {
        var runner = new FakeNftRunner();
        // ключа может и не быть: ошибку удаления никто не смотрит, следующий ключ всё равно удаляется
        runner.Enqueue(FakeNftRunner.ElementBusy, FakeNftRunner.NoSuchTable);

        var map = CreateMap(runner);

        await CreateMappingsAsync(map, ("198.18.0.0", "1.1.1.1"), ("198.18.0.1", "2.2.2.2"));

        Assert.Equal(4, runner.RunCount);
        Assert.Equal("add element ip vpn fakeip_map { 198.18.0.0 : 1.1.1.1, 198.18.0.1 : 2.2.2.2 }",
            runner.Scripts[^1]);
    }

    [Fact]
    public async Task ErrorOtherThanBusyKey_FailsWithoutRetry()
    {
        var runner = new FakeNftRunner();
        runner.Enqueue(FakeNftRunner.NoSuchTable);

        var map = CreateMap(runner);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateMappingsAsync(map, ("198.18.0.0", "1.1.1.1")));

        Assert.Contains("No such file or directory", exception.Message);
        // вторая попытка помогла бы только занятому ключу, поэтому её нет
        Assert.Equal(1, runner.RunCount);
    }

    [Fact]
    public async Task BothAttemptsFail_ThrowsLastErrorOfNft()
    {
        var runner = new FakeNftRunner();
        runner.Enqueue(
            FakeNftRunner.ElementBusy,
            FakeNftRunner.NoSuchTable,                              // delete 198.18.0.0
            new NftRunResult(1, "Operation not permitted"),         // delete 198.18.0.1
            new NftRunResult(1, "Cannot allocate memory"));         // повторный add

        var map = CreateMap(runner);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateMappingsAsync(map, ("198.18.0.0", "1.1.1.1"), ("198.18.0.1", "2.2.2.2")));

        Assert.Contains("ErrorCode: 1", exception.Message);
        Assert.Contains("Cannot allocate memory", exception.Message);
        Assert.Contains("Delete failed too", exception.Message);
        // в исключение уходит последний отказ delete: первый не оборвал освобождение ключей
        Assert.Contains("Operation not permitted", exception.Message);
        Assert.Equal(4, runner.RunCount);
    }

    [Fact]
    public async Task MappingOfDifferentAddressFamilies_ThrowsBeforeAnyNftRun()
    {
        var runner = new FakeNftRunner();
        var map = CreateMap(runner);

        var mappings = new KeyValuePair<IPAddress, IPAddress>[]
        {
            new(IPAddress.Parse("198.18.0.0"), IPAddress.Parse("2001:db8::1")),
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            map.CreateMappingsAsync(mappings, 3600, CancellationToken.None));

        Assert.Equal(0, runner.RunCount);
    }

    [Fact]
    public async Task LoggingEnabled_WritesOneLinePerCall()
    {
        var logger = new FakeLogger();
        var map = new LocalNftIpMap(logger, "vpn", "vpn", "fakeip_map", "fakeip6_map", new FakeNftRunner());

        await CreateMappingsAsync(map, ("198.18.0.0", "1.1.1.1"), ("198.18.0.1", "2.2.2.2"));

        Assert.Single(logger.Messages);
        Assert.Contains("Create mapping [198.18.0.0, 198.18.0.1] -> [1.1.1.1, 2.2.2.2]", logger.Messages[0]);
    }

    [Fact]
    public async Task ReplacingBusyAddress_LogsSecondLine()
    {
        var runner = new FakeNftRunner();
        runner.Enqueue(FakeNftRunner.ElementBusy);

        var logger = new FakeLogger();
        var map = new LocalNftIpMap(logger, "vpn", "vpn", "fakeip_map", "fakeip6_map", runner);

        await CreateMappingsAsync(map, ("198.18.0.0", "1.1.1.1"));

        // вторая строка объясняет второй запуск nft: адрес освобождали перед добавлением
        Assert.Contains(logger.Messages, x => x.Contains("Replace mapping [198.18.0.0]"));
    }

    [Fact]
    public void DisposeOfMap_DoesNotThrow()
    {
        var map = CreateMap(new FakeNftRunner());

        map.Dispose();
        map.Dispose();
    }

    private static LocalNftIpMap CreateMap(FakeNftRunner runner)
    {
        return new LocalNftIpMap(new FakeLogger(), "vpn", "vpn", "fakeip_map", "fakeip6_map", runner);
    }

    private static async Task CreateMappingsAsync(LocalNftIpMap map, params (string Fake, string Real)[] pairs)
    {
        await CreateMappingsAsync(map, 3600, pairs);
    }

    private static async Task CreateMappingsAsync(LocalNftIpMap map, uint ttl, params (string Fake, string Real)[] pairs)
    {
        IReadOnlyCollection<KeyValuePair<IPAddress, IPAddress>> mappings =
            [.. pairs.Select(x => new KeyValuePair<IPAddress, IPAddress>(IPAddress.Parse(x.Fake), IPAddress.Parse(x.Real)))];

        await map.CreateMappingsAsync(mappings, ttl, CancellationToken.None);
    }
}
