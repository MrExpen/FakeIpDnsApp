using System.Numerics;

namespace FakeIpDnsApp.MappingFailure;

/// <summary>
/// Результат попытки подменить адреса ответа: либо фейковые адреса по порядку записей ответа, либо
/// причина неудачи.
///
/// Неудача означает, что ответа с подменой нет вовсе — <c>App.PostProcessAsync</c> решает по
/// <see cref="MappingFailurePolicy"/>, ответить SERVFAIL или исходным ответом.
/// </summary>
/// <typeparam name="TUint">Числовое значение адреса: <see cref="uint"/> для IPv4, <see cref="UInt128"/> для IPv6.</typeparam>
public sealed class MappingAttempt<TUint> where TUint : struct, IBinaryInteger<TUint>
{
    /// <summary>Фейковые адреса по порядку записей ответа; пусто при неудаче.</summary>
    public TUint[] Addresses { get; }

    /// <summary><see cref="MappingFailureReason.None"/> при успехе.</summary>
    public MappingFailureReason Reason { get; }

    /// <summary>Подробность неудачи для строки журнала.</summary>
    public string? Detail { get; }

    public bool Success => Reason == MappingFailureReason.None;

    private MappingAttempt(TUint[] addresses, MappingFailureReason reason, string? detail)
    {
        Addresses = addresses;
        Reason = reason;
        Detail = detail;
    }

    public static MappingAttempt<TUint> Succeeded(TUint[] addresses)
    {
        return new MappingAttempt<TUint>(addresses, MappingFailureReason.None, null);
    }

    public static MappingAttempt<TUint> Failed(MappingFailureReason reason, string? detail = null)
    {
        return new MappingAttempt<TUint>([], reason, detail);
    }
}
