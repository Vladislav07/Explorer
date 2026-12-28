# Отчёт по подэтапу G-1 — Contracts и DTO

**Дата:** 28.12.2026.

## Примечание об имени файла отчёта
В задании было указано имя `Report_G-1: Contracts и DTO.md`. В Windows (NTFS) символ `:` недопустим как обычный символ имени файла — обращение по пути с `:` приводит к созданию скрытого Alternate Data Stream (`Report_G-1` без расширения с альтернативным потоком данных), который не отображается как отдельный файл в обычном списке каталога и не виден Git как файл отчёта. Поэтому отчёт сохранён в корне репозитория под именем без недопустимого символа: **`Report_G-1 - Contracts и DTO.md`** (двоеточие заменено на пробел-дефис-пробел). Создание ADS-файла не выполнялось.

## 1. Предварительная проверка (выполнена до изменения файлов)
- **Фактический корень локального репозитория:** `C:/Users/v.belov/source_work/SwPilot/work` (получен через `git rev-parse --show-toplevel`).
- **Локальная ветка:** `main`.
- **Локальный `HEAD` на старте:** `9a546dc369739bf822b4e41fd054c6ee0bd83a71` (коммит пользователя `9a546dc Foundation_1`).
- **Применимые `CLAUDE.md`:** `C:\Users\v.belov\source_work\SwPilot\work\CLAUDE.md` (в родительских папках выше `work` отдельного `CLAUDE.md` нет — проверено ранее; глобальный пользовательский учтён). Сам файл `CLAUDE.md` не менялся (`SHA-256` совпадает). Раздел 5 `CLAUDE.md` относит SOLIDWORKS API и CAD-операции за пределы v0.1 «unless separately authorized» — пользователь дал отдельное прямое разрешение на G-1, при этом G-1 физически не содержит ни SOLIDWORKS API, ни COM, ни исполнения CAD-команд (только сериализуемые DTO и кодек JSON). Поэтому противоречия между планом, `CLAUDE.md` и исходным кодом, требующего остановки до изменения файлов, не возникло.
- **Существующие изменения на старте:** локальный `git status` был полностью чистым — **0 предсуществовавших изменённых файлов, 0 untracked-файлов** (пользователь предварительно закоммитил все предыдущие правки и файлы). Примечание к раннему вопросу об откате: пользователь сначала написал «откат», затем отменил его словами «откатывать ничего не надо» и «действуй по последнему промту». К моменту ошибочного `git restore` дерево уже было чистым (`HEAD` уже содержал правки), поэтому `git restore` ничего не откатил и ничего не изменил — это подтверждено последующим коммитом и состоянием файлов пользователя.
- **Структура `SolidPilot.Contracts.csproj`:** SDK-style (`<Project Sdk="Microsoft.NET.Sdk">`), `TargetFramework=netstandard2.0`, `LangVersion=7.3`, `ImplicitUsings=disable`, `Nullable=disable`, без ссылок на проекты и без NuGet-пакетов. Новые `.cs` файлы подхватываются автоматически через стандартный globbing.
- **Соглашения кодирования и существующие IPC-контракты:** прочитаны `IpcDefaults.cs`, `IpcEnvelope.cs`, `IpcFraming.cs`, `IpcProtocolException.cs`, `IpcMessageTypes.cs`, `IpcMessageCodec.cs`, `IpcPayloads.cs`, `ChatIpcPayloads.cs`. Сохранены стиль пространств имён, `public static class` для констант и `public sealed class` с `get; set;` и `[DataContract]`/`[DataMember(Order = N, EmitDefaultValue = false)]` для DTO, строковые константы вместо `enum`, `DataContractJsonSerializer` и `UTF8Encoding(false)` (UTF-8 без BOM).
- **План V1:** прочитаны раздел C целиком (C.1–C.7) и раздел G (общие правила и подэтап G-1).

## 2. Перечень созданных файлов

### Основные файлы контрактов (ровно 3 новых файла, как требует задание)
1. `src/SolidPilot.Contracts/Pil/PilProtocol.cs`
2. `src/SolidPilot.Contracts/Pil/PilPayloads.cs`
3. `src/SolidPilot.Contracts/Pil/PilMessageCodec.cs`

