# Отчёт по подэтапу G-1 — Contracts и DTO (с устранением замечаний приёмки и корректировкой nonce/proof)

**Дата последнего обновления:** 28.12.2026.
**Назначение документа:** отчёт по реализации G-1 и последующим точечным корректировкам по замечаниям пользователя (1 — валидация обязательных полей/GUID/`Capabilities`; 2 — необязательность nonce/proof на G-1 по п. 909 плана). Сохранены полезные сведения предыдущих версий отчёта.

## 0. Примечание об имени файла отчёта (NTFS)
В исходном задании G-1 было указано имя `Report_G-1: Contracts и DTO.md`. Символ `:` недопустим в обычном имени файла Windows NTFS: запись по такому пути создаёт скрытый Alternate Data Stream `Report_G-1`, а не обычный видимый для Git файл. Поэтому отчёт изначально был сохранён как **`Report_G-1 - Contracts и DTO.md`** и в этой задаче **обновлён именно этот существующий файл** (в задании на корректировку явно разрешено обновить уже существующий отчёт с этим именем). Скрытых ADS-файлов не создаётся.

## 1. Предварительная проверка перед текущей корректировкой (п. 909 плана)
- **Корень репозитория:** `C:/Users/v.belov/source_work/SwPilot/work` (`git rev-parse --show-toplevel`).
- **Ветка:** `main` (целевая ветка совпадает).
- **Локальный `HEAD` на старте текущей задачи:** `590c04fbc53184437d6603f669059401dd1ecf0f` — пользователь сам закоммитил результат предыдущего раунда исправлений G-1.
- **`git status` на старте:** рабочее дерево было **полностью чистым** — 0 изменённых tracked-файлов, 0 untracked-файлов. Все G-1 файлы и отчёт на старте — tracked. Неожиданных или чужих незакоммиченных изменений не обнаружено.
- **`CLAUDE.md` и инструкции:** прочитаны `work\CLAUDE.md` и глобальные инструкции. `CLAUDE.md` не менялся (SHA-256 `e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef`). Правки строго внутри чистых DTO и JSON-кодека, без COM, SOLIDWORKS API, SQLite, Credential Manager и сети. GitHub, `fetch`, `pull`, `push` и remote Git не использовались.
- **Сверка текста плана `Этап 0. Подготовка Integration Foundation_V1.md` (п. 909 и строки C.3, строки 338–352):**
  - **Строка 909:** «Поля payload `PilHello`/`PilChallenge`/`PilAuthResponse` содержат **необязательные строковые поля nonce/proof**, чтобы не переписывать DTO дважды при выборе S1/S2, но валидатор G-1 проверяет только структуру типов и обязательность базовых идентификаторов — конкретные криптографические проверки к G-1 не относятся».
  - В таблице C.3 (строки 349–351) `ClientNonce`, `ServerNonce`, `ClientProof` стоят в общем столбце «Обязательные поля», однако примечание самой C.3 к `PilHelloPayload` уточняет: «Поле `ClientNonce` обязательно, только если пользователь утвердит криптовариант с nonce (раздел D.1)». Для G-1 и п. 909, и прямое задание пользователя однозначно предписывают оставить все три поля необязательными. Управляющий план при этом **не редактировался**.

## 2. История предыдущего раунда замечаний (4 пункта валидации — учтены с поправкой п. 909 на nonce/proof)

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

## 2А. Текущая корректировка: необязательность nonce/proof на G-1 (п. 909 плана)

### Что именно изменено
Только три поля из трёх указанных DTO приведены в соответствие с п. 909 плана:
1. **`PilHelloPayload.ClientNonce` (`Order = 3`):** убрано `IsRequired = true`; атрибут стал `[DataMember(Order = 3, EmitDefaultValue = false)]` — обычное необязательное строковое поле, как и остальные опциональные строки проекта (значение по умолчанию `null`, фиктивные nonce не создаются; при `null` ключ опускается в JSON, при заданном значении сериализуется и сохраняется).
2. **`PilChallengePayload.ServerNonce` (`Order = 2`):** убрано `IsRequired = true`; атрибут стал `[DataMember(Order = 2, EmitDefaultValue = false)]` (значение по умолчанию `null`, без значений-заглушек).
3. **`PilAuthResponsePayload.ClientProof` (`Order = 2`):** убрано `IsRequired = true`; атрибут стал `[DataMember(Order = 2, EmitDefaultValue = false)]` (значение по умолчанию `null`, без значений-заглушек).

