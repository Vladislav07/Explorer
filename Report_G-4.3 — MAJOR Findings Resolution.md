# Report G-4.3 — MAJOR Findings Resolution (F-MAJ-01 / F-MAJ-02 / F-MAJ-03)

**Дата выполнения:** 29.12.2026.
**Назначение:** закрытие трёх замечаний класса MAJOR (`F-MAJ-01`, `F-MAJ-02`, `F-MAJ-03`), выявленных на независимой приёмке G-4, строго в рамках утверждённых решений задания G-4.3.
**Что НЕ выполнялось:** коммиты, `git add`, push, merge, любые операции с GitHub/remote Git, переход к G-5, реальный Pairing, обращения к Windows Credential Manager (особенно к ключу KIMI), чтение/открытие/миграция пользовательской БД `%LOCALAPPDATA%\SolidPilot\solidpilot.db`, изменения реестра/`RegAsm`/COM, запуск или вызов `SLDWORKS.exe`, правка `CLAUDE.md`, `_V1.md` и других управляющих документов.

---

## 1. Исходный HEAD и итоговый HEAD

- **Ветка:** `main` (на протяжении всей работы — без переключения веток).
- **Локальный `HEAD` на старте задачи:** `46ea781e98d2f73d68be92f468f9a4a7470463c8` (коммит пользователя `46ea781 after_G-4.2` от 28.12.2026 21:15 +0300, содержавший только сохранённый пользователем отчёт приёмки; исходный код на момент старта был побайтово идентичен коду коммита `1a19367 G-4.2`, рабочее дерево на старте — полностью чистое).
- **Итоговый локальный `HEAD`:** `46ea781e98d2f73d68be92f468f9a4a7470463c8` — **не изменился** (ассистент **не создавал ни одного коммита и не менял индекс Git**: `git diff --cached` = 0 строк; все изменения остаются unstaged в рабочем дереве и untracked новых файлов для последующего рассмотрения и коммита самим пользователем).
- Предсуществовавших посторонних незакоммиченных изменений на старте не было — ничего чужого не перезаписывалось и не включалось в diff.

---

## 2. Перечень изменённых файлов

Все `.csproj` (основные 4 и runner) и `SolidPilot.sln` **не изменялись** (SHA-256 совпадают с базовыми; новые файлы внутри SDK-проекта `SolidPilot.Contracts` попадают в сборку штатным globbing). NuGet-пакеты и целевые платформы проектов не менялись.

| Файл | Изменение | Назначение |
|---|---|---|
| `src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs` | Изменён | **F-MAJ-01:** в `PilBridgeSessionOptions` добавлены `DefaultRegistrationTimeoutSeconds = 30` и свойство `RegistrationTimeout` (дефолт 30 с); в `RunAsync` создан linked `registrationCts` таймера ожидания регистрации после `Authenticated`, выбор `readToken` по состоянию, проверка отмены таймера сразу после чтения кадра и до обработки, фильтры `OperationCanceledException` для различения `RegistrationTimeout`/`PreAuthTimeout`/`HostShutdown`, снятие таймера при выходе из `Authenticated` и `Dispose()` в `finally`; в `HandleRegistrationAsync` — ранняя проверка истечения срока и атомарный с точки зрения цикла «снятие таймера + повторная проверка `IsCancellationRequested`» непосредственно перед выставлением `Ready`, плюс метод `RefuseRegistrationTimeoutOrShutdownAsync`. **F-MAJ-03:** удалено определение `PilSessionSequenceGuard` (перенесено в `Contracts`), добавлен `using SolidPilot.Contracts.Pil.E2E;` |
| `src/SolidPilot.ApplicationHost/Integration/PilBridgeServer.cs` | Изменён (комментарий + `using`) | **F-MAJ-02:** XML-комментарий класса приведён в соответствие с утверждённой строгой последовательной моделью V1 без вытеснения и без реестра сессий по `AdapterId` (логика сервера и `maxNumberOfServerInstances = 1` не менялись). Добавлены `using` после переноса `PilIntegrationException` в `Contracts` |
| `src/SolidPilot.ApplicationHost/Integration/PilHandshakeService.cs` | Изменён | **F-MAJ-03:** из файла удалён перенесённый класс `PilCryptoPrimitives` (теперь единый источник в `SolidPilot.Contracts`); Host-классы `PilTestFixtureSecretStore`, `PilHandshakeService`, `PilDirectionalKeyPair` остаются в `ApplicationHost`. Проверка `ClientProof` вызывает общий `PilCryptoPrimitives.FixedTimeEquals` (тот же алгоритм постоянного времени) |
| `src/SolidPilot.ApplicationHost/Integration/BridgeProcessController.cs` | Изменён (только `using`) | Добавлены `using SolidPilot.Contracts.Pil;` / `SolidPilot.Contracts.Pil.E2E;` после переноса `PilIntegrationException` и `PilIntegrationErrorCodes`. Логика жизненного цикла Bridge не менялась |
| `src/SolidPilot.ApplicationHost/Integration/PilPairingService.cs` | Изменён (только `using`) | Добавлены `using` для перенесённых `PilCryptoPrimitives` и `PilIntegrationException`. Логика тестовых грантов не менялась |
| `src/SolidPilot.ApplicationHost/Integration/PilIntegrationException.cs` | Перемещён (старый путь удалён, см. новый ниже) | Перенесён в `SolidPilot.Contracts` вместе с чистыми строковыми кодами ошибок (по аналогии с уже существующим `IpcProtocolException` в `Contracts/Ipc/`), чтобы общий `PilEndToEndEndpoint` в `Contracts` выбрасывал тот же тип исключения с тем же `Code` |
| `src/SolidPilot.ApplicationHost/Integration/PilProtectedTransport.cs` | Перемещён (старый путь удалён, см. новый ниже) | Перенесён в `Contracts/Pil/E2E/` с сохранением wire `[DataContract]` и сериализации |
| `src/SolidPilot.Contracts/Pil/E2E/PilCryptoPrimitives.cs` | Новый (перенесён из `ApplicationHost`) | Протокольные Base64URL/HMAC-SHA256/HKDF-SHA256 примитивы в `SolidPilot.Contracts.Pil.E2E`. Замены только инфраструктурных вызовов на `netstandard2.0`/`net48` BCL: `RandomNumberGenerator.Create().GetBytes(byte[])` вместо статического `GetBytes(int)` и XOR-цикл в `FixedTimeEquals` вместо `CryptographicOperations.FixedTimeEquals` |
| `src/SolidPilot.Contracts/Pil/E2E/PilSessionSequenceGuard.cs` | Новый (перенесён из `PilBridgeSession.cs`) | Тот же строгий 64-битный монотонный счётчик без изменений логики (`MaxNormalSequence = long.MaxValue - 1`, правила повтора/пропуска/исчерпания идентичны) |
| `src/SolidPilot.Contracts/Pil/E2E/PilIntegrationException.cs` | Новый (перемещён из `ApplicationHost`) | `PilIntegrationException` и `PilIntegrationErrorCodes` в namespace `SolidPilot.Contracts.Pil.E2E`, все строковые значения кодов прежние |
| `src/SolidPilot.Contracts/Pil/E2E/PilProtectedTransport.cs` | Новый (перемещён из `ApplicationHost`) | `PilEndToEndDirections`, `PilProtectedFrame` (прежний `DataContract(Namespace = "urn:solidpilot:pil.e2e.transport")` и `Order`/`IsRequired`/`EmitDefaultValue`), `PilProtectedFrameCodec` (тот же MAC-вход), `PilInboundVerificationResult`, `PilEndToEndEndpoint`. `ExtractOperationId` переписан на чистый BCL-парсер верхнего уровня JSON вместо `System.Text.Json`; сравнение MAC — `PilCryptoPrimitives.FixedTimeEquals` |
| `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` | Изменён (только добавления тестов и `using`) | Зарегистрированы и добавлены группы **24** (`TestG43RegistrationTimeoutGroup` — 7 `RunTest` сценариев), **25** (`TestG43SerialConnectionGroup` — 4 `RunTest` сценария) и **26** (`TestG43SharedContractsE2eGroup` — 5 `RunTest` сценариев). Существующие группы 1–23 и их ожидания **не редактировались** (только глобальный `using` для разрешения типов после их переноса в `Contracts`) |
| `Report_G-4.3 — MAJOR Findings Resolution.md` | Новый (этот файл) | Отдельный отчёт о закрытии замечаний |

