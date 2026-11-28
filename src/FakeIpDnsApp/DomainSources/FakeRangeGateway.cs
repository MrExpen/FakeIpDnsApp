using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using DnsServerCore.ApplicationCommon;
using FakeIpDnsApp.Allocators;
using FakeIpDnsApp.Services;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Фейковый адрес источника списка для режима <c>fetchViaFakeRange</c>.
///
/// Порядок такой же, каким приложение отдаёт фейковый адрес клиенту, - иначе соединение приложения
/// никуда не денется: правила <c>nft</c>, которые транслируют пакет с фейкового адреса на реальный, читают
/// map, а в map попадает только то, что добавило само приложение.
/// <list type="number">
///   <item><c>IDnsServer.DirectQueryAsync</c> за A/AAAA источника: прямой запрос сервера, который не проходит
///   через <c>PostProcessAsync</c>, поэтому не подменяется самим приложением.</item>
///   <item>Ответ уже из фейкового диапазона - значит его выдало приложение ранее (клиенту) и пара
///   фейковый → реальный в map уже есть: адрес переиспользуется, кольцо диапазона не тратится.</item>
///   <item>Ответ реальный - арендуется адрес из диапазона, которому принадлежит источник, и в map добавляется
///   пара фейковый → реальный, ровно как в <c>PostProcessAsync</c>.</item>
/// </list>
///
/// Адресных записей в ответе нет (NXDOMAIN, только CNAME) - фейкового адреса нет: вызывающий код считает
/// источник неудачным и работает по его дисковой копии.
/// </summary>
public sealed class FakeRangeGateway : IFakeRangeGateway
{
    private readonly IDnsServer DnsServer;

    /// <summary>
    /// Действующий бэкенд маппинга на момент обращения: приложение пересоздаёт <see cref="IIpMap"/> при
    /// перечитывании конфига, держать в поле ссылку на тот момент нельзя.
    /// </summary>
    private readonly Func<IIpMap> IpMap;

    private readonly uint MaxTtl;
    private readonly int ResolveTimeoutMs;

    public FakeRangeGateway(IDnsServer dnsServer, Func<IIpMap> ipMap, uint maxTtl, int resolveTimeoutSeconds)
    {
        DnsServer = dnsServer;
        IpMap = ipMap;
        MaxTtl = maxTtl;
        ResolveTimeoutMs = Math.Max(1, resolveTimeoutSeconds) * 1000;
    }

    public async Task<string?> GetFakeAddressAsync(string domain, RangeConfig range, CancellationToken cancellationToken)
    {
        // IPv4-диапазон приоритетнее: с ним работает большинство конфигов
        if (range.Ipv4Configured)
        {
            var address = await GetAddressAsync(
                domain, range.Ipv4Allocator!, DnsResourceRecordType.A, cancellationToken);

            if (address is not null)
            {
                return address;
            }
        }

        if (range.Ipv6Configured)
        {
            var address = await GetAddressAsync(
                domain, range.Ipv6Allocator!, DnsResourceRecordType.AAAA, cancellationToken);

            if (address is not null)
            {
                return address;
            }
        }

        return null;
    }

    private async Task<string?> GetAddressAsync<TUnit>(
        string domain,
        BaseIpAllocator<TUnit> allocator,
        DnsResourceRecordType type,
        CancellationToken cancellationToken)
        where TUnit : struct, IBinaryInteger<TUnit>
    {
        var response = await DnsServer.DirectQueryAsync(
            new DnsQuestionRecord(domain, type, DnsClass.IN), ResolveTimeoutMs, cancellationToken);

        if (response.RCODE != DnsResponseCode.NoError)
        {
            return null;
        }

        var addresses = (type == DnsResourceRecordType.A
                ? response.Answer.Select(x => x.RDATA).OfType<DnsARecordData>().Select(x => x.Address)
                : response.Answer.Select(x => x.RDATA).OfType<DnsAAAARecordData>().Select(x => x.Address))
            .ToArray();

        if (addresses.Length == 0)
        {
            return null;
        }

        // уже фейковый адрес означает, что приложение отдавало этот домен раньше: пара в map есть
        var mapped = addresses.FirstOrDefault(x => allocator.RangeContains(x));

        if (mapped is not null)
        {
            return mapped.ToString();
        }

        var lease = allocator.Allocate();

        try
        {
            await IpMap().CreateMappingsAsync(
                [new KeyValuePair<IPAddress, IPAddress>(lease[0], addresses[0])],
                MaxTtl,
                cancellationToken);
        }
        catch
        {
            // маппинг не создан - адрес никому не отдали, пробуем вернуть его в пул
            allocator.TryReturn(lease);
            throw;
        }

        return lease[0].ToString();
    }
}
