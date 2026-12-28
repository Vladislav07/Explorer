# Report G2.1 — точечное усиление Core policy (Report_G-2.1 - Core policy hardening)

**Дата:** 28.12.2026.
**Ветка:** `main`.
**Локальный HEAD на старте и на завершение:** `8ec98b14a64773e1929726ee51622377d9642979` (коммиты не делались).

## 1. Какие замечания устранены

Выполнены три точечных замечания задания G-2.1 без расширения объёма Foundation V1:

1. **Замечание №1 — закрытый production allowlist (устранено):** убрана возможность через публичный API создать `PilCommandClassifier` с произвольной таблицей команд или передать альтернативный классификатор в `PilPermissionPolicy`. Production-классификатор и публичная политика жёстко используют только две утверждённые диагностические команды адаптера. Тестирование пустого справочника и тестового класса `Mutating` сохранено через `internal`-точки без `InternalsVisibleTo`.
2. **Замечание №2 — проверка `AdapterId` (устранено):** в `PilPermissionPolicy.Evaluate` до проверки статуса `Active` добавлена проверка `string.IsNullOrWhiteSpace(adapterRecord.AdapterId)` — запись с `AdapterId = null`, `""` или только пробелами отклоняется (`Deny`) с отдельным кодом причины `AdapterIdInvalid`. Никаких дополнительных форматных ограничений (GUID и т.п.) и изменений структуры `PilAdapterRecord` не введено.
3. **Замечание №3 — граница транспортной и Adapter-диагностики (уточнено в Core и задокументировано с сохранением ограничений этапа):** обе команды `Diagnostic.Ping` и `Diagnostic.GetCadStatus` в G-2/G-2.1 остаются **командами CAD-адаптера** в закрытом allowlist и проходят полную авторизацию политики (регистрация, непустой `AdapterId`, `Active`, `Ready`, scope, правила Allow/Deny) — никакого выноса `Diagnostic.Ping` в отдельный обход авторизации не сделано. Диагностика транспорта Host/IPC (состояние процесса/сервисов Host, IPC-соединения, физического плеча pipe и версий компонентов по OQ-V1-05) отделена как внесессионный/внеадаптерный уровень транспорта и **не входит** ни в allowlist команд адаптера, ни в метод авторизации команд адаптера. Новые транспортные команды в production-allowlist не добавлены; `Contracts`, `IPC` и `ApplicationHost` не изменялись.

**Сохранены без изменений:** `Default Deny`, `Deny Overrides` (включая трактовку не-`Allow` эффекта применимого правила как Deny), безусловный запрет всех `Mutating` команд, проверки scope, `Session == Ready`, правила терминальности состояний операций, независимость Core от `Contracts`/`ApplicationHost`/`UI`/SQLite/COM.

**Предварительная проверка (§2):**
- Прочитаны `CLAUDE.md` и инструкции (локальная работа, без GitHub/`fetch`/`pull`/`push`, без коммитов и `git add`, без обращения к БД пользователя/CM/SOLIDWORKS/COM).
- Ветка на старте `main`, `HEAD = 8ec98b14a64773e1929726ee51622377d9642979`.
- `git status --short --untracked-files=all` на старте был **пустым** — предыдущие изменения G-2 уже закоммичены пользователем. Незакоммиченных пользовательских изменений на старте не было.
- Повторно изучены все 5 исходников G-2 в `src/SolidPilot.Core/Integration/`, тесты групп 11–13 в runner, отчёт `Report_G-2 - Core policy.md` и план `_V1.md`: раздел C.7 (строки 402–424), OQ-V1-05 (строки 54, 1207–1211, 1328) и F.5.4 (строки 771–775). Конфликтов с планом нет.

## 2. Какие изменения внесены в исходники

