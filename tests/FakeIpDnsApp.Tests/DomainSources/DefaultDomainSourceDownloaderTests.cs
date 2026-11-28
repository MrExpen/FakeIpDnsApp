using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FakeIpDnsApp.DomainSources;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.DomainSources;

/// <summary>
/// Загрузчик источника по умолчанию: условные заголовки, локальные файлы и оба режима соединения
/// (<c>fetchViaFakeRange</c> - на фейковый адрес источника, по умолчанию - на его настоящий адрес).
///
/// HTTP-обмен настоящий, но локальный: источник слушает loopback (<see cref="LocalHttpTestServer"/>),
/// внешняя сеть тестам не нужна.
/// </summary>
public class DefaultDomainSourceDownloaderTests : IDisposable
{
    private readonly TempCacheDirectory Directory = new();
    private readonly FakeLogger Logger = new();

    [Fact]
    public void CreateRequest_FirstFetchHasNoConditionalHeaders()
    {
        using var request = DefaultDomainSourceDownloader.CreateRequest("https://lists.example.org/list.lst", null);

        Assert.Equal(System.Net.Http.HttpMethod.Get, request.Method);
        Assert.Equal("https://lists.example.org/list.lst", request.RequestUri!.ToString());
        Assert.False(request.Headers.Contains("If-None-Match"));
        Assert.False(request.Headers.Contains("If-Modified-Since"));
    }

    [Fact]
    public void CreateRequest_UsesSavedETagAndLastModified()
    {
        var cached = new DomainSourceEntry
        {
            Url = "https://lists.example.org/list.lst",
            ETag = "\"abc123\"",
            LastModified = new DateTimeOffset(2026, 2, 14, 9, 0, 0, TimeSpan.Zero),
            FetchedAtUtc = new DateTimeOffset(2026, 2, 14, 10, 0, 0, TimeSpan.Zero)
        };

        using var request = DefaultDomainSourceDownloader.CreateRequest(cached.Url, cached);

        Assert.Equal("\"abc123\"", Assert.Single(request.Headers.GetValues("If-None-Match")));
        Assert.Equal("Sat, 14 Feb 2026 09:00:00 GMT", Assert.Single(request.Headers.GetValues("If-Modified-Since")));
    }

    [Fact]
    public void CreateRequest_WithoutLastModifiedFallsBackToFetchTimeOfCopy()
    {
        var cached = new DomainSourceEntry
        {
            Url = "https://lists.example.org/list.lst",
            FetchedAtUtc = new DateTimeOffset(2026, 2, 14, 10, 0, 0, TimeSpan.Zero)
        };

        using var request = DefaultDomainSourceDownloader.CreateRequest(cached.Url, cached);

        Assert.False(request.Headers.Contains("If-None-Match"));
        Assert.Equal("Sat, 14 Feb 2026 10:00:00 GMT", Assert.Single(request.Headers.GetValues("If-Modified-Since")));
    }

    [Fact]
    public async Task FetchLocalFile_ByPathReadsBodyAndReportsFileTime()
    {
        var path = WriteLocalSource("a.example.com\nb.example.com");

        using var downloader = new DefaultDomainSourceDownloader(null, timeoutSeconds: 5);
        var result = await downloader.FetchAsync(new DomainSourceRequest(path, null, null), CancellationToken.None);

        Assert.Equal(DomainFetchStatus.Updated, result.Status);
        Assert.Equal("a.example.com\nb.example.com", result.Body);
        Assert.Equal(new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero), result.LastModified);

