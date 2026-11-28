using System;
using System.Collections.Concurrent;
using BenchmarkDotNet.Attributes;
using FakeIpDnsApp.Mapping;

namespace FakeIpDnsApp.Benchmarks;

/// <summary>
/// То же сравнение для IPv6: хранилище с ключом UInt128 против ConcurrentDictionary&lt;UInt128,UInt128&gt;.
/// </summary>
[MemoryDiagnoser]
public class Ipv6LookupBenchmarks
{
    private const int Count = 100_000;

    private Ipv6MappingStore _store = null!;
    private ConcurrentDictionary<UInt128, UInt128> _map = null!;
    private UInt128[] _keys = null!;
    private int _index;

    [GlobalSetup]
    public void Setup()
    {
        _keys = KeyStream.NextUInt128(Count);

        _store = new Ipv6MappingStore(Count, 3600U);
        _map = new ConcurrentDictionary<UInt128, UInt128>();

        for (var i = 0; i < Count; i++)
        {
            var fake = _keys[i] ^ 0xC6120000C6120000UL;

            _store.TryPut(_keys[i], fake);
            _map.TryAdd(_keys[i], fake);
        }
    }

    [Benchmark(Baseline = true)]
    public UInt128 DictionaryHit()
    {
        var key = Next();

        _map.TryGetValue(key, out var value);

        return value;
    }

    [Benchmark]
    public UInt128 StoreHit()
    {
        var key = Next();

        _store.TryGet(key, out var value);

        return value;
    }

    [Benchmark]
    public bool DictionaryPut()
    {
        var key = Next();
        var value = key ^ 0xC6120000C6120000UL;

        return _map.TryAdd(key, value) || _map.TryUpdate(key, value, value ^ 1UL);
    }

    [Benchmark]
    public bool StorePut()
    {
        var key = Next();

        return _store.TryPut(key, key ^ 0xC6120000C6120000UL);
    }

    private UInt128 Next()
    {
        var index = _index++;

        if (index >= _keys.Length)
        {
            index = _index = 0;
        }

        return _keys[index];
    }
}