### `src/SolidPilot.Core/Integration/PilCommandClassifier.cs`
- Конструктор `public PilCommandClassifier()` оставлен единственным **публичным** конструктором и создаёт фиксированный справочник production: `Diagnostic.Ping` → `"Read-only"` и `Diagnostic.GetCadStatus` → `"Read-only"`.
- Конструктор с таблицей `PilCommandClassifier(IDictionary<string, string> commandTable)` переведён из `public` в **`private`** (с теми же проверками значений классов, проверкой непустых ключей и защитной копией в `Dictionary` с `StringComparer.Ordinal`).
- Добавлена единственная контролируемая точка для тестовых сценариев: **`internal static PilCommandClassifier CreateTestInstance(IDictionary<string, string> commandTable)`**, вызывающая `private`-конструктор.
- `Classify(string commandName)` не менялся (строгое `Ordinal` сравнение, без `Trim` и смены регистра, неизвестное → `Unknown`). Класс остаётся `sealed`, метод `Classify` — невиртуальным. XML-комментарии уточнены: классифицируются только команды CAD-адаптера.

### `src/SolidPilot.Core/Integration/PilPermissionPolicy.cs`
- В `PilPermissionReasonCodes` добавлена одна константа: `public const string AdapterIdInvalid = "AdapterIdInvalid";`.
- Конструктор `PilPermissionPolicy(PilCommandClassifier classifier)` переведён из `public` в **`internal`** (с тем же `null`-отклонением и `private readonly` полем `_classifier`). Публичным остался только `public PilPermissionPolicy()`, который создаёт `new PilCommandClassifier()` (закрытый production-классификатор).
- В `Evaluate(...)` сразу после проверки `adapterRecord == null` (`AdapterNotRegistered`) и **до** проверки статуса добавлено:
  ```csharp
  if (string.IsNullOrWhiteSpace(adapterRecord.AdapterId))
  {
      return Deny(PilPermissionReasonCodes.AdapterIdInvalid, classification);
  }
  ```
  Далее без изменений идут точное (`Ordinal`) сравнение `Status` с `"Revoked"` и `"Active"`, проверка `sessionState == "Ready"`, проверка scope (`"session"` / `"active-document"`) и правил (`Deny Overrides` → `Allow` → `Default Deny`). Порядок проверок команд классификатора (`Mutating` → `MutatingCommandDenied`, иное не-`Read-only` → `UnknownCommand`) также не менялся.
- Обновлены XML-комментарии класса и метода `Evaluate` с явным описанием разграничения диагностики Adapter и транспортной диагностики Host/IPC.

### Не менялись в Core
`PilIntegrationModels.cs`, `PilSessionOperationRules.cs`, `IAdapterRegistryRepository.cs` и `SolidPilot.Core.csproj` — ни строки (хэши зафиксированы). Модели, поля моделей, терминальные правила и интерфейс репозитория не тронуты.

## 3. Как закрыта возможность подмены production allowlist

Схема защиты строится на стандартных механизмах видимости C# без `InternalsVisibleTo` и без новых проектов/пакетов:

- **Нет публичного входа с произвольной таблицей:** публичный `Activator.CreateInstance` с `Dictionary` не находит подходящего конструктора и выбрасывает `MissingMethodException` (проверено тестом). Других публичных конструкторов у `PilCommandClassifier` нет.
- **Нет публичных методов добавления/замены команд:** проверено тестом, что среди публичных методов классификатора нет `Add*`/`Register*`/`Set*`; внутренняя `Dictionary` — `private readonly` и заполняется защитной копией.
- **Нельзя подменить классификацию наследованием:** `PilCommandClassifier` объявлен `sealed`, метод `Classify` не является `virtual`. Наследник с переопределённой `Classify` невозможен в принципе.
- **Нет публичной передачи альтернативного классификатора в политику:** у `PilPermissionPolicy` единственный публичный конструктор — без параметров (`GetConstructors()` рефлексией содержит только его). Поле `_classifier` — `private readonly` (`IsPrivate` и `IsInitOnly` подтверждены тестом).
- **Тестовые сценарии без ослабления публичной поверхности:** внутренние `internal static CreateTestInstance` и `internal PilPermissionPolicy(PilCommandClassifier)` доступны только из сборки `SolidPilot.Core` (для кода). Внешний тестовый runner (`Pil.G1.Contracts.Tests.exe`) вызывает их через `System.Reflection` (`BindingFlags.NonPublic`), поэтому:
  - `InternalsVisibleTo` **не потребовался** и не добавлялся;
  - новых публичных точек расширения в production DLL **не появилось** (доступность `internal` не считается публичным контрактом сборки);
  - в отчёте честно отмечено: код, работающий с рефлексией внутри того же процесса (как любой тестовый runner), физически может вызвать `internal`-методы — но обычный production-код, собираемый по ссылкам и компилятором C#, этого сделать не может, а публичный API полностью закрыт.

