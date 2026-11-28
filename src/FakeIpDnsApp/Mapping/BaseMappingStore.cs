using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace FakeIpDnsApp.Mapping;

/// <summary>
/// Компактное хранилище «реальный адрес -> фейковый адрес» с временем жизни записи.
///
/// Ключ — реальный адрес, а не домен: один реальный адрес на многих доменах даёт одну запись, поэтому
/// повторный запрос домена не тратит новый адрес из пула и не дёргает <c>nft</c>.
///
/// Устройство: открытая адресация с линейным пробингом, записи лежат в трёх параллельных массивах
/// (<see cref="RealIp"/>, <see cref="FakeIp"/>, <see cref="ExpiresAt"/>), таблица поделена на шарды по
/// хешу ключа. Запись в шарду делается под её <see cref="Lock"/> — вместо CAS в бизнес-логике; чтение
/// (<see cref="TryGet"/>) монитора не берёт: читатель сверяет версию шарды до и после прохода (seqlock).
/// Ёмкость выделяется один раз при создании хранилища: таблица не растёт, горячий путь
/// (<see cref="TryGet"/>, <see cref="TryPut"/>) не аллокирует ничего.
///
/// Инвалидация ленивая: запись с истёкшим временем — промах, но её слот остаётся занятым (ключ не
/// обнуляется) и используется как первое подходящее место для новой записи. Обнулять слот нельзя:
/// поиск другого ключа останавливается на пустом слоте и раньше не дошёл бы до своей записи.
/// Фоновго свипа и таймеров нет: массовое освобождение записей планируются за <c>timeout</c> карты
/// <c>nft</c>, а не за этим хранилищем.
/// </summary>
/// <typeparam name="TUint">Числовое значение адреса: <see cref="uint"/> для IPv4, <see cref="UInt128"/> для IPv6.</typeparam>
public abstract class BaseMappingStore<TUint> where TUint : struct, IBinaryInteger<TUint>
{
    /// <summary>
    /// Метка «запись освобождена, её адрес передан в пул»: ключ слота при этом сохраняется, чтобы не
    /// рвать цепочку пробинга. Значение 1 никогда не бывает живым: реальные unix-секунды больше него.
    /// </summary>
    private const uint RecycledExpiresAt = 1U;

    /// <summary>Потолок метки времени: <c>uint.MaxValue - 1</c>, чтобы не столкнуться с <see cref="RecycledExpiresAt"/>.</summary>
    private const uint MaxExpiresAt = uint.MaxValue - 1;

    /// <summary>Сколько раз <see cref="TryGet"/> пытается прочитать шарду без монитора, прежде чем взять монитор.</summary>
    private const int MaxReadAttempts = 16;

    private readonly TUint[] RealIp;
    private readonly TUint[] FakeIp;
    private readonly uint[] ExpiresAt;

    private readonly Lock[] ShardLocks;
    private readonly int[] EntriesUsed;

    /// <summary>
    /// Версия каждой шарды: чётная - записи нет, нечётная - идёт запись. Нужна, чтобы читать без
    /// монитора, см. <see cref="TryGet"/>.
    /// </summary>
    private readonly int[] ShardVersions;

    private readonly int ShardCapacity;
    private readonly int ShardMask;
    private readonly int ShardCount;
    private readonly int EntriesPerShard;
    private readonly TimeProvider Time;

    /// <summary>
    /// Системные часы кэшируются: TimeProvider.GetUtcNow стоит десятки наносекунд на вызов, а метке
    /// времени записи нужна точность до секунды. Подменные часы (тесты) читаются каждый вызов.
    /// </summary>
    private readonly bool CacheTime;

    private long NowSeconds;
    private long NowUpdatedAtMs;

    /// <summary>Сколько миллисекунд держится кэш текущего времени.</summary>
    private const long TimeCacheLifetimeMs = 250;

    private uint LeaseDuration;
    private uint RecycleDelay;
    private int AddressRecycling;

