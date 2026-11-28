using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DnsServerCore.ApplicationCommon;
using TechnitiumLibrary.Net;
using TechnitiumLibrary.Net.Dns;
using TechnitiumLibrary.Net.Dns.ResourceRecords;
using TechnitiumLibrary.Net.Http.Client;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Загрузчик источника по умолчанию - реализация абстракции <see cref="IDomainSourceDownloader"/>,
/// которой приложение работает без тестовой подмены.
///
/// Два режима соединения задаются одним глобальным ключом <c>fetchViaFakeRange</c>
/// (<see cref="DomainSourceOptions.FetchViaFakeRange"/>):
/// <list type="number">
///   <item><c>false</c> (по умолчанию) - как у штатных приложений DNS-сервера (<c>AdvancedBlockingApp</c>):
///   <see cref="HttpClientNetworkHandler"/> с <c>Proxy</c> и <c>NetworkType</c> из настроек сервера и
///   <c>DnsClient</c> на базе <see cref="IDnsServer.DirectQueryAsync(DnsQuestionRecord, int, CancellationToken)"/>.
///   Имя источника разрешает сам сервер, адрес получается настоящий, соединение прямое. Разрешение идёт
///   <c>DirectQueryAsync</c>, а не обычным <c>ResolveAsync</c>: прямой запрос не проходит через
///   <c>App.PostProcessAsync</c>.</item>
///   <item><c>true</c> - на фейковый адрес источника из собственного диапазона приложения: TCP-соединение
///   устанавливается на адрес, который приложение отдаёт клиентам за этим доменом. URL, <c>Host</c> и SNI при
///   этом остаются именем источника, DNS не запрашивается вовсе. Режим нужен там, где локальный трафик сервера
///   не доезжает до фейкового адреса (в <c>output</c> цепочке nft, когда подмена работает только в <c>forward</c>).</item>
/// </list>
///
/// Кроме HTTP поддерживается локальный источник: <c>file://</c> URI или обычный путь к файлу. такой
/// источник приложение не ломает, он читается с тем же условным обновлением по времени файла; режим
/// <c>fetchViaFakeRange</c> к нему не применяется.
///
/// Ошибки не бросаются: таймаут, 4xx/5xx, обрыв соединения и слишком большое тело возвращаются как
/// <see cref="DomainFetchStatus.Failed"/> - по ним приложение продолжает работать по прежней копии.
/// Тело читается с потолком <see cref="DomainSourceOptions.MaxResponseBodyBytes"/>.
/// </summary>
public sealed class DefaultDomainSourceDownloader : IDomainSourceDownloader, IDisposable
{
    /// <summary>User-Agent штатных приложений Technitium DNS Server.</summary>
    public const string UserAgent = "Technitium DNS Server";

    private const int BufferSize = 64 * 1024;

    /// <summary>Разрешение имени источника ради одной строки журнала не съедает весь таймаут загрузки.</summary>
    private const int ResolveForLogSeconds = 5;

    private readonly IDnsServer? DnsServer;
    private readonly HttpClient? HttpClient;
    private readonly int TimeoutSeconds;

    /// <param name="dnsServer">Сервер, через который разрешается имя источника; null - системный резолвер (тесты и автономный запуск).</param>
    /// <param name="timeoutSeconds">Таймаут одного обращения к источнику.</param>
    public DefaultDomainSourceDownloader(IDnsServer? dnsServer, int timeoutSeconds)
    {
        DnsServer = dnsServer;
        TimeoutSeconds = timeoutSeconds;

        if (dnsServer is null)
        {
            return;
        }

        var handler = new HttpClientNetworkHandler
        {
            NetworkType = HttpClientNetworkHandler.GetNetworkType(dnsServer.IPv6Mode),
            DnsClient = new DirectQueryDnsClient(dnsServer, timeoutSeconds)
        };

        // прокси на сервере может быть не настроен - тогда источник достигается напрямую
        if (dnsServer.Proxy is not null)
        {
            handler.Proxy = dnsServer.Proxy;
        }

        HttpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };

