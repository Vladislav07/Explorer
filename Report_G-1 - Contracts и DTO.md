# Отчёт по подэтапу G-1 — Contracts и DTO (с устранением замечаний приёмки)

**Дата последнего обновления:** 28.12.2026.
**Назначение документа:** отчёт по реализации G-1 и последующей точечной корректировке по замечаниям пользователя. Сохранены полезные сведения исходного отчёта G-1 и добавлены результаты устранения замечаний.

## 0. Примечание об имени файла отчёта (NTFS)
В исходном задании G-1 было указано имя `Report_G-1: Contracts и DTO.md`. Символ `:` недопустим в обычном имени файла Windows NTFS: запись по такому пути создаёт скрытый Alternate Data Stream `Report_G-1`, а не обычный видимый для Git файл. Поэтому отчёт изначально был сохранён как **`Report_G-1 - Contracts и DTO.md`** и в этой задаче **обновлён именно этот существующий файл** (в задании на корректировку явно разрешено обновить уже существующий отчёт с этим именем). Скрытых ADS-файлов не создаётся.

## 1. Предварительная проверка перед корректировкой (§2 задания)
- **Корень репозитория:** `C:/Users/v.belov/source_work/SwPilot/work` (`git rev-parse --show-toplevel`), репозиторий локальный (`Explorer` — локальное имя/remote имя проекта не запрашивалось и не проверялось на remote, работа только с локальной копией).
- **Ветка:** `main` (целевая ветка `main` совпадает).
- **Локальный `HEAD` на старте:** `b1a52f9900d0ccde8b834ee573150d95ff7e48f7` (коммит пользователя `b1a52f9 G-1`).
- **`CLAUDE.md` и инструкции:** прочитаны `work\CLAUDE.md` (в родительских папках выше `work` нет `CLAUDE.md`) и глобальные инструкции. Файл `CLAUDE.md` не менялся (SHA-256 `e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef` до и после). Раздел 5 `CLAUDE.md` относит SOLIDWORKS API/CAD за пределы v0.1 «unless separately authorized» — пользователь дал прямое разрешение на G-1…G-3, а текущие правки строго внутри чистых DTO и JSON-кодека без COM, SOLIDWORKS API и исполнения команд.
- **`git status` и предсуществовавшие изменения на старте:** рабочее дерево было **полностью чистым** — **0 изменённых файлов и 0 untracked-файлов** (пользователь закоммитил предыдущий результат G-1 в `b1a52f9`). Поэтому все прежние G-1 файлы (`PilProtocol.cs`, `PilPayloads.cs`, `PilMessageCodec.cs`, `Program.cs` runner, `Report_G-1 - Contracts и DTO.md`) на момент старта являются **tracked** и теперь видны в `git diff` как изменённые (`M`) там, где разрешено править.
- **Изучены:** разделы C (C.1–C.7, особенно C.2 и таблица C.3) и G-1 плана `Этап 0. Подготовка Integration Foundation_V1.md`, все 4 указанных объекта кода (`PilProtocol.cs`, `PilPayloads.cs`, `PilMessageCodec.cs` и папка runner).
- **Неожиданных изменений в репозитории или конфликтов с инструкциями на старте не обнаружено.** GitHub, `fetch`, `pull`, `push` и remote Git не использовались.

## 2. Какие замечания устранены (4 пункта §1 задания)

1. **Проверка обязательных полей DTO при получении сообщений (замечание 1) — устранено.**
   - В `PilPayloads.cs` всем полям из колонки «Обязательные поля» таблицы C.3 добавлен атрибут `[DataMember(Order = ..., IsRequired = true)]` (без `EmitDefaultValue = false` у обязательных полей — поэтому значения `false` и `0` по-прежнему явно пишутся в JSON). Это заставляет `DataContractJsonSerializer` отвергать отсутствие любого обязательного ключа в JSON ещё на этапе чтения — включая `bool` и `int` поля (`Success = false`, `IncludeActiveDocument = false`, `Accepted = false`, `ModelStateUnknown = false`, `ContractVersion = 0`), отсутствие которых в объекте после десериализации невозможно отличить от явно переданного `false`/`0`.
   - Дополнительно в `PilMessageCodec.GetPayload` добавлена **явная проверка уже десериализованного результата** (`ValidatePayloadSemantics`), которая проверяет обязательные строки на непустоту и GUID-поля на канонический формат (см. ниже). `IsRequired` проверяет только факт наличия ключа, но пропускает JSON `null` и `""` для строк — именно это и закрывает пост-проверка результата десериализации.
   - Ошибки отсутствия поля, `null`/`""`/пробельного значения или неверного формата идентификатора при получении всегда возвращаются как `IpcProtocolException` с кодом `PilErrorCodes.InvalidPayload` (никаких «успешных» приёмов с заполненными default значениями).
