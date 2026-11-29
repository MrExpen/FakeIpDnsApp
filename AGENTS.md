# AGENTS.md

Инструкция для агентов, работающих в этом репозитории. Читать вместе с `README.md` (там про диапазоны и
установку) и `CHANGELOG.md` (там про историю решений).

## Что это за проект

`FakeIpDnsApp` — **DNS App (плагин) для Technitium DNS Server 15.x**, post-processor: сервер резолвит домен
обычно, приложение подменяет A/AAAA-ответ адресами из «фейкового» диапазона и публикует пару
*фейковый → реальный* в локальную `nft`-map (второго бэкенда маппинга нет: gRPC-агент удалён в 4.3.0).

Репозиторий standalone: исходники Technitium в сборку не входят. `DnsServerCore.ApplicationCommon`,
`TechnitiumLibrary`, `TechnitiumLibrary.Net` — **только ссылки на время компиляции**; в рантайме их предоставляет
процесс DNS-сервера.

Рабочая ветка — `dev`, origin `git@github.com:MrExpen/FakeIpDnsApp.git`. Лицензия — GPL-3.0-only (`LICENSE`).

## Команды

| Что нужно сделать | Команда |
| --- | --- |
| Первый запуск / поднять версию хоста | `.\build\get-libs.ps1` |
| Просто проверить, что теги есть upstream | `.\build\get-libs.ps1 -DryRun` |
| Сдвинуть оба тега на другой релиз | `.\build\get-libs.ps1 -ReleaseVersion v15.6.1` |
| Взять другой тег отдельно | `-DnsServerTag v15.6.1` / `-LibraryTag dns-server-v15.6.1` |
| Сборка | `dotnet build FakeIpDnsApp.sln -c Release` |
| Тесты аллокаторов, диапазонов, post-processing и nft-маппинга | `dotnet test FakeIpDnsApp.sln -c Release` |
| Архив для установки | `.\build\package.ps1` (`-SkipBuild`, `-Version 4.2.9`) |
| Сравнение хранилища маппингов с `ConcurrentDictionary` | `dotnet run -c Release benchmarks\FakeIpDnsApp.Benchmarks` (BenchmarkDotNet), `... -- --memory` — байт на запись |
| Собираться против установленного сервера | `dotnet build -p:LibDir="C:\Program Files\DnsServerApp"` |