        // в журнал идёт путь, по которому читали файл
        Assert.Equal(path, result.ConnectedTo);
    }

    [Fact]
    public async Task FetchLocalFile_ByFileUriIsSameSource()
    {
        var path = WriteLocalSource("a.example.com");
        var uri = new Uri(path).AbsoluteUri;

        using var downloader = new DefaultDomainSourceDownloader(null, timeoutSeconds: 5);
        var result = await downloader.FetchAsync(new DomainSourceRequest(uri, null, null), CancellationToken.None);

        Assert.Equal(DomainFetchStatus.Updated, result.Status);
        Assert.Equal("a.example.com", result.Body);
    }

    [Fact]
    public async Task FetchLocalFile_UnchangedFileAnswersNotModified()
    {
        var path = WriteLocalSource("a.example.com");
        var lastWrite = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);

        var cached = new DomainSourceEntry
        {
            Url = path,
            LastModified = lastWrite,
            FetchedAtUtc = lastWrite
        };

        using var downloader = new DefaultDomainSourceDownloader(null, timeoutSeconds: 5);
        var result = await downloader.FetchAsync(new DomainSourceRequest(path, cached, null), CancellationToken.None);

        // файл не тронут - списка нет в теле, и пересборки снапшота не будет
        Assert.Equal(DomainFetchStatus.NotModified, result.Status);
    }

    [Fact]
    public async Task FetchLocalFile_MissingFileIsFailureNotException()
    {
        var path = Path.Combine(Directory.Path, "missing.lst");

        using var downloader = new DefaultDomainSourceDownloader(null, timeoutSeconds: 5);
        var result = await downloader.FetchAsync(new DomainSourceRequest(path, null, null), CancellationToken.None);

        Assert.Equal(DomainFetchStatus.Failed, result.Status);
        Assert.Contains("not found", result.Error);
    }

    [Fact]
    public async Task Fetch_WithoutDnsServerDoesNotMakeHttpRequest()
    {
        // загрузчик без сервера не умеет разрешать имена: отказ, а не зависание и не исключение
        using var downloader = new DefaultDomainSourceDownloader(null, timeoutSeconds: 5);
        var result = await downloader.FetchAsync(
            new DomainSourceRequest("https://lists.example.org/list.lst", null, null),
            CancellationToken.None);

        Assert.Equal(DomainFetchStatus.Failed, result.Status);
        Assert.Contains("no HTTP client", result.Error);
    }

    [Fact]
    public async Task Fetch_CancelledTokenStopsBeforeAnyWork()
    {
        using var downloader = new DefaultDomainSourceDownloader(null, timeoutSeconds: 5);
        using var cts = new CancellationTokenSource();

        cts.Cancel();

        var result = await downloader.FetchAsync(
            new DomainSourceRequest("https://lists.example.org/list.lst", null, null),
            cts.Token);

        Assert.Equal(DomainFetchStatus.Failed, result.Status);
    }

    [Fact]
    public async Task FetchViaFakeRange_ConnectsToFakeAddressAndKeepsSourceHost()
    {
        using var server = new LocalHttpTestServer();
        var lastModified = new DateTimeOffset(2026, 2, 14, 9, 0, 0, TimeSpan.Zero);

        server.Answer("a.example.com\nb.example.com", etag: "\"v1\"", lastModified: lastModified);

        var url = server.UrlForHost("lists.example.org");

        using var downloader = new DefaultDomainSourceDownloader(null, timeoutSeconds: 10);
        var result = await downloader.FetchAsync(
            new DomainSourceRequest(url, null, "127.0.0.1"),
            CancellationToken.None);

        Assert.Equal(DomainFetchStatus.Updated, result.Status);
        Assert.Equal("a.example.com\nb.example.com", result.Body);
        Assert.Equal("\"v1\"", result.ETag);
        Assert.Equal(lastModified, result.LastModified);

        // соединение ушло на фейковый адрес, а сервер источника увидел имя источника
        Assert.Equal("127.0.0.1", result.ConnectedTo);
        Assert.Equal($"lists.example.org:{server.Port}", server.RequestHeaders[0]["Host"]);
        Assert.Equal("GET /list.lst HTTP/1.1", server.RequestLines[0]);
    }

    [Fact]
    public async Task FetchViaFakeRange_SendsConditionalHeadersAndAccepts304()
    {
        using var server = new LocalHttpTestServer();

        server.AnswerNotModified();

        var url = server.UrlForHost("lists.example.org");
        var cached = new DomainSourceEntry
        {
            Url = url,
            ETag = "\"v1\"",
            FetchedAtUtc = DateTimeOffset.UtcNow
        };

        using var downloader = new DefaultDomainSourceDownloader(null, timeoutSeconds: 10);
        var result = await downloader.FetchAsync(
            new DomainSourceRequest(url, cached, "127.0.0.1"),
            CancellationToken.None);

        Assert.Equal(DomainFetchStatus.NotModified, result.Status);
        Assert.Equal("127.0.0.1", result.ConnectedTo);
        Assert.Equal("\"v1\"", server.RequestHeaders[0]["If-None-Match"]);
    }

    [Fact]
    public async Task FetchViaFakeRange_SourceErrorIsFailureWithAddressOfAttempt()
    {
        using var server = new LocalHttpTestServer();

        server.AnswerStatus(404, "no such list");

        using var downloader = new DefaultDomainSourceDownloader(null, timeoutSeconds: 10);
        var result = await downloader.FetchAsync(
            new DomainSourceRequest(server.UrlForHost("lists.example.org"), null, "127.0.0.1"),
            CancellationToken.None);

        Assert.Equal(DomainFetchStatus.Failed, result.Status);
        Assert.Contains("HTTP 404", result.Error);
        Assert.Equal("127.0.0.1", result.ConnectedTo);
    }

    [Fact]
    public async Task FetchDirect_ResolvesSourceHostThroughDnsServer()
    {
        using var server = new LocalHttpTestServer();

        server.Answer("a.example.com");

        var dnsServer = new FakeDnsServer();

        // сервер источника знает и A, и AAAA: сервер тестов отвечает на оба запроса, как это делает
        // существующий домен (иначе библиотека сочла бы разрешение неудачным)
        dnsServer.SetUpstream(
            "lists.example.org",
            DnsMessages.A("lists.example.org", "127.0.0.1"),
            DnsMessages.Aaaa("lists.example.org", "::1"));

        using var downloader = new DefaultDomainSourceDownloader(dnsServer, timeoutSeconds: 10);
        var result = await downloader.FetchAsync(
            new DomainSourceRequest(server.UrlForHost("lists.example.org"), null, null),
            CancellationToken.None);

        Assert.True(result.Status == DomainFetchStatus.Updated, $"источник не ответил: {result.Error}");

        // имя источника разрешил сам сервер (DirectQueryAsync), и именно этот адрес ушёл в журнал
        Assert.Contains(dnsServer.DirectQueries, x => x.Name == "lists.example.org" && x.Type == TechnitiumLibrary.Net.Dns.ResourceRecords.DnsResourceRecordType.A);
        Assert.Contains("127.0.0.1", result.ConnectedTo);
    }

    [Fact]
    public async Task RefreshThroughUpdater_LocalFileSourceIsUsedAndSavedToDiskCopy()
    {
        var path = WriteLocalSource("a.example.com\nb.example.com");

        var updater = DomainSourceTestKit.Updater(
            DomainSourceTestKit.Options(Directory),
            [DomainSourceTestKit.Range()],
            [DomainSourceTestKit.Rules(sourceUrls: [path])],
            Logger,
            new DefaultDomainSourceDownloader(null, timeoutSeconds: 5),
            publish: null);

        var snapshot = await updater.RefreshAsync();

        Assert.True(snapshot.DomainToRange.ContainsKey("a.example.com"));
        Assert.Single(DomainSourceTestKit.CopyFiles(Directory));

        // второй проход: файл не менялся - источник отвечает 304, снапшот не пересобирается
        var repeated = await updater.RefreshAsync();

        Assert.Same(snapshot, repeated);
        Assert.Contains(Logger.Messages, x => x.Contains("не изменился (304)"));
    }

    private string WriteLocalSource(string body)
    {
        var path = Path.Combine(Directory.Path, "local-source.lst");

        File.WriteAllText(path, body);

        return path;
    }

    public void Dispose()
    {
        Directory.Dispose();
    }
}
