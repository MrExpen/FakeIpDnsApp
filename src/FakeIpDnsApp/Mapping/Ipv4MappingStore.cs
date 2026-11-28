using System;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace FakeIpDnsApp.Mapping;

/// <summary>
/// Хранилище маппингов IPv4-диапазона: ключ и значение — <see cref="uint"/> (адрес <see cref="IPAddress"/>
/// как число, см. <c>IpAddressMath</c>).
/// </summary>
public sealed class Ipv4MappingStore : BaseMappingStore<uint>
{
    public Ipv4MappingStore(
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
    /// <exception cref="InvalidOperationException">Адрес не IPv4.</exception>
    public bool TryPut(IPAddress realIp, IPAddress fakeIp)
    {
        return TryPut(ToInt(realIp), ToInt(fakeIp));
    }

    /// <summary>Найти действующую запись реального адреса.</summary>
    /// <exception cref="InvalidOperationException">Адрес не IPv4.</exception>
    public bool TryGet(IPAddress realIp, [MaybeNullWhen(false)] out IPAddress fakeIp)
    {
        var found = TryGet(ToInt(realIp), out var fakeValue);

        fakeIp = found ? Allocators.IpAddressMath.ToAddress(fakeValue) : null!;

        return found;
    }

    private static uint ToInt(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new InvalidOperationException("address is not IPv4.");
        }

        return Allocators.IpAddressMath.ToInt<uint>(address);
    }
}
