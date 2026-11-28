using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Numerics;
using FakeIpDnsApp.Allocators;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Помощники тестов аллокатора: разбор диапазона строкой, аллокатор по строке, снимок аренды как списка строк.
/// </summary>
public static class TestRanges
{
    /// <summary>Диапазон из строки конфигурации (CIDR или формат A-B).</summary>
    public static IPAddressRange Range(string value)
    {
        return IPAddressRange.Parse(value);
    }

    public static Ipv4Allocator Ipv4(string value)
    {
        return new Ipv4Allocator(IPAddressRange.Parse(value));
    }

    public static Ipv6Allocator Ipv6(string value)
    {
        return new Ipv6Allocator(IPAddressRange.Parse(value));
    }

    /// <summary>Адреса аренды по порядку, строками - чтобы сравнение падения было читаемым.</summary>
    public static string[] Addresses(IpLease<uint> lease)
    {
        return [.. lease.Select(x => x.ToString())];
    }

    /// <summary>Адреса без порядка (сравнение как множества).</summary>
    public static string[] Sorted(IEnumerable<IPAddress> addresses)
    {
        return [.. addresses.Select(x => x.ToString()).OrderBy(x => x, StringComparer.Ordinal)];
    }

    public static string[] Sorted(IpLease<uint> lease)
    {
        return Sorted([.. lease]);
    }

    /// <summary>Числовое значение IPv4-адреса - для проверки смежности адресов аренды.</summary>
    public static uint ToUInt32(IPAddress address)
    {
        var bytes = address.GetAddressBytes();

        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    public static uint ToUInt32(string address)
    {
        return ToUInt32(IPAddress.Parse(address));
    }

    /// <summary>Числовое значение IPv6-адреса: те же 16 байт, что читает аллокатор и хранилище маппингов.</summary>
    public static UInt128 ToUInt128(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        ulong high = 0;
        ulong low = 0;

        for (var i = 0; i < 8; i++)
        {
            high = (high << 8) | bytes[i];
        }

        for (var i = 8; i < 16; i++)
        {
            low = (low << 8) | bytes[i];
        }

        return new UInt128(high, low);
    }

    public static UInt128 ToUInt128(string address)
    {
        return ToUInt128(IPAddress.Parse(address));
    }
}
