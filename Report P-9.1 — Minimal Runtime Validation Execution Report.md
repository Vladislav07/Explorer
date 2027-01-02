# Report P-9.1 — Minimal Runtime Validation Execution Report

Этап: **P-9.1 — Execute Authorized Minimal Runtime Validation** (выполнен строго один прогон по пользовательской EXECUTION authorization — «P-9.1 Live Runtime Validation Authorization»).

**Итоговый вердикт исполнителя: `PASS WITH LIMITATIONS`** (все функциональные, временные и безопасностные критерии постановки выполнены в одной-единственной попытке без сбоев; единственное ограничение относится к инструменту проверки путей модулей DLL внутри процесса SOLIDWORKS — подробно раздел 10). Подлежит независимой проверке и решению пользователя (`D-09`).

Дата/время формирования отчёта (UTC, часы машины): `2027-01-02T13:07:56Z`.
Локальный файл отчёта не коммитится и не публикуется агентом.

---

## 1. Точно выполненный scope (Exact scope executed)

Выполнен ровно один согласованный runtime-прогон цепочки **SOLIDWORKS 2019 AddIn ↔ Bridge ↔ ApplicationHost** на стратегии существующей изолированной БД P-8 без повторного Pairing:

- **Сделано агентом (read-only кроме разрешённых действий):**
  - Preflight (§1–§2): пересчёт манифеста и хэшей пакета B1, сверка установленных DLL с пакетом, проверка процессов, подготовка и проверка разрешённых путей `<LogsDir>` и `<EvidenceDir>`, read-only эталонный снимок реестра. Агент **не обращался** к P-8 БД (ни открытия, ни `Test-Path`, ни метаданных/хэша/SQL), production DB, Credential Manager и не писал в реестр.
  - После вашего подтверждения активации AddIn: проверка модулей/процесса SOLIDWORKS, read-only сверка реестра со снимком preflight, подтверждение активного серверного pipe AddIn в ОС (без подключения к pipes).
  - Подготовка проверенного лаунчер-блока для запуска одного Host с проверкой окружения перед стартом; последующий контроль `db_initialized` / `recoveredInterrupted`, переходов `Authenticated` и `Ready`, непрерывное **120-секундное пассивное наблюдение** (только чтение логов, PID/`StartTime`, `Process.Modules` и имён pipes в ОС — без подключения к pipes, без COM, без Ping и без CAD-команд), сбор копий логов и хэшей в одобренный `<EvidenceDir>`.
  - После вашего завершения процессов: только read-only проверка выхода процессов и pipes, чтение финальных оригиналов логов и сверка хэшей копий, перепроверка реестра, манифеста пакета и установленных DLL.
- **Сделано пользователем вручную (по явным требованиям постановки §3 и §9):**
  - Сам запустил SOLIDWORKS 2019 (через вставленный им в своё окно PowerShell проверенный блок с `$env:SOLIDPILOT_DIAGNOSTICS_DIR` и проверкой строки перед вызовом exe — `SLDWORKS.exe` не запускался агентом) и сам вручную включил `SolidPilot` через `Tools → Add-Ins`.
  - Сам вставил в новое своё окно PowerShell проверенный лаунчер-блок запуска Host и нажал Enter (`-ceq` проверка env прошла — иначе был бы `throw` до старта Host; Host работал foreground в видимом окне пользователя). Это сделано, чтобы на шаге §9.1 у владельца была видимая консоль для штатного `Ctrl+C`, а агенту не пришлось бы прибегать к запрещённому завершению процесса.
  - Сам по запросу агента (раздел 9) нажал `Ctrl+C` в окне Host и позже вручную закрыл SOLIDWORKS через меню выхода.

**Одобренные пути постановки, использованные без изменений:**
- Approved evidence path: `C:\Users\v.belov\AppData\Local\SolidPilot-P9-Isolated\evidence\P-9.1-20270102`
- Approved database path (строка, только как env для Host — агент файл БД никогда не трогал): `C:\Users\v.belov\AppData\Local\SolidPilot-P8-Isolated\solidpilot.db`
- Approved diagnostics path: `C:\Users\v.belov\AppData\Local\SolidPilot-P9-Isolated\logs`
- Пакет B1: `C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package`

---

## 2. Результаты Preflight (раздел 1–2 постановки)

Время preflight: `2027-01-02T12:50:35.759Z` — `2027-01-02T12:50:36.114Z` (UTC). Сводный результат: **`OVERALL_PREFLIGHT_PASS = True`**, ни одно условие не падало, ремонта и повторов не было.

