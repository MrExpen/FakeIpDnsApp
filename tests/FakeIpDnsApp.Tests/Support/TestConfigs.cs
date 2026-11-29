using System.Collections.Generic;

namespace FakeIpDnsApp.Tests.Support;

/// <summary>
/// Построение <c>dnsApp.config</c> для тестов. Ключи и их порядок - те же, что читает App.InitializeAsync,
/// чтобы конфиг в тесте был похож на конфиг из файла.
/// </summary>
public static class TestConfigs
{
    /// <summary>Диапазон по умолчанию: 256 адресов, кольцо начинается с 198.18.0.0.</summary>
    public const string Ipv4Range = "198.18.0.0-198.18.0.255";

    /// <summary>IPv6-диапазон по умолчанию: 16 адресов, кольцо начинается с fc00::10.</summary>
    public const string Ipv6Range = "fc00::10-fc00::1f";

    public const string ExampleDomains = """["example.com"]""";

    /// <summary>Конфиг с одним IPv4-диапазоном - базовый вариант большинства тестов.</summary>
    public static string Ipv4(
        string domainsJson = ExampleDomains,
        string ipv4Range = Ipv4Range,
        int maxIpv4AddressesPerDomain = 1,
        uint maxTtl = 3600,
        bool cache = true,
        bool? reuseMappings = null,
        int? maxEntries = null,
        uint? mappingTimeout = null,
        bool? returnExpiredAddresses = null,
        uint? gcInterval = null,
        uint? returnSafetyMargin = null,
        long? mappingMemoryLimitBytes = null,
        string? onMappingFailure = null)
    {
        return Config(Range(domainsJson, ipv4Range: ipv4Range, maxIpv4AddressesPerDomain: maxIpv4AddressesPerDomain, onMappingFailure: onMappingFailure),
            maxTtl, cache,
            reuseMappings: reuseMappings,
            maxEntries: maxEntries,
            mappingTimeout: mappingTimeout,
            returnExpiredAddresses: returnExpiredAddresses,
            gcInterval: gcInterval,
            returnSafetyMargin: returnSafetyMargin,
            mappingMemoryLimitBytes: mappingMemoryLimitBytes);
    }

    /// <summary>Конфиг с одним IPv6-диапазоном.</summary>
    public static string Ipv6(
        string domainsJson = ExampleDomains,
        string ipv6Range = Ipv6Range,
        int maxIpv6AddressesPerDomain = 1,
        uint maxTtl = 3600,
        bool cache = true,
        bool? reuseMappings = null,
        int? maxEntries = null,
        uint? mappingTimeout = null,
        bool? returnExpiredAddresses = null,
        uint? gcInterval = null,
        uint? returnSafetyMargin = null,
        long? mappingMemoryLimitBytes = null,
        string? onMappingFailure = null)
    {
        return Config(Range(domainsJson, ipv4Range: null, ipv6Range: ipv6Range, maxIpv6AddressesPerDomain: maxIpv6AddressesPerDomain, onMappingFailure: onMappingFailure),
            maxTtl, cache,
            reuseMappings: reuseMappings,
            maxEntries: maxEntries,
            mappingTimeout: mappingTimeout,
            returnExpiredAddresses: returnExpiredAddresses,
            gcInterval: gcInterval,
            returnSafetyMargin: returnSafetyMargin,
            mappingMemoryLimitBytes: mappingMemoryLimitBytes);
    }

    /// <summary>Конфиг, где у диапазона есть и IPv4, и IPv6 пулы.</summary>
    public static string DualStack(
        string domainsJson = ExampleDomains,
        string ipv4Range = Ipv4Range,
        string ipv6Range = Ipv6Range,
        int maxIpv4AddressesPerDomain = 1,
        int maxIpv6AddressesPerDomain = 1,
        uint maxTtl = 3600,
        bool cache = true,
        bool? reuseMappings = null,
        int? maxEntries = null,
        uint? mappingTimeout = null,
        bool? returnExpiredAddresses = null,
        uint? gcInterval = null,
        uint? returnSafetyMargin = null,
        long? mappingMemoryLimitBytes = null)
    {
        return Config(Range(domainsJson, ipv4Range, ipv6Range, maxIpv4AddressesPerDomain, maxIpv6AddressesPerDomain),
            maxTtl, cache,
            reuseMappings: reuseMappings,
            maxEntries: maxEntries,
            mappingTimeout: mappingTimeout,
            returnExpiredAddresses: returnExpiredAddresses,
            gcInterval: gcInterval,
            returnSafetyMargin: returnSafetyMargin,
            mappingMemoryLimitBytes: mappingMemoryLimitBytes);
    }

