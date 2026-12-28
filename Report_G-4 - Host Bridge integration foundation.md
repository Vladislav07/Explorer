# Report G-4 — Host Bridge integration foundation

## 1. Исходное состояние ветки и HEAD (§12)

- **Рабочая директория / корень локального репозитория:** `C:/Users/v.belov/source_work/SwPilot/work`
- **Ветка:** `main`
- **Локальный `HEAD` на старте и на завершение:** `6402364590cdc3376f228599ed12c23a02b080d0` (`6402364 G-3`)
- **`git status --short --untracked-files=all` на старте:** пуст (рабочее дерево было чистым — G-3 закоммичен пользователем). Коммитов, `add`, `push`, `merge` и любых обращений к GitHub/удалённым Git-репозиториям в этой задаче **не выполнялось**.

## 2. Изученные управляющие документы и исходники (§2.1)

- `CLAUDE.md` (инструкции проекта: локальная работа без GitHub, без коммитов без разрешения, защита секретов/CM/SQLite пользователя/SOLIDWORKS, ограничения по `Program.cs`/проектам до отдельного разрешения).
- `Этап 0. Подготовка Integration Foundation_V1.md` — целиком релевантные разделы: разрешённая граница (строки 25–41), модель угроз и компромиссы `OQ-V1-03`/`OQ-V1-04` (D.1, строки 430–510), жизненный цикл L-Bridge-A и `AC-01` (D.2, строки 560–588), автоматы E.1–E.3 (строки 593–631), карта файлов F.1/F.2 (строки 640–666), раздел **G-4** (строки 989–1019), решения H (строки 1129–1209), разрешения/ограничения (строки 1223–1375).
- Отчёты предыдущих принятых подэтапов: `Report_G-1 - Contracts и DTO.md`, `Report_G-2 - Core policy.md`, `Report_G-2.1 - Core policy hardening.md`, `Report_G-3 - SQLite persistence и fail-closed.md`.
- Фактические исходники (проверены чтением файлов, а не только отчётами):
  - `src/SolidPilot.Contracts/Pil/` (`PilProtocol.cs` — `ProtocolVersion`, `PilMessageTypes` с 14 типами, `IsPreAuthAllowed`, `IsPreAuthServerResponse`, `IsDirectionAllowed`, `PilErrorCodes`, `PilConnectionStates`, `PilOperationStatuses`; `PilPayloads.cs` — все 14 DTO и их фактические поля после G-1.3; `PilMessageCodec.cs` — `ValidateEnvelope`, `GetPayload`, `Create`, `Encode`, `DecodeEnvelope`);
  - `src/SolidPilot.Contracts/Ipc/` (`IpcEnvelope`, `IpcFraming`, `IpcMessageCodec`, `IpcPayloads`, `IpcDefaults`, `IpcProtocolException`);
  - `src/SolidPilot.Core/Integration/` (`PilCommandClassifier`, `PilPermissionPolicy`, `PilSessionOperationRules`, `PilAdapterRecord`, `IAdapterRegistryRepository` и константы статусов Core);
  - `src/SolidPilot.ApplicationHost/` (`Program.cs`, `Ipc/IpcServer.cs`, `Ipc/IpcClientSession.cs`, `Persistence/*` включая `SchemaMigrator` v2 и `SqliteAdapterRegistryRepository` из G-3, `Security/WindowsCredentialStore.cs`, `Diagnostics/DiagnosticLogger.cs`, `Configuration/KimiProviderOptions.cs`, `AI/KimiProvider.cs`).

### Подтверждение разрешения на G-4 и закрытия `OQ-V1-03`
Файл `_V1.md` на диске **не обновлялся с редакции компромиссов**: в его тексте (строки 34, 1000, 1001, 1013) ещё стояли пометки «G-4 пока не разрешён» и «параметры `OQ-V1-03` определяются до G-4». Текущее задание пользователя от 28.12.2026 является **прямым отдельным разрешением пользователя** на выполнение G-4 и **явным решением пользователя о закрытии `OQ-V1-03`** с таблицей параметров в §3 задания (что сам план в строках 1000–1001, 34 предусматривает только от пользователя). По запрету п. 2.3 («не менять управляющие документы») текст `_V1.md` и `CLAUDE.md` **не редактировался** — решение пользователя зафиксировано здесь в отчёте и в коде/тестах G-4.

## 3. Перечень изменённых и добавленных файлов и назначение каждого (§12)

