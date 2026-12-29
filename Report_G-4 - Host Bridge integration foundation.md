# Report G-4 — Host Bridge integration foundation

> **ВАЖНО — навигация по версиям и действующее описание (актуализировано в документальной задаче G-4.4, 29.12.2026):**
> Этот файл сохраняет историю всех итераций G-4 без переписывания первоначального текста. Отдельные старые разделы сами по себе **не отражают текущий код**. При расхождениях действует цепочка приоритета (от раннего к позднему):
> 1. **Разделы 1–13** — историческая первичная версия G-4 (`3249eed G-4`): ошибочный HKDF без участия секрета в IKM, рабочие кадры без HMAC/sequence. Это исторический снимок, а **не действующий протокол**. (Раздел 5/6 первоначального текста описывает `DeriveSessionKey` и старый вход HMAC — всё это заменено ниже.)
> 2. **Дополнение A** — первая E2E корректировка (`542e0f5`): введены HKDF с общим секретом как IKM, HMAC и sequence в `PilProtectedFrame` и непрозрачный Bridge. Уточнено позже: список `info` HKDF и сигнатура в **A.3.1** (без `BridgeInstanceId`/`handshakeContextId`) и правило границы `long.MaxValue` в **A.3.4 п. 4** (где `long.MaxValue` принимался последним) **заменены разделом B.Финал**; упоминания `CryptographicOperations.FixedTimeEquals` в A.3.2 — с G-4.3 общий вызов `PilCryptoPrimitives.FixedTimeEquals` (XOR-цикл постоянного времени, семантика прежняя); указанное в **A.4** нахождение `PilProtectedTransport.cs`, `PilSessionSequenceGuard` и `PilIntegrationException` в `ApplicationHost` **заменено переносом в `Contracts` в G-4.3** (см. раздел C).
> 3. **Дополнение B (включая «B.Финал»)** — проверка 5 пунктов и финальные криптоправки G-4.2 (`1a19367`): актуальные `info` HKDF с `BridgeInstanceId` и `handshakeContextId` и строгий предел `MaxNormalSequence = long.MaxValue - 1` (пограничный `long.MaxValue` не принимается/не испускается как рабочий кадр).
> 4. **Раздел C (в конце этого файла) — синхронизация G-4.4 по итогам G-4.3 (`b8c3882 G-4.3`)**: действующие дополнения к поведению сессии и размещению кода после приёмки G-4 и закрытия MAJOR-замечаний: таймаут `AdapterRegistration` 30 с (F-MAJ-01), строго последовательная модель подключений **без вытеснения** (F-MAJ-02 — решение заменяет формулировку `R-09` про вытеснение; текст управляющего `_V1.md` по запрету не изменён и ждёт отдельного разрешения), перенос общих E2E-компонентов в `SolidPilot.Contracts` (`namespace SolidPilot.Contracts.Pil.E2E`) (F-MAJ-03), статусы замечаний и открытые пункты F-MIN-01/F-MIN-02 для приёмки будущего G-5.
>
> Фактическое описание реализации G-4.3 со всеми ссылками и тестами — в специализированном отчёте **`Report_G-4.3 — MAJOR Findings Resolution.md`** (с уточнением статуса F-MAJ-02, внесённым в G-4.4); общий снимок состояния — в **`PROGRESS.md`**; полный перечень оставшихся расхождений текста `_V1.md` и предложение по его синхронизации — в **`Report_G-4.4 — Documentation Synchronization.md`**. Снимок аудита G-4 на код до G-4.3 хранится в файле **`Приёмка G-4 — Host_Bridge Integration Foundation.md`** (снабжён пост-аудиторским статусным баннером и дополнением G-4.4).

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

---

# Дополнение A. Корректировка G-4 — end-to-end аутентификация Host ↔ AddIn и replay protection

**Дата корректировки:** 28.12.2026.
**Ветка:** `main`.
**Локальный `HEAD` на старте корректировки и на завершение:** `3249eed25ef7692418e462a2aeff9a6921ed59d2` (`3249eed G-4` — первая версия G-4 закоммичена пользователем). Рабочее дерево на старте было чистым. Коммитов, `git add`, GitHub/remote операций в задаче корректировки **не выполнялось**.
**Переиспользованная база:** каркас первой версии G-4 (`PilBridgeServer`, `BridgeProcessController`, автомат сессии, проверка доверия через `IAdapterRegistryRepository`, `Program.cs` хоста) сохранён как исходная база и **не переписывался целиком**.

## A.1. Какие дефекты обнаружены в первоначальной реализации (§9.1)

При проверке по новым требованиям §1–§4 задания подтверждены следующие реальные дефекты первой версии G-4:

1. **Критический дефект HKDF `DeriveSessionKey` — общий секрет не участвовал в выводе ключа.** В `PilCryptoPrimitives.DeriveSessionKey` (старые строки 154–164) формировался массив `ikm` из конкатенации только `ClientNonce` и `ServerNonce` (оба — публичные значения на проводе), после чего вычислялось `HMACSHA256(key = serverNonce32).ComputeHash(ikm)` — ключ HMAC тоже был публичным `ServerNonce`! Параметр `sharedSecret` проходил лишь проверку длины и **нигде в вычислении не использовался**. Следовательно, любой, кто видел handshake на проводе, мог вычислить точно такой же «сессионный ключ» без знания Adapter secret.
2. **Выведенные ключи вообще не применялись к рабочим сообщениям.** `DeriveSessionKey` вызывался только в unit-тесте группы 17 и нигде в `PilBridgeSession`. Все сообщения после `PilAuthResult` (`AdapterRegistration`, `PilPing`, `PilGetCadStatus` и ответы) передавались **открытым `IpcEnvelope` без HMAC и без sequence number** — их мог безнаказанно изменить, подделать или переиграть транспортный посредник.
3. **Handshake proofs вычислялись напрямую по постоянному общему секрету, без производных ключей направлений и без явного контекста/ролей в нужной форме.** HMAC handshake брался по самому постоянному `sharedSecret` (а не по направленным производным ключам), в контексте не было явного раздельного role-label участников (`Host` vs `AddIn`) и явного идентификатора контекста handshake (было только непустое `label` + `MessageType` + `IDs` + nonce). Не было двух независимых ключей `K_HostToAddIn` / `K_AddInToHost` с domain separation.
4. **Роль конечного AddIn фактически смешивалась с pipe-клиентом T1 (транспортным Bridge).** В первой версии клиент плеча Named Pipe T1 сам вычислял `ClientProof` и знал тестовый секрет — то есть транспортное звено (Bridge/присоединившийся клиент) располагало ключом/секретом, а сквозного разделения «непрозрачный Bridge посредник ↔ конечный AddIn, владеющий общим секретом» на проводе не было.
5. **`PilSessionSequenceGuard` не был подключён к реальному пути обработки сообщений.** Класс существовал и проверялся только unit-тестом; в `PilBridgeSession` он не вызывался ни при приёме, ни при отправке кадров, поэтому проверка «MAC → атомарная проверка sequence → dispatch» на канале отсутствовала, а отказ при переполнении счётчика не завершал сеанс.

## A.2. Схема Host ↔ AddIn и почему Bridge не имеет доступа к ключам (§9.2)

Соблюдены архитектурные решения §1 задания (Bridge не получает секрет/производные ключи и не выполняет HMAC; аутентификация сквозная Host ↔ AddIn; Bridge — непрозрачный посредник; Named Pipe + ACL/CurrentUserOnly — лишь отдельная локальная граница транспорта, не заменяющая E2E):

```text
Host (PilBridgeSession, сторона Host)                  Тестовый конечный узел (Simulated AddIn, сторона AddIn)
  │ владеет IAdapterSecretStore (in-memory фейк)           │ владеет тестовым sharedSecret (32B) в памяти теста
  │                                                        │
  │  1) PilHello (AddIn nonce, IDs, контекст)  ───────────────────────────────►
  │  2) PilChallenge (ServerNonce + ServerProof HMAC по sharedSecret) ◄───────
  │  3) PilAuthResponse (ClientProof HMAC по sharedSecret) ───────────────────►
  │  4) PilAuthResult (после проверки trust/Revoked) ◄────────────────────────
  │     Оба выводят независимые ключи HKDF-SHA256(sharedSecret = IKM, salt = SHA256(CN||SN)):
  │       K_HostToAddIn  и  K_AddInToHost  (разные info-метки, версия и ID в info)
  │                                                        │
  │     Далее КАЖДЫЙ рабочий кадр — PilProtectedFrame (HMAC + Sequence):
  │     Host → K_HostToAddIn подпись / seq H2A (1,2,...)     AddIn: проверяет K_HostToAddIn, принимает seq, проверяет защиту перед dispatch
  │     AddIn → K_AddInToHost подпись / seq A2H (1,2,...)    Host: проверяет K_AddInToHost, принимает seq, проверяет перед dispatch
  │                                                        ▲
  └─ Named Pipe T1 (SolidPilot.Test.Bridge.<guid>) ────────┤
                                                           ▼
                                  НЕПРОЗРАЧНЫЙ OpaqueBridgePipeProxy (тестовый Bridge-посредник)
                                    • Named Pipe клиент к Host (T1) + Named Pipe сервер к AddIn (T2-тест)
                                    • перекачивает КАДРЫ КАК СЫРЫЕ byte[] (IpcFraming ReadFrame → WriteFrame)
                                    • не десериализует, не меняет байты (при обычной работе), не имеет secret store,
                                      не имеет byte[] полей ключа/секрета, не содержит кода HMAC/HKDF
                                  ▲
                                  └─ Named Pipe AddIn-тест (SolidPilot.Test.AddIn.<guid>)
```

**Физическая проверка в тестах:**
- В новой группе 22 тесты работают через **реальную двух-пайповую цепочку** `Host Pipe ↔ Непрозрачный Bridge-ретранслятор ↔ AddIn Pipe` внутри изолированного контура с GUID-именами `SolidPilot.Test.*`. `OpaqueBridgePipeProxy` перекачивает исключительно `byte[]` длина-префиксированных кадров без их разбора — и для handshake, и для `PilProtectedFrame`.
- Рукопожатие и рабочие сообщения обрабатываются конечными узлами: Host-сторона в `PilBridgeSession` и AddIn-сторона в `SimulatedE2EClient` через общий класс `PilEndToEndEndpoint` (один и тот же production-код проверки/формирования MAC и sequence используется обеими сторонами).
- `PilBridgeSession` после handshake **физически не принимает открытые `IpcEnvelope`** — кадры после handshake декодируются только через `PilProtectedFrameCodec` и проходят `PilEndToEndEndpoint.VerifyInboundFrame`. Отправка после handshake в одной точке `SendEnvelopeAsync` оборачивается в `PilProtectedFrame`. Открытый текст, отправленный в обход MAC после handshake, закрывает сессию отказом (`UnprotectedPostAuthFrame`).