2. **Проверка формата идентификаторов по C.2 (замечание 2) — устранено.**
   - Реализована проверка через `Guid.TryParse` **плюс** сравнение исходной строки с каноническим представлением `parsed.ToString("D")` в `StringComparison.Ordinal` (`value == parsed.ToString("D")`). Принимается только непустая строка в точном каноническом lowercase hyphenated формате `'D'` (`xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx` из 36 символов в нижнем регистре).
   - Отклоняются `null`, `""`, пробелы/строки с краями, не-GUID строки, GUID в верхнем регистре, формат без дефисов `N` (32 hex), формат в фигурных скобках `B`, формат в круглых скобках `P` и строки с лидирующими/хвостовыми пробелами.
   - Проверка **не распространяется** на не-GUID поля (ниже явный список). Новые форматы идентификаторов не вводились. Криптография, HMAC, секреты, реальный Pairing и handshake не реализовывались.
3. **Уточнение поведения необязательного поля `Capabilities` (замечание 3) — устранено с явным разъяснением владельца поля.**
   - **Уточнение по расхождению имени класса в тексте замечания (§5 задания):** в замечании было написано `PilHelloPayload.Capabilities`. По плану **C.3** и по исходной реализации `PilPayloads.cs` поле `Capabilities` находится в **`AdapterRegistrationPayload`**, а в `PilHelloPayload` этого поля **нет** (состав `PilHelloPayload` в C.3: `AdapterKind`, `AdapterInstanceId`, `ClientNonce` + опциональные `AdapterId`, `BridgeInstanceId`, `ClientVersion`).
   - Переносить или добавлять `Capabilities` в `PilHelloPayload` **нельзя**: это нарушило бы контракт таблицы C.3 и прямой запрет §3 задания «Не меняй состав DTO без необходимости». Поэтому выбранное пользователем предпочтительное поведение применено **к реальному полю `AdapterRegistrationPayload.Capabilities`**, существующему в C.3. Это поведение не конфликтует с C.3: для `Capabilities` в C.3 указано «`List<string>`, опционально» — и отсутствие значения теперь действительно остаётся отсутствующим (`null`), а не превращается в пустой список.
   - Что изменено: в `AdapterRegistrationPayload.Capabilities` **убрана автоматическая инициализация `= new List<string>()`**. Поле остаётся опциональным (`[DataMember(Order = 6, EmitDefaultValue = false)]`, `IsRequired` не выставляется). Теперь: новый объект имеет `Capabilities == null`; при отсутствии в JSON после десериализации остаётся `Capabilities == null`; при сериализации `null` ключ `"Capabilities"` опускается; явный `null` в JSON десериализуется в `null`; явный массив `[]` — в пустой список (`Count == 0`); непустой список — в тот же список без изменения порядка элементов. Новая семантика сверх этого не вводилась, поле обязательным не сделано. Состав DTO не менялся (проверено тестом: `PilHelloPayload.GetProperty("Capabilities") == null`, `AdapterRegistrationPayload.GetProperty("Capabilities") != null`).
4. **`DefaultCommandTimeoutSeconds = 30` (замечание 4) — сохранено без изменения.**
   - Файл `src/SolidPilot.Contracts/Pil/PilProtocol.cs` **вообще не редактировался** (проверено побайтовым SHA-256 до и после — совпадает). Константа имеет прежнее значение `30` и прежний комментарий о том, что это предлагаемое значение из C.3.
   - **Отдельное указание: `DefaultCommandTimeoutSeconds = 30` остаётся ПРЕДВАРИТЕЛЬНЫМ значением и не считается окончательно согласованным параметром. Оно требует отдельного подтверждения пользователя.** Менять его без отдельного решения нельзя.

## 3. Обязательные и необязательные поля DTO (что именно проверяется при `GetPayload`)

Состав полей и их типы/Order не менялись. Изменена только атрибутная пометка `IsRequired = true` у обязательных полей и инициализация `Capabilities`. Ниже точная карта проверок.

