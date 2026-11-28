using System.Collections.Generic;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Результат разбора содержимого одного источника: принятые домены плюс счётчики того, что в список
/// не попало. Мусорные строки не роняют обновление - они считаются и уходят в журнал.
/// </summary>
public sealed class ParsedDomainList
{
    /// <summary>Принятые нормализованные домены, без повторов внутри списка.</summary>
    public IReadOnlyList<string> Domains { get; }

    /// <summary>Сколько записей отвергнуто как мусор.</summary>
    public int InvalidCount { get; }

    /// <summary>Сколько записей совпало с уже принятыми в этом же списке.</summary>
    public int DuplicateCount { get; }

    /// <summary>Сколько записей отброшено из-за потолка <c>maxDomains</c>.</summary>
    public int TruncatedCount { get; }

    /// <summary>Первые отвергнутые строки - пример мусора для предупреждения в журнале.</summary>
    public IReadOnlyList<string> InvalidSample { get; }

    /// <summary>Было ли содержимое JSON (иначе - текст построчно).</summary>
    public bool IsJson { get; }

    public ParsedDomainList(
        IReadOnlyList<string> domains,
        int invalidCount,
        int duplicateCount,
        int truncatedCount,
        IReadOnlyList<string> invalidSample,
        bool isJson)
    {
        Domains = domains;
        InvalidCount = invalidCount;
        DuplicateCount = duplicateCount;
        TruncatedCount = truncatedCount;
        InvalidSample = invalidSample;
        IsJson = isJson;
    }

    /// <summary>Статистика разбора одной строкой для журнала.</summary>
    public string Describe(string url)
    {
        var message = $"FakeIpDnsApp: источник {url}: принято {Domains.Count} доменов";

        if (InvalidCount > 0)
        {
            message += $", пропущено мусора {InvalidCount}";

            if (InvalidSample.Count > 0)
            {
                message += $" (например: {string.Join(", ", InvalidSample)})";
            }
        }

        if (DuplicateCount > 0)
        {
            message += $", повторов {DuplicateCount}";
        }

        if (TruncatedCount > 0)
        {
            message += $", обрезано потолком maxDomains: {TruncatedCount}";
        }

        return message;
    }
}
