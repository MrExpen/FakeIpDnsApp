using System;
using System.Reflection;
using FakeIpDnsApp.DomainSources;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Доступ к приватным полям <see cref="App"/> для тестов загрузки доменов - тем же способом, что и
/// <see cref="AppHarness"/> подменяет <c>IIpMap</c>: фейковый загрузчик ставится до InitializeAsync,
/// действующий цикл обновления читается после него.
/// </summary>
public static class DomainSourceApp
{
    private static readonly FieldInfo DownloaderField =
        typeof(App).GetField("DomainDownloader", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("у App нет приватного поля DomainDownloader: каркас тестов разошёлся с App.");

    private static readonly FieldInfo UpdaterField =
        typeof(App).GetField("DomainSources", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("у App нет приватного поля DomainSources: каркас тестов разошёлся с App.");

    private static readonly FieldInfo SnapshotField =
        typeof(App).GetField("Snapshot", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("у App нет приватного поля Snapshot: каркас тестов разошёлся с App.");

    /// <summary>Подменяет загрузчик источника до InitializeAsync - сеть тестам не нужна.</summary>
    public static void SetDownloader(App application, IDomainSourceDownloader? downloader)
    {
        DownloaderField.SetValue(application, downloader);
    }

    /// <summary>Действующий цикл обновления (null - у конфигов своих источников нет, цикла нет).</summary>
    public static DomainSourceUpdater? PeekUpdater(App application)
    {
        return (DomainSourceUpdater?)UpdaterField.GetValue(application);
    }

    /// <summary>Текущий снапшот, который приложение использует для сопоставления доменов.</summary>
    public static DomainSnapshot PeekSnapshot(App application)
    {
        return (DomainSnapshot)SnapshotField.GetValue(application)!;
    }
}
