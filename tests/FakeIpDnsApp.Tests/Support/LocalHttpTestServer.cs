using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Настоящий HTTP-источник на локальном loopback для тестов <c>DefaultDomainSourceDownloader</c>:
/// ответы заготовлены, запросы записываются как их видит сервер.
///
/// Это не подмена HTTP-клиента: тесты проходят реальный обмен (статусы, заголовки ETag/Last-Modified,
/// 304, адрес подключения). Внешней сети не нужно: имя источника разрешается фейковым DNS-сервером
/// тестов либо подменяется фейковым адресом из диапазона приложения.
/// </summary>
public sealed class LocalHttpTestServer : IDisposable
{
    /// <summary>Заготовленный ответ источника.</summary>
    public sealed record CannedResponse(int StatusCode, string? Body, string? ETag, DateTimeOffset? LastModified);

    private readonly TcpListener Listener;
    private readonly CancellationTokenSource CancellationTokenSource = new();
    private readonly ConcurrentQueue<CannedResponse> Answers = new();
    private readonly object Sync = new();
    private readonly List<string> RequestLineList = [];
    private readonly List<Dictionary<string, string>> HeaderList = [];

    private readonly List<Task> Handled = [];

    public int Port { get; }

    /// <summary>Источник на адресе петлевого интерфейса.</summary>
    public string Url => $"http://127.0.0.1:{Port}/list.lst";

    /// <summary>Тот же источник под выдуманным именем: для проверки, что Host остаётся именем источника.</summary>
    public string UrlForHost(string host) => $"http://{host}:{Port}/list.lst";

    /// <summary>Строки запросов в порядке обращения.</summary>
    public IReadOnlyList<string> RequestLines
    {
        get
        {
            lock (Sync)
            {
                return [.. RequestLineList];
            }
        }
    }

    /// <summary>Заголовки каждого запроса.</summary>
    public IReadOnlyList<Dictionary<string, string>> RequestHeaders
    {
        get
        {
            lock (Sync)
            {
                return [.. HeaderList];
            }
        }
    }

    public int RequestCount
    {
        get
        {
            lock (Sync)
            {
                return RequestLineList.Count;
            }
        }
    }

    public LocalHttpTestServer()
    {
        // двойной стек: источник доступен и по 127.0.0.1, и по ::1 - какому пойдёт соединение зависит от теста
        Listener = TcpListener.Create(0);
        Listener.Start();
        Port = ((IPEndPoint)Listener.LocalEndpoint).Port;

        _ = RunAsync(CancellationTokenSource.Token);
    }

    /// <summary>Ответ на следующее обращение (200 с телом и заголовками для условного GET).</summary>
    public void Answer(string body, string? etag = null, DateTimeOffset? lastModified = null)
    {
        Answers.Enqueue(new CannedResponse(200, body, etag, lastModified));
    }

    /// <summary>Ответ на следующее обращение: 304.</summary>
    public void AnswerNotModified()
    {
        Answers.Enqueue(new CannedResponse(304, null, null, null));
    }

    /// <summary>Ответ на следующее обращение: ошибка источника.</summary>
    public void AnswerStatus(int statusCode, string? body = null)
    {
        Answers.Enqueue(new CannedResponse(statusCode, body, null, null));
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await Listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (Exception)
            {
                // Listener.Stop() из Dispose() - штатное завершение
                break;
            }

            lock (Sync)
            {
                Handled.Add(HandleAsync(client, cancellationToken));
            }
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);

                var requestLine = await reader.ReadLineAsync(cancellationToken);

                if (requestLine is null)
                {
                    return;
                }

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                while (true)
                {
                    var line = await reader.ReadLineAsync(cancellationToken);

                    if (line is null || line.Length == 0)
                    {
                        break;
                    }

                    var separator = line.IndexOf(':');

                    if (separator > 0)
                    {
                        headers[line[..separator].Trim()] = line[(separator + 1)..].Trim();
                    }
                }

                lock (Sync)
                {
                    RequestLineList.Add(requestLine);
                    HeaderList.Add(headers);
                }

                Answers.TryDequeue(out var answer);
                answer ??= new CannedResponse(500, "no canned answer", null, null);

                await WriteResponseAsync(stream, answer, cancellationToken);
            }
            catch (Exception)
            {
                // обрыв соединения или отмена: тест проверяет содержимое запросов, а не этот обработчик
            }
        }
    }

    private static async Task WriteResponseAsync(Stream stream, CannedResponse answer, CancellationToken cancellationToken)
    {
        var body = answer.Body ?? "";
        var bodyBytes = Encoding.UTF8.GetBytes(body);

        var head = new StringBuilder();
        head.Append($"HTTP/1.1 {answer.StatusCode} {Reason(answer.StatusCode)}\r\n");
        head.Append($"Content-Length: {bodyBytes.Length}\r\n");
        head.Append("Content-Type: text/plain; charset=utf-8\r\n");
        head.Append("Connection: close\r\n");

        if (answer.ETag is not null)
        {
            head.Append($"ETag: {answer.ETag}\r\n");
        }

        if (answer.LastModified is not null)
        {
            head.Append($"Last-Modified: {answer.LastModified.Value.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture)}\r\n");
        }

        head.Append("\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), cancellationToken);

        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, cancellationToken);
        }

        await stream.FlushAsync(cancellationToken);
    }

    private static string Reason(int statusCode)
    {
        return statusCode switch
        {
            200 => "OK",
            304 => "Not Modified",
            404 => "Not Found",
            500 => "Internal Server Error",
            _ => "Status"
        };
    }

    public void Dispose()
    {
        CancellationTokenSource.Cancel();
        Listener.Stop();

        lock (Sync)
        {
            foreach (var task in Handled)
            {
                try
                {
                    task.Wait(TimeSpan.FromSeconds(2));
                }
                catch (Exception)
                {
                    // обработчик мог быть прерван остановкой слушателя
                }
            }
        }

        CancellationTokenSource.Dispose();
    }
}