    /// <summary>
    /// Создаёт хранилище заданного размера: массивы записей выделяются сразу и больше не растут.
    /// </summary>
    /// <param name="maxEntries">Запрашиваемая ёмкость в записях; фактическая не меньше неё, см. <see cref="Sizing"/>.</param>
    /// <param name="leaseDurationSeconds">Время жизни записи; одна константа на все записи хранилища.</param>
    /// <param name="addressRecycling">Разрешать ли возвращать адрес истёкшей записи в пул, см. <see cref="IsAddressRecyclingEnabled"/>.</param>
    /// <param name="recycleDelaySeconds">Задержка после истечения записи, через которую её адрес можно вернуть в пул.</param>
    /// <param name="shardCount">Запрошенное число шард; степень двойки не больше <see cref="MappingCapacityPlanner.MaxShardCount"/>.</param>
    /// <param name="timeProvider">Часы для меток времени; по умолчанию системные.</param>
    protected BaseMappingStore(
        int maxEntries,
        uint leaseDurationSeconds,
        bool addressRecycling,
        uint recycleDelaySeconds,
        int shardCount = MappingCapacityPlanner.DefaultShardCount,
        TimeProvider? timeProvider = null)
    {
        Sizing = MappingCapacityPlanner.Size(maxEntries, shardCount, MappingCapacityPlanner.GetSlotBytes<TUint>());

        ShardCount = Sizing.ShardCount;
        ShardCapacity = Sizing.ShardCapacity;
        ShardMask = ShardCapacity - 1;
        EntriesPerShard = Sizing.MaxEntries / ShardCount;

        RealIp = new TUint[Sizing.ShardCapacity * Sizing.ShardCount];
        FakeIp = new TUint[Sizing.ShardCapacity * Sizing.ShardCount];
        ExpiresAt = new uint[Sizing.ShardCapacity * Sizing.ShardCount];

        ShardLocks = new Lock[ShardCount];
        EntriesUsed = new int[ShardCount];
        ShardVersions = new int[ShardCount];

        for (var shard = 0; shard < ShardCount; shard++)
        {
            ShardLocks[shard] = new Lock();
        }

        Time = timeProvider ?? TimeProvider.System;
        CacheTime = ReferenceEquals(Time, TimeProvider.System);

        RefreshNow();

        LeaseDuration = leaseDurationSeconds;
        RecycleDelay = recycleDelaySeconds;
        AddressRecycling = addressRecycling ? 1 : 0;
    }

    /// <summary>Размер хранилища, посчитанный <see cref="MappingCapacityPlanner.Size"/>.</summary>
    public MappingStoreSizing Sizing { get; }

    /// <summary>Сколько записей вмещает хранилище (с запасом шард на неравномерность хеша).</summary>
    public int MaxEntries => Sizing.MaxEntries;

    /// <summary>Сколько слотов занимает хранилище во всех шардах.</summary>
    public int Capacity => RealIp.Length;

    /// <summary>Байт массивов записей.</summary>
    public long Bytes => Sizing.Bytes;

    /// <summary>Время жизни записи. Перечитывание конфига может его изменить для уже созданных хранилищ.</summary>
    public uint LeaseDurationSeconds
    {
        get => Volatile.Read(ref LeaseDuration);
        set => Volatile.Write(ref LeaseDuration, value);
    }

    /// <summary>
    /// Задержка после истечения записи, по прошествии которой её адрес можно вернуть в пул
    /// (<see cref="TryTakeExpiredAddress"/>). Сама возможность возврата — <see cref="IsAddressRecyclingEnabled"/>;
    /// задержка может быть нулевой, тогда адрес освобождается сразу по истечении записи.
    /// </summary>
    public uint RecycleDelaySeconds
    {
        get => Volatile.Read(ref RecycleDelay);
        set => Volatile.Write(ref RecycleDelay, value);
    }

    /// <summary>
    /// Возврат освободившихся адресов в пул включён. Выключен по умолчанию: без <c>timeout</c> карты
    /// <c>nft</c> запись из карты никуда не исчезает, и вернуть её адрес в пул означает отдать адрес,
    /// который всё ещё маппится на старый реальный адрес.
    /// </summary>
    public bool IsAddressRecyclingEnabled
    {
        get => Volatile.Read(ref AddressRecycling) != 0;
        set => Volatile.Write(ref AddressRecycling, value ? 1 : 0);
    }

