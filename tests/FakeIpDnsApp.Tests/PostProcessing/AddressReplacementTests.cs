using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.PostProcessing;

/// <summary>
/// Подмена A и AAAA записей: из какого пула берётся адрес, сколько адресов подменяется
/// и что происходит, когда адресов в ответе больше, чем позволяет лимит или остаток пула.
/// </summary>
public sealed class AddressReplacementTests
{
    [Fact]
    public async Task Ipv4Query_IsReplacedWithFirstAddressOfIpv4Range()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
        Assert.All(outcome.Answer, record => Assert.Equal(DnsClass.IN, record.Class));
        Assert.All(outcome.Answer, record => Assert.Equal(DnsResourceRecordType.A, record.Type));
    }

    [Fact]
    public async Task Ipv6Query_IsReplacedWithFirstAddressOfIpv6Range()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv6());

        harness.SetUpstreamIpv6("example.com", "2001:db8::1234");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);

        Assert.Equal([IPAddress.Parse("fc00::10")], outcome.Addresses);
        Assert.Equal([DnsResourceRecordType.AAAA], outcome.AnswerTypes);
        Assert.Equal([IPAddress.Parse("fc00::10")], harness.IpMap.FakeAddresses);
        Assert.Equal([IPAddress.Parse("2001:db8::1234")], harness.IpMap.RealAddresses);
    }

    [Fact]
    public async Task CidrRange_ReplacesWithItsNetworkAddress()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(ipv4Range: "198.18.0.0/15"));

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
    }

    [Fact]
    public async Task AnswerWithSeveralAddresses_AllOfThemAreReplaced()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 5));

        harness.Server.SetUpstream(
            "example.com",
            DnsMessages.A("example.com", "93.184.216.34"),
            DnsMessages.A("example.com", "93.184.216.35"),
            DnsMessages.A("example.com", "93.184.216.36")
        );

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal(3, outcome.Answer.Count);
        Assert.Equal(
            [
                IPAddress.Parse("198.18.0.0"),
                IPAddress.Parse("198.18.0.1"),
                IPAddress.Parse("198.18.0.2")
            ],
            outcome.Addresses
        );

        // порядок пар фейковый -> реальный совпадает с порядком записей ответа
        Assert.Single(harness.IpMap.Attempts);

        var attempt = harness.IpMap.Attempts[0];

        Assert.False(attempt.Failed);
        Assert.Equal(3600u, attempt.Ttl); // maxTtl из конфига
        Assert.Equal(
            [
                new KeyValuePair<IPAddress, IPAddress>(IPAddress.Parse("198.18.0.0"), IPAddress.Parse("93.184.216.34")),
                new KeyValuePair<IPAddress, IPAddress>(IPAddress.Parse("198.18.0.1"), IPAddress.Parse("93.184.216.35")),
                new KeyValuePair<IPAddress, IPAddress>(IPAddress.Parse("198.18.0.2"), IPAddress.Parse("93.184.216.36"))
            ],
            attempt.Mappings
        );
    }

    [Fact]
    public async Task MoreAddressesThanLimit_LimitCountIsReplaced()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 2));

        harness.Server.SetUpstream(
            "example.com",
            DnsMessages.A("example.com", "1.1.1.1"),
            DnsMessages.A("example.com", "2.2.2.2"),
            DnsMessages.A("example.com", "3.3.3.3"),
            DnsMessages.A("example.com", "4.4.4.4")
        );

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal(2, outcome.Answer.Count);
        Assert.Equal([IPAddress.Parse("198.18.0.0"), IPAddress.Parse("198.18.0.1")], outcome.Addresses);
        Assert.Equal([IPAddress.Parse("1.1.1.1"), IPAddress.Parse("2.2.2.2")], harness.IpMap.RealAddresses);
    }

    [Fact]
    public async Task LimitNotConfigured_OneAddressIsReplaced()
    {
        // maxIpv4AddressesPerDomain по умолчанию = 1
        var config = TestConfigs.Config(
            """{ "domains": ["example.com"], "ipV4Range": "198.18.0.0-198.18.0.255" }"""
        );
        using var harness = await AppHarness.CreateAsync(config);

        harness.Server.SetUpstream(
            "example.com",
            DnsMessages.A("example.com", "1.1.1.1"),
            DnsMessages.A("example.com", "2.2.2.2")
        );

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Single(outcome.Answer);
        Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
        Assert.Equal([IPAddress.Parse("1.1.1.1")], harness.IpMap.RealAddresses);
    }

    [Fact]
    public async Task LimitZeroMeansNoLimit_AllAddressesAreReplaced()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 0));

        harness.Server.SetUpstream(
            "example.com",
            DnsMessages.A("example.com", "1.1.1.1"),
            DnsMessages.A("example.com", "2.2.2.2"),
            DnsMessages.A("example.com", "3.3.3.3")
        );

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal(3, outcome.Answer.Count);
        Assert.Equal(
            [IPAddress.Parse("198.18.0.0"), IPAddress.Parse("198.18.0.1"), IPAddress.Parse("198.18.0.2")],
            outcome.Addresses
        );
    }

    [Fact]
    public async Task Ipv4OnlyRange_Ipv6Query_IsNotReplaced()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv6("example.com", "2001:db8::1234");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);

        Assert.True(outcome.IsUnchanged);
        Assert.Equal([IPAddress.Parse("2001:db8::1234")], outcome.Addresses);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task Ipv6OnlyRange_Ipv4Query_IsNotReplaced()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv6());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task AnswerWithoutAddressOfQueriedType_IsNotReplaced()
    {
        // запрос AAAA, а в ответе только A: подменять нечего, и пустой ответ клиенту не отдаётся
        using var harness = await AppHarness.CreateAsync(TestConfigs.DualStack());

        var outcome = await harness.QueryAsync(
            "example.com",
            DnsResourceRecordType.AAAA,
            forcedAnswer: [DnsMessages.A("example.com", "93.184.216.34")]
        );

        Assert.True(outcome.IsUnchanged);
        Assert.Single(outcome.Answer);
        Assert.Empty(outcome.Ipv6Answers);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task OtherRecordTypesInAnswer_AreDroppedByReplacement()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 2));

        harness.Server.SetUpstream(
            "example.com",
            DnsMessages.A("example.com", "1.1.1.1"),
            DnsMessages.Txt("example.com", "v=spf1 -all"),
            DnsMessages.A("example.com", "2.2.2.2")
        );

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([DnsResourceRecordType.A, DnsResourceRecordType.A], outcome.AnswerTypes);
        Assert.Equal([IPAddress.Parse("198.18.0.0"), IPAddress.Parse("198.18.0.1")], outcome.Addresses);
    }

    [Fact]
    public async Task DualStackDomain_BothQueriesAreReplacedFromTheirOwnPools()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.DualStack());

        harness.SetUpstreamBothStacks("example.com", ["93.184.216.34"], ["2001:db8::1234"]);

        var ipv4 = await harness.QueryAsync("example.com", DnsResourceRecordType.A);
        var ipv6 = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], ipv4.Addresses);
        Assert.Equal([IPAddress.Parse("fc00::10")], ipv6.Addresses);
        Assert.Equal(2, harness.IpMap.AttemptCount);
    }

    [Fact]
    public async Task DifferentDomains_GetDifferentAddressesOfTheSamePool()
    {
        var config = TestConfigs.Ipv4("""["a.example.com", "b.example.com", "c.example.com"]""");
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("a.example.com", "1.1.1.1");
        harness.SetUpstreamIpv4("b.example.com", "2.2.2.2");
        harness.SetUpstreamIpv4("c.example.com", "3.3.3.3");

        var first = await harness.QueryAsync("a.example.com", DnsResourceRecordType.A);
        var second = await harness.QueryAsync("b.example.com", DnsResourceRecordType.A);
        var third = await harness.QueryAsync("c.example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], first.Addresses);
        Assert.Equal([IPAddress.Parse("198.18.0.1")], second.Addresses);
        Assert.Equal([IPAddress.Parse("198.18.0.2")], third.Addresses);
    }

    [Fact]
    public async Task RingGivesEveryAddressOncePerTurn_ThenStartsFromTheBeginning()
    {
        var config = TestConfigs.Ipv4(
            """["a.test", "b.test", "c.test", "d.test"]""",
            ipv4Range: "198.18.0.0-198.18.0.2"
        );
        using var harness = await AppHarness.CreateAsync(config);

        var addresses = new List<IPAddress>();

        foreach (var (domain, realIp) in new[]
        {
            ("a.test", "1.1.1.1"),
            ("b.test", "2.2.2.2"),
            ("c.test", "3.3.3.3"),
            ("d.test", "4.4.4.4")
        })
        {
            // у каждого домена свой реальный адрес: иначе хранилище маппингов отдавало бы всем один
            // фейковый адрес, а тест про порядок витка кольца
            harness.SetUpstreamIpv4(domain, realIp);
            var outcome = await harness.QueryAsync(domain, DnsResourceRecordType.A);
            addresses.AddRange(outcome.Addresses);
        }

        Assert.Equal(
            [
                IPAddress.Parse("198.18.0.0"),
                IPAddress.Parse("198.18.0.1"),
                IPAddress.Parse("198.18.0.2"),
                // виток закончился, кольцо снова с начала диапазона
                IPAddress.Parse("198.18.0.0")
            ],
            addresses
        );

        Assert.Equal(3, addresses.Take(3).Distinct().Count());
    }

    [Fact]
    public async Task AnswerLongerThanRangeTail_PartOfAddressesIsReplacedAndRingWraps()
    {
        // остаток диапазона короче ответа: арендуется ровно сколько осталось, интервал не придвигается
        var config = TestConfigs.Ipv4(
            """["a.test", "b.test"]""",
            ipv4Range: "198.18.0.0-198.18.0.1",
            maxIpv4AddressesPerDomain: 5
        );
        using var harness = await AppHarness.CreateAsync(config);

        harness.Server.SetUpstream(
            "a.test",
            DnsMessages.A("a.test", "1.1.1.1"),
            DnsMessages.A("a.test", "2.2.2.2"),
            DnsMessages.A("a.test", "3.3.3.3")
        );

        var first = await harness.QueryAsync("a.test", DnsResourceRecordType.A);

        Assert.Equal(2, first.Answer.Count);
        Assert.Equal([IPAddress.Parse("198.18.0.0"), IPAddress.Parse("198.18.0.1")], first.Addresses);

        harness.SetUpstreamIpv4("b.test", "4.4.4.4");
        var second = await harness.QueryAsync("b.test", DnsResourceRecordType.A);

        // кольцо после витка снова в начале диапазона
        Assert.Equal([IPAddress.Parse("198.18.0.0")], second.Addresses);
    }

    [Fact]
    public async Task ReplacedAddressesComeFromConfiguredRange_NotFromUpstream()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(ipv4Range: "198.18.0.0/15", maxIpv4AddressesPerDomain: 4));

        harness.Server.SetUpstream(
            "example.com",
            DnsMessages.A("example.com", "203.0.113.10"),
            DnsMessages.A("example.com", "192.0.2.1")
        );

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        var allocator = TestRanges.Ipv4("198.18.0.0/15");

        Assert.Equal(2, outcome.Answer.Count);
        Assert.All(outcome.Addresses, address => Assert.True(allocator.RangeContains(address)));
    }

    [Fact]
    public async Task AnswerAlreadyContainingAddressFromFakeRange_IsReturnedAsIs()
    {
        // Проверка "ответ уже фейковый" смотрит на сам ответ, а не на то, кто его создал:
        // реальный адрес извне, попавший в фейковый диапазон, проходит без подмены и без маппинга.
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(ipv4Range: "198.18.0.0/15"));

        harness.SetUpstreamIpv4("example.com", "198.19.0.1");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Equal([IPAddress.Parse("198.19.0.1")], outcome.Addresses);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task ReplacedResponse_KeepsIdentifierQuestionAndFlagsOfRequest()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 2));

        harness.SetUpstreamIpv4("example.com", "1.1.1.1", "2.2.2.2");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.True(outcome.Result!.IsResponse);
        Assert.Equal(outcome.Request.Identifier, outcome.Result.Identifier);
        Assert.Equal(outcome.Request.OPCODE, outcome.Result.OPCODE);
        Assert.Equal(DnsResponseCode.NoError, outcome.Result.RCODE);
        Assert.Equal(outcome.Request.Question, outcome.Result.Question);
        Assert.True(outcome.Result.RecursionDesired);
        Assert.True(outcome.Result.RecursionAvailable);
    }

    [Fact]
    public async Task ReplacedRecords_AreNamedAsQueriedDomain()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 2));

        harness.SetUpstreamIpv4("www.example.com", "1.1.1.1", "2.2.2.2");

        var outcome = await harness.QueryAsync("www.example.com", DnsResourceRecordType.A);

        Assert.Equal(["www.example.com", "www.example.com"], outcome.AnswerNames);
    }

    [Fact]
    public async Task AnswerContainingOtherStackRecords_OnlyQueriedTypeIsReplaced()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.DualStack(maxIpv4AddressesPerDomain: 2));

        harness.Server.SetUpstream(
            "example.com",
            DnsMessages.A("example.com", "1.1.1.1"),
            DnsMessages.Aaaa("example.com", "2001:db8::1"),
            DnsMessages.A("example.com", "2.2.2.2")
        );

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([DnsResourceRecordType.A, DnsResourceRecordType.A], outcome.AnswerTypes);
        Assert.Equal([IPAddress.Parse("198.18.0.0"), IPAddress.Parse("198.18.0.1")], outcome.Addresses);
        Assert.Equal([IPAddress.Parse("1.1.1.1"), IPAddress.Parse("2.2.2.2")], harness.IpMap.RealAddresses);
    }
}
