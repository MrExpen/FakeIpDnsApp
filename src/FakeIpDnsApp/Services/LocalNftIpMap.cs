using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FakeIpDnsApp.Services;

/// <summary>
/// Маппинг фейковых адресов через локальный <c>nft</c>: таблицы и maps уже созданы оператором,
/// приложение только добавляет и удаляет элементы.
///
/// Вызов <see cref="CreateMappingsAsync"/> — один запуск <c>nft</c> на семейство адресов: все
/// пары аренды уезжают одной командой <c>add element</c> со списком элементов. Предварительное
/// поштучное удаление не нужно: <c>nft add element</c> не эксклюзивен, поэтому свежий ключ добавляется
/// как есть, а повторная пара с тем же значением — no-op. Запуск <c>nft</c> (процесс плюс
/// netlink-транзакция) дороже самой команды, поэтому число запусков — главная цель такой схемы.
///
/// Заменить значение можно только удалением: <c>add element</c> на уже занятый ключ map отбивается
/// с <c>File exists</c>. Тогда идёт вторая попытка из <c>1 + N + 1</c> запусков, где N — число адресов
/// аренды (его задаёт <c>maxIpv4AddressesPerDomain</c> / <c>maxIpv6AddressesPerDomain</c>):
/// сначала <c>delete element</c> по одному ключу на запуск, затем тот же <c>add element</c> всеми
/// парами аренды. Поштучно удалять приходится потому, что транзакция <c>nft</c> атомарна: <c>delete</c>
/// отсутствующего ключа отменил бы весь батч и оставил на месте занятый ключ, а смешанная аренда
/// (часть ключей занята другим значением, часть отсутствует) — обычный переход после оборота кольца.
/// Склеить удаление и добавление в одну команду нельзя по той же причине. Ошибку одиночного удаления
/// не смотрим: ключа могло и не быть.
/// </summary>
public sealed class LocalNftIpMap : IIpMap
{
    /// <summary>
    /// Признаки того, что ключ map занят другим значением (EEXIST): ядро отвечает «File exists»,
    /// <c>nft</c> печатает «Error: Could not process rule: File exists».
    /// </summary>
    private static readonly string[] ElementBusyErrors = ["File exists", "already exists"];

    private readonly ILogger Logger;

    private readonly string Ipv4TableName;
    private readonly string Ipv6TableName;

    private readonly string Ipv4MapName;
    private readonly string Ipv6MapName;

    private readonly INftRunner NftRunner;

    public LocalNftIpMap(
        ILogger logger,
        string ipv4TableName,
        string ipv6TableName,
        string ipv4MapName,
        string ipv6MapName,
        INftRunner? nftRunner = null)
    {
        Logger = logger;

        Ipv4TableName = ipv4TableName;
        Ipv6TableName = ipv6TableName;

        Ipv4MapName = ipv4MapName;
        Ipv6MapName = ipv6MapName;

        NftRunner = nftRunner ?? new NftRunner();
    }

    public async Task CreateMappingsAsync(
        IReadOnlyCollection<KeyValuePair<IPAddress, IPAddress>> mappings,
        uint ttl,
        CancellationToken cancellationToken)
    {
        if (mappings.Any(x => x.Key.AddressFamily != x.Value.AddressFamily ||
                x.Key.AddressFamily is not AddressFamily.InterNetwork and not AddressFamily.InterNetworkV6))
        {
            throw new InvalidOperationException("invalid address family.");
        }

        if (mappings.Count == 0)
        {
            return;
        }

        Logger.WriteLog(
            $"Create mapping [{string.Join(", ", mappings.Select(x => x.Key))}] -> [{string.Join(", ", mappings.Select(x => x.Value))}]");

        // App всегда передаёт адреса одного семейства (подмена A или AAAA), но смешанный вызов
        // разбирается по семействам: у IPv4 и IPv6 разные таблицы, карты и nft-семейства.
        var runTasks = mappings
            .GroupBy(x => x.Key.AddressFamily)
            .Select(group => CreateMappingsAsync(group.Key == AddressFamily.InterNetwork, group, cancellationToken));

        await Task.WhenAll(runTasks);
    }

    public void Dispose()
    {
        // освобождать нечего: процесс nft запускается на каждый вызов
    }

    private async Task CreateMappingsAsync(
        bool ipv4,
        IEnumerable<KeyValuePair<IPAddress, IPAddress>> mappings,
        CancellationToken cancellationToken)
    {
        var pairs = mappings.ToArray();
        var addScript = GetAddScript(ipv4, pairs);

        var result = await NftRunner.RunAsync(addScript, cancellationToken);

        if (result.Success)
        {
            return;
        }

        if (!IsElementBusy(result))
        {
            throw new InvalidOperationException($"couldn't map fake ip address. ErrorCode: {result.ExitCode}. {result.StandardError}");
        }

        // фейковый адрес уже занят другим реальным адресом: его нужно освободить перед добавлением
        Logger.WriteLog($"Replace mapping [{string.Join(", ", pairs.Select(x => x.Key))}]");

        // ключи аренды освобождаются по одному, каждый своим запуском nft: отсутствующий ключ в списке
        // отменил бы всю транзакцию delete, и занятый ключ остался бы на своём месте. Ошибка одиночного
        // удаления не прерывает попытку — ключа могло и не быть; в исключение уходит последний отказ.
        NftRunResult? deleteFailure = null;

        foreach (var pair in pairs)
        {
            var deleteResult = await NftRunner.RunAsync(GetDeleteScript(ipv4, [pair.Key]), cancellationToken);

            if (!deleteResult.Success)
            {
                deleteFailure = deleteResult;
            }
        }

        // освобождение не проверяется: единственный значимый результат — повторный add всей аренды
        result = await NftRunner.RunAsync(addScript, cancellationToken);

        if (result.Success)
        {
            return;
        }

        throw new InvalidOperationException(
            $"couldn't map fake ip address. ErrorCode: {result.ExitCode}. {result.StandardError}" +
            (deleteFailure is null ? "" : $" Delete failed too. ErrorCode: {deleteFailure.ExitCode}. {deleteFailure.StandardError}"));
    }

    private static bool IsElementBusy(NftRunResult result)
    {
        return ElementBusyErrors.Any(error => result.StandardError.Contains(error, StringComparison.OrdinalIgnoreCase));
    }

    private string GetAddScript(bool ipv4, IEnumerable<KeyValuePair<IPAddress, IPAddress>> mappings)
    {
        var pairs = string.Join(", ", mappings.Select(x => $"{x.Key} : {x.Value}"));

        return $"add element {GetTarget(ipv4)} {{ {pairs} }}";
    }

    private string GetDeleteScript(bool ipv4, IEnumerable<IPAddress> addresses)
    {
        var keys = string.Join(", ", addresses);

        return $"delete element {GetTarget(ipv4)} {{ {keys} }}";
    }

    private string GetTarget(bool ipv4)
    {
        return ipv4
            ? $"ip {Ipv4TableName} {Ipv4MapName}"
            : $"ip6 {Ipv6TableName} {Ipv6MapName}";
    }
}
