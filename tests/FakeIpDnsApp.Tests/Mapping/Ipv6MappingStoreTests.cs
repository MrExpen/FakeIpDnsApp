using System;
using System.Collections.Generic;
using System.Net;
using System.Numerics;
using FakeIpDnsApp.Mapping;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.Mapping;

/// <summary>
/// Хранилище маппингов IPv6: ключ — 128-битное значение реального адреса, метка времени та же 32-битная,
/// что и у IPv4.
/// </summary>
public class Ipv6MappingStoreTests
{
    private const uint Lease = 600U;

    [Fact]
    public void TryPut_ThenTryGet_ReturnsSameFakeAddress()
    {
        var store = CreateStore();

        Assert.True(store.TryPut(Ip("2001:db8::64"), Ip("fc00::1")));

        Assert.True(store.TryGet(Ip("2001:db8::64"), out var fake));
        Assert.Equal(Ip("fc00::1"), fake);
        Assert.Equal(1, store.UsedSlots);
    }

    [Fact]
    public void Addresses_DifferingOnlyInHighOrLowHalf_AreDifferentKeys()
    {
        var store = CreateStore();

        store.TryPut(Ip("2001:db8::1"), Ip("fc00::1"));
        store.TryPut(Ip("2001:db8:0:1::1"), Ip("fc00::2"));
        store.TryPut(Ip("::1"), Ip("fc00::3"));
        store.TryPut(Ip("1::"), Ip("fc00::4"));

        Assert.Equal(4, store.UsedSlots);

        Assert.True(store.TryGet(Ip("2001:db8::1"), out var first));
        Assert.Equal(Ip("fc00::1"), first);

        Assert.True(store.TryGet(Ip("2001:db8:0:1::1"), out var second));
        Assert.Equal(Ip("fc00::2"), second);

        Assert.True(store.TryGet(Ip("::1"), out var third));
        Assert.Equal(Ip("fc00::3"), third);

        Assert.True(store.TryGet(Ip("1::"), out var fourth));
        Assert.Equal(Ip("fc00::4"), fourth);
    }

    [Fact]
    public void TryGet_AfterLeaseExpires_IsMiss()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(time: time);

        Assert.True(store.TryPut(Ip("2001:db8::64"), Ip("fc00::1")));

        time.AdvanceSeconds(Lease - 1);
        Assert.True(store.TryGet(Ip("2001:db8::64"), out _));

        time.AdvanceSeconds(1);
        Assert.False(store.TryGet(Ip("2001:db8::64"), out _));
    }

    [Fact]
    public void ExpiredRecord_RenewedByNewPut_IsFoundAgain()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(time: time);

        store.TryPut(Ip("2001:db8::64"), Ip("fc00::1"));
        time.AdvanceSeconds(Lease + 1);

        Assert.True(store.TryPut(Ip("2001:db8::64"), Ip("fc00::9")));

        Assert.True(store.TryGet(Ip("2001:db8::64"), out var fake));
        Assert.Equal(Ip("fc00::9"), fake);
        Assert.Equal(1, store.UsedSlots);
    }

    [Fact]
    public void ManyRealAddresses_InDifferentDomains_AreAllFound()
    {
        var store = CreateStore(maxEntries: 1024);
        var keys = new List<UInt128>();

        for (var i = 1; i <= 400; i++)
        {
            var key = Ip($"2001:db8:{i:x}::1");
            keys.Add(key);

            Assert.True(store.TryPut(key, unchecked((UInt128)0xFC0000000000UL + (ulong)i)));
        }

        foreach (var (key, index) in Index(keys))
        {
            Assert.True(store.TryGet(key, out var fake));
            Assert.Equal(unchecked((UInt128)0xFC0000000000UL + (ulong)(index + 1)), fake);
        }
    }

    [Fact]
    public void FullStore_RejectsNewRecord_AndKeepsExistingOnesReadable()
    {
        var store = CreateStore(maxEntries: 64, shardCount: 1);
        var limit = store.MaxEntries;
        var keys = new List<UInt128>();

        for (var i = 0; i < limit; i++)
        {
            var key = unchecked((UInt128)i + 1UL);
            keys.Add(key);

            Assert.True(store.TryPut(key, unchecked((UInt128)1000UL + (ulong)i)));
        }

        Assert.Equal(limit, store.UsedSlots);
        Assert.False(store.TryPut(unchecked((UInt128)100_000UL), unchecked((UInt128)200_000UL)));

        foreach (var (key, index) in Index(keys))
        {
            Assert.True(store.TryGet(key, out var fake));
            Assert.Equal(unchecked((UInt128)1000UL + (ulong)index), fake);
        }
    }

    [Fact]
    public void TakeExpiredAddress_ReturnsAddressAfterDelay_AndOnlyOnce()
    {
        var time = TestTimeProvider.Utc();
        var store = CreateStore(recycling: true, recycleDelay: 120U, time: time);

        store.TryPut(Ip("2001:db8::64"), Ip("fc00::1"));

        time.AdvanceSeconds(Lease + 119);
        Assert.False(store.TryTakeExpiredAddress(Ip("2001:db8::64"), out _));

        time.AdvanceSeconds(1);

        Assert.True(store.TryTakeExpiredAddress(Ip("2001:db8::64"), out var fake));
        Assert.Equal(Ip("fc00::1"), fake);

        Assert.False(store.TryTakeExpiredAddress(Ip("2001:db8::64"), out _));
    }

    [Fact]
    public void SlotOfIpv6RecordIsWiderThanSlotOfIpv4Record()
    {
        var ipv4 = new Ipv4MappingStore(1024, Lease);
        var ipv6 = CreateStore(maxEntries: 1024);

        Assert.Equal((long)ipv4.Capacity * 12, ipv4.Bytes);
        Assert.Equal((long)ipv6.Capacity * 36, ipv6.Bytes);
        Assert.Equal(ipv4.Capacity, ipv6.Capacity);
        Assert.Equal(ipv4.MaxEntries, ipv6.MaxEntries);
        Assert.Equal(ipv4.Bytes * 3, ipv6.Bytes);
    }

    private static Ipv6MappingStore CreateStore(
        int maxEntries = 1024,
        int shardCount = 32,
        bool recycling = false,
        uint recycleDelay = 0U,
        TestTimeProvider? time = null)
    {
        return new Ipv6MappingStore(
            maxEntries,
            Lease,
            recycling,
            recycleDelay,
            shardCount,
            time ?? TestTimeProvider.Utc());
    }

    private static UInt128 Ip(string address)
    {
        return TestRanges.ToUInt128(address);
    }

    private static IEnumerable<(T, int)> Index<T>(IReadOnlyList<T> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            yield return (items[i], i);
        }
    }
}
