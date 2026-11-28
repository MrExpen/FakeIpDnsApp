using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using FakeIpDnsApp.Mapping;

namespace FakeIpDnsApp.Benchmarks;

/// <summary>
/// Пропускная способность хранилища маппингов против ConcurrentDictionary&lt;uint,uint&gt;:
/// попадание, промах, обновление записи и конкурентный поиск 16 потоков.
/// Таблица заполнена на 100 000 записей - как средний рабочий конфиг с maxEntries по диапазону /16.
/// </summary>
[MemoryDiagnoser]
public class LookupBenchmarks
{
    private const int Count = 100_000;
    private const int Threads = 16;
    private const int OpsPerThread = 2048;

    private Ipv4MappingStore _store = null!;
    private ConcurrentDictionary<uint, uint> _map = null!;

    /// <summary>Ключи, которые есть в таблице.</summary>
    private uint[] _keys = null!;

    /// <summary>Ключи, которых в таблице нет.</summary>
    private uint[] _misses = null!;

    private int _index;

    [GlobalSetup]
    public void Setup()
    {
        _keys = KeyStream.NextUInt32(Count);
        _misses = new uint[Count];

        _store = new Ipv4MappingStore(Count, 3600U);
        _map = new ConcurrentDictionary<uint, uint>();

        for (var i = 0; i < Count; i++)
        {
            var fake = _keys[i] ^ 0xC6120000U;

            _store.TryPut(_keys[i], fake);
            _map.TryAdd(_keys[i], fake);

            _misses[i] = _keys[i] ^ 0x7FFFFFFFU;

            if (_map.TryGetValue(_misses[i], out _))
            {
                _misses[i] ^= 0x12345U;
            }
        }
    }

    [Benchmark(Baseline = true)]
    public uint DictionaryHit()
    {
        var key = Next(_keys);

        _map.TryGetValue(key, out var value);

        return value;
    }

    [Benchmark]
    public uint StoreHit()
    {
        var key = Next(_keys);

        _store.TryGet(key, out var value);

        return value;
    }

    [Benchmark]
    public uint DictionaryMiss()
    {
        var key = Next(_misses);

        _map.TryGetValue(key, out var value);

        return value;
    }

    [Benchmark]
    public uint StoreMiss()
    {
        var key = Next(_misses);

        _store.TryGet(key, out var value);

        return value;
    }

    [Benchmark]
    public bool DictionaryPut()
    {
        var key = Next(_keys);
        var value = key ^ 0xC6120000U;

        return _map.TryAdd(key, value) || _map.TryUpdate(key, value, value ^ 1U);
    }

    [Benchmark]
    public bool StorePut()
    {
        var key = Next(_keys);

        return _store.TryPut(key, key ^ 0xC6120000U);
    }

    [Benchmark]
    public uint DictionaryHitParallel()
    {
        return RunParallel((thread) =>
        {
            var sum = 0U;

            for (var i = 0; i < OpsPerThread; i++)
            {
                _map.TryGetValue(_keys[(thread * OpsPerThread + i) % _keys.Length], out var value);
                sum += value;
            }

            return sum;
        });
    }

    [Benchmark]
    public uint StoreHitParallel()
    {
        return RunParallel((thread) =>
        {
            var sum = 0U;

            for (var i = 0; i < OpsPerThread; i++)
            {
                _store.TryGet(_keys[(thread * OpsPerThread + i) % _keys.Length], out var value);
                sum += value;
            }

            return sum;
        });
    }

    private static uint RunParallel(Func<int, uint> work)
    {
        var tasks = new Task<uint>[Threads];

        for (var thread = 0; thread < Threads; thread++)
        {
            var index = thread;

            tasks[index] = Task.Run(() => work(index));
        }

        Task.WhenAll(tasks).GetAwaiter().GetResult();

        var sum = 0U;

        foreach (var task in tasks)
        {
            sum += task.Result;
        }

        return sum;
    }

    private uint Next(uint[] keys)
    {
        var index = _index++;

        if (index >= keys.Length)
        {
            index = _index = 0;
        }

        return keys[index];
    }
}
