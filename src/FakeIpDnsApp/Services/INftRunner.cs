using System.Threading;
using System.Threading.Tasks;

namespace FakeIpDnsApp.Services;

/// <summary>
/// Запуск <c>nft</c> скриптом: все команды скрипта применяются одной транзакцией.
///
/// Выделено из <see cref="LocalNftIpMap"/>, чтобы генерацию скриптов и число запусков <c>nft</c>
/// можно было тестировать без самого <c>nft</c>: <c>nft</c> — это Linux.
/// </summary>
public interface INftRunner
{
    /// <summary>
    /// Отдаёт скрипт на stdin <c>nft --file -</c> и возвращает код выхода вместе со stderr.
    /// </summary>
    /// <param name="script">Команды <c>nft</c>, по одной на строку.</param>
    /// <param name="cancellationToken">Отменяет ожидание завершения процесса.</param>
    public Task<NftRunResult> RunAsync(string script, CancellationToken cancellationToken);
}
