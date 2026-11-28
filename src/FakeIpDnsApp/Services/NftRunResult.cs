namespace FakeIpDnsApp.Services;

/// <summary>
/// Результат запуска <c>nft</c>: код выхода процесса и то, что <c>nft</c> написал в stderr.
/// По stderr <see cref="LocalNftIpMap"/> различает занятый ключ map и настоящую ошибку.
/// </summary>
public sealed record NftRunResult(int ExitCode, string StandardError)
{
    /// <summary>Команды скрипта отработали без ошибки.</summary>
    public bool Success => ExitCode == 0;
}
