using System;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using FakeIpDnsApp.Services;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.PostProcessing;

/// <summary>
/// Разбор dnsApp.config: корневые ключи, выбор бэкенда маппинга, поведение при перечитывании конфига
/// и ошибки конфига.
/// </summary>
public sealed class ConfigTests
{
    [Fact]
    public async Task DisabledApp_ReturnsServerResponseUnchanged()
    {
        var config = TestConfigs.Config(TestConfigs.Range(), disabled: true);
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Equal([IPAddress.Parse("93.184.216.34")], outcome.Addresses);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task ConfigReloadWithDisabledFalse_ResumesReplacement()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Config(TestConfigs.Range(), disabled: true));

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var disabled = await harness.QueryAsync("example.com", DnsResourceRecordType.A);
        Assert.True(disabled.IsUnchanged);

        await harness.InitializeAsync(TestConfigs.Config(TestConfigs.Range(), disabled: false));

        var enabled = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], enabled.Addresses);
    }

    [Fact]
    public async Task ConfigReload_KeepsPositionOfAddressRing()
    {
        // перечитывание конфига переиспользует аллокатор: кольцо не начинается заново
        var config = TestConfigs.Ipv4("""["a.example.com", "b.example.com"]""");
        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("a.example.com", "1.1.1.1");
        harness.SetUpstreamIpv4("b.example.com", "2.2.2.2");

        var before = await harness.QueryAsync("a.example.com", DnsResourceRecordType.A);

        await harness.InitializeAsync(config);

        var after = await harness.QueryAsync("b.example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], before.Addresses);
        Assert.Equal([IPAddress.Parse("198.18.0.1")], after.Addresses);
    }

    [Fact]
    public async Task ConfigReload_DisposesIpMapOfPreviousConfig()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        Assert.False(harness.IpMap.IsDisposed);

        await harness.InitializeAsync(TestConfigs.Ipv4(ipv4Range: "198.19.0.0-198.19.0.255"));

        Assert.True(harness.IpMap.IsDisposed);
    }

    [Fact]
    public async Task DisposeOfApp_DisposesIpMap()
    {
        var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.Dispose();

        Assert.True(harness.IpMap.IsDisposed);
    }

    [Fact]
    public async Task GrpcAgentAddress_ThrowsNotSupported()
    {
        // gRPC-агент удалён: конфиг из 4.2.x с этим ключом должен падать, а не молча остаться без маппинга
        using var app = new App();
        var server = new FakeDnsServer();

        var config = TestConfigs.Config(TestConfigs.Range(), grpcAgentAddress: "http://127.0.0.1:5000");

        var exception = await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await app.InitializeAsync(server, config));

        Assert.Contains("grpcAgentAddress", exception.Message);
        Assert.Null(AppHarness.PeekIpMap(app));
    }

    [Fact]
    public async Task GrpcAgentAddressOfAnyValue_ThrowsNotSupported()
    {
        // пустое значение тоже legacy-ключ: его нужно убрать из конфига целиком
        using var app = new App();
        var server = new FakeDnsServer();

        var config = TestConfigs.Config(TestConfigs.Range(), grpcAgentAddress: "");

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await app.InitializeAsync(server, config));
    }

    [Fact]
    public async Task GrpcAgentAddressDoesNotBreakWorkingIpMap()
    {
        // неудачное перечитывание конфига не должно выбрасывать IpMap, который уже работает
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        var config = TestConfigs.Config(TestConfigs.Range(), grpcAgentAddress: "http://127.0.0.1:5000");

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await harness.InitializeAsync(config));

        Assert.False(harness.IpMap.IsDisposed);
    }

    [Fact]
    public async Task NoBackendKeys_SelectsLocalNftIpMapBackend()
    {
        using var app = new App();
        var server = new FakeDnsServer();

        await app.InitializeAsync(server, TestConfigs.Ipv4());

        Assert.IsType<LocalNftIpMap>(AppHarness.PeekIpMap(app));
    }

    [Fact]
    public async Task EmptyConfigsArray_ReplacesNothing()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Config(""));

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.True(outcome.IsUnchanged);
        Assert.Empty(harness.IpMap.Attempts);
    }

    [Fact]
    public async Task JsonCommentsInConfig_AreAllowed()
    {
        // App парсит конфиг с JsonCommentHandling.Skip
        var config = """
            {
                // maxTtl ограничивает TTL ответа
                "maxTtl": 60,
                "cache": true,
                "configs": [
                    {
                        "domains": ["example.com"],
                        "ipV4Range": "198.18.0.0-198.18.0.255"
                    }
                ]
            }
            """;
        using var harness = await AppHarness.CreateAsync(config);

        harness.Server.SetUpstream("example.com", DnsMessages.A("example.com", "1.1.1.1", ttl: 9999));

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], outcome.Addresses);
        Assert.Equal([60u], outcome.AnswerTtls);
    }

    [Fact]
    public async Task InvalidRangeInConfig_ThrowsOnInitialize()
    {
        var config = TestConfigs.Config(TestConfigs.Range(ipv4Range: "not-a-range"));
        using var app = new App();

        await Assert.ThrowsAsync<FormatException>(async () =>
            await app.InitializeAsync(new FakeDnsServer(), config));
    }

    [Fact]
    public async Task RangeBiggerThanAllocatorLimit_ThrowsOnInitialize()
    {
        // /1 = 2^31 адресов - на один больше лимита BaseIpAllocator.MaxRangeSize
        var config = TestConfigs.Config(TestConfigs.Range(ipv4Range: "0.0.0.0/1"));
        using var app = new App();

        var exception = await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await app.InitializeAsync(new FakeDnsServer(), config));

        Assert.Contains("too big", exception.Message);
    }

    [Fact]
    public async Task InvalidConfigJson_ThrowsOnInitialize()
    {
        using var app = new App();

        await Assert.ThrowsAnyAsync<JsonException>(async () =>
            await app.InitializeAsync(new FakeDnsServer(), "{ not a json }"));
    }

    [Fact]
    public void DnsServerLogger_WritesIntoDnsServerLog()
    {
        var server = new FakeDnsServer();
        var logger = new DnsServerLogger(server);

        logger.WriteLog("create mapping");

        Assert.Equal(["create mapping"], server.LogMessages);
    }
}
