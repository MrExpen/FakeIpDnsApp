using System;
using System.Collections.Concurrent;
using System.Numerics;
using FakeIpDnsApp.Mapping;

namespace FakeIpDnsApp.Benchmarks;

/// <summary>
/// Таблица памяти: сколько байт занимает одна запись маппинга в хранилище и в ConcurrentDictionary.
/// Замеры делаются на живом куче (после полной сборки мусора) плюс суммарные аллокации потока.
/// </summary>
public static class MemoryReport
{
    private const int Count = 1_000_000;

    private static object? _keep;

    public static void Run()
    {
        Console.WriteLine($"Записей маппинга: {Count}");
        Console.WriteLine();
        Console.WriteLine($"{"структура",-24} {"байт всего",14} {"байт на запись",16} {"аллокации",14}");

        Measure("Ipv4MappingStore", () =>
        {
            var store = new Ipv4MappingStore(Count, 3600U);

            foreach (var key in KeyStream.NextUInt32(Count))
            {
                store.TryPut(key, key ^ 0xC6120000U);
            }

            _keep = store;

            return store.Bytes;
        });

        Measure("ConcurrentDictionary", () =>
        {
            var map = new ConcurrentDictionary<uint, uint>();

            foreach (var key in KeyStream.NextUInt32(Count))
            {
                map.TryAdd(key, key ^ 0xC6120000U);
            }

            _keep = map;

            return 0;
        });

        Measure("Ipv6MappingStore", () =>
        {
            var store = new Ipv6MappingStore(Count, 3600U);

            foreach (var key in KeyStream.NextUInt128(Count))
            {
                store.TryPut(key, key ^ 0xC6120000C6120000UL);
            }

            _keep = store;

            return store.Bytes;
        });

        Measure("ConcurrentDictionary64", () =>
        {
            var map = new ConcurrentDictionary<UInt128, UInt128>();

            foreach (var key in KeyStream.NextUInt128(Count))
            {
                map.TryAdd(key, key ^ 0xC6120000C6120000UL);
            }

            _keep = map;

            return 0;
        });
    }

    private static void Measure(string name, Func<long> build)
    {
        _keep = null;

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var before = GC.GetTotalMemory(forceFullCollection: true);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        build();

        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var live = GC.GetTotalMemory(forceFullCollection: true) - before;

        Console.WriteLine($"{name,-24} {live,14:N0} {(double)live / Count,16:N1} {allocated,14:N0}");
    }
}