### Внешний минимальный консольный тестовый runner (вне `SolidPilot.sln`, без NuGet)
Расположение выбрано по плану (`integrations/solidworks/tests/...`, общие правила G плана V1):
4. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj` — SDK-style консольный проект (`net10.0`, C# `7.3`, `Nullable=disable`, `ImplicitUsings=disable`), **без единого `PackageReference`**, с единственной ссылкой `<ProjectReference Include="..\..\..\..\src\SolidPilot.Contracts\SolidPilot.Contracts.csproj" />`. В `SolidPilot.sln` не добавлялся.
5. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` — тестовый набор в одном `.cs` файле (работает только с `MemoryStream` и массивами `byte[]` в памяти процесса; не создаёт файлов, не открывает процессов, сокетов, Named Pipes, COM, БД или сети).

### Файл отчёта (явно запрошен пользователем)
6. `Report_G-1 - Contracts и DTO.md` — настоящий файл в корне репозитория.

Никакие существующие файлы (`.cs`, `.csproj`, `.sln`, документы) не редактировались.

## 3. Краткое описание контрактов и DTO

Все новые типы находятся в пространстве имён `SolidPilot.Contracts.Pil` и совместимы с C# 7.3 и `netstandard2.0` (без nullable reference типов `string?`, records, `init`-свойств).

### `PilProtocol.cs` — статические классы констант и предикаты
- **`PilProtocol`:** `ProtocolVersion = 1` (отдельная константа от `IpcDefaults.ProtocolVersion`), `HostBridgePipeName = "SolidPilot.ApplicationHost.bridge.v1"`, `SwAddInPipeName = "SolidPilot.Pil.SwAddIn.v1"`, `PreAuthTimeoutSeconds = 10`, `DefaultCommandTimeoutSeconds = 30` (значение-пример из таблицы C.3, помечено как настраиваемая константа плана).
- **`PilMessageTypes`:** закрытый набор из **14** строковых типов сообщений — по одному типу конверта на каждый конкретный DTO, потому что кодек сопоставляет `MessageType` → ровно один тип DTO:
  - handshake: `PilHello`, `PilChallenge`, `PilAuthResponse`, `PilAuthResult`;
  - регистрация и состояние: `AdapterRegistration`, `AdapterRegistrationResult`, `AdapterConnectionState`;
  - пинг и статус: `PilPing` (запрос `PilPingRequestPayload`), `PilPingResponse` (ответ `PilPingResponsePayload`), `PilGetCadStatus` (запрос `PilGetCadStatusRequestPayload`), `PilGetCadStatusResponse` (ответ `PilGetCadStatusResponsePayload` — имя указано прямо в списке C.3 плана);
  - отмена, события и ошибки: `PilCancelOperation`, `PilLinkEvent`, `PilError`.
  - Методы и константы:
    - `IsKnown(string)` — строго закрытый `switch` по 14 типам (не использует `IpcMessageTypes`);
    - `GetAll()` — возвращает копию массива всех 14 строковых типов (удобно для перечисления в тестах);
    - `IsPreAuthAllowed(string)` — возвращает `true` **строго только** для `PilHello` и `PilAuthResponse` (клиентские сообщения до аутентификации, по прямому требованию задания §4);
    - `IsPreAuthServerResponse(string)` — отдельный предикат для серверных ответов этапа `PreAuth` (`PilChallenge`, `PilAuthResult`, `PilError`) — отделён от `IsPreAuthAllowed`, чтобы не расширять клиентский белый список двух типов, учитывая строку C.3 о серверных ответах в `PreAuth`;
    - константы четырёх направлений плеч `DirectionHostToBridge` (`HostToBridge`), `DirectionBridgeToHost` (`BridgeToHost`), `DirectionBridgeToAddIn` (`BridgeToAddIn`), `DirectionAddInToBridge` (`AddInToBridge`) и метод таблицы допустимых направлений **`IsDirectionAllowed(string messageType, string direction)`**. Таблица направлений реализует правила C.3: `PilHello`/`PilAuthResponse` — только клиент→сервер (`BridgeToHost`, `BridgeToAddIn`, так как Bridge — клиент pipe на обоих плечах по плану B.2); `PilChallenge`/`PilAuthResult` — только сервер→клиент; `AdapterRegistration` — только `BridgeToHost`, `AdapterRegistrationResult` — только `HostToBridge`; `PilGetCadStatus` и `PilCancelOperation` — только `HostToBridge` и `BridgeToAddIn` (никогда AddIn→Bridge или Bridge→Host как команды от AddIn); `PilGetCadStatusResponse` — только `AddInToBridge` и `BridgeToHost`; `PilPing` — к цели (`HostToBridge`, `BridgeToAddIn`), `PilPingResponse` — обратно (`BridgeToHost`, `AddInToBridge`); `AdapterConnectionState` — на плече T1 в обе стороны; `PilLinkEvent` — `BridgeToAddIn`, `BridgeToHost` и штатное уведомление закрытия `HostToBridge`; `PilError` — в обе стороны на обоих плечах. Неизвестный `MessageType` или неизвестное направление всегда дают `false`.
