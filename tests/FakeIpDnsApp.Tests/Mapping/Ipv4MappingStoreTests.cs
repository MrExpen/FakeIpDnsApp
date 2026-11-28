using System;
using System.Collections.Generic;
using System.Net;
using FakeIpDnsApp.Mapping;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.Mapping;

/// <summary>
/// Хранилище маппингов IPv4: ключ — реальный адрес, поиск по хешу с линейным пробингом, ленивая
/// инвалидация по времени жизни записи и отдельный флаг возврата освободившегося адреса в пул.
/// </summary>
public class Ipv4MappingStoreTests
{
    private const uint Lease = 600U;

    [Fact]
    public void TryPut_ThenTryGet_ReturnsSameFakeAddress()
    {
        var store = CreateStore();

        Assert.True(store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.0")));

        Assert.True(store.TryGet(Ip("93.184.216.34"), out var fake));
        Assert.Equal(Ip("198.18.0.0"), fake);
        Assert.Equal(1, store.UsedSlots);
    }

    [Fact]
    public void TryGet_UnknownRealAddress_IsMiss()
    {
        var store = CreateStore();

        store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.0"));

        Assert.False(store.TryGet(Ip("93.184.216.35"), out var fake));
        Assert.Equal(0U, fake);
    }

    [Fact]
    public void TryPut_SameRealAddressTwice_KeepsSingleSlotAndUpdatesFakeAddress()
    {
        var store = CreateStore();

        Assert.True(store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.0")));
        Assert.True(store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.7")));

        Assert.Equal(1, store.UsedSlots);
        Assert.True(store.TryGet(Ip("93.184.216.34"), out var fake));
        Assert.Equal(Ip("198.18.0.7"), fake);
    }

    [Fact]
    public void TryGet_AfterLeaseExpires_IsMiss()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(time: time);

        Assert.True(store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.0")));

        time.AdvanceSeconds(Lease - 1);
        Assert.True(store.TryGet(Ip("93.184.216.34"), out _));

        time.AdvanceSeconds(1);
        Assert.False(store.TryGet(Ip("93.184.216.34"), out _));
    }

    [Fact]
    public void ExpiredRecord_RenewedByNewPut_IsFoundAgain()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(time: time);

        store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.0"));
        time.AdvanceSeconds(Lease + 1);

        Assert.False(store.TryGet(Ip("93.184.216.34"), out _));

        Assert.True(store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.5")));

        Assert.True(store.TryGet(Ip("93.184.216.34"), out var fake));
        Assert.Equal(Ip("198.18.0.5"), fake);
        Assert.Equal(1, store.UsedSlots);
    }

    [Fact]
    public void OneRealAddress_OnManyDomains_KeepsSingleRecord()
    {
        var store = CreateStore(maxEntries: 1024);

        // 400 доменов с одним реальным адресом: запись одна, адрес пула один
        for (var i = 0; i < 400; i++)
        {
            Assert.True(store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.0")));
        }

        Assert.Equal(1, store.UsedSlots);
    }

    [Fact]
    public void ManyRealAddresses_InDifferentDomains_AreAllFound()
    {
        var store = CreateStore(maxEntries: 1024);
        var keys = new List<uint>();

        for (var i = 1; i <= 500; i++)
        {
            var key = Ip($"10.0.{i / 256}.{i % 256}");
            keys.Add(key);

            Assert.True(store.TryPut(key, unchecked(0xC6120000U + (uint)i)));
        }

        foreach (var (key, index) in Index(keys))
        {
            Assert.True(store.TryGet(key, out var fake));
            Assert.Equal(unchecked(0xC6120000U + (uint)(index + 1)), fake);
        }
    }

    [Fact]
    public void FullStore_RejectsNewRecord_AndKeepsExistingOnesReadable()
    {
        var store = CreateStore(maxEntries: 64, shardCount: 1);
        var limit = store.MaxEntries;

        var keys = new List<uint>();

        for (var i = 0; i < limit; i++)
        {
            var key = unchecked((uint)i + 1U);
            keys.Add(key);

            Assert.True(store.TryPut(key, unchecked(1000U + (uint)i)));
        }

        Assert.Equal(limit, store.UsedSlots);
        Assert.False(store.TryPut(100_000U, 200_000U));

        // отказ сохранить запись не должен ломать то, что уже сохранено
        foreach (var (key, index) in Index(keys))
        {
            Assert.True(store.TryGet(key, out var fake));
            Assert.Equal(unchecked(1000U + (uint)index), fake);
        }
    }

    [Fact]
    public void ExpiredRecords_FreeSpaceForNewRecord()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(maxEntries: 64, shardCount: 1, time: time);

        for (var i = 0; i < store.MaxEntries; i++)
        {
            Assert.True(store.TryPut(unchecked((uint)i + 1U), unchecked(1000U + (uint)i)));
        }

        Assert.False(store.TryPut(100_000U, 200_000U));

        time.AdvanceSeconds(Lease);

        // записи истекли, их слоты снова пригодны: новая запись встаёт вместо истёкшей
        Assert.True(store.TryPut(100_000U, 200_000U));
        Assert.True(store.TryGet(100_000U, out var fake));
        Assert.Equal(200_000U, fake);
    }

    [Fact]
    public void ChainOfProbing_StillFindsEveryRecordAfterExpiredSlotsAreReused()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(maxEntries: 32, shardCount: 1, time: time);

        for (var i = 0; i < store.MaxEntries; i++)
        {
            Assert.True(store.TryPut(unchecked((uint)i + 1U), unchecked(1000U + (uint)i)));
        }

        time.AdvanceSeconds(Lease);

        var fresh = new List<uint>();

        for (var i = 0; i < store.MaxEntries; i++)
        {
            var key = unchecked(50_000U + (uint)i);
            fresh.Add(key);

            Assert.True(store.TryPut(key, unchecked(9000U + (uint)i)));
        }

        foreach (var (key, index) in Index(fresh))
        {
            Assert.True(store.TryGet(key, out var fake));
            Assert.Equal(unchecked(9000U + (uint)index), fake);
        }
    }

    [Fact]
    public void ZeroRealAddress_IsNeverStoredOrFound()
    {
        var store = CreateStore();

        // ноль — признак пустого слота, ключом он быть не может
        Assert.False(store.TryPut(0U, Ip("198.18.0.0")));
        Assert.False(store.TryGet(0U, out _));
        Assert.Equal(0, store.UsedSlots);
    }

    [Fact]
    public void TakeExpiredAddress_IsDisabledByDefault()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(time: time);

        Assert.False(store.IsAddressRecyclingEnabled);

        store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.0"));
        time.AdvanceSeconds(Lease + 3600);

        Assert.False(store.TryTakeExpiredAddress(Ip("93.184.216.34"), out var fake));
        Assert.Equal(0U, fake);
    }

    [Fact]
    public void TakeExpiredAddress_ReturnsAddressOnceAfterDelay()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(recycling: true, recycleDelay: 300U, time: time);

        store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.0"));

        time.AdvanceSeconds(Lease - 1);
        Assert.False(store.TryTakeExpiredAddress(Ip("93.184.216.34"), out _));

        time.AdvanceSeconds(1);
        Assert.False(store.TryTakeExpiredAddress(Ip("93.184.216.34"), out _));

        time.AdvanceSeconds(299);
        Assert.False(store.TryTakeExpiredAddress(Ip("93.184.216.34"), out _));

        time.AdvanceSeconds(1);

        Assert.True(store.TryTakeExpiredAddress(Ip("93.184.216.34"), out var fake));
        Assert.Equal(Ip("198.18.0.0"), fake);

        // тот же адрес второй раз в пул не отдаётся
        Assert.False(store.TryTakeExpiredAddress(Ip("93.184.216.34"), out _));
    }