## 4. Как реализована проверка AdapterId

- Проверяется сразу после `adapterRecord != null`, до любых проверок статуса, сессии, scope и правил.
- Условие отказа: `string.IsNullOrWhiteSpace(adapterRecord.AdapterId)` — покрывает `null`, `""`, строки только из пробелов/табуляции/переносов (`"   "`, `"\t\r\n"`).
- При отказе возвращается `PilPermissionDecision { Allowed = false, Effect = "Deny", ReasonCode = "AdapterIdInvalid", Classification = ... }`.
- Никакой нормализации строки (`Trim`, смена регистра) не делается и никаких форматных требований (например, GUID) не вводится: проверено тестом, что непустая не-GUID строка `"package-adapter-id-without-guid"` проходит проверку `AdapterId` и далее получает обычное решение политики (`Allow` при выполнении всех остальных условий, `SessionNotReady` при неготовой сессии).
- `Status` сравнивается по-прежнему строго `StringComparison.Ordinal` с `"Active"` / `"Revoked"`. Структура `PilAdapterRecord` (ровно 5 полей) не менялась — подтверждено прошедшим тестом рефлексии из группы 13.

## 5. Как разграничена транспортная и Adapter-диагностика

Изучены план (C.7 строки 416–423 и F.5.4 строки 771–775 с решением `OQ-V1-05`) и фактическая структура каналов SolidPilot.

**Разграничение A и B:**

| Аспект | A. Транспортная диагностика Host/IPC | B. Диагностика CAD-адаптера (G-2 / G-2.1) |
|---|---|---|
| Что проверяет | Работоспособность процесса/сервисов Host, IPC-соединения с Host, факта физического плеча pipe и версий протокола/сборок компонентов (`OQ-V1-05`, план стр. 773). Не выполняет обращений к CAD-адаптеру или модели. | Выполнение диагностических запросов в контексте зарегистрированного CAD-адаптера: в G-2 allowlist это `"Diagnostic.Ping"` и `"Diagnostic.GetCadStatus"`. |
| Зависимость от `PilAdapters` / `Active` / `AdapterId` | Не зависит — по решению `OQ-V1-05` выполняется без обращения к SQLite и без проверки доверия адаптера (план стр. 773: «Эта диагностика выполняется без обращения к SQLite и без проверки доверия адаптера»). | Строго зависит: требуется непустой `AdapterId`, `Status == Active`, `sessionState == Ready`. |
| Место в коде на G-2.1 | Уровень транспорта/сеанса (существующие обработчики Host по UI pipe `PingRequest` и диагностика состояния канала в будущих этапах G-4/G-5) — **вне** `PilCommandClassifier` и **вне** `PilPermissionPolicy`. В Core не вводится новых строк-команд транспорта и не создаётся метода-обхода. | Полностью внутри закрытого production-allowlist `PilCommandClassifier` и полной проверки `PilPermissionPolicy.Evaluate` (включая правила и scope). |
| Поведение при недоступной SQLite / поддельных флагах | Доступность и маршрутизация ответа о состоянии самого Host решаются будущим слоем Host/транспорта по отдельному каналу/сообщению, не выдающему себя за команду адаптера. | При невозможности проверить доверие (`adapterRecord == null`, нет `AdapterId`, `Revoked`, не `Ready`) — всегда `Deny`, **даже если в `extraProperties` переданы** `TransportDiagnostic = true`, `SqliteAvailable = false`, `BypassAdapterRegistration = true`. Проверено тестами для обеих команд. |

