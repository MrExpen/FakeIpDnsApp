using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DnsServerCore.ApplicationCommon;
using FakeIpDnsApp.Allocators;
using FakeIpDnsApp.DomainSources;
using FakeIpDnsApp.Extensions;
using FakeIpDnsApp.Services;
using TechnitiumLibrary;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;

namespace FakeIpDnsApp;

public sealed class App : IDnsApplication, IDnsPostProcessor
{
    private static readonly JsonDocumentOptions JsonParseOptions = new()
        { CommentHandling = JsonCommentHandling.Skip };

    private IDnsServer DnsServer = null!;

    private bool Disabled;
    private bool Cache;

    private IIpMap? IpMap;

    private bool IgnoreCase;
    private uint MaxTtl;

    /// <summary>
    /// Текущий снимок доменов: подменяется одной ссылкой (<see cref="Volatile.Write{T}(ref T?, T)"/>),
    /// читается <see cref="TryGetRangeConfig"/> без локов.
    /// </summary>
    private DomainSnapshot Snapshot = DomainSnapshot.Empty;

    /// <summary>Фоновый цикл обновления списков доменов; null, если у конфигов своих источников нет.</summary>
    private DomainSourceUpdater? DomainSources;

    /// <summary>Загрузчик источника; null - обычный HTTP. Тесты подменяют его фейковым до InitializeAsync.</summary>
    private IDomainSourceDownloader? DomainDownloader = null;

    /// <summary>Поколение текущего обновителя: запоздалый снапшот от уже освобождённого цикла отбрасывается.</summary>
    private int SnapshotGeneration;

    public Task InitializeAsync(IDnsServer dnsServer, string? config)
    {
        DnsServer = dnsServer;

        using var jsonDocument = JsonDocument.Parse(config!, JsonParseOptions);
        var jsonConfig = jsonDocument.RootElement;

        var ipv4AllocatorFactory = new Ipv4AllocatorFactory();
        var ipv6AllocatorFactory = new Ipv6AllocatorFactory();

        foreach (var rangeConfig in Snapshot.Configs)
        {
            ipv4AllocatorFactory.TryAdd(rangeConfig.Ipv4Allocator);
            ipv6AllocatorFactory.TryAdd(rangeConfig.Ipv6Allocator);
        }

        Disabled = jsonConfig.GetPropertyValue("disabled", false);
        Cache = jsonConfig.GetPropertyValue("cache", true);

        // gRPC-агент удалён полностью: маппинг делает только локальный nft. Ключ проверяется до
        // создания IpMap: dnsApp.config из предыдущих версий не должен остаться работать молча без
        // маппинга, а неудачное перечитывание конфига не должно выбрасывать уже работающий IpMap.
        if (jsonConfig.TryGetProperty("grpcAgentAddress", out _))
        {
            throw new NotSupportedException(
                "grpcAgentAddress is no longer supported: mapping works only through the local nft. Remove the key from dnsApp.config.");
        }

        IpMap?.Dispose();

        IpMap = new LocalNftIpMap(
            jsonConfig.GetPropertyValue("logging", false) ? new DnsServerLogger(dnsServer) : NullLogger.Instance,
            jsonConfig.GetPropertyValue("ipv4TableName", "vpn"),
            jsonConfig.GetPropertyValue("ipv6TableName", "vpn"),
            jsonConfig.GetPropertyValue("ipv4MapName", "fakeip_map"),
            jsonConfig.GetPropertyValue("ipv6MapName", "fakeip6_map")
        );

        MaxTtl = jsonConfig.GetPropertyValue("maxTtl", 3600u);
        IgnoreCase = jsonConfig.GetPropertyValue("ignoreCase", true);

        // ключи загрузки списков читаются до Dispose() прежнего IpMap: конфиг с плохим значением не должен
        // выбрасывать уже работающий маппинг - той же логикой, что и проверка grpcAgentAddress выше
        var domainOptions = DomainSourceOptions.Read(jsonConfig, dnsServer.ApplicationFolder);
        ILogger domainLogger = jsonConfig.GetPropertyValue("logging", false)
            ? new DnsServerLogger(dnsServer)
            : NullLogger.Instance;

        var configs = new List<RangeConfig>();
        var sourceConfigs = new List<DomainSourceConfig>();

        foreach (var rangeConfig in jsonConfig.GetProperty("configs").EnumerateArray())
        {
            if (rangeConfig.GetPropertyValue("disabled", false))
            {
                continue;
            }

            var parsedConfig = new RangeConfig(
                ipv4AllocatorFactory.Create(rangeConfig.GetPropertyValue("ipV4Range", null)),
                ipv6AllocatorFactory.Create(rangeConfig.GetPropertyValue("ipV6Range", null)),
                rangeConfig.GetPropertyValue("maxIpv4AddressesPerDomain", 1),
                rangeConfig.GetPropertyValue("maxIpv6AddressesPerDomain", 1)
            );

            if (parsedConfig is { Ipv4Configured: false, Ipv6Configured: false })
            {
                continue;
            }

            var sourceConfig = DomainSourceConfig.Read(rangeConfig, rangeConfig.ReadArray("domains"), domainLogger);

            // диапазон участвует в сопоставлении, если у него есть статические домены либо свои источники
            if (!sourceConfig.HasDomains)
            {
                continue;
            }

            configs.Add(parsedConfig);
            sourceConfigs.Add(sourceConfig);
        }

        // прежний цикл обновления освобождается до создания нового: двух фоновых циклов быть не должно
        DomainSources?.Dispose();
        DomainSources = null;

        var generation = Volatile.Read(ref SnapshotGeneration) + 1;
        Volatile.Write(ref SnapshotGeneration, generation);

        if (sourceConfigs.Exists(x => x.HasSources))
        {
            // загрузчик по умолчанию резолвит имя источника через сам сервер (DirectQueryAsync) и берёт
            // прокси и режим IPv6 из его настроек; тесты подменяют его фейковым через DomainDownloader
            var downloader = DomainDownloader ?? new DefaultDomainSourceDownloader(dnsServer, domainOptions.TimeoutSeconds);

            var updater = new DomainSourceUpdater(
                domainOptions,
                configs,
                sourceConfigs,
                IgnoreCase,
                domainLogger,
                downloader,
                publish: snapshot =>
                {
                    // снапшот от обновителя, которого уже заменили, текущим быть не должен
                    if (Volatile.Read(ref SnapshotGeneration) == generation)
                    {
                        Volatile.Write(ref Snapshot, snapshot);
                    }
                },
                // fetchViaFakeRange: за списком идём на фейковый адрес источника, а пару фейковый -> реальный
                // в map создаёт само приложение - без неё правила nft ничего не транслируют
                fakeRange: domainOptions.FetchViaFakeRange
                    ? new FakeRangeGateway(dnsServer, () => IpMap!, MaxTtl, domainOptions.TimeoutSeconds)
                    : null
            );

            // InitializeAsync сеть не ждёт: списки берутся с диска, фоновый цикл догонит их обновлением
            DomainSources = updater;
            updater.LoadFromDisk();
            updater.Start();
        }
        else
        {
            Volatile.Write(
                ref Snapshot,
                DomainSnapshotBuilder.Build(configs, sourceConfigs, null, null, IgnoreCase, domainOptions.MaxDomains, domainLogger));
        }

        return Task.CompletedTask;
    }

