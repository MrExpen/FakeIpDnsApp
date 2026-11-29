using System;
using System.Text.Json;
using TechnitiumLibrary;

namespace FakeIpDnsApp.MappingFailure;

/// <summary>
/// Разбор ключа <c>onMappingFailure</c>.
///
/// Ключ читается на двух уровнях: корень <c>dnsApp.config</c> задаёт значение по умолчанию для всех
/// диапазонов, элемент <c>configs[]</c> может переопределить его для своей группы доменов. Если ключа нет
/// ни там, ни там — <see cref="Default"/>.
/// </summary>
public static class MappingFailurePolicyConfig
{
    /// <summary>Имя ключа на обоих уровнях конфига.</summary>
    public const string Key = "onMappingFailure";

    /// <summary>
    /// Значение, если ключа нет ни в корне, ни в элементе <c>configs[]</c>: отказ. Отдать реальный адрес
    /// по умолчанию опаснее, чем отказать.
    /// </summary>
    public const MappingFailurePolicy Default = MappingFailurePolicy.KillSwitch;

    /// <summary>Глобальное значение по умолчанию из корня конфига.</summary>
    public static MappingFailurePolicy ReadGlobal(JsonElement jsonConfig)
    {
        return Read(jsonConfig, Default, Key);
    }

    /// <summary>
    /// Значение элемента <c>configs[]</c>: свой ключ группы, иначе глобальный дефолт, иначе
    /// <see cref="Default"/>.
    /// </summary>
    /// <param name="rangeConfig">Элемент <c>configs[]</c>.</param>
    /// <param name="globalDefault">Значение, прочитанное из корня конфига.</param>
    /// <param name="where">Имя элемента для сообщения об ошибке, например <c>configs[1].onMappingFailure</c>.</param>
    public static MappingFailurePolicy ReadRange(JsonElement rangeConfig, MappingFailurePolicy globalDefault, string where)
    {
        return Read(rangeConfig, globalDefault, where);
    }

    private static MappingFailurePolicy Read(JsonElement json, MappingFailurePolicy fallback, string where)
    {
        var value = json.GetPropertyValue(Key, (string?)null);

        if (value is null)
        {
            return fallback;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "killswitch" => MappingFailurePolicy.KillSwitch,
            "passthrough" => MappingFailurePolicy.Passthrough,
            _ => throw new NotSupportedException(
                $"{where} = \"{value}\" is not a supported value: use \"killSwitch\" (answer SERVFAIL) " +
                "or \"passthrough\" (answer the original response).")
        };
    }
}
