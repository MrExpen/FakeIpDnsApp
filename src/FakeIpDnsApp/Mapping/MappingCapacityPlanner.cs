using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace FakeIpDnsApp.Mapping;

/// <summary>
/// Расчёт ёмкости хранилищ маппинга: сколько записей влезает в одно хранилище и сколько байт займут
/// все хранилища конфига.
///
/// Ёмкость ограничена сверху и размером фейкового диапазона (записей не может быть больше, чем адресов,
/// которые можно подставить), и бюджетом памяти приложения: лишнее <see cref="Plan"/> не «выбрасывает»,
/// а уменьшает ёмкость до максимальной, которая влезает. Отказ инициализации остаётся только для
/// бессмысленных значений — когда в бюджет не влазит даже разумный минимум.
///
/// Формула размера одна на весь проект: по ней считаются и ёмкость хранилища, и его байты, и проверка
/// бюджета, поэтому тесты сравнивают именно то, что потом выделяет <see cref="BaseMappingStore{TUint}"/>.
/// </summary>
public static class MappingCapacityPlanner
{
    /// <summary>Ёмкость хранилища по умолчанию, если ключа <c>maxEntries</c> в конфиге нет.</summary>
    public const int DefaultMaxEntries = 65536;

    /// <summary>Бюджет памяти на все хранилища маппингов приложения: 1 GiB.</summary>
    public const long DefaultMemoryBudgetBytes = 1024L * 1024L * 1024L;

    /// <summary>
    /// Минимальная ёмкость, которую ещё можно считать рабочей: меньше тысячи записей хранилище уже не
    /// даёт заметной экономии адресов. <see cref="Plan"/> снижает ёмкость не ниже этого значения, а если
    /// в бюджет памяти не влазит даже оно — конфиг считается невыполнимым.
    /// </summary>
    public const int MinimumEntries = 1024;

    /// <summary>Шард, которой достаётся меньше этого числа записей, только мешает: шард меньше не делаем.</summary>
    public const int MinEntriesPerShard = 16;

    /// <summary>Число шард по умолчанию.</summary>
    public const int DefaultShardCount = 32;

    /// <summary>Больше шард не делаем: на смысловых объёмах записей это уже шум.</summary>
    public const int MaxShardCount = 64;

    /// <summary>
    /// Запас записей в шарде сверх доли, приходящейся на неё: хеш распределяет ключи неравномерно,
    /// и без запаса шарда оказалась бы полной, пока соседние шарды пустуют.
    /// </summary>
    public const int EntriesHeadroomPercent = 50;

    /// <summary>Предельная загруженность шарды: слотов нужно в 4/3 раза больше, чем записей.</summary>
    public const int MaxLoadPercent = 75;

    /// <summary>
    /// Байт одной записи (одного слота) хранилища: ключ, значение и метка времени.
    /// </summary>
    public static int GetSlotBytes<TUint>() where TUint : struct
    {
        return Unsafe.SizeOf<TUint>() * 2 + sizeof(uint);
    }

    /// <summary>
    /// Размер одного хранилища на <paramref name="maxEntries"/> записей: число шард, слотов в шарде,
    /// фактический лимит записей и байт массивов.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Запрошено меньше одной записи.</exception>
    /// <exception cref="NotSupportedException">Хранилище такого размера не помещается в <c>int</c> слотов.</exception>
    public static MappingStoreSizing Size(int maxEntries, int shardCount, int slotBytes)
    {
        if (maxEntries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "maxEntries must be at least 1.");
        }

        var shards = GetShardCount(maxEntries, shardCount);

        // доля записей на шарду (с округлением вверх) плюс запас на неравномерность хеша
        var perShard = (maxEntries + shards - 1) / shards;
        var entriesPerShard = perShard + perShard * EntriesHeadroomPercent / 100;

        var shardCapacity = (int)NextPowerOfTwo(((long)entriesPerShard * 100 + MaxLoadPercent - 1) / MaxLoadPercent);
        var slots = (long)shardCapacity * shards;
        var entries = (long)entriesPerShard * shards;

        if (slots > int.MaxValue || entries > int.MaxValue)
        {
            throw new NotSupportedException(
                $"mapping store of {maxEntries} entries is too big: {slots} slots are not addressable.");
        }

