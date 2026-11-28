using System.Net;
using System.Threading.Tasks;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.PostProcessing;

/// <summary>
/// Сопоставление домена запроса со списком доменов конфига: домены из списка подменяются,
/// всё остальное уходит клиенту как есть, без расхода адресов из пула.
/// </summary>
public sealed class DomainMatchingTests
{
    [Fact]
    public async Task ListedDomain_IsReplacedWithAddressFromRange()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4("""["example.com"]"""));

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.False(outcome.IsUnchanged);
        Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
        Assert.Equal(["example.com"], outcome.AnswerNames);
        Assert.Equal([DnsResourceRecordType.A], outcome.AnswerTypes);
        Assert.Equal(DnsResponseCode.NoError, outcome.Result!.RCODE);

        // маппинг фейковый -> реальный уехал бэкенду
        Assert.Equal([IPAddress.Parse("198.18.0.0")], harness.IpMap.FakeAddresses);
        Assert.Equal([IPAddress.Parse("93.184.216.34")], harness.IpMap.RealAddresses);
    }

    [Theory]
    [InlineData("www.example.com")]
    [InlineData("a.b.example.com")]
    [InlineData("deep.sub.sub.example.com")]
    public async Task SubdomainOfListedDomain_IsReplaced(string domain)
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4("""["example.com"]"""));

        harness.SetUpstreamIpv4(domain, "93.184.216.34");

        var outcome = await harness.QueryAsync(domain, DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
        Assert.Equal([domain], outcome.AnswerNames);
    }

    [Theory]
    [InlineData("other.org")]
    [InlineData("notexample.com")]
    [InlineData("example.com.evil.net")]
    [InlineData("example.co")]
    [InlineData("exampl.com")]
    public async Task DomainOutsideList_IsNotReplaced(string domain)
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4("""["example.com"]"""));

        harness.SetUpstreamIpv4(domain, "203.0.113.10");

        var outcome = await harness.QueryAsync(domain, DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Same(outcome.ServerResponse, outcome.Result);
        Assert.Equal([IPAddress.Parse("203.0.113.10")], outcome.Addresses);
        Assert.Empty(harness.IpMap.Attempts); // адресов из пула не потрачено
    }

    [Fact]
    public async Task ListedTopLevelDomain_MatchesAnyDomainBelowIt()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4("""["com"]"""));

        harness.SetUpstreamIpv4("anything.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("anything.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
    }

    [Fact]
    public async Task QueryClassNotIn_IsNotReplaced()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A, queryClass: DnsClass.CH);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Theory]
    [InlineData(DnsResourceRecordType.TXT)]
    [InlineData(DnsResourceRecordType.MX)]
    [InlineData(DnsResourceRecordType.CNAME)]
    [InlineData(DnsResourceRecordType.PTR)]
    [InlineData(DnsResourceRecordType.SOA)]
    [InlineData(DnsResourceRecordType.ANY)]
    public async Task QueryTypeOtherThanAddress_IsNotReplaced(DnsResourceRecordType type)
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", type);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Theory]
    [InlineData(DnsResponseCode.NxDomain)]
    [InlineData(DnsResponseCode.ServerFailure)]
    [InlineData(DnsResponseCode.Refused)]
    [InlineData(DnsResponseCode.FormatError)]
    public async Task ResponseWithError_IsNotReplaced(DnsResponseCode rcode)
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        var outcome = await harness.QueryAsync(
            "example.com",
            DnsResourceRecordType.A,
            forcedAnswer: [DnsMessages.A("example.com", "93.184.216.34")],
            forcedRcode: rcode
        );

        Assert.True(outcome.IsUnchanged);
        Assert.Equal(rcode, outcome.Result!.RCODE);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task ResponseWithoutAnswer_IsNotReplaced()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        var outcome = await harness.QueryAsync(
            "example.com",
            DnsResourceRecordType.A,
            forcedAnswer: DnsMessages.NoAnswers
        );

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(outcome.Answer);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Theory]
    [InlineData(DnsOpcode.ServerStatusRequest)]
    [InlineData(DnsOpcode.Update)]
    [InlineData(DnsOpcode.Notify)]
    public async Task RequestOtherThanStandardQuery_IsNotReplaced(DnsOpcode opcode)
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A, opcode: opcode);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task DomainOfDifferentCase_IsReplacedByDefault()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4("""["example.com"]"""));

        harness.SetUpstreamIpv4("EXAMPLE.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("EXAMPLE.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
    }

    [Fact]
    public async Task IgnoreCaseDisabled_DomainOfDifferentCase_IsNotReplaced()
    {
        var config = TestConfigs.Config(TestConfigs.Range("""["example.com"]"""), ignoreCase: false);
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("EXAMPLE.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("EXAMPLE.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task EmptyDomainsList_RangeIsNotUsedForMatching()
    {
        // configs[] без доменов и без источников в сопоставлении не участвует: подмены нет ни для какого
        // домена (так же это описано в README и docs/domain-sources.md).
        var config = TestConfigs.Config(TestConfigs.Range("""[]"""));
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task DisabledConfigElement_DomainsAreNotReplaced()
    {
        var config = TestConfigs.Config(TestConfigs.Range("""["example.com"]""", disabled: true));
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task DisabledConfigElement_DoesNotBlockNextConfigForSameDomain()
    {
        // выключенный элемент конфига пропускается, домен достаётся следующему элементу
        var config = TestConfigs.Config(
            TestConfigs.Range("""["example.com"]""", ipv4Range: "10.0.0.1-10.0.0.9", disabled: true) + ", " +
            TestConfigs.Range("""["example.com"]""", ipv4Range: "172.16.0.1-172.16.0.9")
        );
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("172.16.0.1")], outcome.Addresses);
    }

    [Fact]
    public async Task EveryDomain_TakesRangeOfItsOwnConfigElement()
    {
        var config = TestConfigs.Config(
            TestConfigs.Range("""["one.com"]""", ipv4Range: "10.0.0.1-10.0.0.9") + ", " +
            TestConfigs.Range("""["two.com"]""", ipv4Range: "172.16.0.1-172.16.0.9")
        );
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("one.com", "1.1.1.1");
        harness.SetUpstreamIpv4("two.com", "2.2.2.2");

        var first = await harness.QueryAsync("one.com", DnsResourceRecordType.A);
        var second = await harness.QueryAsync("two.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("10.0.0.1")], first.Addresses);
        Assert.Equal([IPAddress.Parse("172.16.0.1")], second.Addresses);
    }

    [Fact]
    public async Task DomainListedInTwoConfigs_TakesRangeOfTheFirstOne()
    {
        var config = TestConfigs.Config(
            TestConfigs.Range("""["example.com"]""", ipv4Range: "10.0.0.1-10.0.0.9") + ", " +
            TestConfigs.Range("""["example.com"]""", ipv4Range: "172.16.0.1-172.16.0.9")
        );
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("10.0.0.1")], outcome.Addresses);
    }

    [Fact]
    public async Task ConfigWithoutRanges_IsIgnoredAndDomainIsNotReplaced()
    {
        // элемент configs[] без обоих диапазонов не создаётся, домены из него никчему не привязаны
        var config = TestConfigs.Config(TestConfigs.Range("""["example.com"]""", ipv4Range: null, ipv6Range: null));
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.IpMap.Attempts);
    }
}
