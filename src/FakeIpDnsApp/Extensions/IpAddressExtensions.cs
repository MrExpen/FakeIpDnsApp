using System;
using System.Net;
using System.Net.Sockets;

namespace FakeIpDnsApp.Extensions;

public static class IpAddressExtensions
{
    extension(IPAddress ip)
    {
        public int BufferSize => ip.AddressFamily switch
        {
            AddressFamily.InterNetwork => 4,
            AddressFamily.InterNetworkV6 => 16,
            _ => throw new NotSupportedException()
        };
    }
}