using System;
using System.Numerics;
using FakeIpDnsApp.Mapping;
using FakeIpDnsApp.Tests.Support;
using Xunit;

namespace FakeIpDnsApp.Tests.Mapping;

/// <summary>
/// Расчёт ёмкости хранилищ маппинга: ёмкость не меньше запрошенной, байты считаются по фактическому
/// числу слотов, а слишком крупный конфиг ограничивается, а не роняет приложение.
/// </summary>
public class MappingCapacityPlannerTests
{
    private static readonly RangeCapacityRequest Ipv4Only = new(65536, 0);
    private static readonly RangeCapacityRequest Ipv6Only = new(0, 65536);
    private static readonly RangeCapacityRequest DualStack = new(65536, 65536);

    private const int Ipv4Slot = 12;
    private const int Ipv6Slot = 36;

    [Fact]
    public void Size_GivenCapacityIsNotLessThanRequestedEntries()
    {
        var sizing = MappingCapacityPlanner.Size(65536, 32, Ipv4Slot);

        Assert.Equal(98304, sizing.MaxEntries);
        Assert.Equal(32, sizing.ShardCount);
        Assert.Equal(4096, sizing.ShardCapacity);
        Assert.True(sizing.MaxEntries >= 65536);
        Assert.Equal((long)sizing.ShardCount * sizing.ShardCapacity * Ipv4Slot, sizing.Bytes);
    }

    [Fact]
    public void Size_BytesAreCountedPerSlot_NotPerEntry()
    {
        var sizing = MappingCapacityPlanner.Size(1024, 32, Ipv4Slot);

        // слотов всегда больше, чем записей: таблица заполняется не более чем на MaxLoadPercent
        Assert.True(sizing.ShardCount * sizing.ShardCapacity > sizing.MaxEntries);
        Assert.Equal((long)sizing.ShardCount * sizing.ShardCapacity * Ipv4Slot, sizing.Bytes);
        Assert.Equal(
            (long)sizing.ShardCount * sizing.ShardCapacity * MappingCapacityPlanner.MaxLoadPercent / 100,
            sizing.MaxEntries);
    }

    [Fact]
    public void Size_ShardCapacityAndShardCountArePowersOfTwo()
    {
        foreach (var entries in new[] { 1, 17, 100, 5000, 100000 })
        {
            var sizing = MappingCapacityPlanner.Size(entries, 32, Ipv4Slot);

            Assert.Equal(sizing.ShardCount, 1 << BitOperations.Log2((uint)sizing.ShardCount));
            Assert.Equal(sizing.ShardCapacity, 1 << BitOperations.Log2((uint)sizing.ShardCapacity));
            Assert.True(sizing.MaxEntries >= entries);
        }
    }

    [Fact]
    public void Size_ShardCountNeverExceedsMaxShardCount()
    {
        var sizing = MappingCapacityPlanner.Size(1_000_000, 1024, Ipv4Slot);

        Assert.Equal(MappingCapacityPlanner.MaxShardCount, sizing.ShardCount);
    }

    [Fact]
    public void Size_TinyStoreGetsSingleShardAndStillFitsRequestedEntries()
    {
        var sizing = MappingCapacityPlanner.Size(1, 32, Ipv4Slot);

        Assert.Equal(1, sizing.ShardCount);
        Assert.Equal(2, sizing.ShardCapacity);
        Assert.Equal(1, sizing.MaxEntries);
        Assert.Equal(24, sizing.Bytes);
    }

    [Fact]
    public void Size_Ipv6SlotIsWiderThanIpv4Slot()
    {
        Assert.Equal(Ipv4Slot, MappingCapacityPlanner.GetSlotBytes<uint>());
        Assert.Equal(Ipv6Slot, MappingCapacityPlanner.GetSlotBytes<UInt128>());

        var ipv4 = MappingCapacityPlanner.Size(1024, 32, Ipv4Slot);
        var ipv6 = MappingCapacityPlanner.Size(1024, 32, Ipv6Slot);

        Assert.Equal(ipv4.ShardCapacity, ipv6.ShardCapacity);
        Assert.Equal(ipv4.MaxEntries, ipv6.MaxEntries);
        Assert.Equal(ipv4.Bytes * 3, ipv6.Bytes);
    }