    [Fact]
    public void TakenAddress_LeavesSlotUsableForNewRecord()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(maxEntries: 64, shardCount: 1, recycling: true, time: time);

        store.TryPut(Ip("10.0.0.1"), Ip("198.18.0.1"));
        time.AdvanceSeconds(Lease);

        Assert.True(store.TryTakeExpiredAddress(Ip("10.0.0.1"), out _));

        Assert.True(store.TryPut(Ip("10.0.0.2"), Ip("198.18.0.2")));
        Assert.True(store.TryGet(Ip("10.0.0.2"), out var fake));
        Assert.Equal(Ip("198.18.0.2"), fake);
    }

    [Fact]
    public void RecycleDelayCanBeChangedWhenConfigIsReread()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(recycling: true, recycleDelay: 0U, time: time);

        store.TryPut(Ip("93.184.216.34"), Ip("198.18.0.0"));
        time.AdvanceSeconds(Lease);

        store.RecycleDelaySeconds = 60U;
        Assert.False(store.TryTakeExpiredAddress(Ip("93.184.216.34"), out _));

        store.RecycleDelaySeconds = 0U;
        Assert.True(store.TryTakeExpiredAddress(Ip("93.184.216.34"), out _));
    }

    [Fact]
    public void LeaseDurationCanBeChangedWhenConfigIsReread()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(time: time);

        store.LeaseDurationSeconds = 5U;
        store.TryPut(Ip("10.0.0.1"), Ip("198.18.0.1"));

        time.AdvanceSeconds(5);
        Assert.False(store.TryGet(Ip("10.0.0.1"), out _));

        store.LeaseDurationSeconds = Lease;
        store.TryPut(Ip("10.0.0.2"), Ip("198.18.0.2"));

        time.AdvanceSeconds(6);
        Assert.True(store.TryGet(Ip("10.0.0.2"), out _));
    }

    [Fact]
    public void CapacityAndBytesMatchPlannerSizing()
    {
        var store = CreateStore(maxEntries: 1024);

        Assert.Equal(store.Sizing.ShardCapacity * store.Sizing.ShardCount, store.Capacity);
        Assert.Equal((long)store.Capacity * 12, store.Bytes);
        Assert.True(store.MaxEntries >= 1024);
        Assert.True(store.Capacity > store.MaxEntries);
    }

    [Fact]
    public void UsedSlotsNeverExceedEntryLimit()
    {
        var store = CreateStore(maxEntries: 256);

        for (var i = 0; i < 10_000; i++)
        {
            store.TryPut(unchecked((uint)i + 1U), unchecked((uint)i + 1U));
        }

        Assert.True(store.UsedSlots <= store.MaxEntries);
    }

    [Fact]
    public void HotPath_GetHit_AllocatesNothing()
    {
        var store = CreateStore(maxEntries: 1024);
        var key = Ip("93.184.216.34");
        var expected = Ip("198.18.0.0");

        store.TryPut(key, expected);

        // прогрев: на первых обращениях таблица ещё может что-то выделить
        for (var i = 0; i < 5000; i++)
        {
            store.TryGet(key, out _);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();

        var hits = 0;

        for (var i = 0; i < 200_000; i++)
        {
            if (store.TryGet(key, out var fake) && fake == expected)
            {
                hits++;
            }
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(200_000, hits);
        Assert.True(allocated < 64, $"hot path allocated {allocated} bytes");
    }

    private static Ipv4MappingStore CreateStore(
        int maxEntries = 1024,
        int shardCount = 32,
        bool recycling = false,
        uint recycleDelay = 0U,
        TestTimeProvider? time = null)
    {
        return new Ipv4MappingStore(
            maxEntries,
            Lease,
            recycling,
            recycleDelay,
            shardCount,
            time ?? TestTimeProvider.Utc());
    }

    private static uint Ip(string address)
    {
        return TestRanges.ToUInt32(address);
    }

    private static IEnumerable<(T, int)> Index<T>(IReadOnlyList<T> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            yield return (items[i], i);
        }
    }
}
