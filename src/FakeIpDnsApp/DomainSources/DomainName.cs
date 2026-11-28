using System;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Нормализация и проверка одного доменного имени из списка источника.
///
/// Нормализация срезает способы сказать «зона целиком»: <c>.ua</c> и <c>*.ua</c> становятся ключом <c>ua</c>.
/// Поиск приложения идёт по уровням домена, поэтому такой ключ сам по себе накрывает и саму зону,
/// и всё, что в ней.
/// </summary>
public static class DomainName
{
    /// <summary>Максимальная длина имени: DNS-имя не длиннее 253 символов (RFC 1035 за вычетом корня).</summary>
    public const int MaxNameLength = 253;

    /// <summary>Максимальная длина одной метки имени (RFC 1035).</summary>
    public const int MaxLabelLength = 63;

    /// <summary>
    /// Проверяет запись списка и возвращает её нормализованный вид.
    ///
    /// Отбрасывается мусор: пустое, IPv4/IPv6-литерал, пустые метки и метки длиннее 63 символов, символы вне
    /// <c>a-z 0-9 -</c> (punycode вида <c>xn--...</c> допускается, не-ASCII - нет: в DNS такие имена приходят
    /// уже punycode). Мусор не должен ронять обновление всего списка.
    /// </summary>
    /// <param name="value">Строка из списка источника.</param>
    /// <param name="lowerCase">Приводить ли регистр к нижнему (так работает <c>ignoreCase: true</c>).</param>
    /// <param name="domain">Нормализованное имя.</param>
    public static bool TryNormalize(string? value, bool lowerCase, out string domain)
    {
        domain = "";

        return value is not null && Normalize(value.AsSpan(), lowerCase, ref domain);
    }

    /// <summary>То же для куска строки, чтобы парсер текста не аллоцировал лишнего.</summary>
    public static bool TryNormalize(ReadOnlySpan<char> value, bool lowerCase, out string domain)
    {
        domain = "";

        return Normalize(value, lowerCase, ref domain);
    }

    private static bool Normalize(ReadOnlySpan<char> value, bool lowerCase, ref string domain)
    {
        var name = value.Trim();

        if (name.IsEmpty)
        {
            return false;
        }

        // wildcard уровня зоны: "*.example.com" и ".example.com" - это «зона целиком»
        if (name[0] == '*')
        {
            if (name.Length < 3 || name[1] != '.')
            {
                return false;
            }

            name = name.Slice(2);
        }
        else if (name[0] == '.')
        {
            name = name.Slice(1);

            // одиночная точка - корень DNS, а не домен
            if (name.IsEmpty)
            {
                return false;
            }
        }

        // FQDN вида "example.com." матуется так же, как "example.com"
        while (name.Length > 0 && name[name.Length - 1] == '.')
        {
            name = name.Slice(0, name.Length - 1);
        }

        if (name.Length is 0 or > MaxNameLength)
        {
            return false;
        }

        // IPv6-литерал и всё, что похоже на URL или на список через запятую
        if (ContainsAny(name, ":/,@"))
        {
            return false;
        }

        var allLabelsAreDigits = true;
        var labelStart = 0;

        for (var i = 0; i <= name.Length; i++)
        {
            if (i < name.Length && name[i] != '.')
            {
                continue;
            }

            var label = name.Slice(labelStart, i - labelStart);

            if (!IsValidLabel(label))
            {
                return false;
            }

            if (!IsAllDigits(label))
            {
                allLabelsAreDigits = false;
            }

            labelStart = i + 1;
        }

        // имя, где каждая метка - число, это IPv4-литерал (192.168.0.1, 123.45), а не домен
        if (allLabelsAreDigits)
        {
            return false;
        }

        domain = lowerCase ? ToLower(name) : name.ToString();
        return true;
    }

    private static bool ContainsAny(ReadOnlySpan<char> name, string characters)
    {
        foreach (var c in characters)
        {
            if (name.IndexOf(c) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidLabel(ReadOnlySpan<char> label)
    {
        if (label.Length is 0 or > MaxLabelLength)
        {
            return false;
        }

        // дефис не стоит ни в начале, ни в конце метки
        if (label[0] == '-' || label[label.Length - 1] == '-')
        {
            return false;
        }

        foreach (var c in label)
        {
            // метка из одних цифр допустима (1.example.com), как и any mix of letters, digits and '-'
            if (c is >= 'a' and <= 'z' || c is >= 'A' and <= 'Z' || c is >= '0' and <= '9' || c == '-')
            {
                continue;
            }

            // подчёркивание, IDN не в punycode, пробелы и прочий мусор
            return false;
        }

        return true;
    }

    private static bool IsAllDigits(ReadOnlySpan<char> label)
    {
        foreach (var c in label)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static string ToLower(ReadOnlySpan<char> name)
    {
        var needsLowering = false;

        foreach (var c in name)
        {
            if (c is >= 'A' and <= 'Z')
            {
                needsLowering = true;
                break;
            }
        }

        if (!needsLowering)
        {
            return name.ToString();
        }

        Span<char> buffer = name.Length <= 256 ? stackalloc char[name.Length] : new char[name.Length];
        name.ToLowerInvariant(buffer);

        return new string(buffer);
    }
}
