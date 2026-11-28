using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Фейковый <see cref="IDnsCache"/>: хранит то, что приложение само положило в кэш сервера через
/// <see cref="CacheResponse"/>, и отдаёт эти записи по имени домена - как отдал бы DNS-сервер
/// на повторном запросе того же домена.
/// </summary>
public sealed class FakeDnsCache : IDnsCache
{
    private readonly Dictionary<string, List<DnsResourceRecord>> Answers =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly List<DnsDatagram> Cached = [];

    /// <summary>Ответы, которые передало приложение (вызовы CacheResponse), по порядку.</summary>
    public IReadOnlyList<DnsDatagram> CachedResponses => Cached;

    public int CacheResponseCount => Cached.Count;

    public void CacheResponse(DnsDatagram response, bool isDnssecBadCache = false, string? zoneCut = null)
    {
        Cached.Add(response);

        var domain = response.Question.Count > 0
            ? response.Question[0].Name
            : "";

        GetEntries(domain).AddRange(response.Answer);
    }

    /// <summary>Записи из кэша по домену: для ANY - все типы, иначе только запрошенный.</summary>
    public IReadOnlyList<DnsResourceRecord> GetAnswer(string domain, DnsResourceRecordType type)
    {
        if (!Answers.TryGetValue(domain, out var entries))
        {
            return [];
        }

        return type == DnsResourceRecordType.ANY
            ? [.. entries]
            : [.. entries.Where(x => x.Type == type)];
    }

    public bool HasAnswer(string domain, DnsResourceRecordType type)
    {
        return GetAnswer(domain, type).Count > 0;
    }

    public void Clear()
    {
        Answers.Clear();
        Cached.Clear();
    }

    public Task<DnsDatagram> QueryAsync(
        DnsDatagram request,
        bool serveStale = false,
        bool findClosestNameServers = false,
        bool resetExpiry = false
    )
    {
        var question = request.Question[0];

        return Task.FromResult(
            DnsMessages.Response(request, DnsResponseCode.NoError, GetAnswer(question.Name, question.Type)));
    }

    private List<DnsResourceRecord> GetEntries(string domain)
    {
        if (!Answers.TryGetValue(domain, out var entries))
        {
            entries = [];
            Answers[domain] = entries;
        }

        return entries;
    }
}
