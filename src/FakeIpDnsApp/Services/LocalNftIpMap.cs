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
/// Один вызов <see cref="CreateMappingsAsync"/> — один запуск <c>nft</c> на семейство адресов: все
/// пары аренды уезжают
/// одной командой <c>add element</c> со списком элементов. Предварительное поштучное удаление больше
/// не нужно: <c>nft add element</c> не эксклюзивен, поэтому свежий ключ добавляется как есть, а
/// повторная пара с тем же значением — no-op. Запуск <c>nft</c> (процесс плюс netlink-транзакция)
/// дороже самой команды, поэтому число запусков — главная цель такой схемы.
///
/// Заменить значение можно только удалением: <c>add element</c> на уже занятый ключ map
/// отбивается с <c>File exists</c>. Тогда идёт вторая попытка: <c>delete element</c>
/// (ошибку удаления не смотрим — ключа могло и не быть) и тот же <c>add element</c>.
/// Одной командой удалить и добавить нельзя: <c>delete</c> отсутствующего ключа отменил бы весь батч.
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

        var deleteResult = await NftRunner.RunAsync(GetDeleteScript(ipv4, pairs.Select(x => x.Key)), cancellationToken);

        result = await NftRunner.RunAsync(addScript, cancellationToken);

        if (result.Success)
        {
            return;
        }

        throw new InvalidOperationException(
            $"couldn't map fake ip address. ErrorCode: {result.ExitCode}. {result.StandardError}" +
            (deleteResult.Success ? "" : $" Delete failed too. ErrorCode: {deleteResult.ExitCode}. {deleteResult.StandardError}"));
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
