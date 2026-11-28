using System;
using System.Linq;
using System.Threading.Tasks;
using FakeIpDnsApp.Mapping;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.PostProcessing;

/// <summary>
/// Новые ключи конфига (mappingTimeout, maxEntries, mappingMemoryLimitBytes, returnExpiredAddresses,
/// gcInterval, returnSafetyMargin) через реальный <c>App.InitializeAsync</c>: ёмкость хранилищ, их
/// ограничение бюджетом памяти и условия, при которых возврат адресов в пул не включается.
/// </summary>
public sealed class MappingStoreConfigTests
{
    [Fact]
    public async Task EveryRangeGetsItsOwnStoresOfBothFamilies()
    {
        var ranges =
            TestConfigs.Range("""["a.example.com"]""", ipv4Range: "198.18.0.0-198.18.0.255", ipv6Range: "fc00::10-fc00::2f")
            + ", "
            + TestConfigs.Range("""["b.example.com"]""", ipv4Range: "198.19.0.0-198.19.0.255", ipv6Range: null);

        using var harness = await AppHarness.CreateAsync(TestConfigs.Config(ranges, maxTtl: 60));

        Assert.Equal(2, harness.Ipv4Stores.Count);
        Assert.Single(harness.Ipv6Stores);
    }

    [Fact]
    public async Task MappingTimeoutBecomesLifetimeOfStoredRecord()
    {
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(domainsJson: """["example.com"]""", mappingTimeout: 120U));

        var store = Assert.Single(harness.Ipv4Stores);