Порядок `Order` (`3` для `ClientNonce`, `2` для `ServerNonce`, `2` для `ClientProof`), имена свойств, типы `string` и состав всех остальных полей всех 14 DTO **не менялись**. Совместимость с `DataContractJsonSerializer` сохранена и проверена тестами (чтение и записи с полем, и без ключа, и с явным `null`).

### Что изменено в `PilMessageCodec.ValidatePayloadSemantics`
Удалены ровно три вызова обязательной непустой проверки:
- `RequireNonEmptyString(hello.ClientNonce, "ClientNonce");`
- `RequireNonEmptyString(challenge.ServerNonce, "ServerNonce");`
- `RequireNonEmptyString(authResponse.ClientProof, "ClientProof");`

**Все остальные проверки сохранены без ослабления и подтверждены тестами (в т.ч. когда nonce/proof отсутствуют):**
- обязательность базовых полей через `IsRequired = true` (`AdapterKind` и `AdapterInstanceId` у `PilHello`; `AdapterInstanceId` у `PilChallenge` и `PilAuthResponse`; все базовые поля остальных DTO);
- непустота остальных 33 обязательных строк (`!string.IsNullOrWhiteSpace`) и канонический lowercase GUID для всех 14 обязательных GUID-полей (включая `AdapterInstanceId` в этих трёх DTO);
- проверка необязательных GUID (`AdapterId`, `BridgeInstanceId`, `HostSessionId`), если они заданы;
- проверка соответствия `MessageType` запрашиваемому типу DTO (`PayloadTypeMismatch`), структуры envelope, версии `PilProtocol.ProtocolVersion`, непустых `MessageId`/`RequestId` и корня payload `{`;
- отсутствие каких-либо HMAC-, nonce-, proof-, `PairingGrant`-, TTL- или handshake-проверок (в G-1 их нет и не добавлялось).

### Условие `AdapterId` в `PilAuthResultPayload` (§5 задания) — требование для последующих этапов
По примечанию C.3 `PilAuthResultPayload.AdapterId` необязателен в общем случае, **но обязателен при `Success = true` после определения или создания регистрации**. Сейчас в G-1 реализована только общая проверка необязательного GUID (`ValidateOptionalGuid(authResult.AdapterId, "AdapterId")`: `null`/отсутствие допускается, заданное значение проверяется на канонический lowercase GUID); **условие «при `Success = true` поле `AdapterId` обязательно» в кодеке G-1 НЕ реализовано**.
По прямому указанию §5 задания поведение этого поля в текущей задаче **не менялось**. Фиксирую это как обязательное требование к реализации аутентификации и выдаче `PilAuthResult` на последующих этапах (G-4/G-5, после выбора криптопротокола и логики регистрации): при формировании и серверном приёме успешного `PilAuthResult` (`Success = true`, состояние `Authenticated` после определения/создания регистрации) отсутствие `AdapterId` должно отклоняться уровнем аутентификации/владельца handshake-состояния.

## 2Б. Обязательные и необязательные поля DTO (актуальная карта проверок при `GetPayload` с учётом п. 909)

Порядок и типы всех полей 14 DTO не менялись. Ниже точная актуальная карта проверок после обоих раундов исправлений (с учётом необязательности nonce/proof по п. 909).

| DTO (`MessageType`) | Обязательные строки (не `null`, не пустые/пробельные) | Обязательные GUID (`Guid.TryParse` + lowercase `"D"`) | Обязательные значения (`bool`/`int`, наличие ключа по `IsRequired`) | Необязательные поля (не обязательны; `null` пропускается) |
|---|---|---|---|---|
| `PilHelloPayload` (`PilHello`) | `AdapterKind` | `AdapterInstanceId` | — | `ClientNonce` (строка, необяз. на G-1 по п. 909), `AdapterId` (GUID если задан), `BridgeInstanceId` (GUID если задан), `ClientVersion` |
| `PilChallengePayload` (`PilChallenge`) | — | `AdapterInstanceId` | — | `ServerNonce` (строка, необяз. на G-1 по п. 909), `ServerProof` |
| `PilAuthResponsePayload` (`PilAuthResponse`) | — | `AdapterInstanceId` | — | `ClientProof` (строка, необяз. на G-1 по п. 909), `PairingGrant` |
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

