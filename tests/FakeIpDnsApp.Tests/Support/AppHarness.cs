using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using FakeIpDnsApp.Mapping;
using FakeIpDnsApp.Services;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Каркас тестов post-процессора: настоящее приложение <see cref="App"/> с фейковым DNS-сервером
/// и фейковым <see cref="IIpMap"/> вместо локального nft.
///
/// IIpMap подменяется записью в приватное поле App.IpMap сразу после InitializeAsync: тесты не требуют
/// nft (это Linux), но проходят через весь реальный код приложения.
/// </summary>
public sealed class AppHarness : IDisposable
{
    private static readonly FieldInfo IpMapField =
        typeof(App).GetField("IpMap", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException(
            "у App нет приватного поля IpMap: каркас тестов разошёлся с App.");

    private static readonly FieldInfo ConfigsField =
        typeof(App).GetField("Configs", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException(
            "у App нет приватного поля Configs: каркас тестов разошёлся с App.");

    public App Application { get; }

    public FakeDnsServer Server { get; }

    /// <summary>Тот самый map, который приложение использует вместо nft.</summary>
    public FakeIpMap IpMap { get; }

    public IPEndPoint ClientEndpoint { get; } = new(IPAddress.Parse("10.20.0.5"), 40000);

    public DnsTransportProtocol Protocol => DnsTransportProtocol.Udp;

    private readonly List<QueryOutcome> Queries = [];

    public IReadOnlyList<QueryOutcome> QueriesHistory => Queries;

    private AppHarness()
    {
        Application = new App();
        Server = new FakeDnsServer();
        IpMap = new FakeIpMap();
    }

    public static async Task<AppHarness> CreateAsync(string config)
    {
        var harness = new AppHarness();
        await harness.InitializeAsync(config);

        return harness;
    }

    /// <summary>Перечитать конфиг так же, как это делает DNS-сервер, и снова подменить IIpMap.</summary>
    public async Task InitializeAsync(string config)
    {
        await Application.InitializeAsync(Server, config);

        IpMapField.SetValue(Application, IpMap);
    }

    /// <summary>Какой IIpMap приложение выбрало по конфигy (до подмены тестовым).</summary>
    public static IIpMap? PeekIpMap(App application)
    {
        return (IIpMap?)IpMapField.GetValue(application);
    }

    public void SetUpstreamIpv4(string domain, params string[] addresses)
    {
        Server.SetUpstream(domain, [.. addresses.Select(x => DnsMessages.A(domain, x))]);
    }

    public void SetUpstreamIpv6(string domain, params string[] addresses)
    {
        Server.SetUpstream(domain, [.. addresses.Select(x => DnsMessages.Aaaa(domain, x))]);
    }

    /// <summary>Ответ "извне" и для A, и для AAAA - как у домена с обоими стеками.</summary>
    public void SetUpstreamBothStacks(string domain, string[] ipv4Addresses, string[] ipv6Addresses)
    {
        Server.SetUpstream(domain,
            [
                .. ipv4Addresses.Select(x => DnsMessages.A(domain, x)),
                .. ipv6Addresses.Select(x => DnsMessages.Aaaa(domain, x))
            ]);
    }

    public void ClearCache()
    {
        Server.Cache.Clear();
    }

    /// <summary>
    /// Прогнать запрос через post-процессор. Ответ сервера берётся из его кэша, иначе из upstream,
    /// иначе NXDOMAIN. <paramref name="forcedAnswer"/> позволяет подставить конкретный ответ сервера
    /// (например уже фейковый или с CNAME), минуя кэш.
    /// </summary>
    public async Task<QueryOutcome> QueryAsync(
        string domain,
        DnsResourceRecordType type,
        DnsClass queryClass = DnsClass.IN,
        DnsOpcode opcode = DnsOpcode.StandardQuery,
        IReadOnlyList<DnsResourceRecord>? forcedAnswer = null,
        DnsResponseCode forcedRcode = DnsResponseCode.NoError
    )
    {
        var request = DnsMessages.Request(domain, type, queryClass, opcode);

        var response = forcedAnswer is null
            ? Server.GetResponseFor(request)
            : DnsMessages.Response(request, forcedRcode, forcedAnswer);

        var result = await Application.PostProcessAsync(request, ClientEndpoint, Protocol, response);

        var outcome = new QueryOutcome(request, response, result);
        Queries.Add(outcome);

        return outcome;
    }

    public Task<QueryOutcome> QueryIpv4Async(string domain, params string[] upstreamAddresses)
    {
        SetUpstreamIpv4(domain, upstreamAddresses);

        return QueryAsync(domain, DnsResourceRecordType.A);
    }

    public Task<QueryOutcome> QueryIpv6Async(string domain, params string[] upstreamAddresses)
    {
        SetUpstreamIpv6(domain, upstreamAddresses);

        return QueryAsync(domain, DnsResourceRecordType.AAAA);
    }

    public void Dispose()
    {
        Application.Dispose();
    }

    /// <summary>Строки, которые приложение написало в лог DNS-сервера.</summary>
    public IReadOnlyList<string> LogMessages => Server.LogMessages;

    /// <summary>Хранилища маппингов IPv4 текущего конфига: по одному на каждый диапазон.</summary>
    public IReadOnlyList<Ipv4MappingStore> Ipv4Stores => GetStores<Ipv4MappingStore>("Ipv4Store");

    /// <summary>Хранилища маппингов IPv6 текущего конфига: по одному на каждый диапазон.</summary>
    public IReadOnlyList<Ipv6MappingStore> Ipv6Stores => GetStores<Ipv6MappingStore>("Ipv6Store");

    private IReadOnlyList<TStore> GetStores<TStore>(string propertyName)
    {
        var configs = ConfigsField.GetValue(Application) as System.Collections.IEnumerable
            ?? throw new InvalidOperationException(
                "App.Configs не читается: по всей видимости, приложение не инициализировано.");

        var stores = new List<TStore>();

        foreach (var rangeConfig in configs)
        {
            var store = rangeConfig!.GetType().GetProperty(propertyName)?.GetValue(rangeConfig);

            if (store is not null)
            {
                stores.Add((TStore)store);
            }
        }

        return stores;
    }
}