**Проверено хэшами и `git diff` — не менялись:** `CLAUDE.md` (`e202079c…`), `_V1.md` (`ff8d0d69…`), `SolidPilot.sln` (`d348da01…`), все 5 `.csproj` (базовые SHA-256 `b0eb7f2f…`, `9f9f294b…`, `b396e593…`, `bd1aa849…` и runner), `PROGRESS.md`, `Report_G-4…`, `Приёмка G-4 — Host_Bridge Integration Foundation.md`, `IpcEnvelope.cs` (`6edf33b7…`), `IpcMessageCodec.cs` (`52f3845d…`), `PilProtocol.cs` (`4259087b…`), `PilPayloads.cs`, `PilMessageCodec.cs`, `WindowsCredentialStore.cs` (`82734223…`), `IpcServer.cs`, `SchemaMigrator.cs`, `SqliteAdapterRegistryRepository.cs`, все файлы `SolidPilot.Core` и `SolidPilot.UI`. Таблица `PilOperations` по-прежнему не создаётся.

---

## 3. Решение и фактическая реализация F-MAJ-01 (таймаут ожидания `AdapterRegistration` = 30 с)

### Решение
Строго по §2 F-MAJ-01 задания:
- после успешного handshake Host переходит в `Authenticated` и ждёт `AdapterRegistration` максимум **30 секунд** (`PilBridgeSessionOptions.DefaultRegistrationTimeoutSeconds = 30`, `RegistrationTimeout = TimeSpan.FromSeconds(30)` — настраиваемый параметр опций для ускоренных изолированных тестов, в `Program.cs` хоста передаются дефолтные 30 с);
- по истечении срока соединение закрывается, сессия переходит в терминальный `Disconnected` (`_terminated = 1`, никогда не была `Ready`), `finally` вызывает `TerminateSession` (переводит возможные операции только через `PilSessionOperationRules`), освобождает `registrationCts` и закрывает `_stream`; цикл `PilBridgeServer` выходит из `await session.RunAsync`, освобождает серверный экземпляр pipe (`using (serverStream)`) и создаёт новый экземпляр для следующего подключения — слот снова доступен;
- нарушения криптографической последовательности handshake нет: до перехода в `Authenticated` работает прежний `PreAuthTimeout` (10 с по умолчанию), MAC/HKDF/nonce проверки не менялись.

### Защита от гонок и одновременных событий (п. 4 и п. 5 решения)
1. **Монотонный таймер CTS и связь с остановкой Host:** `registrationCts = CancellationTokenSource.CreateLinkedTokenSource(hostShutdownToken)` создаётся **один раз** при входе в `Authenticated` (`registrationCts.CancelAfter(registrationTimeout)` — абсолютный срок от момента `Authenticated`, повторная отсылка вспомогательных `PilLinkEvent`/`AdapterConnectionState` таймер **не продлевает**). Таймаут связан с `hostShutdownToken`: при остановке Host чтение прерывается немедленно, не ожидая 30 с.
2. **Чтение после срабатывания таймера не обрабатывается:** пока `SessionState == Authenticated`, `ReadFrameAsync` выполняется с `registrationCts.Token`. При `OperationCanceledException` отдельный фильтр различает:
   - `hostShutdownToken.IsCancellationRequested` → `LastDisconnectReason = "HostShutdown"` (без ошибки таймаута);
   - `registrationCts.IsCancellationRequested` при `SessionState == Authenticated` → `LastDisconnectReason = "RegistrationTimeout"`, `LastErrorCode = OperationTimeout`, `SessionState = Disconnected` и best-effort защищённый `PilError` (`OperationTimeout`, безопасный текст) с коротким таймаутом записи 1 с, затем `break` и закрытие потока.
3. **Проверка кадра, доставленного одновременно с таймаутом:** сразу после успешного возврата `ReadFrameAsync` (до декодирования/MAC/dispatch) проверяется `registrationCts.IsCancellationRequested`. Если таймер или отмена Host уже сработали — кадр **не передаётся в обработчик**, сессия закрывается как таймаут/остановка Host.
4. **Атомарный переход в `Ready` без окна гонки:** в `HandleRegistrationAsync` проверка выполняется и на входе (после проверки состояния `Authenticated`), и **непосредственно перед `SessionState = Ready`** после повторного чтения доверия из репозитория (`GetAdapterAsync`) и проверки согласия:
   - сначала вызывается `_registrationCts.CancelAfter(Timeout.InfiniteTimeSpan)` (снимает будущее срабатывание таймера, не выставляя `IsCancellationRequested` у живого таймера);
   - затем проверяется `_registrationCts.IsCancellationRequested`: поскольку цикл сессии однопоточный и в этот момент `ReadAsync` не выполняется, если таймаут/отмена Host произошли раньше снятия — флаг уже `true`, и мы идём в `RefuseRegistrationTimeoutOrShutdownAsync` (`SessionState = Disconnected`, `Ready` и `Accepted=true` **никогда** не формируются, best-effort `AdapterRegistrationResult { Accepted = false, ErrorCode = OperationTimeout, State = Disconnected }` только для ветки таймаута, при остановке Host — мгновенное закрытие без записи). Если таймер ещё не сработал — он снят, и `Ready` уже никогда не будет убит этим таймером позже.
5. **Поздняя и повторная регистрация невозможна:** после истечения срока `SessionState` становится `Disconnected`, цикл чтения завершается, `_stream` закрывается, а флаг `_terminated = 1` необратим. Повторная регистрация в живой `Ready` по-прежнему запрещена прежней проверкой `SessionState != Authenticated`. Криптографическая последовательность `PilHello → PilChallenge → PilAuthResponse → PilAuthResult` не изменена.

### Подтверждающие тесты (группа 24, 85 проверок)
- **24.1** Дефолт ровно 30 с; регистрация за 200 мс при лимите 1,5 с → `Ready`, выживание сессии после прохождения исходного 1,5-секундного окна (+1,6 с ожидания) и успешный `Ping` после окна.
- **24.2** Без регистрации при лимите 1 с → клиент получает `PilError` (`OperationTimeout`) или немедленное закрытие, затем EOF за ограниченное время (< 4 с); серверная сессия `Disconnected`/`IsTerminated`, `LastDisconnectReason == "RegistrationTimeout"`, `LastErrorCode == OperationTimeout`, `CommandDispatchCount == 0`, записей в реестр нет.
- **24.3** Гонка на границе таймаута 150 мс (8 запусков с задержками `0, 30, 60, 90, 120, 145, 170, 250` мс): на каждой итерации строго доказан инвариант «`Accepted=true` на проводе ↔ сессия `Ready` на сервере», принятая сессия остаётся `Ready` даже после истечения исходного окна таймера, непринятая — гарантированно завершается в `Disconnected`, ни одной `SessionException` и ни одного зависания.
- **24.4** Одновременная остановка Host во время ожидания 30-секундного дефолтного таймера → отмена `hostShutdownToken` завершает сессию как `HostShutdown` за доли секунды (< 2,5 с, фактически миллисекунды) без ожидания 30 с, `Disconnected`/`IsTerminated`.
- **24.5** После таймаута первой сессии на **том же сервере** новое подключение с тем же `AdapterId` успешно проходит handshake и регистрацию (`Ready`) со свежим `HostSessionId`, ровно 2 последовательные сессии, рабочий `Ping` на новой сессии.
- **24.6** Криптографически валидная `AdapterRegistration` (с правильным MAC старой сессии), отправленная **после** истечения таймаута, не вызывает dispatch (`LastDispatchedMessageType` не меняется), старая сессия остаётся `Disconnected` с прежней причиной `RegistrationTimeout`; свежая сессия `c2` регистрируется независимо под своим `HostSessionId`.
- **24.7** Одновременный разрыв клиента (EOF) вблизи окна таймера закрывает сессию чисто (`EOF`/`PipeClosed`, не `SessionException`), без зависания, и слот сразу доступен следующему подключению.

---

## 4. Решение и фактическая реализация F-MAJ-02 (строго последовательная модель V1, без вытеснения)

### Проверка исходников и решение
Проверка `PilBridgeServer.cs` подтвердила полное соответствие утверждённому решению V1 (§2 F-MAJ-02):
- `PilBridgeServer.cs:60` — `maxNumberOfServerInstances = 1` (один серверный экземпляр pipe);
- `PilBridgeServer.cs:142` — последовательный цикл: `await session.RunAsync(shutdownToken)` блокирует следующую итерацию accept до завершения текущей сессии. Новый клиент на уровне ОС ожидает свободного экземпляра pipe (`ConnectAsync` ждёт доступности pipe или истекает его таймаут) и **не создаёт `PilBridgeSession`**, пока предыдущая сессия не завершена/не потеряна и её поток не закрыт;
- `PilBridgeSession.cs` в `finally` закрывает `_stream` и выполняет идемпотентный `TerminateSession` (`Disconnected`), после чего `PilBridgeServer` выходит из `using (serverStream)` (дополнительное освобождение дескриптора) и создаёт новый серверный экземпляр;
- в коде **нет ни словаря/реестра активных сессий по `AdapterId`**, **ни механизма вытеснения/принудительного закрытия старой сессии ради новой** (`LastSession` — лишь информационная ссылка на последнюю созданную сервером сессию, не используемая для закрытия или переключения).

