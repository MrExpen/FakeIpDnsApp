using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FakeIpDnsApp.Services;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Движок обновления списков доменов: дисковые копии, фоновый цикл по <see cref="PeriodicTimer"/>,
/// пересборка снапшота и его публикация.
///
/// Порядок работы такой, каким он нужен DNS-серверу:
/// <list type="number">
///   <item><see cref="LoadFromDisk"/> - сразу строит снапшот по диску, сети не ждёт;</item>
///   <item><see cref="Start"/> - запускает фоновый цикл с короткой стартовой задержкой;</item>
///   <item><see cref="RefreshAsync"/> - один проход по всем источникам; снапшот подменяется одной ссылкой,
///   только если хоть один источник принёс новые данные (304 пересборки не требует).</item>
/// </list>
///
/// Источник, который не ответил, ничего не ломает: его домены берутся из дисковой копии сколько угодно
/// долго, в журнал пишется предупреждение с возрастом копии.
///
/// Режим <c>fetchViaFakeRange</c> выбирает, куда идти за списком: на реальный адрес источника или на его
/// фейковый адрес из собственного диапазона приложения (<see cref="IFakeRangeGateway"/>). Фейкового адреса нет
/// (источник задан IP-адресом, разрешение не дало адресных записей) - источник считается неудачным,
/// работает дисковая копия.
///
/// Диапазоны (<see cref="RangeConfig"/>) и их аллокаторы движок не создаёт и не трогает: он получает их
/// готовыми и передаёт в новый снапшот те же объекты, поэтому обновление списков не сбрасывает позицию
/// кольца адресов.
/// </summary>
public sealed class DomainSourceUpdater : IDisposable
{
    private readonly DomainSourceOptions Options;
    private readonly IReadOnlyList<RangeConfig> Configs;
    private readonly IReadOnlyList<DomainSourceConfig> SourceConfigs;
    private readonly bool IgnoreCase;
    private readonly ILogger Logger;
    private readonly DomainSourceStore Store;
    private readonly IDomainSourceDownloader Downloader;
    private readonly bool OwnsDownloader;
    private readonly IFakeRangeGateway? FakeRange;
    private readonly Action<DomainSnapshot> Publish;
    private readonly CancellationTokenSource CancellationTokenSource = new();

    /// <summary>
    /// Диапазон, которому принадлежит каждый URL источника: в режиме <c>fetchViaFakeRange</c> фейковый адрес
    /// арендуется именно из него. Общий URL нескольких диапазонов принадлежит первому из них.
    /// </summary>
    private readonly Dictionary<string, RangeConfig> SourceRange = new(StringComparer.Ordinal);

    /// <summary>
    /// Последние известные дисковые копии по URL. Нужны, чтобы не перечитывать файл источника каждый цикл
    /// и чтобы условный GET строился по сохранённому ETag. Трогаются только из цикла обновления.
    /// </summary>
    private readonly Dictionary<string, DomainSourceEntry> Copies = new(StringComparer.Ordinal);

    private Task? LoopTask;
    private DomainSnapshot Snapshot;
    private bool Disposed;
    private readonly TimeSpan InitialDelay;

    /// <summary>Текущий снапшот. Читается без локов: подмена ссылки атомарна.</summary>
    public DomainSnapshot Current => Volatile.Read(ref Snapshot);

    /// <summary>Фон ещё не запущен.</summary>
    public bool IsRunning => LoopTask is not null;

    /// <summary>Фоновый цикл завершился (остановлен <see cref="Dispose"/>) - для диагностики и тестов.</summary>
    public bool IsLoopStopped => LoopTask is { IsCompleted: true };

