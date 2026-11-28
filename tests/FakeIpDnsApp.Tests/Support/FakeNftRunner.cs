using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FakeIpDnsApp.Services;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Фейковый <see cref="INftRunner"/>: запоминает каждый скрипт, который приложение собрало для <c>nft</c>,
/// и отвечает заранее заготовленным результатом.
///
/// Подменяет сам запуск процесса <c>nft</c> (это Linux), поэтому <see cref="LocalNftIpMap"/> тестируется
/// целиком: сколько процессов получилось на один вызов маппинга и что именно в них уехало.
/// </summary>
public sealed class FakeNftRunner : INftRunner
{
    /// <summary>Так nft отвечает на add element по ключу map, который уже занят другим значением.</summary>
    public static readonly NftRunResult ElementBusy = new(1, "Error: Could not process rule: File exists\n");

    /// <summary>Так nft отвечает на команду к таблице или карте, которой нет.</summary>
    public static readonly NftRunResult NoSuchTable = new(1, "Error: Could not process rule: No such file or directory\n");

    private readonly List<string> ScriptList = [];

    private readonly Queue<NftRunResult> ResultQueue = new();

    /// <summary>Все скрипты по порядку запусков.</summary>
    public IReadOnlyList<string> Scripts => ScriptList;

    public int RunCount => ScriptList.Count;

    /// <summary>Результаты следующих запусков по порядку. Пустая очередь — успех, как у отработавшего nft.</summary>
    public void Enqueue(params NftRunResult[] results)
    {
        lock (ResultQueue)
        {
            foreach (var result in results)
            {
                ResultQueue.Enqueue(result);
            }
        }
    }

    public Task<NftRunResult> RunAsync(string script, CancellationToken cancellationToken)
    {
        lock (ScriptList)
        {
            ScriptList.Add(script);
        }

        NftRunResult result;

        lock (ResultQueue)
        {
            result = ResultQueue.Count > 0 ? ResultQueue.Dequeue() : new NftRunResult(0, "");
        }

        return Task.FromResult(result);
    }

    /// <summary>Забыть записанные скрипты: следующий assert считает только новые запуски.</summary>
    public void Clear()
    {
        lock (ScriptList)
        {
            ScriptList.Clear();
        }
    }
}
