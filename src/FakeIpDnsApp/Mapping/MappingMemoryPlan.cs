namespace FakeIpDnsApp.Mapping;

/// <summary>
/// Результат расчёта ёмкости хранилищ маппинга на весь конфиг: какая ёмкость получилась и сколько
/// байт она занимает.
/// </summary>
/// <param name="RequestedEntries">Сколько записей просил конфиг (<c>maxEntries</c>).</param>
/// <param name="Entries">Сколько записей реально получит каждое хранилище; не больше <paramref name="RequestedEntries"/>.</param>
/// <param name="Bytes">Байт всех хранилищ маппинга этого конфига (IPv4 и IPv6 вместе).</param>
/// <param name="BudgetBytes">Бюджет памяти, который эти хранилища не должны превысить.</param>
/// <param name="WasClamped"><c>true</c>, если запрошенную ёмкость пришлось уменьшить под бюджет.</param>
public readonly record struct MappingMemoryPlan(
    int RequestedEntries,
    int Entries,
    long Bytes,
    long BudgetBytes,
    bool WasClamped);