    /// <summary>
    /// Сколько слотов занято когда-либо (истёкшие записи тоже считаются занятыми). Сумма по шардам
    /// без общей блокировки — оценка для наблюдения, не точный снимок.
    /// </summary>
    public int UsedSlots
    {
        get
        {
            var used = 0;

            for (var shard = 0; shard < ShardCount; shard++)
            {
                used += Volatile.Read(ref EntriesUsed[shard]);
            }

            return used;
        }
    }

    /// <summary>
    /// Ищет действующую запись реального адреса.
    ///
    /// Чтение не берёт монитор шарды: оно читает версию шарды до и после прохода по таблице. Если версия
    /// не менялась, никакой записи во время чтения не было и результат достоверен; если менялась - проход
    /// повторяется. Последние <see cref="MaxReadAttempts"/> попыток делаются под монитором, чтобы чтение
    /// гарантированно завершилось на шарде, в которую постоянно пишут.
    /// </summary>
    /// <param name="realIp">Реальный адрес — ключ записи.</param>
    /// <param name="fakeIp">Фейковый адрес из действующей записи.</param>
    /// <returns><c>true</c>, если запись найдена и её время жизни ещё не истекло; <c>false</c> для промаха
    /// и для истёкшей записи (её слот пригоден для новой записи).</returns>
    public bool TryGet(TUint realIp, out TUint fakeIp)
    {
        if (TUint.IsZero(realIp))
        {
            fakeIp = TUint.Zero;
            return false;
        }

        var hash = Hash(realIp);
        var shard = (int)(hash >> 32) & (ShardCount - 1);
        var now = GetNowUnix();
        var baseIndex = shard * ShardCapacity;
        var offset = (int)hash & ShardMask;

        for (var attempt = 0; attempt < MaxReadAttempts; attempt++)
        {
            var version = Volatile.Read(ref ShardVersions[shard]);

            // в этой шарде прямо сейчас пишут
            if ((version & 1) != 0)
            {
                Thread.SpinWait(20);
                continue;
            }

            var found = Probe(baseIndex, offset, realIp, now, out fakeIp);

            // барьер обязателен: чтения таблицы не должны переставиться после проверки версии
            Thread.MemoryBarrier();

            if (Volatile.Read(ref ShardVersions[shard]) == version)
            {
                return found;
            }
        }

        lock (ShardLocks[shard])
        {
            return Probe(baseIndex, offset, realIp, now, out fakeIp);
        }
    }

    /// <summary>
    /// Линейный пробинг цепочки слотов одного хеша. Вызывается и без монитора шарды: согласованность
    /// чтения проверяет версия шарды, а <see cref="Thread.MemoryBarrier"/> в <see cref="TryGet"/>
    /// не даёт чтениям таблицы переставиться после этой проверки. Чтения самих адресов обычные: выровненный
    /// uint читается за одну операцию, а 16-байтный UInt128 может прочитаться рассогласованно - такой
    /// проход отбрасывает несовпавшая версия шарды.
    /// </summary>
    private bool Probe(int baseIndex, int offset, TUint realIp, uint now, out TUint fakeIp)
    {
        for (var probe = 0; probe < ShardCapacity; probe++)
        {
            var index = baseIndex + ((offset + probe) & ShardMask);
            var key = RealIp[index];

            if (key == realIp)
            {
                if (IsLive(Volatile.Read(ref ExpiresAt[index]), now))
                {
                    fakeIp = FakeIp[index];
                    return true;
                }

                break;
            }

            // пустой слот: дальше этой цепочки записи этого хеша не стояли никогда
            if (TUint.IsZero(key))
            {
                break;
            }
        }

        fakeIp = TUint.Zero;
        return false;
    }