| DTO (`MessageType`) | Обязательные строки (не `null`, не пустые/пробельные) | Обязательные GUID (`Guid.TryParse` + lowercase `"D"`) | Обязательные значения (`bool`/`int`, наличие ключа по `IsRequired`) | Необязательные поля (не обязательны; `null` пропускается) |
|---|---|---|---|---|
| `PilHelloPayload` (`PilHello`) | `AdapterKind`, `ClientNonce` | `AdapterInstanceId` | — | `AdapterId` (GUID если задан), `BridgeInstanceId` (GUID если задан), `ClientVersion` |
| `PilChallengePayload` (`PilChallenge`) | `ServerNonce` | `AdapterInstanceId` | — | `ServerProof` |
| `PilAuthResponsePayload` (`PilAuthResponse`) | `ClientProof` | `AdapterInstanceId` | — | `PairingGrant` |
| `PilAuthResultPayload` (`PilAuthResult`) | `State` | `AdapterInstanceId` | `Success` (`bool`) | `AdapterId` (GUID если задан), `ErrorCode`, `Message` |
| `AdapterRegistrationPayload` (`AdapterRegistration`) | `AdapterKind` | `AdapterId`, `AdapterInstanceId`, `BridgeInstanceId` | `ContractVersion` (`int`) | `Capabilities` (теперь без дефолт-списка), `PackageVersion`, `CadRevision` |
| `AdapterRegistrationResultPayload` (`AdapterRegistrationResult`) | `State` | `AdapterId`, `AdapterInstanceId` | `Accepted` (`bool`) | `HostSessionId` (GUID если задан), `ErrorCode`, `Message` |
| `AdapterConnectionStatePayload` (`AdapterConnectionState`) | `HostLinkState`, `AddInLinkState`, `OverallState`, `TimestampUtc` | `AdapterId`, `AdapterInstanceId` | — | `BridgeInstanceId` (GUID если задан), `SwRevision`, `ErrorCode` |
| `PilPingRequestPayload` (`PilPing`) | `Message` | — | — | `SenderTimestampUtc` |
| `PilPingResponsePayload` (`PilPingResponse`) | `Echo`, `ResponderRole`, `RespondedUtc` | — | — | `SenderTimestampUtc` |
| `PilGetCadStatusRequestPayload` (`PilGetCadStatus`) | — | `OperationId` | `IncludeActiveDocument` (`bool`) | — |
| `PilGetCadStatusResponsePayload` (`PilGetCadStatusResponse`) | `Status`, `CompletedUtc` | `OperationId` | `ModelStateUnknown` (`bool`) | `ErrorCode`, `ErrorMessage`, `SwRevision`, `SwProcessId` (`int?`), `StartupCompleted` (`bool?`), `ActiveDocumentTitle`, `ActiveDocumentKind`, `ActiveDocumentSaveFlag` (`bool?`), `CommandInProgress` (`bool?`), `StartedUtc` |
| `PilCancelOperationPayload` (`PilCancelOperation`) | — | `OperationId` | — | `Reason` |
| `PilLinkEventPayload` (`PilLinkEvent`) | `EventKind`, `WhichLink`, `TimestampUtc` | — | — | `Reason` |
| `PilErrorPayload` (`PilError`) | `ErrorCode`, `Message` | — | — | — |

Итого по 14 DTO: **41 обязательное поле**, из которых **36 строковых** (14 из них — GUID-поля, остальные 22 — обычные обязательные строки) и **5 нестроковых** (`Success`, `ContractVersion`, `Accepted`, `IncludeActiveDocument`, `ModelStateUnknown`). Обязательных GUID-полей ровно **14** (по 1 `AdapterInstanceId` в `PilHello`/`PilChallenge`/`PilAuthResponse`/`PilAuthResult` = 4; 3 GUID в `AdapterRegistration` и 2 в `AdapterRegistrationResult` и 2 в `AdapterConnectionState` = 7; по 1 `OperationId` в `PilGetCadStatusRequest`/`PilGetCadStatusResponse`/`PilCancelOperation` = 3; 4+7+3 = 14). Необязательных GUID-полей ровно **5** (`PilHello.AdapterId`, `PilHello.BridgeInstanceId`, `PilAuthResult.AdapterId`, `AdapterRegistrationResult.HostSessionId`, `AdapterConnectionState.BridgeInstanceId`).

### Какие идентификаторы проверяются как GUID, а какие — нет
- **Проверяются как канонический lowercase GUID** (при обязательности — обязательно, при необязательности — если значение не `null`):
  - `AdapterInstanceId` (везде), `AdapterId` (везде), `BridgeInstanceId` (везде), `HostSessionId` (необязательное в `AdapterRegistrationResult`), `OperationId` (в трёх DTO запроса/ответа статуса и отмены).
  - Основание: C.3 (`string` GUID в ключевых строках) и таблица идентификаторов C.4 (`AdapterId`, `AdapterInstanceId`, `BridgeInstanceId`, `HostSessionId` — GUID по определению C.4; `OperationId` — `string GUID` в C.3 для `PilGetCadStatusRequestPayload` и `PilCancelOperationPayload`, один и тот же ID используется в `PilGetCadStatusResponsePayload`).
  - **Правило для необязательных GUID-полей:** значение `null` (или ключ отсутствует) допускается; если значение задано (`!= null`), оно обязано быть непустой канонической lowercase GUID-строкой (пустая строка `""` для заданного GUID-поля отклоняется, чтобы не путать «нет ссылки» и «битая ссылка»).
