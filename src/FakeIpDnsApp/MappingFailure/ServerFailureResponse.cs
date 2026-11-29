using TechnitiumLibrary.Net.Dns;

namespace FakeIpDnsApp.MappingFailure;

/// <summary>
/// Ответ DNS Server'а об отказе — <c>SERVFAIL</c>.
///
/// Так отказ отдаётся штатно, а не исключением: <c>IDnsPostProcessor.PostProcessAsync</c> по контракту
/// возвращает «ответ, который DNS Server должен отправить клиенту» (DnsServerCore.ApplicationCommon/
/// IDnsPostProcessor.cs), а <c>DnsServer.PostProcessQueryAsync</c> (DnsServerCore/Dns/DnsServer.cs)
/// перехватывает любые исключения пост-процессора, пишет их в свой журнал и отправляет клиенту
/// предыдущее значение ответа. Исключение из приложения поэтому означает «подмены нет, клиент получил
/// реальный адрес», а не отказ.
///
/// Тот же RCODE DNS Server ставит и в своём пути: <c>PrepareRecursiveResolveResponse</c> сводит любой
/// ошибокный RCODE к <c>ServerFailure</c>, а <c>ProcessQueryAsync</c> собирает такие ответы этим же
/// конструктором <c>DnsDatagram</c>.
/// </summary>
public static class ServerFailureResponse
{
    /// <summary>
    /// SERVFAIL для запроса, ответ на который сервер уже резолвил: сохраняются ID, OPCODE, флаги,
    /// QUESTION и EDNS, ANSWER/ AUTHORITY пустые, RCODE = <see cref="DnsResponseCode.ServerFailure"/>.
    /// </summary>
    public static DnsDatagram Create(DnsDatagram response)
    {
        var datagram = new DnsDatagram(
            response.Identifier,
            true,
            response.OPCODE,
            response.AuthoritativeAnswer,
            false,
            response.RecursionDesired,
            response.RecursionAvailable,
            response.AuthenticData,
            response.CheckingDisabled,
            DnsResponseCode.ServerFailure,
            response.Question,
            [],
            [],
            [],
            // EDNS исходного ответа сохраняется: конструктор DnsDatagram сам ставит OPT, если
            // udpPayloadSize >= 512, и не ставит, если EDNS у ответа не было
            response.EDNS is null ? ushort.MinValue : response.EDNS.UdpPayloadSize,
            response.DnssecOk ? EDnsHeaderFlags.DNSSEC_OK : EDnsHeaderFlags.None)
        {
            // тег исходного ответа сохраняется: другие приложения пост-обработки (и сам сервер) смотрят
            // именно на него, например на DnsServerResponseType.Blocked
            Tag = response.Tag
        };

        return datagram;
    }
}
