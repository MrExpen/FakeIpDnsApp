using System;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Результат обращения к источнику: статус, тело ответа, заголовки для следующей условной запроски и
/// адрес, куда реально ушёл запрос.
/// </summary>
public sealed class DomainFetchResult
{
    /// <summary>Чем закончилось обращение.</summary>
    public DomainFetchStatus Status { get; }

    /// <summary>Тело ответа при <see cref="DomainFetchStatus.Updated"/>.</summary>
    public string? Body { get; }

    /// <summary>Пришедший <c>ETag</c> - сохранить его для <c>If-None-Match</c>.</summary>
    public string? ETag { get; }

    /// <summary>Пришедший <c>Last-Modified</c> - сохранить его для <c>If-Modified-Since</c>.</summary>
    public DateTimeOffset? LastModified { get; }

    /// <summary>Текст ошибки при <see cref="DomainFetchStatus.Failed"/> - он идёт в предупреждение журнала.</summary>
    public string? Error { get; }

    /// <summary>
    /// Куда реально ушёл запрос: фейковый адрес из диапазона приложения (режим <c>fetchViaFakeRange</c>) либо
    /// адрес, который сервер разрешил для хоста источника. Нужен для строки журнала: на роутере без неё не
    /// понять, каким путём пошла загрузка списка.
    /// </summary>
    public string? ConnectedTo { get; }

    private DomainFetchResult(
        DomainFetchStatus status,
        string? body,
        string? etag,
        DateTimeOffset? lastModified,
        string? error,
        string? connectedTo)
    {
        Status = status;
        Body = body;
        ETag = etag;
        LastModified = lastModified;
        Error = error;
        ConnectedTo = connectedTo;
    }

    /// <summary>Источник прислал новое содержимое.</summary>
    public static DomainFetchResult Updated(string body, string? etag, DateTimeOffset? lastModified, string? connectedTo = null)
    {
        return new DomainFetchResult(DomainFetchStatus.Updated, body, etag, lastModified, null, connectedTo);
    }

    /// <summary>Источник ответил 304.</summary>
    public static DomainFetchResult NotModified(string? connectedTo = null)
    {
        return new DomainFetchResult(DomainFetchStatus.NotModified, null, null, null, null, connectedTo);
    }

    /// <summary>Источник не ответил.</summary>
    public static DomainFetchResult Failed(string error, string? connectedTo = null)
    {
        return new DomainFetchResult(DomainFetchStatus.Failed, null, null, null, error, connectedTo);
    }
}
