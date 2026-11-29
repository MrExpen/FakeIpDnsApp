using System;
using System.Collections.Generic;
using System.Threading;
using FakeIpDnsApp.Services;

namespace FakeIpDnsApp.MappingFailure;

/// <summary>
/// Журнал неудачного маппинга.
///
/// Режим <c>passthrough</c> не имеет права быть безмолвным: клиент получает реальный адрес, и оператор
/// должен это видеть. Отказ (<c>killSwitch</c>) тоже пишется — иначе молчит вся диагностика причины.
///
/// Защита от спама: одна строка на группу (диапазон + причина), дальше неудачи той же группы только
/// считаются. Строка пишется снова, когда с прошлой строки прошло <see cref="LogIntervalSeconds"/>
/// секунд либо накопилось <see cref="MaxSuppressedBetweenLogs"/> подавленных неудач — в ней указывается,
/// сколько именно неудач подавлено. Ключ — группа и причина, не домен: домены одной группы страдают
/// вместе, а их в конфиге могут быть тысячи.
///
/// Монитор здесь есть, и это не нарушение lock-free аллокаторов: счётчик ведёт себя на редком пути
/// отказа, а не в выдаче адресов.
/// </summary>
public sealed class MappingFailureReporter
{
    /// <summary>Как часто разрешается писать строку об одной и той же причине отказа одной группы.</summary>
    public const int LogIntervalSeconds = 60;

    /// <summary>Сколько подавленных неудач копить, прежде чем написать строку раньше интервала.</summary>
    public const int MaxSuppressedBetweenLogs = 50;

    private readonly ILogger Logger;
    private readonly TimeProvider Time;

    private readonly Lock Gate = new();
    private readonly Dictionary<Key, Entry> Entries = [];

    /// <summary>Все неудачи, о которых сообщали (и подавленные тоже), с момента создания отчётчика.</summary>
    private long TotalFailures;

    public MappingFailureReporter(ILogger logger, TimeProvider? timeProvider = null)
    {
        Logger = logger;
        Time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Сколько неудач прошло через <see cref="Report"/> — подавленных и написанных.</summary>
    public long ReportedFailures => Interlocked.Read(ref TotalFailures);

    /// <summary>
    /// Сообщить о неудаче маппинга: первая неудача группы пишется сразу, дальше — по лимиту частоты
    /// или по накопленному счётчику.
    /// </summary>
    /// <param name="group">Описание группы конфига (её фейковые диапазоны).</param>
    /// <param name="domain">Домен запроса, на котором неудача случилась.</param>
    /// <param name="policy">Режим, применённый к запросу.</param>
    /// <param name="reason">Причина неудачи.</param>
    /// <param name="detail">Подробность от основания отказа (текст ошибки <c>nft</c> и тому подобное).</param>
    public void Report(
        string group,
        string domain,
        MappingFailurePolicy policy,
        MappingFailureReason reason,
        string? detail)
    {
        Interlocked.Increment(ref TotalFailures);

        var key = new Key(group, reason);

        lock (Gate)
        {
            if (!Entries.TryGetValue(key, out var entry))
            {
                Entries[key] = new Entry(Time.GetUtcNow().ToUnixTimeSeconds());

                Logger.WriteLog(Describe(key, policy, domain, detail, suppressed: 0));
                return;
            }

            entry.Suppressed++;

            var passed = Time.GetUtcNow().ToUnixTimeSeconds() - entry.LastLoggedSeconds;

            if (passed < LogIntervalSeconds && entry.Suppressed < MaxSuppressedBetweenLogs)
            {
                return;
            }

            Logger.WriteLog(Describe(key, policy, domain, detail, entry.Suppressed));

            entry.Suppressed = 0;
            entry.LastLoggedSeconds = Time.GetUtcNow().ToUnixTimeSeconds();
        }
    }

    private static string Describe(
        Key key,
        MappingFailurePolicy policy,
        string domain,
        string? detail,
        int suppressed)
    {
        var action = policy switch
        {
            MappingFailurePolicy.Passthrough =>
                "answered with the original response (onMappingFailure: passthrough), the client got the real address",
            _ => "answered SERVFAIL (onMappingFailure: killSwitch)"
        };

        var message = $"mapping failed for {domain} in range {key.Group}: {MappingFailedException.Describe(key.Reason)}";

        if (detail is not null)
        {
            message += $" ({detail})";
        }

        message += $"; {action}";

        if (suppressed > 0)
        {
            message += $"; {suppressed} similar failures of this group suppressed since the previous message";
        }

        return message;
    }

    private readonly record struct Key(string Group, MappingFailureReason Reason);

    private sealed class Entry(long lastLoggedSeconds)
    {
        public long LastLoggedSeconds = lastLoggedSeconds;

        /// <summary>Неудачи этой группы с прошлой строки журнала.</summary>
        public int Suppressed;
    }
}