        return new MappingStoreSizing(
            shards,
            shardCapacity,
            (int)entries,
            slots * slotBytes);
    }

    /// <summary>
    /// Байт всех хранилищ маппинга конфига при ёмкости <paramref name="entries"/> на каждый диапазон:
    /// IPv4- и IPv6-хранилище каждого диапазона учитываются вместе.
    /// </summary>
    public static long GetBytes(int entries, IReadOnlyList<RangeCapacityRequest> ranges, int shardCount)
    {
        long bytes = 0;

        foreach (var range in ranges)
        {
            if (range.Ipv4AddressCount > 0)
            {
                bytes += Size(Math.Min(entries, range.Ipv4AddressCount), shardCount, GetSlotBytes<uint>()).Bytes;
            }

            if (range.Ipv6AddressCount > 0)
            {
                bytes += Size(Math.Min(entries, range.Ipv6AddressCount), shardCount, GetSlotBytes<UInt128>()).Bytes;
            }
        }

        return bytes;
    }

    /// <summary>
    /// Ёмкость хранилищ всего конфига: запрошенную ёмкость оставляем, если все хранилища влезают в бюджет,
    /// иначе уменьшаем её до максимальной, которая влезает.
    /// </summary>
    /// <exception cref="NotSupportedException">Запрошенная ёмкость меньше <see cref="MinimumEntries"/> либо
    /// в бюджет не влазит даже <see cref="MinimumEntries"/> записей на диапазон.</exception>
    public static MappingMemoryPlan Plan(
        int requestedEntries,
        IReadOnlyList<RangeCapacityRequest> ranges,
        int shardCount,
        long budgetBytes)
    {
        if (requestedEntries <= 0)
        {
            throw new NotSupportedException(
                $"maxEntries = {requestedEntries} is not a usable capacity: it must be greater than 0.");
        }

        if (budgetBytes <= 0)
        {
            throw new NotSupportedException(
                $"mappingMemoryLimitBytes = {budgetBytes} is not a usable memory limit: it must be greater than 0.");
        }

        // просить больше записей, чем адресов в самом большом пуле, бессмысленно: записи сверх
        // размера диапазона никогда не создаются
        var largestRange = 0;

        foreach (var range in ranges)
        {
            largestRange = Math.Max(largestRange, Math.Max(range.Ipv4AddressCount, range.Ipv6AddressCount));
        }

        var capacity = largestRange > 0
            ? Math.Min(requestedEntries, largestRange)
            : requestedEntries;

        var limitedByRange = capacity < requestedEntries;
        var capacityBytes = GetBytes(capacity, ranges, shardCount);

        if (capacityBytes <= budgetBytes)
        {
            return new MappingMemoryPlan(requestedEntries, capacity, capacityBytes, budgetBytes, limitedByRange);
        }

        // бинарный поиск по ёмкости: байты монотонно растут вместе с ней. Ноль — «в бюджете не влезает
        // ничего»; ниже порога <see cref="MinimumEntries"/> хранилище уже не рабочий кэш
        var low = 0;
        var high = capacity - 1;

        while (low < high)
        {
            var middle = low + (high - low + 1) / 2;

            if (middle == 0 || GetBytes(middle, ranges, shardCount) <= budgetBytes)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        if (low < MinimumEntries)
        {
            var minimumBytes = GetBytes(MinimumEntries, ranges, shardCount);

            // в бюджете не умещается даже минимальная ёмкость: на этом перечитывание конфига и роняется
            throw new NotSupportedException(
                $"maxEntries = {requestedEntries} does not fit the mapping memory limit of {budgetBytes} bytes: " +
                $"{MinimumEntries} entries per range need {minimumBytes} bytes for {ranges.Count} range(s). " +
                "Reduce maxEntries or the ipV4Range/ipV6Range size, or raise mappingMemoryLimitBytes.");
        }

        return new MappingMemoryPlan(
            requestedEntries,
            low,
            GetBytes(low, ranges, shardCount),
            budgetBytes,
            WasClamped: true);
    }

    /// <summary>
    /// Число шард: не больше запрошенного и не больше <see cref="MaxShardCount"/>, всегда степень двойки
    /// (шарда выбирается маской хеша) и не больше, чем позволяет <see cref="MinEntriesPerShard"/>.
    /// </summary>
    private static int GetShardCount(int entries, int requestedShardCount)
    {
        var shards = Math.Min(NextPowerOfTwoFloor(Math.Max(requestedShardCount, 1)), MaxShardCount);
        var fit = NextPowerOfTwoFloor(Math.Max(entries / MinEntriesPerShard, 1));

        return Math.Min(shards, fit);
    }

    private static long NextPowerOfTwo(long value)
    {
        if (value <= 1)
        {
            return 1L;
        }

        if (value > 1L << 62)
        {
            // степени двойки уже не помещаются: это предел бюджета памяти
            return long.MaxValue;
        }

        // ближайшее число вида 2^n не меньше value
        return 1L << (BitOperations.Log2((ulong)value - 1) + 1);
    }

    private static int NextPowerOfTwoFloor(int value)
    {
        if (value <= 1)
        {
            return 1;
        }

        return 1 << BitOperations.Log2((uint)value);
    }
}
