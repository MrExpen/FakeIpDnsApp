using FakeIpDnsApp.Allocators;
using FakeIpDnsApp.Mapping;
using FakeIpDnsApp.MappingFailure;

namespace FakeIpDnsApp;

public class RangeConfig
{
    public Ipv4Allocator? Ipv4Allocator { get; }
    public Ipv6Allocator? Ipv6Allocator { get; }

    /// <summary>Хранилище «реальный IPv4 -> фейковый IPv4» этого диапазона.</summary>
    public Ipv4MappingStore? Ipv4Store { get; }

    /// <summary>Хранилище «реальный IPv6 -> фейковый IPv6» этого диапазона.</summary>
    public Ipv6MappingStore? Ipv6Store { get; }

    public int MaxIpv4AddressesPerDomain { get; }
    public int MaxIpv6AddressesPerDomain { get; }

    /// <summary>
    /// Что делать, если маппинг этого диапазона не создался: ключ <c>onMappingFailure</c> элемента
    /// <c>configs[]</c>, а без него — значение из корня конфига.
    /// </summary>
    public MappingFailurePolicy OnMappingFailure { get; }

    public bool Ipv4Configured => Ipv4Allocator is not null;
    public bool Ipv6Configured => Ipv6Allocator is not null;

    public RangeConfig(
        Ipv4Allocator? ipv4Allocator,
        Ipv6Allocator? ipv6Allocator,
        int maxIpv4AddressesPerDomain,
        int maxIpv6AddressesPerDomain,
        Ipv4MappingStore? ipv4Store = null,
        Ipv6MappingStore? ipv6Store = null,
        MappingFailurePolicy onMappingFailure = MappingFailurePolicy.KillSwitch)
    {
        Ipv4Allocator = ipv4Allocator;
        Ipv6Allocator = ipv6Allocator;
        MaxIpv4AddressesPerDomain = maxIpv4AddressesPerDomain;
        MaxIpv6AddressesPerDomain = maxIpv6AddressesPerDomain;
        Ipv4Store = ipv4Store;
        Ipv6Store = ipv6Store;
        OnMappingFailure = onMappingFailure;
    }
}