    /// <param name="options">Общие ключи конфига загрузки списков.</param>
    /// <param name="configs">Диапазоны, созданные приложением (переиспользуются, не пересоздаются).</param>
    /// <param name="sourceConfigs">Ключи источников этих же диапазонов, те же индексы.</param>
    /// <param name="ignoreCase">Регистронезависимый поиск (ключ <c>ignoreCase</c>).</param>
    /// <param name="logger">Журнал DNS-сервера.</param>
    /// <param name="downloader">Загрузчик источника; null - обычный HTTP. Тесты подставляют фейковый.</param>
    /// <param name="publish">Куда приложение принимает каждый новый снапшот.</param>
    /// <param name="initialDelay">Задержка перед первым обращением к сети; null - обычные 2 с.</param>
    /// <param name="fakeRange">Фейковый адрес источника для <c>fetchViaFakeRange</c>; null - режима нет,
    /// источники в этом режиме пропускаются.</param>
    public DomainSourceUpdater(
        DomainSourceOptions options,
        IReadOnlyList<RangeConfig> configs,
        IReadOnlyList<DomainSourceConfig> sourceConfigs,
        bool ignoreCase,
        ILogger logger,
        IDomainSourceDownloader? downloader = null,
        Action<DomainSnapshot>? publish = null,
        TimeSpan? initialDelay = null,
        IFakeRangeGateway? fakeRange = null)
    {
        Options = options;
        Configs = configs;
        SourceConfigs = sourceConfigs;
        IgnoreCase = ignoreCase;
        Logger = logger;
        Store = new DomainSourceStore(options.CachePath, logger);
        Downloader = downloader ?? new DefaultDomainSourceDownloader(null, options.TimeoutSeconds);
        OwnsDownloader = downloader is null;
        FakeRange = fakeRange;
        Publish = publish ?? (_ => { });
        InitialDelay = initialDelay ?? DomainSourceOptions.InitialRefreshDelay;

        // configs[] и его ключи источников индексированы одинаково: URL диапазона i получает тот же диапазон i
        for (var i = 0; i < SourceConfigs.Count && i < Configs.Count; i++)
        {
            foreach (var url in SourceConfigs[i].SourceUrls.Concat(SourceConfigs[i].ExcludeSourceUrls))
            {
                SourceRange.TryAdd(url, Configs[i]);
            }
        }

        // старое состояние - только статические домены: на него проверяется, не фейкуется ли хост источника,
        // пока дисковые копии ещё не прочитаны
        Snapshot = DomainSnapshotBuilder.Build(Configs, SourceConfigs, null, null, IgnoreCase, Options.MaxDomains, Logger);
    }

    /// <summary>
    /// Строит снапшот по дисковым копиям. Сеть не трогает - этим и заканчивается <c>InitializeAsync</c>:
    /// списки будут работать сразу, а фоновый цикл догонит их обновлением.
    /// </summary>
    public DomainSnapshot LoadFromDisk()
    {
        var sourceDomains = new List<IReadOnlyList<string>>(SourceConfigs.Count);
        var excludeSourceDomains = new List<IReadOnlyList<string>>(SourceConfigs.Count);

        foreach (var rules in SourceConfigs)
        {
            sourceDomains.Add(ReadCopies(rules.SourceUrls));
            excludeSourceDomains.Add(ReadCopies(rules.ExcludeSourceUrls));
        }

        return PublishSnapshot(BuildSnapshot(sourceDomains, excludeSourceDomains, "по дисковым копиям"));
    }

    /// <summary>Запускает фоновый цикл обновления. Повторный вызов ничего не добавляет: второй цикл не создается.</summary>
    public void Start()
    {
        if (LoopTask is not null || Disposed)
        {
            return;
        }

        LoopTask = Task.Run(() => RunLoopAsync(CancellationTokenSource.Token));
    }

    /// <summary>
    /// Один проход по всем источникам. Возвращает снапшот, который остался в работе: если ни один источник
    /// не принёс новых данных (304, ошибка, таймаут), прежний снапшот возвращается как есть и не пересобирается.
    /// </summary>
    public async Task<DomainSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (Disposed)
        {
            return Current;
        }

        var fetched = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var changed = false;