**Почему Bridge не имеет доступа к секретам и производным ключам (проверено):**
- `PilProtectedFrame` содержит только поля: `Version`, `Direction`, `Sequence`, `MessageType`, `MessageId`, `RequestId`, `OperationId?`, `Payload` и `Mac` — ни одного поля ключа или секрета (`HMAC` — это необратимая подпись, а не ключ).
- `PilEndToEndEndpoint` хранит `_sendKey` и `_receiveKey` в **`private readonly byte[]`** полях и **не предоставляет ни одного публичного свойства/метода, возвращающего ключи** (есть только числовые счётчики `LastReceivedSequence`/`LastSentSequence` и направления).
- Тестовый Bridge `OpaqueBridgePipeProxy` в конструкторе принимает **только две строки имён pipe** — ему физически не передаются ни секрет, ни ключи, ни `IAdapterSecretStore`. Рефлексионный тест проверяет отсутствие у него полей типа `byte[]`, `IAdapterSecretStore`, `PilEndToEndEndpoint` и `PilDirectionalKeyPair`. Производственные `PilBridgeServer` и `PilBridgeSession` также не принимают и не хранят секрет Bridge'у (секрет читает только Host-сторона `PilHandshakeService` из своего `IAdapterSecretStore` для проверки HMAC и HKDF).
- **Важное уточнение про MAC и конфиденциальность (честное ограничение):** `Payload` внутри `PilProtectedFrame` передаётся в открытом JSON и защищён **только на подлинность/целостность и от повтора (HMAC), а НЕ зашифрован**. Непрозрачный посредник не может изменить или подделать содержимое без разрыва MAC, но если он намеренно прочитает байты кадра, он увидит текст `Payload`. Симметричное шифрование в задаче не запрашивалось и не вводилось (см. A.6/A.7).

## A.3. HKDF, HMAC и sequence protection (§9.3)

### A.3.1. Исправленный HKDF-SHA256 (RFC 5869) — общий секрет как IKM
> *(Уточнение синхронизации G-4.4: сигнатура и состав `info` в пункте 4 ниже дополнены позже полями `BridgeInstanceId` и `handshakeContextId` — см. раздел B.Финал п. 1 и раздел C настоящего отчёта. С G-4.3 класс `PilCryptoPrimitives` перенесён в сборку `SolidPilot.Contracts` (namespace `SolidPilot.Contracts.Pil.E2E`); вместо `CryptographicOperations.FixedTimeEquals` используется общий `PilCryptoPrimitives.FixedTimeEquals`.)*
Метод `DeriveDirectionalSessionKeys(byte[] sharedSecret, byte[] clientNonce32, byte[] serverNonce32, string adapterId, string adapterInstanceId, out byte[] hostToAddInKey, out byte[] addInToHostKey)` заменил ошибочный `DeriveSessionKey`:
1. Валидация: `sharedSecret` ровно 32 байта (не `null`), оба nonce ровно по 32 байта, непустые `adapterId`/`adapterInstanceId`.
2. **Salt** = `SHA256(ClientNonce || ServerNonce)` (32 байта — nonce идут в соль/контекст, а не вместо секрета).
3. **IKM** = **`sharedSecret`** (сам общий Adapter secret!). **HKDF-Extract**:
   `PRK = HMAC-SHA256(key = salt, data = sharedSecret)` — ключ HMAC здесь соль, а секретные данные входа — общий секрет (строгое соответствие терминологии RFC 5869 и §3.1).
4. **HKDF-Expand** до 32 байт (блок `T(1) = HMAC-SHA256(PRK, info || 0x01)`) с раздельным бинарным `info` для каждого направления (поля строк с 4-байтной длиной LE + версия протокола `int32` LE):
   - `info_HostToAddIn` = домен `"SolidPilot.PIL.E2E.DirectionalKey.v1"` + метка направления **`"K_HostToAddIn"`** + `PilProtocol.ProtocolVersion` + `AdapterId` + `AdapterInstanceId`;
   - `info_AddInToHost` = тот же домен + метка **`"K_AddInToHost"`** + версия протокола + те же идентификаторы.
   Разделение по направлению (`K_HostToAddIn` ≠ `K_AddInToHost`), протоколу (домен + версия) и участникам (`AdapterId` + `AdapterInstanceId`) + свежим nonces (соль). Дополнительно код делает защитную проверку `FixedTimeEquals(hostToAddInKey, addInToHostKey)` (при совпадении выбросил бы ошибку — в тестах всегда различны).
   - Как Host, так и AddIn вызывают одну и ту же функцию с одним и тем же секретом и nonces из handshake и получают **побитово одинаковые** два ключа, но распределяют их по ролям с противоположным порядком:
     - Host (`PilEndToEndEndpoint.CreateForHost`): `_sendKey = K_HostToAddIn`, `_receiveKey = K_AddInToHost`;
     - AddIn (`PilEndToEndEndpoint.CreateForAddIn`): `_sendKey = K_AddInToHost`, `_receiveKey = K_HostToAddIn`.

### A.3.2. Handshake proofs (HMAC-SHA256) — взаимное доказательство владения секретом и привязка к сессии
- Для handshake по-прежнему используется HMAC-SHA256 по общему секрету (32 байта Base64URL без padding), но с усиленным входом: в бинарный поток (строки с длиной `int32` LE, версия `int32` LE, сырые 32-байтные nonces) входят:
  - домен `"SolidPilot.PIL.E2E.Handshake.HMAC.v1"`;
  - **роль участника** (`roleLabel` — жёстко прошитая в методе-обёртке `"AddIn"` для `ComputeClientProofBase64Url` и `"Host"` для `ComputeServerProofBase64Url` — вызывающий не может подменить роль параметром);
  - **назначение** (`purposeLabel` — `"ClientProof"` или `"ServerProof"`);
  - **тип сообщения** (`PilAuthResponse` или `PilChallenge`);
  - **версия протокола** (`PilProtocol.ProtocolVersion` = 1);
  - **контекст handshake** (`handshakeContextId` — `RequestId` исходного конверта `PilHello` этой конкретной сессии handshake, обязателен непустым);
  - идентификаторы `AdapterId`, `AdapterInstanceId`, `BridgeInstanceId`;
  - сырые 32 байта `ClientNonce` и сырые 32 байта `ServerNonce`.
- Проверка на сторонах сравнением в постоянное время (`CryptographicOperations.FixedTimeEquals`). Один и тот же proof нельзя переиспользовать для другой роли (`Host`/`AddIn` и `purposeLabel`/`messageType` различаются), другого направления (после handshake для рабочих кадров ключи разные и симметричный обмен направлениями проверяется отдельно), другого сеанса (другие nonces и другой `handshakeContextId`). При сравнении proof вычисляется в строке Base64URL, декодируется обратно в канонические 32 байта и сравнивается байтами через `FixedTimeEquals`.
- `PairingGrant` на проводе по-прежнему всегда отклоняется (`PairingGrantInvalid`), проверка доверия `Revoked`/отсутствующего адаптера и Fail-Closed при недоступной SQLite выполняются до `Authenticated` — все эти границы из первой версии G-4 сохранены и проходят регрессионные тесты.

### A.3.3. HMAC рабочих сообщений (`PilProtectedFrame`) и каноническое покрытие MAC
- После успешного handshake **каждое** рабочее сообщение (включая `AdapterRegistration`/`AdapterRegistrationResult`, диагностические команды/ответы, служебные события/ошибки канала) идёт внутри `PilProtectedFrame`. Оболочка сериализуется **собственным отдельным** `DataContractJsonSerializer` (UTF-8 без BOM, пространство имён `urn:solidpilot:pil.e2e.transport`) в `PilProtectedFrameCodec` и передаётся поверх транспортного length-prefix `IpcFraming`.
- **`IpcEnvelope` и `IpcMessageCodec` НЕ изменялись** — сериализация UI IPC не затронута (проверено SHA-256 неизменности `IpcEnvelope.cs` и `IpcMessageCodec.cs` и живыми тестами UI pipe). Сама оболочка намеренно использует `Version` своего формата (сейчас `1`), а `IpcEnvelope.ProtocolVersion` при этом не меняется и UI `DataContract` не расширяется.
- **Канонический бинарный вход HMAC-SHA256** (ключом служит соответствующий направлению 32-байтный `K_HostToAddIn` или `K_AddInToHost`, результат — 32 байта Base64URL без padding):
  - строка с длиной: домен `"SolidPilot.PIL.E2E.FrameMAC.v1"`;
  - `int32` LE: версия протокола PIL (`PilProtocol.ProtocolVersion`);
  - `int32` LE: `frame.Version` (версия формата транспортной оболочки);
  - строка с длиной: `frame.Direction` (`"HostToAddIn"` или `"AddInToHost"`);
  - `int64` LE: **`frame.Sequence` — номер sequence входит в MAC**;
  - строка с длиной: `frame.MessageType`;
  - строка с длиной: `frame.MessageId`;
  - строка с длиной: `frame.RequestId`;
  - байт-маркер (`0` = `null`, `1` = задано) + строка с длиной: `frame.OperationId` (отсутствие `null` строго отличимо от пустой строки `""`);
  - байтовый массив с 4-байтной длиной LE: **точные UTF-8 байты строки `frame.Payload`** (MAC покрывает ровно переданные байты JSON payload — даже изменение пробела или порядка полей внутри `Payload` ломает MAC).
- На приёме `ValidateFrameStructure` проверяет наличие всех обязательных ключей (`IsRequired = true` в `[DataMember]` отклоняет отсутствующие ключи ещё сериализатором), каноничность `Mac` (Base64URL ровно 32 байта, без padding/стандартных символов) и диапазоны полей до дальнейшей проверки.

### A.3.4. Replay protection и порядок проверок (`PilEndToEndEndpoint.VerifyInboundFrame`)
> *(Уточнение синхронизации G-4.4: буллет про `long.MaxValue` в пункте 4 ниже заменён строгим правилом G-4.2 из раздела B.Финал — последнее обычное значение `MaxNormalSequence = long.MaxValue - 1`, пограничный `long.MaxValue` отклоняется с `SequenceExhausted` без записи в счётчик и без dispatch/отправки. Класс `PilSessionSequenceGuard` и `PilEndToEndEndpoint` с G-4.3 находятся в `SolidPilot.Contracts`, namespace `SolidPilot.Contracts.Pil.E2E`.)*
Строго реализован порядок §4 задания:
1. Структурная проверка и декодирование `Mac` (не меняет счётчик).
2. **Сначала проверка MAC** по `_receiveKey` через `FixedTimeEquals`: при неверном MAC немедленный отказ `AuthFailed` — счётчик **не трогается**. (Тест доказывает это контрпримером: после отвергнутого кадра с битым MAC и `Sequence = 3` валидно подписанный кадр с тем же `Sequence = 3` успешно принимается — значит, номер 3 не был израсходован.)
3. Проверка точного совпадения `frame.Direction` с ожидаемым направлением получателя (`AddInToHost` у Host и `HostToAddIn` у AddIn) — после MAC, тоже без изменения счётчика. В сочетании с разными ключами направлений отражённый пакет направления Host→AddIn не пройдёт MAC приёмника Host.
4. **Затем атомарная проверка и обновление счётчика** в `PilSessionSequenceGuard.TryAcceptInbound` (единый `lock` вокруг проверки и записи):
   - начальное значение счётчика — **1** (`_lastInboundSequence = 0`, первое валидное значение строго `1`);
   - отклоняются значения `<= 0` и `<= lastAccepted` (повтор и меньший номер) — без изменения `lastAccepted`;
   - **пропуски разрешены**: требование непрерывности (`last + 1`) не вводилось — прыжок `1 → 7` принимается (проверено тестом);
   - после успешного принятия обновляется `_lastInboundSequence`; значение `long.MaxValue` принимается последним и выставляет `_inboundExhausted = true`, после чего любой следующий входящий кадр отклоняется уже по причине исчерпания (переполнение невозможно).