**Что явно НЕ сделано (по запретам задания §5):**
- `Diagnostic.Ping` **не** переносился в обход политики — ни отдельным методом `Allow` без проверок, ни особыми флагами в `extraProperties`, ни снятием `IsRequired`. Для `Diagnostic.Ping` все требования `Active`/`AdapterId`/`Ready`/scope/правил сохранены и проверены тестами.
- Новые транспортные команды (`Diagnostic.GetHostStatus`, `HostHealth`, `Ping` и др.) в production-allowlist **не** добавлялись — проверено тестом, что они классифицируются как `Unknown`.

**Ограничение текущей архитектуры и предложение для следующего этапа (см. п. 6 и 10):** план в пояснении C.7 (строка 423) в скобках упоминает «транспортный `Diagnostic.Ping`» как пример диагностики, а таблица C.7 и задание G-2.1 закрепляют `"Diagnostic.Ping"` за командами адаптера. Без изменения `Contracts` (введения отдельного транспортного типа сообщения или явного параметра цели проверки в Host-координаторе) и без изменения `ApplicationHost` нельзя на транспорте однозначно отличить «транспортный пинг Host/плеча» от «адаптерного `Diagnostic.Ping`» по одной только строке команды. Поэтому, согласно §5 задания, `Contracts`/`IPC`/`ApplicationHost` не менялись, а на следующем этапе предлагается:
- закрепить для диагностики A (Host/IPC) отдельный транспортный путь, не использующий адаптерную команду `"Diagnostic.Ping"`: например, для канала UI↔Host использовать уже существующий `PingRequest`/статус Host (вне `Contracts` PIL менять ничего не нужно), а для плеча Host↔Bridge в G-4/G-5 определить отдельный служебный тип состояния/проверки плеча на уровне сессии/транспорта (или явный контекст цели в координаторе сессии, не являющийся клиентским флагом `IsMutating`/обходом);
- в координаторе `Host` при недоступной SQLite (ошибка чтения `IAdapterRegistryRepository`) **никогда** не передавать в `PilPermissionPolicy` «прежний in-memory» `adapterRecord` как подтверждённый и не подставлять `sessionState = Ready` в обход БД — при недоступности репозитория доверие адаптера считается неподтверждённым (`Deny` по `OQ-V1-05`).

## 6. Какие ограничения оставлены до следующих этапов

- **Выбор канала/сообщения для транспортной диагностики A (Host/IPC) на плече PIL** оставлен до проектирования G-4/G-5 — сейчас менять `Contracts`/`IPC`/`ApplicationHost` было запрещено заданием. Предложение по разделению приведено в разделе 5 выше.
- **Привязка к реальному репозиторию (`IAdapterRegistryRepository` + SQLite `PilAdapters`)** и обработка недоступности SQLite в боевом потоке — этап G-3 (хранение) и G-4 (сессии Host). В G-2.1 политика получает `PilAdapterRecord` и `sessionState` параметрами и гарантирует Deny при их отсутствии/неполноте, но сама не ходит в хранилище и не отслеживает факт падения SQLite во время уже открытой сессии (`Revoked` проверяется по переданной записи — периодическое перечитывание из БД перед командой должен выполнять вызывающий Host, как требует план стр. 623).
- **`AC-01` персистентный учёт операций и реконсиляция** по-прежнему требуются до первой изменяющей CAD-команды (`OQ-V1-02` не изменялся). Все изменяющие команды в G-2.1 запрещены.
- **Обязательность `AdapterId` в `PilAuthResultPayload` при `Success = true`** (из G-1 §5), **параметры handshake/nonce/proof после выбора S1/S2** и предварительный **`DefaultCommandTimeoutSeconds = 30`** остаются отдельными вопросами последующих этапов, внешние для G-2.1 и здесь не менялись.