    /// <summary>
    /// Записывает пару «реальный адрес -> фейковый адрес» с временем жизни <see cref="LeaseDurationSeconds"/>
    /// или обновляет существующую запись того же ключа.
    /// </summary>
    /// <param name="realIp">Реальный адрес — ключ записи.</param>
    /// <param name="fakeIp">Фейковый адрес из пула диапазона.</param>
    /// <returns><c>false</c>, только если шарда переполнена живыми записями и места для новой нет: запись
    /// не сохранена, маппинг при этом остаётся созданным.</returns>
    public bool TryPut(TUint realIp, TUint fakeIp)
    {
        if (TUint.IsZero(realIp))
        {
            return false;
        }

        var hash = Hash(realIp);
        var shard = (int)(hash >> 32) & (ShardCount - 1);
        var now = GetNowUnix();
        var expiresAt = GetExpiresAt(now);

        lock (ShardLocks[shard])
        {
            BeginWrite(shard);

            var baseIndex = shard * ShardCapacity;
            var offset = (int)hash & ShardMask;

            var expiredSlot = -1;
            var emptySlot = -1;

            for (var probe = 0; probe < ShardCapacity; probe++)
            {
                var index = baseIndex + ((offset + probe) & ShardMask);
                var key = RealIp[index];

                if (key == realIp)
                {
                    // ключ уже в таблице: то же место, тот же счёт занятых слотов
                    WriteAt(index, realIp, fakeIp, expiresAt);
                    EndWrite(shard);

                    return true;
                }

                if (TUint.IsZero(key))
                {
                    emptySlot = index;
                    break;
                }

                // истёкшая запись — кандидат на переиспользование, но цепочку ею не обрывается:
                // за ней ещё могла стоять запись этого хеша
                if (expiredSlot < 0 && !IsLive(ExpiresAt[index], now))
                {
                    expiredSlot = index;
                }
            }

            if (expiredSlot >= 0)
            {
                WriteAt(expiredSlot, realIp, fakeIp, expiresAt);
                EndWrite(shard);

                return true;
            }

            if (emptySlot < 0)
            {
                EndWrite(shard);

                return false;
            }

            if (EntriesUsed[shard] < EntriesPerShard)
            {
                WriteAt(emptySlot, realIp, fakeIp, expiresAt);
                EntriesUsed[shard]++;
                EndWrite(shard);

                return true;
            }

            // счётчик живых записей может отставать: истёкшие записи никто из него не вычитал, пока
            // их слоты никто не переиспользовал. Прежде чем отказать, живые записи считаются заново.
            var live = CountLiveEntries(baseIndex, now);

            if (live >= EntriesPerShard)
            {
                EndWrite(shard);

                return false;
            }

            WriteAt(emptySlot, realIp, fakeIp, expiresAt);
            EntriesUsed[shard] = live + 1;

            EndWrite(shard);

            return true;
        }
    }

    /// <summary>
    /// Отдаёт фейковый адрес <b>истёкшей</b> записи того же реального адреса, чтобы вернуть его в пул
    /// диапазона. Один слот отдаётся ровно один раз: после этого его метка времени помечается занятой
    /// пулом, а сам слот остаётся пригодным для новой записи.
    ///
    /// Метод ничего не делает, пока <see cref="IsAddressRecyclingEnabled"/> выключен: без <c>timeout</c>
    /// карты <c>nft</c> запись из карты никуда не исчезает, и вернуть её адрес в пул означает отдать
    /// адрес, который всё ещё маппится на старый реальный адрес.
    /// </summary>
    /// <param name="realIp">Реальный адрес — ключ записи.</param>
    /// <param name="fakeIp">Фейковый адрес истёкшей записи.</param>
    /// <returns><c>true</c>, если запись была, её время жизни истекло достаточно давно и адрес ещё не
    /// передавался в пул.</returns>
    public bool TryTakeExpiredAddress(TUint realIp, out TUint fakeIp)
    {
        if (!IsAddressRecyclingEnabled || TUint.IsZero(realIp))
        {
            fakeIp = TUint.Zero;
            return false;
        }

        var recycleDelay = RecycleDelay;

        var hash = Hash(realIp);
        var shard = (int)(hash >> 32) & (ShardCount - 1);
        var now = GetNowUnix();

        lock (ShardLocks[shard])
        {
            BeginWrite(shard);

            var baseIndex = shard * ShardCapacity;
            var offset = (int)hash & ShardMask;

            for (var probe = 0; probe < ShardCapacity; probe++)
            {
                var index = baseIndex + ((offset + probe) & ShardMask);
                var key = RealIp[index];

                if (key == realIp)
                {
                    var expiresAt = ExpiresAt[index];

                    // запись ещё жива, её адрес занят, или этот адрес уже отдавали в пул
                    if (expiresAt == RecycledExpiresAt || now < expiresAt || now - expiresAt < recycleDelay)
                    {
                        break;
                    }

                    ExpiresAt[index] = RecycledExpiresAt;
                    fakeIp = FakeIp[index];
                    EndWrite(shard);

                    return true;
                }

                if (TUint.IsZero(key))
                {
                    break;
                }
            }

            EndWrite(shard);
        }

        fakeIp = TUint.Zero;
        return false;
    }

