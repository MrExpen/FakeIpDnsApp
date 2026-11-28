namespace FakeIpDnsApp.Mapping;

/// <summary>
/// Один диапазон конфигурации для расчёта ёмкости хранилищ маппинга: размеры фейковых пулов адресов.
/// Ноль означает, что семейство адресов в этом диапазоне не настроено и его хранилище не создаётся.
/// </summary>
/// <param name="Ipv4AddressCount">Количество адресов IPv4-пула диапазона.</param>
/// <param name="Ipv6AddressCount">Количество адресов IPv6-пула диапазона.</param>
public readonly record struct RangeCapacityRequest(
    int Ipv4AddressCount,
    int Ipv6AddressCount);
