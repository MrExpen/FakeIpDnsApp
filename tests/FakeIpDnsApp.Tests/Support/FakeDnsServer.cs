using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using DnsServerCore.ApplicationCommon;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using TechnitiumLibrary.Net.Proxy;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Фейковый <see cref="IDnsServer"/> для тестов post-processing: свой кэш, заготовленные ответы
/// "извне" (upstream) и учёт обращений приложения (<see cref="DirectQueries"/>, <see cref="LogMessages"/>).
///
/// Логика ответа та же, что у сервера: сначала кэш, потом upstream, и NXDOMAIN, если ответа нет нигде.
/// Именно так повторный запрос домена получает уже подменённый фейковый ответ.
/// </summary>
public sealed class FakeDnsServer : IDnsServer
{
    private readonly Dictionary<string, List<DnsResourceRecord>> UpstreamAnswers =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly List<DnsQuestionRecord> DirectQueryList = [];
    private readonly List<string> LogMessageList = [];

    public FakeDnsCache Cache { get; } = new();

    /// <summary>Обращения приложения к серверу напрямую (используется веткой "Hack for CNAME").</summary>
    public IReadOnlyList<DnsQuestionRecord> DirectQueries => DirectQueryList;

    public IReadOnlyList<string> LogMessages => LogMessageList;

    public IDnsCache DnsCache => Cache;

    public string ApplicationName => "FakeIpDnsApp";
    public string ApplicationFolder => AppContext.BaseDirectory;
    public string ServerDomain => "example.org";
    public MailAddress ResponsiblePerson { get; } = new("admin@example.org");
    public NetProxy? Proxy => null;
    public IPv6Mode IPv6Mode => IPv6Mode.Enabled;
    public ushort UdpPayloadSize => 1232;

    /// <summary>Чем сервер ответит на запрос, если его кэш пуст.</summary>
    public void SetUpstream(string domain, params DnsResourceRecord[] records)
    {
        UpstreamAnswers[domain] = [.. records];
    }

    public void RemoveUpstream(string domain)
    {
        UpstreamAnswers.Remove(domain);
    }

    /// <summary>Ответ сервера на запрос: кэш -> upstream -> NXDOMAIN.</summary>
    public DnsDatagram GetResponseFor(DnsDatagram request)
    {
        var question = request.Question[0];
        var answers = GetAnswer(question.Name, question.Type);

        var rcode = answers.Count > 0
            ? DnsResponseCode.NoError
            : DnsResponseCode.NxDomain;

        return DnsMessages.Response(request, rcode, answers);
    }

    /// <summary>
    /// Записи по домену: сначала из кэша, потом из upstream. Для ANY - все типы записей.
    /// CNAME upstream-ответа возвращается и для A/AAAA-запроса: реальный сервер добавляет её в
    /// ANSWER рядом с адресными записями домена.
    /// </summary>
    public IReadOnlyList<DnsResourceRecord> GetAnswer(string domain, DnsResourceRecordType type)
    {
        var cached = Cache.GetAnswer(domain, type);

        if (cached.Count > 0)
        {
            return cached;
        }

        if (!UpstreamAnswers.TryGetValue(domain, out var records))
        {
            return [];
        }

        return type == DnsResourceRecordType.ANY
            ? [.. records]
            : [.. records.Where(x => x.Type == type || x.Type == DnsResourceRecordType.CNAME)];
    }

    public bool IsLocallyServedZone(string domain)
    {
        return false;
    }

    public void WriteLog(string message)
    {
        LogMessageList.Add(message);
    }

    public void WriteLog(Exception ex)
    {
        LogMessageList.Add(ex.Message);
    }

    public void WriteLog(string message, Exception ex)
    {
        LogMessageList.Add($"{message}: {ex.Message}");
    }

    public Task<DnsDatagram> ResolveAsync(DnsQuestionRecord question, CancellationToken cancellationToken = default)
    {
        return DirectQueryAsync(question, cancellationToken: cancellationToken);
    }

    public Task<DnsDatagram> DirectQueryAsync(
        DnsQuestionRecord question,
        int timeout = 4000,
        CancellationToken cancellationToken = default
    )
    {
        DirectQueryList.Add(question);

        return Task.FromResult(GetResponseFor(DnsMessages.Request(question.Name, question.Type, question.Class)));
    }

    public Task<DnsDatagram> DirectQueryAsync(
        DnsDatagram request,
        int timeout = 4000,
        CancellationToken cancellationToken = default
    )
    {
        return DirectQueryAsync(request.Question[0], timeout, cancellationToken);
    }

    public Task<DnsDatagram> DirectQueryAsync(
        DnsDatagram request,
        IPEndPoint remoteEP,
        int timeout = 4000,
        CancellationToken cancellationToken = default
    )
    {
        return DirectQueryAsync(request.Question[0], timeout, cancellationToken);
    }
}