Поэтому логика `PilBridgeServer` **не переписывалась** (изменён только XML-комментарий с явной фиксацией утверждённой модели; лишние ссылки `using` обновлены лишь из-за переноса типов в F-MAJ-03). Дополнительной инфраструктуры управления сессиями и реестра по `AdapterId` не создано — строго по п. 4 и п. 5 решения.

### Фиксация противоречия формулировки `R-09` с утверждённым решением V1 (по п. 6 решения)
В тексте управляющего документа `Этап 0. Подготовка Integration Foundation_V1.md` (не редактировался) остались формулировки, требующие **вытеснения старой сессии новой** и/или **живого словаря реестра соединений по `AdapterId`**:
- строка 555 (D.2 п. 5): «повторный валидный вход с новым `AdapterInstanceId` вытесняет старую сессию того же `AdapterId` (старая закрывается и теряет право слать команды)»;
- строка 586 (D.3 п. 4): «Утверждение вытеснения старой сессии новой при валидном повторном входе того же `AdapterId`»;
- строки 623, 630 (E.3): «одно на активный `AdapterId`», «Запись удаляется из живого реестра (только если ссылка в словаре всё ещё указывает на эту сессию — приём `ReferenceEquals`)»;
- строки 1155 (H.1 `R-09`) и 1185 (H.3 `R-09`): «вытеснение старой сессии новой при валидном входе», «повторный вход с тем же `AdapterId` и новым `AdapterInstanceId` вытесняет старую сессию»;
- строка 999 (входное условие G-4): ссылка на «правило повторного входа/вытеснения старой сессии (R-09)»;
- при этом сам текст плана в F.2 (строка 666) и разделе A.6 отчёта G-4 одновременно фиксировал серийный `maxNumberOfServerInstances = 1` для простого последовательного цикла V1 и ограничение «одна активная интеграционная сессия SOLIDWORKS одновременно» в H.3 R-09.

**Фиксация решения:** перечисленные выше фрагменты **`R-09` / D.2.5 / E.3 / D.3.4, предписывающие вытеснение живой сессии или ведение словаря активных сессий по `AdapterId`, объявляются в рамках утверждённого решения V1 НЕСООТВЕТСТВУЮЩИМИ принятому решению и ЗАМЕНЁННЫМИ утверждённой пользователем в задании G-4.3 (§2 F-MAJ-02) строго последовательной моделью**:
- одновременно не более одного активного подключения;
- новое подключение **никогда не вытесняет** действующую сессию (даже при совпадении `AdapterId`);
- принятие нового подключения возможно **только после завершения предыдущего соединения или обнаружения его потери**;
- односессионная серийная модель одного экземпляра named pipe сохраняется без словаря сессий.

Управляющие документы (`_V1.md`, отчёт R1 и др.) согласно запрету задания **не изменялись** — расхождение текста `R-09` с утверждённым решением зафиксировано здесь (и в XML-комментарии `PilBridgeServer`) для последующей отдельной документальной синхронизации по решению пользователя.

### Подтверждающие тесты (группа 25, 37 проверок)
- **25.1** Живая `Ready`-сессия `s1` с `AdapterId = aid` не вытесняется попыткой второго подключения с тем же `aid` и другими `AdapterInstanceId`/`BridgeInstanceId`: `sessions.Count` остаётся 1, `server.LastSession == s1`, `s1` остаётся `Ready` и `!IsTerminated`, команда `GetCadStatus` на `s1` во время попытки второго входа успешно завершается `Completed`; вторая OS-попытка подключения не устанавливает pipe-сессию в пределах своего таймаута. После закрытия `c1` и терминального `Disconnected` у `s1` новое подключение с тем же `aid` входит в `Ready` со свежим `HostSessionId`.
- **25.2** Строгий контроль отсутствия параллельных незавершённых сессий: второй клиент ставится в очередь `ConnectAsync` при живой `s1`, ждёт слота (`sessions.Count == 1`, `s1` активна); после закрытия `c1` и завершения `s1` отложенный `ConnectAsync` завершается подключением, новая сессия достигает `Ready`, и в этот момент среди всех созданных сессий ровно **одна** имеет `!IsTerminated` (`activeCount == 1`), старая остаётся терминальной `Disconnected`.
- **25.3** Тот же `AdapterId` после аварийного обрыва во время неотвеченной команды: старая операция `Interrupted`, новая сессия имеет новый `HostSessionId`, `CommandDispatchCount == 0`, на новом pipe **не приходит ни одного авто-повторного кадра** за окно 400 мс; отдельно проверено освобождение слота после таймаута `PreAuth` (1 с) для последующего входа с тем же `AdapterId`.
- **25.4** Проверка на **реальном дочернем процессе `ApplicationHost.exe`** (штатная сборка `Program.cs` + SQLite на временной БД): пока `b1` в `Ready`, второй клиент pipe не подключается, дочерний Host не падает и не перезапускается, защищённый `AdapterConnectionState` на `b1` принимается без закрытия канала (`b1` не вытеснен) и UI pipe отвечает на `PingRequest`; после закрытия `b1` второй клиент `b2` с тем же `AdapterId` получает `Accepted=true`, `Ready` и новый `HostSessionId`; штатное завершение через UI `HostShutdownRequest` завершает Host с кодом `0` за ≤ 10 с.

---

## 5. Обоснование архитектурного варианта F-MAJ-03 (совместимость E2E-кода с .NET Framework 4.8)

### 5.1. Анализ фактической структуры и зависимостей (обязательная предварительная проверка)
1. **Зависимости E2E-компонентов до переноса:**
   - `PilCryptoPrimitives` (жил в `PilHandshakeService.cs`): зависел только от BCL (`System`, `System.IO`, `System.Security.Cryptography`, `System.Text`) и констант `PilProtocol.ProtocolVersion`, `PilMessageTypes.PilAuthResponse`/`PilChallenge` (обе — уже в `SolidPilot.Contracts.Pil`). От Host-БД, `ApplicationHost.Security` (кроме общего файла — сам класс не использовал `IAdapterSecretStore`), Core и pipe-классов **не зависел**. Несовместимые с `net48`/`netstandard2.0` вызовы: статический `RandomNumberGenerator.GetBytes(int)` и `CryptographicOperations.FixedTimeEquals`.
   - `PilProtectedTransport.cs` (`PilProtectedFrame`, `PilProtectedFrameCodec`, `PilEndToEndEndpoint`, `PilEndToEndDirections`, `PilInboundVerificationResult`): зависел от BCL, `System.Runtime.Serialization` (`DataContractJsonSerializer` — доступен в `netstandard2.0` и `net48` в `System.Runtime.Serialization.dll`, проверено в CLR 4.8.9310.0), `PilCryptoPrimitives`, `PilProtocol`, `PilErrorCodes`, счётчика `PilSessionSequenceGuard` (чистая логика на `lock` без внешних зависимостей, но физически лежал внутри `PilBridgeSession.cs` рядом с Core-политикой и репозиторием), исключения `PilIntegrationException` (чистый `Exception` со строковым `Code`) и `System.Text.Json` (`JsonDocument` в одном методе `ExtractOperationId`).