    public async Task<DnsDatagram?> PostProcessAsync(
        DnsDatagram request,
        IPEndPoint remoteEp,
        DnsTransportProtocol protocol,
        DnsDatagram response
    )
    {
        if (Disabled)
        {
            return response;
        }

        var question = request.Question[0];
        var domain = question.Name;

        if (question.Class != DnsClass.IN ||
            response.OPCODE != DnsOpcode.StandardQuery ||
            response.RCODE != DnsResponseCode.NoError ||
            response.Answer.Count == 0 ||
            question.Type is
                not DnsResourceRecordType.A and
                not DnsResourceRecordType.AAAA ||
            !TryGetRangeConfig(domain, out var config))
        {
            return response;
        }

        IReadOnlyList<DnsResourceRecord> answers;

        // Hack for CNAME
        if (Cache && response.Answer.Any(x => x.RDATA is DnsCNAMERecordData))
        {
            var allCachedRecords = await DnsServer.DirectQueryAsync(
                new DnsQuestionRecord(domain, DnsResourceRecordType.ANY, question.Class)
            );

            var answersFromCache = allCachedRecords.Answer.Where(x => x.Type == question.Type).ToArray();

            var isIpv4FromFakeRange = answersFromCache.Length != 0 &&
                                      question.Type == DnsResourceRecordType.A &&
                                      config.Ipv4Configured &&
                                      answersFromCache.Any(x =>
                                          config.Ipv4Allocator!.RangeContains((x.RDATA as DnsARecordData)!
                                              .Address));

            var isIpv6FromFakeRange = answersFromCache.Length != 0 &&
                                      question.Type == DnsResourceRecordType.AAAA &&
                                      config.Ipv6Configured &&
                                      answersFromCache.Any(x =>
                                          config.Ipv6Allocator!.RangeContains((x.RDATA as DnsAAAARecordData)!
                                              .Address));

            if (isIpv4FromFakeRange || isIpv6FromFakeRange)
            {
                return new DnsDatagram(response.Identifier, true, request.OPCODE,
                    false, response.Truncation, request.RecursionDesired,
                    request.RecursionAvailable,
                    false, false, DnsResponseCode.NoError, request.Question,
                    answersFromCache);
            }
        }

        switch (question.Type)
        {
            // If response is already FakeIp range. Cache path
            case DnsResourceRecordType.A when config.Ipv4Configured &&
                                              response.Answer
                                                  .Select(x => x.RDATA)
                                                  .OfType<DnsARecordData>()
                                                  .Any(x => config.Ipv4Allocator!.RangeContains(x.Address)):
                return response;
            // If response is already FakeIp range. Cache path
            case DnsResourceRecordType.AAAA when config.Ipv6Configured &&
                                                 response.Answer
                                                     .Select(x => x.RDATA)
                                                     .OfType<DnsAAAARecordData>()
                                                     .Any(x => config.Ipv6Allocator!.RangeContains(x.Address)):
                return response;

            case DnsResourceRecordType.A when config.Ipv4Configured:
                var aRecords = response.Answer
                    .Select(x => new { Record = x.RDATA as DnsARecordData, Ttl = x.TTL })
                    .Where(x => x.Record is not null)
                    .TakeIfNotZero(config.MaxIpv4AddressesPerDomain)
                    .ToArray();

                if (aRecords.Length == 0)
                {
                    // в ответе нет ни одной A-записи (например, только CNAME): подменять нечего,
                    // иначе клиент получил бы NOERROR с пустым ANSWER
                    return response;
                }

                var leaseIpv4 = await AllocateAndMapIpAddress(
                    config.Ipv4Allocator!,
                    aRecords.Select(x => x.Record!.Address),
                    MaxTtl
                );

                answers =
                [
                    .. leaseIpv4.Zip(aRecords)
                        .Select(zip => new DnsResourceRecord(
                            domain,
                            DnsResourceRecordType.A,
                            DnsClass.IN,
                            Math.Min(zip.Second.Ttl, MaxTtl),
                            new DnsARecordData(zip.First)))
                ];

                break;

            case DnsResourceRecordType.AAAA when config.Ipv6Configured:
                var aaaaRecords = response.Answer
                    .Select(x => new { Record = x.RDATA as DnsAAAARecordData, Ttl = x.TTL })
                    .Where(x => x.Record is not null)
                    .TakeIfNotZero(config.MaxIpv6AddressesPerDomain)
                    .ToArray();

                if (aaaaRecords.Length == 0)
                {
                    // та же причина, что и для A: пустая аренда дала бы пустой ответ
                    return response;
                }

                var leaseIpv6 = await AllocateAndMapIpAddress(
                    config.Ipv6Allocator!,
                    aaaaRecords.Select(x => x.Record!.Address),
                    MaxTtl
                );

                answers =
                [
                    .. leaseIpv6.Zip(aaaaRecords)
                        .Select(zip => new DnsResourceRecord(
                            domain,
                            DnsResourceRecordType.AAAA,
                            DnsClass.IN,
                            Math.Min(zip.Second.Ttl, MaxTtl),
                            new DnsAAAARecordData(zip.First)))
                ];

                break;

            default: return response;
        }

        var result = new DnsDatagram(response.Identifier, response.IsResponse, response.OPCODE,
            response.AuthoritativeAnswer, response.Truncation, response.RecursionDesired,
            response.RecursionAvailable,
            response.AuthenticData, response.CheckingDisabled, response.RCODE, response.Question, answers);

        if (Cache)
        {
            DnsServer.DnsCache.CacheResponse(result);
        }

        return result;
    }

