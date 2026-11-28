using System.Threading;
using System.Threading.Tasks;
using DnsServerCore.ApplicationCommon;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Адаптер <see cref="IDnsClient"/> для <c>HttpClientNetworkHandler</c>: имя источника разрешает сам
/// DNS-сервер через <see cref="IDnsServer.DirectQueryAsync(DnsQuestionRecord, int, CancellationToken)"/>.
///
/// Именно <c>DirectQueryAsync</c>, а не обычный <c>ResolveAsync</c>: прямой запрос не проходит через
/// установленные DNS-приложения, то есть не попадает в <c>App.PostProcessAsync</c>. Иначе приложение
/// резолвило бы хост собственного списка - и, если этот хост когда-нибудь окажется в фейковом наборе,
/// скачивало бы свой же список на фейковый адрес.
/// </summary>
public sealed class DirectQueryDnsClient : IDnsClient
{
    private readonly IDnsServer DnsServer;
    private readonly int TimeoutSeconds;

    public DirectQueryDnsClient(IDnsServer dnsServer, int timeoutSeconds)
    {
        DnsServer = dnsServer;
        TimeoutSeconds = timeoutSeconds;
    }

    public Task<DnsDatagram> ResolveAsync(DnsQuestionRecord question, CancellationToken cancellationToken = default)
    {
        return DnsServer.DirectQueryAsync(question, TimeoutSeconds, cancellationToken);
    }
}