## 7. Результаты сборки и тестирования

### Сборка (выполнялась фактически, команды по `.csproj`)
1. `dotnet build src/SolidPilot.Core/SolidPilot.Core.csproj -c Release --ignore-failed-sources --disable-build-servers`
   - **Exit code = 0. Предупреждений: 0. Ошибок: 0.** Прошла с первой попытки.
2. `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers`
   - **Exit code = 0. Предупреждений: 0. Ошибок: 0.** Прошла с первой попытки (runner `.csproj` не менялся — ссылка на `Core.csproj` уже была добавлена на G-2).

### Тесты (полный прогон G-1 + G-2 + G-2.1)
Команда: `./integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe`
Все тесты выполняются только в памяти процесса. База `%LOCALAPPDATA%\SolidPilot\solidpilot.db`, файлы пользователя, SOLIDWORKS, COM, Bridge, AddIn, сеть и Named Pipes не использовались и не запускались. Промежуточных падений тестов в этой задаче не было (первый же прогон успешен).

**Фактический итог: Passed = 2051, Failed = 0, Total = 2051, Skipped = 0. Exit code = 0.**

| Группа | Passed | Failed | Комментарий |
|---|---|---|---|
| 1–8 (G-1 базовые) | 881 | 0 | Без изменений, регрессий нет |
| 9. Обязательные поля, GUID, `Capabilities` | 667 | 0 | Без изменений |
| 10. Необязательность nonce/proof на G-1 | 76 | 0 | Без изменений |
| **Подытог групп 1–10 (G-1 регрессия)** | **1674** | **0** | 100% зелёные |
| 11. G-2 классификатор | 37 | 0 | Тесты `Mutating` и пустой таблицы сохранены (переведены на `internal` тестовую фабрику через рефлексию) |
| 12. G-2 политика разрешений | **87** | **0** | Все прежние сценарии Deny/Allow прошли; рефлексионный тест сигнатур перебрал меньше параметров конструкторов — см. пояснение ниже |
| 13. G-2 состояния операций, модели, архитектура | 191 | 0 | Все сценарии терминальных состояний и проверка `Core.dll` ссылок прошли без изменений поведения |
| **Подытог групп 11–13 (G-2 регрессия)** | **315** | **0** | **0 регрессионных падений** |
| 14. **G-2.1 новые проверки усиления** | **62** | **0** | Закрытие публичного расширения allowlist, `AdapterId`, разграничение диагностики |
| **ОБЩИЙ ИТОГ** | **2051** | **0** | **Skipped = 0 (механизма пропуска в runner нет)** |

*(Прозрачное пояснение изменения счётчика группы 12: ранее она давала 95 проверок. Тест публичных сигнатур в группе 12 циклом проходил по параметрам **всех** публичных конструкторов и выполнял 4 проверки на каждый параметр. Два конструктора с параметром `PilCommandClassifier` (у политики и у классификатора) перестали быть публичными — цикл стал обходить на 2 параметра меньше, отсюда ровно `2 × 4 = 8` меньше проверок параметров: 95 − 8 = 87. Сами проверки запрета `bool`/`isMutating` для всех оставшихся публичных сигнатур выполняются полностью, а отсутствие этих конструкторов в public API дополнительно и прямо проверяется в новой группе 14. Итого: 1997 − 8 + 62 = **2051**.)*

