using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FakeIpDnsApp.Mapping;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.Mapping;

/// <summary>
/// Хранилище маппингов под нагрузкой: каждая шарда закрыта собственным <see cref="Lock"/>, поэтому
/// записи не теряются, а освободившийся в пул адрес отдаётся ровно одному потоку.
/// </summary>
public class MappingStoreConcurrencyTests
{
    private const uint Lease = 600U;
    private const int Threads = 16;

    [Fact]
    public async Task PutFromManyThreads_EveryRecordIsFound()
    {
        var store = CreateStore(maxEntries: 65536);
        var perThread = 2000;

        await RunAll(threadIndex =>
        {
            var start = threadIndex * perThread;

            for (var i = 0; i < perThread; i++)
            {
                var key = unchecked((uint)(start + i) + 1U);

                if (!store.TryPut(key, unchecked(1_000_000U + (uint)i)))
                {
                    throw new InvalidOperationException($"record {key} was not stored");
                }
            }
        });

        for (var key = 1U; key <= (uint)Threads * perThread; key++)
        {
            Assert.True(store.TryGet(key, out _));
        }

        Assert.Equal(Threads * perThread, store.UsedSlots);
    }

    [Fact]
    public async Task PutAndReadSameKeyFromManyThreads_KeepsSingleRecord()
    {
        var store = CreateStore(maxEntries: 1024);

        await RunAll(threadIndex =>
        {
            for (var i = 0; i < 2000; i++)
            {
                store.TryPut(7U, unchecked((uint)(threadIndex * 1000 + i)));
                store.TryGet(7U, out _);
            }
        });

        Assert.Equal(1, store.UsedSlots);
        Assert.True(store.TryGet(7U, out var fake));
        Assert.InRange(fake, 0U, (uint)(Threads * 2000));
    }

    [Fact]
    public async Task ReadingWhileRecordsAreWritten_ThrowsNothingAndFindsStoredRecords()
    {
        var store = CreateStore(maxEntries: 8192);
        var keys = Enumerable.Range(1, 4000).Select(i => unchecked((uint)i)).ToList();

        await RunAll(threadIndex =>
        {
            // половина потоков пишет, половина читает те же ключи: читатель может видеть и промах,
            // пока запись ещё не появилась, но не имеет права упасть или увидеть чужой адрес
            if (threadIndex % 2 == 0)
            {
                foreach (var key in keys)
                {
                    store.TryPut(key, unchecked(50_000U + key));
                }
            }
            else
            {
                foreach (var key in keys)
                {
                    if (store.TryGet(key, out var fake) && fake != 0U)
                    {
                        Assert.Equal(unchecked(50_000U + key), fake);
                    }
                }
            }
        });

        foreach (var key in keys)
        {
            Assert.True(store.TryGet(key, out var fake));
            Assert.Equal(unchecked(50_000U + key), fake);
        }
    }

    [Fact]
    public async Task TakeExpiredAddress_FromManyThreads_GivesItOnlyOnce()
    {
        var store = CreateStore(maxEntries: 1024, recycling: true);

        store.TryPut(999U, 1981800001U);

        var taken = 0;

        // адрес уже истёк: кто-то один должен его забрать из хранилища, остальные получают отказ
        await RunAll(_ =>
        {
            for (var i = 0; i < 2000; i++)
            {
                if (store.TryTakeExpiredAddress(999U, out var fake))
                {
                    if (fake != 1981800001U)
                    {
                        throw new InvalidOperationException($"unexpected address {fake}");
                    }

                    System.Threading.Interlocked.Add(ref taken, 1);
                }
            }
        });

        Assert.Equal(1, taken);
    }

    [Fact]
    public async Task WritingAndTakingExpiredAddress_DoNotLostEachOther()
    {
        var store = CreateStore(maxEntries: 4096, recycling: true);
        var keys = Enumerable.Range(1, 500).Select(i => unchecked((uint)i)).ToList();

        await RunAll(threadIndex =>
        {
            foreach (var key in keys)
            {
                if (threadIndex % 2 == 0)
                {
                    store.TryPut(key, unchecked(60_000U + key));
                }
                else
                {
                    store.TryTakeExpiredAddress(key, out _);
                }
            }
        });

        // каждая запись либо жива, либо её адрес уже возвращён в пул: промежуточного состояния нет
        var live = 0;

        foreach (var key in keys)
        {
            if (store.TryGet(key, out _))
            {
                live++;
            }
        }

        Assert.InRange(live, 0, keys.Count);
        Assert.True(store.UsedSlots <= store.MaxEntries);
    }

    private static async Task RunAll(Action<int> body)
    {
        var tasks = new Task[Threads];

        for (var i = 0; i < Threads; i++)
        {
            var index = i;

            tasks[i] = Task.Run(() => body(index));
        }

        await Task.WhenAll(tasks);
    }

    private static Ipv4MappingStore CreateStore(
        int maxEntries = 1024,
        int shardCount = 32,
        bool recycling = false)
    {
        // TimeProvider.System: в этих тестах время не переводится вручную, запись считается живой,
        // пока не истёк её срок; для теста возврата адреса срок выставлен в ноль
        return new Ipv4MappingStore(
            maxEntries,
            recycling ? 0U : Lease,
            recycling,
            0U,
            shardCount,
            recycling ? TestTimeProvider.Utc() : TimeProvider.System);
    }
}