    /// <summary>Один элемент configs[]: домены, пулы адресов и лимиты адресов на домен.</summary>
    public static string Range(
        string domainsJson = ExampleDomains,
        string? ipv4Range = Ipv4Range,
        string? ipv6Range = null,
        int maxIpv4AddressesPerDomain = 1,
        int maxIpv6AddressesPerDomain = 1,
        bool disabled = false,
        string? onMappingFailure = null)
    {
        var keys = new List<string>
        {
            $"\"domains\": {domainsJson}",
            $"\"maxIpv4AddressesPerDomain\": {maxIpv4AddressesPerDomain}",
            $"\"maxIpv6AddressesPerDomain\": {maxIpv6AddressesPerDomain}"
        };

        if (onMappingFailure is not null)
        {
            keys.Add($"\"onMappingFailure\": \"{onMappingFailure}\"");
        }

        if (ipv4Range is not null)
        {
            keys.Add($"\"ipV4Range\": \"{ipv4Range}\"");
        }

        if (ipv6Range is not null)
        {
            keys.Add($"\"ipV6Range\": \"{ipv6Range}\"");
        }

        if (disabled)
        {
            keys.Add("\"disabled\": true");
        }

        return "{" + string.Join(", ", keys) + "}";
    }

    /// <summary>
    /// Готовый dnsApp.config: корневые ключи плюс список элементов configs[].
    /// maxTtl = null пишет конфиг без этого ключа - проверяет значение по умолчанию самого App.
    /// Остальные nullable-параметры того же рода: null пишет конфиг без ключа, App берёт своё значение по умолчанию.
    /// </summary>
    public static string Config(
        string configsJson,
        uint? maxTtl = 3600,
        bool cache = true,
        bool disabled = false,
        bool ignoreCase = true,
        string? grpcAgentAddress = null,
        bool? reuseMappings = null,
        int? maxEntries = null,
        uint? mappingTimeout = null,
        bool? returnExpiredAddresses = null,
        uint? gcInterval = null,
        uint? returnSafetyMargin = null,
        long? mappingMemoryLimitBytes = null,
        string? onMappingFailure = null)
    {
        var keys = new List<string>
        {
            $"\"disabled\": {(disabled ? "true" : "false")}",
            $"\"cache\": {(cache ? "true" : "false")}",
            $"\"ignoreCase\": {(ignoreCase ? "true" : "false")}"
        };

        if (maxTtl is not null)
        {
            keys.Add($"\"maxTtl\": {maxTtl.Value}");
        }

        if (reuseMappings is not null)
        {
            keys.Add($"\"reuseMappings\": {(reuseMappings.Value ? "true" : "false")}");
        }

        if (maxEntries is not null)
        {
            keys.Add($"\"maxEntries\": {maxEntries.Value}");
        }

        if (mappingTimeout is not null)
        {
            keys.Add($"\"mappingTimeout\": {mappingTimeout.Value}");
        }

        if (returnExpiredAddresses is not null)
        {
            keys.Add($"\"returnExpiredAddresses\": {(returnExpiredAddresses.Value ? "true" : "false")}");
        }

        if (gcInterval is not null)
        {
            keys.Add($"\"gcInterval\": {gcInterval.Value}");
        }

        if (returnSafetyMargin is not null)
        {
            keys.Add($"\"returnSafetyMargin\": {returnSafetyMargin.Value}");
        }

        if (mappingMemoryLimitBytes is not null)
        {
            keys.Add($"\"mappingMemoryLimitBytes\": {mappingMemoryLimitBytes.Value}");
        }

        if (onMappingFailure is not null)
        {
            keys.Add($"\"onMappingFailure\": \"{onMappingFailure}\"");
        }

        keys.Add($"\"configs\": [{configsJson}]");

        if (grpcAgentAddress is not null)
        {
            keys.Add($"\"grpcAgentAddress\": \"{grpcAgentAddress}\"");
        }

        return "{" + string.Join(", ", keys) + "}";
    }
}