### Состав новых тестов группы 14 (62 проверки)
1. **Публичный API закрыт:** у `PilCommandClassifier` и `PilPermissionPolicy` ровно 1 публичный конструктор и он без параметров; оба класса `sealed`; `Classify` невиртуальный; поле `_classifier` приватное и `readonly`; `Activator.CreateInstance` с произвольным `Dictionary` падает с `MissingMethodException`; публичных методов `Add*`/`Register*`/`Set*` нет.
2. **Production allowlist точен и неизменяем:** 2 разрешённые команды → `Read-only`, 15 других имён (включая выдуманные транспортные имена и тестовые `Mutating` имена) → `Unknown`; изменение внешнего `Dictionary` и попытки подмены не влияют на `new PilCommandClassifier()` (и изоляция защитной копии тестового экземпляра).
3. **Нельзя внедрить альтернативный классификатор в production-политику; тестовые сценарии работают:** публичная `PilPermissionPolicy` отклоняет тестовую `Read-only` команду из внутренней таблицы (`Unknown`); внутренний конструктор через рефлексию подтверждает `Mutating → Deny` с `Allow`-правилом и `IsMutating=false` в `extraProperties`; сценарий пустого справочника через внутреннюю фабрику подтверждает `Unknown` и `Deny` политики.
4. **`AdapterId`:** `null`, `""`, `"   "`, `"\t\r\n"` при `Status = Active` → `Deny` с кодом `AdapterIdInvalid`; непустой не-GUID `AdapterId` проходит проверку идентификатора (даёт `Allow` при валидных условиях и `SessionNotReady` при неготовой сессии); `Revoked` даёт `Deny` независимо от прав и `AdapterId`.
5. **Транспортная диагностика не смешана с Adapter:** для обеих команд (`Diagnostic.Ping` и `Diagnostic.GetCadStatus`) при передаче в `extraProperties` флагов `TransportDiagnostic = true`, `HostIpcDiagnostic = true`, `SqliteAvailable = false`, `BypassAdapterRegistration = true` и др. по-прежнему возвращается `Deny` при отсутствии `adapterRecord`, пустом `AdapterId`, статусе `Revoked`, не-`Ready` сессии и неверном scope; при корректных `Active`/`Ready`/scope/правиле возвращается `Allow`.

## 8. Изменённые файлы