Изменены существующие файлы **только два**:
1. `src/SolidPilot.ApplicationHost/Program.cs` — точечное подключение G-4: разбор дополнительных аргументов `--bridge-pipe` (по умолчанию `PilProtocol.HostBridgePipeName`), `--addin-pipe` (по умолчанию `PilProtocol.SwAddInPipeName`) и `--bridge-exe` (по умолчанию отсутствует); подъём `PilBridgeServer` отдельной фоновой задачей через общий linked `bridgeCts` с `shutdownCts` процесса и **собственным перехватом ошибок** (`RunBridgeIntegrationSafelyAsync` — исключение Bridge-сервера никогда не останавливает UI `IpcServer` и не роняет `Main`, как требует строка 643 F.1); создание `BridgeProcessController` (старт дочернего процесса только при заданном существующем `--bridge-exe`); остановка Bridge (`bridgeCts.Cancel()` и остановка дочернего процесса с ограниченным ожиданием) в `finally` до выхода Host с кодом `0`. `Main` переведён на `async Task<int>` (проект `net10.0`, `LangVersion=latest`). Существующая инициализация `IpcServer`, `KimiProvider` и `ConversationPersistenceService` **не изменена** (только `connManager` вынесен из локальной области `try` в переменную перед `try` для передачи ссылки на `SqliteAdapterRegistryRepository` в `PilBridgeSession`).
2. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` — тесты вне `SolidPilot.sln`: добавлен режим дочернего тестового Bridge-стаба при запуске того же тестового `.exe` с аргументом `--host-pipe` (чтобы не создавать новый `.csproj` — запрет §2.4), тестовые фейки хранилища в памяти и тесты групп 17–21. Все существующие группы 1–16 не изменялись. Файл runner `.csproj` в этой задаче **не менялся** (ссылка на `ApplicationHost.csproj` уже была добавлена на G-3).

Добавлены **7 новых `.cs` файлов** (SDK globbing — `.csproj` не редактировался):

| Новый файл | Назначение |
|---|---|
| `src/SolidPilot.ApplicationHost/Security/AdapterSecretStore.cs` | Интерфейс `IAdapterSecretStore` (асинхронное получение 32-байтного секрета по `AdapterId`), чистый строковый хелпер имён целей `PilAdapterSecretTargets` (`SolidPilot.Pil.Adapter.<AdapterId>`) и чистая функция публичного тестового вектора `PilTestSecretFixture` + генератор CSPRNG 32 байт. **Реализации Windows Credential Manager НЕТ и обращений к CM нет** (прямой запрет §6/§10 задания). В XML-комментарии зафиксирована граница неизоляции CM от процессов того же пользователя (OQ-V1-01). |
| `src/SolidPilot.ApplicationHost/Integration/PilIntegrationException.cs` | Минимальное `PilIntegrationException : Exception` с полем `Code` (по образцу `ConversationPersistenceException`) и закрытый список безопасных строковых кодов `PilIntegrationErrorCodes` (предусмотрен планом F.2, не запрещён заданием). |
| `src/SolidPilot.ApplicationHost/Integration/PilPairingService.cs` | Интерфейс `IPairingConsentProvider` (разделение режимов `TestOnly` и `UserApproved`), `TestOnlyPairingConsentProvider` (жёстко запрещает имена pipe без префикса `SolidPilot.Test.`, никогда не выдаёт `UserApproved`) и `PilPairingService` — **только in-memory модель тестовых грантов** по параметрам OQ-V1-03 (256 бит = 32 байта CSPRNG Base64URL, TTL ровно 5 мин = 300 с, атомарное однократное погашение под блокировкой, инжектируемые часы для проверки TTL без ожидания). **Не хранит ссылку на `IAdapterRegistryRepository` и физически не может писать в `PilAdapters`. Реальное Pairing и реальная выдача грантов пользователю НЕ реализованы.** |
| `src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs` | Криптографические примитивы `PilCryptoPrimitives` (Base64URL каноническое кодирование/декодирование без padding, 32-байтные CSPRNG nonce, HMAC-SHA256 32 байта с доменной/назначенческой привязкой и постоянным временем сравнения через `CryptographicOperations.FixedTimeEquals`, HKDF-SHA256 RFC 5869 для 32-байтного сессионного ключа), серверная логика `PilHandshakeService` (`ValidateHelloEnvelope`, `BuildChallenge` с выдачей свежего `ServerNonce` и `ServerProof`, `VerifyAuthResponseAsync` с проверкой совпадения `AdapterInstanceId`, отказом от `PairingGrant` на проводе и проверкой `ClientProof`). Внутри того же файла — `internal` тестовый `PilTestFixtureSecretStore` (доступен `Program.cs` только при `SolidPilot.Test.*` имени pipe). |
| `src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs` | Сессия одного подключения Bridge на стороне Host (плечо T1) поверх `IpcFraming` и `PilMessageCodec`: автомат `PreAuth` → `Authenticated` → `Registering` → `Ready`, терминальный `Disconnected`; `PreAuth`-таймаут; проверки `ValidateEnvelope` и таблицы направлений `IsDirectionAllowed(..., BridgeToHost)`; проверка доверия `Active` в `IAdapterRegistryRepository` **до выдачи `Authenticated`** (строка 547 плана) и повторно **перед `Ready`** с Fail-Closed при ошибке SQLite; проверка `IPairingConsentProvider` (`TestOnly` на тестовых pipe, иначе требуется `UserApproved`, которого в боевом режиме нет); проверка совпадения `AdapterId`/`AdapterInstanceId`/`BridgeInstanceId` между handshake и `AdapterRegistration`, `ContractVersion` и `Capabilities`. Методы Host-инициированных диагностических команд (`GetCadStatusAsync`, `PingBridgeAsync`) с вызовом `Core.PilPermissionPolicy` по свежей записи адаптера и хранением активных операций **только в памяти** через `PilSessionOperationRules` (без SQLite и без класса `PilOperationCoordinator`). Очистка в `finally` с идемпотентным переводом незавершённых операций в `Interrupted`, отменой их `OperationCts` и закрытием `Stream` для разблокировки чтения. Здесь же находится `PilSessionSequenceGuard` (строгий монотонный 64-битный счётчик отдельно для каждого направления). |
| `src/SolidPilot.ApplicationHost/Integration/PilBridgeServer.cs` | Выделенный Named Pipe сервер на отдельном имени: `PipeOptions.Asynchronous \| PipeOptions.CurrentUserOnly`, `maxNumberOfServerInstances = 1`, последовательный цикл принятия с ограниченным числом повторов создания pipe при занятом имени (не блокирует чат), `Shutdown`-регистрация для немедленной разблокировки ожидания подключения/чтения при отмене, изоляция ошибок одной сессии (сервер продолжает слушать для следующего подключения). Вспомогательный барьер чтения PID клиента pipe (`GetNamedPipeClientProcessId`) и опциональной проверки пути образа процесса клиента (`QueryFullProcessImageNameW`) — только дополнительно к ACL и HMAC, никогда не вместо них. |
| `src/SolidPilot.ApplicationHost/Integration/BridgeProcessController.cs` | Управление дочерним процессом Bridge по модели **`L-Bridge-A`** внутри Host: старт ровно одного процесса (`Interlocked` защита от повторного старта) только если явно передан существующий файл exe и переданы штатные аргументы `--host-pipe`/`--addin-pipe` (по E.1). **Никаких автоперезапусков при падении (`RestartCount` всегда 0).** Остановка только собственного сохранённого дочернего PID: сначала закрытие stdin (EOF-сигнал) и ожидание до 5 с, затем `Kill()` только этого PID с ограниченным ожиданием. Идемпотентный `StopAsync`/`Dispose`, не выбрасывающий ошибок при завершении Host. |

**Не менялись (проверено `git diff` и SHA-256):** `SolidPilot.sln`, все 4 `.csproj` основных проектов и `.csproj` runner, весь `SolidPilot.Contracts`, весь `SolidPilot.Core`, весь `SolidPilot.UI`, `SolidPilot.ApplicationHost/Ipc/*`, `Persistence/*` (схема SQLite v2 и `SqliteAdapterRegistryRepository` из G-3), `Security/WindowsCredentialStore.cs`, `kimi-settings.json` в исходниках/конфигурации, `CLAUDE.md` и оба плана `.md`. Новых проектов и NuGet-пакетов не добавлено.

## 4. Описание архитектуры каркаса и схема взаимодействия (§12, §5)

```text
Test Runner (Pil.G1.Contracts.Tests, вне Solution)
  ├── выступает тестовым клиентом UI pipe (только PingRequest / HostShutdownRequest к тестовому UI pipe)
  ├── выступает скриптовым клиентом Bridge на Named Pipe (негативные и протокольные сценарии T1)
  └── запускает дочерний тестовый Host: SolidPilot.ApplicationHost.exe
        ├── аргументы: --pipe SolidPilot.Test.UI.<guid> --bridge-pipe SolidPilot.Test.Bridge.<guid>
        │             [--bridge-exe <путь> — только от тестового runner]
        ├── окружение процесса: SOLIDPILOT_DB_PATH = новый файл в новом GUID-каталоге %TEMP% (схема SQLite v2)
        ├── UI IpcServer (не изменён) ← Named Pipe UI (CurrentUserOnly) → PingRequest / HostShutdownRequest
        └── PilBridgeServer (новый) ← Named Pipe T1 (CurrentUserOnly, max 1 instance) ← Bridge / test client
                    └── PilBridgeSession: PreAuth → Authenticated → Registering → Ready / Disconnected
                          ├── PilHandshakeService (HMAC-SHA256, ServerNonce/ServerProof, ClientProof)
                          ├── Core.PilPermissionPolicy (классификация только внутри Core, Default Deny)
                          └── SqliteAdapterRegistryRepository.GetAdapterAsync (только чтение! Fail-Closed)

Для L-Bridge-A (тест жизненного цикла процесса):
  Host (BridgeProcessController) → Process.Start дочерний тестовый Bridge-стаб (тот же test-runner .exe
  с --host-pipe ... --addin-pipe ...) — Bridge как транспортный посредник; свой PID возвращает через
  PID-marker файл внутри проверенного каталога %TEMP%. Без --bridge-exe ни один Bridge процесс не стартует.

Simulated AddIn (изолированный тестовый двойник в памяти теста, БЕЗ SOLIDWORKS и COM):
  └── получает события линка от тестовой модели (OnSessionReady / OnHostIpcLost); при потере связи сразу
      переходит в Suspended (не принимает операции), пытается отменить свой токен активной операции и оставляет
      исход операции неопределённым до последующей синхронизации (без повтора).
```

**Распределение ответственности (проверено тестами):**
- **Host — единственный центр решений о доверии и разрешениях.** Сессия сама проверяет `AdapterKind`, `ContractVersion`, `Capabilities`, `Active` статус в репозитории, согласие провайдера и выполняет `PilPermissionPolicy.Evaluate` из `Core` с классификацией внутри Core. Присланный от клиента `PilGetCadStatus` или пакет с дополнительными полями не превращает `Deny` в `Allow` (проверено направлениями и C.7 политикой Core в группах 2–14 и G-4).
- **Bridge не классифицирует команды и не решает разрешения.** Серверная сессия принимает от Bridge только сообщения допустимого направления `BridgeToHost` по таблице `PilMessageTypes.IsDirectionAllowed`: `PilHello`, `PilAuthResponse`, `AdapterRegistration`, `AdapterConnectionState`, ответы `PilPingResponse`/`PilGetCadStatusResponse` и служебные `PilLinkEvent`/`PilError`. Попытка Bridge прислать `PilGetCadStatus`, `PilPing` или `PilCancelOperation` (направление `HostToBridge`) отклоняется и закрывает сессию — проверено тестами.
- **Транспортный посредник не может сформировать доверенную регистрацию.** `PilBridgeSession` вызывает у `IAdapterRegistryRepository` **только `GetAdapterAsync`** — методов `SaveAdapterAsync` или `SetAdapterStatusAsync` в сессии, сервере и handshake-сервисе **не вызывается вообще** (проверено счётчиком `WriteCallCount == 0` на фейке репозитория в тестах). Схема таблицы `PilAdapters` из G-3 (5 колонок, без `PilOperations`) не менялась, SQL записей Pairing в боевом смысле не создавалось.

## 5. Описание handshake и криптографической границы (§3, §5, §6 задания, §12)

Реализована последовательность **`PilHello` → `PilChallenge` → `PilAuthResponse` → `PilAuthResult`** и затем **`AdapterRegistration` → `AdapterRegistrationResult` (`Ready`)** с использованием существующих DTO и `PilMessageCodec` (контракты G-1 не изменены):

1. **`PilHello` (Bridge/client → Host, проверяется `IsPreAuthAllowed` и `IsDirectionAllowed`):**
   - Проверяется envelope: `ProtocolVersion == 1`, непустые `MessageId`/`RequestId`, известный PIL `MessageType`.
   - Проверяются поля DTO через `GetPayload<PilHelloPayload>` плюс правила уровня G-4 handshake (сессионный слой — атрибуты DTO G-1 не менялись): `AdapterKind` строго `"solidworks"`; `AdapterInstanceId`, `AdapterId` и `BridgeInstanceId` — канонические lowercase GUID (обязательные для этого handshake на уровне сервиса); `ClientNonce` — обязательная строка канонического **Base64URL без padding**, декодируемая ровно в **32 случайных байта**.
2. **`PilChallenge` (Host → client):**
   - Host генерирует свежий **32-байтный CSPRNG `ServerNonce`** через `RandomNumberGenerator.GetBytes(32)` в Base64URL без padding (43 символа, без `=`/`+`/`/`), проверяя уникальность среди последних выданных `ServerNonce` в `PilHandshakeService`.
   - Host возвращает `AdapterInstanceId` из `PilHello` и `ServerNonce`, а также `ServerProof` — HMAC-SHA256 32 байта (Base64URL) по тестовому секрету адаптера, выданному `IAdapterSecretStore` в памяти. Клиент проверяет `ServerProof` (доказательство, что сервер владеет общим тестовым секретом). При `null`-секретехранилище (не тестовый режим) `ServerProof` не выдаётся.
3. **`PilAuthResponse` (client → Host):**
   - Проверяется `AdapterInstanceId` точным совпадением с `PilHello` (`Ordinal`, иначе `AdapterInstanceMismatch`).
   - Если передан `PairingGrant` на проводе — отклоняется с `PairingGrantInvalid` (реальное погашение/приём грантов на G-4 не реализуется; тестовые гранты проверяются отдельно в `PilPairingService` в памяти).
   - `ClientProof` декодируется строго Base64URL в 32 байта и сравнивается с ожидаемым HMAC-SHA256 через **`CryptographicOperations.FixedTimeEquals`** (постоянное время). При ошибке высылается `PilAuthResult { Success = false, State = "Disconnected", ErrorCode = "AuthFailed", Message = безопасный общий текст }` (без nonce, proof и секретов) и закрывается соединение — перехода в `Authenticated` не происходит.
4. **Проверка доверия и выдача `PilAuthResult` (`Success = true`):**
   - До выдачи `Authenticated` Host читает `GetAdapterAsync(AdapterId)` из репозитория: запись отсутствует, имеет `Revoked` или не `Active` — отказ до `Authenticated`; любая ошибка чтения SQLite (`StorageUnavailable`) — отказ `Fail-Closed` (`StorageUnavailable` в `ErrorCode` результата).
   - При успехе высылается `PilAuthResult { Success = true, State = "Authenticated", AdapterId, AdapterInstanceId }`.
5. **`AdapterRegistration` → `AdapterRegistrationResult` (`Ready`):**
   - Принимается только из состояния `Authenticated` (повторная регистрация в `Ready` отклоняется). Совпадение `AdapterId`, `AdapterInstanceId`, `BridgeInstanceId` с handshake (`Ordinal`), `AdapterKind == "solidworks"`, `ContractVersion == PilProtocol.ProtocolVersion` (1), `Capabilities` либо отсутствует (`null`), либо входит строго в множество Foundation (`"Diagnostic.Ping"`, `"Diagnostic.GetCadStatus"`) — заявка чужих тегов вроде `"Feature.Build"` отклоняется.
   - Повторное чтение репозитория (Fail-Closed при `null`/`Revoked`/ошибке SQLite) и проверка согласия провайдера. В не-TestOnly режиме требуется `UserApproved`, которого по умолчанию нет → `Accepted = false` и закрытие без `Ready`. В тестовом режиме (`SolidPilot.Test.*` и провайдер `TestOnly`) при успешной проверке высылается `Accepted = true`, `State = "Ready"`, свежий канонический `HostSessionId`.

**Точные параметры утверждённого пользователем `OQ-V1-03` (§3) в коде:**
- Алгоритм `HMAC-SHA256`, модель `shared` (один тестовый общий секрет на стороне владельца секрета и проверяющего фикстуры); секрет тестовый — 32 байта (CSPRNG или публичный тестовый вектор для дочернего процесса — см. §13 отклонений); `ClientNonce` и `ServerNonce` — по 32 случайных байта в Base64URL без padding; HMAC — 32 байта в Base64URL без padding.
- **Точный побайтовый вход HMAC** (непрерывная конкатенация полей в поток):
  - строка с 4-байтной LE длиной: домен `"SolidPilot.PIL.Handshake.HMAC.v1"`;
  - строка с длиной: назначение (`"ClientProof"` или `"ServerProof"`) — разделение назначений, чтобы доказательство клиента нельзя было использовать как доказательство сервера;
  - строка с длиной: тип сообщения (`"PilAuthResponse"` для `ClientProof`, `"PilChallenge"` для `ServerProof`) — привязка к `MessageType` по требованию OQ-V1-03 плана (строка 502);
  - `int32` LE версии протокола (`1`);
  - строки с 4-байтной длиной: `AdapterId`, `AdapterInstanceId`, `BridgeInstanceId` (UTF-8);
  - сырые 32 байта `ClientNonce` и сырые 32 байта `ServerNonce` (декодированные из проверенного Base64URL).
  Изменение любого поля (назначения, типа, ID, любого nonce) меняет HMAC — это проверено тестами группы 17. Конкатенация длиной 32+32 байта для входа `ikm` связывает оба свежих nonce в выводе сессионного ключа.
- **Вывод сессионного ключа HKDF-SHA256** (RFC 5869): `PRK = HMAC-SHA256(key = ServerNonce, data = ClientNonce || ServerNonce)`, затем `T(1) = HMAC-SHA256(PRK, info || 0x01)` с `info = UTF8("SolidPilot.PIL.SessionKey.v1|1")` — результат ровно 32 байта. Функция `DeriveSessionKey` чистая, работает только над переданными тестовыми байтами, ничего не сохраняет и **не выдаёт Bridge производные ключи** (классы Bridge-сервера/сессии не хранят производный ключ в своих публичных свойствах и никогда его не выводят).
- **Граница ключа и секрета на G-4:** секрет никогда не записывается на диск или в Windows Credential Manager и не передаётся в открытом виде в кадрах протокола (по проводе идут только nonce и HMAC-продукта). Реальное Pairing, реальная выдача `PairingGrant` и реальное хранение секретов **не выполнялись**.

## 6. Описание replay/sequence защиты (п. 9 задания и §3 OQ-V1-03)

- **На проводе (Named Pipe):** защита от replay построена на сочетании свежих 256-битных `ClientNonce`/`ServerNonce` в HMAC, уникальности `ServerNonce` на каждый handshake, строгого порядка сообщений handshake (повторный `PilHello` после выдачи challenge отклоняется) и закрытой машины состояний (повторный `PilAuthResponse` после перехода в `Authenticated` отклоняется). Тесты подтверждают:
  - повторный `PilHello` и повторный `PilAuthResponse` на одной сессии отклоняются и закрывают сессию;
  - повторно отправленный перехваченный старый `ClientProof` на новом соединении с новым `ServerNonce` даёт `PilAuthResult Success = false` (`AuthFailed`), поскольку `ServerNonce` вошёл в HMAC.
- **Счётчик строгой последовательности (монотонный 64-битный, отдельно для каждого направления, повторный/меньший отклоняется):**
  - Реализован классом `PilSessionSequenceGuard` (потокобезопасные проверки под блокировкой, независимые счётчики inbound peer sequence и локального outbound sequence для конкретного `Direction`; первый корректный sequence = 1; значения `<= 0` или `<= lastAccepted` отклоняются без изменения принятого значения; переполнение `long.MaxValue` отклоняется исключением).
  - Проверяется в модели тестовой сессии (группа 17: последовательность повторов, меньших значений, независимости двух направлений `HostToBridge` и `BridgeToHost` и счётчика outbound).
  - **Явно ограничение (без изменения Contracts):** существующий `IpcEnvelope` (поля `ProtocolVersion`, `MessageId`, `MessageType`, `RequestId`, `ConversationId`, `Payload`) и DTO G-1 **не имеют числового поля счётчика sequence**. Поскольку §5 и §10 задания запрещают несогласованные изменения согласованных контрактов, поле счётчика на уровень проводного envelope не добавлялось, а защита sequence проверена **на уровне тестируемой модели strict sequence** (как прямо указано в §6 задания: «защиту от повторного использования сообщений на уровне тестируемой модели strict sequence»). Если для рабочей передачи потребуется подписывать счётчик в каждом сетевом кадре — это отдельное согласуемое изменение схемы протокола (см. §11 открытые вопросы).

## 7. Описание обработки разрыва IPC и поведение Simulated AddIn (§7 задания, §12)

Реализованная последовательность при потере связи Host ↔ Bridge:
1. **Обнаружение потери IPC:** цикл чтения `PilBridgeSession.RunAsync` получает `null` (чистый EOF) от `IpcFraming.ReadFrameAsync`, `IOException` («Pipe is broken»/обрыв при частичном кадре) или `ObjectDisposedException`/`OperationCanceledException` от отмены записи — исключения ловятся внутри сессии и не выходят на `PilBridgeServer`/`Main`.
2. **Уведомление при возможности передачи:** при отмене со стороны Host (штатный shutdown) канал закрывается; при попытке записи ошибки/ответа на обрывающемся канале вызовы обёрнуты в best-effort (`TrySendErrorAsync` с коротким таймаутом 1 с). Потеря IPC не приравнивается к успеху или неуспеху операции.
3. **Прекращение приёма новых операций на стороне адаптера/модели:** `PilBridgeSession` в `finally` (идемпотентно через `Interlocked.CompareExchange` по флагу завершения) переводит состояние сессии в терминальный `Disconnected` (из `Disconnected` нет обратных переходов в этой сессии — E.3). Все последующие вызовы `GetCadStatusAsync`/`PingBridgeAsync` на завершённой сессии возвращают `Rejected` без единого кадра в транспорт (`CommandDispatchCount` не растёт — проверено тестом). Тестовый двойник `SimulatedAddInNode` при `OnHostIpcLost()` сразу переходит в `Suspended` с `CanAcceptOperations == false`.
4. **Безопасная отмена активной операции:** все незавершённые `PendingOperation` сессии проходят через `Core.PilSessionOperationRules.TryTransition(state, Interrupted)` (меняет только нетерминальный статус; уже завершённые `Completed`/`Cancelled`/`Failed` **не трогаются**) и получают вызов `CancellationTokenSource.Cancel()` (попытка безопасной отмены). `SimulatedAddInNode` аналогично отменяет свой локальный токен активной операции и фиксирует флаг попытки безопасной отмены.
5. **Неопределённый результат при невозможности безопасной отмены:** результат незавершённой операции остаётся `Interrupted` с сообщением о том, что исход неизвестен до синхронизации с Source Application (`SimulatedAddInNode` устанавливает `OutcomeUnknownPendingSync = true` — никакого предположения «не выполнена» или «выполнена»).
6. **Никакого автоматического повтора:** ни при разрыве, ни при повторном подключении команда не пересылается. Поздний ответ на уже `Interrupted` операцию игнорируется (`TryTransition` возвращает `false` из терминального состояния и не перезаписывает статус). При повторном подключении Bridge создаётся новая сессия с новым `HostSessionId` (новый handshake с новым `ServerNonce`), старая остаётся `Disconnected`, `CommandDispatchCount` новой сессии равен 0 до явно вызванной новой команды — проверено тестом группы 18.

**Независимость от UI pipe (`AC-01`):** `OperationCts` активных операций связан с токеном процесса Host (`shutdownCts`) и собственным таймаутом, а **не с сессионным токеном UI pipe**. Тест реального дочернего `ApplicationHost.exe` доказал: при разрыве и повторном подключении клиента UI pipe во время активной Bridge-сессии в `Ready` Host не завершается, UI pipe снова отвечает на `PingRequest`, а Bridge-сессия остаётся открытой.

## 8. Описание Fail-Closed и работа с реестром `PilAdapters` / SQLite (§8 задания, §12)

- Схема SQLite **v2 не менялась** (`SchemaMigrator.cs` и `SqliteAdapterRegistryRepository.cs` не редактировались — подтверждено `git diff`), таблиц `PilOperations`/разрешений/аудита нет и не добавлялось. Для проверки доверия сессия использует существующий `SqliteAdapterRegistryRepository` (через интерфейс `IAdapterRegistryRepository` — в тестах допускаются и фейки `in-memory` по строке 1010 `_V1.md`, и настоящий `SqliteAdapterRegistryRepository` на изолированных временных БД по §8 задания).
- **Правила перехода в `Ready` и принятия команд (проверены фактическими прогонами):**
  - **Adapter отсутствует в реестре:** отказ до `Authenticated`/`Ready` (`PilAdapters` при этом остаётся пустой — `COUNT(*) == 0` в тесте).
  - **Adapter имеет `Revoked`:** отказ (`PermissionDenied` на проводе, безопасное сообщение), `Ready` запрещён, и после сессии в БД запись по-прежнему имеет `Status = Revoked` — перехода `Revoked → Active` нет.
  - **SQLite недоступна / повреждена:** тест повредил заголовок временного файла БД на диске (`File.WriteAllBytes` не-SQLite содержимым после `ClearAllPools`), в результате чего реальный `SqliteAdapterRegistryRepository.GetAdapterAsync` выбросил ошибку SQLite. Сессия поймала её и вернула `PilAuthResult { Success = false, ErrorCode = "StorageUnavailable" }` и закрыла канал — `Ready` запрещён, никакого временного in-memory хранилища разрешений не создаётся.
  - **Потеря доступности хранилища уже после входа в `Ready`:** проверено тестом (перевод фейка хранилища в сбойный режим при активном `Ready`): новая команда `GetCadStatusAsync` возвращает `Failed`/`StorageUnavailable` с **нулевой отправкой в транспорт** (`CommandDispatchCount == 0`). Каждая команда перед отправкой перечитывает запись адаптера из репозитория, а не полагается на память прошлой проверки сессии (требование строки 623 плана и Fail-Closed).
  - **Не-testOnly режим:** без провайдера явного `UserApproved` согласия репозиторий с `Active` фикстурой сам по себе не даёт `Ready` — проверено отдельным тестом (`Accepted = false`, `WriteCallCount == 0`). При боевом (не `SolidPilot.Test.`) имени pipe в `Program.cs` серверу вообще передаются `bridgeSecretStore = null` и `bridgeConsent = null`: тестовый HMAC-секрет не принимается ни при каких условиях — проверено отдельным процессным тестом на дочернем `ApplicationHost.exe` (группа 21, тест 3).

## 9. Перечень тестов, команды запуска и фактические результаты (§9, §12)

### 9.1. Изоляция ресурсов всех тестов
- Тесты используют только: память процесса, изолированные Named Pipes с уникальными GUID-именами `SolidPilot.Test.UI.<guid>` / `SolidPilot.Test.Bridge.<guid>` (и отдельно негативное имя `SolidPilot.NonTest.G4.<guid>` для проверки границы TestOnly), временные SQLite БД в новых GUID-каталогах внутри `Path.GetTempPath()` (`%TEMP%`), дочерние процессы, созданные самим тестом, и фейки в памяти.
- Каждая временная БД создаётся только через существующий проверенный в G-3 `G3TempDb`: перед созданием проверяются принадлежность `Path.GetFullPath` корню `Path.GetTempPath()`, имя каталога как GUID `"N"`, отсутствие вхождения в `%LOCALAPPDATA%\SolidPilot`, отсутствие папки/файла до создания, выставление `SOLIDPILOT_DB_PATH` и сверка `DatabasePaths.ResolveDatabasePath()`. Перед удалением вызывается `SqliteConnection.ClearAllPools()`, повторно проверяется GUID-путь в `%TEMP%` и только тогда удаляется папка. Все временные папки успешно удалились без ошибок.
- Дочерние процессы Host запускаются с `ProcessStartInfo` (`UseShellExecute = false`, `CreateNoWindow = true`) и получают `SOLIDPILOT_DB_PATH` **в своём окружении** на новый временный файл в `%TEMP%` (родительский процесс env не меняется для ребёнка неявно — переопределяется явно в `psi.Environment`). Очистка процессов выполняется в `finally` только над сохранёнными объектами `Process`, которые запустил сам тест (`KillProcessQuietly` убивает только наш сохранённый `Process`); дополнительный контроль Bridge-стаба убивает только PID из нашего PID-файла и только если имя процесса содержит `Pil.G1.Contracts.Tests`. Чужие процессы не останавливались.
- Все сетевые/IPC/тестовые ожидания ограничены `CancellationToken` с таймаутами (чтение envelope по умолчанию 3–5 с, подключение pipe ограничено 5–10 с с циклом повторов, `PreAuth` таймаут в тесте 1 с, операции с таймаутом и ожиданием завершения ≤ 6–10 с). Зависаний нет. В конце runner `git`/runtime проверяется неизменность размера и времени последней записи `%LOCALAPPDATA%\SolidPilot\solidpilot.db` (или его отсутствия) — эта проверка **прошла**. После прогонов проверено в отдельном процессе PowerShell: **0 оставшихся процессов** тестового runner и **0 процессов** `SolidPilot.ApplicationHost` в системе.

### 9.2. Команды сборки (выполнены фактически)
Выполнялись отдельные сборки по `.csproj` (не по `.sln`) без MSBuild-серверов и без скачивания пакетов (`--ignore-failed-sources --disable-build-servers`):
- `dotnet build src/SolidPilot.Contracts/SolidPilot.Contracts.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit code = 0, 0 предупреждений, 0 ошибок** (контракты не менялись).
- `dotnet build src/SolidPilot.Core/SolidPilot.Core.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit code = 0, 0 предупреждений, 0 ошибок**.
- `dotnet build src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit code = 0, 0 предупреждений, 0 ошибок**.
- `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit code = 0, 0 предупреждений, 0 ошибок**.

Точные exit codes `0` перепроверены отдельным запуском каждой команды `dotnet build` без конвейеров. Коды пакетов в `project.assets.json` не менялись (`Core` — пустые `libraries`/`dependencies`; `ApplicationHost` — прежний `Microsoft.Data.Sqlite` 10.0.16).

### 9.3. Команда запуска и два последовательных полных прогона
Команда запуска:
`./integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe`

- Полный прогон №1 (после устранения ошибок тестовой обвязки, описанных ниже, на наборе до дополнительного подтеста `BridgeInstanceId`): **`SUMMARY: Passed = 2322, Failed = 0, Total = 2322`**, exit code **0**.
- Полный прогон №2 (второй последовательный запуск подряд на том же наборе): **`SUMMARY: Passed = 2322, Failed = 0, Total = 2322`**, exit code **0**.
- После этого для стопроцентно прямой проверки несовпадения `BridgeInstanceId` на шаге регистрации (сценарий 5) в существующий тест группы 18 добавлен один явный подслучай (+3 проверки `Check`, отдельного `RunTest` не прибавлялось), и выполнены **два финальных полных прогона на итоговом коде** — оба дали **`SUMMARY: Passed = 2325, Failed = 0, Total = 2325`**, exit code **0**. (Временный лог прогона записывался только в созданный мною файл в `%TEMP%` и сразу удалён.)

| Группы | Назначение | Passed | Failed |
|---|---|---|---|
| 1–10 | **G-1 / G-1.3 регрессия** (контракты, кодек, направления, обязательные поля/GUID, nonce/proof по п. 909) | 1674 | 0 |
| 11–13 | **G-2 регрессия** (классификатор, политика, правила терминальных состояний и независимость Core) | 315 | 0 |
| 14 | **G-2.1 регрессия** (усиление allowlist, `AdapterId`, диагностика) | 62 | 0 |
| 15–16 | **G-3 регрессия** (схема v2, миграция на временных БД, репозиторий адаптеров) | 71 | 0 |
| 17 | **G-4: криптографические примитивы `OQ-V1-03` и strict sequence** (32B CSPRNG секреты/nonce, Base64URL без padding и отклонение неканонических строк, HMAC привязка к ID/nonce/purpose/типу, HKDF 32B, счётчик 64 бит на направление) | 40 | 0 |
| 18 | **G-4: сессия/сервер на реальных тестовых Named Pipes** (все 18 групп сценариев §9 задания в части протокола/транспорта, включая 18 сценарий reconnect и V1 критерии 2, 3, 5) | 102 | 0 |
| 19 | **G-4: границы Pairing и секретов** (интерфейс без CM-реализации, `PilPairingService` одноразовость/5 мин TTL/AdapterId/режимы согласия/запрет non-test pipe) | 23 | 0 |
| 20 | **G-4: Fail-Closed с настоящим `SqliteAdapterRegistryRepository`** на изолированных временных БД (`Active`/`Revoked`/отсутствие/повреждённый файл БД/сбой хранилища после Ready) | 11 | 0 |
| 21 | **G-4: реальные дочерние процессы `ApplicationHost.exe`** (изолированная UI pipe, параллельная работа UI и Bridge `Ready`, независимость от UI pipe `AC-01`, отклонение `HostShutdownRequest` на Bridge pipe, `L-Bridge-A` старт одного PID и его остановка при выходе Host с кодом `0` за ≤ 10 с, запрет без `--bridge-exe`, отказ тестового секрета на не-test pipe) | 25 | 0 |
| Вне групп | Контроль неизменности пользовательской БД после прогона (`Check` + завершение `RunTest`) | 2 | 0 |
| **ИТОГ** | **Passed = 2325, Failed = 0, Total = 2325, Skipped = 0** | **2325** | **0** |

### 9.4. Сопоставление 18 сценариев §9 задания с тестами и результатами
1. Успешное установление тестового соединения (handshake + `Ready`) — **группы 18 (тест 1), 21 (тест 1)** — **прошло**.
2. Несовпадение `ProtocolVersion` — **группа 18 (тест 2)** (`PilError` `UnsupportedProtocolVersion`, EOF, не `Ready`) — **прошло**.
3. Некорректный `AdapterId` — **группа 18 (тест 3, 4, 5)**: не-GUID в `PilHello` (`InvalidPayload` отказ) и чужой валидный GUID в `AdapterRegistration` (`Accepted=false`) — **прошло**.
4. Некорректный `AdapterInstanceId` — **группа 18**: не-GUID в `PilHello` и несовпадение с `PilAuthResponse` (`PilAuthResult` `Success=false`) — **прошло**.
5. Некорректный `BridgeInstanceId` — **группа 18**: отсутствующий, неканонический (верхний регистр) и не-GUID `BridgeInstanceId` в `PilHello` (отклонение на `ValidateHello`/`GetPayload`), а также **прямой тест несовпадения** переданного в `AdapterRegistration` чужого валидного GUID `BridgeInstanceId` со значением из `PilHello` (`AdapterRegistrationResult Accepted = false`) — **прошло**.
6. Неизвестный тип сообщения (включая UI `HostShutdownRequest` и `ChatCompletionRequest`) — **группа 18 (тест 6)** и **группа 21 (тест 1)** — **прошло**.
7. Некорректный handshake (нарушение порядка, повторный `PilHello` после challenge) — **группа 18 (тест 7, 8)** — **прошло**.
8. Ошибка аутентификации (неверный секрет HMAC → `AuthFailed`) — **группа 18 (тест 7, 8)** — **прошло**.
9. Повторный или меньший sequence number — **группа 17** (строгий счётчик тестовой модели sequence) + replay проверки на pipe в **группе 18** — **прошло** (с оговоркой об отсутствии поля sequence в `IpcEnvelope` из п. 6).
10. Некорректное направление сообщения (`PilGetCadStatus`, `PilPing`, `PilCancelOperation` от Bridge к Host) — **группа 18 (тест 10)** — **прошло**.
11. EOF при ожидании сообщения (до первого байта и после challenge) — **группа 18 (тест 11, 12)** — **прошло**.
12. Разрыв канала во время handshake (EOF после `PilChallenge` и таймаут `PreAuth` 1 с с последующим успешным входом нового клиента) — **группа 18 (тест 11, 12)** — **прошло**.
13. Разрыв канала во время активной операции (команда отправлена, ответа нет, закрытие pipe → `Interrupted`, `InterruptedOperationCount >= 1`) — **группа 18 (тест 13, 14)** — **прошло**.
14. Запрет новых операций после потери IPC (сессия `Disconnected`, повторный вызов → `Rejected` без роста `CommandDispatchCount`; `SimulatedAddInNode` в `Suspended` отклоняет работу) — **группа 18 (тест 13, 14)** — **прошло**.
15. SQLite недоступна — `Ready` запрещён — **группа 20** (реальный `SqliteAdapterRegistryRepository` на повреждённом временном файле БД → `StorageUnavailable`; и сбой хранилища после `Ready` → новая команда `StorageUnavailable` с нулевой отправкой в транспорт) — **прошло**.
16. Adapter отсутствует — `Ready` запрещён — **группа 20** (пустая таблица `PilAdapters` во временной БД) — **прошло**.
17. Adapter `Revoked` — `Ready` запрещён — **группа 20** (`Status` в БД остался `Revoked`) — **прошло**.
18. Повторное подключение после отключения без автоматического повторения CAD-операций — **группа 18 (тест 18)** — **прошло**.

### 9.5. Честная история промежуточных ошибок (исправлены до финальных зелёных прогонов)
1. **Сборка кода Host (до тестов):** первый прогон `dotnet build ApplicationHost.csproj` выдал ошибки `CS0104` в `PilBridgeSession.cs` из-за одинакового имени `PilOperationStatuses` в `SolidPilot.Contracts.Pil` и `SolidPilot.Core.Integration` — исправлено добавлением явного `using`-алиаса; после этого сборка Host прошла с 0 ошибок/предупреждений.
2. **Сборка runner:** первые попытки выявили только отсутствующие `using` для новых пространств имён Host (`CS0246`), `string` вместо `byte[]` для `ComputeServerProofBase64Url` (`CS0029`) и вызов `UiShutdown(ui2)` за пределами области видимости (`CS0103`) — исправлено в тестовом `Program.cs` (без правок production-кода).
3. **Первый полный прогон тестов (`Passed = 2316, Failed = 2, Total = 2318`, exit code 1):** упали 2 теста, оба по причине **ошибок в тестовом коде** (production-код между этим прогоном и финальными зелёными прогонами **не менялся вообще**):
   - В группе 19 (TTL) тест сдвинул часы на `+299 с` от исходной точки, затем создал новый токен `token3` на этой новой отметке времени и прибавил ещё `+1 с` — для `token3` прошла 1 секунда при TTL 300 с, поэтому `PilPairingService` корректно принял его, а ожидание теста было неверным. Исправлено сохранением времени создания `token3CreatedAt` и выставлением часов строго на `token3CreatedAt + 300 с` — граница TTL теперь проверяется корректно (`PairingGrantExpired` возвращается сервисом).
   - В группе 21 тест сначала отправил фиктивный `HostShutdownRequest` на Bridge pipe (сервер ожидаемо отклонил его и закрыл эту Bridge-сессию), а затем пытался продолжать писать в тот же закрытый `bridge` поток в следующей проверке `AC-01`, получив `IOException: Pipe is broken`. Порядок шагов исправлен на правильный: сначала проверка `AC-01` на живой Bridge-сессии, затем негативная проверка `HostShutdownRequest` на Bridge pipe (закрывающая его сессию), затем штатное закрытие Host через UI pipe. Дополнительно в тестовом хелпере чтения закрытую Windows Named Pipe (`IOException` / `ObjectDisposedException`) стали трактовать как закрытый канал (`null`, эквивалент EOF) — что соответствует поведению закрытия сервером с непрочитанными данными.
   После этого следующие полные сборки и прогоны дали 2322/2322 (два прогона подряд) и, после добавления одного явного подтеста `BridgeInstanceId` в группу 18, **2325/2325 на итоговом коде (два полных прогона подряд, exit code 0)**.

## 10. Подтверждения изоляции и безопасности (§12)

- **Пользовательская БД (`%LOCALAPPDATA%\SolidPilot\solidpilot.db`):** не открывалась и не мигрировалась. Дочерний Host получал исключительно временный файл в `%TEMP%` через `SOLIDPILOT_DB_PATH` в `psi.Environment`. Контрольный тест по размеру и `LastWriteTimeUtc` в конце каждого из обоих прогонов подтвердил, что файл не изменялся. Штатный запуск `ApplicationHost` из проводника/UI (где применилась бы реальная БД с несовместимой старой версией) не выполнялся.
- **Windows Credential Manager:** ни один вызов Win32 `CredRead`/`CredWrite`/`CredDelete` не выполнялся; `WindowsCredentialStore.cs` побайтово не изменён (`SHA-256` совпадает); CM-класс реализации `IAdapterSecretStore` не создавался вовсе. В тестах ключи чата (`SetApiKeyRequest`/`ChatCompletionRequest`) не отправлялись (`PingRequest` отвечает локально без HTTP и без чтения CM).
- **Реальное Pairing:** не реализовано и не выполнялось. `PilPairingService` — только in-memory тестовые гранты с `TestOnly` согласием на тестовых pipe, никогда не пишет `PilAdapters` (нет ссылки на репозиторий — проверено рефлексией). Wire-поле `PairingGrant` в `PilAuthResponse` всегда отклоняется (`PairingGrantInvalid`).
- **SOLIDWORKS и COM:** `SLDWORKS.exe` не запускался, COM не вызывался, реестр не менялся, `RegAsm` не выполнялся. AddIn SOLIDWORKS не создавался — только тестовый in-memory двойник `SimulatedAddInNode`.
- **KIMI/сеть:** запросов к `KIMI.AI` не отправлялось (в тестах использованы только локальные `PingRequest` и кадры PIL на Named Pipes; сетевые NuGet-источники не запрашивались благодаря `--ignore-failed-sources` и локальному кэшу).
- **Конфигурация чата и логи:** новые Bridge-компоненты не пишут в `DiagnosticLogger` и не меняют `kimi-settings.json`. При старте дочернего `ApplicationHost.exe` отрабатывает его прежний штатный код (чтение не-секретного `kimi-settings.json` только на чтение и проверка `LoadDiagnostics`), что является неизменным существующим поведением Host из V1 G-4 критерия 1. Все наши новые классы пишут только ограниченные строки в `Console`/`Console.Error` при ошибках с типом исключения (без секретов, nonce и payload).

## 11. Отклонения от плана/текста и нерешённые вопросы (§12)

### 11.1. Сознательные различия реализации между `_V1.md` (G-4) и текущим заданием G-4 (подробно и явно)
1. **`PilOperationCoordinator.cs` не создан.** Хотя `_V1.md` строка 993 называет этот файл в G-4, **п. 10 текущего задания прямо запрещает `PilOperationCoordinator` по имени**. Поэтому класс с таким именем не создавался; требуемые функции G-4 из `_V1.md` строки 664/1007 (выбор через `Core.PilPermissionPolicy` и `PilCommandClassifier` только `Diagnostic.*` в `Ready`, хранение активных операций и их `Interrupted` в памяти сессии без аудита SQLite, защита от поздних ответов) реализованы **внутри `PilBridgeSession`**. Если пользователь решит в будущем выделить их в отдельный класс с другим или этим же именем — это отдельное решение.
2. **`AdapterSecretStore.cs` содержит только интерфейс и чистые хелперы.** В таблице F.2 строки 660 упоминалась и Win32 CM-реализация на `advapi32.dll`, но §6 и §10 текущего задания прямо запрещают Credential Manager и производственное хранение секретов. Поэтому CM-реализация не создавалась (вместе с тем проверяется отсутствие любых Win32 `Cred*` классов реализации `IAdapterSecretStore` рефлексией). CM-backed реализация возможна только на этапе утверждённого реального Pairing.
3. **`PilPairingService` — строго in-memory TestOnly модель.** По строке 663 `_V1.md` он присутствует в G-4, а `OQ-V1-04` разрешает тестовые fixtures/in-memory сценарии. Чтобы не нарушать §10 задания («не реализовывать реальное Pairing / реальное создание или выдачу PairingGrant»), сервис:
   - имеет только тестовый конструкторный сценарий создания гранта с жёстким требованием `testMode = true` и префикса pipe `SolidPilot.Test.`;
   - **не принимает и не имеет ссылки на `IAdapterRegistryRepository`**, поэтому не способен создать или изменить запись `PilAdapters` ни в каком режиме;
   - не вызывается проводным handshake (`PairingGrant` в `PilAuthResponse` отклоняется на проводе всегда) и проверяется отдельными in-memory тестами границ одноразовости, TTL и согласия.
4. **Строгий счётчик sequence проверен на уровне тестовой модели сессии, без поля sequence в `IpcEnvelope`/`DTO`** (см. п. 6 отчёта). Изменения согласованных контрактов G-1 запрещены п. 10 задания и требуют отдельного решения.
5. **Процесс Bridge на G-4 для проверки `L-Bridge-A` — изолированный дочерний тестовый стаб внутри самого test-runner `.exe`** (запускается по стандартным аргументам `--host-pipe`/`--addin-pipe` от `BridgeProcessController`). Это позволяет реально проверить управление дочерним процессом Host без создания нового `.csproj` (запрещено п. 2.4). Полноценный внешний процесс Bridge с полным циклом T1↔T2 относится к **G-5**, который **не начинался и не реализуется** здесь. На `PilBridgeServer` по протоколу T1 в других тестах работает скриптовый Named Pipe клиент теста (прямо допускается строкой 995 `_V1.md`).
6. **Тестовый секрет на проводе между дочерним Host и скриптовым клиентом.** В тестовом режиме (`SolidPilot.Test.*` pipe) Host использует детерминированный публичный вектор `PilTestSecretFixture.GetTestSecret(adapterId)` (32 байта `SHA256` от фиксированной строки теста и `AdapterId`), чтобы дочерний процесс Host и процесс теста разделяли один тестовый ключ без передачи секретов в командной строке и без CM. Это **не секрет Pairing**, а публичный тестовый вектор, жёстко привязанный к `SolidPilot.Test.*` (в не-тестовом режиме `_secretStore == null` и любой HMAC этого вектора даёт `AuthFailed` — проверено). В непроцессных тестах параллельно проверяется `InMemoryAdapterSecretStore` интерфейс (через общий метод вызова в сервисе).

### 11.2. Оставшиеся ограничения и вопросы, требующие отдельного решения (нерешённые вопросы)
- **Распределение общего секрета в модели `shared` и граница «Bridge не получает секрет»:** по утверждённой таблице OQ-V1-03 секрет общий для Host и конечного AddIn, а Bridge — только посредник без секрета и производных ключей. На G-4 проводной плечо-клиент T1 тестировался скриптовым клиентом, знающим тестовый вектор (т.е. доказана криптография и сессионный автомат Host), а ретрансляция `PilHello`/`PilChallenge`/`PilAuthResponse` от AddIn сквозь прозрачный Bridge на плече T2 без раскрытия Bridge секрета относится к полному сквозному пути **G-5**. Точную конструкцию сквозного входа HMAC на T2/T1 (одинаковый HMAC домен и то, чем отличается транспортный вход плеча от входа AddIn при направлениях `PilHello` client→server) нужно зафиксировать в начале G-5 по отдельному заданию — сейчас никаких изменений `Contracts` под это не делалось.
- **Поле счётчика sequence на уровне проводного протокола:** если будет решено подписывать строгий монотонный счётчик каждого рабочего сообщения поверх nonce-защиты, потребуется отдельное решение пользователя на расширение `IpcEnvelope` или протокольного заголовка (и обновление `Contracts`) — на G-4 не делалось.
- **`OQ-V1-07` (источник пути к Bridge в штатном режиме):** по-прежнему отложен. Без явного `--bridge-exe` дочерний Bridge не запускается (проверено). `HostProcessManager` в UI не менялся и параметр `--bridge-exe` от UI не передаёт.
- **Приёмка G-4 и обновление текста `_V1.md`:** сам файл `_V1.md` не менялся по запрету §2.3. Чтобы документ на диске перестал содержать устаревшие пометки «G-4 не разрешён» и «параметры OQ-V1-03 не определены», пользователю нужно будет при желании синхронизировать текст плана отдельной документальной задачей (сам я управляющие документы не правил).
- **Запуск пересобранного Host на реальной БД пользователя:** остаётся запрещённым без отдельного решения из-за правила совместимости схемы v2 со старым бинарником.
- **Статусы разрешения дальнейших этапов:** G-5, G-6 не начинаются и требуют отдельного разрешения пользователя. G-7 запрещён до реального Pairing, определения штатного пути к Bridge и отдельного разрешения. `DefaultCommandTimeoutSeconds = 30` (из G-1) не менялся и по-прежнему предварительный параметр для конфигурации таймаута операции.

## 12. Итоговый `git status` и контроль отсутствия изменений за пределами разрешённой границы (§12)

- Ветка `main`, `HEAD = 6402364590cdc3376f228599ed12c23a02b080d0` (коммиты не создавались).
- Изменены ровно 2 существующих tracked-файла (`src/SolidPilot.ApplicationHost/Program.cs` и `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs`) и добавлены ровно 7 новых `.cs` файлов в `src/SolidPilot.ApplicationHost/Integration/` и `Security/`, плюс этот файл отчёта. Других новых файлов (вне игнорируемых `.gitignore` папок `bin`/`obj`) нет.
- `git diff --name-only` в каталогах `Contracts`, `Core`, `UI`, `Ipc` и `Persistence` хоста **пуст** — там нет ни одного изменённого или добавленного tracked/untracked файла. `.csproj` всех проектов и `SolidPilot.sln` не менялись.

Контрольные SHA-256 неизменённых файлов (совпадают с базовыми значениями):
- `SolidPilot.sln` — `d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4`
- `src/SolidPilot.Core/SolidPilot.Core.csproj` — `9f9f294b3169d61c9c135ed1802f9af8947a28d4fb41ea6eea3c8f4241c80838`
- `src/SolidPilot.Contracts/SolidPilot.Contracts.csproj` — `b0eb7f2f0253dcc94b1cf3c073ca94c3705009d53ef1727b7fe77c4cc1d61619`
- `src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj` — `b396e593a5e1e39080a66811985a943d3cc7742360a7d595ea41545cafb88ac0`
- `src/SolidPilot.UI/SolidPilot.UI.csproj` — `bd1aa849a77f6214125f44e3545a3480083c677794463edf76de3e2c3c4b9e92`
- `CLAUDE.md` — `e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef`
- `Этап 0. Подготовка Integration Foundation_V1.md` — `ff8d0d69c80363834a328460d7e95da50fba96dec519ea7735af5049896862a0`
- `src/SolidPilot.ApplicationHost/Security/WindowsCredentialStore.cs` — `82734223349e4e7027012b708208ca7b0ae0ab0692d8ea0e07cd4187c671128f`
- `src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs` — `22dd9e746d3e4999f369bc9f0a85e0e0d42a7b0d68c4a90d45e2cb217301c741`
- `src/SolidPilot.ApplicationHost/Persistence/SchemaMigrator.cs` — `b6887013efa79a6592bfe933e6b0271afec64934c79a88daf925b1ec55021ac4` (как после G-3 — в G-4 не тронут)
- `src/SolidPilot.Contracts/Pil/PilProtocol.cs` — `4259087bae7574a884974f8c2046f2d8946b2c7a4d87c809a29493753c55626b` (не менялся с первичного G-1)

Фактический вывод `git status --short --untracked-files=all` после записи этого отчёта:

```text
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs
 M src/SolidPilot.ApplicationHost/Program.cs
?? "Report_G-4 - Host Bridge integration foundation.md"
?? src/SolidPilot.ApplicationHost/Integration/BridgeProcessController.cs
?? src/SolidPilot.ApplicationHost/Integration/PilBridgeServer.cs
?? src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs
?? src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs
?? src/SolidPilot.ApplicationHost/Integration/PilIntegrationException.cs
?? src/SolidPilot.ApplicationHost/Integration/PilPairingService.cs
?? src/SolidPilot.ApplicationHost/Security/AdapterSecretStore.cs
```

**Остановка:** работа остановлена после выполнения G-4 и отчёта. G-5, G-6, G-7, реальное Pairing, Windows Credential Manager, SOLIDWORKS и COM **не начинаются**. Ожидаю проверки и приёмки отчёта пользователем.
