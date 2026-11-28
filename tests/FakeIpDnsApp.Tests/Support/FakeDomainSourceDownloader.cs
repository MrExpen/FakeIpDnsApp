using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FakeIpDnsApp.DomainSources;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Фейковый <see cref="IDomainSourceDownloader"/>: отвечает заготовленным результатом на каждый URL,
/// поэтому тесты обновления списков доменов не ходят в сеть.
///
/// Подменяет сам HTTP-обмен по образцу <see cref="FakeNftRunner"/>: тестируемый код при этом настоящий -
/// парсер, дисковая копия, приоритеты include/exclude и публикация снапшота.
/// </summary>
public sealed class FakeDomainSourceDownloader : IDomainSourceDownloader, IDisposable
{
    /// <summary>Обращение к источнику: URL, какой адрес был выбран для соединения и какая дисковая копия была у обновителя.</summary>
    public sealed record Request(string Url, string? FakeRangeAddress, string? ETag, DateTimeOffset? LastModified);

    private readonly Dictionary<string, DomainFetchResult> Answers = new(StringComparer.Ordinal);

    private readonly List<Request> RequestList = [];

    /// <summary>Все обращения по порядку.</summary>
    public IReadOnlyList<Request> Requests => RequestList;

    public int FetchCount => RequestList.Count;

    /// <summary>Насколько тянуть ответ - имитация медленного источника.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Задерживает ответ только для этого URL (остальные отвечают сразу).</summary>
    public string? SlowUrl { get; set; }

    public bool IsDisposed { get; private set; }

    /// <summary>Источник отвечает 200 с этим телом (текст или JSON - парсер определяет сам).</summary>
    public void Answer(string url, string body, string? etag = null, DateTimeOffset? lastModified = null, string? connectedTo = null)
    {
        Answers[url] = DomainFetchResult.Updated(body, etag, lastModified, connectedTo);
    }

    /// <summary>Источник отвечает 304: содержимое не менялось.</summary>
    public void AnswerNotModified(string url, string? connectedTo = null)
    {
        Answers[url] = DomainFetchResult.NotModified(connectedTo);
    }

    /// <summary>Источник не отвечает: таймаут, 4xx/5xx, обрыв.</summary>
    public void AnswerFailure(string url, string error = "no route to host", string? connectedTo = null)
    {
        Answers[url] = DomainFetchResult.Failed(error, connectedTo);
    }

    /// <summary>Сбросить заготовленные ответы: источник начинает отвечать как недоступный.</summary>
    public void ClearAnswers()
    {
        Answers.Clear();
    }

    public async Task<DomainFetchResult> FetchAsync(DomainSourceRequest request, CancellationToken cancellationToken)
    {
        lock (RequestList)
        {
            RequestList.Add(new Request(
                request.Url,
                request.FakeRangeAddress,
                request.Cached?.ETag,
                request.Cached?.LastModified));
        }

        if (Delay > TimeSpan.Zero && (SlowUrl is null || SlowUrl == request.Url))
        {
            await Task.Delay(Delay, cancellationToken);
        }

        if (!Answers.TryGetValue(request.Url, out var answer))
        {
            return DomainFetchResult.Failed($"no canned answer for {request.Url}");
        }

        // фейковый источник «соединяется» туда, куда его послали: как это делает настоящий загрузчик,
        // чтобы строка журнала via fake range -> <адрес> проверялась тестами
        if (answer.ConnectedTo is null && request.FakeRangeAddress is not null)
        {
            return answer.Status switch
            {
                DomainFetchStatus.Updated => DomainFetchResult.Updated(
                    answer.Body ?? "", answer.ETag, answer.LastModified, request.FakeRangeAddress),
                DomainFetchStatus.NotModified => DomainFetchResult.NotModified(request.FakeRangeAddress),
                _ => DomainFetchResult.Failed(answer.Error ?? "source did not answer", request.FakeRangeAddress)
            };
        }

        return answer;
    }

    public void Dispose()
    {
        IsDisposed = true;
    }
}
