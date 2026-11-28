using System.Net;
using System.Threading.Tasks;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.PostProcessing;

/// <summary>
/// TTL подменённых записей: он не больше maxTtl из конфига, но и не больше TTL самой записи из ответа.
/// maxTtl отдельно уезжает бэкенду маппинга.
/// </summary>
public sealed class TtlTests
{
    [Fact]
    public async Task UpstreamTtlLowerThanMaxTtl_IsKept()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxTtl: 3600));

        harness.Server.SetUpstream("example.com", DnsMessages.A("example.com", "93.184.216.34", ttl: 60));

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([60u], outcome.AnswerTtls);
    }

    [Fact]
    public async Task UpstreamTtlHigherThanMaxTtl_IsCappedToMaxTtl()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxTtl: 3600));

        harness.Server.SetUpstream("example.com", DnsMessages.A("example.com", "93.184.216.34", ttl: 86400));

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([3600u], outcome.AnswerTtls);
    }

    [Fact]
    public async Task EveryReplacedRecord_GetItsOwnCappedTtl()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 3, maxTtl: 3600));

        harness.Server.SetUpstream(
            "example.com",
            DnsMessages.A("example.com", "1.1.1.1", ttl: 30),
            DnsMessages.A("example.com", "2.2.2.2", ttl: 120),
            DnsMessages.A("example.com", "3.3.3.3", ttl: 99999)
        );

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([30u, 120u, 3600u], outcome.AnswerTtls);
    }

    [Fact]
    public async Task MaxTtlNotConfigured_DefaultsTo3600()
    {
        var config = TestConfigs.Config(
            TestConfigs.Range(TestConfigs.ExampleDomains, maxIpv4AddressesPerDomain: 1),
            maxTtl: null
        );
        using var harness = await AppHarness.CreateAsync(config);

        harness.Server.SetUpstream("example.com", DnsMessages.A("example.com", "1.1.1.1", ttl: 99999));

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        // в конфиге нет maxTtl -> берётся значение по умолчанию из App
        Assert.Equal([3600u], outcome.AnswerTtls);
        Assert.Equal([3600u], harness.IpMap.Ttls);
    }

    [Fact]
    public async Task MaxTtl_IsPassedToIpMapBackend()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxTtl: 120));

        harness.SetUpstreamIpv4("example.com", "1.1.1.1");

        await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([120u], harness.IpMap.Ttls);
    }

    [Fact]
    public async Task Ipv6Records_AreCappedByMaxTtlToo()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv6(maxTtl: 300));

        harness.Server.SetUpstream("example.com", DnsMessages.Aaaa("example.com", "2001:db8::1", ttl: 7200));

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);

        Assert.Equal([IPAddress.Parse("fc00::10")], outcome.Addresses);
        Assert.Equal([300u], outcome.AnswerTtls);
    }

    [Fact]
    public async Task CachedAnswer_KeepsItsCappedTtlOnRepeatedQuery()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxTtl: 3600));

        harness.Server.SetUpstream("example.com", DnsMessages.A("example.com", "1.1.1.1", ttl: 45));

        var first = await harness.QueryAsync("example.com", DnsResourceRecordType.A);
        var second = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([45u], first.AnswerTtls);
        Assert.Equal([45u], second.AnswerTtls);
    }

    [Fact]
    public async Task TtlOfUnchangedResponse_IsNotTouched()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxTtl: 10));

        harness.Server.SetUpstream("other.org", DnsMessages.A("other.org", "1.1.1.1", ttl: 9999));

        var outcome = await harness.QueryAsync("other.org", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Equal([9999u], outcome.AnswerTtls);
    }
}