Итого по 14 DTO на этапе G-1: **38 обязательных полей**, из которых **33 строковых** (14 из них — GUID-поля, остальные 19 — обычные обязательные строки) и **5 нестроковых** (`Success`, `ContractVersion`, `Accepted`, `IncludeActiveDocument`, `ModelStateUnknown`). Обязательных GUID-полей ровно **14** (по 1 `AdapterInstanceId` в `PilHello`/`PilChallenge`/`PilAuthResponse`/`PilAuthResult` = 4; 3 GUID в `AdapterRegistration` и 2 в `AdapterRegistrationResult` и 2 в `AdapterConnectionState` = 7; по 1 `OperationId` в `PilGetCadStatusRequest`/`PilGetCadStatusResponse`/`PilCancelOperation` = 3; 4+7+3 = 14). Необязательных GUID-полей ровно **5** (`PilHello.AdapterId`, `PilHello.BridgeInstanceId`, `PilAuthResult.AdapterId`, `AdapterRegistrationResult.HostSessionId`, `AdapterConnectionState.BridgeInstanceId`). Необязательных строк `nonce/proof` по п. 909 — **3** (`ClientNonce`, `ServerNonce`, `ClientProof`).

Примечание к разделу 2 (историческому описанию первого раунда правок): в п. 1 раздела 2 выше упоминались «36 обязательных строк» и «41 обязательное поле» — это было состояние **до** текущего устранения расхождения с п. 909; актуальные итоговые числа для текущего кода — **33 обязательные строки (из них 14 GUID) и 38 обязательных полей всего**, указанные в таблице выше.

### Какие идентификаторы проверяются как GUID, а какие — нет
- **Проверяются как канонический lowercase GUID** (при обязательности — обязательно, при необязательности — если значение не `null`):
  - `AdapterInstanceId` (везде), `AdapterId` (везде), `BridgeInstanceId` (везде), `HostSessionId` (необязательное в `AdapterRegistrationResult`), `OperationId` (в трёх DTO запроса/ответа статуса и отмены).
  - Основание: C.3 (`string` GUID в ключевых строках) и таблица идентификаторов C.4 (`AdapterId`, `AdapterInstanceId`, `BridgeInstanceId`, `HostSessionId` — GUID по определению C.4; `OperationId` — `string GUID` в C.3 для `PilGetCadStatusRequestPayload` и `PilCancelOperationPayload`, один и тот же ID используется в `PilGetCadStatusResponsePayload`).
  - **Правило для необязательных GUID-полей:** значение `null` (или ключ отсутствует) допускается; если значение задано (`!= null`), оно обязано быть непустой канонической lowercase GUID-строкой (пустая строка `""` для заданного GUID-поля отклоняется, чтобы не путать «нет ссылки» и «битая ссылка»).
- **НЕ проверяются как GUID** (применяется только непустота для обязательных строк или ничего для необязательных): `ClientNonce`, `ServerNonce`, `ClientProof`, `ServerProof`, `AdapterKind`, `State`, `Status`, `Message`, `Echo`, `Reason`, `EventKind`, `WhichLink`, `TimestampUtc`, `CompletedUtc`, `StartedUtc`, `RespondedUtc`, `SenderTimestampUtc`, `ErrorCode`, `ErrorMessage`, `SwRevision`, `ActiveDocumentTitle`, `ActiveDocumentKind`, `ClientVersion`, `PairingGrant`, `PackageVersion`, `HostLinkState`, `AddInLinkState`, `OverallState`, `LinkState`-строки.
- **Идентификаторы конверта `IpcEnvelope` (`MessageId`, `RequestId`)** вне GUID-правила C.2: остаются проверяемыми как непустые строки в `ValidateEnvelope` ровно как раньше (не менялись, поскольку существующий `MessageId` создаётся в формате `"N"` и менять его нельзя по запрету изменения старых контрактов).
- Дополнительно по `GetPayload` сохранены прежние проверки: корректный конверт (версия `PilProtocol.ProtocolVersion`, непустые `MessageId`/`RequestId`, известный PIL `MessageType`), совпадение `MessageType` с запрашиваемым типом `GetPayload<T>` (`PayloadTypeMismatch`), непустой `Payload` с корнем JSON-объекта `{` (`InvalidPayload`).