    /// <summary>
    /// Отмечает в шарде начало записи: версия становится нечётной, и читатель, который увидел такую
    /// версию, свой проход не примет. Вызывается только под монитором шарды.
    /// </summary>
    private void BeginWrite(int shard)
    {
        Volatile.Write(ref ShardVersions[shard], ShardVersions[shard] + 1);

        Thread.MemoryBarrier();
    }

    /// <summary>
    /// Отмечает конец записи: версия снова чётная. Барьер перед ней обязателен — изменённые слоты
    /// должны стать видны раньше, чем читатель увидит согласованную (чётную) версию.
    /// </summary>
    private void EndWrite(int shard)
    {
        Thread.MemoryBarrier();

        Volatile.Write(ref ShardVersions[shard], ShardVersions[shard] + 1);
    }

    private void WriteAt(int index, TUint realIp, TUint fakeIp, uint expiresAt)
    {
        RealIp[index] = realIp;
        FakeIp[index] = fakeIp;
        ExpiresAt[index] = expiresAt;
    }

    private static bool IsLive(uint expiresAt, uint now)
    {
        return now < expiresAt;
    }

    /// <summary>
    /// Точный счёт живых записей шарды: проход по всей её таблице. Нужен, чтобы не отказать в записи,
    /// когда под истёкшими записями на самом деле есть место.
    /// </summary>
    private int CountLiveEntries(int baseIndex, uint now)
    {
        var live = 0;

        for (var probe = 0; probe < ShardCapacity; probe++)
        {
            var index = baseIndex + probe;

            if (!TUint.IsZero(RealIp[index]) && IsLive(ExpiresAt[index], now))
            {
                live++;
            }
        }

        return live;
    }

    /// <summary>
    /// Текущее время в unix-секундах. Системные часы берутся из кэша не чаще, чем раз в
    /// <see cref="TimeCacheLifetimeMs"/> миллисекунд; подменным часам вызов делается каждый раз,
    /// чтобы тест мог переставить время и сразу увидеть эффект.
    /// </summary>
    private uint GetNowUnix()
    {
        if (!CacheTime)
        {
            return ToUnixSeconds(Time.GetUtcNow());
        }

        var ms = Environment.TickCount64;

        if (ms - Volatile.Read(ref NowUpdatedAtMs) >= TimeCacheLifetimeMs)
        {
            RefreshNow(ms);
        }

        return unchecked((uint)Volatile.Read(ref NowSeconds));
    }

    private void RefreshNow(long? atMs = null)
    {
        Volatile.Write(ref NowSeconds, Time.GetUtcNow().ToUnixTimeSeconds());
        Volatile.Write(ref NowUpdatedAtMs, atMs ?? Environment.TickCount64);
    }

    private static uint ToUnixSeconds(DateTimeOffset value)
    {
        // unix-секунды в uint32 хватает до 2106 года; отрицательное время - ноль, пустой слот
        var seconds = value.ToUnixTimeSeconds();

        return seconds < 0 ? 0U : (uint)seconds;
    }

    private uint GetExpiresAt(uint now)
    {
        var expiresAt = (long)now + LeaseDuration;

        return expiresAt > MaxExpiresAt ? MaxExpiresAt : (uint)expiresAt;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Hash(TUint key)
    {
        // старшая половина адреса участвует в хеше: у IPv6 различаются оба полуслова, у IPv4 старшее нулевое
        ulong low = ulong.CreateTruncating(key);
        ulong high = ulong.CreateTruncating(key >>> (Unsafe.SizeOf<TUint>() * 4));

        var hash = unchecked(low * 0x9E3779B97F4A7C15UL ^ high * 0xC2B2AE3D27D4EB4FUL);

        // финальная смесь fmix64: без неё смежные адреса адреса вроде 198.18.0.0 и 198.18.0.1
        // распадались бы в соседние слоты одной шарды
        hash = unchecked((hash ^ (hash >> 30)) * 0xBF58476D1CE4E5B9UL);
        hash = unchecked((hash ^ (hash >> 27)) * 0x94D049BB133111EBUL);

        return hash ^ (hash >> 31);
    }
}
