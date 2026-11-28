using System;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Numerics;

namespace FakeIpDnsApp.Mapping;

/// <summary>
/// Хранилище маппингов IPv6-диапазона: та же схема, что у <see cref="Ipv4MappingStore"/>, но ключ и
/// значение — 128-битные (<see cref="UInt128"/>), поэтому запись занимает 36 байт вместо 12.
/// </summary>
public sealed class Ipv6MappingStore : BaseMappingStore<UInt128>
{
    public Ipv6MappingStore(
        int maxEntries,
        uint leaseDurationSeconds,
        bool addressRecycling = false,
        uint recycleDelaySeconds = 0U,
        int shardCount = MappingCapacityPlanner.DefaultShardCount,
        TimeProvider? timeProvider = null)
        : base(maxEntries, leaseDurationSeconds, addressRecycling, recycleDelaySeconds, shardCount, timeProvider)
    {
    }

    /// <summary>Записать пару адресов, адреса того же семейства.</summary>
    /// <exception cref="InvalidOperationException">Адрес не IPv6.</exception>
    public bool TryPut(IPAddress realIp, IPAddress fakeIp)
    {
        return TryPut(ToInt(realIp), ToInt(fakeIp));
    }

    /// <summary>Найти действующую запись реального адреса.</summary>
    /// <exception cref="InvalidOperationException">Адрес не IPv6.</exception>
    public bool TryGet(IPAddress realIp, [MaybeNullWhen(false)] out IPAddress fakeIp)
    {
        var found = TryGet(ToInt(realIp), out var fakeValue);

        fakeIp = found ? Allocators.IpAddressMath.ToAddress(fakeValue) : null!;

        return found;
    }

    private static UInt128 ToInt(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            throw new InvalidOperationException("address is not IPv6.");
        }

        return Allocators.IpAddressMath.ToInt<UInt128>(address);
    }
}