        foreach (var url in EnumerateUrls())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await FetchSafelyAsync(url, fetched, cancellationToken))
            {
                changed = true;
            }
        }

        if (!changed)
        {
            return Current;
        }

        var sourceDomains = new List<IReadOnlyList<string>>(SourceConfigs.Count);
        var excludeSourceDomains = new List<IReadOnlyList<string>>(SourceConfigs.Count);

        foreach (var rules in SourceConfigs)
        {
            sourceDomains.Add(Collect(fetched, rules.SourceUrls));
            excludeSourceDomains.Add(Collect(fetched, rules.ExcludeSourceUrls));
        }

        return PublishSnapshot(BuildSnapshot(sourceDomains, excludeSourceDomains, "по загруженным спискам"));
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            // короткая стартовая задержка: приложение уже принимает запросы по дисковым копиям
            await Task.Delay(InitialDelay, cancellationToken);

            await RefreshAsync(cancellationToken);

            using var timer = new PeriodicTimer(Options.RefreshInterval);

            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await RefreshAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // цикл остановлен Dispose() - это штатная остановка
        }
        catch (Exception ex)
        {
            Logger.WriteLog($"FakeIpDnsApp: фоновый цикл обновления доменов остановился: {ex.Message}");
        }
    }

    /// <summary>
    /// Один источник за один вызов: ошибка разбора, сохранения копии или разрешения фейкового адреса не должна
    /// останавливать весь фоновый цикл - она стоит только этому источнику, и он остаётся на дисковой копии.
    /// </summary>
    private async Task<bool> FetchSafelyAsync(
        string url,
        Dictionary<string, IReadOnlyList<string>> fetched,
        CancellationToken cancellationToken)
    {
        try
        {
            return await FetchOneAsync(url, fetched, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.WriteLog($"FakeIpDnsApp: источник {url} обработан с ошибкой, его список не изменён: {ex.Message}");
            fetched[url] = GetCopy(url)?.Domains ?? [];

            return false;
        }
    }

    /// <summary>Обращение к одному источнику и разбор ответа. true - источник принёс новые данные.</summary>
    private async Task<bool> FetchOneAsync(
        string url,
        Dictionary<string, IReadOnlyList<string>> fetched,
        CancellationToken cancellationToken)
    {
        var copy = GetCopy(url);

        // режим fetchViaFakeRange: за списком идём на фейковый адрес источника из собственного диапазона
        var fakeAddress = (string?)null;

        if (Options.FetchViaFakeRange)
        {
            fakeAddress = await GetFakeRangeAddressAsync(url, copy, fetched, cancellationToken);

            if (fakeAddress is null)
            {
                return false;
            }
        }

        var result = await Downloader.FetchAsync(new DomainSourceRequest(url, copy, fakeAddress), cancellationToken);

        Logger.WriteLog(
            $"FakeIpDnsApp: источник {url}: {(Options.FetchViaFakeRange ? "via fake range" : "direct")} -> " +
            (result.ConnectedTo ?? "адрес неизвестен"));

        switch (result.Status)
        {
            case DomainFetchStatus.Updated:
                ParsedDomainList parsed;

                try
                {
                    parsed = DomainListParser.Parse(result.Body ?? "", Options.MaxDomains, IgnoreCase);
                }
                catch (DomainListParseException ex)
                {
                    // битое тело: прежний список источника остаётся в дисковой копии
                    Logger.WriteLog($"FakeIpDnsApp: источник {url} вернул неразбираемое содержимое, список не изменён: {ex.Message}");
                    fetched[url] = copy?.Domains ?? [];
                    return false;
                }

                Logger.WriteLog(parsed.Describe(url));

                var entry = new DomainSourceEntry
                {
                    Url = url,
                    ETag = result.ETag,
                    LastModified = result.LastModified,
                    FetchedAtUtc = DateTimeOffset.UtcNow,
                    Domains = [.. parsed.Domains]
                };

                Copies[url] = entry;
                Store.Save(entry);

                fetched[url] = entry.Domains;
                return true;

            case DomainFetchStatus.NotModified:
                if (copy is null)
                {
                    Logger.WriteLog($"FakeIpDnsApp: источник {url} ответил 304, но сохранённой копии нет - доменов из него в этом цикле не будет");
                    fetched[url] = [];
                    return false;
                }

                Logger.WriteLog($"FakeIpDnsApp: источник {url} не изменился (304): {copy.Domains.Count} доменов");
                fetched[url] = copy.Domains;
                return false;

            default:
                if (copy is null)
                {
                    Logger.WriteLog($"FakeIpDnsApp: источник {url} недоступен ({result.Error}), сохранённой копии нет - доменов из него в этом цикле не будет");
                    fetched[url] = [];
                    return false;
                }

                // протухшая копия работает неограниченно: только предупреждение с её возрастом
                var age = copy.AgeUtc(DateTimeOffset.UtcNow);

                Logger.WriteLog(
                    $"FakeIpDnsApp: источник {url} недоступен ({result.Error}); работаем по дисковой копии от " +
                    $"{copy.FetchedAtUtc.ToUniversalTime():yyyy-MM-dd HH:mm:ss}Z, возраст {DomainSourceOptions.FormatAge(age)}, " +
                    $"{copy.Domains.Count} доменов");

                fetched[url] = copy.Domains;
                return false;
        }
    }

    /// <summary>
    /// Фейковый адрес источника для <c>fetchViaFakeRange</c>: адрес даёт <see cref="IFakeRangeGateway"/>
    /// (разрешение имени сервером, аренда из диапазона источника и пара фейковый → реальный в map).
    /// Хост-литерал (IP-адрес вместо имени) фейкового адреса не имеет: его таблица доменов не касается.
    /// null - фейкового адреса нет: источник в этом цикле неудачен, работает его дисковая копия.
    /// </summary>
    private async Task<string?> GetFakeRangeAddressAsync(
        string url,
        DomainSourceEntry? copy,
        Dictionary<string, IReadOnlyList<string>> fetched,
        CancellationToken cancellationToken)
    {
        var reason = (string?)null;
        var address = (string?)null;

        if (FakeRange is null)
        {
            reason = "fetchViaFakeRange is configured but the app has no fake-ip gateway";
        }
        else if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            reason = $"source url has no host to map: {url}";
        }
        else if (IPAddress.TryParse(uri.Host, out _))
        {
            reason = $"source host is an IP address, it has no fake-ip mapping: {url}";
        }
        else if (!SourceRange.TryGetValue(url, out var range))
        {
            reason = $"source url is not assigned to any range: {url}";
        }
        else
        {
            address = await FakeRange.GetFakeAddressAsync(uri.Host, range, cancellationToken);

            if (address is null)
            {
                reason = $"source host {uri.Host} has no fake-ip address in its range";
            }
        }

        if (address is null)
        {
            Logger.WriteLog(
                $"FakeIpDnsApp: fetchViaFakeRange: {reason}, skipping this source; " +
                $"работаем по дисковой копии ({copy?.Domains.Count ?? 0} доменов)");

            fetched[url] = copy?.Domains ?? [];
        }

        return address;
    }

    private DomainSourceEntry? GetCopy(string url)
    {
        if (Copies.TryGetValue(url, out var known))
        {
            return known;
        }

        var entry = Store.TryRead(url);

        if (entry is not null)
        {
            Copies[url] = entry;
        }

        return entry;
    }

    private IReadOnlyList<string> ReadCopies(IReadOnlyList<string> urls)
    {
        var domains = new List<string>();

        foreach (var url in urls)
        {
            var entry = GetCopy(url);

            if (entry is not null)
            {
                domains.AddRange(entry.Domains);
            }
        }

        return domains;
    }

    private static IReadOnlyList<string> Collect(
        Dictionary<string, IReadOnlyList<string>> fetched,
        IReadOnlyList<string> urls)
    {
        if (urls.Count == 1 && fetched.TryGetValue(urls[0], out var single))
        {
            return single;
        }

        var domains = new List<string>();

        foreach (var url in urls)
        {
            if (fetched.TryGetValue(url, out var list))
            {
                domains.AddRange(list);
            }
        }

        return domains;
    }

    /// <summary>Все URL источников по всем диапазонам, без повторов: один источник загружается один раз за цикл.</summary>
    private IReadOnlyList<string> EnumerateUrls()
    {
        var urls = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rules in SourceConfigs)
        {
            foreach (var url in rules.SourceUrls)
            {
                if (seen.Add(url))
                {
                    urls.Add(url);
                }
            }
        }

        foreach (var rules in SourceConfigs)
        {
            foreach (var url in rules.ExcludeSourceUrls)
            {
                if (seen.Add(url))
                {
                    urls.Add(url);
                }
            }
        }

        return urls;
    }

    private DomainSnapshot BuildSnapshot(
        IReadOnlyList<IReadOnlyList<string>> sourceDomains,
        IReadOnlyList<IReadOnlyList<string>> excludeSourceDomains,
        string reason)
    {
        var snapshot = DomainSnapshotBuilder.Build(
            Configs, SourceConfigs, sourceDomains, excludeSourceDomains, IgnoreCase, Options.MaxDomains, Logger);

        Logger.WriteLog($"FakeIpDnsApp: список доменов пересобран {reason}: {snapshot.DomainCount} доменов, {Configs.Count} диапазонов");

        return snapshot;
    }

    private DomainSnapshot PublishSnapshot(DomainSnapshot snapshot)
    {
        Volatile.Write(ref Snapshot, snapshot);
        Publish(snapshot);

        return snapshot;
    }

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }

        Disposed = true;

        CancellationTokenSource.Cancel();

        try
        {
            // перечитывание конфига не должно ждать, пока цикл досидит до таймаута источника
            LoopTask?.Wait(DomainSourceOptions.DisposeTimeout);
        }
        catch (Exception)
        {
            // отмена или ошибка цикла: они уже разобраны в RunLoopAsync
        }

        CancellationTokenSource.Dispose();

        if (OwnsDownloader && Downloader is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