- **`PilErrorCodes`:** закрытый набор строковых кодов ошибок. Коды фрейминга/валидации (`InvalidFrameLength`, `FrameTooLarge`, `UnknownMessageType`, `InvalidPayload`, `PayloadTypeMismatch`, `UnsupportedProtocolVersion`, `InvalidEnvelope`, `MalformedMessage`) имеют те же строковые значения, что и `IpcErrorCodes` (чтобы ошибки `IpcFraming` сопоставлялись напрямую). Добавлены специфичные коды плана: `PreAuthRequired`, `AuthFailed`, `PairingRequired`, `PairingGrantInvalid`, `PairingGrantExpired`, `AdapterAlreadyConnected`, `AdapterInstanceMismatch`, `AdapterNotReady`, `PermissionDenied`, `MutatingCommandDenied`, `OperationBusy`, `OperationNotFound`, `OperationTimeout`, `OperationInterrupted`, `DuplicateOperation`, `OperationException`, `StorageUnavailable`, `StateMismatch`, `ContextBlocked`, `ComCallFailed`, `InvalidStateTransition`, `DuplicateRequestId`.
- **`PilOperationStatuses`:** ровно `Completed = "Completed"`, `Cancelled = "Cancelled"`, `Interrupted = "Interrupted"`, `Failed = "Failed"`. Отдельный класс, `OperationOutcomes` (`Succeeded`/`Cancelled`) не тронут и не используется. В комментарии XML и кода прямо указано, что `Failed` и `Interrupted` не исключают частичных изменений модели. Дополнительный маленький предикат `IsTerminal(string)` проверяет только эти 4 терминальных значения.
- **`PilConnectionStates`:** ровно `Disconnected`, `PreAuth`, `Authenticated`, `Registering`, `Ready`, `Suspended`, `Stopping` (7 значений плана C.3), предикат `IsKnown(string)`.

### `PilPayloads.cs` — 14 DTO по таблице C.3
Все классы `public sealed class`, помечены `[DataContract(Namespace = "urn:solidpilot:pil")]`, все свойства имеют явный `Order` в `[DataMember]`, опциональные поля — с `EmitDefaultValue = false`. Поле `IsMutating` отсутствует (проверено и Grep, и рефлексией).

| DTO | Поля (порядок `Order`) |
|---|---|
| `PilHelloPayload` | `AdapterKind`, `AdapterInstanceId`, `ClientNonce`; опционально `AdapterId`, `BridgeInstanceId`, `ClientVersion` |
| `PilChallengePayload` | `AdapterInstanceId`, `ServerNonce`; опционально `ServerProof` |
| `PilAuthResponsePayload` | `AdapterInstanceId`, `ClientProof`; опционально `PairingGrant` |
| `PilAuthResultPayload` | `Success` (`bool`), `AdapterInstanceId`, `State`; опционально `AdapterId`, `ErrorCode`, `Message` |
| `AdapterRegistrationPayload` | `AdapterId`, `AdapterInstanceId`, `AdapterKind`, `ContractVersion` (`int`), `BridgeInstanceId`; опционально `Capabilities` (`List<string>`), `PackageVersion`, `CadRevision` |
| `AdapterRegistrationResultPayload` | `Accepted` (`bool`), `AdapterId`, `AdapterInstanceId`, `State`; опционально `HostSessionId`, `ErrorCode`, `Message` |
| `AdapterConnectionStatePayload` | `AdapterId`, `AdapterInstanceId`, `HostLinkState`, `AddInLinkState`, `OverallState`, `TimestampUtc`; опционально `BridgeInstanceId`, `SwRevision`, `ErrorCode` |
| `PilPingRequestPayload` | `Message`; опционально `SenderTimestampUtc` |
| `PilPingResponsePayload` | `Echo`, `ResponderRole`, `RespondedUtc`; опционально `SenderTimestampUtc` |
| `PilGetCadStatusRequestPayload` | `OperationId` (`string` GUID), `IncludeActiveDocument` (`bool`) — только 2 поля, read-only запрос |
| `PilGetCadStatusResponsePayload` | `OperationId`, `Status`, `ModelStateUnknown` (`bool`), `CompletedUtc`; опционально `ErrorCode`, `ErrorMessage`, `SwRevision`, `SwProcessId` (`int?`), `StartupCompleted` (`bool?`), `ActiveDocumentTitle`, `ActiveDocumentKind`, `ActiveDocumentSaveFlag` (`bool?`), `CommandInProgress` (`bool?`), `StartedUtc` |
| `PilCancelOperationPayload` | `OperationId`; опционально `Reason` |
| `PilLinkEventPayload` | `EventKind`, `WhichLink`, `TimestampUtc`; опционально `Reason` |
| `PilErrorPayload` | `ErrorCode`, `Message` (связь с запросом — через `IpcEnvelope.RequestId`) |

