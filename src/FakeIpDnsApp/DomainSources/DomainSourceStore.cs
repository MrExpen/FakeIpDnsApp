using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FakeIpDnsApp.Services;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Хранилище дисковых копий: по файлу на источник в <c>domainCachePath</c>.
///
/// Имя файла выводится из URL (<c>хост-хешsha256.json</c>), чтобы один и тот же источник узнавался
/// между перезапусками приложения. Запись атомарная: тело пишется во временный файл и подменяется
/// <see cref="File.Replace(string,string,string)"/> - оборванная запись не может остаться копией.
///
/// Битый или отсутствующий файл не роняет приложение: <see cref="TryRead"/> отвечает null, и источник
/// в этом цикле считается недополученным.
/// </summary>
public sealed class DomainSourceStore
{
    private const int HashNameLength = 32;
    private const int HostNameLength = 40;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false
    };

    private readonly ILogger Logger;

    /// <summary>Папка, где лежат файлы копий.</summary>
    public string CachePath { get; }

    public DomainSourceStore(string cachePath, ILogger logger)
    {
        CachePath = cachePath;
        Logger = logger;
    }

    /// <summary>Файл копии этого источника.</summary>
    public string GetFilePath(string url)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

        return Path.Combine(CachePath, $"{GetHostPart(url)}-{hash[..HashNameLength]}.json");
    }

    /// <summary>
    /// Читает копию источника. null - копии нет или она не читается; исключение не бросается никогда.
    /// </summary>
    public DomainSourceEntry? TryRead(string url)
    {
        var filePath = GetFilePath(url);

        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(filePath);
            var entry = JsonSerializer.Deserialize<DomainSourceEntry>(json, SerializerOptions);

            if (entry is null || entry.Domains is null)
            {
                Logger.WriteLog($"FakeIpDnsApp: дисковая копия источника пуста: {filePath}");
                return null;
            }

            return entry;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            Logger.WriteLog($"FakeIpDnsApp: дисковую копию источника прочитать не удалось: {filePath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Сохраняет копию источника атомарно. Ошибки записи не роняют обновление: данные цикла уже в памяти,
    /// а на следующем цикле копия запишется снова.
    /// </summary>
    public void Save(DomainSourceEntry entry)
    {
        var filePath = GetFilePath(entry.Url);
        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            Directory.CreateDirectory(CachePath);

            File.WriteAllText(tempPath, JsonSerializer.Serialize(entry, SerializerOptions));

            if (File.Exists(filePath))
            {
                File.Replace(tempPath, filePath, null);
            }
            else
            {
                File.Move(tempPath, filePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Logger.WriteLog($"FakeIpDnsApp: сохранить дисковую копию источника не удалось: {filePath}: {ex.Message}");

            TryDeleteTemp(tempPath);
        }
    }

    private void TryDeleteTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (IOException)
        {
            // удалить огрызок не вышло: он не мешает ничему, кроме свободного места на диске
        }
    }

    private static string GetHostPart(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return "source";
        }

        var host = uri.Host.ToLowerInvariant();
        var builder = new StringBuilder(Math.Min(host.Length, HostNameLength));

        foreach (var c in host)
        {
            if (builder.Length == HostNameLength)
            {
                break;
            }

            if (c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c is '.' or '-')
            {
                builder.Append(c);
            }
        }

        return builder.Length > 0 ? builder.ToString() : "source";
    }
}