    private bool TryGetRangeConfig(string domain, [MaybeNullWhen(false)] out RangeConfig rangeConfig)
    {
        // снимок целиком (словарь плюс диапазоны) подменяется одной ссылкой, поэтому чтение согласовано
        return Volatile.Read(ref Snapshot).TryGetRangeConfig(domain, out rangeConfig);
    }

    private async Task<IpLease<TUnit>> AllocateAndMapIpAddress<TUnit>(
        BaseIpAllocator<TUnit> allocator,
        IEnumerable<IPAddress> readIp,
        uint ttl,
        CancellationToken cancellationToken = default
    ) where TUnit : struct, IBinaryInteger<TUnit>
    {
        var realIpArray = readIp.ToArray();
        var lease = allocator.Allocate((uint)realIpArray.Length);

        try
        {
            var mappings = lease.Zip(realIpArray)
                .Select(x => new KeyValuePair<IPAddress, IPAddress>(x.First, x.Second))
                .ToArray();

            await IpMap!.CreateMappingsAsync(mappings, ttl, cancellationToken);
        }
        catch
        {
            // Маппинг не создан, значит адреса никому не отдали: пробуем вернуть их в пул.
            // Вернутся только те, что никто не успел арендовать после нас.
            allocator.TryReturn(lease);
            throw;
        }

        return lease;
    }

    public void Dispose()
    {
        DomainSources?.Dispose();
        IpMap?.Dispose();
    }

    public string Description => "Allocate ip for resources in fake range.";
}