| Пункт preflight из §1 постановки | Фактический результат | Статус |
|---|---|---|
| 1. Пакет P-9.1 release package B1 и полный манифест | `package-full-manifest.sha256` существует: `5 222` B, SHA-256 `1440c18ab35a609e4033dfff106f97da39c7ed3aa704f0c77e093947ae806830` (совпадает с эталоном P-9.0.1). Пересчёт всех строк: **49 OK / 0 BAD**; файлов на диске без манифеста = **49** (посторонних `unlisted` файлов = 0). Все 5 файлов `RequiredPublishFiles` Bridge присутствуют, `SolidPilot.ApplicationHost.exe` присутствует | PASS (`VERIFIED`) |
| 2. Установленные AddIn и Contracts DLL против пакета | В `C:\Program Files\SolidPilot\Integration\` ровно **2** файла: `SolidPilot.Pil.SolidWorksAddIn.dll` (`99 840` B, SHA-256 `4422e3008ce251bfd21d54133ba0345367c30b5717bb25936bf63e668131ca1b`) и `SolidPilot.Contracts.dll` (`116 224` B, SHA-256 `308bc6a2b4071f0cf0a675e96fa33fd5dda4b4e90f6cde67ae1e178ba57b58b7`) — оба **побайтово равны** файлам `addin\` пакета (`equal=True`). Три копии `Contracts.dll` внутри пакета (Host, Bridge, AddIn) также равны по хэшу | PASS (`VERIFIED`) |
| 3. Ни одного целевого процесса не запущено | `SLDWORKS` = **0**, `SolidPilot.ApplicationHost` = **0**, `SolidPilot.Pil.Bridge` = **0** (`SolidPilot.UI` = **0**) | PASS (`VERIFIED`) |
| 4. Точные пути diagnostics и evidence | Использованы в точности одобренные пути (без переименований и подмен) | PASS (`VERIFIED`) |
| 5. Создание каталогов только при разрешении; не перезаписывать evidence | До preflight ни `<LogsDir>`, ни `P-9.1-20270102` не существовали (`Test-Path` = `False`); оба созданы заново пустыми через `New-Item` (`-Force:$false`), перезапись ничего существовавшего невозможна | PASS (`VERIFIED`) |
| 6. Diagnostics пуст и не является reparse point | После создания: атрибуты `Directory`, `isReparse = False`; все существовавшие звенья родительского пути проверены на отсутствие `ReparsePoint` (`0`); в `<LogsDir>` **0** элементов как после preflight, так и после активации AddIn (непосредственно перед стартом Host) | PASS (`VERIFIED`) |
| 7. Evidence не перезапишет существующие файлы | `P-9.1-20270102` создан пустым (`0` элементов); перед сохранением каждого файла evidence в скриптах выполнялась проверка `Test-Path` и запрет перезаписи (выбрасывание исключения при существующем файле) | PASS (`VERIFIED`) |
| 8. Не открывать/не проверять/не хэшировать/не копировать P-8 БД | Путь P-8 БД использован агентом **только как текстовая строка** в блоке env. Ни одного файлового обращения по пути БД не выполнено | PASS (`VERIFIED` по факту выполненных команд) |
| 9. Не обращаться к CM напрямую | Агент не вызывал CM API и не перечислял записи CM | PASS |
| 10. Не писать в реестр | Записи в реестр не было ни в одном скрипте; выполнялось только read-only чтение конкретных значений узлов AddIn/CLSID для проверки неизменности (`Registry diffs = 0`) | PASS (`VERIFIED`) |
| §2 Environment | `SOLIDPILOT_DB_PATH` и `SOLIDPILOT_DIAGNOSTICS_DIR` заданы ровно одобренными значениями; в лаунчер-блоках выполнялись `Remove-Item Env:SOLIDPILOT_TEST_ISOLATION` и строгая проверка `-ceq` **до** запуска exe (`throw` при несовпадении — `SOLIDWORKS` и `Host` стартовали, значит проверки прошли). Отсутствие production fallback доказано тем, что Host стартовал только после прохождения `-ceq` с P-8 путём и открыл БД с существующей строкой доверия `Active` (при пустой новой БД был бы `PairingRequired`) | PASS (`VERIFIED`) |
| §3 Registry | Реестр проверен read-only **до** SOLIDWORKS, **после** ручной активации AddIn и **после** полного выхода SOLIDWORKS — **0** отличий на всех трёх точках. Значение `(default)` осталось `'0'` (`DWord`), `CodeBase`, `CLSID`, `ProgID`, `Title`, `Description` и состав ключей/подключей неизменны | PASS (`VERIFIED`) |

---

## 3. Идентификация процессов (Process identities)

| Компонент | Количество экземпляров | PID | `StartTime` (UTC) | Путь образа процесса | Живость в окне наблюдения и итог shutdown |
|---|---|---|---|---|---|
| ApplicationHost (из пакета B1) | **1** | `19836` | `2027-01-02T12:57:55.5130522Z` | `C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package\SolidPilot.ApplicationHost.exe` | Все 24 замера окна — тот же PID и тот же `StartTime`. После пользовательского `Ctrl+C` — **завершён** (`0` в `Get-Process` в `13:05:41Z`) |
| PIL Bridge (дочерний процесс Host, из пакета B1) | **1** | `28064` | `2027-01-02T12:57:55.8131594Z` | `C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe` | Все 24 замера — тот же PID и `StartTime`. После остановки Host — **завершён** (`0` в `Get-Process`), причина в логе `reason=HostEof` (закрытие stdin со стороны Host) и `bridge_process_exited` в логе Host с `gracefulStop=True; unexpected=False` |
| SOLIDWORKS 2019 (с активированным AddIn) | **1** | `28200` | `2027-01-02T12:52:19.6088791Z` | `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe` | Запущен пользователем до старта Host; все 24 замера — тот же PID/`StartTime`; события `addin-diagnostics.log` несут `component=AddIn; pid=28200`. После ручного закрытия пользователем — **завершён** (`0` в `Get-Process`) |
| UI (`SolidPilot.UI.exe`) | **0** (не запускался) | — | — | — | На всех 24 точках окна и до/после — `0` процессов `SolidPilot.UI` (поле `uiAbsent=True` во всех точках) |

Дополнительные подтверждения идентичности и дочерности:
- Bridge появился на `0.300` с позже старта процесса Host (`12:57:55.813` против `12:57:55.513`), до него и после него в системе ровно один процесс Bridge с путём в пакете B1, его `pid` (`28064`) совпадает с `pid` строк `bridge-diagnostics.log` и с полем `bridgePid` (полученным системным вызовом `GetNamedPipeClientProcessId`) во всех строках Host и AddIn, а его завершение произошло штатно по `HostEof` внутри механизма Host.
- Все 4 штатных Named Pipe компонентов существовали в ОС во время прогона (`SolidPilot.ApplicationHost.ipc.v1`, `SolidPilot.ApplicationHost.bridge.v1`, `SolidPilot.Pil.PairingCandidates.v1`, `SolidPilot.Pil.SwAddIn.v1`); после выхода всех процессов число оставшихся SolidPilot pipes в ОС = **0** (ни один сервер pipe и ни один процесс не остались висеть).

---

## 4. Результат инициализации базы данных (Database initialization result)

Дословная строка из `host-diagnostics.log` (также сохранена в копии `evidence-logs-manifest.json` и самом файле evidence):

```text
2027-01-02T12:57:55.7971799Z	db_initialized	cat=Ok	status=-	component=ApplicationHost; pid=19836; schema=2, recoveredInterrupted=0
```

| Показатель приёмки БД (раздел 5 постановки) | Фактический результат | Статус |
|---|---|---|
| `recoveredInterrupted` | Извлечённое целое число после `recoveredInterrupted=` = **`0`** (`0`, не «содержит 0» — полное значение `0`). Ни одна строка `Messages` со статусами `Pending`/`Streaming` механизмом `RecoverInterruptedMessagesAsync` **не изменялась** | PASS (`VERIFIED`) |
| Отсутствие `sqlite_init_failed` / сбоя инициализации БД | Событий `sqlite_init_failed` в `host-diagnostics.log` нет; штатное событие `db_initialized` (`cat=Ok`, `schema=2`) присутствует в единственном экземпляре от `pid=19836` | PASS |
| Запрет `PairingRequired` | Строки/отказы с `PairingRequired` отсутствуют; регистрация адаптера прошла с `reason=RegistrationAccepted` и `accepted=true` (строка `PilAdapters` `Status=Active` в выбранной БД найдена и подтверждена, session consent пройден) | PASS |
| Запрет candidate mode | Процесса в candidate mode не было: `ConnectCore` сразу использовал существующий секрет, первое событие соединения — штатный `addin_handshake_started` по `SwAddIn` pipe (не candidate pipe); в логах нет событий `cat=Pairing` и подключений кандидатов | PASS |
| Запрет отказа аутентификации | Событий `pil_authentication_failed`, `addin_authentication_failed`, `addin_server_proof_rejected` в журналах нет (`0`) | PASS |
| Путь БД и агент | Точный путь БД Host получен через `$env:SOLIDPILOT_DB_PATH`, проверенный `-ceq` до запуска в лаунчере. Агент файл БД и служебные файлы `-wal`/`-shm` ни разу не открывал, не проверял путь (`Test-Path` к БД не делался), не копировал и не выполнял SQL — путь БД в сам лог Host кодом не выводится, поэтому доказательство задания пути берётся из пройденной проверки `-ceq` в лаунчере и факта нахождения строки доверия `Active` именно этой БД | PASS (без чтения БД агентом) |
| Штатный файл настроек модели | Первая строка `host-diagnostics.log` — штатное событие старта Host `settings_loaded` (`cat=Local`, `json=Ok`) с указанием пути `C:\Users\v.belov\AppData\Local\SolidPilot\kimi-settings.json` — это обычный JSON-файл настроек модели (`KimiProviderOptions.Load()` в `Program.cs`), **не файл БД и не запись CM**; секретов в строке нет | Прозрачно отмечено |

---

## 5. Доказательства аутентификации и Ready (Authentication and Ready evidence)

### 5.1. Процесс Bridge (transport) — `bridge-diagnostics.log` (все строки `pid=28064`, `bridgeId=df987f90-d1b5-452e-b3e2-430ae71d7370`)

| UTC-время | Событие | Ключевые поля |
|---|---|---|
| `2027-01-02T12:57:55.9297481Z` | `bridge_process_started` | `reason=ProcessStarted; state=Created` |
| `2027-01-02T12:57:55.9354988Z` | `bridge_connecting_addin` | `state=ConnectingToAddIn; stage=T2` |
| `2027-01-02T12:57:55.9396928Z` | `bridge_t2_connected` | `leg=T2` (физическое pipe-соединение Bridge → AddIn) |
| `2027-01-02T12:57:55.9401461Z` | `bridge_t1_connected` | `leg=T1; stage=done` (физическое pipe-соединение Bridge → Host) |
| `2027-01-02T12:57:55.9402913Z` | `bridge_running` | `reason=StateEntered; state=Running` |

### 5.2. Host — `host-diagnostics.log` (строки `cat=PIL`, `pid=19836`, общий `sessionId`, `bridgeId`, `bridgePid`)

| UTC-время | Событие | Ключевые поля |
|---|---|---|
| `2027-01-02T12:57:56.0270792Z` | `pil_authentication_started` | `reason=PilHelloAccepted` — Host принял `PilHello` от AddIn, переданный Bridge через T2 → T1 |
| `2027-01-02T12:57:56.0396298Z` | `pil_authenticated` | `reason=Authenticated; code=-` — переход Host в `Authenticated` (проверка секрета/доказательства CM успешна) |
| `2027-01-02T12:57:56.0657155Z` | `pil_ready_entered` | `reason=Ready; code=-` — переход Host в `Ready` после проверки строки `Active` в `PilAdapters` и consent |
| `2027-01-02T12:57:56.0694633Z` | `pil_registration_result_sent` | `reason=AdapterRegistrationResultSent` |

### 5.3. AddIn — `addin-diagnostics.log` (строки `cat=PIL`, `pid=28200` — тот самый PID `SLDWORKS.exe`)

| UTC-время | Событие | Ключевые поля |
|---|---|---|
| `2027-01-02T12:57:56.0005672Z` | `addin_handshake_started` | `reason=PilHelloSent` |
| `2027-01-02T12:57:56.0305748Z` | `addin_server_proof_verified` | `reason=ServerProofVerified` — AddIn проверил `ServerProof` от Host |
| `2027-01-02T12:57:56.0425778Z` | `addin_authenticated` | `reason=IsAuthenticated`, extra **`isAuthenticated=true`** — переход AddIn в `Authenticated` |
| `2027-01-02T12:57:56.0715830Z` | `addin_registration_result_received` | `reason=RegistrationAccepted`, **`accepted=true`** (Host принял регистрацию) |
| `2027-01-02T12:57:56.0746198Z` | `addin_source_state_sync` | `reason=SourceStateSyncPassed`, `code=-`, extra **`syncOk=true`** — штатный `SourceStateSync` на STA завершён успешно |
| `2027-01-02T12:57:56.0746198Z` | `addin_ready_entered` | `reason=ReadyEntered`, extra **`state=Ready`** и **`isAuthenticated=true`** — AddIn вошёл в `Ready` |

### 5.4. Проверка требований раздела 6 постановки

| Требование §6 | Проверенное фактическое значение | Итог |
|---|---|---|
| Host authentication success | `pil_authenticated` (`reason=Authenticated`) на `12:57:56.0396298Z` от `pid=19836` | PASS |
| AddIn authentication success | `addin_authenticated` (`isAuthenticated=true`) на `12:57:56.0425778Z` от `pid=28200` | PASS |
| SourceStateSync completion | `addin_source_state_sync` (`reason=SourceStateSyncPassed`, `syncOk=true`) на `12:57:56.0746198Z` | PASS |
| Host Ready | `pil_ready_entered` (`reason=Ready`) на `12:57:56.0657155Z` | PASS |
| AddIn Ready | `addin_ready_entered` (`state=Ready; isAuthenticated=true`) на `12:57:56.0746198Z` | PASS |
| Совпадение `sessionId`, `adapterId`, bridge-идентификаторов | Во всех сессионных событиях: `sessionId = a17f1d8e-ba45-4a48-a9b0-02bfa18f393a` (в Host `sessionId=` и в AddIn событиях после получения `regRes` — в `pil_ready_entered` и `addin_ready_entered` значения одинаковы до символа), `adapterId = 0f2658fb-f619-42c5-b3da-c13561049d09`, `bridgeId = df987f90-d1b5-452e-b3e2-430ae71d7370` (общий с Bridge), `bridgePid = 28064` (равен реальному PID процесса Bridge) | PASS |
| Разница между событиями Ready ≤ 5 с | `addin_ready_entered (12:57:56.0746198Z) − pil_ready_entered (12:57:56.0657155Z)` = **0.0089043 с (≈ 8.9 мс)** — лимит 5 с соблюдён с запасом | PASS |
| Ready в пределах 45 с | От `StartTime` процесса Host (`12:57:55.5130522Z`) до позднего события `Ready` (`12:57:56.0746198Z`) — **0.5615676 с (≈ 0.56 с)** — лимит 45 с соблюдён | PASS |
| COM и CAD-команды | Внешний COM агентом/скриптами = **0**; CAD-команды и операции с моделью = **0**; внутри AddIn выполнен только штатный вызов протокола `SourceStateSync` (`VerifyStateForNewSession` → один read-only `_sw.RevisionNumber()` на STA, что подтверждено событием `syncOk=true` и последующим `addin_ready_entered` по коду `AddInPipeServer.cs:289–305`). `Ping` и `GetCadStatus` не вызывались | PASS |

---

## 6. Пассивное наблюдение 120 секунд (120-second observation)

### 6.1. Главное активное непрерывное наблюдение проверяющего

- **Начало цикла наблюдения (UTC):** `2027-01-02T13:00:40.8422314Z`.
- **Окончание цикла наблюдения (UTC):** `2027-01-02T13:02:40.8611124Z`.
- **Фактическая длительность непрерывного активного окна:** **`120.019` секунды** (`ACTUAL_ELAPSED_SEC = 120.019`) — ровно 120 секунд пассивного наблюдения.
- **Контрольные точки (опрос в реальном времени каждые 5 с):** **24** точки (`index 0..23` с интервалом ~5.00 с между соседними замерами — от `13:00:40.880Z` до `13:02:35.854Z`, финал окна на `13:02:40.861Z`).
- **Результат:** `ALL_POINTS_NO_FAIL = True`, `VIOLATIONS_COUNT = 0`.
  - На всех 24 точках процессы Host (`19836`), Bridge (`28064`) и SOLIDWORKS (`28200`) **живы**, ровно по **1** экземпляру каждого, с неизменными `StartTime` (`hostAliveExact=True`, `bridgeAliveExact=True`, `swAliveExact=True` на 24/24 точках); UI отсутствует (`uiAbsent=True` на 24/24).
  - Серверный pipe `\.\pipe\SolidPilot.Pil.SwAddIn.v1` присутствует в пространстве имён ОС на **24/24** точках (живой сервер AddIn внутри процесса SOLIDWORKS).
  - В трёх журналах **не появилось ни одной строки** за весь период: размеры файлов на всех 24 точках оставались ровно **`1 731` / `946` / `2 030` байт**, число строк — ровно `6 / 5 / 6`. Ни одного события разрыва (`pil_ready_lost`, `addin_ready_lost`, `addin_connection_ended` и др.), ошибки или `cat=Pairing` (`stopEventHits` = `[]` на 24/24 точках).
  - Никаких `Ping`, `GetCadStatus`, CAD-команд, дополнительных handshake и завершений процессов агентом за время окна не выполнялось.

### 6.2. Проверка канонического 120-с интервала от входа в `Ready` (`T_ready0`) и хронология честно

- Момент входа в `Ready` (позднее из двух `Ready`): `T_ready0 = 2027-01-02T12:57:56.0746198Z`; канонический интервал 120 с от него заканчивается `T_canonical_end = 2027-01-02T12:59:56.0746198Z`.
- Между `T_ready0` и началом моего активного цикла опроса (`13:00:40.842Z`) прошло около `164.77` с — это время заняло письменное чат-общение с пользователем (ожидание вставки блока и ответа «Host запущен»). Поэтому относительно канонического интервала активный периодический опрос проверяющим покрыл его **хвостовую часть (~44.1 с до `T_canonical_end`)** и далее вышел за него.
- При этом **непрерывное существование тех же процессов и неразрывность сессии на всём каноническом интервале `[T_ready0; T_canonical_end]` доказаны независимо от времени моих замеров**:
  1. Все три процесса сейчас и на протяжении нашего 120-с цикла имеют PID и `StartTime`, которые предшествуют `T_ready0` (`12:57:55.513Z`, `12:57:55.813Z`, `12:52:19.609Z`). Поскольку процесс с данным `StartTime` мог родиться только в свой `StartTime`, существование в ОС процессов с этими же PID и неизменными `StartTime` через 165+ секунд после `T_ready0` строго исключает их завершение или перезапуск на интервале между `T_ready0` и концом цикла наблюдения (`13:02:40.861Z`).
  2. В оконной копии логов (снятой до shutdown на `13:03:18Z`) **последняя строка каждого лога имеет метку времени `12:57:56.07…Z` — время входа в `Ready`** (и старта, до `T_ready0`). На всём интервале от `T_ready0` до момента снятия оконной копии (более **322 секунд** без разрыва) в журналах **нет ни одного события после `T_ready0`** (никаких событий потери соединения или изменения состояния сессии).
- Суммарное непрерывное пребывание сессии в стабильном `Ready` от `T_ready0` до штатного сигнала остановки (`pil_ready_lost` с `reason=HostShutdown` на `13:04:05.9423247Z`) составило **369.868 секунды (≈ 6 мин 10 с)**.

### 6.3. Проверка «модули AddIn и Contracts остаются загружены» — результат и ограничение инструмента

- Выполнялась разрешённая **read-only module path inspection** через `Process.Modules` процесса SOLIDWORKS на всех 24 точках окна (общее число видимых Win32-модулей держалось на уровне `518` — см. `observation-record.json`).
- **Фактический результат Win32 `Process.Modules`:** модулей, чей `FileName` указывает на `C:\Program Files\SolidPilot\Integration\SolidPilot.Pil.SolidWorksAddIn.dll` или `...\SolidPilot.Contracts.dll`, в перечислении Win32 модулей **не отображается** (`winModAdd = False`, `winModCon = False` на 24/24 точках — точно так же, как и до запуска Host, когда сервер AddIn уже работал и слушал pipe). Сам агент модули никак не выгружал и не загружал.
- Почему удержание и работа AddIn в процессе SOLIDWORKS при этом подтверждены: (a) серверный pipe `SolidPilot.Pil.SwAddIn.v1` жив во все 24 точки (сервер поднимается только кодом `AddInPipeServer` внутри этого процесса); (b) за всю сессию нет ни одного события закрытия/потери соединения с AddIn (живой защищённый `RunProtectedLoopAsync` от `pid=28200`); (c) процесс SOLIDWORKS PID `28200` неизменен; (d) успешная загрузка `SolidPilot.Contracts.dll` через штатный обработчик AddIn `AssemblyResolve`, который берёт `Path.Combine(Path.GetDirectoryName(Assembly.Location), "SolidPilot.Contracts.dll")` — доказывает функциональную десериализацию контрактных типов до `addin_ready_entered`. Прямой же путь `FileName` этих DLL через Win32-список модулей в рамках разрешённого инструмента **`NOT VERIFIED` (инструмент путь не вернул)** — именно поэтому этот пункт вынесен в ограничение вердикта (раздел 10).

Запись всех 24 точек с фактическими булевыми полями и значениями размеров сохранена в файле `observation-record.json` в `<EvidenceDir>` (её хэш проверен неизменным после shutdown).

---

## 7. Три журнала, их хэши и собранное evidence (Three log hashes)

Все три копии собраны **до shutdown** (`13:03:18.529Z` — фаза `post-120s-observation-pre-shutdown`) в одобренный каталог `C:\Users\v.belov\AppData\Local\SolidPilot-P9-Isolated\evidence\P-9.1-20270102` с сохранением оригиналов в `<LogsDir>`. Перед записью проверялось отсутствие целевых файлов (перезапись запрещена и не применялась).

| Файл лога (имя совпадает в `<LogsDir>` и `<EvidenceDir>`) | Размер копии (байт) | SHA-256 копии | Совпадение с оригиналом в момент снятия | Хэш и размер копии неизменны после shutdown (сверено с манифестом) | Копия — точный побайтовый префикс финального оригинала |
|---|---:|---|---|---|---|
| `host-diagnostics.log` | **1 731** | `cf0797c3fed3bfeaf3a6d23769bf01298ba9d67b21ffc2c6c10a392910912d41` | Да (`True`, непустой, `< 2 MiB`) | Да (`manifestMatch=True`) | Да (`True`) |
| `bridge-diagnostics.log` | **946** | `f3ce4394c53d00dc270714357a71424f811d7eec0899c40e1b093bc929e5614a` | Да (`True`, непустой, `< 2 MiB`) | Да (`manifestMatch=True`) | Да (`True`) |
| `addin-diagnostics.log` | **2 030** | `16caebf70cebddae784dfc1156fe2dd70b9326dd012e2e99cada2b2447d6a784` | Да (`True`, непустой, `< 2 MiB`) | Да (`manifestMatch=True`) | Да (`True`) |

- Каждый журнал непустой (`> 0` B) и **меньше 2 MiB** (максимум 2 030 B из разрешённых 2 097 152 B). В `<LogsDir>` находятся ровно эти 3 файла (лишних файлов нет). После shutdown размеры и хэши **оригиналов** выросли только за счёт штатных строк завершения (см. §8), но и они остались `< 2 MiB` (`2 232` B — SHA-256 `149714485a5656ab2f54e20da69dd76f69b9e81ea54fa27a3693f4e2e2fabd87`; `1 553` B — SHA-256 `a03f5342e75d3715c3c9885ae29bd20413af06de1c0ddba18400156e3ef0ba7f`; `3 072` B — SHA-256 `fea87fe4dc4adba1172c3ce0f85481e5cb7c0852873b67a96859cdd8a8bb28c9`).
- Факт доказательства «копия — точный префикс оригинала» подтверждает, что оригиналы при штатной остановке только дописали строки в конец и ни один байт строк окна наблюдения не изменился задним числом.
- Секреты в evidence и в отчёте не включены: скан копий логов на длинные непрерывные hex-последовательности (≥56 знаков) дал **0** совпадений (`long_hex_sequences_count = 0` в манифесте); в логах записаны только служебные события и несекретные GUID-идентификаторы.

Все файлы, сохранённые в одобренном каталоге evidence (`P-9.1-20270102`, полный перечень — их SHA-256 пересчитаны при подготовке этого отчёта после завершения shutdown):

| Файл в `<EvidenceDir>` | Размер (байт) | Фактический SHA-256 на момент подготовки отчёта |
|---|---:|---|
| `addin-diagnostics.log` | 2030 | `16caebf70cebddae784dfc1156fe2dd70b9326dd012e2e99cada2b2447d6a784` |
| `bridge-diagnostics.log` | 946 | `f3ce4394c53d00dc270714357a71424f811d7eec0899c40e1b093bc929e5614a` |
| `evidence-logs-manifest.json` | 3069 | `9bc8ec9a414b1d51c844946fabad3b2105c10662dd7fcc62f58499a806c5bad3` |
| `host-diagnostics.log` | 1731 | `cf0797c3fed3bfeaf3a6d23769bf01298ba9d67b21ffc2c6c10a392910912d41` |
| `observation-record.json` | 22727 | `657c7dc49df5ab555733e7889cb63d35cce570a4d1b571de156cfcae96486cb9` |
| `preflight-baseline.json` | 2459 | `6789e21511ab13b578cca834ebf989f1d2d235eb637a73743cd29a18e16e55c9` |

---

## 8. Результат shutdown (Shutdown result)

Процедура раздела 9 выполнена вручную пользователем по запросу агента — **ни один процесс не завершался принудительно агентом** (`Stop-Process`, `taskkill` или `Process.Kill` из агентских скриптов не вызывались ни разу).

1. Агент запросил пользователя нажать **`Ctrl+C`** в окне Host и закрыть SOLIDWORKS вручную (пользователь подтвердил выполнение сообщением «host остановлен, solidworks закрыт»).
2. Фактическая последовательность в журналах оригиналов (время UTC) — строго **после** окончания нашего окна наблюдения (`13:02:40.861Z`):

| Время (UTC) | Журнал | Событие и значимые поля | Что доказывает |
|---|---|---|---|
| `2027-01-02T13:04:05.9423247Z` | Host (`host-diagnostics.log`) | `pil_ready_lost` — **`reason=HostShutdown; code=-`** | Потеря `Ready` вызвана штатной остановкой самого Host (инициирована пользовательским `Ctrl+C` → `HostShutdown`), а не падением канала |
| `2027-01-02T13:04:05.9432021Z` | Bridge (`bridge-diagnostics.log`) | `bridge_stopping` — `reason=Stopping; state=Stopping` | Bridge вошёл в штатный процесс остановки |
| `2027-01-02T13:04:05.9433189Z` | Bridge (`bridge-diagnostics.log`) | `bridge_exit_reason` — **`reason=HostEof`** (`lostLeg=Host`, `reasonCode=HostEof`, `stage=relay`, `linkNotice=true`) | Bridge получил EOF в stdin от закрытия `StandardInput` самим Host в `BridgeProcessController.StopAsync` и штатно инициировал уведомление AddIn (`linkNotice=true`) |
| `2027-01-02T13:04:05.9461203Z` | Bridge (`bridge-diagnostics.log`) | `bridge_process_exited` — **`status=0`**, `reason=HostEof; exitCode=0; state=Exited` | Bridge **сам штатно завершился с кодом 0** за ~2,8 мс после `bridge_exit_reason` — встроенный аварийный `Kill` Host не понадобился (много раньше 5-с таймаута) |
| `2027-01-02T13:04:05.9478098Z` | AddIn (`addin-diagnostics.log`) | `addin_connection_ended` (`reason=TransportLinkLossNotice`), `addin_ready_lost` (та же причина), `addin_suspended` (`state=Suspended`) | Одной общей меткой времени от уведомления разрыва транспорта (`TransportLinkLossNotice`) — штатный переход AddIn в `Suspended` при остановке канала (предусмотрено кодом `WriteConnectionFinished` и `EnterSuspended`), уже после окна наблюдения |
| `2027-01-02T13:04:05.9524089Z` | Host (`host-diagnostics.log`) | `bridge_process_exited` — `status=0`, detail **`unexpected=False; ipc=Disconnected; gracefulStop=True`** | Контроллер Host подтверждает, что остановка дочернего Bridge была **запрошенной и плавной** (`gracefulStop=True`), и выход Bridge не классифицируется как неожиданный (`unexpected=False`) |

3. После пользовательского ручного закрытия SOLIDWORKS (через меню выхода) и проверки на `2027-01-02T13:05:41.092Z`:
   - Число процессов `SolidPilot.ApplicationHost` = **0**, `SolidPilot.Pil.Bridge` = **0**, `SLDWORKS` = **0**, `SolidPilot.UI` = **0**.
   - Число оставшихся в ОС named pipes SolidPilot = **0** — все серверы pipes закрыты вместе с процессами, осиротевших ресурсов нет.
   - Оригинальные три журнала сохранены в `<LogsDir>` и не удалялись.

---

## 9. Отклонения, срабатывания стоп-условий и ограничения

- **Срабатывания стоп-условий во время выполнения:** за все фазы прогона (Preflight, ожидание активации, запуск Host, handshake/Ready, окно наблюдения, сбор evidence, shutdown) **ни одного стоп-условия постановки (§5–§8)** не сработало. Стоп до запуска Host, срабатывавший на промежуточной проверке (`Process.Modules` не показал путь DLL до старта Host и папка логов была пустой), был разрешён read-only диагностикой ОС без запуска чего-либо: проверка пространства имён pipes подтвердила, что сервер `SolidPilot.Pil.SwAddIn.v1` уже слушал процессом SOLIDWORKS PID `28200`, а пустая папка логов объяснялась тем, что `AddInDiagnostics` по коду начинает писать только при приёме соединения (`addin_handshake_started`). Host до этого разрешения проблемы не запускался — **одна-единственная попытка запуска Host** сохранена, второго запуска Host/Bridge не было (`second runtime attempt` отсутствует).
- **Отклонения по соблюдению путей и безопасности:**
  - `<LogsDir>` содержит ровно три одобренных лога; `<EvidenceDir>` содержит только три копии этих логов с теми же именами и добавленные новые (без перезаписи!) файлы манифеста/базовых фактов JSON (`preflight-baseline.json`, `observation-record.json`, `evidence-logs-manifest.json`) — никаких чужих или лишних файлов.
  - Агентом не выполнялось: обращение к production DB или P-8 DB любым способом; прямой SQL или копирование БД; Pairing или Revoke; чтение CM агентом; запись в реестр (реестр остался **побайтово идентичным значениям** эталона preflight на всех проверках — `diffs=0`); изменения исходного кода, конфигурации (кроме штатного чтения процессом Host своего файла настроек `kimi-settings.json` — файл не менялся нашими скриптами); замена или повторное размещение DLL; сборка (`build`) или тесты; `Ping`/`GetCadStatus` или CAD-команды; внешние COM-вызовы; завершение или перезапуск SOLIDWORKS/Host/Bridge агентом; любые Git-мутации или публикация на GitHub. Второй runtime-попытки не выполнялось.
- **Итоговая сверка неизменности среды после всего цикла (`13:05:41Z`):**
  - Пакет B1: манифест пересчитан заново — `ok=49, bad=0`, файлов на диске кроме манифеста = `49` (никаких лишних файлов, в папку пакета не писались логи!), хэш манифеста прежний (`1440c18a…`).
  - Установленные DLL в `Integration` неизменны (`4422e300…` / `99 840` B и `308bc6a2…` / `116 224` B).
  - Реестр: `Registry diffs vs preflight AFTER full shutdown = 0` (включая `(default) = '0'`).
  - Локальный Git: `branch = main`, `HEAD = 8af46e35d860b6645498ac4a1169b6575fcf48fe` (неизменен на протяжении этапа — коммитов и публикаций агентом не было); до создания файла этого отчёта `git status --short` был пуст (`0` строк); после создания отчёта в `git status --short` появляется только untracked сам этот отчёт.
- **Ограничения доказательства (явно):**
  1. **LIM-01 — Win32 module path inspection не вернул пути managed DLL AddIn/Contracts.** Разрешённый способ `Process.Modules` на этом процессе SOLIDWORKS перечисляет 518 Win32-модулей, но не выводит в них пути `SolidPilot.Pil.SolidWorksAddIn.dll` и `SolidPilot.Contracts.dll`. Поэтому прямое чтение строки пути загруженного образа через Win32 — `NOT VERIFIED (not returned by tool)`. Удержание AddIn в процессе и факт работы с `Contracts.dll` из того же каталога доказаны: живым серверным pipe T2 внутри этого PID на всех 24 точках, непрерывной защищённой сессией (`pid=28200`) 369.87 с без разрыва, `CodeBase` в неизменном реестре, успешным `SourceStateSync` и входом в `Ready` (а `AssemblyResolve` AddIn в коде грузит `Contracts.dll` строго из папки `Assembly.Location` самой AddIn DLL). Это ограничение **метода наблюдения**, а не сбой работы компонента, но оно не даёт назвать подпроверку «прямой путь модуля Win32» выполненной.
  2. **LIM-02 — хронология начала активного периодического опроса процессов.** Полное активное непрерывное 120-секундное пассивное наблюдение с замерами каждые 5 с выполнено честно (`120.019` с, 24 точки), но его старт (`13:00:40.84Z`) пришёлся позже момента `T_ready0` (`12:57:56.07Z`) на время чат-взаимодействия с пользователем. При этом весь интервал от `T_ready0` до конца активного окна (и до shutdown) доказанно свободен от разрывов по логам и непрерывности PID/`StartTime` процессов, как разъяснено в §6.2.

---

## 10. Итоговый вердикт (Verdict)

# Вердикт: `PASS WITH LIMITATIONS`

(Оценка исполнителя прогона; окончательное решение о приёмке и возможном повышении до `PASS` при принятии владельцем доказательства LIM-01 принадлежит пользователю / независимому Reviewer по `D-09`.)

Обоснование выбора статуса:
- **Все основные функциональные и безопасностные цели постановки достигнуты в единственной попытке и доказаны первичными журналами с совпадающими хэшами:** пакет и установленные файлы проверены; окружение точное; SOLIDWORKS и AddIn активированы вручную владельцем; запущен ровно один Host и один дочерний Bridge из проверенного пакета без UI; Host открыл разрешённую БД с **`recoveredInterrupted = 0`** и без ошибок инициализации; существующее доверие `Active` подтверждено без Pairing; получены переходы `Authenticated` и `Ready` на обеих сторонах с `SourceStateSync` (`syncOk=true`), общими идентификаторами сессии, разницей `Ready` ~8,9 мс и временем входа в `Ready` ~0,56 с от старта Host; сессия стабильно оставалась в `Ready` 369,87 с без единого события разрыва, включая полное непрерывное 120,019-секундное пассивное наблюдение с 24 точками замера и 0 нарушений; собраны три непустых журнала меньше 2 MiB с сохранёнными оригиналами и неизменными хэшами копий; shutdown выполнен штатно через пользовательский `Ctrl+C` (`gracefulStop=True`, Bridge `ExitCode=0`, `reason=HostEof`) и ручной выход SOLIDWORKS, все процессы и pipes завершены; реестр, установленные файлы и пакет остались неизменными.
- **Почему не чистый `PASS`:** в разделе 7 постановки проверка живости модулей сформулирована как «Verify ... expected AddIn and Contracts modules remain loaded» с разрешённым средством «Read-only module path inspection». Прямой путь этих модулей через разрешённую Win32-функцию перечисления модулей не был возвращён на практике (LIM-01), а дополнительное чтение путей загруженных сборок внутри процесса (инструментация AppDomain) в авторизацию не входило. Поэтому вердикт честно отмечен как **`PASS WITH LIMITATIONS`** с ровно одним ограничением метода наблюдения пути модуля ОС (и прозрачным указанием LIM-02 о времени старта активного цикла).

---

## 11. Реквизиты `CLAUDE.md` §14 и неизменность Git

| Поле | Значение |
|---|---|
| Репозиторий (локальный корень) | `C:\Users\v.belov\source_work\SwPilot\work` (ветка `main`, репозиторий `Vladislav07/Explorer`) |
| `branch` | `main` (`VERIFIED` — `git branch --show-current` read-only) |
| `Verified Code HEAD` | `8af46e35d860b6645498ac4a1169b6575fcf48fe` (`VERIFIED` — `git rev-parse HEAD` read-only). `working tree state`: на всём протяжении прогона и до создания файла этого отчёта — **`clean`** (`git status --short` пуст, проверено на `2027-01-02T13:05:41Z`); после создания этого файла отчёта в `git status --short` ровно одна untracked запись — сам файл `Report P-9.1 — Minimal Runtime Validation Execution Report.md`. Исходный код и конфигурация не менялись |
| `Execution baseline (user-confirmed)` | Отдельный SHA в постановке Execution не указан; зафиксирован локальный `HEAD` на старте прогона `8af46e35d860b6645498ac4a1169b6575fcf48fe` (проверен на preflight в `12:50:35Z` и после прогона — не менялся) — совпадает с `Verified Code HEAD` |
| `Report Commit` | `pending user commit` (не коммитится и не публикуется агентом; по `D-04` последующий коммит пользователем не является дефектом) |
| Локальный коммит | Не создан агентом (`0` коммитов; Git mutations не выполнялись — только read-only `rev-parse`, `branch`, `log`/`status` при необходимости контроля) |
| `GitHub main` | `Unverified` (GitHub в этапе не читался) |
| Build / test / SQL / CM команды | Не выполнялись (прямо запрещены §10 постановки). Агентские проверки состояли только из read-only чтения логов, `Get-Process`, `Process.Modules`, перечисления имён pipes через `GetFiles('\\.\pipe\')`, `Get-FileHash` файлов пакета/DLL и read-only чтения указанных значений реестра. Принудительного завершения процессов агентом было `0` |
