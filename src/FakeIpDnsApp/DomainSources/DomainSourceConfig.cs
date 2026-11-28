using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using FakeIpDnsApp.Services;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Ключи одного элемента <c>configs[]</c>, которые описывают, откуда берутся домены этого диапазона.
///
/// Приоритеты множества доменов:
/// статические <c>domains</c> (авторитетны, их не удаляет никто) плюс все <c>domainSources</c>
/// плюс <c>includeDomains</c>, минус <c>excludeDomains</c> и минус списки из <c>excludeSources</c>.
/// </summary>
public sealed class DomainSourceConfig
{
    /// <summary>Элемент configs[] без новых ключей: только статические домены.</summary>
    public static readonly DomainSourceConfig Empty = new([], [], [], [], []);

    /// <summary>Домены, написанные в конфиге руками. Нормализации и валидации не подвергаются.</summary>
    public IReadOnlyList<string> StaticDomains { get; }

    /// <summary>URL списков, которые добавляются к доменам диапазона.</summary>
    public IReadOnlyList<string> SourceUrls { get; }

    /// <summary>URL списков, которые вычитаются из доменов диапазона.</summary>
    public IReadOnlyList<string> ExcludeSourceUrls { get; }

    /// <summary>Дополнительные домены, которые нужно добавить поверх загруженных списков.</summary>
    public IReadOnlyList<string> IncludeDomains { get; }

    /// <summary>Домены, которые нужно убрать из загруженных списков.</summary>
    public IReadOnlyList<string> ExcludeDomains { get; }

    /// <summary>Есть ли у диапазона хоть один URL - то есть нужен ли фоновый цикл обновления.</summary>
    public bool HasSources => SourceUrls.Count > 0 || ExcludeSourceUrls.Count > 0;

    /// <summary>Участвует ли диапазон в сопоставлении вообще: свои домены либо свои источники.</summary>
    public bool HasDomains => StaticDomains.Count > 0 || HasSources;

    public DomainSourceConfig(
        IReadOnlyList<string> staticDomains,
        IReadOnlyList<string> sourceUrls,
        IReadOnlyList<string> excludeSourceUrls,
        IReadOnlyList<string> includeDomains,
        IReadOnlyList<string> excludeDomains)
    {
        StaticDomains = staticDomains;
        SourceUrls = sourceUrls;
        ExcludeSourceUrls = excludeSourceUrls;
        IncludeDomains = includeDomains;
        ExcludeDomains = excludeDomains;
    }

    /// <summary>
    /// Читает новые ключи элемента <c>configs[]</c>. Мусорный URL не роняет конфиг: он пропускается
    /// с предупреждением в журнал.
    /// </summary>
    /// <param name="config">Элемент <c>configs[]</c>.</param>
    /// <param name="staticDomains">Значение ключа <c>domains</c>, прочитанное как есть.</param>
    /// <param name="logger">Куда писать про пропущенных ключах.</param>
    public static DomainSourceConfig Read(JsonElement config, string[]? staticDomains, ILogger logger)
    {
        return new DomainSourceConfig(
            staticDomains ?? [],
            ReadUrls(config, "domainSources", logger),
            ReadUrls(config, "excludeSources", logger),
            ReadStrings(config, "includeDomains"),
            ReadStrings(config, "excludeDomains")
        );
    }

    private static IReadOnlyList<string> ReadUrls(JsonElement config, string propertyName, ILogger logger)
    {
        if (!config.TryGetProperty(propertyName, out var element) ||
            element.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var urls = new List<string>();

        foreach (var item in element.EnumerateArray())
        {
            // источник - строка: URL, file:// URI или путь к файлу; режим загрузки общий для всех (fetchViaFakeRange)
            var value = item.ValueKind == JsonValueKind.String
                ? item.GetString()
                : null;

            if (!TryNormalizeSource(value, out var source))
            {
                logger.WriteLog($"FakeIpDnsApp: ключ '{propertyName}' содержит не URL и не путь к файлу - пропущен: '{value}'");
                continue;
            }

            if (!urls.Contains(source))
            {
                urls.Add(source);
            }
        }

        return urls;
    }

    private static IReadOnlyList<string> ReadStrings(JsonElement config, string propertyName)
    {
        if (!config.TryGetProperty(propertyName, out var element) ||
            element.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var values = new List<string>();

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var value = item.GetString();

            if (!string.IsNullOrWhiteSpace(value))
            {
                values.Add(value.Trim());
            }
        }

        return values;
    }

    /// <summary>
    /// Источник обязан быть абсолютным http/https URL, file:// URI или абсолютным путём к файлу: именно
    /// так их понимает <see cref="DefaultDomainSourceDownloader"/>. Вид нормализуется через <see cref="Uri.AbsoluteUri"/>.
    /// </summary>
    private static bool TryNormalizeSource(string? value, out string source)
    {
        source = "";

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is ("http" or "https") || uri.IsFile)
            {
                source = uri.AbsoluteUri;
                return true;
            }
        }
        else if (Path.IsPathRooted(trimmed))
        {
            // путь, который Uri не смог разобрать (абсолютный путь Linux без схемы file://)
            source = trimmed;
            return true;
        }

        return false;
    }
}