Изменены **ровно 3 существующих tracked-файла** (`git diff --name-only`):
1. `src/SolidPilot.Core/Integration/PilCommandClassifier.cs` — приватный конструктор таблицы + `internal` фабрика `CreateTestInstance`, публичный только безпараметровый конструктор production-allowlist.
2. `src/SolidPilot.Core/Integration/PilPermissionPolicy.cs` — `internal` конструктор с классификатором (публичным оставлен только безпараметровый), код причины `AdapterIdInvalid` и проверка `IsNullOrWhiteSpace(AdapterId)`, уточнённые XML-комментарии домена диагностики.
3. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` — три прежних места создания тестового классификатора/политики с таблицей переведены на вспомогательные методы через рефлексию (без `InternalsVisibleTo`), добавлена группа 14.

Создан новый файл отчёта:
4. `Report_G-2.1 - Core policy hardening.md`.

**Не менялись:**
- runner `.csproj` — потребности в правке не было (ссылка на `SolidPilot.Core.csproj` уже есть с G-2);
- `src/SolidPilot.Core/Integration/PilIntegrationModels.cs` (SHA-256 `9b4464f8ea55011bd5b49df2014bbc7774241a4c4e6fb23deac2d41d36f1dd10`), `PilSessionOperationRules.cs` (`c527e1080e5309e9a2c47bd3ad09908143d7968d5109ef3fc8b033e8d80096f3`), `IAdapterRegistryRepository.cs` (`42fbef9829fe4045ce14d76d884297542503d1e29e39574ac99d2291523a717b`);
- `SolidPilot.Core.csproj` (SHA-256 `9f9f294b3169d61c9c135ed1802f9af8947a28d4fb41ea6eea3c8f4241c80838`), `SolidPilot.sln` (`d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4`), все `.csproj` `Contracts`/`ApplicationHost`/`UI`;
- `SolidPilot.Contracts` (все файлы — `git diff` пуст), `SolidPilot.ApplicationHost`, `SolidPilot.UI`, `CLAUDE.md` (`e202079c…`), управляющий план `_V1.md` (`ff8d0d69…`) и архитектурные документы.

**Проверка архитектурных границ после правок:**
- `src/SolidPilot.Core/obj/project.assets.json` перепроверен после сборки: `libraries` по-прежнему **пуст (`[]`)**, `dependencies` для `net10.0` **пуст (`{}`)** — ни новых NuGet-пакетов, ни проектных ссылок у `Core` нет.
- В `PilCommandClassifier.cs` и `PilPermissionPolicy.cs` `using` только `System` и `System.Collections.Generic`. Ссылки на `Contracts`, `ApplicationHost`, `UI`, SQLite, `SolidWorks.Interop` отсутствуют (также подтверждено тестом `GetReferencedAssemblies()` собранной `Core.dll` в группе 13).
- `InternalsVisibleTo` не добавлялся ни в `.csproj`, ни в `.cs` файлы.

## 9. Итоговый `git status`

- Ветка `main`, `HEAD = 8ec98b14a64773e1929726ee51622377d9642979` (не менялся — коммитов не создавалось).
- `git diff --cached` пуст (индекс не трогался). `git diff` относится ровно к трём файлам, перечисленным в п. 8.
- Untracked-файлы после записи этого отчёта — только `Report_G-2.1 - Core policy hardening.md` (папка `src/SolidPilot.Core/Integration/` и прошлый отчёт G-2 уже закоммичены пользователем в `HEAD` и не показываются как untracked).

Фактический вывод `git status --short --untracked-files=all` после записи отчёта:

```text
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs
 M src/SolidPilot.Core/Integration/PilCommandClassifier.cs
 M src/SolidPilot.Core/Integration/PilPermissionPolicy.cs
?? "Report_G-2.1 - Core policy hardening.md"
```

## 10. Оставшиеся вопросы, требующие отдельного решения

1. **Протокольный носитель транспортной диагностики A (Host/IPC) на плече PIL при недоступной SQLite:** решить на этапе G-4/G-5 до реализации сессии — оставить проверку Host/IPC только на существующем UI IPC (`PingRequest`) или ввести отдельный служебный транспортный `MessageType`/фрейм состояния плеча на уровне сессии (с соответствующим отдельным разрешением на правку `Contracts` и таблиц направлений). Сейчас намеренно ничего не введено, чтобы не смешивать транспорт с командой `Diagnostic.Ping` адаптера.
2. **Инвалидация доверия при падении/перепроверке SQLite во время открытой сессии:** как Host-координатор при каждой команде проверяет `Active`/`Revoked` по свежей записи репозитория и как реагирует на ошибку чтения БД посреди сессии (перевод в `Disconnected`/`Suspended` по F.5.4 и E.1) — реализуется на G-3/G-4. На уровне чистой политики G-2.1 передано корректное поведение `Deny` для любой неподтверждённой записи.
3. **Видимость `internal` тестовых точек для будущих тестов внутри Solution (если появятся):** сейчас внешний runner вызывает их через рефлексию без `InternalsVisibleTo`. Если в будущем пользователь решит вести модульные тесты Core из дружественного тестового проекта, вопрос `InternalsVisibleTo` можно будет пересмотреть отдельно — для текущего runner необходимости нет.

**Остановка:** задача G-2.1 завершена, остановлено. G-3, SQLite-репозитории, изменения `Contracts`/`ApplicationHost`/`UI`, Bridge/AddIn/SOLIDWORKS, Pairing, реальные CAD-операции и коммиты **не выполняются**. Ожидаю отдельного решения пользователя о приёмке G-2 / G-2.1.
