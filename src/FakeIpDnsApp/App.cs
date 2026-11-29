using System;
using System.Collections.Frozen;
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
using FakeIpDnsApp.Extensions;
using FakeIpDnsApp.Mapping;
using FakeIpDnsApp.MappingFailure;
using FakeIpDnsApp.Services;
using TechnitiumLibrary;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;

namespace FakeIpDnsApp;

public sealed class App : IDnsApplication, IDnsPostProcessor
{
    private static readonly JsonDocumentOptions JsonParseOptions = new()
        { CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Время жизни записи маппинга по умолчанию, если <c>mappingTimeout</c> в конфиге нет.</summary>
    private const uint DefaultMappingTimeout = 3600U;

    /// <summary>
    /// Значение <c>gc_interval</c> по умолчанию: как часто ядро вычищает из <c>nft</c>-карты записи, у
    /// которых истёк <c>timeout</c>. Таблицу создаёт оператор, приложение её не видит, поэтому интервал
    /// приходится указывать в конфиге.
    /// </summary>
    private const uint DefaultGcInterval = 30U;

    /// <summary>
    /// Запас (<c>returnSafetyMargin</c>) по умолчанию, с которым возвращают адрес в пул после истечения
    /// его записи. Он нужен потому, что ядро вычищает карту не мгновенно, а раз в <c>gc_interval</c>
    /// (запись может пережить свою метку на целый интервал), TTL ответа клиенту тикает от момента
    /// доставки ответа, а не от момента создания записи, и часы сервера и клиента не совпадают точно.
    /// </summary>
    private const uint DefaultReturnSafetyMargin = 300U;

    private IDnsServer DnsServer = null!;

    private bool Disabled;
    private bool Cache;

    private IIpMap? IpMap;

    private bool IgnoreCase;
    private uint MaxTtl;

    private bool ReuseMappings;
    private bool ReturnExpiredAddresses;
    private uint MappingTimeout;
    private uint GcInterval;
    private uint ReturnSafetyMargin;

    /// <summary>Режим при неудачном маппинге по умолчанию для всех диапазонов (корень конфига).</summary>
    private MappingFailurePolicy FailurePolicy = MappingFailurePolicyConfig.Default;

    private MappingFailureReporter Failures = null!;

    private FrozenDictionary<string, int> DomainToRange = null!;
    private FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> Lookup;

    private List<RangeConfig> Configs = null!;

    // Хранилища маппинга живут по ranges: перечитывание конфига не должно сбрасывать уже выданные пары,
    // как не сбрасывается кольцо аллокатора адресов.
    private Dictionary<IPAddressRange, Ipv4MappingStore> Ipv4Stores = new();
    private Dictionary<IPAddressRange, Ipv6MappingStore> Ipv6Stores = new();

    public Task InitializeAsync(IDnsServer dnsServer, string? config)
    {
        DnsServer = dnsServer;

        using var jsonDocument = JsonDocument.Parse(config!, JsonParseOptions);
        var jsonConfig = jsonDocument.RootElement;

        var ipv4AllocatorFactory = new Ipv4AllocatorFactory();
        var ipv6AllocatorFactory = new Ipv6AllocatorFactory();

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (Configs is not null)
        {
            foreach (var rangeConfig in Configs)
            {
                ipv4AllocatorFactory.TryAdd(rangeConfig.Ipv4Allocator);
                ipv6AllocatorFactory.TryAdd(rangeConfig.Ipv6Allocator);
            }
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

        MappingTimeout = jsonConfig.GetPropertyValue("mappingTimeout", DefaultMappingTimeout);

        if (MappingTimeout == 0U)
        {
            throw new NotSupportedException(
                "mappingTimeout must be greater than 0: it is the lifetime of every fake ip mapping.");
        }

        GcInterval = jsonConfig.GetPropertyValue("gcInterval", DefaultGcInterval);
        ReturnSafetyMargin = jsonConfig.GetPropertyValue("returnSafetyMargin", DefaultReturnSafetyMargin);
        ReuseMappings = jsonConfig.GetPropertyValue("reuseMappings", true);
        ReturnExpiredAddresses = jsonConfig.GetPropertyValue("returnExpiredAddresses", false);

        // Режим при неудачном маппинге: корень конфига задаёт значение по умолчанию, элемент configs[]
        // переопределяет его для своей группы доменов.
        FailurePolicy = MappingFailurePolicyConfig.ReadGlobal(jsonConfig);

        // Неудачный маппинг пишется в журнал всегда и при passthrough, и при killSwitch: logging относится
        // к строкам nft, а оператор должен видеть и отказ, и отдачу реального адреса.
        Failures = new MappingFailureReporter(new DnsServerLogger(dnsServer));

        var maxEntries = jsonConfig.GetPropertyValue("maxEntries", MappingCapacityPlanner.DefaultMaxEntries);
        var memoryLimit = jsonConfig.GetPropertyValue("mappingMemoryLimitBytes", MappingCapacityPlanner.DefaultMemoryBudgetBytes);

        CheckAddressReturning(MaxTtl, MappingTimeout, GcInterval, ReturnSafetyMargin);

        var setups = ReadRangeSetups(jsonConfig, ipv4AllocatorFactory, ipv6AllocatorFactory);

        // Ёмкость хранилища ограничена и размером фейкового диапазона, и бюджетом памяти: слишком
        // крупный конфиг не роняет приложение, а ограничивается до максимальной влезшей ёмкости.
        var requests = setups.Select(x => new RangeCapacityRequest(
            GetAddressCount(x.Ipv4Allocator),
            GetAddressCount(x.Ipv6Allocator))).ToArray();

        var plan = MappingCapacityPlanner.Plan(
            maxEntries,
            requests,
            MappingCapacityPlanner.DefaultShardCount,
            memoryLimit);

        if (plan.WasClamped)
        {
            WriteWarning(
                $"maxEntries: requested {plan.RequestedEntries} entries, set {plan.Entries}: " +
                $"mapping stores will take {plan.Bytes} bytes of {plan.BudgetBytes} limit.");
        }

        var recycleDelay = GetRecycleDelaySeconds(ReturnExpiredAddresses, MappingTimeout, GcInterval, ReturnSafetyMargin);

        var ipv4Stores = new Dictionary<IPAddressRange, Ipv4MappingStore>(Ipv4Stores.Count);
        var ipv6Stores = new Dictionary<IPAddressRange, Ipv6MappingStore>(Ipv6Stores.Count);

        var configs = new List<RangeConfig>();
        var dictionary = IgnoreCase
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, int>();

        foreach (var setup in setups)
        {
            var ipv4Store = setup.Ipv4Allocator is null
                ? null
                : GetStore(ipv4Stores, Ipv4Stores, setup.Ipv4Allocator, plan.Entries, recycleDelay,
                    (capacity, timeout, recycling, delay) => new Ipv4MappingStore(capacity, timeout, recycling, delay));

            var ipv6Store = setup.Ipv6Allocator is null
                ? null
                : GetStore(ipv6Stores, Ipv6Stores, setup.Ipv6Allocator, plan.Entries, recycleDelay,
                    (capacity, timeout, recycling, delay) => new Ipv6MappingStore(capacity, timeout, recycling, delay));

            configs.Add(new RangeConfig(
                setup.Ipv4Allocator,
                setup.Ipv6Allocator,
                setup.MaxIpv4AddressesPerDomain,
                setup.MaxIpv6AddressesPerDomain,
                ipv4Store,
                ipv6Store,
                setup.OnMappingFailure));

            foreach (var domain in setup.Domains)
            {
                dictionary.TryAdd(domain, configs.Count - 1);
            }
        }

        Configs = configs;

        // хранилища диапазонов, которых больше нет в конфиге, забываются
        Ipv4Stores = ipv4Stores;
        Ipv6Stores = ipv6Stores;

        DomainToRange = IgnoreCase
            ? dictionary.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)
            : dictionary.ToFrozenDictionary();

        Lookup = DomainToRange.GetAlternateLookup<ReadOnlySpan<char>>();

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

                // сначала хранилище маппингов: уже известный реальный адрес получает свой же фейковый,
                // новый адрес из пула не тратится и nft не запускается
                var fakeIpv4 = await GetFakeAddressesAsync(
                    config.Ipv4Allocator!,
                    config.Ipv4Store!,
                    aRecords.Select(x => x.Record!.Address).ToArray()
                );

                if (!fakeIpv4.Success)
                {
                    // маппинг не создался: режим группы решает, отказ ли это для клиента или исходный ответ
                    return HandleMappingFailure(config, domain, fakeIpv4.Reason, fakeIpv4.Detail, response);
                }

                answers =
                [
                    .. fakeIpv4.Addresses.Zip(aRecords)
                        .Select(zip => new DnsResourceRecord(
                            domain,
                            DnsResourceRecordType.A,
                            DnsClass.IN,
                            Math.Min(zip.Second.Ttl, MaxTtl),
                            new DnsARecordData(IpAddressMath.ToAddress(zip.First))))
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

                var fakeIpv6 = await GetFakeAddressesAsync(
                    config.Ipv6Allocator!,
                    config.Ipv6Store!,
                    aaaaRecords.Select(x => x.Record!.Address).ToArray()
                );

                if (!fakeIpv6.Success)
                {
                    return HandleMappingFailure(config, domain, fakeIpv6.Reason, fakeIpv6.Detail, response);
                }

                answers =
                [
                    .. fakeIpv6.Addresses.Zip(aaaaRecords)
                        .Select(zip => new DnsResourceRecord(
                            domain,
                            DnsResourceRecordType.AAAA,
                            DnsClass.IN,
                            Math.Min(zip.Second.Ttl, MaxTtl),
                            new DnsAAAARecordData(IpAddressMath.ToAddress(zip.First))))
                ];

                break;

            default: return response;
        }

        var result = new DnsDatagram(response.Identifier, response.IsResponse, response.OPCODE,
            response.AuthoritativeAnswer, response.Truncation, response.RecursionDesired, response.RecursionAvailable,
            response.AuthenticData, response.CheckingDisabled, response.RCODE, response.Question, answers);

        if (Cache)
        {
            DnsServer.DnsCache.CacheResponse(result);
        }

        return result;
    }

    private List<(Ipv4Allocator? Ipv4Allocator, Ipv6Allocator? Ipv6Allocator, int MaxIpv4AddressesPerDomain, int MaxIpv6AddressesPerDomain, string[] Domains, MappingFailurePolicy OnMappingFailure)> ReadRangeSetups(
        JsonElement jsonConfig,
        Ipv4AllocatorFactory ipv4AllocatorFactory,
        Ipv6AllocatorFactory ipv6AllocatorFactory)
    {
        var setups = new List<(Ipv4Allocator?, Ipv6Allocator?, int, int, string[], MappingFailurePolicy)>();
        var index = 0;

        foreach (var rangeConfig in jsonConfig.GetProperty("configs").EnumerateArray())
        {
            var where = $"configs[{index++}].{MappingFailurePolicyConfig.Key}";

            if (rangeConfig.GetPropertyValue("disabled", false))
            {
                continue;
            }

            var ipv4Allocator = ipv4AllocatorFactory.Create(rangeConfig.GetPropertyValue("ipV4Range", null));
            var ipv6Allocator = ipv6AllocatorFactory.Create(rangeConfig.GetPropertyValue("ipV6Range", null));

            if (ipv4Allocator is null && ipv6Allocator is null)
            {
                continue;
            }

            var domains = rangeConfig.ReadArray("domains");

            // domains: [] означает, что диапазон не участвует в сопоставлении доменов
            if (domains is null || domains.Length == 0)
            {
                continue;
            }

            setups.Add((
                ipv4Allocator,
                ipv6Allocator,
                rangeConfig.GetPropertyValue("maxIpv4AddressesPerDomain", 1),
                rangeConfig.GetPropertyValue("maxIpv6AddressesPerDomain", 1),
                domains,
                MappingFailurePolicyConfig.ReadRange(rangeConfig, FailurePolicy, where)));
        }

        return setups;
    }

    private bool TryGetRangeConfig(string domain, [MaybeNullWhen(false)] out RangeConfig rangeConfig)
    {
        foreach (var domainLevel in domain.EnumerateDomainLevels())
        {
            if (Lookup.TryGetValue(domainLevel, out var rangeIndex))
            {
                if (rangeIndex < 0 || rangeIndex >= Configs.Count)
                {
                    rangeConfig = null;
                    return false;
                }

                rangeConfig = Configs[rangeIndex];
                return true;
            }
        }

        rangeConfig = null;
        return false;
    }

    /// <summary>
    /// Фейковые адреса для реальных адресов ответа: сначала хранилище маппингов, аренда из пула только
    /// для тех реальных адресов, своей записи у которых нет.
    ///
    /// Порядок адресов ответа сохраняется, а маппинг через <see cref="IIpMap"/> создаётся одной пачкой на
    /// все новые адреса — как и без хранилища. Повторы одного реального адреса в одном ответе получают
    /// один фейковый адрес.
    ///
    /// Неудача маппинга сюда приходит как <see cref="MappingFailedException"/> и превращается в причину
    /// неудачи результата: за <see cref="PostProcessAsync"/> исключение не выходит ни при каком режиме.
    ///
    /// Укороченный ответ (арендован остаток хвоста диапазона) неудачей не считается: все оставшиеся в
    /// ответе фейковые адреса маппинг имеют, а лишние записи отрезаны — как и без хранилища маппинга.
    /// </summary>
    private async Task<MappingAttempt<TUint>> GetFakeAddressesAsync<TUint>(
        BaseIpAllocator<TUint> allocator,
        BaseMappingStore<TUint> store,
        IReadOnlyList<IPAddress> realAddresses,
        CancellationToken cancellationToken = default)
        where TUint : struct, IBinaryInteger<TUint>
    {
        var count = realAddresses.Count;
        var real = new TUint[count];
        var fake = new TUint[count];
        var firstOfSame = new int[count];
        var missing = new int[count];
        var reclaimed = new int[count];
        var missingCount = 0;
        var reclaimedCount = 0;

        for (var i = 0; i < count; i++)
        {
            real[i] = IpAddressMath.ToInt<TUint>(realAddresses[i]);
            firstOfSame[i] = -1;
        }

        for (var i = 0; i < count; i++)
        {
            for (var previous = 0; previous < i; previous++)
            {
                if (real[previous] == real[i])
                {
                    // тот же реальный адрес во второй записи ответа: второй адрес пула тратить не нужно
                    firstOfSame[i] = previous;
                    break;
                }
            }

            if (firstOfSame[i] >= 0)
            {
                continue;
            }

            if (ReuseMappings && store.TryGet(real[i], out fake[i]))
            {
                continue;
            }

            if (ReuseMappings && store.TryTakeExpiredAddress(real[i], out fake[i]))
            {
                // адрес записи, которая мертва достаточно долго, достаётся тому же реальному адресу:
                // новый адрес пула на этот домен не тратится, см. returnExpiredAddresses
                reclaimed[reclaimedCount++] = i;
                continue;
            }

            missing[missingCount++] = i;
        }

        var usable = count;

        for (var r = 0; r < reclaimedCount; r++)
        {
            // пара адресов уже в маппинге (её никто не удалял), поэтому заново создаётся только запись
            if (!store.TryPut(real[reclaimed[r]], fake[reclaimed[r]]))
            {
                return MappingAttempt<TUint>.Failed(
                    MappingFailureReason.MappingStoreFull,
                    DescribeStoreFull(store));
            }
        }

        if (missingCount > 0)
        {
            IpLease<TUint> lease;

            try
            {
                lease = await AllocateAndMapIpAddress(allocator, store, real, missing, missingCount, cancellationToken);
            }
            catch (MappingFailedException ex)
            {
                return MappingAttempt<TUint>.Failed(ex.Reason, ex.Detail);
            }

            if (lease.Count == 0)
            {
                // адреса не отдали ни одной записи промаха: подменять нечего ни при каком режиме
                return MappingAttempt<TUint>.Failed(
                    MappingFailureReason.AddressPoolExhausted,
                    $"range {allocator.Range.Begin} allocated no address for {missingCount} answer record(s)");
            }

            // остатка диапазона может не хватить на все записи промаха: арендуется ровно сколько осталось,
            // а хвост ответа без адресов отрезается — как и без хранилища маппинга
            if (lease.Count < missingCount)
            {
                usable = missing[(int)lease.Count];
            }

            for (var m = 0; m < lease.Count; m++)
            {
                fake[missing[m]] = unchecked(lease.StartAddress + TUint.CreateTruncating((uint)m));
            }
        }

        for (var i = 0; i < usable; i++)
        {
            if (firstOfSame[i] >= 0)
            {
                fake[i] = fake[firstOfSame[i]];
            }
        }

        return MappingAttempt<TUint>.Succeeded(usable == count ? fake : fake[..usable]);
    }

    /// <summary>
    /// Арендует адреса для записей промаха и создаёт их маппинг, а успешную аренду записывает в
    /// хранилище маппингов.
    ///
    /// Отказ поднимается как <see cref="MappingFailedException"/>: бэкенд не принял пары либо хранилище
    /// не запомнило созданную пару. Аренда возвращается в пул только когда маппинга нет.
    /// </summary>
    private async Task<IpLease<TUint>> AllocateAndMapIpAddress<TUint>(
        BaseIpAllocator<TUint> allocator,
        BaseMappingStore<TUint> store,
        TUint[] real,
        int[] missing,
        int missingCount,
        CancellationToken cancellationToken)
        where TUint : struct, IBinaryInteger<TUint>
    {
        var lease = allocator.Allocate((uint)missingCount);

        try
        {
            var mappings = new KeyValuePair<IPAddress, IPAddress>[(int)lease.Count];

            for (var m = 0; m < mappings.Length; m++)
            {
                mappings[m] = new KeyValuePair<IPAddress, IPAddress>(
                    lease[m],
                    IpAddressMath.ToAddress(real[missing[m]]));
            }

            await IpMap!.CreateMappingsAsync(mappings, MaxTtl, cancellationToken);
        }
        catch (Exception ex)
        {
            // Маппинг не создан, значит адреса никому не отдали: пробуем вернуть их в пул.
            // Вернутся только те, что никто не успел арендовать после нас.
            allocator.TryReturn(lease);

            throw new MappingFailedException(MappingFailureReason.IpMapFailed, ex.Message, ex);
        }

        if (ReuseMappings)
        {
            var stored = true;

            for (var m = 0; m < lease.Count; m++)
            {
                stored &= store.TryPut(real[missing[m]], unchecked(lease.StartAddress + TUint.CreateTruncating((uint)m)));
            }

            if (!stored)
            {
                // маппинг в nft создан, но хранилище его не запомнило: следующий запрос того же реального
                // адреса арендует новый адрес и перезапишет чужую пару, то есть одной устойчивой пары на
                // реальный адрес больше нет. Аренда остаётся: её адреса в маппинге уже участвуют
                throw new MappingFailedException(
                    MappingFailureReason.MappingStoreFull,
                    DescribeStoreFull(store));
            }
        }

        return lease;
    }

    /// <summary>
    /// Неудачный маппинг домена, который найден в <c>configs[]</c>: режим группы решает, что получит
    /// клиент.
    ///
    /// <c>killSwitch</c> — <see cref="DnsResponseCode.ServerFailure"/> от <see cref="ServerFailureResponse"/>,
    /// <c>passthrough</c> — исходный ответ DNS Server, то есть реальный адрес. Исключения наружу нет ни в
    /// одном режиме: DNS Server перехватывает исключение пост-процессора, пишет его в свой журнал и
    /// отправляет клиенту прежний ответ (DnsServer.PostProcessQueryAsync) — реальный адрес, чего режим
    /// <c>killSwitch</c> и не допускает.
    ///
    /// Ответ не кэшируется: подмены в нём нет, а кэш такой ответ прожил бы до TTL исходной записи.
    /// </summary>
    private DnsDatagram HandleMappingFailure(
        RangeConfig config,
        string domain,
        MappingFailureReason reason,
        string? detail,
        DnsDatagram response)
    {
        var policy = config.OnMappingFailure;

        Failures.Report(DescribeRanges(config), domain, policy, reason, detail);

        return policy == MappingFailurePolicy.Passthrough
            ? response
            : ServerFailureResponse.Create(response);
    }

    /// <summary>Описание группы конфига для журнала: её фейковые диапазоны.</summary>
    private static string DescribeRanges(RangeConfig config)
    {
        var ranges = new List<string>();

        if (config.Ipv4Allocator is not null)
        {
            ranges.Add($"{config.Ipv4Allocator.Range.Begin} ({config.Ipv4Allocator.Range.AddressCount} addresses)");
        }

        if (config.Ipv6Allocator is not null)
        {
            ranges.Add($"{config.Ipv6Allocator.Range.Begin} ({config.Ipv6Allocator.Range.AddressCount} addresses)");
        }

        return string.Join(", ", ranges);
    }

    private static string DescribeStoreFull<TUint>(BaseMappingStore<TUint> store)
        where TUint : struct, IBinaryInteger<TUint>
    {
        return $"the store of {store.MaxEntries} entries has no room for a new pair of this range";
    }

    /// <summary>
    /// Задержка, через которую адрес истёкшей записи можно вернуть в пул, считая от момента истечения.
    ///
    /// Адрес разрешается возвращать не раньше, чем через <c>mappingTimeout + gcInterval +
    /// returnSafetyMargin</c> после создания маппинга: запись живёт <c>mappingTimeout</c>, ядро ещё
    /// столько же сколько <c>gcInterval</c> может не вычистить её из карты (таймер карты работает
    /// интервалами), и сверх этого нужен <c>returnSafetyMargin</c> на то, что TTL ответа клиенту
    /// тикает от доставки ответа, а не от создания записи, и на расхождение часов. Отсчёт от истечения
    /// записи как раз и даёт <c>gcInterval + returnSafetyMargin</c>.
    /// </summary>
    private static uint GetRecycleDelaySeconds(
        bool returnExpiredAddresses,
        uint mappingTimeout,
        uint gcInterval,
        uint returnSafetyMargin)
    {
        if (!returnExpiredAddresses)
        {
            return 0U;
        }

        var delay = (long)gcInterval + returnSafetyMargin;

        return delay > uint.MaxValue ? uint.MaxValue : (uint)delay;
    }
    /// <summary>
    /// Возврат адресов в пул включает только безопасную комбинацию конфига: клиент держит фейковый
    /// адрес до <c>maxTtl</c>, а запись живёт <c>mappingTimeout</c>. Если <c>maxTtl</c> больше, адрес
    /// мог бы вернуться в пул и отдаться другому домену, пока клиент по нему ещё ходит.
    /// </summary>
    private void CheckAddressReturning(uint maxTtl, uint mappingTimeout, uint gcInterval, uint returnSafetyMargin)
    {
        if (!ReturnExpiredAddresses || maxTtl <= mappingTimeout)
        {
            return;
        }

        ReturnExpiredAddresses = false;

        WriteWarning(
            $"returnExpiredAddresses is disabled: maxTtl {maxTtl} is greater than mappingTimeout {mappingTimeout}. " +
            $"An address may be returned to the pool only after {mappingTimeout} + gcInterval {gcInterval} + " +
            $"returnSafetyMargin {returnSafetyMargin} seconds of its mapping life.");
    }

    private static int GetAddressCount<TUint>(BaseIpAllocator<TUint>? allocator)
        where TUint : struct, IBinaryInteger<TUint>
    {
        // аллокатор отвергает диапазон крупнее int.MaxValue адресов, см. BaseIpAllocator.MaxRangeSize
        return allocator is null ? 0 : checked((int)allocator.Range.AddressCount);
    }

    /// <summary>
    /// Хранилище маппингов диапазона. Уже знакомому диапазону перечитывание конфига оставляет прежнее
    /// хранилище: выданные пары должны остаться, как остаётся позиция кольца аллокатора. Меняются только
    /// время жизни записи и режим возврата адресов; ёмкость остаётся прежней — она пересчитывается
    /// перезапуском приложения.
    /// </summary>
    private TStore GetStore<TStore, TUint>(
        Dictionary<IPAddressRange, TStore> stores,
        Dictionary<IPAddressRange, TStore> previous,
        BaseIpAllocator<TUint> allocator,
        int entries,
        uint recycleDelay,
        Func<int, uint, bool, uint, TStore> createStore)
        where TStore : BaseMappingStore<TUint>
        where TUint : struct, IBinaryInteger<TUint>
    {
        var range = allocator.Range;
        var capacity = Math.Min(entries, GetAddressCount(allocator));

        if (previous.TryGetValue(range, out var store))
        {
            store.LeaseDurationSeconds = MappingTimeout;
            store.IsAddressRecyclingEnabled = ReturnExpiredAddresses;
            store.RecycleDelaySeconds = recycleDelay;

            if (store.MaxEntries < capacity)
            {
                WriteWarning(
                    $"mapping store of range {range.Begin} keeps its capacity of {store.MaxEntries} entries: " +
                    $"maxEntries {entries} applies after the application restart.");
            }

            stores[range] = store;
            return store;
        }

        var created = createStore(capacity, MappingTimeout, ReturnExpiredAddresses, recycleDelay);

        stores[range] = created;
        return created;
    }

    private void WriteWarning(string message)
    {
        // предупреждение о конфиге пишется всегда: логирование маппинга (logging) к нему не относится
        DnsServer.WriteLog(message);
    }

    public void Dispose()
    {
        IpMap?.Dispose();
    }

    public string Description => "Allocate ip for resources in fake range.";
}
