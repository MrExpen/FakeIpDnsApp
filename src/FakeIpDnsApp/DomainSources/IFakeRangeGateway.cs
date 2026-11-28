using System;
using System.Threading;
using System.Threading.Tasks;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Абстракция «фейкового адреса источника» для режима <c>fetchViaFakeRange</c>: куда соединяться, чтобы
/// попасть на реальный адрес источника через собственный диапазон приложения.
///
/// Выделена в интерфейс по той же причине, что и <see cref="IDomainSourceDownloader"/>: сам механизм
/// (разрешение имени сервером, аренда адреса, маппинг в <c>IIpMap</c>) требует хостового
/// <c>IDnsServer</c> и боевого бэкенда маппинга, а тестам нужен предсказуемый адрес.
/// </summary>
public interface IFakeRangeGateway
{
    /// <summary>
    /// Фейковый адрес домена источника из диапазона <paramref name="range"/> - тот адрес, на который можно
    /// открыть TCP-соединение, и на котором уже есть пара фейковый → реальный в map.
    /// </summary>
    /// <returns>Строка адреса; null, если фейкового адреса нет (разрешение не дало адресных записей).</returns>
    public Task<string?> GetFakeAddressAsync(string domain, RangeConfig range, CancellationToken cancellationToken);
}