### `PilMessageCodec.cs` — типизированный кодек PIL
- Собственный закрытый `Dictionary<string, Type>` (порядковое сравнение `StringComparer.Ordinal`) из 14 пар `MessageType` → DTO.
- Публичные методы:
  - `Create<TPayload>(string messageType, string requestId, TPayload payload)` — проверяет непустой `requestId` (`ArgumentException`), что `messageType` есть в PIL-карте и `IsKnown` (иначе `IpcProtocolException` с `UnknownMessageType`), точное совпадение типа `payload` (иначе `ArgumentException`). Создаёт `IpcEnvelope` с `ProtocolVersion = PilProtocol.ProtocolVersion`, новым `MessageId` (`Guid.NewGuid().ToString("N")`), `ConversationId = null` и сериализованным `Payload` через `DataContractJsonSerializer` в строку UTF-8 (кодируется без BOM при `Encode`).
  - `ValidateEnvelope(IpcEnvelope)` — полностью собственная проверка: `null` → `InvalidEnvelope`; `ProtocolVersion != PilProtocol.ProtocolVersion` → `UnsupportedProtocolVersion`; пустой `MessageId` или пустой `RequestId` → `InvalidEnvelope`; `!PilMessageTypes.IsKnown(envelope.MessageType)` → `UnknownMessageType`. **Не вызывает `IpcMessageCodec.ValidateEnvelope` и не обращается к `IpcMessageTypes`.**
  - `GetPayload<TPayload>(IpcEnvelope)` — вызывает собственный `ValidateEnvelope`, проверяет совпадение `GetPayloadType` с `typeof(TPayload)` (`PayloadTypeMismatch`), непустоту `Payload` и **начало JSON с символа `{` после пробелов** (корень должен быть JSON-объектом — отклоняет массивы/скаляры), затем десериализует `DataContractJsonSerializer` (`typeof(TPayload)`), оборачивая ошибки чтения в `IpcProtocolException` `InvalidPayload` (без `OutOfMemoryException` глушения — оно не перехватывается).
  - `GetPayloadType(string messageType)` — возвращает тип DTO из PIL-карты или `null` (только чтение карты).
  - `Encode(IpcEnvelope)` и `DecodeEnvelope(byte[])` — используют `IpcMessageCodec.Encode`/`DecodeEnvelope`, которые работают только с конвертом `IpcEnvelope` и **не вызывают проверку типов сообщений UI IPC** (проверено по коду и тестами: конверт `PilPing` сериализуется/десериализуется и принимается нашей валидацией, но отклоняется старым `IpcMessageCodec.ValidateEnvelope`).

## 4. Результаты сборки (фактически выполненные команды)

