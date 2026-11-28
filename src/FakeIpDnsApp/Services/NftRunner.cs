using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace FakeIpDnsApp.Services;

/// <summary>
/// Запуск локального <c>nft</c> CLI: скрипт отдаётся на <c>nft --file -</c> (stdin), поэтому сколько бы
/// команд в нём ни было — это один процесс и одна транзакция ядра.
/// </summary>
public sealed class NftRunner : INftRunner
{
    private const string NFT = "nft";

    public async Task<NftRunResult> RunAsync(string script, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(NFT)
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
        };

        psi.ArgumentList.Add("--file");
        psi.ArgumentList.Add("-");

        using var process = Process.Start(psi)!;

        // stderr читается параллельно работе со stdin: переполненный буфер pipe остановил бы nft,
        // и WaitForExitAsync не вернулся бы никогда.
        var errorTask = process.StandardError.ReadToEndAsync();

        // nft читает скрипт до EOF и только потом отправляет команды: stdin нужно закрыть.
        using (var input = process.StandardInput)
        {
            await input.WriteAsync(script.AsMemory(), cancellationToken);
        }

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                // отмена не должна оставлять nft с незакрытым stdin
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // процесс уже завершился сам
            }

            throw;
        }

        return new NftRunResult(process.ExitCode, await errorTask);
    }
}