        Assert.Equal(120U, store.LeaseDurationSeconds);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.True(store.TryGet(TestRanges.ToUInt32("93.184.216.34"), out var fake));
        Assert.Equal(TestRanges.ToUInt32(outcome.Addresses[0]), fake);
    }

    [Fact]
    public async Task MaxEntriesOfConfigSetsStoreCapacityWithinRangeSize()
    {
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(
                ipv4Range: "198.18.0.0-198.18.255.255",
                maxEntries: 2048,
                mappingMemoryLimitBytes: 1024 * 1024));

        var store = Assert.Single(harness.Ipv4Stores);

        Assert.True(store.MaxEntries >= 2048);
        Assert.True(store.MaxEntries < MappingCapacityPlanner.Size(65536, 32, 12).MaxEntries);
        Assert.Empty(harness.LogMessages);
    }

    [Fact]
    public async Task StoreOfRangeIsNotLargerThanPoolOfAddressesOfThatRange()
    {
        // maxEntries просит вдвое больше записей, чем в диапазоне есть адресов
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(ipv4Range: "198.18.0.0-198.18.0.255", maxEntries: 100_000));

        var store = Assert.Single(harness.Ipv4Stores);

        // хранилище считается по диапазону: слотов ровно столько, сколько влезает в план памяти
        Assert.Equal(MappingCapacityPlanner.Size(256, 32, 12).MaxEntries, store.MaxEntries);
        Assert.Contains(harness.LogMessages, x => x.Contains("requested 100000 entries, set 256"));
    }

    [Fact]
    public async Task MemoryBudgetSmallerThanRequestLimitsStoreAndWarns()
    {
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(
                ipv4Range: "198.18.0.0-198.18.255.255",
                maxEntries: 1_000_000,
                mappingMemoryLimitBytes: 1024 * 1024));

        var store = Assert.Single(harness.Ipv4Stores);

        Assert.True(store.MaxEntries < 1_000_000);
        Assert.True(store.Bytes <= 1024 * 1024);

        var warning = Assert.Single(harness.LogMessages);

        Assert.Contains("maxEntries", warning);
        Assert.Contains("requested 1000000 entries", warning);
    }

    [Fact]
    public async Task MemoryBudgetThatCannotHoldMinimumEntriesFailsInitialization()
    {
        var error = await Assert.ThrowsAsync<NotSupportedException>(
            () => AppHarness.CreateAsync(
                TestConfigs.Ipv4(maxEntries: 65536, mappingMemoryLimitBytes: 512)));

        Assert.Contains("mappingMemoryLimitBytes", error.Message);
    }

    [Fact]
    public async Task NotPositiveMaxEntriesFailsInitialization()
    {
        await Assert.ThrowsAsync<NotSupportedException>(
            () => AppHarness.CreateAsync(TestConfigs.Ipv4(maxEntries: 0)));

        await Assert.ThrowsAsync<NotSupportedException>(
            () => AppHarness.CreateAsync(TestConfigs.Ipv4(maxEntries: -1)));
    }

    [Fact]
    public async Task NotPositiveMemoryLimitFailsInitialization()
    {
        await Assert.ThrowsAsync<NotSupportedException>(
            () => AppHarness.CreateAsync(TestConfigs.Ipv4(mappingMemoryLimitBytes: 0)));
    }

    [Fact]
    public async Task NotPositiveMappingTimeoutFailsInitialization()
    {
        var error = await Assert.ThrowsAsync<NotSupportedException>(
            () => AppHarness.CreateAsync(TestConfigs.Ipv4(mappingTimeout: 0U)));

        Assert.Contains("mappingTimeout", error.Message);
    }

    [Fact]
    public async Task AddressReturningIsOffByDefault()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxEntries: 256));

        var store = Assert.Single(harness.Ipv4Stores);

        Assert.False(store.IsAddressRecyclingEnabled);
        Assert.Empty(harness.LogMessages);
    }

    [Fact]
    public async Task AddressReturningNeedsMaxTtlWithinMappingTimeout()
    {
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(
                maxTtl: 7200U,
                maxEntries: 256,
                mappingTimeout: 3600U,
                returnExpiredAddresses: true));

        var store = Assert.Single(harness.Ipv4Stores);

        Assert.False(store.IsAddressRecyclingEnabled);

        Assert.Contains(
            harness.LogMessages,
            x => x.Contains("returnExpiredAddresses is disabled")
                && x.Contains("maxTtl 7200 is greater than mappingTimeout 3600"));
    }

    [Fact]
    public async Task AddressReturningUsesGcIntervalAndSafetyMarginAsDelay()
    {
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(
                maxTtl: 600U,
                maxEntries: 256,
                mappingTimeout: 3600U,
                returnExpiredAddresses: true,
                gcInterval: 300U,
                returnSafetyMargin: 60U));

        var store = Assert.Single(harness.Ipv4Stores);

        Assert.True(store.IsAddressRecyclingEnabled);
        Assert.Equal(360U, store.RecycleDelaySeconds);
        Assert.Equal(3600U, store.LeaseDurationSeconds);
    }

    [Fact]
    public async Task ConfigReloadKeepsStoreOfKnownRangeAndItsCapacity()
    {
        const string range = "198.18.0.0-198.18.255.255";

        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(domainsJson: """["example.com"]""", ipv4Range: range, maxEntries: 2048));

        var before = Assert.Single(harness.Ipv4Stores);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        // перечитывание конфига с большей ёмкостью оставляет прежнее хранилище: выданная пара живёт в нём
        await harness.InitializeAsync(
            TestConfigs.Ipv4(domainsJson: """["example.com"]""", ipv4Range: range, maxEntries: 8192, mappingTimeout: 60U));

        var after = Assert.Single(harness.Ipv4Stores);

        Assert.Same(before, after);
        Assert.Equal(before.MaxEntries, after.MaxEntries);
        Assert.Equal(60U, after.LeaseDurationSeconds);

        Assert.True(after.TryGet(TestRanges.ToUInt32("93.184.216.34"), out var fake));
        Assert.Equal(TestRanges.ToUInt32(outcome.Addresses[0]), fake);

        Assert.Contains(harness.LogMessages, x => x.Contains("keeps its capacity"));
    }

    [Fact]
    public async Task ExpiredAddressOfSameRealAddressIsReusedInsteadOfNewOne()
    {
        // mappingTimeout в одна секунда, задержки нулевые: запись умирает сразу, и её адрес достаётся
        // тому же реальному адресу вместо нового адреса пула
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(
                domainsJson: """["a.example.com", "b.example.com"]""",
                maxTtl: 1U,
                maxEntries: 256,
                mappingTimeout: 1U,
                returnExpiredAddresses: true,
                gcInterval: 0U,
                returnSafetyMargin: 0U));

        var store = Assert.Single(harness.Ipv4Stores);

        harness.SetUpstreamIpv4("a.example.com", "93.184.216.34");
        harness.SetUpstreamIpv4("b.example.com", "93.184.216.35");

        var first = await harness.QueryAsync("a.example.com", DnsResourceRecordType.A);

        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.0")], first.Addresses);

        harness.ClearCache();
        await Task.Delay(TimeSpan.FromMilliseconds(1200));

        var repeated = await harness.QueryAsync("a.example.com", DnsResourceRecordType.A);

        Assert.Equal(first.Addresses, repeated.Addresses);

        // адрес пула не был потрачен вторично: следующий домен получает следующий адрес кольца
        var other = await harness.QueryAsync("b.example.com", DnsResourceRecordType.A);

        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.1")], other.Addresses);
        Assert.Equal(2, store.UsedSlots);
    }

    [Fact]
    public async Task WithoutAddressReturningExpiredRecordCostsNewAddressOfRange()
    {
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(
                domainsJson: """["example.com"]""",
                maxTtl: 1U,
                maxEntries: 256,
                mappingTimeout: 1U,
                returnExpiredAddresses: false));

        var store = Assert.Single(harness.Ipv4Stores);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var first = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        harness.ClearCache();
        await Task.Delay(TimeSpan.FromMilliseconds(1200));

        var repeated = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.0")], first.Addresses);
        Assert.Equal([System.Net.IPAddress.Parse("198.18.0.1")], repeated.Addresses);

        // запись того же реального адреса обновилась на месте: вторая строка таблицы для неё не появилась
        Assert.Equal(1, store.UsedSlots);
    }

    [Fact]
    public async Task ReuseMappingsOff_AlwaysAllocatesNewAddressAndStoresNothing()
    {
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(domainsJson: """["example.com"]""", reuseMappings: false));

        var store = Assert.Single(harness.Ipv4Stores);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        for (var i = 0; i < 3; i++)
        {
            await harness.QueryAsync("example.com", DnsResourceRecordType.A);
            harness.ClearCache();
        }

        Assert.Equal(0, store.UsedSlots);
        Assert.Equal(3, harness.IpMap.Attempts.Count);
    }
}