Все команды сборки выполнялись **по пути к конкретному `.csproj`** (никогда по `SolidPilot.sln`), с переменными `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_NOLOGO=1`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1` и без скачивания пакетов (использовался локальный кэш NuGet `netstandard.library 2.0.3` и установленные targeting packs SDK):

1. Сборка Contracts (команда задания §7.1):
   `dotnet build src/SolidPilot.Contracts/SolidPilot.Contracts.csproj -c Release` (и финальная пересборка `--no-restore` после правки файлов)
   - Результат: **Сборка успешно завершена**, **Предупреждений: 0, Ошибок: 0**, exit code **0**.
   - Выход: `src/SolidPilot.Contracts/bin/Release/netstandard2.0/SolidPilot.Contracts.dll`.
2. Сборка внешнего runner (команда задания §7.2):
   `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release` (финальная пересборка `--no-restore`)
   - Результат: **Сборка успешно завершена**, **Предупреждений: 0, Ошибок: 0**, exit code **0**.
   - Выход: `integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe` (+ `.dll`).
3. Проверка состава ссылок runner: в `.csproj` runner присутствует единственный `ProjectReference` на `SolidPilot.Contracts.csproj` и **ноль** `PackageReference`. В `project.assets.json` runner массив ключей `libraries` (и целевой секции `targets.net10.0`) состоит ровно из одного элемента — `SolidPilot.Contracts/1.0.0`: ни одного NuGet-пакета в графе зависимостей нет (проверено чтением JSON после restore).
4. Сборочные каталоги `bin` и `obj` проверены через `git check-ignore` — все игнорируются существующим `.gitignore` и не попадают в `git status`.

## 5. Результаты тестов (процесс запускался фактически)

Тесты запускались выполнением собранного исполняемого файла `integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe`. Все тесты работают исключительно в памяти процесса (`MemoryStream`, `byte[]` и собственный `ChunkedReadStream` над массивом `byte[]`). Внешних процессов, файлов тестов, Named Pipes, сокетов, COM, SQLite или обращений к Credential Manager в коде runner нет.

### Финальный прогон (после всех правок — код и комментарии идентичны финальным файлам)
- **Exit code:** `0`
- **Итог:** **Passed = 931, Failed = 0, Total = 931**

| № | Набор тестов (группа) | Passed | Failed | Что проверяется |
|---|---|---|---|---|
| 1 | Registry and separation from UI IPC types | 100 | 0 | Ровно 14 типов PIL, уникальность, `IsKnown` true в PIL и **false** для каждого из 14 в `IpcMessageTypes.IsKnown`; неизвестные и UI-типы не проходят `IsKnown`; 14 уникальных DTO в карте кодека |
| 2 | PreAuth whitelist (`IsPreAuthAllowed`) | 33 | 0 | `IsPreAuthAllowed` истинен только для `PilHello` и `PilAuthResponse` и ложен для остальных 12 типов PIL и явно перечисленных `PilGetCadStatus`, `AdapterRegistration`, `HostShutdownRequest`, `SetApiKeyRequest`, `ChatCompletionRequest`, пустых/null; отдельная проверка серверных ответов `PreAuth` |
| 3 | Direction tables (`IsDirectionAllowed`) | 91 | 0 | Корректность таблиц направлений на 4 плечах и запрет неверных направлений: запрет команд (`PilGetCadStatus`, `PilCancelOperation`) от AddIn/в сторону от Host; `AdapterRegistration` только `BridgeToHost`, результат только `HostToBridge`; правила handshake направлений клиент↔сервер; запрет неизвестных направлений и UI типов |
| 4 | Status and state constants | 50 | 0 | Точные строки `Completed`/`Cancelled`/`Interrupted`/`Failed`, отличие от `OperationOutcomes.Succeeded`; константы `PilProtocol`; 7 значений `PilConnectionStates`; уникальность и непустота кодов `PilErrorCodes` и совпадение строк кода `FrameTooLarge` с фреймингом |
| 5 | Structural DTO invariants | 320 | 0 | Рефлексией проверено: ровно 14 `DataContract` классов в `SolidPilot.Contracts.Pil` с namespace `urn:solidpilot:pil`, все `sealed`, уникальные `Order` в `[DataMember]`, **ни одного свойства `IsMutating`** и ни одного свойства с типами из `SolidWorks`/`Pipes`/`Sqlite`/`System.Data`/`Newtonsoft`; ссылки сборки Contracts только на BCL |
| 6 | DTO serialization round-trips | 250 | 0 | Round-trip всех **14 DTO** через `Create → Encode → IpcFraming → DecodeEnvelope → ValidateEnvelope → GetPayload` с рефлексивным сравнением каждого поля: кириллица, кавычки, апострофы, `\n`, `\r\n`, табы, служебные символы, суррогатные пары/юникод (`😀漢字🚀`); `bool?` и `int?` в значениях `null`, `true`/`false`, `0`, положительные и отрицательные числа; `""` пустые строки не теряются; отсутствие UTF-8 BOM; отсутствие опциональных null-полей в JSON |
| 7 | PilMessageCodec independence and negative validation | 34 | 0 | **Валидный `PilPing` принимается `PilMessageCodec` и отклоняется старым `IpcMessageCodec` (`UnknownMessageType`), после чего PIL-кодек продолжает принимать его**; обратная изоляция (UI `PingRequest`/`HostShutdownRequest` отклоняются PIL-кодеком); отказ null конверта, неверной версии протокола, пустых `MessageId`/`RequestId`/`MessageType`; `PayloadTypeMismatch`; `InvalidPayload` для null/пустых/битых JSON, массивов `[1,2,3]`, чисел `123` и строкового значения там, где ожидается `bool` |
| 8 | Framing `IpcFraming` in-memory cases | 53 | 0 | Дробное чтение заголовка и тела кусками по 1, 2, 3, 7 и 13 байт (включая кадр ~64 КБ); два кадра подряд в одном потоке + EOF; чистый EOF на пустом потоке (`null`); обрыв заголовка на 1/2/3 байтах (`IOException`); обрыв тела с 0/5/19 байтами из 20 (`IOException`); длина `0` (`InvalidFrameLength`); длины свыше 1 MiB (`MaxMessageBytes+1`, 10 МБ, `int.MaxValue` и `uint.MaxValue = 4 294 967 295`) отклоняются как `FrameTooLarge` **до выделения тела** (проверено измерением `GC.GetAllocatedBytesForCurrentThread()` — выделение меньше 64 КБ); принятие ровно `MaxMessageBytes` (1 MiB) и целостность данных; `WriteFrameAsync` отклоняет > 1 MiB; неверная версия протокола после чтения кадра из потока; несовпадение типа payload после чтения кадра из потока (`PayloadTypeMismatch` и `InvalidPayload`) |
| **ИТОГО** | | **931** | **0** | |

### Честная запись о промежуточном прогоне и устранённых причинах (не скрывалось)
- Первый запуск runner после первой сборки завершился с **exit code 1** (тесты в группах 1–5 прошли, были сбои в группах 6 и 7). Причины были выяснены и не маскировались:
  1. **Ошибка в коде самого теста:** вспомогательная проверка `RoundTrip` требовала присутствия строки namespace `urn:...` в тексте JSON конверта, однако `DataContractJsonSerializer` для простых неполиморфных DTO не вставляет namespace в JSON. Проверка в тесте исправлена на содержательную — строгая валидность UTF-8 без BOM, корень JSON-объекта `{` и наличие `RequestId`/`MessageType` в JSON.
  2. **Реальное поведение `DataContractJsonSerializer`:** при чтении JSON-массива `[1,2,3]` как класса DTO сериализатор не выбросил исключение (вернул объект вместо ошибки формата). В производственный метод `PilMessageCodec.GetPayload` (разрешённый файл `PilMessageCodec.cs`) добавлена структурная проверка корня JSON-объекта (`TrimStart()[0] == '{'`), после чего массивы и скаляры надёжно отклоняются с кодом `InvalidPayload`.
- Дополнительно убрано слово `IsMutating` из поясняющего комментария в `PilPayloads.cs`, чтобы любой прямой Grep по папке `Pil` не находил этого слова даже в комментарии. После правок выполнена полная пересборка обоих проектов (`0` ошибок, `0` предупреждений) и повторный прогон — **931 из 931 passed, 0 failed**.

## 6. Подтверждение неизменности существующих файлов и проектов

Проверено вычислением SHA-256 файлов после реализации и сравнением с хэшами, снятыми до начала работы:
- **`SolidPilot.sln` и все 4 `.csproj` побайтово не изменились** (SHA-256 ниже — точно совпадают с хэшами до начала G-1):

| Файл | SHA-256 (до = после) |
|---|---|
| `SolidPilot.sln` | `d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4` |
| `src/SolidPilot.Contracts/SolidPilot.Contracts.csproj` | `b0eb7f2f0253dcc94b1cf3c073ca94c3705009d53ef1727b7fe77c4cc1d61619` |
| `src/SolidPilot.Core/SolidPilot.Core.csproj` | `9f9f294b3169d61c9c135ed1802f9af8947a28d4fb41ea6eea3c8f4241c80838` |
| `src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj` | `b396e593a5e1e39080a66811985a943d3cc7742360a7d595ea41545cafb88ac0` |
| `src/SolidPilot.UI/SolidPilot.UI.csproj` | `bd1aa849a77f6214125f44e3545a3480083c677794463edf76de3e2c3c4b9e92` |

- **Все 47 ранее существовавших `.cs` файлов в `src/` не изменены:** объединённая контрольная сумма SHA-256 списка «путь + хэш» по этим 47 файлам совпадает с исходной (`d8077ef6fffb4d47520de8be677a84b000b7f8bb6f1c36443f4fd486ed0fc08f`).
- **Все 249 ранее существовавших не-сборочных файлов рабочей копии** (исходники, документы, управляющие документы, `_reference`, отчёты, `.mcp.json`, `.gitignore` и т.д., вне `bin`/`obj`/`.git`/`.vs`) имеют суммарную контрольную сумму, точно равную контрольной сумме до реализации (`5c020d1545854abb2c026190507fbff9daa9cef28bf3439441ce171d29946b65`) — **0 изменённых, 0 удалённых старых файлов**.
- `CLAUDE.md` не изменён: SHA-256 `e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef` до и после совпадает.
- Проверка Grep по новой папке `src/SolidPilot.Contracts/Pil` на паттерны `SolidWorks|InteropServices|Marshal|System\.IO\.Pipes|Sqlite|IsMutating|Newtonsoft` — **0 совпадений** (критерий 5 плана G-1 подтверждён напрямую Grep).
- **Запреты соблюдены:** не запускались SOLIDWORKS, COM, Pairing, секреты/HMAC не реализовывались, Credential Manager и пользовательская SQLite не открывались, `Program.cs` и UI IPC не менялись, G-2/G-3 не начинались. GitHub и удалённые Git-операции (`fetch`/`pull`/`push`) не использовались.

## 7. Сопоставление факта с каждым критерием G-1 (план и задание §5/§7)

| Критерий | Статус | Доказательство / фактический результат |
|---|---|---|
| 1. Успешная сборка Contracts и внешнего runner без новых NuGet-пакетов и без изменения `.sln` | **Выполнен** | Обе сборки `dotnet build <конкретный .csproj> -c Release` завершились с exit code `0`, 0 ошибок, 0 предупреждений; новых NuGet-пакетов нет; SHA-256 `.sln` и 4 `.csproj` побайтово равны начальным |
| 2. Для каждого типа из `PilMessageTypes` проверено `IsKnown == true` и `IpcMessageTypes.IsKnown(...) == false` | **Выполнен** | Проверено циклом для всех 14 типов в группе 1 (`Passed = 100` с учётом уникальности и наличия маппингов) |
| 3. В `PreAuth` проходят только `PilHello` и `PilAuthResponse` (явный запрет `PilGetCadStatus`, `AdapterRegistration`, `HostShutdownRequest`, `SetApiKeyRequest`, `ChatCompletionRequest`) | **Выполнен** | `IsPreAuthAllowed` возвращает `true` только для этих двух типов; все явно перечисленные запрещённые и 12 остальных PIL типов дают `false` (группа 2, `Passed = 33, Failed = 0`) |
| 4. Все DTO сериализуются/десериализуются через `PilMessageCodec` (`DataContractJsonSerializer`, UTF-8 без BOM) с сохранением строк, кириллицы, кавычек, переносов строк, спецсимволов и `bool?`/`int?`; статусы побуквенно равны `Completed`/`Cancelled`/`Interrupted`/`Failed` и не совпадают с `OperationOutcomes.Succeeded` | **Выполнен** | Группа 4 (`50/50`) проверила побуквенные значения статусов и отличие от `Succeeded`; группа 6 (`250/250`) проверила round-trip всех 14 DTO со всеми требуемыми строками, юникодом, nullable значениями (`null`, `0`, `false`, `true`, отрицательные) и отсутствием BOM (проверка первых 3 байтов + строгий `UTF8Encoding(false, true)`) |
| 5. В исходниках `src/SolidPilot.Contracts/` отсутствуют ссылки на `SolidWorks`, COM, `System.IO.Pipes` и `Microsoft.Data.Sqlite` (проверка Grep) | **Выполнен** | Grep по новой папке `Pil` на `SolidWorks`, `InteropServices`, `Marshal`, `System.IO.Pipes`, `Sqlite` (а также `IsMutating`/`Newtonsoft`) — 0 совпадений; рефлексивная проверка сборки в группе 5 подтвердила отсутствие запрещённых ссылочных сборок и типов свойств |
| Задание §4: `PilProtocol`, закрытый `PilMessageTypes`, `PilErrorCodes`, `PilOperationStatuses`, `PilConnectionStates`, DTO по таблицам C, `IsPreAuthAllowed`, таблицы допустимых направлений, типизированный `PilMessageCodec` без старого UI кодека для проверки PIL, структурные поля handshake и `PairingGrant` | **Выполнен** | Все перечисленные типы и предикаты реализованы в трёх файлах `Pil/`; отдельные `IsPreAuthAllowed` (строго 2 типа) и таблица направлений `IsDirectionAllowed`; проверка кодека на независимость от старого UI кодека пройдена |
| Задание §5.5–5.6 и G-1: тест валидного `PilPing` через PIL-кодек без передачи на проверку старому UI IPC кодеку; все 7 сценариев framing + версия протокола + несовпадение типа payload | **Выполнен** | Группа 7 специально проверяет принятие `PilPing` нашим кодеком и `UnknownMessageType` в старом `IpcMessageCodec.ValidateEnvelope` на тех же байтах конверта; группа 8 покрывает все перечисленные случаи фрейминга, включая отсутствие большого выделения памяти при сверхлимитной длине и оба варианта несовпадения типа/формата payload (`PayloadTypeMismatch` и `InvalidPayload`) |
| Задание §6: жёсткие запреты на изменения существующих файлов, коммиты, G-2/G-3, SOLIDWORKS/COM/Pairing | **Выполнено** | Изменены только новые разрешённые файлы (все существующие tracked файлы не изменены — `git diff` и `git diff --cached` пусты), коммиты не создавались, G-2 и G-3 не начинались |

## 8. Итоговый `git status` и состояние Git

Ветка: `main`. Локальный `HEAD` после работы: `9a546dc369739bf822b4e41fd054c6ee0bd83a71` (не менялся — коммитов я не создавал).
Команды проверки: `git diff` (tracked) — **пустой**; `git diff --cached` — **пустой** (ничего не добавлено в индекс).

Вывод `git status --short --untracked-files=all` после записи отчёта:

```text
?? "Report_G-1 - Contracts и DTO.md"
?? integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj
?? integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs
?? src/SolidPilot.Contracts/Pil/PilMessageCodec.cs
?? src/SolidPilot.Contracts/Pil/PilPayloads.cs
?? src/SolidPilot.Contracts/Pil/PilProtocol.cs
```

## 9. Известные ограничения и невыполненные критерии

- **Невыполненных критериев G-1 нет.** Все критерии плана G-1 и пункты §5/§7 задания фактически проверены и выполнены.
- Известные ограничения по объёму самого G-1 (следующие этапы, а не дефекты G-1):
  - Точные размеры полей, форматы и параметры handshake намеренно **не зашиты** в константы/валидацию G-1 — согласно решению `OQ-V1-03` они определяются **до реализации G-4/G-5**. Поэтому `PilMessageCodec.ValidateEnvelope` проверяет структуру конверта, версию, белый список типов, а `GetPayload` — тип DTO, JSON-объект и десериализацию (но не криптографические длины `nonce`/`proof`).
  - Таблица направлений `IsDirectionAllowed` реализована как проверенная словарная таблица в `Contracts`, но её применение в живом конвейере сессий (`PilBridgeSession`, `AddInPipeServer`) относится к неразрешённым этапам G-4/G-5. В G-1 нет серверов, сессий и процессов.
  - Предикат `IsPreAuthServerResponse` добавлен рядом с `IsPreAuthAllowed` для явного разделения серверных ответов `PreAuth` (`PilChallenge`, `PilAuthResult`, `PilError`) из строки C.3 плана без расширения клиентского белого списка `IsPreAuthAllowed` из двух типов. При реализации сессий в будущих G-4/G-5 нужно будет применять их к соответствующей стороне.
  - Сообщения пинга и статуса имеют отдельные строковые `MessageType` для запроса и ответа (`PilPing` → `PilPingRequestPayload`, `PilPingResponse` → `PilPingResponsePayload`; `PilGetCadStatus` → запрос, `PilGetCadStatusResponse` → ответ), потому что словарь `MessageType` → `Type` однозначен; имя `PilGetCadStatusResponse` прямо указано в списке типов раздела C.3 плана.
  - Проверка совместимости выполнена сборкой `Contracts` как `netstandard2.0` и исполнением runner на установленном .NET 10 runtime (`net10.0`); отдельный запуск unit-тестов на .NET Framework 4.8 (`net48`) не входил в G-1 и не выполнялся (использованные API — только `netstandard2.0` BCL, присутствующие в .NET 4.8).
  - Имя файла отчёта отличается от строки в задании заменой символа `:` на ` - ` из-за жёсткого ограничения файловой системы NTFS (подробнее в начале отчёта).

**Остановка после G-1:** выполнение остановлено на подэтапе G-1. Переход к G-2, G-3 или другим этапам **не выполняется** — ожидается проверка пользователя и отдельное решение пользователя.
