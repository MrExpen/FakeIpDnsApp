using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using TechnitiumLibrary;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Общие ключи <c>dnsApp.config</c>, которые описывают загрузку списков доменов.
///
/// Значения по умолчанию: период обновления 60 мин, таймаут источника 10 с, не больше 200 000 доменов,
/// дисковая копия в папке <c>fakeip-domains</c> рядом со сборкой приложения.
/// </summary>
public sealed class DomainSourceOptions
{
    /// <summary>Период фонового обновления списков, если <c>domainRefreshIntervalMinutes</c> не указан.</summary>
    public const int DefaultRefreshIntervalMinutes = 60;

    /// <summary>Таймаут одного обращения к источнику, если <c>domainSourceTimeoutSeconds</c> не указан.</summary>
    public const int DefaultTimeoutSeconds = 10;

    /// <summary>
    /// Потолок доменов: на один источник и на объединённый результат.
    ///
    /// Он держит приложение в заданном лимите памяти: 200 000 имён - это десятки мегабайт, а не гигабайты.
    /// </summary>
    public const int DefaultMaxDomains = 200_000;

    /// <summary>Имя папки дисковой копии, если <c>domainCachePath</c> не указан.</summary>
    public const string DefaultCacheFolderName = "fakeip-domains";

    /// <summary>
    /// Максимальный размер ответа источника. Тело больше - источник считается недоступным: список ограничен
    /// <see cref="DefaultMaxDomains"/> доменами, читать десятки мегабайт ради них незачем.
    /// </summary>
    public const int MaxResponseBodyBytes = 32 * 1024 * 1024;

    /// <summary>Задержка перед первым обращением к сети: <c>InitializeAsync</c> не должен ждать источник.</summary>
    public static readonly TimeSpan InitialRefreshDelay = TimeSpan.FromSeconds(2);

    /// <summary>Сколько ждать завершения фонового цикла при <see cref="DomainSourceUpdater.Dispose"/>.</summary>
    public static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Период фонового обновления списков.</summary>
    public TimeSpan RefreshInterval { get; }

    /// <summary>Период фонового обновления в минутах - как его задаёт ключ <c>domainRefreshIntervalMinutes</c>.</summary>
    public int RefreshIntervalMinutes => (int)RefreshInterval.TotalMinutes;

    /// <summary>Таймаут одного обращения к источнику.</summary>
    public int TimeoutSeconds { get; }

    /// <summary>Потолок количества доменов.</summary>
    public int MaxDomains { get; }

    /// <summary>Папка, где лежат файлы дисковой копии по одному на источник.</summary>
    public string CachePath { get; }

    /// <summary>
    /// Куда идти за списком: false (по умолчанию) - на реальный адрес источника, true - на фейковый адрес
    /// источника из собственного диапазона приложения. Ключ <c>fetchViaFakeRange</c>.
    /// </summary>
    public bool FetchViaFakeRange { get; }

    /// <summary>Период в минутах - как его задаёт конфиг.</summary>
    public DomainSourceOptions(int refreshIntervalMinutes, int timeoutSeconds, int maxDomains, string cachePath, bool fetchViaFakeRange = false)
        : this(TimeSpan.FromMinutes(refreshIntervalMinutes), timeoutSeconds, maxDomains, cachePath, fetchViaFakeRange)
    {
    }

    /// <summary>
    /// Тот же набор опций, но с периодом точнее минуты: конфиг такой возможности не даёт, она нужна
    /// тестам фонового цикла и точным настройкам.
    /// </summary>
    public DomainSourceOptions(TimeSpan refreshInterval, int timeoutSeconds, int maxDomains, string cachePath, bool fetchViaFakeRange = false)
    {
        if (refreshInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(refreshInterval),
                "domainRefreshIntervalMinutes must be 1 minute or more.");
        }

        if (timeoutSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(timeoutSeconds),
                "domainSourceTimeoutSeconds must be 1 second or more.");
        }

        if (maxDomains < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDomains),
                "maxDomains must be 1 domain or more.");
        }

        if (string.IsNullOrWhiteSpace(cachePath))
        {
            throw new ArgumentException("domainCachePath must not be empty.", nameof(cachePath));
        }

        RefreshInterval = refreshInterval;
        TimeoutSeconds = timeoutSeconds;
        MaxDomains = maxDomains;
        CachePath = cachePath;
        FetchViaFakeRange = fetchViaFakeRange;
    }

    /// <summary>
    /// Читает корневые ключи конфига. Относительный <c>domainCachePath</c> считается относительно папки
    /// приложения - там же, где лежит <c>dnsApp.config</c>.
    /// </summary>
    /// <param name="config">Корень <c>dnsApp.config</c>.</param>
    /// <param name="applicationFolder">Папка приложения (<see cref="DnsServerCore.ApplicationCommon.IDnsServer.ApplicationFolder"/>).</param>
    public static DomainSourceOptions Read(JsonElement config, string applicationFolder)
    {
        var cachePath = config.GetPropertyValue("domainCachePath", null);

        if (string.IsNullOrWhiteSpace(cachePath))
        {
            cachePath = Path.Combine(applicationFolder, DefaultCacheFolderName);
        }
        else if (!Path.IsPathRooted(cachePath))
        {
            cachePath = Path.Combine(applicationFolder, cachePath);
        }

        return new DomainSourceOptions(
            config.GetPropertyValue("domainRefreshIntervalMinutes", DefaultRefreshIntervalMinutes),
            config.GetPropertyValue("domainSourceTimeoutSeconds", DefaultTimeoutSeconds),
            config.GetPropertyValue("maxDomains", DefaultMaxDomains),
            cachePath,
            config.GetPropertyValue("fetchViaFakeRange", false)
        );
    }

    /// <summary>Возраст дисковой копии в человекочитаемом виде - для предупреждения в журнал.</summary>
    public static string FormatAge(TimeSpan age)
    {
        if (age.TotalDays >= 1)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} сут {1} ч", (int)age.TotalDays, age.Hours);
        }

        if (age.TotalHours >= 1)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} ч {1} мин", (int)age.TotalHours, age.Minutes);
        }

        if (age.TotalMinutes >= 1)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} мин", age.Minutes);
        }

        return "меньше минуты";
    }
}