5. **Только после `Accepted == true`** сессия разворачивает внутренний `MessageType`/`Payload`/`RequestId` и вызывает существующий обработчик `HandleAuthenticatedMessageAsync` (с повторной строгой проверкой внутренних DTO через `GetPayload<T>`). Для этого в сессии добавлено диагностическое свойство `LastDispatchedMessageType`, которое меняется только на этом шаге — тесты подтверждают, что при битом MAC оно **не меняется** (сообщение до dispatch не дошло). На уровне `PilBridgeSession` любой отказ проверки (`!verified.Accepted`) **завершает сеанс с отказом** (`LastErrorCode = <код отказа>`, переход в терминальный `Disconnected`, прерывание активных операций в памяти `Interrupted` и закрытие `Stream`).
6. **Исходящий счётчик и защита от переполнения:**
   - `_sendGuard.TryNextOutbound(out seq)` атомарно выдаёт `1, 2, 3…` независимо от принимаемых кадров; отдельный `PilSessionSequenceGuard` создаётся для каждого направления каждого сеанса.
   - Если счётчик уже дошёл до `long.MaxValue` (исчерпан), `TryNextOutbound` выставляет `_outboundExhausted = true` и возвращает `false` **без инкремента и переполнения**.
   - `CreateProtectedFrame` при `false` выбрасывает `PilIntegrationException(SequenceExhausted)`. В `PilBridgeSession` как потоковый цикл (`catch (PilIntegrationException)`), так и точки записи команд (`ExecuteDiagnosticAsync`/`ExecutePingAsync` с отдельным `catch` на `SequenceExhausted`) обрабатывают это как **отказ и немедленное завершение сеанса**: выставляется `LastErrorCode = SequenceExhausted`, `SessionState = Disconnected`, выполняется `TerminateSession`, закрывается поток сокета/трубы, команда не передаётся в транспорт (`CommandDispatchCount` не меняется) и повторной отправки нет.

## A.4. Какие компоненты и файлы изменены (§9.4, §6, §7)

