using System;

namespace FakeIpDnsApp.MappingFailure;

/// <summary>
/// Неудача маппинга внутри приложения.
///
/// Исключение служебное: оно поднимается от <c>AllocateAndMapIpAddress</c> до <c>GetFakeAddressesAsync</c>,
/// где превращается в причину неудачи, и за <c>App.PostProcessAsync</c> не выходит. DNS Server не должен
/// получить необработанное исключение от пост-процессора: он его перехватывает и отправляет клиенту
/// неизменённый ответ, то есть реальный адрес.
/// </summary>
public sealed class MappingFailedException : Exception
{
    public MappingFailureReason Reason { get; }

    /// <summary>Что именно сообщило основание отказа (для строки журнала).</summary>
    public string Detail { get; }

    public MappingFailedException(MappingFailureReason reason, string detail, Exception? inner = null)
        : base($"{Describe(reason)}: {detail}", inner)
    {
        Reason = reason;
        Detail = detail;
    }

    /// <summary>Текст причины для журнала и сообщения об ошибке.</summary>
    public static string Describe(MappingFailureReason reason)
    {
        return reason switch
        {
            MappingFailureReason.IpMapFailed => "mapping backend failed",
            MappingFailureReason.AddressPoolExhausted => "fake ip range has no address to allocate",
            MappingFailureReason.MappingStoreFull => "mapping store is full",
            _ => "mapping failed"
        };
    }
}
