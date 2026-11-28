namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Исход обращения к источнику.
/// </summary>
public enum DomainFetchStatus
{
    /// <summary>Источник прислал новое содержимое - список нужно пересобрать.</summary>
    Updated,

    /// <summary>Источник ответил 304 по сохранённому ETag/Last-Modified: список не менялся, пересборка не нужна.</summary>
    NotModified,

    /// <summary>Источник не ответил (таймаут, 4xx/5xx, обрыв, слишком большое тело). Работаем по прежней копии.</summary>
    Failed
}