2. **Ответственность `SolidPilot.Contracts`:**
   - `Contracts` (`netstandard2.0`, C# 7.3, `Nullable=disable`, `ImplicitUsings=disable`, 0 `PackageReference`, 0 `ProjectReference`) **уже содержит не только DTO**, но и протокольную проводную механику: фрейминг `IpcFraming`, сериализатор/кодек `IpcMessageCodec`, `PilMessageCodec`, таблицу типов/направлений `PilMessageTypes`, константы ошибок и протокольное исключение `IpcProtocolException` (`Contracts/Ipc/IpcProtocolException.cs`).
   - Правила целевой архитектуры (`R-02` / H.3 п. 1 / `AC-02` в `_V1.md`, G-5 критерий 1) требуют, чтобы внешние Bridge и будущий AddIn ссылались **только на `SolidPilot.Contracts` + BCL** и **не ссылались** на `ApplicationHost` или `Core`, без новых NuGet-пакетов и без новых проектов Solution.
   - Содержащийся в G-4 `PilCryptoPrimitives` — это не универсальная криптобиблиотека/KMS, а **набор протокольных проводных примитивов PIL** (канонический Base64URL, теги HMAC подтверждения владения секретом с `MessageType`/`ProtocolVersion` из `Contracts`, вывод ключей сессии HKDF с `ProtocolVersion` в `info`), жёстко привязанный к константам `Contracts`. Оболочка `PilProtectedFrame` и её `PilProtectedFrameCodec` — такой же проводной кодек, как существующий `PilMessageCodec`.

### 5.2. Почему выбран Вариант 1 (перенос в `Contracts`) и почему это архитектурно допустимо
- **Вариант 1 архитектурно допустим и выбран**, потому что общий E2E-код по сути является **кодеком защищённого проводного кадра и его криптографическими тегами/ключами**, естественным образом расширяющим существующую роль `Contracts` как слоя протокола и сериализации между разными CLR (Host `net10.0` и AddIn `net48`). При этом в `Contracts` перенесена только чистая проводная часть — **никакого хранения секретов, CM, SQLite, серверного автомата доверия или Named Pipes**: ответственность `Contracts` не перегружена инфраструктурой Host.
- **Преимущество над Вариантом 2 (две реализации):** при Варианте 2 пришлось бы создать вторую копию `HKDF`/`HMAC`/`MAC`/JSON-кодека кадра в отдельном месте (а реального AddIn `.csproj` сейчас создавать запрещено), что ведёт к дублированию криптокода и риску расхождения формата. Вариант 1 даёт **один и тот же исполняемый код** в одной сборке `SolidPilot.Contracts.dll` и для Host (`net10.0`), и для будущего AddIn `net48` — максимально сильная гарантия идентичности протокола, усиленная дополнительными независимыми векторами и проверкой на живом CLR .NET Framework 4.8.
- **Сохранение инварианта G-1 про 14 DTO (важный детальный результат проверки):**
  - Первая попытка разместить перенесённые классы непосредственно в CLR-неймспейс `SolidPilot.Contracts.Pil` прогон тестов честно отловил как нарушение группы 5 G-1 (`Expected 14 DataContract DTO classes in SolidPilot.Contracts.Pil, found 15` и `PilProtectedFrame DataContract namespace must be urn:solidpilot:pil`): группа 5 намеренно проверяет, что **в точном неймспейсе `SolidPilot.Contracts.Pil` ровно 14 базовых DTO с `urn:solidpilot:pil`**.
  - Вместо ослабления или правки тестов G-1 все перенесённые E2E-классы размещены в **соседнем дочернем CLR-неймспейсе `SolidPilot.Contracts.Pil.E2E`** (папка `src/SolidPilot.Contracts/Pil/E2E/`) **внутри той же сборки `SolidPilot.Contracts`**.
  - Результат: базовый `SolidPilot.Contracts.Pil` содержит прежние 14 DTO и константы, группы 1–23 тестов **вообще не редактировались** и проходят в исходных объёмах (группа 5 — ровно 320/320), а будущий AddIn `net48` получает оба набора через один единственный `ProjectReference` на `SolidPilot.Contracts.csproj` (`using SolidPilot.Contracts.Pil;` и `using SolidPilot.Contracts.Pil.E2E;`).
  - Типы, объявленные в `Contracts/Pil/E2E/` под неймспейсом `SolidPilot.Contracts.Pil.E2E`, видят константы родительского `SolidPilot.Contracts.Pil` (`PilProtocol`, `PilMessageTypes`, `PilErrorCodes`) — сборка `Contracts` компилируется без дополнительных ссылок и без `System.Text.Json`.

### 5.3. Что перенесено и что оставлено в `ApplicationHost`
- **Перенесено в `SolidPilot.Contracts` (`namespace SolidPilot.Contracts.Pil.E2E`, файлы `src/SolidPilot.Contracts/Pil/E2E/*.cs`):**
  - `PilCryptoPrimitives` (Base64URL, nonce CSPRNG, `ClientProof`/`ServerProof` HMAC, HKDF-SHA256 `DeriveDirectionalSessionKeys`, `FixedTimeEquals`);
  - `PilProtectedFrame` (`DataContract(Namespace = "urn:solidpilot:pil.e2e.transport")`), `PilEndToEndDirections`, `PilInboundVerificationResult`;
  - `PilProtectedFrameCodec` (сериализация `DataContractJsonSerializer` UTF-8 без BOM, структурная проверка, вычисление MAC по каноническому бинарному входу);
  - `PilSessionSequenceGuard` (строгий счётчик с `MaxNormalSequence = long.MaxValue - 1`);
  - `PilEndToEndEndpoint` (`CreateForHost`/`CreateForAddIn`, `CreateProtectedFrame`, `VerifyInboundFrame` с порядком структура→MAC→direction→sequence, `ExtractOperationId`, `SerializeInnerDto`);
  - `PilIntegrationException` и `PilIntegrationErrorCodes` (все значения кодов идентичны).
  - Старые файлы/классы в `ApplicationHost` **удалены** (в дереве остаётся ровно один экземпляр каждого типа, коллизий `CS0104` нет).
- **Оставлено в `ApplicationHost` (Host-специфичные компоненты):**
  - `PilHandshakeService` (серверная выдача challenge, чтение секрета из `IAdapterSecretStore`, проверка доверия, вывод ключей на стороне Host) и `internal PilTestFixtureSecretStore`, `PilDirectionalKeyPair` — все вызывают общий `PilCryptoPrimitives` из `Contracts`;
  - `PilBridgeSession` (серверный автомат сессии и операции в памяти), `PilBridgeServer`, `BridgeProcessController`, `PilPairingService`;
  - `AdapterSecretStore.cs` (интерфейс секретов и тестовый вектор — AddIn не нуждается в нём, поскольку в реальной модели общего секрета AddIn владеет своим ключом через свою будущую инфраструктуру; его тестовый хелпер `GenerateRandomSecret32` для AddIn-обязательств не требуется — чистые nonce и ключи берутся из общего `PilCryptoPrimitives`).

### 5.4. Исключённые API и доказательство сохранения криптографической семантики и wire format
| Было (только `net10.0` / `netstandard2.1`) | Стало (`netstandard2.0` и `net48` BCL) | Почему семантика и криптография неизменны |
|---|---|---|
| `RandomNumberGenerator.GetBytes(32)` (статический метод .NET Core 3.0+) | `byte[] b = new byte[32]; using (var rng = RandomNumberGenerator.Create()) { rng.GetBytes(b); }` | Тот же системный CSPRNG Windows (CNG) через BCL `RandomNumberGenerator`; выход остаётся 32 случайными байтами CSPRNG, затем тот же `EncodeBase64Url` (43 символа без `=`) — формат nonce не меняется |
| `CryptographicOperations.FixedTimeEquals(a, b)` (для MAC/доказательств и проверки неравенства ключей) | `PilCryptoPrimitives.FixedTimeEquals(a, b)` — XOR-аккумулятор без ветвления на содержимое (`diff = a.Length ^ b.Length; for (i < minLen) diff \|= a[i] ^ b[i]; return diff == 0;`) | Прямо предписано `_V1.md` строка 521 для `netstandard2.0`. Для всех сравниваемых MAC/proofs/ключей длина всегда 32 байта (`ValidateFrameStructure`/проверка длины `proof` до вызова гарантируют 32 байта) — цикл исполняется строго за 32 итерации независимо от числа совпавших байт; результат сравнения идентичен для любых входов |
| `System.Text.Json.JsonDocument` в `ExtractOperationId` | Чистый BCL сканер верхнего уровня JSON (`TryReadJsonString` с полным unescape `\"`, `\\`, `\/`, `\b`, `\f`, `\n`, `\r`, `\t`, `\uXXXX`, `SkipJsonValue` для объекта/массива/числа/литералов с лимитом глубины `MaxJsonDepth = 64`) | Воспроизводит точную семантику прежнего кода `JsonDocument.Parse` + `TryGetProperty("OperationId")`: только корень-объект, ключ после unescape сравнивается `Ordinal` с `"OperationId"`, вложенные поля игнорируются, при дубликатах побеждает последнее определение (если последнее не строка — `null`), не-объект/битый JSON/лишние токены после `}`/глубина > 64 → `null` (как при перехваченном `JsonException` ранее). MAC и `OperationId` вычисляются по тем же входным данным |
| CLR namespace типов: `SolidPilot.ApplicationHost.Integration.*` | `SolidPilot.Contracts.Pil.E2E.*` (сборка `SolidPilot.Contracts`) | CLR-неймспейс типа и имя сборки **не входят в байты JSON и не входят в канонический вход MAC**: `DataContractJsonSerializer` использует явный `[DataContract(Namespace = "urn:solidpilot:pil.e2e.transport")]` и `Order`/`IsRequired`/`EmitDefaultValue` (при сериализации в JSON используются простые имена членов без пространства имён — проверено побайтовым сравнением строки JSON с эталоном и тестами чтения по `"Mac"`/`"Sequence"`) |

**Что сохранено буквально без изменений (проверено тестами и независимыми векторами):**
- алгоритмы **HKDF-SHA256** (Extract `PRK = HMAC-SHA256(key = SHA256(CN||SN), data = sharedSecret)` с `sharedSecret` как IKM; Expand `T(1)` до 32 байт), **HMAC-SHA256** (ключ proofs = `sharedSecret`, ключи MAC кадра = направленные `K_HostToAddIn`/`K_AddInToHost`);
- направленность ключей (`CreateForHost`: send `K_HostToAddIn`, receive `K_AddInToHost`; `CreateForAddIn` — зеркально);
- доменные строки, роли, назначения, порядок полей и форматы длин в бинарных входах `ComputeProof`, `BuildKeyInfo`, `ComputeMacBytes` — ни одного байта входа HMAC не изменено;
- порядок проверки при приёме: **структура → MAC → `Direction` → атомарный sequence guard → только затем вызывающий код делает dispatch**; повторный/меньший sequence и пограничный `long.MaxValue` отклоняются прежними правилами;
- схема handshake (`PilHello` → `PilChallenge` → `PilAuthResponse` → `PilAuthResult`, затем защищённая `AdapterRegistration` → `AdapterRegistrationResult`) и проводной JSON-формат `PilProtectedFrame` (поля, порядок, отсутствие `OperationId` при `null`, UTF-8 без BOM).

### 5.5. Доказательства совместимости F-MAJ-03 (тесты группы 26 + независимый эталон + исполнение в .NET Framework 4.8 CLR)
1. **Независимые эталонные тест-векторы (Python `hmac` + `hashlib`, RFC 5869 — не код C#):**
   - Входы: `secret = 00..1f` (`bytes(range(32))`), `CN = 20..3f`, `SN = 40..5f`, фиксированные GUID-строки `AdapterId`/`AdapterInstanceId`/`BridgeInstanceId`, `handshakeContextId = "ctx-fixed-vector-0001"`.
   - Совпали **байт в байт** в C#:
     - `ClientProof` = `deF4RL2Lrjlj8DyAPVDxV5lziA6yb704_dVkwLIgAEw`;
     - `ServerProof` = `hn6ggFCpiGHiHNFIPgep-dx408X3dlE5Q4u_UthzcoA`;
     - `K_HostToAddIn` (hex) = `d8c7dd7bbdb2a6b96c8af9523189327548c50634ad6f1276df2ef56d8b3fa6be`;
     - `K_AddInToHost` (hex) = `bc4d4ece67eb983beebae4d52c4786cd7f7faef7d738f929d8071ad640ebb36b`;
     - MAC кадра `Sequence=42` с `OperationId` = `oKO0-cznye7eHX_1zWaFeTJJR1aYyALyBKAfGWo4YhE`;
     - MAC кадра `Sequence=7` с `OperationId=null` и UTF-8 кириллицей/emoji в `Payload` = `ETzlxHs2cWUYFWvOWVKXHczaDHUYZNScZSZ8hurJFR8` — одновременно доказывает побайтовое покрытие `Payload` (включая пробелы/экранирование/UTF-8) и отличие `null` от значения.
   - Побайтовое сравнение сериализованного JSON `PilProtectedFrameCodec.Encode` с эталонной JSON-строкой (порядок `Version`…`Mac`, `OperationId` на месте) прошло; при `OperationId = null` ключ `OperationId` в JSON **отсутствует** (ни значения `null` в JSON нет, ни ключа) и UTF-8 BOM отсутствует — wire format не изменился ни на байт.
2. **Фактическое исполнение собранной `SolidPilot.Contracts.dll` внутри реального .NET Framework 4.8 CLR (вне тестового runner `net10.0`):**
   - Выполнено отдельно через **Windows PowerShell 5.1** под **`.NET Framework 4.8.9310.0` (`CLR 4.0.30319.42000`)**: в память загружена `src/SolidPilot.Contracts/bin/Release/netstandard2.0/SolidPilot.Contracts.dll` (`Assembly.LoadFrom`, без копирования файлов и без `ApplicationHost.dll`) и напрямую вызваны общие типы `SolidPilot.Contracts.Pil.E2E.*`.
   - Результат: **`NET48_CLR_E2E_CHECK: Passed=9, Failed=0`** — в том числе все 5 криптографических векторов (`ClientProof`, `ServerProof`, оба HKDF-ключа, MAC кадра) дали **в точности те же строки/hex, что Python-эталон и тесты `net10.0`** (это доказывает кросс-рантаймовую идентичность выходов между CLR 4.8 и .NET 10), а внутри самого CLR 4.8 успешно прошли: создание/сериализация/десериализация кадра `PilProtectedFrame`, приём Host→AddIn с верным MAC, отклонение кадра с испорченным `Payload` как `AuthFailed` без сдвига счётчика (`LastReceivedSequence` остался 1), отклонение повторного `Sequence` как `StaleSequence` и BCL-`ExtractOperationId`. Без вызова `System.Text.Json` загрузка и работа сборки в .NET 4.8 прошли без каких-либо внешних пакетов.
3. **Регрессионная проверка графа `Contracts`:** типы `PilCryptoPrimitives`, `PilProtectedFrame(Codec)`, `PilEndToEndEndpoint`, `PilSessionSequenceGuard`, `PilIntegrationException` физически принадлежат сборке `SolidPilot.Contracts`; `GetReferencedAssemblies()` сборки не содержит `ApplicationHost`, `Core`, `UI`, `Microsoft.Data.Sqlite`, `System.Text.Json`, `Newtonsoft.Json`, `SolidWorks.Interop.sldworks`, `SQLitePCLRaw` (группа 26 тест 1; существующий тест группы 5 про отсутствие ссылок на SW/Sqlite/Newtonsoft/Pipes также зелёный). В исходниках `Contracts` отсутствуют вызовы `System.Text.Json` и `CryptographicOperations` (только упоминания в XML-комментариях).
4. **Поведенческие проверки endpoint и живой сессии:** тесты группы 26 (204 проверки) и обновлённые только общим `using` группы 22–23 подтверждают на одном общем коде в `Contracts` — корректную обработку неверного MAC (`AuthFailed` без сдвига счётчика и с последующим принятием легитимного кадра), повторных и меньших `Sequence` (`StaleSequence`), пропусков, границы `long.MaxValue`, MAC после сериализации/десериализации кадра, а также полный живой E2E handshake через непрозрачный Bridge и защищённый обмен командами Host↔AddIn с выводом идентичных ключей. Паритет BCL-`ExtractOperationId` с оракулом `System.Text.Json` проверен на **32** сложных входах (вложенные/массивные `"OperationId"`, экранированные ключи `Oper\u0061tionId`, дубликаты с разными типами, числа с экспонентой и вложенными скобками в строках, битый JSON, одинарные кавычки, trailing-мусор, лишние пробелы, глубина 70, суррогатные пары emoji, `null`/пустые строки) — **100% совпадение результатов**.

---

## 6. Результаты сборки всех затронутых проектов (и всех 4 проектов Solution по п. «Этап C» §4)

Перед финальными прогонами выполнены чистые сборки **без конвейеров, с прямыми кодами возврата процессов** (код выхода фиксировался непосредственно после завершения команды):

1. `dotnet build src/SolidPilot.Contracts/SolidPilot.Contracts.csproj -c Release --ignore-failed-sources --disable-build-servers --nologo -v:minimal` → **exit code = 0, Предупреждений: 0, Ошибок: 0**.
2. `dotnet build src/SolidPilot.Core/SolidPilot.Core.csproj -c Release --ignore-failed-sources --disable-build-servers --nologo -v:minimal` → **exit code = 0, Предупреждений: 0, Ошибок: 0** (сам проект `Core` и его ссылки не менялись — собран для проверки всех 4 проектов).
3. `dotnet build src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -c Release --ignore-failed-sources --disable-build-servers --nologo -v:minimal` → **exit code = 0, Предупреждений: 0, Ошибок: 0**.
4. Полный путь к legacy WPF `net48` проекту с собственным NuGet/MSBuild-поведением выполнен штатным Visual Studio MSBuild (`dotnet build` для `UI` также проверялся на базовом состоянии, но финальный прогон выполнен надёжным VS MSBuild для старого формата `.csproj`):
   - `"C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" "src\SolidPilot.UI\SolidPilot.UI.csproj" -t:Rebuild -p:Configuration=Release -m:1 -v:minimal -nologo` → **exit code = 0** (собраны `SolidPilot.Contracts` и `SolidPilot.UI.exe` под `net48`, 0 ошибок).
5. Внешний тестовый runner: `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers --nologo -v:minimal` → **exit code = 0, Предупреждений: 0, Ошибок: 0**.

Все **4 проекта Solution** (`Contracts` `netstandard2.0`, `Core` `net10.0`, `ApplicationHost` `net10.0`, `UI` WPF `.NET Framework 4.8`) и тестовый runner собраны успешно на итоговом коде. Среда сборки — системный SDK `11.0.101` (рантайм `net10` — `10.0.16`).

---

## 7. Результаты тестов (два последовательных полных прогона на итоговых бинарниках)

Команда запуска (строго после успешных сборок, в изолированном контуре): `./integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe`

| Показатель | Полный прогон №1 | Полный прогон №2 |
|---|---|---|
| **Всего тестов/проверок (`Total`)** | **2834** | **2834** |
| **Пройдено (`Passed`)** | **2834** | **2834** |
| **Не пройдено (`Failed`)** | **0** | **0** |
| **Пропущено (`Skipped`)** | **0** (механизма пропуска в runner нет) | **0** |
| **Код возврата процесса (`ExitCode`)** | **0** | **0** |

**Статично-временная детализация по группам (совпадает в прогоне №1 и №2):**

| Группа | Назначение | Passed | Failed |
|---|---|---|---|
| 1 | Registry and separation from UI IPC types | 100 | 0 |
| 2 | PreAuth whitelist | 33 | 0 |
| 3 | Direction tables | 91 | 0 |
| 4 | Status and state constants | 50 | 0 |
| 5 | Structural DTO invariants (ровно 14 DTO в `SolidPilot.Contracts.Pil` — неизменный тест G-1) | 320 | 0 |
| 6 | DTO serialization round-trips | 250 | 0 |
| 7 | `PilMessageCodec` independence and negative validation | 34 | 0 |
| 8 | Framing `IpcFraming` | 53 | 0 |
| 9 | Required fields, canonical GUIDs, `Capabilities` | 667 | 0 |
| 10 | Nonce/proof optional at G-1 per plan line 909 | 76 | 0 |
| 11–14 | Core policy / classifier / rules / G-2.1 hardening (37 + 87 + 191 + 62) | 377 | 0 |
| 15–16 | G-3 миграция v2 на временных БД и репозиторий (42 + 29) | 71 | 0 |
| 17 | G-4 криптопримитивы и модель sequence | 45 | 0 |
| 18 | Сессия/сервер на Named Pipe: handshake, направления, PreAuth таймаут, разрывы, reconnect | 102 | 0 |
| 19 | Границы тестового Pairing и секретов | 23 | 0 |
| 20 | Fail-Closed на реальном SQLite во временных БД | 11 | 0 |
| 21 | Реальные дочерние `ApplicationHost.exe`, UI pipe, `L-Bridge-A` | 25 | 0 |
| 22 | E2E Host↔AddIn через непрозрачный Bridge, подмена кадров, replay/sequence | 142 | 0 |
| 23 | Финальные границы HKDF-контекста и счётчика `MaxNormalSequence` | 36 | 0 |
| **24 (новая G-4.3)** | **F-MAJ-01: таймаут регистрации** (7 `RunTest`: дефолт 30 с, истечение, гонка границы, shutdown Host, reconnect, запоздалая регистрация, EOF гонка) | **85** | **0** |
| **25 (новая G-4.3)** | **F-MAJ-02: строгая последовательная модель** (4 `RunTest`: нет вытеснения, нет параллельных сессий, нет авто-повтора при reconnect + освобождение слота, реальный дочерний `ApplicationHost.exe`) | **37** | **0** |
| **26 (новая G-4.3)** | **F-MAJ-03: общий E2E-код в `Contracts`** (5 `RunTest`: размещение/ссылки сборки, независимые Python-векторы + побайтовый JSON, MAC/replay на общем кодеке, 32 проверки паритета BCL-парсера с `System.Text.Json`, CSPRNG и живая E2E-сессия) | **204** | **0** |
| **ИТОГ** | Группы 1–23 (прежний полный набор без правок тестов) = **2508**; новые группы 24–26 = **326** (85 + 37 + 204) | **2834** | **0** |

Дополнительно вне runner выполнена проверка в **Windows PowerShell 5.1 на .NET Framework 4.8.9310.0** со свежей `SolidPilot.Contracts.dll` — **9 проверок из 9 пройдены (Failed = 0, exit 0)**.

**Контроль изоляции и отсутствия побочных эффектов (проверено отдельными командами PowerShell после завершения обоих прогонов):**
- Пользовательская БД `%LOCALAPPDATA%\SolidPilot\solidpilot.db` не открывалась и не изменялась: контрольный тест runner внутри каждого прогона и независимая проверка только файловых метаданных (без открытия файла) дали одинаковые значения `Length = 36864` и `LastWriteTimeUtc = 2026-12-26T11:08:07.2462756Z` до и после всех прогонов. Все временные SQLite БД и дочерние Host работали исключительно с новыми GUID-папками в `%TEMP%` и переменной `SOLIDPILOT_DB_PATH` (со стандартной очисткой `ClearAllPools()` внутри runner).
- После завершения прогонов в системе **0** оставшихся процессов `Pil.G1.Contracts.Tests*` и **0** процессов `SolidPilot.ApplicationHost*`.
- Пользовательский процесс `SLDWORKS.exe` (PID 13500, открытый у пользователя во время всей задачи) **не затрагивался** — продолжает работать с тем же PID; COM/SOLIDWORKS API не вызывались.
- Windows Credential Manager, сеть KIMI.AI, GitHub/remote Git не вызывались.

**Честная история промежуточных шагов в процессе разработки (чтобы не смешивать с финальными прогонами):**
1. На Этапе A после реализации таймаута сразу выполнен полный прогон: сборка 0/0, **2593/2593 passed, exit 0**.
2. При первом прогоне Этапа B из-за ошибки области видимости переменной `s1` в новом тесте сборка runner упала с `CS0103`. Выполненная в том же скрипте вслед за сборкой строка запуска без `&&` запустила старый `.exe` (показал прежние 2593) — этот запуск **не засчитывался** как результат Этапа B. Ошибка объявления `s1` исправлена, дальше во всех скриптах запуск тестов жёстко ставился под условие успеха сборки; Этап B после корректной сборки прошёл полный прогон **2630/2630, exit 0**.
3. На первом прогоне Этапа C при размещении типов непосредственно в CLR-неймспейс `SolidPilot.Contracts.Pil` тесты показали `2870 passed, 2 failed` в старой группе 5 (инвариант «ровно 14 DTO с namespace `urn:solidpilot:pil` в неймспейсе `SolidPilot.Contracts.Pil»`). Тесты G-1 не менялись: вместо этого перенесённые E2E-классы помещены в дочерний неймспейс `SolidPilot.Contracts.Pil.E2E` внутри той же сборки `Contracts`. После этого все сборки 0/0 и **два финальных полных прогона дали ровно 2834/2834, Failed = 0, exit 0**.

---

## 8. Сравнение поведения протокола до и после исправлений

| Аспект протокола / сессии | Было (до G-4.3, код `1a19367`/`46ea781`) | Стало (после G-4.3) | Изменился ли проводной формат / криптография |
|---|---|---|---|
| Сообщения handshake (`PilHello`, `PilChallenge`, `PilAuthResponse`, `PilAuthResult`) | 4 открытых `IpcEnvelope` с DTO `Contracts.Pil`, порядок и белый список `PreAuth` (`PilHello`, `PilAuthResponse`) | То же самое, без изменений порядка и состава | **Нет** |
| HMAC proofs (`ClientProof`, `ServerProof`) и HKDF-SHA256 ключей | HMAC-SHA256 32 байта Base64URL; `IKM = sharedSecret`, `salt = SHA256(CN\|\|SN)`, 2 направленных ключа с полным контекстом (`BridgeInstanceId`, `handshakeContextId`) | Те же алгоритмы, домены, поля и порядок байтов входа; доказано совпадением с независимыми Python-векторами | **Нет — ключи и proofs побайтово прежние** |
| Формирование nonce CSPRNG | 32 случайных байта через статический `RandomNumberGenerator.GetBytes(32)` | 32 случайных байта через `RandomNumberGenerator.Create().GetBytes(byte[])` | **Нет — тот же размер/энтропия/Base64URL (43 символа без padding)** |
| Сравнение MAC/proof в постоянное время | `CryptographicOperations.FixedTimeEquals` | Собственный XOR-цикл в `PilCryptoPrimitives.FixedTimeEquals` | **Нет — результат сравнения идентичен** |
| Оболочка post-handshake сообщений (`PilProtectedFrame`) и MAC | Отдельный `[DataContract]` с 9 полями, JSON UTF-8 без BOM; HMAC по каноническому входу с `Sequence` и `Payload` | Тот же класс с теми же `Order`, `EmitDefaultValue`, `DataContract(Namespace = "urn:solidpilot:pil.e2e.transport")` и тем же MAC-входом (проверено побайтовой строкой JSON и MAC-векторами) | **Нет — байты JSON и MAC не изменились** |
| Replay и счётчик последовательности | 64-битный счётчик от 1 на направление, MAC до счётчика, пропуски разрешены, `MaxNormalSequence = long.MaxValue - 1`, граничный `MaxValue` → отказ сеанса `SequenceExhausted` | Полностью тот же `PilSessionSequenceGuard` (перенесён без смены логики) | **Нет** |
| Ожидание `AdapterRegistration` после входа в `Authenticated` | **Таймаута не было**: клиент мог бессрочно оставаться в `Authenticated` и держать единственный слот сервера до перезапуска Host/разрыва pipe | **Таймаут 30 с (настраиваемый параметр `RegistrationTimeout`)**: при истечении сессия закрывается в `Disconnected` (`LastDisconnectReason = "RegistrationTimeout"`, `LastErrorCode = OperationTimeout`), best-effort отправляется защищённый `PilError(OperationTimeout)` (при гонке внутри регистрации — защищённый `AdapterRegistrationResult Accepted=false, OperationTimeout`), затем EOF; поздняя регистрация не принимается | **Формат сообщений не меняется**; добавлено новое условие закрытия бездействующей незарегистрированной сессии. В нормальном сценарии (регистрация в пределах 30 с) поведение на проводе идентично прежнему |
| Гонка таймаута с регистрацией / закрытием Host | — (таймера не было) | Проверка таймера до dispatch кадра и снятие+проверка перед `Ready`; остановка Host прерывает ожидание немедленно с причиной `HostShutdown` (без 30-секундной задержки), таймаут закрывает как `RegistrationTimeout` | **Нет — только политика таймера жизненного цикла сессии** |
| Повторное подключение с тем же `AdapterId` | Строго последовательная модель по факту (`maxNumberOfServerInstances = 1`, последовательный цикл), но документальный текст R-09 расходился с поведением, тестов на второй параллельный вход не было | Поведение **то же** и теперь **прямо утверждено как модель V1 и покрыто тестами** (второй вход не вытесняет живую сессию, принимается после завершения/потери предыдущей); без реестра по `AdapterId` и без вытеснения | **Нет — поведение канала не менялось, зафиксирована и доказана его семантика** |
| Размещение сборок общих типов | `PilCryptoPrimitives`, `PilProtectedFrame(Codec)`, `PilEndToEndEndpoint`, `PilSessionSequenceGuard`, `PilIntegrationException` находились в `ApplicationHost.dll` (`net10.0`) и были недоступны будущему AddIn `net48` | Те же типы находятся в `SolidPilot.Contracts.dll` (`netstandard2.0`, C# 7.3) в namespace `SolidPilot.Contracts.Pil.E2E`; `ApplicationHost` вызывает их оттуда; тесты и Host используют один общий код | **На провод не влияет** (CLR namespace и имя сборки не передаются в кадрах); меняется только ссылочная доступность для `net48` |

---

## 9. Оставшиеся ограничения и технический долг (не входивший в три замечания и не исправлявшийся)

1. **Синхронизация управляющих документов не выполнена по прямому запрету задания:**
   - `_V1.md` по-прежнему содержит устаревшие формулировки про неразрешённость G-4 и отложенные параметры `OQ-V1-03`, а в части `R-09` / D.2.5 / E.3 — формулировки про вытеснение старой сессии и словарь активных сессий по `AdapterId`, которые настоящим решением признаны несоответствующими утверждённой строго последовательной модели V1. Для обновления текста `_V1.md` нужна **отдельная явная документальная задача пользователя**.
   - Слои отчёта `Report_G-4` (A.3.1/A.3.4 против B.Финал) и описание путей файлов `Integration/` в отчётах G-4/приёмке отражают состояние до переноса E2E-типов в `Contracts/Pil/E2E/` — актуальная карта размещения приведена в настоящем отчёте G-4.3 (разделы 2 и 5). `PROGRESS.md` также не редактировался в этой задаче, так как в §7 задания разрешались только исходники, тесты и новый отчёт.
2. **Секреты и Pairing по-прежнему тестовые (`OQ-V1-04`):** CM-реализации `IAdapterSecretStore` нет, на не-`SolidPilot.Test.*` pipe хранилище секрета `null` (вход невозможен — Fail-Closed). В процессных тестах применяется публичный детерминированный тестовый вектор, только на `SolidPilot.Test.*`. Реальный Pairing, согласие `UserApproved` с реальным провайдером и безопасная передача общего секрета в будущий AddIn в обход Bridge остаются отложенными задачами с отдельным архитектурным решением. Положительная ветка реального `UserApproved` провайдера тестами не покрывается по причине его отсутствия в Foundation.
3. **Шифрования `Payload` нет:** HMAC обеспечивает подлинность/целостность и анти-replay, но `Payload` внутри `PilProtectedFrame` передаётся открытым JSON. Это согласованная граница `OQ-V1-03`, не изменялась.
4. **Отсутствующий перенос тестового клиентского `ServerProof` в блокирующее условие и поведение AddIn E.2 на проводе (`F-MIN-01`, `F-MIN-02` из приёмки — класс MINOR, вне объёма этого задания §5 «Не исправлять технический долг, не относящийся к трём замечаниям»):**
   - в тестовом `SimulatedE2EClient` флаг `LastServerProofVerified` по-прежнему проверяется позитивно в тестах, но не прерывает клиентский `PerformHandshake` при `false` (для общих примитивов это не препятствие — в будущем AddIn вызывающий код должен обязательно проверять `ServerProof` через `PilCryptoPrimitives.FixedTimeEquals`/`FixedTimeEquals` декодированных байтов до отправки `PilAuthResponse` и вывода ключей);
   - реакция тестового AddIn на потерю связи в `Suspended` с реальным сбросом `HostSessionId` и веткой невозможной отмены и внешний процесс Bridge с FSM E.1 и `PilLinkEvent` — относится к **G-5** и здесь не начиналась.
5. **`PilCancelOperation` по проводу не отправляется:** `PilBridgeSession` при локальном таймауте операции ставит `Failed`/`OperationTimeout` (разрешено C.5), но не формирует исходящий `PilCancelOperation` к AddIn. Передача `PilCancelOperation` через Bridge к симулятору прямо входит в критерии **G-5** (`_V1.md:1042`) — здесь не расширялся объём G-4.3.
6. **COM-загрузка `SolidPilot.Contracts.dll` внутрь будущего `SLDWORKS.exe` (G-6):** мы доказали, что `Contracts.dll` (`netstandard2.0`) исполняется на CLR .NET Framework 4.8 и использует только BCL без новых пакетов. Внутри реального процесса `SLDWORKS.exe` остаётся предметом **G-6** стандартная прокладка `AppDomain.AssemblyResolve` (и/или `BootstrapDependencyResolution` до первого JIT-обращения к типам `Contracts` в отдельном методе `NoInlining`) по схеме F.6.5 (`_V1.md:881–883`) для надёжного поиска `Contracts.dll` из папки AddIn вне `AppDomain.BaseDirectory` SOLIDWORKS, а также проверка на `net48` offline с реальным AddIn `.csproj` (G-6 — пока проекта AddIn нет и он не создавался).
7. **Прочий ранее зафиксированный технический долг (не тронут намеренно):**
   - `DefaultCommandTimeoutSeconds = 30` остаётся предварительным параметром;
   - транспортный носитель диагностики плеча T1 без доступа к SQLite (`OQ-V1-05`) не выделен отдельно от адаптерного `Diagnostic.Ping` (на UI pipe локальный `PingRequest` работает);
   - условие `AdapterId` при `Success=true` не встроено в общий `PilMessageCodec` G-1 (на сервере G-4 оно выполняется фактически — `PilHandshakeService` всегда ставит `AdapterId`);
   - `SaveAdapterAsync` остаётся Upsert (`_V1.md:973`), поэтому правило «записи `PilAdapters` только через Pairing» держится на дисциплине вызывающего слоя (сессия вызывает только `GetAdapterAsync` — `WriteCallCount == 0` в тестах подтверждено);
   - мелкие несоответствия формата `MessageId`/`RequestId` (`"N"` и непустота в общем `ValidateEnvelope` вместо `"D"` GUID из C.2) и свойство `LastDispatchedMessageType`, ставящееся на входе в `HandleAuthenticatedMessageAsync` до валидации внутреннего DTO — оставлены как было в G-4 (на безопасность не влияют: неверный MAC/sequence идут в `VerifyInboundFrame` до него и сессия закрывается);
   - таблица `PilOperations` и персистентный реестр операций/реконсиляция `AC-01` не вводятся — по `OQ-V1-02` обязаны появиться **до первой изменяющей CAD-команды**.

---

## 10. Итоговый статус по каждому замечанию

| ID замечания | Статус | Краткое обоснование со ссылкой на доказательства |
|---|---|---|
| **F-MAJ-01** (отсутствие таймаута ожидания `AdapterRegistration`) | **`RESOLVED`** | Реализован утверждённый таймаут ровно **30 с** (`DefaultRegistrationTimeoutSeconds = 30`), закрытие соединения и терминальный `Disconnected` без перехода в `Ready` при истечении, освобождение ресурсов/слота сервера, отклонение запоздалой регистрации и защищённая от гонок обработка одновременных событий (регистрация/таймаут/отмена соединения/остановка Host). Подтверждено сборкой 0/0, живыми тестами **группы 24 (85/85)** всех 6 обязательных сценариев §4 Этап A + дополнительной гонки EOF, а также полным регрессионным прогоном **дважды по 2834/2834 (exit 0)** без зависаний и утечек процессов |
| **F-MAJ-02** (несогласованность повторного подключения с моделью одного последовательного подключения / R-09) | **`RESOLVED` в коде** (документальная синхронизация управляющего документа `_V1.md` ожидает отдельного разрешения) | Проверка кода подтвердила соответствие реализации утверждённой **строго последовательной модели V1 без вытеснения** (один последовательный экземпляр pipe, без реестра по `AdapterId` — дополнительная инфраструктура не создавалась, логика сервера не менялась). Противоречие текстовых формулировок **R-09** про вытеснение **явно зафиксировано здесь (раздел 4)** как несоответствующее утверждённому решению V1 (управляющие документы не изменены по запрету). Подтверждено тестами **группы 25 (37/37)**: отсутствие вытеснения и параллельных активных сессий (строгий счётчик `active == 1`), повторное подключение с тем же `AdapterId` после завершения/потери, включая **реальный дочерний процесс `ApplicationHost.exe`**, и полным регрессионным прогоном |
| **F-MAJ-03** (несовместимость общего E2E-кода с .NET Framework 4.8) | **`RESOLVED`** | Выполнен проверку-обоснованный **Вариант 1 — перенос общего E2E-кода в существующий `SolidPilot.Contracts` (`netstandard2.0`, C# 7.3, неймспейс `SolidPilot.Contracts.Pil.E2E`)** без изменения `.csproj`, `.sln`, TFM и без NuGet. API, отсутствующие в `net48` (`System.Text.Json`, `CryptographicOperations`, статический `RNG.GetBytes`), исключены с доказанной эквивалентностью; алгоритмы HKDF-SHA256/HMAC-SHA256, направленность ключей, порядок MAC→direction→sequence и проводной JSON-формат сохранены без изменений. Подтверждено: сборкой **всех 4 проектов Solution** (включая WPF `net48` `UI`), тестами **группы 26 (204/204)** с независимыми Python-векторами и побайтовым контролем JSON/MAC, **фактическим исполнением той же `SolidPilot.Contracts.dll` внутри реального CLR .NET Framework 4.8.9310.0 (9/9 проверок, те же выходы векторов, что на Python и `net10`)** и полными регрессионными прогонами **2 × 2834/2834, exit 0**. Будущему AddIn `net48` для доступа к общим контрактам и E2E-компонентам достаточно одной разрешённой ссылки `ProjectReference` на `SolidPilot.Contracts.csproj` (`using SolidPilot.Contracts.Pil;` и `using SolidPilot.Contracts.Pil.E2E;`) |

---

## Контроль Git и границ полномочий на момент окончания отчёта

- Ветка: `main`. Локальный `HEAD`: `46ea781e98d2f73d68be92f468f9a4a7470463c8` (не менялся с начала задачи).
- Коммиты, `git add` (индекс не менялся, `git diff --cached` пуст), push, merge, переключение веток и любые обращения к GitHub **не выполнялись**.
- В рабочем дереве изменены только перечисленные в разделе 2 файлы исходников/тестов (включая перемещённые `.cs` с удалением старых путей), созданы новые `.cs` в `src/SolidPilot.Contracts/Pil/E2E/` и этот отчёт `Report_G-4.3 — MAJOR Findings Resolution.md`. Посторонних новых файлов или изменений в репозитории нет.
- Задача завершена и останавливается здесь: **G-5 не начат и не разрешён** этим заданием; любой следующий шаг (приёмка правок G-4.3 пользователем, локальный коммит пользователем или отдельное решение о дальнейших этапах) ожидает отдельного указания пользователя.

---

## Дополнение G-4.4 к отчёту G-4.3 (документальная синхронизация, 29.12.2026)

Это постскриптум написан после выполнения G-4.3 и в G-4.4. Он не меняет результаты и историю выполнения самой задачи G-4.3, а синхронизирует ссылки и текущий статус документов.

1. **Git после завершения G-4.3:**
   - Раздел «Контроль Git и границ полномочий на момент окончания отчёта» выше фиксировал момент сразу после окончания работ ассистента над G-4.3 (`HEAD = 46ea781`, исходники были unstaged, `PROGRESS.md` не менялся). Это верная **историческая запись того момента**.
   - После этого **пользователь сам локально закоммитил реализацию и тесты G-4.3 в коммит `b8c3882 G-4.3`** (полный хэш `b8c388295a133c1b8f8c953b28d9572e433b00ac`, поверх `46ea781 after_G-4.2`). На старте задачи G-4.4 ветка была `main`, `HEAD = b8c388295a133c1b8f8c953b28d9572e433b00ac`, рабочее дерево чистое.

2. **Уточнение статусов замечаний по правилам G-4.4 (§4.2):**
   - **F-MAJ-01 — `RESOLVED`.**
   - **F-MAJ-02 — `RESOLVED` в коде; документальная синхронизация управляющего документа (`_V1.md`) ожидает отдельного разрешения** (статус в строке таблицы раздела 10 выше уточнён соответствующей формулировкой). Отставание текста `_V1.md` (`R-09` и др.) является **документальным расхождением**, а **не дефектом реализованного кода** (код соответствует утверждённому решению пользователя и покрыт тестами группы 25).
   - **F-MAJ-03 — `RESOLVED`** (общие E2E-компоненты в `SolidPilot.Contracts`, namespace `SolidPilot.Contracts.Pil.E2E`).

3. **Какие документы синхронизированы в G-4.4 (а что по-прежнему не тронуто):**
   - Раздел 9.1 пункта 1 настоящего отчёта («PROGRESS.md и Report_G-4 не редактировались в этой задаче») описывал объём **самой задачи G-4.3** и остаётся исторически верным для G-4.3. В последующей задаче **G-4.4** были синхронизированы неуправляющие документы: **`PROGRESS.md`**, **`Report_G-4 - Host Bridge integration foundation.md`** (новый баннер приоритета, две уточняющие пометки и раздел C), **`Приёмка G-4 — Host_Bridge Integration Foundation.md`** (статусный баннер и дополнение G-4.4), а в настоящем файле `Report_G-4.3` уточнена формулировка статуса `F-MAJ-02` в разделе 10 и добавлен этот постскриптум. Создан новый отчёт **`Report_G-4.4 — Documentation Synchronization.md`**.
   - **`_V1.md` (`Этап 0. Подготовка Integration Foundation_V1.md`) в G-4.4 по-прежнему НЕ редактировался** — редактирование управляющего плана в задании G-4.4 прямо запрещено. Точные разделы и строки `_V1.md`, требующие отдельного согласования (включая `R-09` на строках 555, 586, 999, 1155, 1185), перечислены в отчёте `Report_G-4.4 — Documentation Synchronization.md` вместе с предложением по синхронизации.

4. **Открытые пункты F-MIN-01 и F-MIN-02 (остаются открытыми):**
   - Замечания `F-MIN-01` и `F-MIN-02` **не исправлялись в G-4.3 и G-4.4 и не представляются устранёнными**. Они остаются открытыми и подлежат обязательному включению в критерии приёмки будущего **G-5**:
     - **F-MIN-01:** тестовый AddIn фиксирует результат проверки `ServerProof`, но не прерывает handshake при отрицательном результате; в реальном AddIn проверка должна выполняться с отказом **до отправки `PilAuthResponse` и до вывода ключей** (+ негативный тест).
     - **F-MIN-02:** поведение тестового AddIn при потере связи и состоянии `Suspended` проверено частично; требуется проверка соответствующего поведения реального AddIn/Bridge на реальном транспортном пути.
   - **G-5 в G-4.4 не начинался и не разрешается этим отчётом.**

5. **Проверки в G-4.4:**
   - Задание G-4.4 является чисто документальным: **исходный код и тесты не менялись**, **сборка и тесты в G-4.4 не запускались** по условию задания (§6: «Сборку и тесты не запускай: исходный код не изменяется»). Приведённые выше результаты сборок (exit 0) и прогонов (`2834/2834`, `exit 0`, `Skipped = 0`) относятся к задаче G-4.3 на коммите `b8c3882`; поскольку в G-4.4 код и тесты остались побайтово теми же (`git diff b8c3882` касается только `.md` файлов синхронизации), эти результаты сборки/тестов продолжают относиться к фактическому коду текущего дерева.
