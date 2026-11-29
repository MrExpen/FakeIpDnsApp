using System.Collections.Generic;
using System.Linq;
using System.Net;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Результат одного прогона запроса через post-процессор: запрос клиента, ответ DNS-сервера на входе
/// и ответ, который приложение вернуло серверу.
/// </summary>
public sealed record QueryOutcome(DnsDatagram Request, DnsDatagram ServerResponse, DnsDatagram? Result)
{
    /// <summary>Приложение выбросил запрос (контракт пост-процессора: null).</summary>
    public bool IsDropped => Result is null;

    /// <summary>RCODE ответа, который приложение вернуло серверу.</summary>
    public DnsResponseCode Rcode => Result!.RCODE;

    /// <summary>Ответ сервера возвращён без изменений - подмены не было.</summary>
    public bool IsUnchanged => ReferenceEquals(Result, ServerResponse);

    public IReadOnlyList<DnsResourceRecord> Answer => Result!.Answer;

    public IReadOnlyList<IPAddress> Addresses => DnsMessages.AddressValues(Result!);

    public IReadOnlyList<IPAddress> Ipv4Answers => DnsMessages.Ipv4Addresses(Result!);

    public IReadOnlyList<IPAddress> Ipv6Answers => DnsMessages.Ipv6Addresses(Result!);

    public IReadOnlyList<DnsResourceRecordType> AnswerTypes => DnsMessages.RecordTypes(Result!);

    public IReadOnlyList<uint> AnswerTtls => [.. Answer.Select(x => x.TTL)];

    /// <summary>Имя домена в заменённых записях - должно совпадать с именем запроса.</summary>
    public IReadOnlyList<string> AnswerNames => [.. Answer.Select(x => x.Name)];
}
