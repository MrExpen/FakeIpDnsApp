using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FakeIpDnsApp.DomainSources;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Фейковый <see cref="IFakeRangeGateway"/>: отдаёт заготовленный фейковый адрес (или null - «адреса нет»),
/// поэтому тесты цикла обновления списков не зависят ни от DNS-сервера, ни от бэкенда маппинга.
///
/// Настоящий <see cref="FakeRangeGateway"/> (разрешение имени сервером, аренда адреса, пара в map) тестируется
/// отдельно - в <c>DomainSources/FakeRangeGatewayTests.cs</c>.
/// </summary>
public sealed class FakeFakeRangeGateway : IFakeRangeGateway
{
    private readonly List<(string Domain, RangeConfig Range)> CallList = [];

    /// <summary>Обращения к gateway по порядку: какому домену и какому диапазону.</summary>
    public IReadOnlyList<(string Domain, RangeConfig Range)> Calls => CallList;

    /// <summary>Какой адрес отдаёт gateway; null - «фейкового адреса для этого домена нет».</summary>
    public string? Address { get; set; }

    /// <summary>Если задан - <see cref="GetFakeAddressAsync"/> бросает его, как падающее разрешение имени.</summary>
    public Exception? FailWith { get; set; }

    /// <summary>Падать только на этом домене (остальные отвечают как обычно) - чтобы проверить, что
    /// ошибка одного источника не останавливает весь цикл.</summary>
    public string? FailForDomain { get; set; }

    public Task<string?> GetFakeAddressAsync(string domain, RangeConfig range, CancellationToken cancellationToken)
    {
        CallList.Add((domain, range));

        if (FailWith is not null && (FailForDomain is null || FailForDomain == domain))
        {
            return Task.FromException<string?>(FailWith);
        }

        return Task.FromResult(Address);
    }
}
