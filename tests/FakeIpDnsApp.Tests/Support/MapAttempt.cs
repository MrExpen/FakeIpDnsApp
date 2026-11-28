using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Одна попытка приложения создать маппинги: переданные пары фейковый адрес -> реальный адрес,
/// переданный TTL и признак того, что бэкенд упал.
/// </summary>
public sealed record MapAttempt(
    IReadOnlyList<KeyValuePair<IPAddress, IPAddress>> Mappings,
    uint Ttl,
    bool Failed)
{
    /// <summary>Фейковые адреса этой попытки по порядку.</summary>
    public IPAddress[] FakeAddresses => [.. Mappings.Select(x => x.Key)];

    /// <summary>Реальные адреса этой попытки по порядку.</summary>
    public IPAddress[] RealAddresses => [.. Mappings.Select(x => x.Value)];
}
