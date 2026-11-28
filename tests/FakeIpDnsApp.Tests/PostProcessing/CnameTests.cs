using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.PostProcessing;

/// <summary>
/// Ответы с CNAME: подменяются только A/AAAA записи, сама CNAME из ответа уходит,
/// а уже выданные фейковые адреса возвращаются из кэша сервера без нового расхода пула.
/// </summary>
public sealed class CnameTests
{
    [Fact]
    public async Task AnswerWithCname_IsReplacedByIpv4RecordsOnly()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 2));

        harness.Server.SetUpstream(
            "cdn.example.com",
            DnsMessages.Cname("cdn.example.com", "cdn.jsdelivr.net"),
            DnsMessages.A("cdn.example.com", "104.16.10.10"),
            DnsMessages.A("cdn.example.com", "104.16.11.10")
        );

        var outcome = await harness.QueryAsync("cdn.example.com", DnsResourceRecordType.A);

        Assert.Equal(
            [IPAddress.Parse("198.18.0.0"), IPAddress.Parse("198.18.0.1")],
            outcome.Addresses
        );
        Assert.DoesNotContain(DnsResourceRecordType.CNAME, outcome.AnswerTypes);
        Assert.Equal([DnsResourceRecordType.A, DnsResourceRecordType.A], outcome.AnswerTypes);
        // записи остаются named по запрошенному домену, а не по цели CNAME
        Assert.Equal(["cdn.example.com", "cdn.example.com"], outcome.AnswerNames);
        Assert.Equal([IPAddress.Parse("104.16.10.10"), IPAddress.Parse("104.16.11.10")], harness.IpMap.RealAddresses);
    }

    [Fact]
    public async Task AnswerWithCname_Ipv6Query_IsReplacedByIpv6RecordsOnly()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv6(maxIpv6AddressesPerDomain: 2));

        harness.Server.SetUpstream(
            "cdn.example.com",
            DnsMessages.Cname("cdn.example.com", "cdn.jsdelivr.net"),
            DnsMessages.Aaaa("cdn.example.com", "2001:db8::1"),
            DnsMessages.Aaaa("cdn.example.com", "2001:db8::2")
        );

        var outcome = await harness.QueryAsync("cdn.example.com", DnsResourceRecordType.AAAA);

        Assert.Equal(
            [IPAddress.Parse("fc00::10"), IPAddress.Parse("fc00::11")],
            outcome.Addresses
        );
        Assert.DoesNotContain(DnsResourceRecordType.CNAME, outcome.AnswerTypes);
    }

    [Fact]
    public async Task AnswerWithCname_LooksUpServerCacheWithTypeAny()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.Server.SetUpstream(
            "cdn.example.com",
            DnsMessages.Cname("cdn.example.com", "cdn.jsdelivr.net"),
            DnsMessages.A("cdn.example.com", "104.16.10.10")
        );

        await harness.QueryAsync("cdn.example.com", DnsResourceRecordType.A);

        var question = Assert.Single(harness.Server.DirectQueries);

        Assert.Equal("cdn.example.com", question.Name);
        Assert.Equal(DnsResourceRecordType.ANY, question.Type);
        Assert.Equal(DnsClass.IN, question.Class);
    }

    [Fact]
    public async Task AnswerWithCnameAndCachedFakeAddresses_ReturnsCachedAddressesAndAllocatesNothing()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 2));

        harness.Server.SetUpstream(
            "cdn.example.com",
            DnsMessages.Cname("cdn.example.com", "cdn.jsdelivr.net"),
            DnsMessages.A("cdn.example.com", "104.16.10.10"),
            DnsMessages.A("cdn.example.com", "104.16.11.10")
        );

        var first = await harness.QueryAsync("cdn.example.com", DnsResourceRecordType.A);

        Assert.Single(harness.IpMap.Attempts); // одна попытка на два адреса

        // сервер снова отдаёт ответ с CNAME (например CNAME протух, а адреса ещё в кэше)
        var second = await harness.QueryAsync(
            "cdn.example.com",
            DnsResourceRecordType.A,
            forcedAnswer: harness.Server.GetAnswer("cdn.example.com", DnsResourceRecordType.ANY)
        );

        Assert.Equal(first.Addresses, second.Addresses);
        Assert.DoesNotContain(DnsResourceRecordType.CNAME, second.AnswerTypes);
        Assert.Equal([DnsResourceRecordType.A, DnsResourceRecordType.A], second.AnswerTypes);
        Assert.True(second.Result!.IsResponse);
        Assert.Equal(DnsResponseCode.NoError, second.Result.RCODE);

        // новых адресов не потрачено
        Assert.Single(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task AnswerWithCnameOnly_IsNotReplacedAndKeepsCname()
    {
        // подменять нечего: в ответе нет адресов, и клиент получает исходный NOERROR с CNAME
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.Server.SetUpstream("cdn.example.com", DnsMessages.Cname("cdn.example.com", "cdn.jsdelivr.net"));

        var outcome = await harness.QueryAsync("cdn.example.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Equal([DnsResourceRecordType.CNAME], outcome.AnswerTypes);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task CachedFakeAddressesOfOtherStack_DoNotAnswerCnameQuery()
    {
        // в кэше только фейковые A, а запрос AAAA с CNAME: ветка кэша не подходит, идёт подмена из IPv6-пула
        using var harness = await AppHarness.CreateAsync(TestConfigs.DualStack());

        harness.Server.SetUpstream(
            "cdn.example.com",
            DnsMessages.Cname("cdn.example.com", "cdn.jsdelivr.net"),
            DnsMessages.A("cdn.example.com", "104.16.10.10"),
            DnsMessages.Aaaa("cdn.example.com", "2001:db8::1")
        );

        var ipv4 = await harness.QueryAsync("cdn.example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], ipv4.Addresses);

        var ipv6 = await harness.QueryAsync(
            "cdn.example.com",
            DnsResourceRecordType.AAAA,
            forcedAnswer:
            [
                DnsMessages.Cname("cdn.example.com", "cdn.jsdelivr.net"),
                DnsMessages.Aaaa("cdn.example.com", "2001:db8::1")
            ]
        );

        Assert.Equal([IPAddress.Parse("fc00::10")], ipv6.Addresses);
    }

    [Fact]
    public async Task CacheDisabled_AnswerWithCname_IsReplacedWithoutLookingIntoServerCache()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(cache: false));

        harness.Server.SetUpstream(
            "cdn.example.com",
            DnsMessages.Cname("cdn.example.com", "cdn.jsdelivr.net"),
            DnsMessages.A("cdn.example.com", "104.16.10.10")
        );

        var outcome = await harness.QueryAsync("cdn.example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
        Assert.DoesNotContain(DnsResourceRecordType.CNAME, outcome.AnswerTypes);
        Assert.Empty(harness.Server.DirectQueries);
    }

    [Fact]
    public async Task AnswerWithCnameForDomainOutsideList_IsNotTouched()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4("""["other.com"]"""));

        harness.Server.SetUpstream(
            "cdn.example.com",
            DnsMessages.Cname("cdn.example.com", "cdn.jsdelivr.net"),
            DnsMessages.A("cdn.example.com", "104.16.10.10")
        );

        var outcome = await harness.QueryAsync("cdn.example.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.Server.DirectQueries);
        Assert.Empty(harness.IpMap.Attempts);
    }
}
