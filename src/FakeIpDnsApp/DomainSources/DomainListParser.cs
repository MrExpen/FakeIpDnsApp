using System;
using System.Collections.Generic;
using System.Text.Json;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Разбор содержимого одного источника. Формат определяется сам: начинается с <c>[</c> или <c>{</c> -
/// JSON (массив строк, массив объектов с полем <c>domain</c> либо объект с массивом в свойствах),
/// иначе - текст построчно, по домену на строку.
///
/// Построчный текст пропускает пустые строки и строки-комментарии <c>#</c>. Каждая запись нормализуется
/// и валидируется <see cref="DomainName"/>; мусорная строка не роняет обновление - она считается в
/// <see cref="ParsedDomainList.InvalidCount"/>. dnsmasq/mikrotik-форматы (<c>ipset=/.../vpn</c>,
/// <c>/ip dns static add name=...</c>) намеренно не разбираются: для них в списке источника должен быть
/// «сырой» файл вида <c>*-raw.lst</c>.
/// </summary>
public static class DomainListParser
{
    /// <summary>Сколько мусорных строк показать в предупреждении журнала.</summary>
    private const int InvalidSampleSize = 3;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Разбирает тело ответа источника.
    /// </summary>
    /// <param name="body">Тело ответа как текст.</param>
    /// <param name="maxDomains">Потолок доменов на один источник.</param>
    /// <param name="lowerCase">Нормализовать ли регистр (значение <c>ignoreCase</c>).</param>
    /// <exception cref="DomainListParseException">Содержимое нельзя разобрать целиком (битый JSON).</exception>
    public static ParsedDomainList Parse(string body, int maxDomains, bool lowerCase)
    {
        ArgumentNullException.ThrowIfNull(body);

        var text = body;

        if (text.Length > 0 && text[0] == '\ufeff')
        {
            text = text.Substring(1);
        }

        var start = text.AsSpan().TrimStart();

        return start.Length > 0 && (start[0] == '[' || start[0] == '{')
            ? ParseJson(text, maxDomains, lowerCase)
            : ParseText(text, maxDomains, lowerCase);
    }

    private static ParsedDomainList ParseText(string body, int maxDomains, bool lowerCase)
    {
        var accumulator = new Accumulator(maxDomains, lowerCase);

        foreach (var line in body.AsSpan().EnumerateLines())
        {
            var value = line.Trim();

            // пустые строки и комментарии вида "# note" в списках - обычное дело
            if (value.IsEmpty || value[0] == '#')
            {
                continue;
            }

            accumulator.Add(value);
        }

        return accumulator.ToResult(isJson: false);
    }

    private static ParsedDomainList ParseJson(string body, int maxDomains, bool lowerCase)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(body, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new DomainListParseException($"source content is not parsable JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            JsonElement array;

            switch (root.ValueKind)
            {
                case JsonValueKind.Array:
                    array = root;
                    break;

                case JsonValueKind.Object:
                    if (!TryFindObjectArray(root, out array))
                    {
                        throw new DomainListParseException("JSON source has no array of domains");
                    }

                    break;

                default:
                    throw new DomainListParseException("JSON source is neither an array nor an object");
            }

            var accumulator = new Accumulator(maxDomains, lowerCase);

            foreach (var item in array.EnumerateArray())
            {
                switch (item.ValueKind)
                {
                    case JsonValueKind.String:
                        accumulator.Add(item.GetString());
                        break;

                    case JsonValueKind.Object:
                        // {"domain": "example.com", "other": ...} - поле domain, остальное не смотрим
                        accumulator.Add(item.TryGetProperty("domain", out var name) && name.ValueKind == JsonValueKind.String
                            ? name.GetString()
                            : null);
                        break;

                    default:
                        accumulator.Add(null);
                        break;
                }
            }

            return accumulator.ToResult(isJson: true);
        }
    }

    /// <summary>Для JSON-ответа вида {"domains": [...]}: берём массив из свойства, а свойство ищем по имени "domains" первым.</summary>
    private static bool TryFindObjectArray(JsonElement root, out JsonElement array)
    {
        JsonElement? candidate = null;

        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            if (property.NameEquals("domains"))
            {
                array = property.Value;
                return true;
            }

            candidate ??= property.Value;
        }

        array = candidate ?? default;
        return candidate is not null;
    }

    /// <summary>Сборка одного списка: валидация, вычет повторов, потолок maxDomains и счётчики мусора.</summary>
    private sealed class Accumulator
    {
        private readonly List<string> Domains = [];
        private readonly HashSet<string> Seen = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> Sample = [];

        private readonly int MaxDomains;
        private readonly bool LowerCase;

        private int Invalid;
        private int Duplicates;
        private int Truncated;

        public Accumulator(int maxDomains, bool lowerCase)
        {
            MaxDomains = maxDomains;
            LowerCase = lowerCase;
        }

        public void Add(string? value)
        {
            Add(value is null ? default : value.AsSpan());
        }

        public void Add(ReadOnlySpan<char> value)
        {
            // после потолка записи только считаются: валидировать то, что всё равно не примет, незачем
            if (Domains.Count >= MaxDomains)
            {
                Truncated++;
                return;
            }

            if (!DomainName.TryNormalize(value, LowerCase, out var domain))
            {
                Invalid++;

                if (Sample.Count < InvalidSampleSize)
                {
                    Sample.Add(value.ToString());
                }

                return;
            }

            if (!Seen.Add(domain))
            {
                Duplicates++;
                return;
            }

            Domains.Add(domain);
        }

        public ParsedDomainList ToResult(bool isJson)
        {
            return new ParsedDomainList(Domains, Invalid, Duplicates, Truncated, Sample, isJson);
        }
    }
}
