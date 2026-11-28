using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using FakeIpDnsApp.Allocators;
using FakeIpDnsApp.DomainSources;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.DomainSources;

/// <summary>
/// <see cref="FakeRangeGateway"/> - чем именно приложение заменяет себя в режиме <c>fetchViaFakeRange</c>:
/// разрешение имени источника сервером, аренда адреса из диапазона источника и пара
/// фейковый → реальный в map.
///
/// DNS-сервер и бэкенд маппинга подменены (<see cref="FakeDnsServer"/>, <see cref="FakeIpMap"/>), сам gateway
/// настоящий.
/// </summary>
public sealed class FakeRangeGatewayTests
{
    private readonly FakeDnsServer Server = new();
    private readonly FakeIpMap IpMap = new();

    [Fact]
    public async Task RealAnswerGivesFakeAddressAndMappingIntoMap()
    {
        Server.SetUpstream("lists.example.org", DnsMessages.A("lists.example.org", "93.184.216.34"));

        var range = DomainSourceTestKit.Range();
        var gateway = Gateway();

        var address = await gateway.GetFakeAddressAsync("lists.example.org", range, default);

        // адрес взят из кольца того же аллокатора, что отдаёт клиентам фейковый IP
        Assert.Equal("198.18.0.0", address);
        Assert.Equal(
            [new KeyValuePair<IPAddress, IPAddress>(
                IPAddress.Parse("198.18.0.0"),
                IPAddress.Parse("93.184.216.34"))],
            IpMap.Mappings);
        Assert.Equal([3600u], IpMap.Ttls);
    }

    [Fact]
    public async Task NameIsResolvedDirectlyByServerNotThroughPostProcessing()
    {
        Server.SetUpstream("lists.example.org", DnsMessages.A("lists.example.org", "93.184.216.34"));

        await Gateway().GetFakeAddressAsync("lists.example.org", DomainSourceTestKit.Range(), default);

        // разрешение имени источника идёт DirectQueryAsync: он не проходит через PostProcessAsync,
        // поэтому приложение не подменяет себе адрес источника
        var question = Assert.Single(Server.DirectQueries);

        Assert.Equal("lists.example.org", question.Name);
        Assert.Equal(DnsResourceRecordType.A, question.Type);
    }

    [Fact]
    public async Task AnswerAlreadyFromFakeRangeIsReusedWithoutNewMapping()
    {
        // сервер отвечает уже фейковым адресом: значит его выдавало приложение, и пара в map есть
        Server.SetUpstream("lists.example.org", DnsMessages.A("lists.example.org", "198.18.0.37"));

        var range = DomainSourceTestKit.Range();

        var address = await Gateway().GetFakeAddressAsync("lists.example.org", range, default);

        Assert.Equal("198.18.0.37", address);
        Assert.Equal(0, IpMap.AttemptCount);

        // кольцо не потрачено: следующий клиент получает первый адрес диапазона
        Assert.Equal("198.18.0.0", range.Ipv4Allocator!.Allocate()[0].ToString());
    }

    [Fact]
    public async Task Ipv6OnlyRangeResolvesAaaaAndMapsIt()
    {
        // адрес вне фейкового диапазона: значит он реальный, и пару в map создаём мы
        Server.SetUpstream("lists.example.org", DnsMessages.Aaaa("lists.example.org", "2001:db8::5"));

        var range = new RangeConfig(
            null,
            new Ipv6AllocatorFactory().Create("fc00::/122"),
            1,
            1);

        var address = await Gateway().GetFakeAddressAsync("lists.example.org", range, default);

        Assert.NotNull(address);
        Assert.True(range.Ipv6Allocator!.RangeContains(IPAddress.Parse(address!)));
        Assert.Equal(
            [new KeyValuePair<IPAddress, IPAddress>(
                IPAddress.Parse(address!),
                IPAddress.Parse("2001:db8::5"))],
            IpMap.Mappings);
    }

    [Fact]
    public async Task Ipv4RangeWinsOverAaaaAnswer()
    {
        Server.SetUpstream(
            "lists.example.org",
            DnsMessages.A("lists.example.org", "93.184.216.34"),
            DnsMessages.Aaaa("lists.example.org", "2001:db8::5"));

        var range = new RangeConfig(
            DomainSourceTestKit.Range().Ipv4Allocator,
            new Ipv6AllocatorFactory().Create("fc00::/122"),
            1,
            1);

        var address = await Gateway().GetFakeAddressAsync("lists.example.org", range, default);

        Assert.Equal("198.18.0.0", address);
    }

    [Fact]
    public async Task NxDomainAnswerGivesNoFakeAddress()
    {
        var address = await Gateway().GetFakeAddressAsync("absent.example.org", DomainSourceTestKit.Range(), default);

        Assert.Null(address);
        Assert.Equal(0, IpMap.AttemptCount);
    }

    [Fact]
    public async Task AnswerWithoutAddressRecordGivesNoFakeAddress()
    {
        Server.SetUpstream(
            "lists.example.org",
            DnsMessages.Cname("lists.example.org", "other.example.org"));

        var address = await Gateway().GetFakeAddressAsync("lists.example.org", DomainSourceTestKit.Range(), default);

        // подменять нечего: адресной записи нет, адрес не арендуется
        Assert.Null(address);
        Assert.Equal(0, IpMap.AttemptCount);
    }

    [Fact]
    public async Task MappingFailureThrowsAndReturnsAddressIntoPool()
    {
        Server.SetUpstream("lists.example.org", DnsMessages.A("lists.example.org", "93.184.216.34"));
        IpMap.FailWith = new InvalidOperationException("nft add element failed");

        var range = DomainSourceTestKit.Range();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Gateway().GetFakeAddressAsync("lists.example.org", range, default));

        // маппинга нет, значит адрес никому не отдали: его получает следующий клиент
        Assert.Equal("198.18.0.0", range.Ipv4Allocator!.Allocate()[0].ToString());
    }

    private FakeRangeGateway Gateway()
    {
        return new FakeRangeGateway(Server, () => IpMap, 3600u, 5);
    }
}