    [Fact]
    public void GetBytes_CountsBothStoresOfOneRangeTogether()
    {
        var onlyIpv4 = MappingCapacityPlanner.GetBytes(65536, [Ipv4Only], 32);
        var onlyIpv6 = MappingCapacityPlanner.GetBytes(65536, [Ipv6Only], 32);
        var both = MappingCapacityPlanner.GetBytes(65536, [DualStack], 32);

        Assert.Equal(onlyIpv4 + onlyIpv6, both);
    }

    [Fact]
    public void GetBytes_SmallRangeLimitsStoreOfThatRange()
    {
        // диапазон на 8 адресов: хранилище этого диапазона не может быть больше пула адресов
        var smallRange = new RangeCapacityRequest(8, 0);

        var small = MappingCapacityPlanner.GetBytes(65536, [smallRange], 32);
        var big = MappingCapacityPlanner.GetBytes(65536, [Ipv4Only], 32);

        Assert.True(small < big);
        Assert.Equal(MappingCapacityPlanner.Size(8, 32, Ipv4Slot).Bytes, small);
    }

    [Fact]
    public void Plan_RequestedCapacityWithinBudgetIsNotClamped()
    {
        var plan = MappingCapacityPlanner.Plan(65536, [Ipv4Only], 32, 1L * 1024 * 1024 * 1024);

        Assert.False(plan.WasClamped);
        Assert.Equal(65536, plan.RequestedEntries);
        Assert.Equal(65536, plan.Entries);
        Assert.True(plan.Bytes <= plan.BudgetBytes);
    }

    [Fact]
    public void Plan_TooBigRequestIsClampedToBudgetInsteadOfThrowing()
    {
        const long budget = 1024 * 1024; // 1 MiB

        var plan = MappingCapacityPlanner.Plan(1_000_000, [Ipv4Only], 32, budget);

        Assert.True(plan.WasClamped);
        Assert.True(plan.Entries < plan.RequestedEntries);
        Assert.True(plan.Entries >= MappingCapacityPlanner.MinimumEntries);
        Assert.True(plan.Bytes <= budget);

        // план действительно максимальный: следующая ступень ёмкости в бюджет уже не влезает
        Assert.True(MappingCapacityPlanner.GetBytes(plan.Entries + 1, [Ipv4Only], 32) > budget);
    }

    [Fact]
    public void Plan_ClampCountsTimestampArraysOfBothFamilies()
    {
        var plan = MappingCapacityPlanner.Plan(1_000_000, [DualStack], 32, 4L * 1024 * 1024);

        Assert.True(plan.WasClamped);

        // IPv4- и IPv6-хранилища одного диапазона считаются вместе
        Assert.Equal(MappingCapacityPlanner.GetBytes(plan.Entries, [DualStack], 32), plan.Bytes);
        Assert.True(plan.Bytes <= plan.BudgetBytes);
    }

    [Fact]
    public void Plan_EveryRangeOfConfigGetsTheSameEntries()
    {
        var ranges = new[] { new RangeCapacityRequest(256, 0), new RangeCapacityRequest(1_000_000, 1_000_000) };

        var plan = MappingCapacityPlanner.Plan(1_000_000, ranges, 32, 8L * 1024 * 1024);

        Assert.True(plan.WasClamped);
        Assert.Equal(MappingCapacityPlanner.GetBytes(plan.Entries, ranges, 32), plan.Bytes);
        Assert.True(plan.Bytes <= plan.BudgetBytes);
    }

