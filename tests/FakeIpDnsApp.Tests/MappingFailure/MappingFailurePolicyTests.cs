using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FakeIpDnsApp.Tests.Support;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using Xunit;

namespace FakeIpDnsApp.Tests.MappingFailure;

/// <summary>
/// Ключ <c>onMappingFailure</c>: что получает клиент, когда фейковый адрес для ответа создать не удалось.
///
/// Проверяется и главное: без ключа в конфиге приложение отказывает (SERVFAIL), а не отдаёт реальный адрес
/// и не выбрасывает исключение из пост-процессора.
///
/// Домен, которого нет ни в одном <c>configs[].domains[]</c>, к этим режимам не относится: он обслуживается
/// штатно и без подмены.
/// </summary>
public sealed class MappingFailurePolicyTests
{
    [Fact]
    public async Task MappingFailureWithoutKeyInConfig_AnswersServFail()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal(DnsResponseCode.ServerFailure, outcome.Rcode);
        Assert.Empty(outcome.Answer);
        Assert.DoesNotContain(IPAddress.Parse("93.184.216.34"), outcome.Addresses);

        // попытка маппинга была и не удалась
        Assert.Single(harness.IpMap.Attempts);
        Assert.True(harness.IpMap.Attempts[0].Failed);

        // отказ не попадает в кэш сервера: следующий запрос снова попытается подменить
        Assert.Empty(harness.Server.Cache.CachedResponses);
    }

    [Fact]
    public async Task MappingFailureWithoutKeyInConfig_WritesOneLogLineAboutTheRangeAndDomain()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        var failures = FailureLogs(harness.LogMessages);

        Assert.Single(failures);
        Assert.Contains("example.com", failures[0]);
        Assert.Contains("198.18.0.0", failures[0]);
        Assert.Contains("nft is unavailable", failures[0]);
        Assert.Contains("killSwitch", failures[0]);
    }

    [Fact]
    public async Task KillSwitchInConfig_AnswersServFail()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(onMappingFailure: "killSwitch"));

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal(DnsResponseCode.ServerFailure, outcome.Rcode);
        Assert.Empty(outcome.Addresses);
    }

    [Fact]
    public async Task Passthrough_AnswersRealAddressAndLogsIt()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4(onMappingFailure: "passthrough"));

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal(DnsResponseCode.NoError, outcome.Rcode);
        Assert.Equal([IPAddress.Parse("93.184.216.34")], outcome.Addresses);

        var failures = FailureLogs(harness.LogMessages);

        Assert.Single(failures);
        Assert.Contains("passthrough", failures[0]);
        Assert.Contains("the client got the real address", failures[0]);

        // и этот ответ не кэшируется: подмены в нём нет
        Assert.Empty(harness.Server.Cache.CachedResponses);
    }

    [Fact]
    public async Task GroupKeyOverridesTheGlobalKey()
    {
        var config = TestConfigs.Config(
            TestConfigs.Range("""["a.example.com"]""", onMappingFailure: "killSwitch") + ", " +
            TestConfigs.Range("""["b.example.com"]""", ipv4Range: "198.19.0.0-198.19.0.255"),
            onMappingFailure: "passthrough");

        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("a.example.com", "1.1.1.1");
        harness.SetUpstreamIpv4("b.example.com", "2.2.2.2");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        var killed = await harness.QueryAsync("a.example.com", DnsResourceRecordType.A);
        var passed = await harness.QueryAsync("b.example.com", DnsResourceRecordType.A);

        Assert.Equal(DnsResponseCode.ServerFailure, killed.Rcode);
        Assert.Equal(DnsResponseCode.NoError, passed.Rcode);
        Assert.Equal([IPAddress.Parse("2.2.2.2")], passed.Addresses);
    }

    [Fact]
    public async Task GroupWithoutKeyTakesTheGlobalKey()
    {
        var config = TestConfigs.Config(
            TestConfigs.Range("""["example.com"]"""),
            onMappingFailure: "passthrough");

        using var harness = await AppHarness.CreateAsync(config);

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("93.184.216.34")], outcome.Addresses);
    }

    [Fact]
    public async Task UnknownValueOfTheGlobalKey_FailsInitialization()
    {
        var config = TestConfigs.Ipv4(onMappingFailure: "servfail");

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            async () => await new App().InitializeAsync(new FakeDnsServer(), config));

        Assert.Contains("onMappingFailure", exception.Message);
        Assert.Contains("servfail", exception.Message);
    }

    [Fact]
    public async Task UnknownValueOfTheGroupKey_FailsInitialization()
    {
        var config = TestConfigs.Config(
            TestConfigs.Range(TestConfigs.ExampleDomains, onMappingFailure: "passtrough"));

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            async () => await new App().InitializeAsync(new FakeDnsServer(), config));

        Assert.Contains("configs[0].onMappingFailure", exception.Message);
        Assert.Contains("passtrough", exception.Message);
    }

    [Fact]
    public async Task MappingStoreFullWithoutKeyInConfig_AnswersServFail()
    {
        // maxEntries = 1: хранилище помнит одну пару, второй реальный адрес этого диапазона запомнить уже
        // некуда, хотя адрес из пула был отдан и маппинг в nft создан
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4("""["a.example.com", "b.example.com"]""", maxEntries: 1));

        harness.SetUpstreamIpv4("a.example.com", "1.1.1.1");
        harness.SetUpstreamIpv4("b.example.com", "2.2.2.2");

        var first = await harness.QueryAsync("a.example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], first.Addresses);

        var overflow = await harness.QueryAsync("b.example.com", DnsResourceRecordType.A);

        Assert.Equal(DnsResponseCode.ServerFailure, overflow.Rcode);

        // адрес всё же ушёл в маппинг: кольцо сдвинулось на следующий адрес диапазона
        Assert.Equal([IPAddress.Parse("198.18.0.1")], harness.IpMap.Attempts[^1].FakeAddresses);

        var failures = FailureLogs(harness.LogMessages);

        Assert.Single(failures);
        Assert.Contains("mapping store is full", failures[0]);
    }

    [Fact]
    public async Task MappingStoreFullWithPassthrough_AnswersRealAddress()
    {
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(
                """["a.example.com", "b.example.com"]""",
                maxEntries: 1,
                onMappingFailure: "passthrough"));

        harness.SetUpstreamIpv4("a.example.com", "1.1.1.1");
        harness.SetUpstreamIpv4("b.example.com", "2.2.2.2");

        await harness.QueryAsync("a.example.com", DnsResourceRecordType.A);
        var overflow = await harness.QueryAsync("b.example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("2.2.2.2")], overflow.Addresses);
        Assert.Contains(FailureLogs(harness.LogMessages), m => m.Contains("mapping store is full"));
    }

    [Fact]
    public async Task WithoutReuseMappings_OnlyTheBackendFailureIsAFailure()
    {
        // reuseMappings = false: хранилище не используется, переполнения хранилища быть не может;
        // маппинг каждого запроса создаётся заново
        using var harness = await AppHarness.CreateAsync(
            TestConfigs.Ipv4(
                """["a.example.com", "b.example.com"]""",
                maxEntries: 1,
                reuseMappings: false));

        harness.SetUpstreamIpv4("a.example.com", "1.1.1.1");
        harness.SetUpstreamIpv4("b.example.com", "2.2.2.2");

        var first = await harness.QueryAsync("a.example.com", DnsResourceRecordType.A);
        var second = await harness.QueryAsync("b.example.com", DnsResourceRecordType.A);

        Assert.Equal([IPAddress.Parse("198.18.0.0")], first.Addresses);
        Assert.Equal([IPAddress.Parse("198.18.0.1")], second.Addresses);
        Assert.Empty(FailureLogs(harness.LogMessages));
    }

    [Fact]
    public async Task ServFailForIpv6Answer_AnswersServFailToo()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv6());

        harness.SetUpstreamIpv6("example.com", "2001:db8::34");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.AAAA);

        Assert.Equal(DnsResponseCode.ServerFailure, outcome.Rcode);
        Assert.DoesNotContain(IPAddress.Parse("2001:db8::34"), outcome.Addresses);
    }

    [Fact]
    public async Task DomainOutsideEveryRange_IsNotAMappingFailure()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        // домен не подпадает ни под один configs[].domains[]: подмены нет, и это не неудача маппинга
        harness.SetUpstreamIpv4("unrelated.org", "93.184.216.34");

        var outcome = await harness.QueryAsync("unrelated.org", DnsResourceRecordType.A);

        Assert.Equal(DnsResponseCode.NoError, outcome.Rcode);
        Assert.True(outcome.IsUnchanged);
        Assert.Equal([IPAddress.Parse("93.184.216.34")], outcome.Addresses);
        Assert.Empty(harness.IpMap.Attempts);
        Assert.Empty(FailureLogs(harness.LogMessages));
    }

    [Fact]
    public async Task RepeatedFailuresOfOneRange_AreLoggedOnce()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        for (var i = 0; i < 10; i++)
        {
            var outcome = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

            Assert.Equal(DnsResponseCode.ServerFailure, outcome.Rcode);
        }

        Assert.Single(FailureLogs(harness.LogMessages));
    }

    [Fact]
    public async Task FailureDoesNotStopAnsweringAfterTheBackendRecovers()
    {
        using var harness = await AppHarness.CreateAsync(TestConfigs.Ipv4());

        harness.SetUpstreamIpv4("example.com", "93.184.216.34");
        harness.IpMap.FailWith = new InvalidOperationException("nft is unavailable");

        var failed = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        Assert.Equal(DnsResponseCode.ServerFailure, failed.Rcode);

        harness.IpMap.FailWith = null;

        var recovered = await harness.QueryAsync("example.com", DnsResourceRecordType.A);

        // адрес не «сгорел»: кольцо откатилось на начало аренды
        Assert.Equal([IPAddress.Parse("198.18.0.0")], recovered.Addresses);
    }

    /// <summary>Строки журнала именно о неудачном маппинге: другие предупреждения приложения их не считают.</summary>
    private static IReadOnlyList<string> FailureLogs(IReadOnlyList<string> messages)
    {
        return [.. messages.Where(m => m.Contains("mapping failed"))];
    }
}
