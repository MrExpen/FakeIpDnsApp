namespace FakeIpDnsApp.Mapping;

/// <summary>
/// Размер хранилища маппингов, посчитанный <see cref="MappingCapacityPlanner.Size"/>: сколько записей
/// оно вместит и сколько байт на это занято.
/// </summary>
/// <param name="ShardCount">Число шард; всегда степень двойки, чтобы выбирать шарду маской.</param>
/// <param name="ShardCapacity">Число слотов одной шарды; всегда степень двойки, чтобы брать слот маской.</param>
/// <param name="MaxEntries">Сколько записей хранилище вместит; никогда не меньше запрошенного <c>maxEntries</c>.</param>
/// <param name="Bytes">Байт массивов записей (без учёта самих объектов <see cref="System.Threading.Lock"/>).</param>
public readonly record struct MappingStoreSizing(
    int ShardCount,
    int ShardCapacity,
    int MaxEntries,
    long Bytes);
