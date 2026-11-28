using System.Collections.Generic;
using System.Linq;
using System.Net;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Помощники тестов post-processing: как выглядит запрос клиента и ответ DNS-сервера.
/// Записи собираются как их собрал бы сервер: имя записи - домен запроса, RDATA - адрес или CNAME.
/// </summary>
public static class DnsMessages
{
    /// <summary>TTL записей "извне", если тест не задаёт свой.</summary>
    public const uint UpstreamTtl = 300;

    public static IPEndPoint ClientEndpoint { get; } = new(IPAddress.Loopback, 5353);

    public const DnsTransportProtocol Protocol = DnsTransportProtocol.Udp;

    public static DnsDatagram Request(
        string domain,
        DnsResourceRecordType type,
        DnsClass queryClass = DnsClass.IN,
        DnsOpcode opcode = DnsOpcode.StandardQuery,
        ushort id = 1
    )
    {
        return new DnsDatagram(
            id, false, opcode,
            false, false, true, false, false, false,
            DnsResponseCode.NoError,
            [new DnsQuestionRecord(domain, type, queryClass)]
        );
    }

    /// <summary>Ответ сервера на запрос: те же ID, OPCODE и QUESTION, другой RCODE и ANSWER.</summary>
    public static DnsDatagram Response(
        DnsDatagram request,
        DnsResponseCode rcode,
        IReadOnlyList<DnsResourceRecord> answer
    )
    {
        return new DnsDatagram(
            request.Identifier, true, request.OPCODE,
            false, false, request.RecursionDesired, true, false, false,
            rcode,
            request.Question, answer
        );
    }

    public static IReadOnlyList<DnsResourceRecord> NoAnswers { get; } = [];

    public static DnsResourceRecord A(string domain, string address, uint ttl = UpstreamTtl)
    {
        return new DnsResourceRecord(domain, DnsResourceRecordType.A, DnsClass.IN, ttl,
            new DnsARecordData(IPAddress.Parse(address)));
    }

    public static DnsResourceRecord Aaaa(string domain, string address, uint ttl = UpstreamTtl)
    {
        return new DnsResourceRecord(domain, DnsResourceRecordType.AAAA, DnsClass.IN, ttl,
            new DnsAAAARecordData(IPAddress.Parse(address)));
    }

    public static DnsResourceRecord Cname(string domain, string target, uint ttl = UpstreamTtl)
    {
        return new DnsResourceRecord(domain, DnsResourceRecordType.CNAME, DnsClass.IN, ttl,
            new DnsCNAMERecordData(target));
    }

    public static DnsResourceRecord Txt(string domain, string text, uint ttl = UpstreamTtl)
    {
        return new DnsResourceRecord(domain, DnsResourceRecordType.TXT, DnsClass.IN, ttl,
            new DnsTXTRecordData(text));
    }

    /// <summary>A-адреса ответа по порядку.</summary>
    public static IPAddress[] Ipv4Addresses(DnsDatagram datagram)
    {
        return [.. datagram.Answer
            .Select(x => x.RDATA)
            .OfType<DnsARecordData>()
            .Select(x => x.Address)];
    }

    /// <summary>AAAA-адреса ответа по порядку.</summary>
    public static IPAddress[] Ipv6Addresses(DnsDatagram datagram)
    {
        return [.. datagram.Answer
            .Select(x => x.RDATA)
            .OfType<DnsAAAARecordData>()
            .Select(x => x.Address)];
    }

    /// <summary>Адреса всех A/AAAA-записей ответа по порядку - для сравнения с ожидаемыми фейковыми адресами.</summary>
    public static IPAddress[] AddressValues(DnsDatagram datagram)
    {
        var addresses = new List<IPAddress>();

        foreach (var record in datagram.Answer)
        {
            switch (record.RDATA)
            {
                case DnsARecordData a:
                    addresses.Add(a.Address);
                    break;
                case DnsAAAARecordData a:
                    addresses.Add(a.Address);
                    break;
            }
        }

        return [.. addresses];
    }

    /// <summary>Типы записей ответа по порядку - чтобы проверить, что CNAME и прочие типы удалены.</summary>
    public static DnsResourceRecordType[] RecordTypes(DnsDatagram datagram)
    {
        return [.. datagram.Answer.Select(x => x.Type)];
    }
}