    [Fact]
    public void Plan_BudgetThatCannotHoldMinimumEntriesThrows()
    {
        var minimum = MappingCapacityPlanner.GetBytes(MappingCapacityPlanner.MinimumEntries, [Ipv4Only], 32);

        Assert.True(minimum > 1024);

        var error = Assert.Throws<NotSupportedException>(
            () => MappingCapacityPlanner.Plan(65536, [Ipv4Only], 32, 1024));

        Assert.Contains("1024 bytes", error.Message);
        Assert.Contains("mappingMemoryLimitBytes", error.Message);
    }

    [Fact]
    public void Plan_SmallMaxEntriesIsKeptAsItWasRequested()
    {
        var plan = MappingCapacityPlanner.Plan(16, [Ipv4Only], 32, 1L * 1024 * 1024 * 1024);

        Assert.False(plan.WasClamped);
        Assert.Equal(16, plan.Entries);
    }

    [Fact]
    public void Plan_DefaultBudgetHoldsDefaultMaxEntries()
    {
        var plan = MappingCapacityPlanner.Plan(
            MappingCapacityPlanner.DefaultMaxEntries,
            [DualStack],
            MappingCapacityPlanner.DefaultShardCount,
            MappingCapacityPlanner.DefaultMemoryBudgetBytes);

        Assert.False(plan.WasClamped);
        Assert.Equal(MappingCapacityPlanner.DefaultMaxEntries, plan.Entries);
    }

    [Fact]
    public void Plan_LargeIpv6RangeIsMeasuredInWiderSlots()
    {
        var plan = MappingCapacityPlanner.Plan(1_000_000, [Ipv6Only], 32, 2L * 1024 * 1024);

        Assert.True(plan.WasClamped);
        Assert.True(plan.Entries < 1_000_000);
        Assert.True(plan.Bytes <= plan.BudgetBytes);
    }

    [Fact]
    public void Plan_EntriesAreLimitedByLargestRangeEvenWithinBudget()
    {
        var plan = MappingCapacityPlanner.Plan(1_000_000, [Ipv4Only], 32, 1L * 1024 * 1024 * 1024);

        // записей не может быть больше, чем адресов, которые можно подставить
        Assert.Equal(65536, plan.Entries);
        Assert.True(plan.WasClamped);
        Assert.True(plan.Bytes <= plan.BudgetBytes);
    }

    [Fact]
    public void Plan_RejectsNotPositiveBudgetAndEntries()
    {
        Assert.Throws<NotSupportedException>(() => MappingCapacityPlanner.Plan(65536, [Ipv4Only], 32, 0));
        Assert.Throws<NotSupportedException>(() => MappingCapacityPlanner.Plan(65536, [Ipv4Only], 32, -1));
        Assert.Throws<NotSupportedException>(() => MappingCapacityPlanner.Plan(0, [Ipv4Only], 32, 1024));
        Assert.Throws<NotSupportedException>(() => MappingCapacityPlanner.Plan(-5, [Ipv4Only], 32, 1024));
    }

    [Fact]
    public void Plan_EmptyRangeListFitsAnyBudget()
    {
        var plan = MappingCapacityPlanner.Plan(65536, [], 32, 1);

        Assert.False(plan.WasClamped);
        Assert.Equal(0, plan.Bytes);
        Assert.Equal(65536, plan.Entries);
    }

    [Fact]
    public void Size_RejectsNotPositiveEntries()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MappingCapacityPlanner.Size(0, 32, Ipv4Slot));
    }

    [Fact]
    public void RangeCapacityRequest_KeepsBothFamilyCounts()
    {
        var ipv4 = TestRanges.Range("198.18.0.0-198.18.0.255");
        var ipv6 = TestRanges.Range("fc00::10-fc00::1f");

        var request = new RangeCapacityRequest(checked((int)ipv4.AddressCount), checked((int)ipv6.AddressCount));

        Assert.Equal(256, request.Ipv4AddressCount);
        Assert.Equal(16, request.Ipv6AddressCount);
    }
}
