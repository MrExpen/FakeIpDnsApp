using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Дисковая копия одного источника: { url, etag, lastModified, fetchedAtUtc, domains[] }.
///
/// Это то, по чему приложение работает, когда источник недоступен: возраст копии считается по
/// <see cref="FetchedAtUtc"/>, условный GET строится по <see cref="ETag"/> и <see cref="LastModified"/>.
/// </summary>
public sealed class DomainSourceEntry
{
    /// <summary>URL источника в нормализованном виде.</summary>
    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    /// <summary>Сохранённый <c>ETag</c> ответа источника - для <c>If-None-Match</c>.</summary>
    [JsonPropertyName("etag")]
    public string? ETag { get; set; }

    /// <summary>Сохранённый <c>Last-Modified</c> ответа источника - для <c>If-Modified-Since</c>.</summary>
    [JsonPropertyName("lastModified")]
    public DateTimeOffset? LastModified { get; set; }

    /// <summary>Когда копия была скачана в последний раз.</summary>
    [JsonPropertyName("fetchedAtUtc")]
    public DateTimeOffset FetchedAtUtc { get; set; }

    /// <summary>Домены, которые были в этом источнике на момент последней успешной загрузки.</summary>
    [JsonPropertyName("domains")]
    public List<string> Domains { get; set; } = [];

    /// <summary>Возраст копии на момент <paramref name="nowUtc"/>.</summary>
    public TimeSpan AgeUtc(DateTimeOffset nowUtc)
    {
        return nowUtc - FetchedAtUtc;
    }
}
