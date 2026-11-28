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
| Собираться против установленного сервера | `dotnet build -p:LibDir="C:\Program Files\DnsServerApp"` |

Тесты **есть** (`dotnet test FakeIpDnsApp.sln -c Release`, проект `tests/FakeIpDnsApp.Tests`, xunit): 173 теста на
кольцо аллокатора, `IpLease`, фабрики аллокаторов и `IPAddressRange`, 103 теста post-processing самого `App`
(сопоставление домена, подмена A/AAAA/CNAME, кэш фейковых адресов, TTL, разбор конфига, сбой бэкенда), 15 тестов
на `LocalNftIpMap` (какой скрипт `nft` собирается и сколько запусков процесса уходит на одну аренду) и 138 тестов
загрузки списков доменов (`DomainSources/`: имена, форматы, дисковая копия, снимок, фоновый цикл, загрузчик,
`FakeRangeGateway`; `PostProcessing/AppDomainSourcesTests.cs` — whole-прогон `InitializeAsync` + `PostProcessAsync`).
Тесты `App` гоняют реальный `App.PostProcessAsync` через фейковый `IDnsServer`/`IDnsCache`/`IIpMap` (`Support/`), а сам
тестовый csproj ссылается на хостовые DLL **копируемыми** ссылками — `dotnet test` требует заполненного `libs\`
(`.\build\get-libs.ps1`). Хостовые сборки при этом попадают только в `tests\...\bin\`, а `package.ps1` публикует
только `src\FakeIpDnsApp` — инвариант 1 не ломается. CI **нет**. Проверка изменений = тесты + чистая сборка +
`package.ps1` + прогон на сервере. Сейчас `dotnet build -c Release` (SDK 10.0.301, `libs\` заполнен) даёт
**0 warnings, 0 errors**; держите эту планку.

Сам `NftRunner` (запуск процесса `nft`) тестами не покрыт: `nft` — это Linux. `LocalNftIpMap` покрыт через
фейковый `INftRunner` (`Support/FakeNftRunner.cs`), который пишет каждый скрипт и отвечает заготовленным
результатом. Также не покрыт реальным сетевым прогоном `DefaultDomainSourceDownloader`: HTTP-транспорт
проверяется `Support/LocalHttpTestServer.cs` на loopback, а `FakeRangeGateway` — фейковым `IDnsServer`
(`FakeDnsServer`) и фейковым `IIpMap` (`FakeIpMap`); цепочки `nft` `output`/`forward`, которые дотранслируют
соединение приложения с фейкового адреса на реальный, проверяются только на сервере.
Полный прогон недоступен с Windows-машины: локально проверяются компиляция, тесты и состав архива.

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
  RangeConfig.cs          диапазон + лимиты адресов на домен
  IPAddressRange.cs       парсинг CIDR и формата A-B, Equals/GetHashCode (по ним ключ аллокатора)
  DomainLevelEnumerable.cs  итератор уровней домена для поиска по FrozenDictionary
  Allocators/             BaseIpAllocator, Ipv4/Ipv6Allocator (+Factory), IpLease, IpAddressMath
  Extensions/             DomainExtensions, EnumerableExtensions, IpAddressExtensions,
                          DnsDatagramExtensions (extension-участники C# 14)
  Services/               IIpMap, LocalNftIpMap (nft CLI), INftRunner/NftRunner/NftRunResult (запуск
                          `nft --file -`), ILogger, DnsServerLogger, NullLogger
  DomainSources/          DomainSourceOptions/Config (ключи конфига), DomainName + DomainListParser (разбор
                          форматов), DomainSourceStore + DomainSourceEntry (дисковая копия), DomainSnapshot +
                          DomainSnapshotBuilder (снимок «домен → диапазон»), DomainSourceUpdater (фоновый цикл),
                          IDomainSourceDownloader + DefaultDomainSourceDownloader (HTTP/file, два режима),
                          DirectQueryDnsClient (разрешение имени источника через сервер),
                          IFakeRangeGateway + FakeRangeGateway (фейковый адрес источника: аренда из своего
                          диапазона и пара фейковый → реальный в map)
docs/domain-sources.md   документация по загрузке списков: форматы, приоритеты, дисковая копия, режимы
tests/FakeIpDnsApp.Tests/ xunit-тесты: IPAddressRangeTests.cs, Allocators/ (кольцо, TryReturn, IpLease,
                          фабрики, многопоточность), PostProcessing/ (App: домены, подмена A/AAAA/CNAME, кэш,
                          TTL, конфиг, сбой IIpMap, AppDomainSourcesTests), Nft/ (LocalNftIpMap: скрипты nft,
                          занятый ключ map, число запусков), DomainSources/ (имена, парсер, копии, снимок,
                          цикл обновления, загрузчик, FakeRangeGateway), SampleData/ (образец raw- и JSON-списка),
                          Support/ (TestRanges, TestConfigs, DnsMessages, FakeDnsServer,
                          FakeDnsCache, FakeIpMap, FakeNftRunner, FakeLogger, MapAttempt, QueryOutcome,
                          AppHarness — фейковый хост и прогон `App.PostProcessAsync`; DomainSourceTestKit,
                          FakeDomainSourceDownloader, FakeFakeRangeGateway, TempCacheDirectory,
                          LocalHttpTestServer,
                          DomainSourceApp — фейковый источник и доступ к полям `App`)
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

1. `InitializeAsync(dnsServer, config)` — разбор `dnsApp.config`: создание аллокаторов, создание единственного
   `IIpMap` — локального `LocalNftIpMap` (ключ `grpcAgentAddress` роняет `InitializeAsync` с
   `NotSupportedException`), чтение ключов загрузки списков (`DomainSourceOptions.Read`,
   `DomainSourceConfig.Read`) и построение снимка `DomainSnapshot` — `FrozenDictionary<string,int>`
   домен → индекс диапазона вместе с самими диапазонами. Существующие аллокаторы **переиспользуются** при
   перечитывании конфига (`Snapshot.Configs` из прошлого вызова добавляются в новые фабрики), чтобы кольцо
   адресов не сбрасывалось.
2. Если у хотя бы одного `configs[]` есть `domainSources`/`excludeSources` — создаётся `DomainSourceUpdater`:
   `LoadFromDisk()` строит первый снимок по дисковым копиям (сеть на этом этапе не трогается), `Start()`
   поднимает фоновый цикл (`PeriodicTimer` по `domainRefreshIntervalMinutes`), который условным GET обновляет
   копии и публикует новый снимок через `Volatile.Write`. Прежний обновитель освобождается до создания нового.
3. `PostProcessAsync(...)` — фильтр (`IN`, `StandardQuery`, `NoError`, есть ответ, тип A/AAAA, домен найден
   в текущем снимке), затем выдача аренды из аллокатора → `IIpMap.CreateMappingsAsync` (одна команда
   `add element` на всю аренду) → новый `DnsDatagram` с `TTL = min(TTL, maxTtl)`.
4. Если маппинг не создался — `allocator.TryReturn(lease)` и повторное `throw`: адреса возвращаются в пул,
   только если кольцо пула всё ещё стоит на конце этой аренды.
5. `Dispose()` обязан освободить `IpMap` (у `LocalNftIpMap` освобождать нечего, но контракт `IDnsApplication`
   это требует) и фоновый цикл обновления списков.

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
10. **Списки доменов — неизменяемый снимок, который подменяется одной ссылкой.** Чтение идёт из
    `Volatile.Read(ref Snapshot)`, никаких локов на пути запроса; новый снимок носит **те же** `RangeConfig` и
    их аллокаторы, поэтому обновление списков не сбрасывает позицию кольца. `InitializeAsync` сеть не ждёт
    (первый снимок — по дисковым копиям), фоновых циклов не бывает больше одного (перечитывание конфига
    освобождает прежний `DomainSourceUpdater`), недоступный источник не меняет список — работает дисковая
    копия. HTTP-обмен с источником — только через `IDomainSourceDownloader` (тесты подменяют её фейком,
    сеть тестам не нужна), фейковый адрес источника в режиме `fetchViaFakeRange` — только через
    `IFakeRangeGateway` (тесты подменяют его фейком, `FakeFakeRangeGateway`), имя источника разрешается только
    через `DirectQueryAsync` (обычный `ResolveAsync` прошёл бы через `PostProcessAsync`, и приложение
    подменило бы себе адрес источника).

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
- **`domains: []` означает «у диапазона нет своих доменов»**: без `domainSources`/`excludeSources`
  `App.cs` делает `continue` (диапазон в сопоставлении не участвует), с источниками — участвует (с 4.4.0).
  Catch-all для «всех прочих доменов» в коде нет ни в одной версии. README 4.3.0 и раньше описывал `[]` как
  catch-all — это утверждение убрано из README в 4.4.0; проверка поведением — тест
  `DomainMatchingTests.EmptyDomainsList_RangeIsNotUsedForMatching`.
- `disabled` (корневой) и `disabled` внутри элемента `configs[]` — разные вещи; корневой читается как `disabled`
  (исторический баг с `disable` исправлен в 4.2.7).
- `maxTtl` ограничивает TTL ответа и передаётся `IIpMap.CreateMappingsAsync`, но локальный `nft` его не использует
  (см. инвариант 7).
- Размер диапазона ограничен `int.MaxValue` адресов — это `BaseIpAllocator.MaxRangeSize`, чтобы количество
  адресов аренды всегда помещалось в `int`. Крупнейший CIDR — `/2` для IPv4 и `/98` для IPv6: `/1` и `/97` —
  ровно `2^31` адресов, на один больше лимита; `0.0.0.0/0` и `::/0` отвергаются.
- `ipV6Range: "fc00::/110"` — безопасный пример, а не рабочая схема (про ULA, приоритеты RFC 6724 и выбор
  собственного `/110` из своего `/48` — раздел «Какой брать диапазон» в README).
- `logging` (значение по умолчанию в `App.cs` — `false`) включает логирование `nft`-действий через
  `IDnsServer.WriteLog`: строка на вызов `CreateMappingsAsync` и строка на освобождение занятого ключа.
  С 4.4.0 туда же пишутся строки загрузки списков доменов (режим обращения к источнику и адрес, разбор,
  возраст протухшей копии, пересборка снимка, обрезка `maxDomains`).
- `fetchViaFakeRange` — один глобальный ключ (`false`); у источника в `configs[]` своего режима нет и добавлять
  его туда нельзя. В этом режиме `FakeRangeGateway` арендует адрес источника из того `configs[]`, которому
  принадлежит этот URL (у общего URL — из первого), и добавляет в map пару фейковый → реальный; хост источника
  в `domains` для этого не нужен.

## Известные расхождения и долги

- `ttl` не применяется в `LocalNftIpMap`.
- Команды `nft` в `LocalNftIpMap` строятся с семействами `ip`/`ip6`, а README и инвариант 7 описывают таблицы как
  `table inet <name>`. Для inet-таблицы команды должны быть вида `inet <table> <map>`. Расхождение не проверено на
  сервере: прежде чем менять семейство в скриптах, сверьте его с фактическими таблицами (`nft list tables`).
- Ошибку удаления `LocalNftIpMap` не проверяет: удалить ключ, которого нет — штатная ситуация (stderr при этом
  вычитывается, чтобы не вешать процесс `nft`). Если падает и `delete`, и последующий `add`, в исключение попадают
  обе ошибки.
- `Cache && ответ содержит CNAME` — обходной путь (`Hack for CNAME`) через `DnsServer.DirectQueryAsync` с типом
  `ANY`; он зависит от API DNS Server 15.x и при обновлении хоста его надо перепроверять.
- Режим `fetchViaFakeRange: true` на реальном `nft` не проверялся: `FakeRangeGateway` создаёт только пары в
  map, а цепочки `output`/`forward`, которые транслируют пакет с фейкового адреса на реальный, настраивает
  оператор. Тесты проверяют аренду и пару в map на фейковом `IIpMap`, не реальный `nft`.
  Без таких правил загрузка кончится таймаутом. Проверять на сервере.
- `maxDomains` по умолчанию (200 000) выбран как «десятки мегабайт на снимок», фактическое потребление памяти
  в реальной конфигурации не измерялось.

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
- **Добавить формат списка или источник**: разбор — `DomainSources/DomainListParser.cs` (и валидация имени в
  `DomainName.cs`), транспорт и режимы обращения — `DomainSources/DefaultDomainSourceDownloader.cs`, фейковый
  адрес источника — `DomainSources/FakeRangeGateway.cs`, приоритеты
  множества доменов — `DomainSources/DomainSnapshotBuilder.cs`, цикл и дисковая копия — `DomainSourceUpdater.cs`
  и `DomainSourceStore.cs`. Тесты — `tests/FakeIpDnsApp.Tests/DomainSources/` (сеть заменяется
  `FakeDomainSourceDownloader`), документация — `docs/domain-sources.md` и таблица README.
- **Ключ загрузки списков**: корневые — в `DomainSourceOptions.Read`, на элемент `configs[]` — в
  `DomainSourceConfig.Read`; затем `dnsApp.config`, таблица README, `docs/domain-sources.md` и CHANGELOG.

## Чего не делать

- Не копировать `libs\*.dll` в `bin\`, `publish`, `dist\` или в архив; не добавлять хостовые сборки как
  `PackageReference`/`ProjectReference`.
- Не коммитить `libs/`, `.deps/`, `bin/`, `obj/`, `dist/`, `.idea/`.
- Не править ничего внутри `.deps\`.
- Не менять `TargetFramework`/`LangVersion` в `FakeIpDnsApp.csproj` и не возвращать поддержку .NET 8/9.
- Не возвращать gRPC-агента, `GrpcIpMap`, `ipMap.proto` и ключ `grpcAgentAddress` без новой абстракции `IIpMap`
  и без тестов на неё.
- Не искать `nft` на Windows локально: `nft` — это Linux, логика маппинга проверяется тестами через
  `FakeNftRunner`.
- Не переименовывать `FakeIpDnsApp` (ни сборку, ни namespace) и не возвращать старое имя `FakeIpRouting`.
- Не писать в `README.md`/`CHANGELOG.md` утверждения, которых нет в коде: в 4.3.0 и раньше README обещал
  `domains: []` как «все домены, не описанные в других диапазонах», хотя код на такой ключ не смотрит.
  Прочитать поведение можно по `App.cs` и тестам, а не по прежним формулировкам документов.
- Не ходить в сеть из `InitializeAsync` и не поднимать второй фоновый цикл обновления списков (см. инвариант 10);
  не менять таблицы/цепочки `nft` в `LocalNftIpMap` «для режима `fetchViaFakeRange`» — их создаёт оператор.
- Не давать источнику собственного ключа режима загрузки: `fetchViaFakeRange` один и он в корне конфига.

## Коммиты

- Короткий императив с conventional-префиксом: `fix: ...`, `build: ...`, `docs: ...`, `refactor: ...`,
  `chore: ...`, `feat: ...` (ранние коммиты без префикса — не ориентир).
- Изменение версии, контрактов конфига или поведения приложения сопровождается записью в `CHANGELOG.md`
  (`Added` / `Changed` / `Fixed` / `Removed`, русские формулировки).
