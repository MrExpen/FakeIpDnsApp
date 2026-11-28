using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FakeIpDnsApp.Services;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Фейковый <see cref="IIpMap"/>: записывает каждую попытку создать маппинг и умеет падать по <see cref="FailWith"/>.
/// Подменяет локальный nft: <see cref="AppHarness"/> ставит его в приватное поле App.IpMap после
/// InitializeAsync, чтобы тесты post-процессора не зависели от nft (это Linux). Сам <see cref="LocalNftIpMap"/>
/// тестируется отдельно - через <see cref="FakeNftRunner"/>.
/// </summary>
public sealed class FakeIpMap : IIpMap
{
    private readonly List<MapAttempt> AttemptList = [];

    /// <summary>Все обращения к бэкенду, включая провалившиеся.</summary>
    public IReadOnlyList<MapAttempt> Attempts => AttemptList;

    /// <summary>Если задан - <see cref="CreateMappingsAsync"/> бросает его, как упавший nft.</summary>
    public Exception? FailWith { get; set; }

    public bool IsDisposed { get; private set; }

    /// <summary>Маппинги только успешных попыток: фейковый адрес -> реальный адрес.</summary>
    public IPAddress[][] FakeAddressBatches =>
        [.. AttemptList.Where(x => !x.Failed).Select(x => x.FakeAddresses)];

    public IReadOnlyList<IPAddress> FakeAddresses => [.. FakeAddressBatches.SelectMany(x => x)];

    public IReadOnlyList<IPAddress> RealAddresses =>
        [.. AttemptList.Where(x => !x.Failed).SelectMany(x => x.RealAddresses)];

    /// <summary>Маппинги успешных попыток по порядку вызовов.</summary>
    public IReadOnlyList<KeyValuePair<IPAddress, IPAddress>> Mappings =>
        [.. AttemptList.Where(x => !x.Failed).SelectMany(x => x.Mappings)];

    /// <summary>TTL, переданный бэкенду в каждом вызове (из конфига это maxTtl; локальный nft его не использует).</summary>
    public IReadOnlyList<uint> Ttls => [.. AttemptList.Select(x => x.Ttl)];

    public int AttemptCount => AttemptList.Count;

    public Task CreateMappingsAsync(
        IReadOnlyCollection<KeyValuePair<IPAddress, IPAddress>> mappings,
        uint ttl,
        CancellationToken cancellationToken
    )
    {
        var failed = FailWith is not null;

        AttemptList.Add(new MapAttempt([.. mappings], ttl, failed));

        return failed
            ? Task.FromException(FailWith!)
            : Task.CompletedTask;
    }

    /// <summary>Забыть все обращения: чтобы следующий assert считал только новые вызовы.</summary>
    public void Clear()
    {
        AttemptList.Clear();
    }

    public void Dispose()
    {
        IsDisposed = true;
    }
}
