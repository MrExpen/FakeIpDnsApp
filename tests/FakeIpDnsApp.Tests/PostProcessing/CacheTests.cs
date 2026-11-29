using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.PostProcessing;

/// <summary>
/// Кэш фейковых адресов: подменённый ответ кладётся в кэш DNS-сервера, а повторный запрос
/// того же домена получает тот же фейковый адрес и не тратит новый из пула.
/// </summary>
public sealed class CacheTests
{
    [Fact]
    public async Task ReplacedResponse_IsPutIntoServerCache()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        var cached = Assert.Single(harness.Server.Cache.CachedResponses);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], DnsMessages.AddressValues(cached));
        Assert.Equal("example.com", cached.Question[0].Name);
        Assert.True(cached.IsResponse);
    }

    [Fact]
    public async Task RepeatedQueryForSameDomain_ReusesCachedFakeAddress()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var first = await harness.QueryAsync("example.com", DnsResourceRecordType.A);
        var second = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], first.Addresses);
        Assert.Equal(first.Addresses, second.Addresses);

        // повторный запрос сервер уже отдаёт из кэша, приложение его не меняет
        Assert.True(second.IsUnchanged);
        Assert.Single(harness.IpMap.Attempts);
        Assert.Equal(1, harness.Server.Cache.CacheResponseCount);
    }

    [Fact]
    public async Task RepeatedQueries_NeverCostMoreThanOneAddressPerDomain()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        for (var i = 0; i < 5; i++)
        {
            var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

            Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
        }

        Assert.Single(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task AnswerAlreadyContainingFakeAddress_IsReturnedAsIs()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var first = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        // сервер прислал уже подменённый ответ (например он лежит в его кэше)
        var second = await harness.QueryAsync(
            "example.com",
            DnsResourceRecordType.A,
            forcedAnswer: first.Result!.Answer
        );

        Assert.True(second.IsUnchanged);
        Assert.Same(second.ServerResponse, second.Result);
        Assert.Equal([IPAddress.Parse("198.18.0.0")], second.Addresses);
        Assert.Single(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task AnswerWithFakeAndRealAddresses_IsReturnedAsIs()
    {
        // проверка "ответ уже фейковый" срабатывает по любой записи из диапазона
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(maxIpv4AddressesPerDomain: 3));

        var outcome = await harness.QueryAsync(
            "example.com",
            DnsResourceRecordType.A,
            forcedAnswer:
            [
                DnsMessages.A("example.com", "198.18.0.7"),
                DnsMessages.A("example.com", "203.0.113.10")
            ]
        );

        Assert.True(outcome.IsUnchanged);
        Assert.Equal(
            [IPAddress.Parse("198.18.0.7"), IPAddress.Parse("203.0.113.10")],
            outcome.Addresses
        );
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task CachedFakeAddress_IsNotReissuedToAnotherDomain()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("www.example.com", "1.1.1.1");
        harness.SetUpstreamIpv4("other.example.com", "2.2.2.2");

        var www = await harness.QueryAsync("www.example.com", DnsResourceRecordType.A);
        var other = await harness.QueryAsync("other.example.com", DnsResourceRecordType.A);
        var wwwAgain = await harness.QueryAsync("www.example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], www.Addresses);
        Assert.Equal([IPAddress.Parse("198.18.0.1")], other.Addresses);
        Assert.Equal([IPAddress.Parse("198.18.0.0")], wwwAgain.Addresses);
        Assert.Equal(2, harness.IpMap.AttemptCount);
    }

    [Fact]
    public async Task Ipv6FakeAddress_IsCachedTheSameWay()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv6());

        harness.SetUpstreamIpv6("example.com", "2001:db8::1234");

        var first = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);
        var second = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);

        Assert.Equal([IPAddress.Parse("fc00::10")], first.Addresses);
        Assert.Equal(first.Addresses, second.Addresses);
        Assert.True(second.IsUnchanged);
        Assert.Single(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task BothStacksOfOneDomain_AreCachedSeparately()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.DualStack());

        harness.SetUpstreamBothStacks("example.com", ["93.184.216.34"], ["2001:db8::1234"]);

        var ipv4 = await harness.QueryAsync("example.com", DnsResourceRecordType.A);
        var ipv6 = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);
        var ipv4Again = await harness.QueryAsync("example.com", DnsResourceRecordType.A);
        var ipv6Again = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], ipv4Again.Addresses);
        Assert.Equal([IPAddress.Parse("fc00::10")], ipv6Again.Addresses);
        Assert.True(ipv4Again.IsUnchanged);
        Assert.True(ipv6Again.IsUnchanged);
        Assert.Equal(2, harness.IpMap.AttemptCount);
        Assert.Equal([IPAddress.Parse("198.18.0.0"), IPAddress.Parse("fc00::10")], harness.IpMap.FakeAddresses);
        Assert.NotEmpty(ipv4.Answer);
        Assert.NotEmpty(ipv6.Answer);
    }

    [Fact]
    public async Task CacheDisabled_FakeResponseIsNotCachedAndNextQueryTakesNextAddress()
    {
        // reuseMappings выключен намеренно: тест про то, что приложение не кэширует ответ в DNS-кэш, а
        // не про повторное использование маппинга. С хранилищем маппингов второй запрос того же
        // реального адреса получил бы свой же фейковый адрес, см. MappingReuseTests.
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(cache: false, reuseMappings: false));

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var first = await harness.QueryAsync("example.com", DnsResourceRecordType.A);
        var second = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], first.Addresses);
        Assert.Equal([IPAddress.Parse("198.18.0.1")], second.Addresses);
        Assert.Empty(harness.Server.Cache.CachedResponses);
    }

    [Fact]
    public async Task WhenServerCacheDropsAnswer_RingGivesTheNextAddress()
    {
        // тот же смысл, что у CacheDisabled_...: без хранилища маппингов ответ кольца следующий
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(reuseMappings: false));

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var first = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        harness.ClearCache();

        var second = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], first.Addresses);
        Assert.Equal([IPAddress.Parse("198.18.0.1")], second.Addresses);
        Assert.Equal(2, harness.IpMap.AttemptCount);
    }

    [Fact]
    public async Task UnchangedResponse_IsNotPutIntoServerCacheByApp()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("other.org", "93.184.216.34");

        await harness.QueryAsync("other.org", DnsResourceRecordType.A);

        Assert.Empty(harness.Server.Cache.CachedResponses);
    }

    [Fact]
    public async Task CachedIpv4Answer_DoesNotServeIpv6QueryOfSameDomain()
    {
        // кэш разбирается по типу запроса: фейковые A не отвечают на AAAA, AAAA подменяется своим пулом
        using var harness = await AppHarness.CreateAsync(TestConfigs.DualStack());

        harness.SetUpstreamBothStacks("example.com", ["93.184.216.34"], ["2001:db8::1234"]);

        await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        var ipv6 = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);

        Assert.False(ipv6.IsUnchanged);
        Assert.Equal([IPAddress.Parse("fc00::10")], ipv6.Addresses);
    }
}