- **НЕ проверяются как GUID** (применяется только непустота для обязательных строк или ничего для необязательных): `ClientNonce`, `ServerNonce`, `ClientProof`, `ServerProof`, `AdapterKind`, `State`, `Status`, `Message`, `Echo`, `Reason`, `EventKind`, `WhichLink`, `TimestampUtc`, `CompletedUtc`, `StartedUtc`, `RespondedUtc`, `SenderTimestampUtc`, `ErrorCode`, `ErrorMessage`, `SwRevision`, `ActiveDocumentTitle`, `ActiveDocumentKind`, `ClientVersion`, `PairingGrant`, `PackageVersion`, `HostLinkState`, `AddInLinkState`, `OverallState`, `LinkState`-строки.
- **Идентификаторы конверта `IpcEnvelope` (`MessageId`, `RequestId`)** вне GUID-правила C.2: остаются проверяемыми как непустые строки в `ValidateEnvelope` ровно как раньше (не менялись, поскольку существующий `MessageId` создаётся в формате `"N"` и менять его нельзя по запрету изменения старых контрактов).
- Дополнительно по `GetPayload` сохранены прежние проверки: корректный конверт (версия `PilProtocol.ProtocolVersion`, непустые `MessageId`/`RequestId`, известный PIL `MessageType`), совпадение `MessageType` с запрашиваемым типом `GetPayload<T>` (`PayloadTypeMismatch`), непустой `Payload` с корнем JSON-объекта `{` (`InvalidPayload`).

## 4. Изменённые файлы (перечень)

Изменены **только** разрешённые файлы кода и теста, плюс явно запрошенный отчёт:

1. `src/SolidPilot.Contracts/Pil/PilPayloads.cs` — добавлен `IsRequired = true` обязательным полям C.3; убрана инициализация `= new List<string>()` у опционального `AdapterRegistrationPayload.Capabilities`; состав и порядок полей не менялись.
2. `src/SolidPilot.Contracts/Pil/PilMessageCodec.cs` — добавлен вызов `ValidatePayloadSemantics` над результатом десериализации в `GetPayload` и приватные проверки `RequireNonEmptyString`, `RequireCanonicalGuid`, `ValidateOptionalGuid`, `IsCanonicalLowercaseGuid` (архитектура статического кодека и публичные сигнатуры не менялись).
3. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` — два прежних позитивных теста с пустой обязательной строкой (`Message = ""` у `PilPingRequestPayload` и `Echo = ""` у `PilPingResponsePayload`) исправлены на непустые строки (так как пустые обязательные строки теперь обязаны отклоняться); добавлена группа 9 отрицательных и структурных тестов на замечания и вспомогательные методы. Изменена только ожидаемая константа счётчика внутреннего счётчика самопроверки (см. п. 6 ниже про честную историю прогонов).
4. `Report_G-1 - Contracts и DTO.md` — обновлён настоящий отчёт (явно разрешено §10 задания).

**Файлы, которые намеренно НЕ менялись:**
- `src/SolidPilot.Contracts/Pil/PilProtocol.cs` — **не менялся вообще** (SHA-256 `4259087bae7574a884974f8c2046f2d8946b2c7a4d87c809a29493753c55626b` до и после совпадает; `DefaultCommandTimeoutSeconds = 30` сохранено).
- `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj` — **не менялся** (SHA-256 `4e4c2892d5eae5a9f97d5fd5673dace2499399093f21c0f855a83d8d2ae31b2c` не изменён, NuGet и ссылки не добавлялись; в тестах использован только `System.Text.Json.Nodes` из встроенного BCL рантайма `net10.0`).
- `SolidPilot.sln`, все 4 `.csproj`, старые UI IPC contracts/codec, `Core`, `ApplicationHost`, `UI`, `CLAUDE.md` и план `Этап 0..._V1.md` — **не менялись** (подтверждено хэшами и `git diff`).

## 5. Результаты сборки и полного тестирования (фактически выполненные)

### Внешнее событие среды во время задачи (важно для понимания версий SDK и промежуточных ошибок)
Во время работы **внешний Visual Studio Installer** (запущен не мной — процессы `setup.exe` стартовали в 12:06, `msiexec.exe` в 12:12) начал переустанавливать системный .NET SDK в `C:\Program Files\dotnet` (ранее был SDK `10.0.401` и runtime `10.0.12`; сейчас установлен SDK **`11.0.101`** и рантайм **`Microsoft.NETCore.App` `10.0.16`**). На пике замены папок `sdk`/`packs` первая попытка сборки не смогла найти целый SDK (`sdk-not-found`, `sdk\10.0.302` содержала лишь 1 файл до распаковки). Процессы установщика **не останавливались и не трогались мной**. После того как SDK `11.0.101` и targeting packs `10.0.16` были полностью распакованы и стабильны, сборка выполнена успешно на новом системном SDK. Установка Visual Studio по завершению замеров оставляла ещё 2 служебных процесса установщика, но папки SDK и packs были стабильны и сборка/тесты прошли воспроизводимо и детерминированно.

### Сборка на финальных файлах
- Команды сборки шли строго по `.csproj` (не по `.sln`), без скачивания новых пакетов и без MSBuild-серверов (чтобы исключить влияние перезапуска серверов MSBuild после обновления SDK):
  - `dotnet build src/SolidPilot.Contracts/SolidPilot.Contracts.csproj -c Release --ignore-failed-sources --disable-build-servers` → **Сборка успешно завершена, Предупреждений: 0, Ошибок: 0, exit code = 0**.
  - `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers` → **Сборка успешно завершена, Предупреждений: 0, Ошибок: 0, exit code = 0**.
- Проверка `project.assets.json` runner после restore: список `libraries` содержит только `['SolidPilot.Contracts/1.0.0']` — ни одного NuGet-пакета в графе зависимостей нет.

### Полный прогон тестового runner на финальных файлах
Запущен собранный `Pil.G1.Contracts.Tests.exe`. Все тесты выполняются только в памяти процесса (`MemoryStream`, `byte[]`, поток дробного чтения над массивом), без файловой БД, пользовательских данных, SOLIDWORKS, COM, сети, Named Pipes и внешних процессов.

**Итог: Passed = 1619, Failed = 0, Total = 1619. Exit code = 0.**

| Группа | Passed | Failed | Что проверено |
|---|---|---|---|
| 1. Реестр типов и отделение от UI IPC | 100 | 0 | 14 типов PIL известны PIL и неизвестны `IpcMessageTypes`, отсутствие UI-типов |
| 2. Белый список `IsPreAuthAllowed` | 33 | 0 | До аутентификации разрешены только `PilHello` и `PilAuthResponse` |
| 3. Таблицы направлений `IsDirectionAllowed` | 91 | 0 | Допустимые направления по плечам, запреты направления команд AddIn и `AdapterRegistration` |
| 4. Статусы и константы | 50 | 0 | Статусы `Completed`/`Cancelled`/`Interrupted`/`Failed`, отличие от `Succeeded`, коды ошибок |
| 5. Структурные инварианты DTO (рефлексия) | 320 | 0 | `[DataContract]`, `sealed`, `Order`, отсутствие `IsMutating` и запрещённых типов/ссылок |
| 6. Round-trip всех 14 DTO | 250 | 0 | Сериализация/десериализация всех 14 DTO, кириллица/кавычки/переносы строк/спецсимволы, `bool?`/`int?` (`null`, `0`, `false`, значения), UTF-8 без BOM — **не сломаны новыми проверками** |
| 7. Независимость кодека и валидация конверта | 34 | 0 | `PilPing` принимается PIL-кодеком и отклоняется UI-кодеком, версии конверта, пустые `MessageId`/`RequestId`, `PayloadTypeMismatch`, битый JSON/массивы |
| 8. Framing в памяти | 53 | 0 | Дробное чтение заголовка и тела, два кадра подряд, чистый EOF, обрывы, длина 0 и свыше 1 MiB без выделения буфера, точные 1 MiB, версия протокола и несовпадение типа/формата payload — **не сломаны** |
| 9. **Новая группа устранения замечаний** | **688** | **0** | **Все новые отрицательные и позитивные проверки обязательных полей, GUID и `Capabilities` (детали ниже)** |
| **ИТОГО** | **1619** | **0** | |

#### Состав группы 9 (688 проверок)
- **Совпадение `IsRequired`/`EmitDefaultValue` с точным списком C.3** — для всех 14 DTO отражённые списки обязательных полей сверены с явно зашитым в тесте эталоном C.3 (так проверяется и то, что «не все поля сделаны обязательными», и что ни одно опциональное поле не помечено обязательным, а все обязательные сохраняют `EmitDefaultValue = true`).
- **Отсутствие обязательного поля в JSON:** для каждого из **41** обязательного поля по всем 14 DTO ключ полностью удаляется из валидного JSON (`JsonNode.Remove`, проверяется `ContainsKey == false`) и тестируется в двух вариантах образца — с `bool = false`/`int = 0` и с `bool = true`/`int = 7` (чтобы исключить ложное прохождение из-за совпадения со значением по умолчанию). Всего **82** отрицательных случая — **все 82 отклонены с `InvalidPayload`**. Проверено также, что при **наличии** явных значений `false` и `0` сообщения успешно принимаются.
- **Обязательные строковые поля = `null` / `""` / `"   "`:** для всех **36** обязательных строковых полей проверены три значения в JSON (причём для `null` проверено, что ключ присутствует в JSON с явным `null`, а не удалён) — **36 × 3 = 108** отрицательных случаев — **все 108 отклонены с `InvalidPayload`**.
- **Формат идентификаторов (GUID):**
  - Для обязательных GUID-полей `OperationId` и `AdapterInstanceId` прогнано **13 разных плохих значений × 2 поля = 26 отрицательных случаев** — **все 26 отклонены с `InvalidPayload`**: не-GUID строки, `null`, пустые/пробельные, верхний регистр GUID, формат `N` без дефисов, `{...}` (`B`), `(...)` (`P`), строка с лидирующим и с хвостовым пробелом. Дополнительно в 108 случаях `null`/`""`/`"   "` по всем 36 обязательным строкам GUID-поля также были среди них.
  - Канонический lowercase GUID проверен позитивно (`Guid.TryParse` и совпадение с `ToString("D")`).
- **Необязательные GUID-поля:** для всех 5 необязательных GUID-полей проверено: `null`/отсутствие — принимается; канонический lowercase GUID — принимается и сохраняется; `""`, пробелы, не-GUID, верхний регистр и формат `N` при заданном значении — отклоняются (`InvalidPayload`).
- **Не-GUID строки не проходят GUID-проверку:** поля вроде `ClientNonce`, `AdapterKind`, `TimestampUtc`, `SwRevision`, `State` с произвольными текстами (включая `RichText` со спецсимволами и переносами) успешно принимаются — GUID-проверка на них не распространяется.
- **`Capabilities`:** дефолт нового объекта `== null` (инициализации списком больше нет); `null` опускается в JSON и при чтении остаётся `null` (не пустым списком); явный `null` в JSON → `null`; явный `[]` → пустой список (`Count == 0`); заполненный список (`"Diagnostic.Ping"`, `"Diagnostic.GetCadStatus"`) → round-trip с точным порядком и значениями. Отсутствие свойства `Capabilities` в `PilHelloPayload` проверено явно.
- **Корректные сообщения с необязательными полями:** для всех **14 DTO** проведены round-trip двух полных вариантов через `PilMessageCodec.Encode/DecodeEnvelope` и типизированный `GetPayload`: (а) заполнены только обязательные поля (все опциональные отсутствуют/`null`, включая `Capabilities` = `null` и `PairingGrant` = `null`), (б) заполнены и необязательные поля (GUID — каноническими lowercase, строки — `RichText`, списки и nullable значения — непустыми) — полное совпадение всех полей по сравнению.

### Честная история промежуточных сбоев (ничего не скрыто)
1. **Сбой сборки из-за внешнего установщика SDK:** первая попытка сборки после правок попала в момент перезаписи `C:\Program Files\dotnet\sdk` внешним Visual Studio Installer и завершилась с `sdk-not-found` (exit `-2147450735`). После стабилизации SDK `11.0.101` сборка прошла. Внешние установщики и процессы не останавливались.
2. **Промежуточный прогон с 1 сбоем счётчика:** первый прогон обновлённого runner дал **Passed = 1618, Failed = 1, Total = 1619** (exit code 1). Единственный сбой был не в коде проверки GUID и не в отклонении неверных GUID, а в **жёстко записанном в тесте ожидаемом числе самих тестов**: массив плохих значений содержал 13 элементов × 2 поля = **26** случаев (все 26 были фактически корректно отклонены и дали 26 успешных проверок `Check`), а в проверке счётчика я ошибочно написал `cases == 28`. Константа исправлена на `cases == invalidGuidValues.Length * 2 && cases == 26` (сами 26 отрицательных проверок на `InvalidPayload` не ослаблялись). Финальный прогон после пересборки — **1619/1619 passed, 0 failed, exit code 0**.

## 6. Подтверждение отсутствия изменений за пределами разрешённого объёма

- `git diff --name-only` (tracked) содержит ровно файлы кода/теста (плюс после записи отчёта сам файл отчёта `Report_G-1 - Contracts и DTO.md`):
  - `src/SolidPilot.Contracts/Pil/PilPayloads.cs`
  - `src/SolidPilot.Contracts/Pil/PilMessageCodec.cs`
  - `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs`
  - `Report_G-1 - Contracts и DTO.md` (отчёт, разрешённый §10)
- **SHA-256 побайтово не изменены** (проверены скриптом и совпадают со значениями на старте):
  - `SolidPilot.sln` (`d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4`) и все 4 `.csproj` Solution (`Contracts` `b0eb7f2f…`, `Core` `9f9f294b…`, `ApplicationHost` `b396e593…`, `UI` `bd1aa849…`).
  - `src/SolidPilot.Contracts/Pil/PilProtocol.cs` (`4259087bae7574a884974f8c2046f2d8946b2c7a4d87c809a29493753c55626b`).
  - `.csproj` тестового runner (`4e4c2892d5eae5a9f97d5fd5673dace2499399093f21c0f855a83d8d2ae31b2c`).
  - `CLAUDE.md` (`e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef`).
- Управляющий план `Этап 0. Подготовка Integration Foundation_V1.md`, исходный план, `OQ-V1-01.md`, проекты `Core`, `ApplicationHost`, `UI`, старые UI IPC contracts/codec и SQLite не менялись (также подтверждается `git status`: от них нет ни tracked diff, ни новых untracked файлов).
- Grep по папке `src/SolidPilot.Contracts/Pil` на `SolidWorks|InteropServices|Marshal|System.IO.Pipes|Sqlite|IsMutating|Newtonsoft` — **0 совпадений**.
- Не выполнялось: коммиты, индексация (`git add`), изменения в `SolidPilot.sln` или `.csproj`, NuGet-пакеты, G-2/G-3, реальный Pairing, HMAC, подключение к SOLIDWORKS, COM, реальные CAD-операции, GitHub/remote операции. Сборочные папки `bin`/`obj` изменялись стандартно компилятором и игнорируются `.gitignore` (`git check-ignore`).

## 7. Полезные сведения исходного отчёта G-1 (сохранены и актуализированы)

- **Контракты (состав публичных типов G-1):** `PilProtocol`, `PilMessageTypes` (14 строковых типов: `PilHello`, `PilChallenge`, `PilAuthResponse`, `PilAuthResult`, `AdapterRegistration`, `AdapterRegistrationResult`, `AdapterConnectionState`, `PilPing`, `PilPingResponse`, `PilGetCadStatus`, `PilGetCadStatusResponse`, `PilCancelOperation`, `PilLinkEvent`, `PilError` — по одному `MessageType` на конкретный DTO, включая отдельный `PilPingResponse` и `PilGetCadStatusResponse` из списка C.3), `PilErrorCodes`, `PilOperationStatuses` (`Completed`/`Cancelled`/`Interrupted`/`Failed`), `PilConnectionStates` (7 значений).
- **Кодек `PilMessageCodec`:** собственная закрытая карта `MessageType` → DTO, собственный `ValidateEnvelope` по `PilProtocol.ProtocolVersion` и `PilMessageTypes.IsKnown` (никогда не делегирует проверку старому `IpcMessageCodec.ValidateEnvelope`). Старые `IpcMessageCodec.Encode`/`DecodeEnvelope` используются только для упаковки/чтения структуры конверта, а не проверки типов. Публичные сигнатуры `Create<T>`, `ValidateEnvelope`, `GetPayload<T>` сохранены без изменений.
- **Фрейминг и изоляция:** используется существующий `IpcFraming` (4-byte uint32 LE длина + JSON UTF-8, максимум `MaxMessageBytes` = 1 MiB) без его изменений. На канале PIL все 14 типов известны `PilMessageTypes` и неизвестны `IpcMessageTypes`; валидный `PilPing` принимается нашим кодеком и отвергается валидацией UI IPC — проверено на одних и тех же байтах.
- **Поведение на запись (`Create`) против поведения на чтение (`GetPayload`):** проверки обязательных непустых строк и GUID формата выполняются **на приёме в `GetPayload` после десериализации** (как прямо указано в §3 задания: «явно проверять результат десериализации»), а наличие ключей в JSON — и через `IsRequired` при чтении. Сериализация на отправке (`Create`) сохраняет прежнее поведение и проверяет тип payload и `requestId`. Это отмечено явно как граница текущего объёма.

## 8. Оставшиеся ограничения и открытые вопросы

- **Все замечания текущей задачи устранены и проверены фактически** (все критерии сборки и тестов выполнены, Failed = 0).
- **`DefaultCommandTimeoutSeconds = 30` остаётся предварительным значением** (повторяем явно по п. 6 и §10 задания): оно взято из примера C.3, сохранено в коде и **не считается окончательно согласованным параметром — требует отдельного подтверждения пользователя**.
- **Расхождение в тексте замечания про класс владельца `Capabilities`:** в задании упоминался `PilHelloPayload.Capabilities`, тогда как C.3 размещает `Capabilities` в `AdapterRegistrationPayload`. Мы не переносили поле в `PilHelloPayload` (сохранили контракт C.3 и запрет менять состав DTO) и применили ожидаемую неинициализируемую опциональность к `AdapterRegistrationPayload.Capabilities`. Если пользователь фактически хотел добавить отдельное поле `Capabilities` и в `PilHelloPayload` — для этого потребуется отдельное явное изменение спецификации C.3 (сейчас это было бы выходом за контракт и вне «не менять состав DTO без необходимости»). Обычное прочтение замечания — опечатка в имени класса, поведение устранено правильно.
- **Правило необязательных GUID-полей:** при явно переданном `""` в необязательном GUID-поле (`AdapterId`/`BridgeInstanceId`/`HostSessionId`) сообщение отклоняется (`InvalidPayload`), потому что заданная ссылка должна быть валидной GUID-строкой, а отсутствие выражается `null` или отсутствием ключа. Это явно задокументировано и покрыто тестами. Если нужно считать `""` эквивалентом `null` для необязательных GUID — это отдельное уточнение семантики, сейчас не вводилось (задание §4 требует отклонять пустые значения при GUID-проверке и проверяет формат).
- **Отложенные решения из плана (не входят в G-1):** точные форматы, размеры полей и параметры handshake — до реализации G-4/G-5 (по `OQ-V1-03`); реальный Pairing отложен (`OQ-V1-04`), реальные записи Adapter создаются/отзываются только через утверждённый Pairing; источник пути к Bridge для штатного (не тестового) запуска отложен (`OQ-V1-07`); `G-4…G-6` по-прежнему **не разрешены** к реализации до проверки G-1…G-3 и отдельного разрешения; `G-7` запрещён до выполнения своих трёх условий и отдельного разрешения.
- **Внешнее изменение среды SDK:** среда сборки изменилась снаружи во время задачи (Visual Studio Installer перевёл системный SDK с `10.0.401` на `11.0.101`, runtime `net10` — с `10.0.12` на `10.0.16`). Целевой `TargetFramework` проектов (`netstandard2.0` для Contracts, `net10.0` для runner) и граф ссылок не менялись; сборка и все тесты успешно выполнены на актуальном после установщика SDK/рантайме. Если установщик продолжит модифицировать `C:\Program Files\dotnet` после нашего прогона, окружение следующих сборок может потребовать повторной проверки.
- **Ограничение покрытия рантаймов:** runner выполнялся на .NET (`net10.0`), Contracts скомпилирован под `netstandard2.0`. Отдельный прогон тестов на исполняющей среде .NET Framework 4.8 (`net48`) в рамках этой задачи не запускался (использованные API — `Guid.TryParse`, `DataContractJsonSerializer` с `IsRequired` и базовые коллекции — присутствуют в `netstandard2.0` и доступны в .NET Framework 4.8, но фактический запуск под .NET 4.8 не заявляется как проведённый).
- **Персистентный реестр операций и реконсиляция `AC-01` и Fail-Closed:** не ослаблены — эта задача вообще не меняет правила операций и хранения (они не входят в Contracts G-1). Требование реализации персистентного учёта и реконсиляции до разрешения первой изменяющей CAD-команды и запрет автоматического повтора остаются в силе.

## 9. Итоговый `git status` и итог `git diff`

- Ветка: `main`, локальный `HEAD = b1a52f9900d0ccde8b834ee573150d95ff7e48f7` (не менялся с начала задачи — новых коммитов нет).
- `git diff --cached` — пуст (индекс не тронут).
- Краткий итог `git diff` (после записи отчёта): изменены ровно 4 tracked-файла — 3 разрешённых файла кода/тестов и файл отчёта `Report_G-1 - Contracts и DTO.md` (несколько сотен строк изменений в коде проверок и тестов группы 9, точные строки diff приведены в итоговом сообщении из реального `git diff --stat`).

Вывод `git status --short --untracked-files=all` после записи отчёта:

```text
 M "Report_G-1 - Contracts и DTO.md"
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs
 M src/SolidPilot.Contracts/Pil/PilMessageCodec.cs
 M src/SolidPilot.Contracts/Pil/PilPayloads.cs
```

**Остановка:** выполнение остановлено после исправлений и обновления отчёта. Переход к G-2, G-3 или следующим этапам, Pairing, подключение к SOLIDWORKS и реальные CAD-операции **не выполняются**. Окончательная приёмка G-1 остаётся за пользователем.
