namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Обращение к источнику списка доменов: куда идти и на какой адрес реально соединяться.
/// </summary>
/// <param name="Url">Адрес источника: http/https URL, <c>file://</c> URI или путь к файлу.</param>
/// <param name="Cached">Прежняя дисковая копия - по ней строятся условные заголовки; null, если копии нет.</param>
/// <param name="FakeRangeAddress">
/// null - соединяться с реальным адресом источника (режим <c>fetchViaFakeRange: false</c>, разрешение имени
/// делает DNS-сервер).
/// Не null - соединяться с этим адресом из фейкового диапазона приложения (<c>fetchViaFakeRange: true</c>):
/// URL, <c>Host</c> и SNI остаются именем источника, меняется только адрес TCP-соединения.
/// </param>
public sealed record DomainSourceRequest(string Url, DomainSourceEntry? Cached, string? FakeRangeAddress);