Изменены **4 существующих tracked-файла**:
1. `src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs` — исправлен HKDF (IKM = `sharedSecret`, salt = хэш nonce, две направленные ветви Expand с domain separation по направлению/версии/ID), заменён ошибочный `DeriveSessionKey`; handshake proofs переведены на роли `AddIn`/`Host` + назначение + `MessageType` + версия + явный `handshakeContextId` + nonce; добавлен метод `DeriveDirectionalKeysAsync` и контейнер `PilDirectionalKeyPair`.
2. `src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs` — обновлён `PilSessionSequenceGuard` (атомарные `TryNextOutbound`/`TryAcceptInbound`, флаги исчерпания, защита от переполнения `long.MaxValue`); подключён `PilEndToEndEndpoint`: после handshake выводит направленные ключи, читает после handshake только `PilProtectedFrame`, проверяет MAC → направление → sequence перед dispatch и упаковывает в защищённую оболочку все исходящие сообщения после handshake (включая `PilError`); любой отказ MAC/sequence/открытого кадра завершает сеанс в `Disconnected` с кодом причины; переполнение счётчика завершает сеанс с отказом без отправки команды; добавлено read-only свойство `LastDispatchedMessageType` для наблюдения факта dispatch. Функции операций оставлены внутри `PilBridgeSession` (§6 задания).
3. `src/SolidPilot.ApplicationHost/Integration/PilIntegrationException.cs` — добавлена одна константа кода `SequenceExhausted`.
4. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` — тестовые хелперы адаптированы под защищённый канал (после handshake хелперы `SendPilEnvelope`/`ReadPilEnvelopeOrNull` прозрачно упаковывают/проверяют `PilProtectedFrame` через контекст `SimulatedE2EClient` конкретного потока; handshake клиентская часть переведена на роли/контекст/ключи через `SimulatedE2EClient`); обновлены крипто-тесты группы 17; добавлена **группа 22** E2E тестов с непрозрачным двух-пайповым Bridge-ретранслятором `OpaqueBridgePipeProxy`.

Добавлен **1 новый `.cs` файл** (входит в сборку SDK globbing, `.csproj` не тронут):
5. `src/SolidPilot.ApplicationHost/Integration/PilProtectedTransport.cs` — Bridge-specific оболочка `PilProtectedFrame` (9 полей, отдельный `[DataContract]` и `DataContractJsonSerializer`), кодек `PilProtectedFrameCodec` и канонический расчёт MAC, константы направлений `PilEndToEndDirections` и класс `PilEndToEndEndpoint` (с приватными ключами направлений и порядком MAC → direction → sequence).

**Не менялись в этой корректировке:**
- `src/SolidPilot.ApplicationHost/Program.cs` — не редактировался вообще (каркас интеграции в хост существующих конструкторов остался совместим; `BridgeProcessController` и `PilBridgeServer` не менялись, требование §7 «не менять Bridge lifecycle, если это не требуется» соблюдено);
- `PilPairingService.cs`, `BridgeProcessController.cs`, `PilBridgeServer.cs`, `AdapterSecretStore.cs` — не менялись;
- весь `SolidPilot.Contracts` (`IpcEnvelope.cs`, `IpcMessageCodec.cs`, `IpcPayloads.cs`, PIL контракты — сериализация общего UI IPC не менялась, оболочка отдельная);
- `SolidPilot.ApplicationHost/Ipc/*` (UI IPC), `WindowsCredentialStore.cs`, `Persistence/*` и схема SQLite (таблица `PilAdapters` 5 колонок, никаких `PilOperations`); тесты не вызывали `Save`/`SetStatus` из сессии, новых записей Pairing не создавалось (`registry.WriteCallCount == 0` проверено тестом);
- `SolidPilot.Core`, `SolidPilot.UI`, все `.csproj` и `.sln` — SHA-256 совпадают (приведены ниже), новых проектов и NuGet нет. `PilOperationCoordinator.cs` не создавался — функции операций оставлены в `PilBridgeSession` согласно §6 задания (и модель операций не менялась).

## A.5. Результаты тестов с фактическими командами и количеством (§9.5)

### Сборка (выполнена фактически)
Команды (без `.sln`, без скачивания пакетов):
- `dotnet build src/SolidPilot.Contracts/SolidPilot.Contracts.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit 0, 0 предупреждений, 0 ошибок**.
- `dotnet build src/SolidPilot.Core/SolidPilot.Core.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit 0, 0 предупреждений, 0 ошибок**.
- `dotnet build src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit 0, 0 предупреждений, 0 ошибок**.
- `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit 0, 0 предупреждений, 0 ошибок**.

Точные коды возврата `0` получены отдельным запуском `dotnet build` без конвейеров.

### Полные прогоны тестов
Команда запуска:
`./integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe`

Выполнены **два последовательных полных прогона на итоговом коде** (в первый — полный stdout по группам, во второй — сводка по группам 17–22 и SUMMARY). Результаты обоих:
- **Прогон 1: `Passed = 2471, Failed = 0, Total = 2471`, exit code = 0.**
- **Прогон 2: `Passed = 2471, Failed = 0, Total = 2471`, exit code = 0.**
- `Skipped = 0` — механизма пропуска тестов в runner нет, все 2471 проверки фактически выполнены.

| Группа | Passed | Failed | Содержание |
|---|---|---|---|
| 1–10 (G-1 / G-1.3 регрессия) | 1674 | 0 | Контракты и кодек PIL — не сломаны |
| 11–14 (G-2 и G-2.1 регрессия) | 377 | 0 | Классификатор, Default Deny, Deny Overrides, `AdapterId`, терминальность — не сломаны |
| 15–16 (G-3 регрессия) | 71 | 0 | Миграция v1→v2 только `PilAdapters` и репозиторий адаптеров на временных БД — не сломаны |
| 17 (G-4 крипто/HKDF/HMAC/sequence unit) | 45 | 0 | Обновлено: проверка, что **секрет реально входит в HKDF** (смена секрета меняет оба ключа), `K_HostToAddIn != K_AddInToHost`, свежие nonces разделяют сеансы, роли/контекст handshake в proofs |
| 18 (G-4 сессия/сервер на Named Pipe) | 102 | 0 | Прогон через защищённый канал после handshake: версии, ID, replay handshake, PreAuth таймаут 1 с, EOF, разрывы, `Interrupted`, reconnect без повтора — **все прошли по защищённому протоколу** |
| 19 (G-4 Pairing/секреты границы) | 23 | 0 | In-memory тестовый Pairing, TTL 5 мин, отсутствие CM-реализации |
| 20 (G-4 Fail-Closed с реальным SQLite на временных БД) | 11 | 0 | `Revoked`/отсутствующий адаптер/повреждённая SQLite/сбой после Ready — `Ready` запрещён, `StorageUnavailable`, без отправки в транспорт |
| 21 (реальные дочерние `ApplicationHost.exe` + UI pipe + `L-Bridge-A`) | 25 | 0 | **UI IPC на реальном дочернем Host работает без изменений**, параллельно с защищённой Bridge-сессией, независимость от разрыва UI pipe, жизненный цикл дочернего Bridge |
| **22 (Новая E2E группа корректировки — 14 сценариев §5 через непрозрачный двух-пайповый Bridge)** | **141** | **0** | Детально по 14 сценариям ниже |
| Вне групп | 2 | 0 | Контроль неизменности `%LOCALAPPDATA%\SolidPilot\solidpilot.db` (размер и mtime до/после) |
| **ИТОГ** | **Passed = 2471** | **Failed = 0** | **Total = 2471, Skipped = 0** |

### Покрытие 14 обязательных проверок §5 задания (все фактически прогнаны)
1. **Успешный handshake с правильным общим секретом:** г22 тест 1 — случайный 32-байтный CSPRNG секрет передан Host (`InMemoryAdapterSecretStore`) и AddIn клиенту; handshake проходит сквозь непрозрачный Bridge на двух Named Pipes, `Success = true`, AddIn проверил `ServerProof` и вывел ключи.
2. **Отказ при неправильном секрете:** г22 тест 2 — другой секрет на стороне клиента даёт `PilAuthResult Success=false, ErrorCode=AuthFailed`, ключи на клиенте не создаются. Плюс регрессионные проверки группы 18 и проверка на не-тестовом pipe в группе 21.
3. **Успешная аутентификация сообщений в обоих направлениях:** г22 тест 1 — Host→AddIn команды (`PilGetCadStatus`, `PilPing`) проверены AddIn по MAC и sequence (`1` у `AdapterRegistrationResult`, затем `2` и `3` у команд), ответы AddIn→Host проверены Host по MAC и sequence и перевели операции в `Completed`.
4. **Независимость ключей двух направлений:** г22 тест 4 — `K_HostToAddIn != K_AddInToHost`; кадр, подписанный ключом `K_HostToAddIn` для направления Host→AddIn, отклоняется приёмником Host на стороне `AddInToHost` с `AuthFailed` и неизменным счётчиком 0; встречные кадры проходят верно.
5. **Отказ при изменении payload:** г22 тесты группы «5, 6, 10» (10 разных видов подмены полей) и реальный сценарий на цепочке с атакующим хуком в Bridge (`AdversarialMutateAddInToHost` меняет поле в ретранслируемом кадре): Host получает `AuthFailed`, сеанс закрывается в `Disconnected`, `LastDispatchedMessageType` остаётся неизменным (подделка не дошла до dispatch).
6. **Отказ при изменении аутентифицируемых полей заголовка:** г22 тот же набор подмен проверяет изменение `Payload`, `MessageType` (тип), `MessageId` (идентификатор сообщения), `RequestId`, `OperationId` (включая переключение между заданным значением и `null`), `Direction` (направление), `Sequence` (sequence входит в MAC — изменение без пересчёта MAC даёт `AuthFailed`) и `Mac`. Проверка версии в MAC подтверждается покрытием `PilProtocol.ProtocolVersion` и `frame.Version` в каноническом входе MAC (при `Version` вне 1 кадр также отвергается проверкой структуры до dispatch). Плюс тест обратного направления: Bridge меняет `RequestId` в потоке Host→AddIn — AddIn отклоняет с `AuthFailed`.
7. **Отказ при повторном sequence number:** г22 тест «7, 8, 9» — тот же кадр с **валидным MAC** и `Sequence = 1` отправлен повторно → `StaleSequence`, счётчик остаётся 1. На реальной цепочке сеанс завершается отказом (`LastErrorCode` проверен для понижающегося sequence; для повторного `==` тот же код `StaleSequence` и правило `TryAcceptInbound`).
8. **Отказ при меньшем sequence number:** г22 тест «7, 8, 9» — кадр с **валидно пересчитанным MAC** и `Sequence = 4` после принятого `7` отклоняется (`StaleSequence`), счётчик остаётся 7; на реальной цепочке через pipe сеанс Host закрывается с `LastErrorCode == StaleSequence` и терминальным `Disconnected`.
9. **Независимость счётчиков:** г22 тесты «7, 8, 9» и «1, 3» — направления имеют независимые счётчики, стартующие с 1 (`AddIn` отправляет 1, 2 независимо от числа принятых кадров Host; Host последовательно отправляет 1 (`AdapterRegistrationResult`), 2, 3 и AddIn проверяет рост).
10. **Отказ при некорректном MAC без изменения счётчика:** г22 тест «5, 6, 10» — проверено дважды на каждой мутации: после отклонения кадра `Sequence = 3` с битым MAC (`LastReceivedSequence` остаётся 2) следующий **корректно подписанный** кадр `Sequence = 3` принимается (доказательство, что номер 3 не израсходован отказом), и `LastDispatchedMessageType` на сервере при битом MAC не меняется.
11. **Отказ при переполнении счётчика:** г22 тест 11 — guard на границе `long.MaxValue - 1` выдаёт `long.MaxValue` и следующий вызов возвращает `false` без переполнения; входящий guard после `long.MaxValue` отклоняет последующие значения (`IsInboundExhausted`); на реальной сессии Host, у которой внутренний исходящий guard подведён к пределу (`long.MaxValue`), попытка отправить команду возвращает ошибку `SequenceExhausted` с **нулём отправленных команд** (`CommandDispatchCount` не изменился) и завершает сеанс в терминальном `Disconnected` с `LastErrorCode == SequenceExhausted`.
12. **Невозможность Bridge получить секрет или производные ключи:** г22 тест 12 — рефлексия конструкторов и всех полей `OpaqueBridgePipeProxy` (только строки имён pipe; ни `byte[]`, ни secret store, ни endpoint/key pair) и свойств `PilProtectedFrame` (ни одного свойства `Key`/`Secret`); поведенческий тест подделки кадра с фальшивым MAC от имени Bridge — кадр отклонён AddIn, счётчик 0.
13. **Сохранение существующей работы UI IPC:** группа 1–8 регрессия `Contracts`/UI IPC, группа 22 тест «13, 14» (проверка round-trip `IpcMessageCodec` `PingRequest`) и особенно **группа 21** на реальном дочернем `ApplicationHost.exe`: `PingRequest` на UI pipe отвечает параллельно с активной Bridge-сессией, после разрыва/переподключения UI pipe и после попытки `HostShutdownRequest` на Bridge pipe — Host штатно завершается через UI `HostShutdownRequest` с кодом `0`. `IpcEnvelope.cs` и `IpcMessageCodec.cs` побайтово не менялись (SHA-256 приведены ниже).
14. **Обработка разрыва соединения и завершения сеанса:** г22 тест «13, 14» — обрыв обоих каналов непрозрачным Bridge (`CutBothLinks()`) при выполняющейся защищённой команде: Host завершает ожидание операции без зависания, исход — `Interrupted`, сессия становится терминальной `Disconnected`, AddIn видит закрытие канала; плюс тест, что новые nonces с тем же секретом дают другие ключи (ключи не переиспользуются между сеансами) и группа 18 reconnect без повторной отправки старых команд.

### Честная история промежуточных ошибок во время корректировки
1. **Сборка runner:** одна попытка не прошла из-за ошибки расстановки скобок в тестовом `Program.cs` (`CS1519`, `CS1513`, `CS1022` — тестовый метод `ReadVerifiedInnerEnvelope` вставился в конец класса `Program` перед `CheckOptionalGuid` вместо внутренней области `SimulatedE2EClient`). Обнаружено анализом баланса скобок, код перенесён в правильный класс (отдельное предупреждение было о том, что старый `.exe` запускался после неудачной сборки — последующие прогоны выполнялись строго через `&&` только после успешной сборки).
2. **Предупреждение `CS0649`:** поле `AdversarialMutateHostToAddIn` на тестовом ретрансляторе объявлялось, но не использовалось (1 предупреждение в одной сборке). Вместо подавления предупреждения поле задействовано в новом явном тесте атаки Bridge на направление Host→AddIn — сборка вернулась к **0 предупреждений**.
3. **Промежуточный прогон (`Passed = 2465, Failed = 2, Total = 2467`):** в группе 22 упали 2 проверки ожидаемого номера sequence (`== 1` и `== 2`), поскольку тест забыл, что защищённый ответ `AdapterRegistrationResult` уже использовал номер **1** у Host-исходящего счётчика (первые команды правильно получили номера **2** и **3**, MAC при этом сошёлся!). Сам механизм счётчика работал верно — исправлены только ожидаемые значения в тесте (и убрано блокирование на 30-секундном таймауте ожидания задачи в одном из тестов — ожидание вынесено за закрытие цепочки с проверкой быстрого `Interrupted` за 5 с). Production-код после этого менялся только один раз для обработки `SequenceExhausted` до перезапуска, и затем **два итоговых полных прогона дали 2471/2471, Failed = 0, exit 0**.

## A.6. Ограничения, которые сохраняются до реального AddIn и Pairing (§9.6)

- **Production-ready криптографическая защита НЕ заявляется.** Это проверяемый тестовый каркас E2E аутентификации на тестовых секретах и симулированном конечном узле AddIn. Реального AddIn в SOLIDWORKS и реального Pairing нет — криптографическая интеграция на реальном канале SOLIDWORKS не проверена и здесь не заявляется.
- **Источник тестового секрета на G-4:** в непроцессных тестах используется `InMemoryAdapterSecretStore` с явно переданным тестовым 32-байтным секретом (секрет нигде не пишется на диск и не попадает в CM). В дочернем `ApplicationHost.exe` тестовый секрет по-прежнему берётся из публичного детерминированного вектора `PilTestSecretFixture` (и активен **только** для имен pipe `SolidPilot.Test.*` — на любых других именах `Program.cs` передаёт `null` secret store, HMAC тестового ключа отклоняется как `AuthFailed`, что подтверждено тестом группы 21). Это не секретная хранилка и не распределение ключа.
- **Модель угроз и `MAC` без шифрования:** HMAC защищает рабочие кадры от подделки, модификации и повтора сквозь посредника, но не скрывает содержимое `Payload` от того, кто читает сырые байты на транспорте. Для Foundation V1 в задании не требовалось шифрование рабочих сообщений (только HMAC) — если позже потребуется конфиденциальность рабочего потока, это потребует отдельного решения по алгоритму AEAD/шифрования (не расширялось в этой задаче).
- **Доверие и SQLite:** сессия читает доверие из `IAdapterRegistryRepository` только на чтение, Fail-Closed при `Revoked`/отсутствии записи/ошибке БД сохранён и проверен. Тестовые строки в `PilAdapters` создавались только в новых временных БД `%TEMP%` (как тестовые данные механики хранения G-3) или подавались in-memory фикстурой — в боевой `PilAdapters` ничего не записывалось. Восстановления `Revoked → Active` сессией не происходит.
- **Ограничение одного активного сеанса на `PilBridgeServer`:** последовательный цикл с `maxNumberOfServerInstances = 1` — согласованная простота V1 (строка 666 `_V1.md`). Координатор операций оставлен внутри `PilBridgeSession` по п. 6 задания; модель операций (in-memory `Active`/`CancelRequested` → 4 терминала, без `PilOperations` и аудита БД) не менялась.

## A.7. Вопросы, остающиеся за пределами G-4 (§9.7)

1. **Реальное Pairing и распределение постоянного общего секрета** между Host и AddIn без его появления у Bridge и без передачи в открытом виде по каналу (порядок установления общего секрета в модели `shared` до начала первого защищённого handshake, выдача/хранение секрета в Windows Credential Manager через `IAdapterSecretStore` реальной реализацией, отзыв и ротация секрета). Всё это по `OQ-V1-04` отложено до отдельного решения пользователя.
2. **Настоящий AddIn внутри SOLIDWORKS (.NET Framework 4.8), COM STA-маршалинг и сквозной транспорт G-5:** реальный AddIn будет использовать ту же схему HKDF/HMAC/sequence (алгоритмы `HMACSHA256`, `SHA256`, `RandomNumberGenerator` и BCL доступны в .NET 4.8; класс `PilProtectedTransport` использует `System.Text.Json` для вспомогательного `ExtractOperationId` — при переносе логики проверки в будущий AddIn .NET 4.8 нужно будет либо вынести общие примитивы в совместимую библиотеку без `net10`-специфики, либо заменить мелкую функцию поиска `OperationId` в строке payload на `DataContractJsonSerializer` из BCL без `System.Text.Json`, так как `AddIn` не ссылается на `ApplicationHost`). В текущей задаче этот перенос не делался (AddIn не создаётся).
3. **Взаимодействие рукопожатия T1 транспорта Bridge с E2E рукопожатием Host ↔ AddIn на сквозном пути G-5:** на G-4 в `PilBridgeSession` физический pipe-клиент на T1 ретранслирует прозрачно пакеты конечного AddIn (или скриптовый клиент сам играет E2E-роль AddIn в тестах плеча). При подключении настоящего внешнего процесса Bridge в G-5 нужно зафиксировать порядок прохождения `PreAuth` на уровне транспортного плеча Named Pipe и прозрачного сквозного handshake AddIn↔Host, не давая Bridge владеть секретом.
4. **Синхронизация управляющего текста плана `_V1.md`:** файл плана на диске не редактировался (не менялся — SHA-256 приведён ниже) и по-прежнему не содержит записи о закрытии `OQ-V1-03` таблицей из задания и о статусе реализации G-4. Документальная синхронизация — только по отдельному решению пользователя.
5. **Предварительный таймаут операции:** `PilProtocol.DefaultCommandTimeoutSeconds = 30` из G-1 остаётся неизменным предварительным значением (используется сессией как дефолтный `OperationTimeout`).

### Контрольные хэши (подтверждение неизменности защищённых файлов после корректировки)
- `SolidPilot.sln` — `d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4`
- Все 4 основных `.csproj` — не изменились: `Core` `9f9f294b3169d61c9c135ed1802f9af8947a28d4fb41ea6eea3c8f4241c80838`, `Contracts` `b0eb7f2f0253dcc94b1cf3c073ca94c3705009d53ef1727b7fe77c4cc1d61619`, `ApplicationHost` `b396e593a5e1e39080a66811985a943d3cc7742360a7d595ea41545cafb88ac0`, `UI` `bd1aa849a77f6214125f44e3545a3480083c677794463edf76de3e2c3c4b9e92`.
- UI IPC и контракты: `src/SolidPilot.Contracts/Ipc/IpcEnvelope.cs` (`6edf33b74661ae4f15a5b768b3530b280ad3fa0263f55a05f0c29c12af8ebda3`), `IpcMessageCodec.cs` (`52f3845dcff0c462b70451fe7d5365ce97ba8f0614aa191194e441cbb34bb0ab`), `IpcPayloads.cs` (`1529c4d005fd1c21a9aa2aeb9c549c8d64b355116cb612796633112fe17b618a`), `src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs` (`22dd9e746d3e4999f369bc9f0a85e0e0d42a7b0d68c4a90d45e2cb217301c741`) — все побайтово неизменны (проверены хэшами, `git diff` по `Contracts` и `Ipc/` пуст).
- `WindowsCredentialStore.cs` — `82734223349e4e7027012b708208ca7b0ae0ab0692d8ea0e07cd4187c671128f` (не менялся), `SchemaMigrator.cs` — `b6887013efa79a6592bfe933e6b0271afec64934c79a88daf925b1ec55021ac4` (не менялся).
- `src/SolidPilot.ApplicationHost/Program.cs` — `3fe2a9f0fb44924d3ce36186be66d75a60c715cf02ac01b63cfb7942c33dc8e6` (как в коммите `3249eed G-4` — в корректировке не редактировался).
- `CLAUDE.md` — `e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef`; `Этап 0. Подготовка Integration Foundation_V1.md` — `ff8d0d69c80363834a328460d7e95da50fba96dec519ea7735af5049896862a0`.

### Изоляция тестов и состояние процессов
- Все временные БД — новые папки с чистым именем GUID внутри `%TEMP%` с выставленным `SOLIDPILOT_DB_PATH` и проверкой `DatabasePaths.ResolveDatabasePath()`, удаление после `SqliteConnection.ClearAllPools()` и проверки пути. Пользовательская БД не открывалась и не менялась (контрольный тест mtime/размера прошёл в обоих прогонах).
- Все Named Pipe — уникальные `SolidPilot.Test.*` (и одно контролируемое имя `SolidPilot.NonTest.G4.*` для проверки запрета TestOnly). Дочерние процессы запускались только самим тестом с явными тестовыми pipe/env и убивались при очистке только сохранённые объекты `Process`. После финального прогона проверка PowerShell показала: **0 запущенных процессов тестового runner и 0 процессов `SolidPilot.ApplicationHost`**. Временные логи моих прогонов в `%TEMP%` удалены сразу после чтения.

### Итоговый `git status` после корректировки

`git diff --name-only` (изменённые tracked-файлы, без учёта отчёта):
- `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs`
- `src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs`
- `src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs`
- `src/SolidPilot.ApplicationHost/Integration/PilIntegrationException.cs`

Untracked — ровно новый файл `PilProtectedTransport.cs` и этот отчёт. `git diff --cached` пуст. Ветка `main`, `HEAD = 3249eed25ef7692418e462a2aeff9a6921ed59d2`.

Фактический вывод `git status --short --untracked-files=all`:

```text
 M "Report_G-4 - Host Bridge integration foundation.md"
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs
 M src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs
 M src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs
 M src/SolidPilot.ApplicationHost/Integration/PilIntegrationException.cs
?? src/SolidPilot.ApplicationHost/Integration/PilProtectedTransport.cs
```

**Остановка после корректировки G-4:** работа остановлена после подготовки отчёта. Следующий этап (G-5, реальный AddIn, реальное Pairing, Credential Manager, SOLIDWORKS, COM) **не начинается** без отдельного явного разрешения пользователя.

---

# Дополнение B. Контрольная проверка по заданию «Устранение замечаний по криптографической защите» (5 пунктов)

**Дата проверки:** 28.12.2026.
**Локальная ветка и `HEAD` на старте задачи:** `main`, `HEAD = 542e0f50c01756d9672c094817e95a58c10be4ed` (`542e0f5 G-4`).
**Состояние рабочего дерева на старте:** `git status --short --untracked-files=all` — **пусто**. Пользователь закоммитил корректировку G-4 из «Дополнения A» самостоятельно (коммит `542e0f5`).

### Что проверено по 5 пунктам задания и изменялся ли код
Построчной проверкой исходников и фактическими прогонами подтверждено, что **все 5 пунктов уже реализованы** в закоммиченном коде `HEAD = 542e0f5`. Чтобы не переписывать рабочий проверенный код без причины (принцип минимального надёжного изменения и «не менять за пределами необходимого объёма»), **дополнительных изменений кода в этом проходе не вносилось**. Проведены свежие сборки и полные прогоны тестов, а этот отчёт обновлён их результатами.

| Пункт задания | Фактическое место в коде и подтверждённая реализация |
|---|---|
| **1. HKDF-SHA256: общий секрет как IKM, два независимых направленных ключа** | `src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs:163–204` (`DeriveDirectionalSessionKeys`): `salt = SHA256(ClientNonce \|\| ServerNonce)`, `PRK = HMACSHA256(key = salt).ComputeHash(sharedSecret)` (строки 193–195 — **сам `sharedSecret` является IKM**, а не публичные nonce), затем два раздельных HKDF-Expand 32 байта с разными метками `"K_HostToAddIn"` и `"K_AddInToHost"` + версией протокола + `AdapterId` + `AdapterInstanceId` в `info` (`BuildKeyInfo`), плюс защитная проверка неравенства ключей. Роли назначаются с противоположным порядком на Host (`CreateForHost`: send=`K_HostToAddIn`, receive=`K_AddInToHost`) и AddIn (`CreateForAddIn`: send=`K_AddInToHost`, receive=`K_HostToAddIn`). |
| **2. HMAC-SHA256 на все рабочие сообщения после handshake, MAC по всем полям включая payload и sequence** | Оболочка `PilProtectedFrame` в `src/SolidPilot.ApplicationHost/Integration/PilProtectedTransport.cs` (собственный `DataContractJsonSerializer`, UTF-8 без BOM — общий `IpcEnvelope` и его сериализация не менялись, SHA-256 подтверждены ниже). `PilProtectedFrameCodec.ComputeMacBytes` покрывает домен, версию протокола и версию оболочки, `Direction`, `Sequence` (`int64` LE), `MessageType`, `MessageId`, `RequestId`, `OperationId` (с явным null-маркером) и точные UTF-8 байты `Payload`. В `PilBridgeSession.cs` все исходящие кадры после handshake упаковываются в `PilProtectedFrame` (`SendEnvelopeAsync`), все входящие после handshake декодируются только как `PilProtectedFrame` и проходят `VerifyInboundFrame` (`_endToEnd == null` или незащищённый кадр → отказ и закрытие сеанса). |
| **3. Строгая replay protection на реальном пути, MAC перед счётчиком** | `PilEndToEndEndpoint.VerifyInboundFrame` (`PilProtectedTransport.cs:265–313`): структура → **проверка MAC (`FixedTimeEquals`)** (строки 282–287, при ошибке `AuthFailed` и счётчик не меняется) → проверка `Direction` → атомарная проверка и обновление `_receiveGuard.TryAcceptInbound` (строка 296, `PilSessionSequenceGuard` с отдельными счётчиками направлений, начало с `1`, отказ `<= last` — повтор/меньшее, пропуски разрешены, переполнение `long.MaxValue` исключено и завершает сеанс отказом `SequenceExhausted` без отправки в транспорт). Только при `verified.Accepted == true` `PilBridgeSession` вызывает `HandleAuthenticatedMessageAsync` (dispatch). Отказ сеанса закрывает поток и переводит активные операции в памяти в `Interrupted` без повторов. |
| **4. Bridge не получает секрет/ключи, тестовый узел AddIn** | `PilBridgeSession` и `PilBridgeServer` работают на стороне Host и не передают секрет Bridge'у. В тестах группы 22 непрозрачный посредник `OpaqueBridgePipeProxy` получает в конструкторе только имена pipe и перекачивает сырые `byte[]` между двумя Named Pipes (рефлексионно проверено отсутствие полей ключей/секретов); конечный AddIn имитируется `SimulatedE2EClient` с тестовым общим секретом, сам вычисляющий `ClientProof`, проверяющий `ServerProof` и MAC/sequence рабочих кадров. |
| **5. Управление операциями внутри `PilBridgeSession`, без `PilOperationCoordinator.cs`** | Проверено списком файлов `src/SolidPilot.ApplicationHost/Integration/` — файла `PilOperationCoordinator.cs` нет. Активные операции и их переходы в `Interrupted` в памяти обрабатываются внутри `PilBridgeSession` через `Core.PilSessionOperationRules`. |

### Сохранение остальных ограничений (проверено хэшами)
- **UI IPC не изменялся:** SHA-256 `IpcEnvelope.cs` = `6edf33b74661ae4f15a5b768b3530b280ad3fa0263f55a05f0c29c12af8ebda3`, `IpcMessageCodec.cs` = `52f3845dcff0c462b70451fe7d5365ce97ba8f0614aa191194e441cbb34bb0ab` (прежние значения).
- `.sln` (`d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4`) и все 4 основных `.csproj` (`Contracts` `b0eb7f2f0253dcc94b1cf3c073ca94c3705009d53ef1727b7fe77c4cc1d61619`, `Core` `9f9f294b3169d61c9c135ed1802f9af8947a28d4fb41ea6eea3c8f4241c80838`, `ApplicationHost` `b396e593a5e1e39080a66811985a943d3cc7742360a7d595ea41545cafb88ac0`, `UI` `bd1aa849a77f6214125f44e3545a3480083c677794463edf76de3e2c3c4b9e92`) не менялись; `CLAUDE.md` (`e202079c…`) и `_V1.md` (`ff8d0d69…`) не менялись.
- Реальное Pairing, Windows Credential Manager, реальные записи `Adapter` и SQLite/схема не трогались (`git status` по этим путям пуст). SOLIDWORKS, COM и GitHub не вызывались.

### Фактические команды и результаты сборки и тестов в этом проходе
Выполнены команды сборки:
- `dotnet build src/SolidPilot.Contracts/SolidPilot.Contracts.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit 0, 0 предупреждений, 0 ошибок**.
- `dotnet build src/SolidPilot.Core/SolidPilot.Core.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit 0, 0 предупреждений, 0 ошибок**.
- `dotnet build src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit 0, 0 предупреждений, 0 ошибок**.
- `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit 0, 0 предупреждений, 0 ошибок**.

Запуск тестов (два полных прогона подряд, только в изолированном контуре):
`./integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe`
- **Прогон 1:** `SUMMARY: Passed = 2471, Failed = 0, Total = 2471` — **exit code = 0**.
- **Прогон 2:** `SUMMARY: Passed = 2471, Failed = 0, Total = 2471` — **exit code = 0**.
- `Skipped = 0` (механизма пропуска в runner нет).
- По группам в обоих прогонах: группы 1–16 (регрессия G-1…G-3) = **2122 passed / 0 failed** (1:100, 2:33, 3:91, 4:50, 5:320, 6:250, 7:34, 8:53, 9:667, 10:76, 11:37, 12:87, 13:191, 14:62, 15:42, 16:29); группа 17 (HKDF/HMAC/Base64URL/sequence) = **45/0**; группа 18 (handshake, ID, повторные handshake proofs, PreAuth/разрывы на pipe) = **102/0**; группа 19 (границы Pairing/секретов) = **23/0**; группа 20 (Fail-Closed реестра) = **11/0**; группа 21 (реальные дочерние Host процессы и **регрессия UI IPC** `PingRequest`/`HostShutdownRequest` и независимость от UI pipe) = **25/0**; группа 22 (E2E двунаправленная аутентификация через непрозрачный Bridge, подмена payload/полей заголовка, повторные/меньшие sequence, независимость счётчиков, отказ переполнения и запрет ключей Bridge) = **141/0**; +2 проверки вне групп (неизменность пользовательской БД). Все тесты выполнялись в изолированном контуре (`%TEMP%` GUID БД и тестовые pipe `SolidPilot.Test.*`).

### Затронутые файлы в этом проходе проверки
- **Код не менялся** (0 файлов `.cs`/`.csproj` изменено — все 5 требований уже присутствовали в коммите `542e0f5` и подтверждены прогонами).
- Изменён только файл отчёта `Report_G-4 - Host Bridge integration foundation.md` (добавлено это «Дополнение B»).

### Итоговый `git status` после этой проверки

Фактический вывод `git status --short --untracked-files=all` (ветка `main`, `HEAD = 542e0f50c01756d9672c094817e95a58c10be4ed` не менялся, `git diff --cached` пуст, коммитов и push не выполнялось):

```text
 M "Report_G-4 - Host Bridge integration foundation.md"
```

**Остановка:** работа остановлена после проверки и обновления отчёта. Следующий этап без отдельного разрешения пользователя не начинается.

### B.Финал. Финальная корректировка криптографической реализации (по двум замечаниям к разделу B)

**Дата:** 28.12.2026. **Ветка:** `main`. **Локальный `HEAD` на старте:** `802cfe0e6a0eac189851c106d910e6433454b677` (`802cfe0 G-4.1` — предыдущая корректировка вместе с разделом B уже была закоммичена пользователем, рабочее дерево на старте чистое). Коммитов и `push` в этой задаче **не выполнялось**.

#### 1. Замечание №1 — контекст HKDF (`BridgeInstanceId` и `handshakeContextId`)
- **Что изменено:** в `PilCryptoPrimitives.DeriveDirectionalSessionKeys` (`src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs`) добавлены обязательные параметры `string bridgeInstanceId` и `string handshakeContextId` (проверяются на непустоту — `null`/пустые/пробельные отклоняются `ArgumentException`). `BuildKeyInfo` дополнен полями **`BridgeInstanceId`** и **`handshakeContextId`** (строками с 4-байтной длиной LE в неразрывном бинарном `info` потоке).
- **Сохранено без изменений:** общий Adapter secret по-прежнему является **IKM** в HKDF-Extract (`PRK = HMAC-SHA256(key = salt, data = sharedSecret)`), соль остаётся `SHA256(ClientNonce || ServerNonce)`, метки направлений `K_HostToAddIn` и `K_AddInToHost` и схема `HKDF-Extract`/`HKDF-Expand` неизменны.
- **Полный текущий порядок полей в `info` каждого направления** (заменяет список полей в ранних описаниях разделов A/B): домен `"SolidPilot.PIL.E2E.DirectionalKey.v1"` (строка с длиной) → метка направления `"K_HostToAddIn"` или `"K_AddInToHost"` (строка с длиной) → `PilProtocol.ProtocolVersion` (`int32` LE) → `AdapterId` (строка с длиной) → `AdapterInstanceId` (строка с длиной) → **`BridgeInstanceId`** (строка с длиной) → **`handshakeContextId`** (строка с длиной).
- **Одинаковость контекста на обеих сторонах Host ↔ AddIn:**
  - Host (`PilHandshakeService.DeriveDirectionalKeysAsync(hello, serverNonceB64, handshakeContextId, ct)`) получает `hello.BridgeInstanceId` и `_handshakeContextId` из `PilBridgeSession` (вызов `PilBridgeSession.cs` обновлён — передаёт сохранённый `_handshakeContextId`, который равен `RequestId` принятого `PilHello`).
  - Тестовый AddIn (`SimulatedE2EClient` в тестовом runner) передаёт в ту же функцию свой `bridgeInstanceId` и тот же `contextId` (`RequestId` отправленного `PilHello`).
  - Проверено тестом на **живой сессии**: ключи, выведенные Host (`_sendKey`/`_receiveKey` внутреннего `PilEndToEndEndpoint`) побайтово равны независимо пересчитанным ключам AddIn, а ключ отправки Host равен ключу приёма AddIn и наоборот.

#### 2. Замечание №2 — согласованное строгое поведение при границе 64-битного счётчика
- **Правило:** последнее значение sequence, допустимое как обычная рабочая операция, — **`long.MaxValue - 1`** (константа `PilSessionSequenceGuard.MaxNormalSequence = long.MaxValue - 1 = 9223372036854775806`). Пограничное значение **`long.MaxValue` никогда не обрабатывается и не передаётся как обычная рабочая операция**.
- **Входящий счётчик (`TryAcceptInbound`):**
  - если `_inboundExhausted` уже `true` → `false`;
  - если `sequence == long.MaxValue` (пограничный кадр) → выставляет `_inboundExhausted = true` и возвращает `false` **без записи `MaxValue` в `_lastInboundSequence` и без возврата кадра для dispatch** — даже если MAC этого кадра полностью валиден;
  - остальные значения проверяются прежними правилами (`1 .. long.MaxValue - 1`, `> last`, повтор и меньшие отклоняются без сдвига счётчика).
  - `PilEndToEndEndpoint.VerifyInboundFrame` при этом отказе возвращает `Accepted = false, ErrorCode = SequenceExhausted` (по `IsInboundExhausted` — сам `PilProtectedTransport.cs` не потребовалось менять, SHA-256 не изменился). В `PilBridgeSession` любой отказ верификации завершает сеанс в терминальном `Disconnected` с `LastErrorCode = SequenceExhausted` **до** вызова `HandleAuthenticatedMessageAsync`.
- **Исходящий счётчик (`TryNextOutbound`):**
  - выдаёт значения строго до `long.MaxValue - 1` включительно (`1 .. long.MaxValue - 1`);
  - если следующий номер стал бы пограничным `long.MaxValue` (`_nextOutboundSequence >= MaxNormalSequence`) или `_outboundExhausted` уже `true` → выставляет `_outboundExhausted = true`, ставит `sequence = 0` и возвращает `false` — **пограничный кадр `long.MaxValue` не создаётся и не отправляется**;
  - `PilBridgeSession` при этом ловит `PilIntegrationException(SequenceExhausted)` на записи, немедленно закрывает сеанс с отказом (`LastErrorCode = SequenceExhausted`, `Disconnected`, закрытие потока) и не увеличивает `CommandDispatchCount`.
- Таким образом входящий и исходящий счётчики ведут себя **симметрично и строго**: после последней штатной операции (или уже при попытке передать/принять пограничный кадр) выполняются отказ сеанса, отсутствие переполнения и невозможность выполнения новых операций; пограничный кадр никогда не проходит как обычная рабочая операция.

#### 3. Изменённые файлы и затронутые компоненты
Изменены **3 файла кода/тестов** (+ этот файл отчёта = 4 пути в `git status`):
1. `src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs` — контекст `BridgeInstanceId`/`handshakeContextId` в `DeriveDirectionalSessionKeys`, `BuildKeyInfo` и `DeriveDirectionalKeysAsync`.
2. `src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs` — передача `_handshakeContextId` в `DeriveDirectionalKeysAsync`; строгий предел `MaxNormalSequence` в `PilSessionSequenceGuard` (`TryAcceptInbound` и `TryNextOutbound`).
3. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` — обновлены сигнатуры вызовов HKDF в `SimulatedE2EClient`, группе 17 и `DerivePairForTest` (в тесте подписи кадров сессии передаются точные `BridgeInstanceId` и `LastHandshakeContextId` сессии); обновлён тест границы в группе 22 под новое правило; добавлена **группа 23** адресных тестов `TestG4FinalCryptoBoundaryGroup`.
4. `Report_G-4 - Host Bridge integration foundation.md` — добавлено подразделение B.Финал.

Не менялись (SHA-256 и `git diff` подтверждают): `PilProtectedTransport.cs` (`1335230dd186804ba9dc23474f9fd1150e6b2c27816733e5d2f2945dd6100ce8`), `Program.cs` хоста (`3fe2a9f0fb44924d3ce36186be66d75a60c715cf02ac01b63cfb7942c33dc8e6`), `SchemaMigrator.cs`/SQLite, `Contracts/Ipc/IpcEnvelope.cs` (`6edf33b74661ae4f15a5b768b3530b280ad3fa0263f55a05f0c29c12af8ebda3`) и `IpcMessageCodec.cs` (`52f3845dcff0c462b70451fe7d5365ce97ba8f0614aa191194e441cbb34bb0ab`) — UI IPC, Bridge lifecycle и архитектура не тронуты. `.sln` (`d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4`), все 4 основных `.csproj` (SHA-256 как в начале раздела B), `CLAUDE.md` и `_V1.md` неизменны. Новых проектов, NuGet и зависимостей нет; реального Pairing, CM и SOLIDWORKS AddIn нет. `PilOperationCoordinator.cs` не создан.

#### 4. Сборка и полный регрессионный прогон (фактические команды и результаты)
Команды сборки (выполнены фактически, коды выхода без конвейеров):
- `dotnet build src/SolidPilot.Contracts/SolidPilot.Contracts.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit code = 0, 0 предупреждений, 0 ошибок**.
- `dotnet build src/SolidPilot.Core/SolidPilot.Core.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit code = 0, 0 предупреждений, 0 ошибок**.
- `dotnet build src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit code = 0, 0 предупреждений, 0 ошибок**.
- `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers` → **exit code = 0, 0 предупреждений, 0 ошибок**.

Полный тестовый прогон в изолированном контуре (только `%TEMP%` БД с GUID, `SOLIDPILOT_DB_PATH` и проверенные пути, pipe `SolidPilot.Test.*`):
`./integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe`

Выполнено **два последовательных полных прогона на итоговом коде**:
- **Прогон 1: `SUMMARY: Passed = 2508, Failed = 0, Total = 2508` — exit code = 0.**
- **Прогон 2: `SUMMARY: Passed = 2508, Failed = 0, Total = 2508` — exit code = 0.**
- `Skipped = 0` (механизма пропуска нет). После прогонов проверка PowerShell дала **0 процессов** runner и **0 процессов** `SolidPilot.ApplicationHost`. Контроль неизменности пользовательской БД (размер и mtime `%LOCALAPPDATA%\SolidPilot\solidpilot.db`) прошёл в обоих прогонах.

Разбивка по группам (совпадает в обоих прогонах):
- Регрессия групп 1–16 (G-1, G-1.3, G-2, G-2.1, G-3): **2122 passed / 0 failed**;
- Группа 17 (криптопримитивы HKDF/HMAC, теперь и с `BridgeInstanceId`/`handshakeContextId`): **45/0**;
- Группа 18 (сессия/направления/PreAuth/разрывы на защищённом канале): **102/0**;
- Группа 19 (границы Pairing/секретов): **23/0**;
- Группа 20 (Fail-Closed реестра): **11/0**;
- Группа 21 (реальные дочерние Host процессы, UI IPC регрессия, `L-Bridge-A`): **25/0**;
- Группа 22 (E2E через непрозрачный Bridge, подмена полей, replay/sequence, обновлённая граница): **142/0** (на 1 проверку больше прежних 141 из-за добавленной проверки последнего штатного значения `MaxNormalSequence` в обновлённом тесте границы);
- **Группа 23 (НОВЫЕ адресные тесты на оба замечания — 5 тестовых `RunTest` сценариев, фактический итог runner: 36 passed / 0 failed)**:
  1. Побайтовое равенство ключей Host и AddIn на реальной сессии + равенство `handshakeContextId` на обеих сторонах + работоспособность защищённой регистрации;
  2. Смена только `BridgeInstanceId` меняет оба ключа, смена только `handshakeContextId` меняет оба ключа, смена секрета-`IKM` меняет оба ключа, ключи направлений различны, отказ `null`/`""`/`"   "` для каждого из двух полей контекста, чужой кадр с ключом другого контекста не проходит MAC;
  3. Граничные значения на уровне endpoint/guard: `MaxNormalSequence` константа, последнее штатное исходящее = `MaxNormalSequence`, следующий вызов бросает `SequenceExhausted` (не выпуская `MaxValue`), приём `MaxNormalSequence` проходит, а валидно подписанный пограничный `MaxValue` отклоняется с `SequenceExhausted` без записи в `_lastInboundSequence`, дальнейшие кадры после исчерпания отклоняются, чистый приёмник на `MaxValue` держит счётчик `0`;
  4. **На живой сессии Host** входящий пограничный кадр `Sequence = long.MaxValue` с **валидным MAC** по трубе → сеанс завершается отказом `Disconnected` / `SequenceExhausted`, **кадр не проходит в `HandleAuthenticatedMessageAsync`** (`LastDispatchedMessageType` не меняется) и внутренний счётчик `_lastInboundSequence` не увеличивается;
  5. **На живой сессии Host** исходящий guard на лимите (`MaxNormalSequence`) → следующая команда отклоняется с `SequenceExhausted`, **ни один кадр не отправлен** (`CommandDispatchCount` не изменился), сеанс терминально `Disconnected`.
- Плюс 2 проверки вне групп (контроль пользовательской БД). Сумма: 2122 + 45 + 102 + 23 + 11 + 25 + 142 + 36 + 2 = **2508**.

**Честная отметка о промежуточном прогоне перед финальным:** первый прогон с группой 23 дал `Passed = 2507, Failed = 1` из-за ошибки сравнения строки в самом тесте (`string == object` через рефлексию сравнивало ссылки, а сериализатор создал новый экземпляр `string` — там же было единственное предупреждение `CS0253`). Сами байты ключей Host и AddIn уже совпадали; проверка заменена на `string.Equals(..., StringComparison.Ordinal)`. После этого сборка 0/0 и оба полных прогона дали **2508/2508, Failed = 0**.

#### Итоговый `git status` после финальной корректировки

Ветка `main`, `HEAD = 802cfe0e6a0eac189851c106d910e6433454b677` (коммиты не делались, индекс не менялся — `git diff --cached` пуст, untracked-файлов нет). `git diff --stat` по коду до записи отчёта: 3 файла, +245 / −34 строки. Фактический вывод `git status --short --untracked-files=all` после записи отчёта:

```text
 M "Report_G-4 - Host Bridge integration foundation.md"
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs
 M src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs
 M src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs
```

**Остановка:** финальная корректировка и регрессионный прогон выполнены. Следующий этап без отдельного разрешения пользователя не начинается. Представлено на проверку.

---

## C. Синхронизация G-4.4 после закрытия замечаний G-4.3 (29.12.2026, документальное дополнение)

Раздел C — **актуальное действующее описание дополнений** поверх «B.Финал». Оно фиксирует решения пользователя, принятые уже после первичных отчётов, и фактический код коммита **`b8c3882 G-4.3`** (коммит сделан самим пользователем поверх `1a19367 G-4.2`). Сам текст разделов 1–13, «Дополнения A» и «Дополнения B» выше не переписывался — история решений сохранена, а их замены указаны явно. Специализированный отчёт реализации и тестов G-4.3: **`Report_G-4.3 — MAJOR Findings Resolution.md`**.

### C.1. Хронология решений (трассируемость, а не переписывание истории)
- **Исходный план `_V1.md`** предполагал G-4 как сервер плеча T1 с `PreAuth`/`Authenticated` (без готового HMAC до закрытия `OQ-V1-03`), отдельный класс `PilOperationCoordinator.cs`, CM-реализацию `AdapterSecretStore.cs` и (в `R-09`, строках 555, 586, 999, 1155, 1185) — модель вытеснения старой сессии новой при повторном входе с тем же `AdapterId`.
- **Задание пользователя G-4:** отдельно разрешило G-4 (с точечной правкой `Program.cs` по F.1) и закрыло `OQ-V1-03` таблицей параметров (HMAC-SHA256, HKDF-SHA256, общий секрет 32 байта CSPRNG, nonce 32 байта Base64URL без padding, `PairingGrant` одноразовый 256 бит TTL 300 с, strict sequence 64 бита по направлениям). Пользователь прямо запретил создавать реальный Pairing и обращаться к CM, из-за чего CM-класс и реальное Pairing не реализовывались (`OQ-V1-04`).
- **Корректирующие задания пользователя G-4 (E2E) → G-4.2:** ввели сквозную аутентификацию Host ↔ AddIn с непрозрачным Bridge без секретов/ключей; исправили HKDF (общий секрет — IKM); ввели два направленных ключа и HMAC рабочих кадров в отдельной оболочке `PilProtectedFrame` (без изменения `IpcEnvelope`/UI IPC); потребовали оставить операции внутри `PilBridgeSession` **без `PilOperationCoordinator.cs`**; затем в G-4.2 добавили `BridgeInstanceId` и `handshakeContextId` в `info` HKDF и строгий предел счётчика `MaxNormalSequence = long.MaxValue - 1` с отказом сеанса на пограничном `long.MaxValue`.
- **Приёмка G-4** (отчёт **`Приёмка G-4 — Host_Bridge Integration Foundation.md`**, снимок на `1a19367`): вердикт **`ACCEPT WITH CONDITIONS`** (0 BLOCKER, 2508 passed). Выделены 3 замечания класса MAJOR: `F-MAJ-01` (нет таймаута ожидания регистрации), `F-MAJ-02` (несогласованность повторного входа с `R-09`), `F-MAJ-03` (E2E-код в `ApplicationHost` несовместим с `net48` AddIn).
- **Задание пользователя G-4.3 и его решения:** пользователь утвердил конкретные решения по всем трём пунктам; реализация выполнена, проверена и закоммичена самим пользователем (`b8c3882 G-4.3`).
- **Задание G-4.4 (настоящее документальное дополнение):** синхронизированы только неуправляющие отчёты и `PROGRESS.md`; код, тесты и управляющие документы (`CLAUDE.md`, `_V1.md`) не менялись.

### C.2. F-MAJ-01 — таймаут ожидания `AdapterRegistration` (30 секунд)
- После успешного handshake (`ClientProof` проверен, доверие `Active` подтверждено, ключи выведены) Host переходит в `Authenticated` и ждёт `AdapterRegistration` не более **30 секунд** (`PilBridgeSessionOptions.DefaultRegistrationTimeoutSeconds = 30`, свойство `RegistrationTimeout` по умолчанию `TimeSpan.FromSeconds(30)`).
- При истечении срока: соединение закрывается, сессия терминально переходит в `Disconnected` и **не становится `Ready`**, `finally` в `RunAsync` вызывает `TerminateSession` и освобождает CTS и `Stream`, сервер `PilBridgeServer` освобождает серверный экземпляр pipe и создаёт новый — слот доступен новому подключению.
- Диагностика на стороне сервера при чистом таймауте: `LastDisconnectReason = "RegistrationTimeout"`, `LastErrorCode = OperationTimeout` (best-effort защищённый `PilError` с безопасным текстом перед закрытием). Поздняя регистрация (даже с валидным MAC старой сессии) **не принимается** и не попадает в dispatch; повторное использование закрытой сессии невозможно.
- Одновременные события разрешены без гонки: проверка отмены таймера сразу после чтения кадра до обработки; перед выставлением `Ready` таймер сначала снимается (`CancelAfter(Timeout.InfiniteTimeSpan)`), затем повторно проверяется `IsCancellationRequested`. Остановка Host (`hostShutdownToken`) имеет приоритет ветки закрытия (`LastDisconnectReason = "HostShutdown"`) и **не ждёт 30 секунд**.
- Таймаут касается только ожидания регистрации — **он не отменяет и не путается с предварительным `PilProtocol.DefaultCommandTimeoutSeconds = 30`**: последний по-прежнему остаётся предварительным дефолтом таймаута команды `OperationTimeout`.
- Подтверждение (из G-4.3): группа **24** runner (`85/85` проверок) — все 6 сценариев Этапа A задания G-4.3 плюс гонка EOF/таймаута, в т.ч. серия из 8 гонок на границе дедлайна.

### C.3. F-MAJ-02 — строго последовательная модель подключений без вытеснения
- **Утверждённое решение V1:** одновременно допускается только одно активное подключение; новое подключение **не вытесняет** действующую сессию, даже если `AdapterId` совпадает; принятие нового подключения возможно **только после завершения предыдущего соединения или обнаружения его потери**; реестр активных сессий по `AdapterId` не создаётся; механизм вытеснения не реализуется.
- Фактическая реализация (`PilBridgeServer.cs`): серверный Named Pipe `maxNumberOfServerInstances = 1` (`CurrentUserOnly`), последовательный цикл `await session.RunAsync(...)` — следующий клиент ОС ожидает освобождения pipe instance и не создаёт `PilBridgeSession`, пока предыдущая сессия не завершена. Словаря сессий по `AdapterId` в `Program.cs` и сервере нет. Код сервера G-4.3 не переписывался (изменён XML-комментарий с фиксацией модели).
- **Замена `R-09`:** формулировки `_V1.md` про вытеснение старой сессии (`:555`, `:586`, `:999`, `:1155`, `:1185`) и удаление записи из словаря живого реестра (`:630` в связке с `:623` «одно на активный `AdapterId`») **признаны несоответствующими утверждённому решению V1 и заменёнными строго последовательной моделью без вытеснения** (решение пользователя в задании G-4.3 §2 F-MAJ-02). Сам `_V1.md` не редактировался — синхронизация управляющего документа ждёт отдельного разрешения.
- Подтверждение (из G-4.3): группа **25** runner (`37/37` проверок), включая тест с очередью второго клиента без параллельных активных сессий и тест на **реальном дочернем `ApplicationHost.exe`** (живая сессия не вытесняется, UI pipe работает, reconnect после закрытия с новым `HostSessionId`, штатный выход Host кодом `0`).

### C.4. F-MAJ-03 — фактическое размещение общих E2E-компонентов (`Contracts`, `SolidPilot.Contracts.Pil.E2E`)
С G-4.3 общие проводные E2E-компоненты находятся в существующем проекте **`SolidPilot.Contracts`** (`netstandard2.0`, C# 7.3, без NuGet и без ссылок на проекты), в **CLR namespace `SolidPilot.Contracts.Pil.E2E`**, папка **`src/SolidPilot.Contracts/Pil/E2E/`**:

| Файл в `src/SolidPilot.Contracts/Pil/E2E/` | Типы (все в namespace `SolidPilot.Contracts.Pil.E2E`) |
|---|---|
| `PilCryptoPrimitives.cs` | `PilCryptoPrimitives` — канонический Base64URL, nonce CSPRNG, HMAC-SHA256 proofs (`ClientProof`/`ServerProof`), HKDF-SHA256 `DeriveDirectionalSessionKeys`, `FixedTimeEquals` (XOR-цикл BCL) |
| `PilProtectedTransport.cs` | `PilEndToEndDirections`, `PilProtectedFrame` (`[DataContract(Namespace = "urn:solidpilot:pil.e2e.transport")]`, прежние 9 полей и `Order`/`IsRequired`/`EmitDefaultValue`), `PilProtectedFrameCodec`, `PilInboundVerificationResult`, `PilEndToEndEndpoint` |
| `PilSessionSequenceGuard.cs` | `PilSessionSequenceGuard` (`MaxNormalSequence = long.MaxValue - 1`, строгий монотонный счётчик) |
| `PilIntegrationException.cs` | `PilIntegrationException`, `PilIntegrationErrorCodes` (все строковые коды ошибок прежние) |

**Что остаётся в `src/SolidPilot.ApplicationHost/Integration/` (5 файлов `.cs`, все в прежнем namespace `SolidPilot.ApplicationHost.Integration`):**
- `PilBridgeServer.cs`, `PilBridgeSession.cs`, `BridgeProcessController.cs` — жизненный цикл сервера и сессии Host;
- `PilHandshakeService.cs` — Host-сервис `PilHandshakeService` (читает секрет из `IAdapterSecretStore`), `PilDirectionalKeyPair`, `internal PilTestFixtureSecretStore` (класс `PilCryptoPrimitives` отсюда **перенесён** в `Contracts`);
- `PilPairingService.cs` — `IPairingConsentProvider`, `TestOnlyPairingConsentProvider`, `PilPairingService` (in-memory TestOnly гранты).

Старые файлы `src/SolidPilot.ApplicationHost/Integration/PilProtectedTransport.cs` и `.../PilIntegrationException.cs` **удалены после переноса** — в решении существует ровно один экземпляр каждого общего типа. Файл `AdapterSecretStore.cs` остаётся в `src/SolidPilot.ApplicationHost/Security/` (интерфейс секретов + тестовый вектор, без CM).

**Почему неймспейс именно `SolidPilot.Contracts.Pil.E2E`, а не `SolidPilot.Contracts.Pil`:**
инвариант G-1 (неизменённый тест группы 5 runner) требует, чтобы в точном неймспейсе `SolidPilot.Contracts.Pil` было **ровно 14 `[DataContract]` DTO** с `urn:solidpilot:pil`. Дочерний неймспейс сохранил этот инвариант **без правки ни одного теста групп 1–23** и одновременно поместил общие типы внутрь сборки `SolidPilot.Contracts.dll`. Будущему AddIn на `.NET Framework 4.8` достаточно разрешённой по `R-02` ссылки только на `SolidPilot.Contracts.csproj` (`using SolidPilot.Contracts.Pil;` и `using SolidPilot.Contracts.Pil.E2E;`) — ссылки AddIn на `ApplicationHost` **не требуется**.

**Переносимость на .NET Framework 4.8 при сохранении криптографии и протокола:**
- `System.Text.Json` в `ExtractOperationId` заменён чистым BCL-парсером верхнего уровня JSON (паритет с `System.Text.Json` проверен на 32 сложных входах); в сборке `Contracts` нет ссылок на `System.Text.Json` и `ApplicationHost`/`Core`/`Sqlite`;
- `RandomNumberGenerator.GetBytes(int)` заменён на `RandomNumberGenerator.Create().GetBytes(byte[])` (те же 32 байта CSPRNG);
- `CryptographicOperations.FixedTimeEquals` заменён на `PilCryptoPrimitives.FixedTimeEquals` — цикл XOR-аккумулятора без раннего выхода по содержимому (рекомендован прямо в `_V1.md:521`); результат сравнения идентичен;
- алгоритмы HKDF-SHA256 (IKM = общий секрет) и HMAC-SHA256, все доменные строки, порядок байтов входа, направленность ключей, порядок **структура → MAC → `Direction` → sequence → dispatch**, правила границы счётчика и **сериализованный JSON кадра (`PilProtectedFrame`)** побайтово прежние — доказано независимыми векторами Python (`hmac`/`hashlib`, RFC 5869), побайтовым сравнением JSON-строки кадра и фактическим исполнением `SolidPilot.Contracts.dll` в реальном **.NET Framework 4.8.9310.0 CLR** (9/9 проверок с теми же значениями векторов, что и в `net10.0`).

### C.5. Проверенные результаты G-4.3 (цитируются из `Report_G-4.3`, в G-4.4 не перезапускались)
- Сборка всех **4 проектов Solution** (`Contracts`, `Core`, `ApplicationHost` через `dotnet build`; WPF `UI` `net48` через полный Visual Studio `MSBuild.exe` — все `exit 0`, 0 ошибок, 0 предупреждений) и внешнего runner `Pil.G1.Contracts.Tests` (`exit 0`).
- Два последовательных полных прогона runner на коде коммита `b8c3882`: **оба `Passed = 2834, Failed = 0, Total = 2834`, `Skipped = 0`, exit code = 0** (группы 1–23 = 2508 без изменения тестов + новые группы 24, 25, 26 = 85 + 37 + 204 = 326 проверок). Плюс отдельная проверка `SolidPilot.Contracts.dll` на .NET Framework 4.8 CLR — 9/9.
- В задаче G-4.4 исходный код и тесты не менялись, поэтому **сборка и тесты в G-4.4 не запускались** (по §6 задания G-4.4); между коммитом кода `b8c3882` и снимком G-4.4 код идентичен (`git diff b8c3882` затрагивает только документы синхронизации).

### C.6. Статусы замечаний приёмки после G-4.3 и открытые пункты к будущему G-5
**Статусы MAJOR (действующие):**
- **F-MAJ-01 — `RESOLVED`** (таймаут 30 с реализован и покрыт тестами группы 24).
- **F-MAJ-02 — `RESOLVED` в коде; документальная синхронизация управляющего документа (`_V1.md`) ожидает отдельного разрешения.** Это документальное отставание текста плана, а **не дефект реализованного кода** (код и тесты соответствуют решению пользователя).
- **F-MAJ-03 — `RESOLVED`** (общие E2E-компоненты в `SolidPilot.Contracts`, namespace `SolidPilot.Contracts.Pil.E2E`, совместимость с `net48` доказана на реальном CLR 4.8).

**Открытые замечания класса MINOR — НЕ устранены, обязательны к включению в критерии приёмки будущего G-5:**
1. **F-MIN-01 (открыто, не исправлено в G-4.3/G-4.4):** тестовый клиент AddIn (`SimulatedE2EClient` в runner) вычисляет и фиксирует результат проверки `ServerProof` (`LastServerProofVerified`), но **не прерывает handshake при отрицательном результате** (продолжает отправлять `PilAuthResponse` и выводить ключи). Для будущего AddIn/клиентского узла в критериях приёмки G-5 должно быть обязательным: проверка `ServerProof` выполняется и проверяется **до отправки `PilAuthResponse` и до вывода сессионных ключей**, при неверном `ServerProof` handshake немедленно отклоняется без отправки `ClientProof` и без вывода ключей; должен быть негативный тест на неверный `ServerProof`.
2. **F-MIN-02 (открыто, не исправлено в G-4.3/G-4.4):** поведение тестового AddIn при потере связи и в состоянии `Suspended` проверено **частично** (полное состояние `Suspended`/`SafeCancelAttempted`/`OutcomeUnknownPendingSync` проверялось ручным вызовом отсоединённой модели `SimulatedAddInNode` без `HostSessionId` и без ветки «безопасная отмена невозможна»; на реальной проводной E2E-цепочке проверялся только факт EOF чтения и `Interrupted` на стороне Host). Для критериев приёмки G-5 должна быть обязательной проверка соответствующего поведения AddIn и Bridge на реальном транспортном пути (потеря Host / разрыв плеча → прекращение приёма новых операций, состояние `Suspended` и сброс привязки к старой сессии, попытка безопасной отмены активной операции, отсутствие дальнейших действий при невозможности безопасной отмены до сверки состояния, неопределённый результат без автоповтора).

**Прочее не относится к исправлениям G-4.3:** прочие замечания приёмки классов MINOR/`TECHNICAL DEBT`/`NOT VERIFIED` (`F-MIN-03`, `F-MIN-04` — по второй части про навигацию по отчёту G-4 и `PROGRESS.md` закрыта настоящей синхронизацией G-4.4; первая часть `F-MIN-04` про текст `_V1.md` остаётся до отдельного разрешения — см. ниже) и границы `OQ-V1-02`/`OQ-V1-04`/`OQ-V1-07` сохранены без изменений. Документальная неточность описания `LastDispatchedMessageType` в A.3.4 п. 5 (`:395`): фактически это свойство присваивается на входе в `HandleAuthenticatedMessageAsync` (до проверки внутреннего DTO); на отсечение битого MAC/replay/граничного sequence это не влияет, поскольку они отклоняются раньше в `VerifyInboundFrame`.

**Синхронизация `_V1.md` — осталась открытой отдельной задачей:**
текст `_V1.md` на диске не изменён в G-4.3 и G-4.4. Он по-прежнему содержит формулировки вытеснения `R-09` (`:555,586,999,1155,1185`) и записи словаря (`:623,630`), старые пометки о неразрешённости G-4 и открытом `OQ-V1-03`, не содержит правила таймаута регистрации 30 с и переноса E2E-типов в `Contracts/Pil/E2E/`. Полный точный перечень разделов и строк `_V1.md` с обоснованием каждой замены и готовыми предлагаемыми формулировками находится в разделах 4–6 отчёта **`Report_G-4.4 — Documentation Synchronization.md`**. Редактирование `_V1.md` допускается только по отдельному явному разрешению пользователя.