Тесты **есть** (`dotnet test FakeIpDnsApp.sln -c Release`, проект `tests/FakeIpDnsApp.Tests`, xunit): 386 тестов —
173 на кольцо аллокатора, `IpLease`, фабрики аллокаторов и `IPAddressRange`, 119 post-processing самого `App`
(сопоставление домена, подмена A/AAAA/CNAME, кэш фейковых адресов, TTL, разбор конфига, сбой бэкенда, ключи
хранилища маппинга), 53 на хранилище маппингов (`Ipv4MappingStore`, `Ipv6MappingStore`, `MappingCapacityPlanner`,
16 потоков), 15 тестов на `LocalNftIpMap` (какой скрипт `nft` собирается и сколько запусков процесса уходит
на одну аренду) и 26 на неудачу маппинга (`MappingFailure/`: режимы `killSwitch`/`passthrough` через фейковый
хост, защита журнала от спама, форма `SERVFAIL`-ответа).
Тесты `App` гоняют реальный `App.PostProcessAsync` через фейковый `IDnsServer`/`IDnsCache`/`IIpMap` (`Support/`), а сам
тестовый csproj ссылается на хостовые DLL **копируемыми** ссылками — `dotnet test` требует заполненного `libs\`
(`.\build\get-libs.ps1`). Хостовые сборки при этом попадают только в `tests\...\bin\`, а `package.ps1` публикует
только `src\FakeIpDnsApp` — инвариант 1 не ломается. CI **нет**. Проверка изменений = тесты + чистая сборка +
`package.ps1` + прогон на сервере. Сейчас `dotnet build -c Release` (SDK 10.0.301, `libs\` заполнен) даёт
**0 warnings, 0 errors**; держите эту планку.

Сам `NftRunner` (запуск процесса `nft`) тестами не покрыт: `nft` — это Linux. `LocalNftIpMap` покрыт через
фейковый `INftRunner` (`Support/FakeNftRunner.cs`), который пишет каждый скрипт и отвечает заготовленным
результатом. Полный прогон недоступен с Windows-машины: локально проверяются компиляция, тесты и состав архива.

## Карта репозитория

```
Directory.Build.props      net10.0, C# 14, Nullable, ImplicitUsings=disable, LibDir, плоский путь вывода
versions.json             пины тегов upstream (dnsServerTag, technitiumLibraryTag)
FakeIpDnsApp.sln          основной csproj, тестовый проект и solution folder Scripts
build/get-libs.ps1        клонирует теги в .deps/, собирает их, кладёт DLL в libs/
build/package.ps1         dotnet publish -> dist/FakeIpDnsApp-<version>.zip (плоский)
src/FakeIpDnsApp/
  App.cs                  IDnsApplication + IDnsPostProcessor: разбор конфига и вся логика подмены
  dnsApp.config           поставляемый конфиг (копируется в вывод, попадает в архив)
  RangeConfig.cs          диапазон + лимиты адресов на домен + его аллокаторы и хранилища маппинга
  IPAddressRange.cs       парсинг CIDR и формата A-B, Equals/GetHashCode (по ним ключ аллокатора)
  DomainLevelEnumerable.cs  итератор уровней домена для поиска по FrozenDictionary
  Allocators/             BaseIpAllocator, Ipv4/Ipv6Allocator (+Factory), IpLease, IpAddressMath
  Mapping/                BaseMappingStore (открытая адресация, линейный пробинг, 32 шарды, seqlock-чтение),
                          Ipv4MappingStore (uint), Ipv6MappingStore (UInt128), MappingCapacityPlanner +
                          MappingStoreSizing / MappingMemoryPlan / RangeCapacityRequest (ёмкость и байты)
  MappingFailure/         MappingFailurePolicy + MappingFailurePolicyConfig (ключ onMappingFailure),
                          MappingFailureReason / MappingFailedException / MappingAttempt (почему не вышло),
                          ServerFailureResponse (SERVFAIL-ответ), MappingFailureReporter (журнал с лимитом частоты)
  Extensions/             DomainExtensions, EnumerableExtensions, IpAddressExtensions,
                          DnsDatagramExtensions (extension-участники C# 14)
  Services/               IIpMap, LocalNftIpMap (nft CLI), INftRunner/NftRunner/NftRunResult (запуск
                          `nft --file -`), ILogger, DnsServerLogger, NullLogger
tests/FakeIpDnsApp.Tests/ xunit-тесты: IPAddressRangeTests.cs, Allocators/ (кольцо, TryReturn, IpLease,
                          фабрики, многопоточность), PostProcessing/ (App: домены, подмена A/AAAA/CNAME, кэш,
                          TTL, конфиг, сбой IIpMap, ключи хранилища маппинга), Mapping/ (хранилище: попадание,
                          промах, истечение, переполнение шарды, TryTakeExpiredAddress, план ёмкости, 16 потоков),
                          MappingFailure/ (killSwitch → SERVFAIL, passthrough → реальный адрес,
                          переопределение на уровне диапазона, переполнение хранилища, лимит частоты журнала,
                          форма SERVFAIL-ответа),
                          Nft/ (LocalNftIpMap: скрипты nft, занятый ключ map,
                          число запусков), Support/ (TestRanges, TestConfigs, DnsMessages, DnsServerMessages,
                          FakeDnsServer, FakeDnsCache, FakeIpMap, FakeNftRunner, FakeLogger, MapAttempt,
                          QueryOutcome, TestTimeProvider, AppHarness — фейковый хост и прогон `App.PostProcessAsync`)
benchmarks/FakeIpDnsApp.Benchmarks/ BenchmarkDotNet 0.14: скорость и байт на запись против ConcurrentDictionary.
                          В архив не попадает (package.ps1 публикует только src\FakeIpDnsApp)
libs/                     собранные хостовые DLL (gitignored) — их нужно иметь до первой сборки
.deps/                    клонированные upstream-репозитории по тегам (gitignored)
```

## Gitignored — и почему

`bin/`, `obj/`, `dist/`, `libs/`, `.deps/`, `.idea/` — **ничего из этого не коммитится**.

`.deps\` — полные исходники `DnsServer` и `TechnitiumLibrary` на пин-тегах. Их **можно читать** (контракты:
`.deps\DnsServer\DnsServerCore.ApplicationCommon\*.cs`, `GetPropertyValue`/`ReadArray` — в
`.deps\TechnitiumLibrary\TechnitiumLibrary\JsonExtensions.cs`), но **нельзя править**: `get-libs.ps1` держит там
detached checkout на теге и при смене версии переключает рабочую копию.

## Как устроен поток данных

1. `InitializeAsync(dnsServer, config)` — разбор `dnsApp.config`: создание аллокаторов, расчёт ёмкости
   хранилищ маппинга (`MappingCapacityPlanner.Plan` по `maxEntries`, размерам диапазонов и
   `mappingMemoryLimitBytes`; факты пишутся в журнал), создание единственного
   `IIpMap` — локального `LocalNftIpMap` (ключ `grpcAgentAddress` роняет `InitializeAsync` с
   `NotSupportedException`), построение `FrozenDictionary<string,int> домен → индекс диапазона`
   и `AlternateLookup<ReadOnlySpan<char>>`. Существующие аллокаторы **и хранилища** **переиспользуются** при
   перечитывании конфига (`Configs` из прошлого вызова добавляются в новые фабрики), чтобы кольцо адресов и
   уже выданные пары не сбрасывались; ёмкость хранилища при этом остаётся прежней до перезапуска.
2. `PostProcessAsync(...)` — фильтр (`IN`, `StandardQuery`, `NoError`, есть ответ, тип A/AAAA, домен найден),
   затем поиск фейкового адреса по реальному адресу ответа в хранилище (`reuseMappings: true`): попадание ничего
   не арендует и не дёргает `nft`. На промах — выдача аренды из аллокатора → `IIpMap.CreateMappingsAsync`
   (одна команда `add element` на всю аренду) → запись пар в хранилище → новый `DnsDatagram`
   с `TTL = min(TTL, maxTtl)`. Если аллокатор отдал меньше адресов, чем доменов, ответ урезается до выданного —
   это не неудача маппинга.
3. Если маппинг не создался (`nft` отказал, хранилище не приняло пару, пул отдал ноль адресов) —
   `allocator.TryReturn(lease)` (кроме случая, когда пары уже ушли в `nft`, а хранилище их не запомнило), а дальше
   работает `onMappingFailure` группы: `killSwitch` (по умолчанию) — `ServerFailureResponse.Create(response)`, то
   есть `SERVFAIL`; `passthrough` — исходный `response`, то есть реальный адрес. Исключения наружу не выходит
   ни при каком режиме, о неудаче пишется в журнал (`MappingFailureReporter`, не чаще строки в минуту на группу и
   причину).
4. `Dispose()` обязан освободить `IpMap` (у `LocalNftIpMap` освобождать нечего, но контракт `IDnsApplication`
   это требует).

## Инварианты (ломать нельзя)

1. **Хостовые DLL не едут в архив.** `<Reference>` + `Private=false` в csproj и исключение
   `^(TechnitiumLibrary|DnsServerCore\.)` в `package.ps1`. Если положить их рядом с `FakeIpDnsApp.dll`,
   DNS-сервер загрузит второй экземпляр в контекст плагина и проверка «это ли `IDnsApplication`» перестанет
   сходиться — приложение не загрузится.
2. **Архив плоский**: `FakeIpDnsApp.dll` + `FakeIpDnsApp.deps.json` в корне zip, без `publish/`. Имя папки
   приложения в `<config>/apps/` = имя DLL. Не переименовывать `AssemblyName`/`RootNamespace`.
3. **Только `net10.0` и C# 14.** Все свойства — в `Directory.Build.props`, в csproj их не дублировать.
   `Nullable=enable`, `ImplicitUsings=disable` → каждый `using` пишем явно.
4. **Версия**: `<Version>` в `FakeIpDnsApp.csproj` + запись в `CHANGELOG.md` (Keep a Changelog, семантическая
   нумерация, продолжающая `4.2.6` из форка — иначе DNS Server сочтёт сборку более старой и не обновит
   приложение).
5. **Теги upstream — полные имена из `versions.json`** (`v15.6.2`, `dns-server-v15.6.2`); ничего не склеивается
   и не выводится, кроме `-ReleaseVersion`, который меняет только `vMAJOR.MINOR.PATCH` внутри уже готового тега.
6. **Аллокатор lock-free**: `Volatile.Read` + `Interlocked.CompareExchange` по одному счётчику-кольцу,
   `TryReturn` — best-effort по определению. Не заменять на `lock`/`Monitor`/`ConcurrentQueue`; не хранить
   «конец аренды» — он выводится арифметикой из `IpLease(StartAddress, Count)`. Кольцо выдаёт адреса строго
   последовательно по кругу: интервал никогда не придвигается к концу диапазона (если остатка не хватает,
   арендуется остаток), поэтому один адрес не выдаётся дважды за виток. Проверка — тест
   `Allocate_IssuedAddressesFollowRingOrder_WithoutSkipsOrRepeats`. Диапазон крупнее
   `BaseIpAllocator.MaxRangeSize` (`int.MaxValue` адресов) конструктор отвергает — это держит количество адресов
   аренды внутри `int`.
7. **`nft`-таблицу и maps создаёт оператор, и маппинг — одна команда на аренду.** Приложение делает только
   `add element` / `delete element` скриптом на stdin `nft --file -`: сначала `add` всеми парами аренды
   (`add element ip vpn fakeip_map { a : b, ... }`), и только если ключ уже занят другим значением
   (`File exists`) — второй запуск с `delete element` плюс тот же `add`. Не возвращать поштучный
   `delete element` на каждый адрес (это было `N+1` процессов на аренду) и не склеивать `delete`+`add` в один
   батч: `delete` отсутствующего ключа отменил бы весь батч. Проверка — `tests/FakeIpDnsApp.Tests/Nft/`.
   Имена берутся из конфига (`table inet <ipv4TableName>`, map `<ipv4MapName>`); само создание таблиц сюда не
   добавлять. Параметр `ttl` в `LocalNftIpMap` не используется — время жизни записи в `nft` здесь не задаётся.
8. **Контракт пост-процессора**: `null` = дропнуть запрос, исходный `response` = не подменять. Возврат
   «уже фейкового» ответа (ветки cache-path) обязателен, иначе повторные запросы будут резать уже выданные адреса.
9. **Маппинг делает только локальный `nft`.** `IIpMap` реализует один класс; `grpcAgentAddress` в конфиге обязан
   падать с `NotSupportedException`, а не молча игнорироваться. Возвращать второго бэкенда можно только вместе с
   новой абстракцией и с обновлением тестов (прежний контракт `Protos/ipMap.proto` удалён целиком).
10. **Хранилище маппингов ключуется реальным адресом и не растёт.** Ключ — реальный адрес (`uint` для IPv4,
    `UInt128` для IPv6), а не домен: один реальный адрес на многих доменах даёт одну запись. Ёмкость
    выделяется один раз при создании (`MappingCapacityPlanner.Size`): не меньше запрошенной, но не больше числа
    адресов диапазона и не больше бюджета `mappingMemoryLimitBytes`; в рантайме таблица не растёт и горячий путь
    (`TryGet`/`TryPut`) не аллокирует. Инвалидация ленивая: истёкшая запись — промах, её слот остаётся занятым
    (ключ не обнуляется, иначе рвётся цепочка пробинга) и идёт как первое подходящее место для новой записи;
    фоновго свипа, таймеров и `delete element` в `nft` нет. Время жизни записи — одна константа
    `mappingTimeout`, отдельно от `maxTtl` (TTL ответа). Возврат адреса истёкшей записи в пул
    (`TryTakeExpiredAddress`) выключен по умолчанию (`returnExpiredAddresses: false`) и требует
    `maxTtl <= mappingTimeout`: запись из `nft`-map живёт неопределённо, и вернуть её адрес — значит выдать
    адрес, который всё ещё маппится на старый реальный адрес.
11. **Неудача маппинга выражается ответом, а не исключением.** Из `App.PostProcessAsync` исключение наружу не
    уходит ни при каком режиме: DNS Server перехватывает исключение пост-процессора и оставляет прежний ответ —
    то есть реальный адрес (DnsServer.`PostProcessQueryAsync`), чего `killSwitch` как раз и должен не допускать.
    Отказ — значение возврата: `killSwitch` → `ServerFailureResponse.Create(response)` (`RCODE = 2` с сохранением
    `ID`, `OPCODE`, `QUESTION`, флагов и OPT), `passthrough` → исходный `response`. `MappingFailedException`
    живёт только между `AllocateAndMapIpAddress` и `GetFakeAddressesAsync`. Проверка —
    `tests/FakeIpDnsApp.Tests/MappingFailure/` и `PostProcessing/IpMapFailureTests.cs`.

## Конвенции кода

- file-scoped namespaces; один тип на файл; имя файла = имя типа; папки по назначению (`Allocators/`, `Services/`, `Extensions/`).
- Поля и свойства `PascalCase`, параметры и локальные `camelCase`; константы `PascalCase` (`NFT`).
- Расширения типов — `extension`-участники C# 14 в `Extensions/` (`IpAddressExtensions`, `DnsDatagramExtensions`),
  обычные статические расширения — там же.
- `null`-прощение `!` там, где непустоту гарантирует контракт хоста или инвариант (`config!`, `IpMap!`, `config.Ipv4Allocator!`
  под проверкой `Ipv4Configured`); `is not null` фильтрует перед `!` в LINQ.
- Современный синтаксис: коллекционные литералы `[.. ]`, `switch`-выражения, `FrozenDictionary` +
  `AlternateLookup<ReadOnlySpan<char>>` для поиска по домену без аллокаций.
- Язык комментариев: в `App.cs` и `Allocators/` — по-русски, XML-доки и комментарии в скриптах — по-английски.
  Держитесь языка соседнего кода в том же файле.
- Абстракции уже есть: `IIpMap`, `ILogger`, `BaseIpAllocator<TUint>` + фабрики. Новый бэкенд — реализация
  `IIpMap`, новый тип адреса — наследник `BaseIpAllocator` с подходящим `TUint` (`uint`/`UInt128`).

## Конфигурация (`dnsApp.config`)

Ключи и значения по умолчанию — в таблице README. Важные детали:

- Ключ `grpcAgentAddress` из конфигов 4.2.x **не поддерживается**: любой конфиг, где этот ключ есть (даже с пустым
  значением), роняет `InitializeAsync` с `NotSupportedException`. Из поставляемого `dnsApp.config` он убран в 4.3.0,
  маппинг делает только локальный `nft` — на Windows приложение не работает вовсе.
- **`domains: []` в коде означает «диапазон не участвует в сопоставлении»** (`App.cs` делает `continue`), а README
  описывает `[]` как catch-all для всех прочих доменов. Это расхождение документов и кода: прежде чем «чинить»,
  решите, какая сторона правильная, и обновите обе.
- `disabled` (корневой) и `disabled` внутри элемента `configs[]` — разные вещи; корневой читается как `disabled`
  (исторический баг с `disable` исправлен в 4.2.7).
- `maxTtl` ограничивает TTL ответа и передаётся `IIpMap.CreateMappingsAsync`, но локальный `nft` его не использует
  (см. инвариант 7).
- `reuseMappings` (`true`) — искать ли фейковый адрес в хранилище по реальному адресу. С `false` каждый запрос
  берёт следующий адрес кольца; тесты обхода кольца (`CacheTests`, `AddressReplacementTests`) работают именно так.
- `mappingTimeout` (`3600`) — время жизни записи хранилища. `maxEntries` (`65536`) и `mappingMemoryLimitBytes`
  (`268435456`) задают ёмкость на каждый диапазон: она урезается до размера диапазона и до бюджета, факт
  пишется в журнал DNS Server (`maxEntries: requested N entries, set M ...`).
- `returnExpiredAddresses` (`false`) включает возврат адреса истёкшей записи в пул через `gcInterval +
  returnSafetyMargin` секунд после истечения. Если `maxTtl > mappingTimeout`, ключ выключается сам и пишет в
  журнал причину — иначе адрес мог бы быть выдан повторно, оставаясь в `nft`-map на старом реальном адресе.
- Размер диапазона ограничен `int.MaxValue` адресов — это `BaseIpAllocator.MaxRangeSize`, чтобы количество
  адресов аренды всегда помещалось в `int`. Крупнейший CIDR — `/2` для IPv4 и `/98` для IPv6: `/1` и `/97` —
  ровно `2^31` адресов, на один больше лимита; `0.0.0.0/0` и `::/0` отвергаются.
- `ipV6Range: "fc00::/110"` — безопасный пример, а не рабочая схема (про ULA, приоритеты RFC 6724 и выбор
  собственного `/110` из своего `/48` — раздел «Какой брать диапазон» в README).
- `logging` (значение по умолчанию в `App.cs` — `false`) включает логирование `nft`-действий через
  `IDnsServer.WriteLog`: строка на вызов `CreateMappingsAsync` и строка на освобождение занятого ключа.
- `onMappingFailure` (`killSwitch`) читается из корня как значение по умолчанию и переопределяется в
  `configs[].onMappingFailure`; неизвестное значение роняет `InitializeAsync` с `NotSupportedException` и указанием
  элемента (`configs[1].onMappingFailure = "..."`). Неудачей маппинга считаются отказ `IIpMap`, переполнение
  хранилища маппингов и пустая аренда; «домен не найден ни в одном `domains[]`» — не неудача, такой ответ
  проходит без подмены и ключа не касается. Строки о неудачах пишет `MappingFailureReporter` **независимо от
  `logging`** (с лимитом частоты), а строки о `nft`-действиях — только при `logging: true`.

## Известные расхождения и долги

- `domains: []` — см. выше (README ↔ `App.cs`).
- `ttl` не применяется в `LocalNftIpMap`.
- Команды `nft` в `LocalNftIpMap` строятся с семействами `ip`/`ip6`, а README и инвариант 7 описывают таблицы как
  `table inet <name>`. Для inet-таблицы команды должны быть вида `inet <table> <map>`. Расхождение не проверено на
  сервере: прежде чем менять семейство в скриптах, сверьте его с фактическими таблицами (`nft list tables`).
- Ошибку удаления `LocalNftIpMap` не проверяет: удалить ключ, которого нет — штатная ситуация (stderr при этом
  вычитывается, чтобы не вешать процесс `nft`). Если падает и `delete`, и последующий `add`, в исключение попадают
  обе ошибки.
- `Cache && ответ содержит CNAME` — обходной путь (`Hack for CNAME`) через `DnsServer.DirectQueryAsync` с типом
  `ANY`; он зависит от API DNS Server 15.x и при обновлении хоста его надо перепроверять.
- Запись хранилища маппингов живёт `mappingTimeout`, а пара в `nft`-map — неопределённо (её снимает только
  внешний очиститель). Поэтому `gcInterval` и `returnSafetyMargin` — допущение о чужом скрипте: если оператор
  чистит map чаще или реже, задержка возврата адреса в пул неверна, и `returnExpiredAddresses` лучше держать
  выключенным.

## Частые задачи

- **Поднять версию хоста**: `versions.json` (или `get-libs.ps1 -ReleaseVersion v15.7.0`) → `get-libs.ps1` →
  сборка → новый блок `Unreleased`/релиз в `CHANGELOG.md` → `<Version>` в csproj. Проверьте, что контракты
  `IDnsApplication`/`IDnsPostProcessor` не изменились (`.deps\DnsServer\DnsServerCore.ApplicationCommon\`).
- **Добавить ключ конфига**: прочитать в `App.InitializeAsync` через `GetPropertyValue("<ключ>", <дефолт>)`,
  добавить в `src/FakeIpDnsApp/dnsApp.config`, в таблицу README и в CHANGELOG.
- **Новый способ маппинга**: класс в `Services/` с `IIpMap`, выбор реализации в `InitializeAsync`; не забыть
  `Dispose()`, `ObjectDisposedException`-безопасность при перечитывании конфига и тесты через фейковый бэкенд
  (`FakeIpMap` для `App`, `FakeNftRunner` для самой реализации).
- **Поменять команду `nft`**: генерация скриптов — `GetAddScript`/`GetDeleteScript`/`GetTarget` в
  `Services/LocalNftIpMap.cs`, запуск процесса — `Services/NftRunner.cs`. После правки должны остаться зелёными
  тесты `tests/FakeIpDnsApp.Tests/Nft/LocalNftIpMapTests.cs` (они сравнивают текст скрипта и число запусков).
- **Поменять ёмкость или время жизни хранилища маппингов**: `Mapping/MappingCapacityPlanner.cs`
  (`DefaultShardCount`, `MaxShardCount`, `MaxLoadPercent`, `MinimumEntries`, `Size`, `Plan`), значения по
  умолчанию ключей — в `App.InitializeAsync`. Проверить, что совпадают `tests/FakeIpDnsApp.Tests/Mapping/` и
  `PostProcessing/MappingStoreConfigTests.cs`.
- **Поменять поведение при неудаче маппинга**: режимы и разбор ключа — `MappingFailure/MappingFailurePolicyConfig.cs`,
  применение к запросу — `App.HandleMappingFailure`, форма отказа — `MappingFailure/ServerFailureResponse.cs`,
  журнал — `MappingFailure/MappingFailureReporter.cs`. Менять `throw` в `AllocateAndMapIpAddress` на «вернуть
  ответ» нельзя (инвариант 11). Проверить должны `tests/FakeIpDnsApp.Tests/MappingFailure/` и
  `PostProcessing/IpMapFailureTests.cs`.
- **Замерить память и скорость хранилища**: `dotnet run -c Release benchmarks\FakeIpDnsApp.Benchmarks -- --memory`
  (байт на запись против `ConcurrentDictionary`) и `dotnet run -c Release benchmarks\FakeIpDnsApp.Benchmarks`
  (BenchmarkDotNet). Числа фиксируются в README, раздел «Хранилище маппингов и память».

## Чего не делать

- Не копировать `libs\*.dll` в `bin\`, `publish`, `dist\` или в архив; не добавлять хостовые сборки как
  `PackageReference`/`ProjectReference`.
- Не коммитить `libs/`, `.deps/`, `bin/`, `obj/`, `dist/`, `.idea/`.
- Не править ничего внутри `.deps\`.
- Не менять `TargetFramework`/`LangVersion` в `FakeIpDnsApp.csproj` и не возвращать поддержку .NET 8/9.
- Не переключать ключ хранилища маппингов на домен и не хранить в записи отдельный TTL (`min(TTL, maxTtl)`): это
  снова десятки байт на запись и дублирование одного реального адреса на многих доменах (инвариант 10).
- Не растить таблицу хранилища в рантайме, не добавлять в него фоновый свип, таймеры и очистку по расписанию,
  и не включать `returnExpiredAddresses` без `maxTtl <= mappingTimeout`.
- Не возвращать gRPC-агента, `GrpcIpMap`, `ipMap.proto` и ключ `grpcAgentAddress` без новой абстракции `IIpMap`
  и без тестов на неё.
- Не искать `nft` на Windows локально: `nft` — это Linux, логика маппинга проверяется тестами через
  `FakeNftRunner`.
- Не переименовывать `FakeIpDnsApp` (ни сборку, ни namespace) и не возвращать старое имя `FakeIpRouting`.
- Не писать в `README.md`/`CHANGELOG.md` утверждения, которых нет в коде, — про `domains: []` это особенно актуально.

## Коммиты

- Короткий императив с conventional-префиксом: `fix: ...`, `build: ...`, `docs: ...`, `refactor: ...`,
  `chore: ...`, `feat: ...` (ранние коммиты без префикса — не ориентир).
- Изменение версии, контрактов конфига или поведения приложения сопровождается записью в `CHANGELOG.md`
  (`Added` / `Changed` / `Fixed` / `Removed`, русские формулировки).
