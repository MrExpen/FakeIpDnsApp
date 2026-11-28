using System;
using System.Net;
using System.Threading.Tasks;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.PostProcessing;

/// <summary>
/// Сбой бэкенда маппинга: запрос не доходит до клиента, а выданные адреса возвращаются в пул
/// и выдаются следующему запросу заново.
/// </summary>
public sealed class IpMapFailureTests
{
    [Fact]
    public async Task MappingFailure_PropagatesExceptionToDnsServer()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        var task = Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Application.PostProcessAsync(
                DnsMessages.Request("example.com", DnsResourceRecordType.A),
                harness.ClientEndpoint,
                harness.Protocol,
                harness.Server.GetResponseFor(DnsMessages.Request("example.com", DnsResourceRecordType.A))
            )
        );

        var exception = await task;

        Assert.Equal("nft is unavailable", exception.Message);
        Assert.Single(harness.IpMap.Attempts);
        Assert.True(harness.IpMap.Attempts[0].Failed);
    }

    [Fact]
    public async Task MappingFailure_ReturnsAllocatedAddressesToPool()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        harness.IpMap.FailWith = new InvalidOperationException("agent unavailable");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.QueryAsync("example.com", DnsResourceRecordType.A)
        );

        harness.IpMap.FailWith = null;
        var retried = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        // адрес не "сгорел": кольцо откатилось на начало аренды
        Assert.Equal([IPAddress.Parse("198.18.0.0")], retried.Addresses);
        Assert.Equal([IPAddress.Parse("198.18.0.0")], harness.IpMap.Attempts[^1].FakeAddresses);
    }

    [Fact]
    public async Task MappingFailure_ReturnsWholeMultiAddressLeaseToPool()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 3));

        harness.SetUpstreamIpv4("example.com", "1.1.1.1", "2.2.2.2", "3.3.3.3");

        harness.IpMap.FailWith = new InvalidOperationException("agent unavailable");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.QueryAsync("example.com", DnsResourceRecordType.A)
        );

        harness.IpMap.FailWith = null;
        var retried = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal(
            [IPAddress.Parse("198.18.0.0"), IPAddress.Parse("198.18.0.1"), IPAddress.Parse("198.18.0.2")],
            retried.Addresses
        );
    }

    [Fact]
    public async Task MappingFailure_LeavesNothingInServerCache()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("agent unavailable");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.QueryAsync("example.com", DnsResourceRecordType.A)
        );

        Assert.Empty(harness.Server.Cache.CachedResponses);
    }

    [Fact]
    public async Task RepeatedFailures_DoNotDrainAddressRange()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("agent unavailable");

        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => harness.QueryAsync("example.com", DnsResourceRecordType.A)
            );
        }

        harness.IpMap.FailWith = null;
        var succeeded = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        // после пяти неудачных попыток пул всё ещё на начале диапазона
        Assert.Equal([IPAddress.Parse("198.18.0.0")], succeeded.Addresses);
    }

    [Fact]
    public async Task FailureForOneDomain_DoesNotAffectAnotherDomain()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4("""["a.example.com", "b.example.com"]"""));

        harness.SetUpstreamIpv4("a.example.com", "1.1.1.1");
        harness.SetUpstreamIpv4("b.example.com", "2.2.2.2");

        harness.IpMap.FailWith = new InvalidOperationException("agent unavailable");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.QueryAsync("a.example.com", DnsResourceRecordType.A)
        );

        harness.IpMap.FailWith = null;
        var b = await harness.QueryAsync("b.example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], b.Addresses);
    }

    [Fact]
    public async Task MappingIsCreatedWithFakeAndRealAddressPairs()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 2));

        harness.SetUpstreamIpv4("example.com", "1.1.1.1", "2.2.2.2");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        var attempt = Assert.Single(harness.IpMap.Attempts);
        Assert.False(attempt.Failed);
        Assert.Equal(2, outcome.Answer.Count);
        Assert.Equal(
            [IPAddress.Parse("198.18.0.0"), IPAddress.Parse("198.18.0.1")],
            attempt.FakeAddresses
        );
        Assert.Equal([IPAddress.Parse("1.1.1.1"), IPAddress.Parse("2.2.2.2")], attempt.RealAddresses);
    }
}