## 4. Изменённые файлы (перечень)

В текущей корректировке (п. 909) изменены **только** разрешённые файлы:
1. `src/SolidPilot.Contracts/Pil/PilPayloads.cs` — у трёх полей (`PilHelloPayload.ClientNonce`, `PilChallengePayload.ServerNonce`, `PilAuthResponsePayload.ClientProof`) заменено `IsRequired = true` на `EmitDefaultValue = false` (необязательные строки, без инициализаторов по умолчанию, порядок `Order` прежний).
2. `src/SolidPilot.Contracts/Pil/PilMessageCodec.cs` — убраны три вызова `RequireNonEmptyString` для `ClientNonce`/`ServerNonce`/`ClientProof` и уточнён XML-комментарий; все остальные проверки и публичные сигнатуры кодека не менялись.
3. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` — эталонный словарь `ExpectedRequiredFields` приведён к 38 обязательным полям с учётом п. 909 (пересчитаны контрольные счётчики группы 9: 76 случаев отсутствия ключа вместо 82 и 99 случаев `null`/пустых/пробельных строк вместо 108, без ослабления самих проверок — удаляемые поля просто перестали быть обязательными и теперь проверяются отдельно на допуск отсутствия в группе 10); добавлена новая **группа 10** `TestOptionalNonceProofGroup` (76 проверок) по всем пунктам §6 задания.
4. `Report_G-1 - Contracts и DTO.md` — обновлён настоящий отчёт (явно разрешено §9 задания).

В предыдущем раунде правок (уже закоммиченном пользователем в `590c04f`) были изменены те же три файла кода/тестов: добавлены `IsRequired` базовым полям, проверка GUID, неинициализированный `Capabilities` и группа 9 тестов.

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

**Итог финального полного прогона (текущая версия кода после правок по п. 909): Passed = 1674, Failed = 0, Total = 1674. Exit code = 0.**

| Группа | Passed | Failed | Что проверено |
|---|---|---|---|
| 1. Реестр типов и отделение от UI IPC | 100 | 0 | 14 типов PIL известны PIL и неизвестны `IpcMessageTypes`, отсутствие UI-типов |
| 2. Белый список `IsPreAuthAllowed` | 33 | 0 | До аутентификации разрешены только `PilHello` и `PilAuthResponse` |
| 3. Таблицы направлений `IsDirectionAllowed` | 91 | 0 | Допустимые направления по плечам, запреты направления команд AddIn и `AdapterRegistration` |
| 4. Статусы и константы | 50 | 0 | Статусы `Completed`/`Cancelled`/`Interrupted`/`Failed`, отличие от `Succeeded`, коды ошибок |
| 5. Структурные инварианты DTO (рефлексия) | 320 | 0 | `[DataContract]`, `sealed`, `Order`, отсутствие `IsMutating` и запрещённых типов/ссылок |
| 6. Round-trip всех 14 DTO | 250 | 0 | Сериализация/десериализация всех 14 DTO, кириллица/кавычки/переносы строк/спецсимволы, `bool?`/`int?` (`null`, `0`, `false`, значения), UTF-8 без BOM — **не сломаны** |
| 7. Независимость кодека и валидация конверта | 34 | 0 | `PilPing` принимается PIL-кодеком и отклоняется UI-кодеком, версии конверта, пустые `MessageId`/`RequestId`, `PayloadTypeMismatch`, битый JSON/массивы |
| 8. Framing в памяти | 53 | 0 | Дробное чтение заголовка и тела, два кадра подряд, чистый EOF, обрывы, длина 0 и свыше 1 MiB без выделения буфера, точные 1 MiB, версия протокола и несовпадение типа/формата payload — **не сломаны** |
| 9. Валидация обязательных полей, GUID и `Capabilities` (пересчитана под п. 909) | **667** | **0** | Все прежние проверки для оставшихся 38 обязательных полей |
| 10. **Новая группа nonce/proof по п. 909** | **76** | **0** | Все проверки §6 задания (без nonce/proof, со значениями, базовые поля, GUID, отсутствие регрессий) |
| **ИТОГО** | **1674** | **0** | |

*(Для прозрачности истории: полный прогон предыдущего раунда давал 1619/1619, группа 9 — 688. В текущем прогоне группа 9 даёт 667, т.е. на 21 проверку меньше, строго потому, что три бывшие обязательные строки перестали быть обязательными: из проверки удаления ключа исключены 3 случая × 3 утверждения = 9 проверок, а из проверки `null`/пустых/пробельных строк — 3 случая × 4 утверждения = 12 проверок. Вместо отклонения отсутствия этих трёх полей теперь проверяется их допуск и сохранение в группе 10 — плюс 76 проверок. Все остальные отрицательные проверки группы 9 выполняются без ослаблений: 76 отклонений отсутствующего ключа, 99 отклонений `null`/`""`/`"   "` у оставшихся 33 обязательных строк, 26 неправильных форматов GUID и т.д.)*

#### Покрытие новой группы 10 (`TestOptionalNonceProofGroup`, 76 проверок) по пунктам §6 задания
1. **`PilHelloPayload` без `ClientNonce`:** проверены и отсутствующий ключ в JSON (в т.ч. сырой JSON с минимальными полями, и сериализованный через `PilMessageCodec.Create` → `Encode` → `DecodeEnvelope` → `GetPayload`), и явный `"ClientNonce": null` в JSON — десериализуется успешно, `ClientNonce == null`, `AdapterKind` и `AdapterInstanceId` корректны.
2. **`PilChallengePayload` без `ServerNonce`:** аналогично — отсутствующий ключ и явный `null` принимаются, `ServerNonce == null`, `AdapterInstanceId` сохраняется.
3. **`PilAuthResponsePayload` без `ClientProof`:** аналогично — отсутствующий ключ и явный `null` принимаются, `ClientProof == null`, при этом переданный `PairingGrant` сохраняется.
4. **Сохранение переданных значений:** непустые строковые значения `ClientNonce`/`ServerNonce`/`ClientProof` (в т.ч. base64-подобные и произвольный `RichText` со спецсимволами/кириллицей) проходят round-trip и сохраняются без изменений — в G-1 к ним не применяется ни GUID-проверка, ни base64/HMAC-проверка.
5. **Обязательные базовые поля по-прежнему отклоняют отсутствие:** при полном отсутствии `ClientNonce`/`ServerNonce`/`ClientProof` удаление ключа `AdapterKind` или `AdapterInstanceId` у `PilHello`, `AdapterInstanceId` у `PilChallenge` и `PilAuthResponse`, а также `null`/`""`/пробельный `AdapterKind` и пустые обязательные строки других DTO по-прежнему дают отказ `InvalidPayload`; проверяется и не-GUID значение в необязательном `AdapterId` при отсутствующем `ClientNonce` (по-прежнему `InvalidPayload`).
6. **Некорректные обязательные GUID по-прежнему отклоняются:** 7 видов плохих значений `AdapterInstanceId` (не-GUID, верхний регистр, формат `N`, `""`, пробелы, `null`, лидирующий пробел) × 3 DTO (`PilHello`, `PilChallenge`, `PilAuthResponse`) при отсутствующих nonce/proof — все отклонены с `InvalidPayload`; некорректный `OperationId` в другом DTO также отклоняется; канонический lowercase GUID принимается.
7. **Регрессии остальных DTO нет:** подтверждено отсутствием провалов в группах 1–8 (931/931 проверок) и группе 9 (667/667), плюс точечные негативные проверки `PilGetCadStatus` (плохой GUID, отсутствующий `IncludeActiveDocument`), `PilError` (пустой `Message`), `AdapterRegistration` (отсутствующий `BridgeInstanceId`), `PayloadTypeMismatch` при чтении `PilChallenge` как `PilHello` и `UnsupportedProtocolVersion` для неверной версии конверта — все отклоняются.
Дополнительно проверены `DataMember`-атрибуты трёх полей (`IsRequired == false`, `EmitDefaultValue == false`, неизменный `Order` 3/2/2) и отсутствие значений по умолчанию у новых объектов (`ClientNonce == null`, `ServerNonce == null`, `ClientProof == null`).

### Честная история промежуточных сбоев (ничего не скрыто)
Сбоя и падений в **текущем** раунде правок (п. 909) **не было**: обе сборки сразу прошли с 0 ошибок и 0 предупреждений, полный прогон с первого запуска дал **1674/1674 passed, 0 failed, exit code 0**. Ниже — только исторические факты предыдущего раунда, сохранённые для прозрачности:
1. **Сбой сборки прошлого раунда из-за внешнего установщика SDK:** первая попытка сборки после правок прошлого раунда попала в момент перезаписи `C:\Program Files\dotnet\sdk` внешним Visual Studio Installer и завершилась с `sdk-not-found` (exit `-2147450735`). После стабилизации SDK `11.0.101` сборка прошла (текущий раунд также выполнен на SDK `11.0.101` и прошёл сразу).
2. **Промежуточный прогон прошлого раунда с 1 сбоем счётчика:** первый прогон обновлённого runner прошлого раунда дал **Passed = 1618, Failed = 1, Total = 1619** (exit code 1) из-за ошибочной константы счётчика `cases == 28` при 26 реально отклонённых случаях плохих GUID. Константа была исправлена, последующий прогон прошлого раунда дал 1619/1619.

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

- **Все пункты текущей задачи (п. 909) устранены и проверены фактически** (сборки с 0 ошибок/предупреждений, полный прогон 1674/1674, Failed = 0).
- **`DefaultCommandTimeoutSeconds = 30` остаётся предварительным значением:** оно сохранено в `PilProtocol.cs` (файл вообще не редактировался, хэш не изменился) и **не считается окончательно согласованным параметром — требует отдельного подтверждения пользователя**.
- **Обязательность `AdapterId` при успешной аутентификации — требование для последующих этапов:** условие C.3 «`PilAuthResultPayload.AdapterId` обязателен при `Success = true` после определения или создания регистрации» в кодеке G-1 **не реализовано** (на G-1 `AdapterId` здесь необязательный GUID — проверяется только формат, если значение передано). По указанию §5 задания код не менялся. Это обязательное требование нужно учесть при реализации аутентификации (`PilAuthResult` на этапах G-4/G-5): на стороне формирования результата (и/или при handshake-приёме) при `Success = true` и завершённом определении/создании регистрации отсутствие валидного `AdapterId` должно быть ошибкой аутентификации. Отдельно это стоит учесть, поскольку общий `GetPayload` проверяет только синтаксис и не знает о завершении регистрации.
- **Пересмотр необязательности nonce/proof после выбора криптопротокола:** по п. 909 и примечанию C.3 `ClientNonce`/`ServerNonce`/`ClientProof` остаются необязательными в G-1 «чтобы не переписывать DTO дважды при выборе S1/S2». Когда до реализации G-4/G-5 будет выбран конкретный вариант handshake (S1/S2, раздел D.1) и утверждены обязательные криптографические поля, правила присутствия и непустоты этих полей (и base64-формата/длин nonce при необходимости) должны быть реализованы в логике handshake-аутентификации (а при соответствующем решении — и ужесточены в валидаторе). На G-1 никакой криптографической проверки этих полей нет по замыслу плана.
- **Расхождение в тексте замечания про класс владельца `Capabilities`:** в задании упоминался `PilHelloPayload.Capabilities`, тогда как C.3 размещает `Capabilities` в `AdapterRegistrationPayload`. Мы не переносили поле в `PilHelloPayload` (сохранили контракт C.3 и запрет менять состав DTO) и применили ожидаемую неинициализируемую опциональность к `AdapterRegistrationPayload.Capabilities`. Если пользователь фактически хотел добавить отдельное поле `Capabilities` и в `PilHelloPayload` — для этого потребуется отдельное явное изменение спецификации C.3 (сейчас это было бы выходом за контракт и вне «не менять состав DTO без необходимости»). Обычное прочтение замечания — опечатка в имени класса, поведение устранено правильно.
- **Правило необязательных GUID-полей:** при явно переданном `""` в необязательном GUID-поле (`AdapterId`/`BridgeInstanceId`/`HostSessionId`) сообщение отклоняется (`InvalidPayload`), потому что заданная ссылка должна быть валидной GUID-строкой, а отсутствие выражается `null` или отсутствием ключа. Это явно задокументировано и покрыто тестами. Если нужно считать `""` эквивалентом `null` для необязательных GUID — это отдельное уточнение семантики, сейчас не вводилось (задание §4 требует отклонять пустые значения при GUID-проверке и проверяет формат).
- **Отложенные решения из плана (не входят в G-1):** точные форматы, размеры полей и параметры handshake — до реализации G-4/G-5 (по `OQ-V1-03`); реальный Pairing отложен (`OQ-V1-04`), реальные записи Adapter создаются/отзываются только через утверждённый Pairing; источник пути к Bridge для штатного (не тестового) запуска отложен (`OQ-V1-07`); `G-4…G-6` по-прежнему **не разрешены** к реализации до проверки G-1…G-3 и отдельного разрешения; `G-7` запрещён до выполнения своих трёх условий и отдельного разрешения.
- **Внешнее изменение среды SDK:** среда сборки изменилась снаружи во время задачи (Visual Studio Installer перевёл системный SDK с `10.0.401` на `11.0.101`, runtime `net10` — с `10.0.12` на `10.0.16`). Целевой `TargetFramework` проектов (`netstandard2.0` для Contracts, `net10.0` для runner) и граф ссылок не менялись; сборка и все тесты успешно выполнены на актуальном после установщика SDK/рантайме. Если установщик продолжит модифицировать `C:\Program Files\dotnet` после нашего прогона, окружение следующих сборок может потребовать повторной проверки.
- **Ограничение покрытия рантаймов:** runner выполнялся на .NET (`net10.0`), Contracts скомпилирован под `netstandard2.0`. Отдельный прогон тестов на исполняющей среде .NET Framework 4.8 (`net48`) в рамках этой задачи не запускался (использованные API — `Guid.TryParse`, `DataContractJsonSerializer` с `IsRequired` и базовые коллекции — присутствуют в `netstandard2.0` и доступны в .NET Framework 4.8, но фактический запуск под .NET 4.8 не заявляется как проведённый).
- **Персистентный реестр операций и реконсиляция `AC-01` и Fail-Closed:** не ослаблены — эта задача вообще не меняет правила операций и хранения (они не входят в Contracts G-1). Требование реализации персистентного учёта и реконсиляции до разрешения первой изменяющей CAD-команды и запрет автоматического повтора остаются в силе.

## 9. Итоговый `git status` и итог `git diff`

- Ветка: `main`, локальный `HEAD = 590c04fbc53184437d6603f669059401dd1ecf0f` (не менялся с начала задачи — новых коммитов мной нет).
- `git diff --cached` — пуст (индекс не тронут).
- Изменены относительно `HEAD` ровно 4 tracked-файла: три разрешённых файла кода/тестов (`PilPayloads.cs`, `PilMessageCodec.cs`, `Program.cs` runner) и файл отчёта `Report_G-1 - Contracts и DTO.md`. Untracked-файлов нет (сборочные `bin`/`obj` покрыты `.gitignore`).

Вывод `git status --short --untracked-files=all` после записи отчёта:

```text
 M "Report_G-1 - Contracts и DTO.md"
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs
 M src/SolidPilot.Contracts/Pil/PilMessageCodec.cs
 M src/SolidPilot.Contracts/Pil/PilPayloads.cs
```

**Остановка:** выполнение остановлено после исправлений и обновления отчёта. Переход к G-2, G-3 или следующим этапам, Pairing, подключение к SOLIDWORKS и реальные CAD-операции **не выполняются**. Окончательная приёмка G-1 остаётся за пользователем.
