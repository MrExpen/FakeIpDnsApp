# Changelog

Формат — [Keep a Changelog](https://keepachangelog.com/ru/1.1.0/), версия — семантическая.
Версия намеренно продолжает нумерацию приложения в форке `DnsFakeIpServer` (`4.2.6`), чтобы DNS Server считал
сборки из этого репозитория более новыми, чем уже установленные.

## [4.5.0] - 2026-11-29

### Added

- Ключ `dnsApp.config` `onMappingFailure` (значение по умолчанию `killSwitch`) и его переопределение внутри
  `configs[].onMappingFailure`: что делать, когда домен попал в `configs[].domains[]`, адрес из пула взят, но пара
  «фейковый → реальный» не создалась. Значения: `killSwitch` — ответ заменяется на `SERVFAIL`, `passthrough` —
  остаётся исходный ответ DNS Server, то есть клиент получает реальный адрес. Домен, не попавший ни в один
  `configs[].domains[]`, неудачей не считается и ключа не касается.
- `MappingFailure/MappingFailurePolicy.cs` и `MappingFailure/MappingFailurePolicyConfig.cs` — режимы и их разбор:
  корневой ключ как значение по умолчанию, `configs[].onMappingFailure` как переопределение группы, неизвестное
  значение роняет `InitializeAsync` с `NotSupportedException` и указанием элемента (`configs[1].onMappingFailure
  = "..."`). `configs[]` с `disabled: true` нумеруются для сообщений об ошибках так же, как их читает сервер.
- `MappingFailure/MappingFailureReason.cs`, `MappingFailure/MappingFailedException.cs` и
  `MappingFailure/MappingAttempt.cs` — причины неудачи (`IIpMap` не принял пары, хранилище маппингов не приняло
  созданную пару, пул диапазона отдал ноль адресов), внутренняя обёртка отказа и результат
  `GetFakeAddressesAsync`: подмена либо удалась и есть адреса, либо известна причина.
- `MappingFailure/ServerFailureResponse.cs` — `SERVFAIL` (`RCODE = 2`) конструктором `DnsDatagram`: сохраняются
  `ID`, `OPCODE`, `QUESTION`, флаги и OPT-запись исходного ответа, ANSWER/AUTHORITY/ADDITIONAL пустые.
- `MappingFailure/MappingFailureReporter.cs` — журнал неудач маппинга с защитой от спама: первая неудача группы
  пишется сразу, дальше не чаще одной строки в минуту на пару «диапазон + причина» либо когда накопилось 50
  подавленных; в строке указывается, сколько неудач подавлено. Ключ — группа и причина, не домен. Ключ `logging`
  на эти строки не влияет: `passthrough` не имеет права быть безмолвным. Счётчик всех неудач —
  `ReportedFailures`.
- `RangeConfig.OnMappingFailure` — режим конкретной группы конфига.
- Тесты: `tests/FakeIpDnsApp.Tests/MappingFailure/` — 15 тестов на поведение через фейковый хост (дефолтный
  `killSwitch` отвечает `SERVFAIL`, `passthrough` отвечает реальным адресом и пишет в журнал,
  переопределение `configs[].onMappingFailure` поверх корневого, отказ `InitializeAsync` на неизвестном значении,
  переполнение хранилища маппингов (`maxEntries: 1`) в обоих режимах, `reuseMappings: false`, IPv6, домен вне
  `domains[]` не считается неудачей, одна строка журнала на повторяющуюся неудачу, восстановление бэкенда),
  6 тестов на защиту от спама в `MappingFailureReporter` (на `TestTimeProvider`, без сна) и 5 тестов на форму
  `SERVFAIL`-ответа. Всего — 386 тестов.

### Changed

- Сбой `IIpMap` больше не выбрасывает исключение из `App.PostProcessAsync`: по умолчанию ответ заменяется на
  `SERVFAIL`. Прежде исключение доходило до DNS Server, а тот перехватывал его и отправлял клиенту прежний ответ
  — то есть реальный адрес, чего `killSwitch` и должен не допускать.
- `GetFakeAddressesAsync` возвращает `MappingAttempt<TUint>` (адреса плюс причина неудачи) вместо массива адресов.
- Адреса неудавшейся аренды возвращаются в пул (`allocator.TryReturn`) и при `killSwitch`, и при `passthrough`;
  не возвращаются только когда маппинг в `nft` уже создан, а хранилище его не запомнило (`MappingStoreFull`) —
  эти адреса уже участвуют в маппинге.
- Поставляемый `dnsApp.config` содержит `"onMappingFailure": "killSwitch"`.
- `tests/FakeIpDnsApp.Tests/PostProcessing/IpMapFailureTests.cs` проверяет отказ как `SERVFAIL`-ответ, а не как
  исключение; возврат адресов в пул после сбоя и после серии сбоев проверяются теми же тестами.

## [4.4.0] - 2026-11-29

### Added

- `Mapping/BaseMappingStore.cs`, `Mapping/Ipv4MappingStore.cs` и `Mapping/Ipv6MappingStore.cs` — хранилище
  маппингов «реальный адрес → фейковый адрес»: открытая адресация с линейным пробингом, три параллельных
  массива (`TUint[]` ключ, `TUint[]` значение, `uint[]` метка времени), 32 шарды по хешу ключа, запись под
  `System.Threading.Lock` своей шарды, чтение без монитора (seqlock по версии шарды). Ключ — реальный адрес,
  а не домен: один реальный адрес на многих доменах даёт одну запись. IPv6 — отдельная реализация на
  `UInt128`.
- `Mapping/MappingCapacityPlanner.cs`, `Mapping/MappingStoreSizing.cs`, `Mapping/MappingMemoryPlan.cs` и
  `Mapping/RangeCapacityRequest.cs` — расчёт ёмкости: размер таблицы считается один раз при старте по
  `maxEntries`, числу адресов диапазона и бюджету `mappingMemoryLimitBytes`; таблица не растёт в рантайме.
- Новые ключи `dnsApp.config`: `reuseMappings` (по умолчанию `true`), `mappingTimeout` (`3600`), `maxEntries`
  (`65536`), `mappingMemoryLimitBytes` (`268435456`), `returnExpiredAddresses` (`false`), `gcInterval` (`3600`),
  `returnSafetyMargin` (`300`).
- `PostProcessAsync` сначала ищет фейковый адрес в хранилище по реальному адресу ответа: попадание не тратит
  адрес из пула и не запускает `nft`. Промах арендует адреса кольцом, одним вызовом `IIpMap` записывает всю
  аренду и сохраняет пары в хранилище; если аллокатор отдал меньше адресов, чем доменов, ответ урезается до
  выданного числа. Истёкшая запись — промах, её слот используется новой записью этого же ключа.
- `TryTakeExpiredAddress` (ключ конфига `returnExpiredAddresses`, по умолчанию выключен): при повторном запросе
  того же реального адреса его старый фейковый адрес возвращается в пул и кольцу не нужно новое место. Адрес
  возвращается не раньше, чем через `gcInterval + returnSafetyMargin` секунд после истечения записи, и ровно
  один раз (метка слота `RecycledExpiresAt`).
- `App.InitializeAsync` при перечитывании конфига сохраняет аллокаторы **и** хранилища уже известных диапазонов:
  выданная ранее пара живёт в прежнем хранилище; меняются только `mappingTimeout` и разрешение возврата адресов.
- Тесты: `tests/FakeIpDnsApp.Tests/Mapping/` — 60 тестов на `Ipv4MappingStore` (попадание, промах, истечение,
  переиспользование истёкшего слота, переполнение шарды, нулевой ключ, `TryTakeExpiredAddress`, совпадение
  размера с планом, отсутствие аллокаций в горячем пути), `Ipv6MappingStore` (оба полуслова адреса, ширина
  слота) и `MappingStoreConcurrencyTests` (16 потоков: одна запись на ключ, одновременные чтение и запись,
  адрес отдаётся в пул ровно один раз); `Mapping/MappingCapacityPlannerTests` — ~20 тестов на расчёт ёмкости и
  ограничение бюджетом; `PostProcessing/MappingStoreConfigTests` — 12 тестов на новые ключи конфига через фейковый
  хост. Всего — 360 тестов.
- `benchmarks/FakeIpDnsApp.Benchmarks` (BenchmarkDotNet 0.14.0): сравнение хранилища с
  `ConcurrentDictionary` по скорости и по байтам на запись. В архив приложения не попадает:
  `build/package.ps1` публикует только `src/FakeIpDnsApp`. Числа — в разделе «Хранилище маппингов и память»
  в `README.md`.

### Changed

- Метка времени текущей секунды кэшируется на 250 мс: `TimeProvider.GetUtcNow()` стоил ~26 ns на каждый
  `TryGet`. Подменные часы (тесты) по-прежнему читаются на каждый вызов.
- `maxTtl` по-прежнему ограничивает только TTL ответа, но теперь участвует в проверке конфига:
  `maxTtl` > `mappingTimeout` выключает `returnExpiredAddresses` с записью в журнал DNS Server — адрес нельзя
  выдавать заново, пока запись может жить в `nft`-map.
- `App.PostProcessAsync` при `reuseMappings: true` больше не обходит кольцо на каждый запрос: повторный запрос
  домена с тем же реальным адресом получает тот же фейковый адрес. Тесты обхода кольца (`CacheTests`,
  `AddressReplacementTests`) проверяют его с `reuseMappings: false`.
- Тестовый конфиг-хелпер `TestConfigs` умеет новые ключи, `AppHarness` отдаёт `Ipv4Stores` и `Ipv6Stores`
  текущего конфига — тесты проверяют фактическую ёмкость хранилищ и предупреждения о её уменьшении.

### Fixed

- Сборка AAAA-ответа использовала `DnsARecordData` для адресов IPv6 — теперь `DnsAAAARecordData`.

## [4.3.0] - 2026-11-28

### Added

- Тестовый проект `tests/FakeIpDnsApp.Tests` (xunit 2.9.2, `net10.0`) в `FakeIpDnsApp.sln`: 173 теста на
  `BaseIpAllocator` (обход кольца, переполнение счётчика, `TryReturn`, фабрики, 16 потоков), `IpLease` и
  `IPAddressRange`.
- 103 теста post-processing самого `App` (`tests/FakeIpDnsApp.Tests/PostProcessing/`): домены из списка и вне его
  (поддомены, `ignoreCase`, класс/тип/OPCODE/RCODE запроса, пустой ANSWER, `disabled` у конфига и у приложения);
  подмена A и AAAA — все адресные записи ответа, лимиты `maxIpv4AddressesPerDomain` / `maxIpv6AddressesPerDomain`
  (в том числе `0` = без лимита и отсутствие ключа = 1), обход кольца и поведение на хвосте диапазона;
  ответы с CNAME — в ответе остаются только адресные записи, имена записей = запрошенный домен, повторный запрос
  берёт уже выданные адреса из кэша сервера и не тратит новый; кэш фейковых адресов (`cache: true` кладёт
  подменённый ответ в `IDnsServer.DnsCache`, повторный запрос не расходует адрес, `cache: false` расходует
  следующий); `maxTtl` (TTL записи = `min(TTL записи, maxTtl)`, значение по умолчанию, TTL передаётся `IIpMap`);
  разбор `dnsApp.config` (отказ от `grpcAgentAddress`, выбор `LocalNftIpMap`, комментарии в JSON, ошибки
  конфига, перечитывание конфига с сохранением позиции кольца и `Dispose()` прежнего `IIpMap`, `Dispose()` приложения
  освобождает `IIpMap`); возврат выданных адресов в пул при сбое `IIpMap` (одиночная и мультиадресная аренда).
  Хост для них — фейковые `IDnsServer`, `IDnsCache` и `IIpMap` из `Support/`, тестовый csproj ссылается на
  хостовые DLL копируемыми ссылками: `dotnet test` требует заполненного `libs\`, в архив хостовые сборки
  по-прежнему не попадают.
- `Services/INftRunner.cs`, `Services/NftRunner.cs` и `Services/NftRunResult.cs` — запуск `nft` вынесен из
  `LocalNftIpMap` в отдельную абстракцию: интерфейс принимает готовый скрипт и возвращает `{ ExitCode, stderr }`,
  `NftRunner` гоняет его через `nft --file -`. Генерацию скриптов можно тестировать без `nft`.
- 15 тестов на `LocalNftIpMap` (`tests/FakeIpDnsApp.Tests/Nft/LocalNftIpMapTests.cs`): сколько запусков `nft`
  выходит на один вызов маппинга, какой скрипт в них уходит, имя таблицы и карты из конфига, поведение на занятом
  ключе map, ошибка другого рода, провал обеих попыток, смешанные семейства, `ttl`, строки лога.
  Хост для них — `Support/FakeNftRunner.cs` (пишет каждый скрипт и отвечает заготовленным результатом) плюс
  `Support/FakeLogger.cs`.
- Сам `NftRunner` (запуск процесса `nft`) тестами не покрыт и проверяется прогоном на сервере: `nft` — это Linux.

### Changed

- Максимальный размер диапазона зафиксирован: `BaseIpAllocator.MaxRangeSize` = `int.MaxValue` адресов (было
  `uint.MaxValue`). Крупнейший CIDR — `/2` для IPv4 и `/98` для IPv6: `/1` и `/97` — это `2^31` адресов, на один
  больше лимита; вместе с ними отвергаются `0.0.0.0/0` и `::/0`. Теперь количество адресов аренды всегда
  помещается в `int`.
- `dnsApp.config` больше не содержит глобально маршрутизируемый префикс: `ipV6Range` по умолчанию — `fc00::/110`
  (ULA, RFC 4193) вместо `/110` из чужого `/48`, выделенного хостинг-провайдеру. Рабочий IPv6-диапазон обязан быть
  собственным и глобально маршрутизируемым — в README для этого отдельный раздел с объяснением про приоритет ULA
  и про то, что Windows-клиент при двух стеках уйдёт на IPv4.
- `LocalNftIpMap.CreateMappingsAsync`: один вызов маппинга — один запуск `nft` вместо `N+1`. Раньше на аренду из
  N адресов уходило N процессов `nft delete element` (по одному на адрес) плюс один `nft add element`. Теперь все
  пары уезжают одной командой `add element` со списком элементов, а предварительное удаление нужно только если ключ
  map уже занят другим значением — тогда `add` отбивается с `File exists` и следует вторая попытка: батч
  `delete element` (ошибку удаления по-прежнему никто не смотрит) плюс тот же `add`. Заодно исчезло окно, когда
  фейковый адрес уже отвязан от реального, но новый маппинг ещё не создан.
- Скрипт команд `nft` собирается текстом и уходит на stdin `nft --file -`: сколько бы команд в нём ни было, это
  один процесс и одна транзакция ядра.
- `grpcAgentAddress` в `dnsApp.config` больше не читается: `InitializeAsync` на любой конфиг с этим ключом падает с
  `NotSupportedException` и текстом, что ключ нужно убрать. Проверка стоит до создания `IIpMap`, поэтому неудачное
  перечитывание конфига не выбрасывает уже работающий маппинг. Маппинг делает только локальный `nft`, то есть на
  Windows приложение больше не работает вовсе.
- `maxTtl` в README: ограничивает TTL ответа; время жизни записи в `nft`-map приложением не задаётся (прежняя
  формулировка «время жизни маппинга в таблицах» коду не соответствовала).

### Removed

- gRPC-бэкенд маппинга удалён целиком: `Services/GrpcIpMap.cs`, `Protos/ipMap.proto` (`IpGrpcMap.MapIp` /
  `MapIpMultiple`), `IpAddressExtensions.ToByteString()` и NuGet-ссылки `Google.Protobuf`, `Grpc.Net.Client`,
  `Grpc.Tools`. Ключ `grpcAgentAddress` удалён из поставляемого `dnsApp.config`.
- `IIpMap` теперь реализует только `LocalNftIpMap`; `ttl` в подписи `IIpMap.CreateMappingsAsync` остался — его
  считает `App`, но локальный `nft` время жизни элемента map не устанавливает.

### Fixed

- `LocalNftIpMap`: смешанный по семействам вызов больше не отправлял IPv6-адреса в IPv4-таблицу — ветка разделения
  передавала `ipv4: true` и для IPv4-, и для IPv6-группы, поэтому `add element ip6 <table> <map>` для IPv6-адресов
  не собиралась никогда. В `App` такого вызова не бывает (подмена A или AAAA всегда одно семейственная), так что
  баг был достижим только в будущем; поведение закреплено тестом `MixedFamilies_UseSeparateRunPerFamily`.
- README: ключ `logging` появился в таблице ключей — он читается `App.cs` (по умолчанию `false`) и стоит в примере
  `dnsApp.config`, но в таблице его не было.
- Сниппет `versions.json` в README приведён к фактическому пину (`v15.6.2`), примеры `get-libs.ps1` больше не
  ссылаются на релизы, которых нет в примере, а комментарий `Directory.Build.props` не утверждает, что контракт
  хоста — `10.0`.
- `AGENTS.md` и `README.md`: лимит размера диапазона — `int.MaxValue` адресов, крупнейший CIDR `/2` для IPv4 и
  `/98` для IPv6; раздел про тесты и карта репозитория с `tests/FakeIpDnsApp.Tests`.
- `BaseIpAllocator.Allocate` больше не прижимает аренду к концу диапазона (`start = RangeSize - count`): если до
  конца диапазона осталось меньше адресов, чем просят, арендуется остаток хвоста. Прежнее поведение повторно
  выдавало адреса активной предыдущей аренды: на `192.0.2.0/29` и трёх адресах на домен `192.0.2.5` выдавался
  дважды за виток, на `10.0.0.0-10.0.0.9` и четырёх адресах — `10.0.0.6` и `10.0.0.7`.
- Последовательность выдачи снова равна обходу кольца без пропусков и повторов; при разных
  `maxIpv4AddressesPerDomain` / `maxIpv6AddressesPerDomain` у одного диапазона выдача остаётся ровной — разброс
  количества выдач между адресами диапазона не больше 1.
- Текст ошибки размера диапазона: вместо `Ip range is too big. For ipv6 supported cidr >= 96` — сообщение с
  фактическим количеством адресов, лимитом и требуемыми префиксами. Прежний текст противоречил проверке:
  `/96` — это ровно `2^32` адресов, и он тоже не поддерживается.
- `IPAddressRange.ParseRange` читает байты адресов беззнаково (`isUnsigned: true`): диапазоны, пересекающие
  старший бит адреса, больше не отвергаются как «перевёрнутые» — работают `100.0.0.1-200.0.0.1`,
  `0.0.0.1-255.255.255.255`, `::1-ffff::1` и `2001:db8::-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff`.
- `IPAddressRange.ParseCidr` проверяет отрицательную длину префикса: `10.0.0.1/-1` даёт `FormatException` вместо
  `IndexOutOfRangeException` в маскировании байтов.
- `IPAddressRange.ParseRange` проверяет результат `TryWriteBytes` вместо `out _` и не строит адрес из
  недозаписанных байтов.
- `LocalNftIpMap.CreateMappingsAsync`: смешанный по семействам набор больше не роняет приложение —
  `Distinct().IsSingle()` при двух семействах бросает `InvalidOperationException`, из-за чего ветка разделения на
  IPv4- и IPv6-команды была недостижимой.
- `LocalNftIpMap`: stderr процесса `nft` вычитывается параллельно ожиданию завершения — переполненный буфер pipe
  больше не вешает запрос навсегда; у процесса удаления убран `RedirectStandardOutput`, который никто не читал.
  `ExitCode` удаления по-прежнему не проверяется: удалить несуществующий элемент — штатная ситуация.
- `IpLease`: `IReadOnlyCollection<IPAddress>.Count` больше не может стать отрицательным — аллокатор не принимает
  диапазон крупнее `int.MaxValue` адресов, поэтому приведение `Count` к `int` безопасно.
- `App.PostProcessAsync`: если в ответе нет ни одной A- или AAAA-записи (например, только CNAME), возвращается
  исходный ответ — раньше клиент получал `NOERROR` с пустым ANSWER.

## [4.2.8] - 2026-11-25

### Changed

- Зависимости хоста подняты до Technitium DNS Server 15.6.2: `dnsServerTag` = `v15.6.2`,
  `technitiumLibraryTag` = `dns-server-v15.6.2`. Собранные ссылки: `DnsServerCore.ApplicationCommon` 10.2,
  `TechnitiumLibrary` 7.2, `TechnitiumLibrary.Net` 15.2.1.
- Код приложения под новую версию не менялся: интерфейсы `IDnsApplication` и `IDnsPostProcessor` между 15.2.0 и
  15.6.2 идентичны, новые члены появились только у `IDnsServer` (`DirectQueryAsync` с `IPEndPoint`,
  `IsLocallyServedZone`, `WriteLog(message, ex)`), а её приложение только использует. Предупреждения `CS8625` на
  передачу `null` в `GetPropertyValue` исчезли, осталось одно `CS8602` в `App.cs`.

## [4.2.7] - 2026-11-25

### Added

- Отдельный репозиторий с собственной git-историей: 17 коммитов приложения импортированы из `Apps/FakeIpRouting`
  форка Technitium DNS Server (авторы, даты и сообщения сохранены).
- `build/get-libs.ps1` — скачивание и сборка compile-time сборок хоста (`DnsServerCore.ApplicationCommon`,
  `TechnitiumLibrary`, `TechnitiumLibrary.Net`) по тегам из `versions.json`; результат в `libs/`.
- `build/package.ps1` — `dotnet publish` + плоский архив `dist/FakeIpDnsApp-<version>.zip` для установки в
  `Settings → Apps`; сборки хоста и `.pdb` в архив не попадают.
- `Directory.Build.props` (`net10.0`, C# 14, `Nullable`, плоский путь вывода), `versions.json`, `FakeIpDnsApp.sln`,
  `README.md`, `LICENSE` (GPL-3.0-only), этот файл.

### Changed

- Проект переименован в `FakeIpDnsApp`: пространства имён `FakeIpRouting*` → `FakeIpDnsApp*`, сборка
  `FakeIpDnsApp.dll`, класс приложения `App` (как у официальных DNS App), корневое пространство имён в `.csproj`.
- Ссылки на хостовые сборки вместо `ProjectReference`: `<Reference>` + `HintPath` в `libs/` и `Private=false`.
  Решение больше не нужно, исходники Technitium не тянутся.
- `Grpc.Tools` `2.82.0-pre1` → `2.80.0` (стабильная версия, та же линия, что у `Grpc.Net.Client 2.80.0`).
- Поддержка только `net10.0`: старые целевые платформы DNS Server не обслуживаются.
- Пиннинг зависимостей в `versions.json` — полные имена тегов upstream-репозиториев: `dnsServerTag` = `v15.2.0`,
  `technitiumLibraryTag` = `dns-server-v15.2.0` (префикс `dns-server-` теперь часть имени тега, а не отдельное поле:
  у TechnitiumLibrary своей нумерации нет, его теги названы по релизу DNS Server). Добавлены `-ReleaseVersion`
  (сдвигает номер версии внутри обоих тегов), `-DnsServerTag`, `-LibraryTag` и `-DryRun`, проверка имени тега по
  маске и проверка существования тега в репозитории до начала клонирования.

### Fixed

- `get-libs.ps1` на уже клонированном репозитории не переключал версию: существующая копия в `.deps/` теперь
  добирает нужный тег и переключается на него, причём по явному `refs/tags/<тег>` — имя тега двусмысленно с
  локальной веткой, которую создаёт `git clone --branch <тег>`.
- Корневой параметр `disabled` в `dnsApp.config` не применялся: код читал ключ `disable` и всегда получал `false`.
  Теперь читается `disabled`, приложение действительно можно выключить конфигурацией.

### Removed

- Пустой `README.md` внутри папки приложения (описание переехало в корень репозитория).

## [4.2.6] и раньше

Разработка в папке `Apps/FakeIpRouting` форка Technitium DNS Server: диапазоны CIDR и диапазоны-диапазоны,
несколько диапазонов с собственными лимитами адресов на домен, gRPC-агент маппинга, `nft`-таблицы и maps,
аллокация адресов с освобождением по TTL, `ignoreCase`, `maxTtl`, отключение кэширования ответа.
Полная история — в `git log` (коммиты сохранены при импорте).
