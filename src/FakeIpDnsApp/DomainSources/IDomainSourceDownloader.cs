using System.Threading;
using System.Threading.Tasks;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Обращение к источнику списка доменов.
///
/// Выделено в интерфейс по образцу <see cref="Services.INftRunner"/>, чтобы логику обновления списков
/// можно было тестировать без сети: тесты подменяют её фейковым загрузчиком и проверяют условный GET,
/// поведение на 304, на ошибке источника и на протухшей дисковой копии.
///
/// Реализация не бросает исключений: любая сетевая неудача возвращается как <see cref="DomainFetchStatus.Failed"/>.
/// </summary>
public interface IDomainSourceDownloader
{
    /// <summary>
    /// GET по адресу источника с условными заголовками по сохранённой копии (<c>If-None-Match</c>,
    /// <c>If-Modified-Since</c>) - либо чтение локального файла, если источником задан путь.
    /// </summary>
    /// <param name="request">Куда идти за списком и на какой адрес соединяться.</param>
    /// <param name="cancellationToken">Отменяет обращение (остановка фонового цикла).</param>
    public Task<DomainFetchResult> FetchAsync(DomainSourceRequest request, CancellationToken cancellationToken);
}