        HttpClient.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        HttpClient.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
    }

    public Task<DomainFetchResult> FetchAsync(DomainSourceRequest request, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(DomainFetchResult.Failed("fetch cancelled", request.FakeRangeAddress));
        }

        if (TryGetLocalPath(request.Url, out var localPath))
        {
            return Task.FromResult(FetchLocalFile(localPath, request.Cached));
        }

        return FetchHttpAsync(request, cancellationToken);
    }

    /// <summary>
    /// Запрос к источнику с условными заголовками по сохранённой копии: <c>If-None-Match</c> по ETag и
    /// <c>If-Modified-Since</c> по времени копии. Вынесено отдельно, чтобы заголовки проверялись тестом
    /// без обращения в сеть.
    /// </summary>
    public static HttpRequestMessage CreateRequest(string url, DomainSourceEntry? cached)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);

        if (!string.IsNullOrWhiteSpace(cached?.ETag))
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", cached!.ETag);
        }

        // дата HTTP имеет точность в секунду; сервер мог не отдавать Last-Modified - тогда по времени загрузки копии
        var since = cached?.LastModified ?? cached?.FetchedAtUtc;

        if (since is not null && since > DateTimeOffset.UnixEpoch)
        {
            request.Headers.TryAddWithoutValidation(
                "If-Modified-Since",
                since.Value.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture));
        }

        return request;
    }

    private async Task<DomainFetchResult> FetchHttpAsync(DomainSourceRequest request, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return DomainFetchResult.Failed($"unsupported source url: {request.Url}", request.FakeRangeAddress);
        }

        // таймаут один на весь обмен: и на заголовки, и на чтение тела
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));

        try
        {
            if (request.FakeRangeAddress is not null)
            {
                return await FetchViaFakeRangeAsync(uri, request, timeout.Token);
            }

            if (HttpClient is null)
            {
                return DomainFetchResult.Failed("no HTTP client: the downloader was created without a DNS server");
            }

            // адрес нужен для строки журнала: на роутере без него не понять, куда реально ушёл запрос
            var connectedTo = await ResolveForLogAsync(uri.Host, cancellationToken);

            using var httpRequest = CreateRequest(uri.AbsoluteUri, request.Cached);
            using var response = await HttpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            return await ToResultAsync(response, connectedTo, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return DomainFetchResult.Failed($"source did not answer within {TimeoutSeconds} s", request.FakeRangeAddress);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException
                                   || ex is TaskCanceledException or UriFormatException or SocketException)
        {
            return DomainFetchResult.Failed(ex.Message, request.FakeRangeAddress);
        }
    }

    /// <summary>
    /// Запрос на фейковый адрес источника из диапазона приложения: URL, <c>Host</c> и SNI остаются именем
    /// источника, подменяется только адрес TCP-соединения. Разрешение имени при этом не нужно вовсе.
    /// </summary>
    private async Task<DomainFetchResult> FetchViaFakeRangeAsync(
        Uri uri,
        DomainSourceRequest request,
        CancellationToken cancellationToken)
    {
        var fakeAddress = request.FakeRangeAddress!;
        var port = uri.Port;

        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = true
        };

        handler.ConnectCallback = async (message, connectCancellationToken) =>
        {
            var tcp = new TcpClient();

            try
            {
                await tcp.ConnectAsync(IPAddress.Parse(fakeAddress), port, connectCancellationToken);
                return tcp.GetStream();
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
        };

        using var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(TimeoutSeconds)
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");

        using var httpRequest = CreateRequest(uri.AbsoluteUri, request.Cached);
        using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        return await ToResultAsync(response, fakeAddress, cancellationToken);
    }

    private static async Task<DomainFetchResult> ToResultAsync(
        HttpResponseMessage response,
        string connectedTo,
        CancellationToken cancellationToken)
    {
        switch (response.StatusCode)
        {
            case HttpStatusCode.NotModified:
                return DomainFetchResult.NotModified(connectedTo);

            case HttpStatusCode.OK:
                return await ReadBodyAsync(response, connectedTo, cancellationToken);

            default:
                return DomainFetchResult.Failed($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}", connectedTo);
        }
    }

    private static async Task<DomainFetchResult> ReadBodyAsync(
        HttpResponseMessage response,
        string connectedTo,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);

        using var buffer = new MemoryStream();
        var chunk = new byte[BufferSize];
        var total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);

            if (read == 0)
            {
                break;
            }

            buffer.Write(chunk, 0, read);
            total += read;

            if (total > DomainSourceOptions.MaxResponseBodyBytes)
            {
                return DomainFetchResult.Failed(
                    $"source body is bigger than {DomainSourceOptions.MaxResponseBodyBytes} bytes", connectedTo);
            }
        }

        var body = Encoding.UTF8.GetString(buffer.ToArray());
        var etag = response.Headers.ETag?.Tag;
        DateTimeOffset? lastModified = response.Content.Headers.LastModified is { } value
            ? new DateTimeOffset(value.UtcDateTime, TimeSpan.Zero)
            : null;

        return DomainFetchResult.Updated(body, etag, lastModified, connectedTo);
    }

    /// <summary>
    /// Адрес источника для строки журнала: имя разрешается тем же <see cref="DirectQueryDnsClient"/>, каким
    /// польётся сам HTTP-запрос. Неудача разрешения не ломает загрузку - в журнал пойдёт имя хоста.
    /// </summary>
    private async Task<string> ResolveForLogAsync(string host, CancellationToken cancellationToken)
    {
        if (DnsServer is null || IPAddress.TryParse(host, out _))
        {
            return host;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(TimeoutSeconds, ResolveForLogSeconds)));

        try
        {
            var dnsClient = new DirectQueryDnsClient(DnsServer!, TimeoutSeconds);
            var types = DnsServer!.IPv6Mode == IPv6Mode.Disabled
                ? new[] { DnsResourceRecordType.A }
                : new[] { DnsResourceRecordType.A, DnsResourceRecordType.AAAA };

            var addresses = new List<string>();

            foreach (var type in types)
            {
                var response = await dnsClient.ResolveAsync(new DnsQuestionRecord(host, type, DnsClass.IN), timeout.Token);

                var parsed = type == DnsResourceRecordType.A
                    ? DnsClient.ParseResponseA(response)
                    : DnsClient.ParseResponseAAAA(response);

                foreach (var address in parsed)
                {
                    addresses.Add(address.ToString());
                }
            }

            return addresses.Count > 0
                ? string.Join(", ", addresses)
                : $"{host} (address not found)";
        }
        catch (Exception)
        {
            // строка журнала не причина ронять загрузку: сам запрос имя разрешит сам
            return host;
        }
    }

    /// <summary>Локальный источник: file:// URI или уже готовый путь к файлу.</summary>
    private static bool TryGetLocalPath(string url, out string path)
    {
        path = "";

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            path = uri.LocalPath;
            return true;
        }

        if (!Path.IsPathRooted(url))
        {
            return false;
        }

        path = url;
        return true;
    }

    private static DomainFetchResult FetchLocalFile(string path, DomainSourceEntry? cached)
    {
        if (!File.Exists(path))
        {
            return DomainFetchResult.Failed($"local source file not found: {path}");
        }

        try
        {
            var lastWriteUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);

            // то же условное обновление, что и у HTTP: файл не тронут - список не меняется
            if (cached?.LastModified == lastWriteUtc)
            {
                return DomainFetchResult.NotModified(path);
            }

            if (new FileInfo(path).Length > DomainSourceOptions.MaxResponseBodyBytes)
            {
                return DomainFetchResult.Failed(
                    $"local source is bigger than {DomainSourceOptions.MaxResponseBodyBytes} bytes", path);
            }

            return DomainFetchResult.Updated(File.ReadAllText(path), null, lastWriteUtc, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DomainFetchResult.Failed($"{path}: {ex.Message}");
        }
    }

    public void Dispose()
    {
        HttpClient?.Dispose();
    }
}
