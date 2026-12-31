# Report P-8.6.1 — Diagnostic Logging Reliability Hardening

Дата выполнения: `2026-12-31` (локальная работа на машине пользователя).
Репозиторий (идентификатор из постановки, не проверялся по сети): `Vladislav07/Explorer`. Работа велась исключительно с локальной рабочей копией `C:\Users\v.belov\source_work\SwPilot\work` (правило §2 `CLAUDE.md`).

Маркировка выводов в отчёте:
- `SOURCE VERIFIED` — проверено чтением исходного кода / локального Git diff.
- `BUILD VERIFIED` — подтверждено реальной сборкой проекта и её `ExitCode`.
- `TEST VERIFIED` — подтверждено исполнением теста в изолированной среде с наблюдаемым результатом.
- `NOT VERIFIED` — сценарий не исполнялся (по запретам постановки или выходе за разрешённую область); не заменялся предположением.

Общий итог: **ограниченное исправление F-01, F-02 и F-03 выполнено; все обязательные сценарии проверки §6 прогнаны и зелёные в полной изоляции; пакет, установленная AddIn, контракты, `.sln`, `.csproj`, CM, БД, реестр, SOLIDWORKS и живой контур не затронуты.** Финальный статус этапа — `PASS WITH LIMITATIONS` (раздел 11), окончательное принятие остаётся за пользователем.

---

## 1. Исходный HEAD и состояние рабочего дерева

`SOURCE VERIFIED` Предварительная read-only проверка выполнена до любых изменений файлов (локальные команды, без remote).

| Параметр | Значение до начала работ | Ожидание постановки | Совпадение |
| --- | --- | --- | --- |
| Локальная ветка (`git branch --show-current`) | `main` | `main` | Да |
| Локальный `HEAD` (`git rev-parse HEAD`) | `b1369101096f4680d5ee6880d13310fb8f8cc8ab` | `b1369101096f4680d5ee6880d13310fb8f8cc8ab` | Да |
| `git log -3 --oneline` | `b136910 P-8.6`, `86f02ce report_P-8.5`, `e4cbc99 Report_P-8` | Историческая цепочка P-8.6 | Да |
| `git status --short --untracked-files=all` | пустой вывод (0 изменённых и 0 untracked файлов) | чистое дерево | Да |
| `git diff --stat` и `git diff --cached --stat` | пустые (0 изменений, 0 staged) | чистый индекс | Да |
| Контрольная точка пользовательского журнала (SHA-256 и размер, только чтение) | `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4`, `380592` байт | совпадает с §5.5 | Да (`MATCH=True`) |
| Число файлов в пользовательском каталоге журналов `%LOCALAPPDATA%\SolidPilot\logs` | 1 (`host-diagnostics.log`) | без лишних файлов | Да |

GitHub/remote не вызывались, `fetch`/`pull`/`push`/команды просмотра remotes не выполнялись.

`SOURCE VERIFIED` Проверка состояния в конце этапа (до записи этого отчёта):
- локальная ветка осталась `main`, локальный `HEAD` остался `b1369101096f4680d5ee6880d13310fb8f8cc8ab`;
- staged изменений нет (`git diff --cached --stat` пуст);
- коммитов, merge, rebase, reset, checkout — не выполнялось; отчёт сохранён только локально как untracked файл.

---

## 2. Перечень изменённых файлов

`SOURCE VERIFIED` Изменены ровно **4 существующих файла `.cs`**. Новых файлов в репозитории, кроме этого локального отчёта, не создано. Файлы тестов `Pil.G1` и его safety-guard в P-8.6.1 **не редактировались**.

| Файл | Что изменено | Для какого замечания |
| --- | --- | --- |
| `src/SolidPilot.ApplicationHost/Diagnostics/DiagnosticLogger.cs` | Bounded очередь с DropNewest, bounded `Monitor.TryEnter` при постановке, раздельные монотонные счётчики, переписаны `WriterLoop`/`WriteBatchToFile` (учёт фактического исхода, строгий mutex fail-closed), `FlushDiagnostics` возвращает новый enum `FlushDiagnosticsResult` | F-02, F-03, а также ограниченная ёмкость очереди Host по критерию §8 п.4 |
| `integrations/solidworks/bridge/BridgeRelay.cs` | Изменён **только** класс `BridgeDiagnostics` внизу файла (bounded очередь + фоновый writer + `FlushPending` + счётчики). Все точки вызова `BridgeDiagnostics.Write` в `RunAsync` и `RecordExitSummaryOnce` и весь транспортный код `BridgeRelay` оставлены прежними | F-01 |
| `integrations/solidworks/bridge/Program.cs` | Существующее тело `Main` обёрнуто в `try { ... } finally { BridgeDiagnostics.FlushPending(1500); }` — bounded drain очереди перед завершением процесса на всех путях выхода (`return 0`, `1`, `2`). Коды выхода и логика аргументов/relay не менялись | F-01 (контролируемое завершение writer при штатной остановке процесса) |
| `integrations/solidworks/addin/AddInPipeServer.cs` | Переведён на очередь класс `AddInDiagnostics` (`WriteRaw` ставит строку в bounded очередь вместо записи в `FileStream`, добавлены фоновый writer, счётчики, `FlushPending`, хук `ProcessExit`), а в конец существующего метода `AddInPipeServer.Stop(TimeSpan)` добавлен вызов bounded drain `AddInDiagnostics.FlushPending(1500)`. Логика остановки pipe, таймаутов и ожидания цикла соединений не менялась | F-01 |

Итоговая статистика `git diff --stat` (до создания этого отчёта): `4 files changed, 751 insertions(+), 178 deletions(-)`.

`SOURCE VERIFIED` Файлы, которые намеренно **не редактировались**, хотя связаны с изменённым кодом:
- `src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs` — вызов `DiagnosticLogger.FlushDiagnostics(2000);` в `TerminateSession` (строка `1007`) остаётся корректным expression statement в C# при возвращаемом enum-значении (вызывающий код игнорирует результат, сборка `Pil.G1` подтвердила отсутствие ошибок и предупреждений). Логика сессии D.1.6 и `TerminateSession` не тронута.
- `src/SolidPilot.ApplicationHost/Program.cs` — bounded drain при штатном завершении процесса Host уже обеспечивается существующим хуком `AppDomain.CurrentDomain.ProcessExit` внутри `DiagnosticLogger` (`FlushDiagnostics(1500)`), который проверен исполнением в сценарии Host H9 и полном `Pil.G1`.
- Все `.sln` и `.csproj` — неизменны (`git diff --quiet` возвращает истину).

---

## 3. Описание исправлений F-01, F-02, F-03

### 3.1. F-01 — асинхронная bounded-запись Bridge и AddIn

`SOURCE VERIFIED` Ранее (`P-8.6`) `BridgeDiagnostics.Write` и `AddInDiagnostics.WriteRaw` под общим `lock (Sync)` синхронно открывали/кэшировали `FileStream`, писали строку и вызывали `Flush()` на каждое событие. Теперь оба логгера работают на одной модели с Host:

- **Только постановка в память в критическом пути:** `Write` / `WriteRaw` проверяют `ResolveLogDirectory() == null` (no-op при неполной тестовой изоляции), форматируют короткую строку в памяти (лёгкий `string.Format` + UTF-8 без BOM, без `DataContractJsonSerializer` и без файловых операций), берут точное время события `DateTime.UtcNow` и ставят готовый `byte[]` в очередь `Queue<byte[]>`.
- **Bounded постановка:** вместо неограниченного `lock (Sync)` используется `Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds)` — максимум **5 мс** ожидания lock для Bridge и AddIn (10 мс для Host). Если lock не получен за это время, событие не ставится в очередь и сразу учитывается в счётчике `DroppedCount` через `Interlocked.Increment` (сам инкремент не требует захвата `Sync`).
- **Bounded ёмкость и явная политика переполнения:** ёмкость очереди фиксирована константой `MaxQueueCapacity = 2048` для Bridge и AddIn (`4096` для Host). Политика переполнения — **DropNewest**: при достижении ёмкости новое событие отбрасывается, инкрементируется `DroppedCount` и `failureEpoch`; вызывающий поток никогда не ждёт свободного места в очереди. `EnsureWriterStartedLocked` запускает writer под тем же коротким lock и только один раз.
- **Учёт потерянных и незаписанных событий:** в Bridge и AddIn введены отдельные `Interlocked`-счётчики и свойства для их чтения:
  - `EnqueuedCount` — сколько событий поставлено в очередь;
  - `WrittenCount` — сколько успешно записано и сброшено (`Flush()`) в файл;
  - `WriteFailedCount` — сколько событий завершились ошибкой файлового I/O или недоступности каталога (`dir == null` при обработке пачки);
  - `MutexFailureCount` — сколько событий не было записано из-за недоступности межпроцессного mutex;
  - `DroppedCount` — сколько событий отброшено на входе (переполнение очереди или timeout захвата lock).
  Инвариант бухгалтерии при опустошённой очереди: `EnqueuedCount = WrittenCount + WriteFailedCount + MutexFailureCount` (`DroppedCount` — события, не попавшие в очередь: `EnqueuedCount + DroppedCount` равно полному числу вызовов записи при включённой изоляции). `FlushPending` дополнительно возвращает `false`, если с момента прошлого его отчёта были потери или ошибки записи. Это даёт внутреннюю диагностику потерь без добавления новых типов событий в файл (формат и набор имён событий §4 сохранены).
- **Фоновый writer и отсутствие рекурсии:** выделенный поток `IsBackground = true` (`SolidPilot.BridgeDiagnostics.Writer` / `SolidPilot.AddInDiagnostics.Writer`) снимает пачки размером не более `MaxBatchSize = 64` и пишет их в `FileStream` (локальный `using` на пачку, `OpenOrCreate` + `Seek(End)` + один `Write` + `Flush()`). Запись защищена собственным межпроцессным mutex (`Local\SolidPilot.BridgeDiagnostics.Write.v1` / `Local\SolidPilot.AddInDiagnostics.Write.v1`) с тем же fail-closed правилом — не писать без подтверждённого владения. Ошибки writer ловятся внутренними `catch` и переводятся только в инкремент счётчиков и `PulseAll` — никакого рекурсивного логирования ошибки самого writer и никакого влияния на Bridge relay или AddIn pipe loop.
- **Контролируемое завершение и bounded drain без зависания:**
  - `FlushPending(int timeoutMilliseconds = 1500)` — только барьер ожидания (`Monitor.Wait` шагами не более 50 мс до `timeoutMilliseconds`), **без файлового I/O на вызывающем потоке** (безопасно для STA потока). Возвращает `true`, только если все события, поставленные до вызова, завершили попытку записи без незарепортованных ошибок/потерь.
  - Bridge: `Program.Main` в `finally` вызывает `BridgeDiagnostics.FlushPending(1500)` перед возвратом процесса (`return 0/1/2`) + хук `ProcessExit` (`FlushPending(1500)`).
  - AddIn: вызов `AddInDiagnostics.FlushPending(1500)` добавлен в конец `AddInPipeServer.Stop(TimeSpan)` (после остановки цикла соединений) и в хук `AppDomain.CurrentDomain.ProcessExit`. Поток writer намеренно не останавливается навсегда при `Stop`, чтобы при повторной активации AddIn в том же процессе `SLDWORKS.exe` логгер продолжал работать без потери новых событий; поскольку поток является `IsBackground = true`, завершение процесса никогда не ждёт его завершения.

### 3.2. F-02 — корректная семантика Host `FlushDiagnostics`

`SOURCE VERIFIED` Ранее в `DiagnosticLogger.WriterLoop` блок `finally` безусловно выполнял `_writtenCount += batch.Count`, поэтому счётчик «успешно записанных» рос даже при исключении файлового I/O или выходе по `dir == null`. Теперь:

- События разделены по четырём независимым понятиям (`Interlocked`-счётчики, чтение через публичные свойства класса `DiagnosticLogger` внутри сборки `ApplicationHost` — не в `Contracts`):
  - поставленные в очередь: `EnqueuedCount`;
  - успешно записанные: `WrittenCount` (увеличивается **только** в ветке `outcome == BatchWriteOutcome.Written` после успешного выполнения `fs.Write` и `fs.Flush()` под владением mutex);
  - потерянные (не попавшие в очередь из-за переполнения или занятого lock): `DroppedCount` (отдельно учитываются ошибки mutex — `MutexFailureCount`);
  - ошибка записи/завершения ошибкой: `WriteFailedCount` (ошибка файлового I/O или `dir == null` при обработке пачки) и `MutexFailureCount` (не записано без владения mutex).
- Для ожидания введён отдельный вспомогательный счётчик `_completedCount` (количество событий, чья **попытка** записи завершена — сумма успешно и неуспешно обработанных пачек). Он нужен только для того, чтобы барьер `Flush` мог дождаться конца обработки, не зависая на проваленной пачке, и не считал провал успехом.
- Метод `FlushDiagnostics(int timeoutMilliseconds = 2000)` теперь возвращает новый `public enum FlushDiagnosticsResult` (размещён в `src/SolidPilot.ApplicationHost/Diagnostics/DiagnosticLogger.cs`, пространство имён `SolidPilot.ApplicationHost.Diagnostics`; публичные контракты `Contracts` **не менялись**):
  - `Success` (0) — все события, поставленные в очередь до вызова `Flush`, завершили запись успешно, и с прошлого неуспешного отчёта `Flush` не было ни ошибок записи, ни потерь;
  - `WriteError` (1) — была ошибка файлового I/O при записи;
  - `Timeout` (2) — истёк переданный ограниченный `timeoutMilliseconds`, а события ещё не обработаны writer'ом;
  - `DirectoryUnavailable` (3) — при обработке пачки `ResolveLogDirectory()` вернул `null` (каталог недоступен/изоляция перестала давать путь) — события в `WrittenCount` не попали;
  - `WriterUnavailable` (4) — в очереди есть невыполненные события, но фоновый поток writer не запущен или завершился (`!IsAlive`);
  - `MutexUnavailable` (5) — события не записаны из-за недоступности mutex (создание не удалось, timeout или ошибка `WaitOne`);
  - `EventsDropped` (6) — происходило отбрасывание событий из-за переполнения очереди или timeout захвата lock постановки.
- Механизм отчёта ошибок — монотонный водяной знак `_failureEpoch` против `_reportedFailureEpoch` под `Interlocked`: первый `Flush`, обнаруживший новые потери/ошибки, возвращает соответствующий неуспех (по `_lastFailureKindValue`); следующий чистый `Flush` при успешной записи новых событий снова возвращает `Success` (старая ошибка не «залипает» вечно). При этом `Flush` никогда не вернёт `Success`, пока события до цели не завершены или пока в текущем окне были несброшенные потери/ошибки.

### 3.3. F-03 — строгое владение межпроцессным mutex Host

`SOURCE VERIFIED` Имя межпроцессного mutex прежнее (`Local\SolidPilot.DiagnosticLogger.Write.v1`) — совместимость с разделяемым журналом сохранена.

- **Ошибка создания mutex:** если в статическом конструкторе `new Mutex(...)` выбросил исключение и `_writeMutex` равен `null`, прежний комментарий «file is still appended per batch» убран. В `WriteBatchToFile` стоит проверка `if (_writeMutex == null) return BatchWriteOutcome.MutexUnavailable;` — выполняется **до** склейки файлового пути и до любого обращения к каталогу/файлу.
- **Таймаут или ошибка `WaitOne`:** `mutexHeld = _writeMutex.WaitOne(1500)` (`MutexWaitTimeoutMilliseconds = 1500` — конечное ожидание, не бесконечное). Если `WaitOne` вернул `false` или бросил исключение (не `AbandonedMutexException`), `mutexHeld` остаётся `false`, выполняется `if (!mutexHeld) return BatchWriteOutcome.MutexUnavailable;` — файл **не открывается вообще** (`Directory.CreateDirectory`, `FileStream` стоят строго после этой проверки). События пачки уходят в `MutexFailureCount` и `CompletedCount`, а `WrittenCount` не меняется.
- **`AbandonedMutexException`:** ловится отдельно: текущий поток writer получает владение (`mutexHeld = true`), инкрементируется `AbandonedMutexCount`, а длина и позиция записи перечитываются заново (`fs.Seek(0, SeekOrigin.End)` и проверка `MaxLogBytes`) уже под нашим владением — неконсистентный позиционный указатель предыдущего владельца не используется.
- **Освобождение и отсутствие deadlock:** `ReleaseMutex()` вызывается в `finally` только при `mutexHeld == true` на том же потоке writer'а, который захватывал mutex (все Acquire/Release сосредоточены в одном синхронном вызове `WriteBatchToFile`). Внешний `catch` в `WriterLoop` гарантирует, что ни одно исключение не убьёт поток writer. Второй, незащищённый путь записи в коде отсутствует.

---

## 4. Обоснование выбранной архитектуры очередей и shutdown

Выбран минимальный вариант в существующих трёх логгерах без новых проектов, без новых NuGet и без универсальной инфраструктуры логирования.

| Параметр / решение | Host (`DiagnosticLogger`) | Bridge (`BridgeDiagnostics`) | AddIn (`AddInDiagnostics`) | Обоснование |
| --- | --- | --- | --- | --- |
| Структура очереди | `Queue<byte[]>` под `Sync` | `Queue<byte[]>` под `Sync` | `Queue<byte[]>` под `Sync` | Однородный простой FIFO без зависимостей `System.Collections.Concurrent` сверх нужного; уже использовался в Host |
| Максимальная ёмкость (`MaxQueueCapacity`) | `4096` | `2048` | `2048` | Ограниченный потолок памяти; запас в 4096 для Host исключает переполнение на интенсивных штатных тестах `Pil.G1` |
| Размер пачки (`MaxBatchSize`) | `256` | `64` | `64` | Ограничивает длительность одной файловой операции и даёт предсказуемую скорость слива очереди при drain |
| Политика переполнения | DropNewest (`Write` отбрасывает новое событие и увеличивает `DroppedCount`) | DropNewest (`DroppedCount`) | DropNewest (`DroppedCount`) | Никогда не блокирует producer ожиданием места; поведение предсказуемо и измеримо (`TEST VERIFIED` H10, B2, A3) |
| Максимальное ожидание lock постановки | `10` мс (`Monitor.TryEnter`) | `5` мс (`Monitor.TryEnter`) | `5` мс (`Monitor.TryEnter`) | Жёсткая верхняя граница времени постановки в критическом пути (handshake, pipe-processing, STA) |
| Файловый I/O на потоке вызывающего | Отсутствует | Отсутствует | Отсутствует | Все `Directory.CreateDirectory` и `FileStream` находятся только в `WriteBatchToFile`, вызываемом из фонового `WriterLoop` (`SOURCE VERIFIED`) |
| Поток writer и его жизненный цикл | 1 фоновый поток `IsBackground = true`, стартует при первом поставленном событии, живёт до конца процесса | Аналогично | Аналогично | .NET не ожидает background-потоки при выходе из `Main` / завершении процесса — логгер не может удержать процесс при смерти |
| Bounded drain при остановке | Хук `ProcessExit` вызывает `FlushDiagnostics(1500)`; `TerminateSession` в сессии уже вызывал `FlushDiagnostics(2000)` | `finally` в `Program.Main` вызывает `FlushPending(1500)` + хук `ProcessExit` (`1500`) | Вызов `FlushPending(1500)` в конце `AddInPipeServer.Stop` + хук `ProcessExit` (`1500`) | На каждом пути штатной остановки гарантирована попытка слива очереди с жёстким потолком времени 1500 мс; процесс не зависает при превышении ожидания |
| Межпроцессная синхронизация записи пачек | Общий `Local\SolidPilot.DiagnosticLogger.Write.v1` (fail-closed) | `Local\SolidPilot.BridgeDiagnostics.Write.v1` (fail-closed) | `Local\SolidPilot.AddInDiagnostics.Write.v1` (fail-closed) | Файл открывается/закрывается на каждую пачку под mutex — исключаются перезаписи файловых смещений между множеством процессов Bridge и между несколькими экземплярами Host |

Почему не вводить принудительную остановку потока writer при выгрузке AddIn:
- Если остановить writer в `AddInPipeServer.Stop` и отклонять новые события, то при повторной ручной активации AddIn в том же процессе `SLDWORKS.exe` статический логгер перестал бы писать до перезапуска SOLIDWORKS.
- Выбранный вариант оставляет лёгкий фоновый `IsBackground = true` поток живым, а `Stop` выполняет только bounded drain уже поставленных строк. На штатном завершении самого процесса `SLDWORKS.exe` хук `ProcessExit` повторно выполняет bounded drain. Так соблюдены и «штатное завершение с pending events», и «процесс не должен зависать из-за логгера».

Почему счётчики хранятся в памяти, а не пишутся отдельным служебным событием в журнал:
- Постановка §4 требует сохранить текущие `snake_case` имена событий и формат событий без изменений, а сценарии P-9 будут анализировать события `pil_*` и Bridge по `sessionId` / `bridgeId`.
- Счётчики `DroppedCount`, `WriteFailedCount`, `MutexFailureCount` и возвращаемые значения `FlushDiagnostics` / `FlushPending` дают точную диагностику потерь и ошибок без добавления новых имён событий в журнал и без риска рекурсивной записи при ошибке I/O.

---

## 5. Описание Flush semantics и mutex behavior

### 5.1. Семантика `FlushDiagnostics` (Host) и `FlushPending` (Bridge/AddIn)

`SOURCE VERIFIED` Пошаговый алгоритм ожидания и классификации результата:

1. Нормализация входа: если `timeoutMilliseconds < 0`, он приводится к `0` (проверка мгновенного состояния без ожидания); отрицательного или бесконечного ожидания нет. Запускается `Stopwatch`.
2. Фиксация цели под `lock (Sync)`: `target = _enqueuedCount` — число событий, успешно поставленных в очередь к моменту вызова `Flush`. События, которые другие потоки поставят позже во время ожидания, не блокируют завершение этого вызова `Flush`.
3. Цикл ожидания до `_completedCount >= target` (поскольку очередь FIFO и writer снимает и обрабатывает пачки строго по порядку, `_completedCount >= target` означает, что первые `target` поставленных событий уже прошли попытку записи):
   - перед каждым ожиданием проверяется живость потока writer (`_writerThread != null && _writerThread.IsAlive`, а также `_writerStarted`): если поток недоступен/умер при невыполненной цели — немедленный возврат `WriterUnavailable` (для Host) или `false` (для Bridge/AddIn);
   - проверка `remainingMs = timeoutMilliseconds - ElapsedMilliseconds`: при `remainingMs <= 0` — возврат `Timeout` (Host) или `false` (Bridge/AddIn), если цель ещё не достигнута;
   - ожидание `Monitor.Wait(Sync, min(remainingMs, 50))` под `Sync`. Сам `Flush` не открывает файлы и не вызывает `WriteBatchToFile`.
4. После достижения `_completedCount >= target` оценка фактического исхода (Host): сравниваются `_failureEpoch` и `_reportedFailureEpoch`. Если в системе с прошлого отчёта `Flush` были неуспешные записи, mutex-отказы или переполнение очереди — возвращается соответствующий `FlushDiagnosticsResult` (`WriteError` / `DirectoryUnavailable` / `MutexUnavailable` / `EventsDropped`, зафиксированный в `_lastFailureKindValue` на момент последней такой ошибки) и `_reportedFailureEpoch` обновляется. Иначе возвращается `Success`. Любое неожиданное исключение внутри самого `Flush` ловится внешним `catch` и возвращает `WriteError` (fail-safe: ложный `Success` исключён).

Отличие `Timeout` от ошибки записи и от потери событий (подтверждено тестами):

| Сценарий | Возвращаемое значение `FlushDiagnostics` | Что происходит с событиями после возврата |
| --- | --- | --- |
| Запись и сброс прошли штатно (H1) | `Success` | Все события находятся в файле, `WrittenCount` равен числу событий |
| Ошибка ФС при записи пачки — путь каталога занят файлом (H2) | `WriteError` | `WrittenCount` остаётся `0` для этих событий, `WriteFailedCount` растёт на размер пачки |
| `dir == null` в момент обработки пачки (проверка приватного метода напрямую в изоляции) | Ветка `BatchWriteOutcome.DirectoryUnavailable` (`Flush` вернул бы `DirectoryUnavailable`) | Пачка не пишется, `_writtenCount` не увеличивается, события идут в `WriteFailedCount` |
| `Flush(200)` при занятом внешнем mutex на 1500 мс (`WaitOne` writer'а) — H3 | `Timeout` (вызов занял около 214–216 мс) | События не потеряны: после освобождения mutex записываются, последующий `Flush(8000)` возвращает `Success` |
| Mutex истёк по `WaitOne(1500)` при `Flush(8000)` — H4 | `MutexUnavailable` | Файл вообще не создаётся; события учтены в `MutexFailureCount` |
| Очередь переполнена (потери) — H10 | `Flush` во время блокировки вернул `Timeout`, последующий drain вернул `EventsDropped` (не `Success` при наличии потерь) | Потерянные события точно посчитаны в `DroppedCount`, записанные — в `WrittenCount`, сходятся с содержимым файла |

### 5.2. Поведение межпроцессного mutex (Host)

`SOURCE VERIFIED` Итоговая таблица веток захвата и освобождения mutex в `WriteBatchToFile`:

| Состояние / событие mutex | `mutexHeld` на выходе блока захвата | Открывается ли файл? | Значение возврата `WriteBatchToFile` | Учёт в счётчиках и освобождение |
| --- | --- | --- | --- | --- |
| `_writeMutex == null` (не удалось создать в static ctor или поле оказалось `null`) | Не применимо (ранний выход до `try`) | Нет | `BatchWriteOutcome.MutexUnavailable` | `MutexFailureCount += N`, `CompletedCount += N`, `failureEpoch++`; `ReleaseMutex` не вызывается |
| `WaitOne(1500)` вернул `true` | `true` | Да (после проверки `mutexHeld`) | `Written` при успешном `Write`+`Flush`, иначе `WriteError` | `WrittenCount += N` только при `Written`; `ReleaseMutex()` в `finally` при `mutexHeld == true` |
| `WaitOne(1500)` вернул `false` (таймаут) | `false` | Нет | `BatchWriteOutcome.MutexUnavailable` | `MutexFailureCount += N`; `ReleaseMutex()` не вызывается |
| `AbandonedMutexException` | `true` (поток получил владение) | Да, длина/позиция файла перечитываются заново под нашим владением | `Written` при успешной записи | Инкрементируется `AbandonedMutexCount`; `ReleaseMutex()` выполняется в `finally` |
| Другая ошибка/исключение `WaitOne` | `false` | Нет | `BatchWriteOutcome.MutexUnavailable` | `MutexFailureCount += N`; `ReleaseMutex()` не вызывается |

Контекст идентичных проверок mutex (собственные именованные mutex с такой же fail-closed логикой использованы в Bridge и AddIn, чтобы при их межпроцессной записи не допускать перезаписей): отсутствие владения никогда не ведёт к открытию файла ни в одном из трёх логгеров.

---

## 6. Список сборок и тестов с точными командами, результатами и ExitCode

### 6.1. Сборки проектов репозитория

Все сборки выполнены последовательно (без параллельной записи в общие `obj` общих проектов), в конфигурации `Release`, по прямым путям `.csproj` (никогда не через `SolidPilot.sln` и не в deployment package).

| № | Команда (от корня репозитория `C:\Users\v.belov\source_work\SwPilot\work`) | ExitCode | Ошибок | Предупреждений | Метка |
| --- | --- | --- | --- | --- | --- |
| 1 | `dotnet build src\SolidPilot.ApplicationHost\SolidPilot.ApplicationHost.csproj -c Release` | `0` | `0` | `0` | `BUILD VERIFIED` |
| 2 | `dotnet publish integrations\solidworks\bridge\SolidPilot.Pil.Bridge.csproj -c Release -o C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\bridge\bin\Release\net10.0\publish` (локальный `bin\...\publish`, нужный `Pil.G1` по `G5LocateBridgeExe`) | `0` | `0` | `0` | `BUILD VERIFIED` |
| 3 | `dotnet build integrations\solidworks\addin\SolidPilot.Pil.SolidWorksAddIn.csproj -c Release` (только локальный `bin\Release\net48`) | `0` | `0` | `0` | `BUILD VERIFIED` |
| 4 | `dotnet build integrations\solidworks\tests\Pil.G1.Contracts.Tests\Pil.G1.Contracts.Tests.csproj -c Release` | `0` | `0` | `0` | `BUILD VERIFIED` |

Проверка свежести скомпилированных сборок по UTC времени изменения: исходники были изменены в интервале `09:16:14Z`–`09:17:06Z`, а собранные DLL получили время изменения позже — `SolidPilot.ApplicationHost.dll` в `09:17:34.130Z`, `SolidPilot.Pil.Bridge.dll` (publish) в `09:17:34.758Z`, `SolidPilot.Pil.SolidWorksAddIn.dll` в `09:17:35.333Z`, `Pil.G1.Contracts.Tests.dll` в `09:17:37.258Z` (`BUILD VERIFIED`). Полные логи сборок сохранены вне репозитория в `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-Work\build-*.log`.

### 6.2. Узконаправленные тесты логгеров (внешние harness-ы строго в `%TEMP%`)

В соответствии с §6 постановки созданы два узконаправленных тестовых harness-проекта **только вне репозитория** (не добавлены в `SolidPilot.sln`, не меняют ни одного `.csproj` репозитория):
- `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-Work\Harness\HostBridgeTests\HostBridgeTests.csproj` — консольный `net10.0`, `LangVersion 7.3`, **0 PackageReference и 0 ProjectReference**. Тестирует реальные скомпилированные сборки Host и Bridge (`Assembly.LoadFrom` на DLL в `bin\Release` и `bin\Release\net10.0\publish`, вызов методов/свойств через рефлексию, а также реальные дочерние процессы harness и реальные дочерние процессы `SolidPilot.Pil.Bridge.exe`).
- `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-Work\Harness\AddInLoggerTests\AddInLoggerTests.csproj` — консольный `net48`, `LangVersion 7.3`, **0 PackageReference и 0 ProjectReference**. Загружает реальную сборку `SolidPilot.Pil.SolidWorksAddIn.dll` из локального `integrations\solidworks\addin\bin\Release\net48\` через `Assembly.LoadFrom` и вызывает реальный `internal` класс `AddInDiagnostics` (`WriteRaw`, `FlushPending`, счётчики, `ResolveLogDirectory`, `CurrentLogPath`) через рефлексию. Методы `AddInDiagnostics` используют только BCL-типы и не ссылаются в своих сигнатурах/телах на Interop COM — COM и `SLDWORKS.exe` при этом не загружаются и не вызываются.

Сборка harness-ов (restore строго с пустой локальной папкой NuGet в `%TEMP%` — никаких обращений к сети/NuGet-серверам):
- `dotnet build <путь к HostBridgeTests.csproj> -c Release --source C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-Work\empty-nuget-source` -> `ExitCode = 0`, 0 предупреждений, 0 ошибок (`BUILD VERIFIED`).
- `dotnet build <путь к AddInLoggerTests.csproj> -c Release --source C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-Work\empty-nuget-source` -> `ExitCode = 0`, 0 предупреждений, 0 ошибок (`BUILD VERIFIED`).

Окружение запуска финальных прогонов harness-ов (задавалось до старта процессов):
- `SOLIDPILOT_DIAGNOSTICS_DIR` — отдельный абсолютный канонический каталог внутри `%TEMP%` (проверен программно `Path.GetFullPath` на начало с `Path.GetTempPath()` и отсутствие `SolidPilot-P8-Isolated` / `%LOCALAPPDATA%\SolidPilot`);
- `SOLIDPILOT_TEST_ISOLATION` = `"1"`;
- `SOLIDPILOT_DB_PATH` — путь внутри того же изолированного каталога в `%TEMP%` (сами тесты логгеров БД не используют и БД не создают — §5.3);
- для AddIn harness дополнительно `P861_ADDIN_DLL` указывала на локальный `bin\Release\net48\SolidPilot.Pil.SolidWorksAddIn.dll`, для Host/Bridge harness — `P861_REPO_ROOT` на локальный корень репозитория.
- Перед запуском проверено, что на машине `0` процессов `SolidPilot.ApplicationHost`, `SolidPilot.Pil.Bridge` и `Pil.G1.Contracts.Tests` (чтобы никакой живой процесс не удерживал тестовые именованные mutex).

**Прозрачность хода проверки (история прогонов harness, код логгеров между ними не менялся):**
- Первый прогон внешних harness дал `HostBridgeLoggerTests`: `Passed=24 Failed=4 Total=28` (`ExitCode=1`) и `AddInLoggerTests`: `Passed=7 Failed=3 Total=10` (`ExitCode=1`). Разбор показал, что все причины относятся к условиям/утверждениям самого harness, а не к дефектам логгеров:
  1. В сценарии `H5` отсутствовал вызов инициализации типа перед доступом к полю (`NullReferenceException` в тестовом коде).
  2. В сценарии `H6` процесс-держатель мьютекса закрывал последний handle при выходе, поэтому kernel mutex уничтожался и пересоздавался чистым (без abandoned state). Исправлено удержанием открытого handle (`keeper` Mutex) в живом тестовом процессе — классический корректный способ теста `AbandonedMutexException`.
  3. Сценарий реального процесса Bridge `B4` запускался с закрытым stdin, поэтому Bridge штатно отработал L-Bridge-A EOF stop с кодом `0` (и эти строки `bridge_process_started`, `bridge_connecting_addin`, `bridge_stopping`, `bridge_exit_reason` с `GracefulShutdown` и `bridge_process_exited` реально сохранились в журнале — проверено). Для ветки `ConnectionTimeout` сценарий разделён на `B4a` (штатный EOF по stdin, код `0`) и `B4b` (открытый `RedirectStandardInput=true`, таймаут несуществующего T2 pipe, код `2`).
  4. В AddIn проверка формата строк в родительском процессе сравнивала `pid=` с PID родителя вместо PID дочернего процесса-писателя.
  5. В H9/A5 быстрый writer успевал слить очередь до возврата из `Main` (`PENDING_AT_EXIT=0`), поэтому сценарий доработан удержанием mutex потоком-держателем на 600 мс с автоосвобождением: на момент выхода из `Main` очередь гарантированно непуста, а хук `ProcessExit` (`1500` мс лимит) после освобождения mutex успевает сбросить все события.
- Код логгеров в этих ситуациях не менялся. После исправлений только тестовых harness в `%TEMP%` выполнен полный повторный прогон обоих наборов с новыми изолированными каталогами.

Результаты финальных прогонов узконаправленных тестов (`TEST VERIFIED`):

| Набор | Команда и окружение (кратко) | Результат stdout | ExitCode | Метка |
| --- | --- | --- | --- | --- |
| Host + Bridge narrow | `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-Work\Harness\HostBridgeTests\bin\Release\net10.0\HostBridgeLoggerTests.exe` с изолированным окружением выше | `HARNESS_SUMMARY: Passed=29 Failed=0 Total=29` | `0` | `TEST VERIFIED` |
| AddIn narrow | `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-Work\Harness\AddInLoggerTests\bin\Release\net48\AddInLoggerTests.exe` с изолированным окружением выше и `P861_ADDIN_DLL` | `ADDIN_HARNESS_SUMMARY: Passed=10 Failed=0 Total=10` | `0` | `TEST VERIFIED` |

Полные логи финальных прогонов: `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-Work\run-hb-tests-2.log` и `run-ai-tests-2.log`.

Детальное соответствие обязательным сценариям §6:

| Компонент / № | Сценарий §6 | Фактический результат (измерено) | Статус |
| --- | --- | --- | --- |
| Host 1 | Успешная запись и Flush | `FlushDiagnostics` вернул `Success`; `WrittenCount=20`, `WriteFailedCount=0`, `DroppedCount=0`, `MutexFailureCount=0`; 20 строк с 5 полями через табуляцию и UTC ISO `O` (`...Z`), санитизация `\t\r\n` проверена | `TEST VERIFIED` |
| Host 2 | Ошибка файловой записи | Целевой «каталог» занят обычным файлом -> реальный `IOException` на `CreateDirectory`: `Flush` вернул `WriteError` (не `Success`), `WrittenCount=0`, `WriteFailedCount=7`, повторный чистый `Flush` вернул `Success` | `TEST VERIFIED` |
| Host 3 | Flush timeout | При удержании mutex внешним потоком `FlushDiagnostics(200)` вернул `Timeout` за `214` мс (ограниченное время); после освобождения mutex `FlushDiagnostics(8000)` вернул `Success` и все 5 событий записаны | `TEST VERIFIED` |
| Host 4 | Mutex timeout | Держатель mutex удерживал дольше `1500` мс -> `FlushDiagnostics(8000)` вернул `MutexUnavailable`, `MutexFailureCount=10`, `WrittenCount=0`, файл лога не создан | `TEST VERIFIED` |
| Host 5 | Ошибка создания mutex | Поле `_writeMutex` установлено в `null` до первого события -> `Flush` вернул `MutexUnavailable`, `MutexFailureCount=12`, `WrittenCount=0`, файл не создан | `TEST VERIFIED` |
| Host 6 | AbandonedMutexException | Процесс `abandoner` захватил mutex (handle сохранялся живым `keeper` в тестовом процессе) и завершился без `ReleaseMutex` -> у писателя `AbandonedCount=1`, `Flush` вернул `Success`, все 15 строк записаны | `TEST VERIFIED` |
| Host 7 | Несколько Host writer-процессов | 4 одновременных процесса писали по 120 строк в один общий изолированный файл -> 4 `ExitCode=0`, `Flush` = `Success`; в файле ровно 480 строк, 480 уникальных ключей `(tag, seq)`, 0 битых строк | `TEST VERIFIED` |
| Host 8 | Отсутствие записи при отсутствии владения mutex | На существующем файле (`1200` байт) при удержании mutex записаны попытки 30 событий: `MutexFailureCount=30`, `WrittenCount` остался `10`, длина файла и его SHA-256 побайтово не изменились | `TEST VERIFIED` |
| Host 9 | Shutdown с непустой очередью | Процесс поставил 3500 событий при удержании mutex (на момент выхода из `Main` `PendingCount=3499`) и вышел без явного `Flush`: сработал хук `ProcessExit` bounded drain, процесс завершился за `646` мс с `ExitCode=0`, в файле все `3500` строк | `TEST VERIFIED` |
| Host 10 | Корректный учёт потерянных событий | Вызовов записи `15000` при переполнении очереди: `Enqueued=4097`, `Dropped=10903` (`4097+10903=15000`), ёмкость очереди не превышена (`<=4096`), `Flush` во время блокировки вернул `Timeout` (не `Success`), после освобождения mutex очередь слита (`PendingCount=0`), `Written=4097` и строк в файле ровно `4097` | `TEST VERIFIED` |
| Bridge 1 | Асинхронная постановка события | 500 вызовов `BridgeDiagnostics.Write` при заблокированном mutex записи выполнились за `12` мс суммарно (без файлового I/O и без ожидания mutex); после освобождения `FlushPending` вернул `true`, 500 валидных строк | `TEST VERIFIED` |
| Bridge 2 | Очередь заполнена | `8000` вызовов при удержании mutex за `31` мс: `Enqueued=2049` (2048 очередь + 1 активная пачка), `Dropped=5951`, инвариант учёта и содержимое файла совпали | `TEST VERIFIED` |
| Bridge 3 | Ошибка writer | Блокирующий файл в пути каталога -> `FlushPending` вернул `false`, `WriteFailedCount=50`, `WrittenCount=0`; после смены пути на валидный каталог writer жив и записал следующие 20 событий (`FlushPending` вернул `true`) | `TEST VERIFIED` |
| Bridge 4 | Штатное завершение с pending events | Реальный процесс `SolidPilot.Pil.Bridge.exe` (stdin EOF) завершился с кодом `0` и записал все 5 ожидаемых событий жизненного цикла. Реальный процесс с несуществующими тестовыми pipe-именами и открытым stdin завершился по таймауту подключения за `10185` мс с кодом `2` и `reason=ConnectionTimeout`, и в файле присутствуют `bridge_process_started`, `bridge_connecting_addin`, `bridge_exit_reason` с `lostLeg=AddIn`, `eventKind=StartupFailed`, `reasonCode=TimeoutException` и `bridge_process_exited` с `status=2`, `exitCode=2` | `TEST VERIFIED` |
| Bridge 5 | Bounded shutdown без зависания | Вызов `FlushPending(250)` при занятом mutex вернул `false` за `256` мс (меньше лимита `1500` мс), без зависания. Реальный процесс Bridge с невалидным аргументом CLI (`--invalid-p861-arg`) вернул `ExitCode=2` за `41` мс и записал `bridge_process_exited` с `status=2` и `reason=ConfigurationFailure` | `TEST VERIFIED` |
| AddIn 1 | Асинхронная постановка события | 500 вызовов `WriteRaw` при занятом mutex выполнены за `3` мс; после освобождения mutex `FlushPending` вернул `true`, в файле ровно 500 строк формата `component=AddIn; pid=<PID пишущего процесса>` с UTC временем | `TEST VERIFIED` |
| AddIn 2 | Отсутствие файлового I/O на STA в критическом пути | Выделенный поток с `SetApartmentState(STA)` подтвердил `Thread.CurrentThread.GetApartmentState() == STA`; при заблокированном файловом mutex (2 с) 3000 вызовов `WriteRaw` на STA заняли суммарно `13` мс, макс. время одного вызова ~`1` мс, а вызов bounded `Flush(200)` на STA вернулся за `213` мс без файлового I/O | `TEST VERIFIED` |
| AddIn 3 | Очередь заполнена | `8000` вызовов `WriteRaw` при удержании mutex: `Enqueued=2112`, `Dropped=5888` (сумма `8000`), переполнение не блокирует (`30` мс), `Flush` при потерях вернул `false`, после drain счётчики и строки файла сошлись | `TEST VERIFIED` |
| AddIn 4 | Ошибка writer | При блокирующем файле вместо каталога `FlushPending` вернул `false`, `WriteFailedCount=40`, `WrittenCount=0`, процесс не упал; после смены каталога записаны 25 новых событий (`FlushPending` вернул `true`) | `TEST VERIFIED` |
| AddIn 5 | Штатное завершение с pending events | Дочерний процесс `net48` поставил 1500 строк при удержании mutex (`PendingCount=1436` на выходе из `Main`) и вышел без явного `Flush` -> `ProcessExit` drain сбросил очередь: все 1500 строк в `addin-diagnostics.log` за время `654` мс, `ExitCode=0`. Отдельно вызов drain в конце `AddInPipeServer.Stop` в самом исходнике присутствует (`SOURCE VERIFIED`), но не исполнялся внутри живого SOLIDWORKS (см. раздел 9) | `TEST VERIFIED` (для `ProcessExit` drain и `FlushPending`); живой вызов `Stop` — `NOT VERIFIED` |
| AddIn 6 | Bounded shutdown без зависания | `Flush(250)` при занятом mutex вернул `false` за `258` мс (не блокирует длительно), bounded `Flush` на STA потоке в A2 также ограничен по времени | `TEST VERIFIED` |

Дополнительные проверки общих требований (`TEST VERIFIED`):

| Проверка | Результат |
| --- | --- |
| Формат событий (5 полей через `\t`) и UTC timestamps | В изолированных журналах всех сценариев и в полном `Pil.G1` доля строк с числом полей не 5 равна `0` (`non5=0`), строк с не-UTC/`...Z` временем `0` (`nonUtcTs=0`); время ставится в момент вызова `Write` |
| Имена и семантика событий P-8.6 | В полном `Pil.G1` сохранены все 7 событий Host (`pil_authentication_started=94`, `pil_authenticated=76`, `pil_authentication_failed=33`, `pil_ready_entered=61`, `pil_registration_result_sent=61`, `pil_ready_lost=60`, `pil_session_lost_unready=15` — те же количества, что и в P-8.6), `pil_ready_entered` не объединён с `pil_registration_result_sent` |
| Семантика переходов Host в `Pil.G1` | На 109 сессий с `pil_*`: `0` сессий с одновременными `pil_authenticated` и `pil_authentication_failed`, `0` `pil_ready_lost` без `pil_ready_entered` |
| Поля Bridge `LostLeg`, `EventKind`, `ReasonCode` и exit code | Сохранены в `bridge_exit_reason` (проверены и в `Pil.G1` — 20 строк `bridge_exit_reason` на 20 `bridge_process_exited`, и в прогоне `ConnectionTimeout` реального процесса) |
| Политика ограничения размера 2 MiB | В коде всех трёх логгеров сохранена проверка `if (fs.Length > MaxLogBytes) { fs.SetLength(0); Seek(0, Begin); }` (`MaxLogBytes = 2 MiB`, `SOURCE VERIFIED`) и проверена исполнением: при предварительно созданном файле `2 101 248` байт логгер обнулил его и записал новые строки — Host `size=1880` (15 строк, код `0`), Bridge `size=153` (1 строка, код `2`), AddIn `size=60890` (500 строк, код `0`) (`TEST VERIFIED`) |
| Санитизация и отсутствие секретов в журналах | В тестовых логах `0` маркеров `AdapterSecret`, `PairingGrant=`, `PromptToken`, `ServerProof`, `ClientProof`, `ApiKey` и `0` совпадений `secretFieldHits` в изолированном прогоне `Pil.G1`; секретные значения нигде не писались и не читались |
| Межпроцессная целостность Bridge и Host в `Pil.G1` | Изолированный `host-diagnostics.log` — `470` строк от `10` разных PID писателей (как в P-8.6), `bridge-diagnostics.log` — `170` строк от `22` разных PID писателей (как в P-8.6): при переводе Bridge на открытие/закрытие файла пачками под mutex ни одна строка ни одного процесса Bridge не потерялась и не перезаписалась |

### 6.3. Регрессионный прогон `Pil.G1`

`TEST VERIFIED` `Pil.G1` запускался только после проверки runner-а, его safety-guard и полной изоляции (доказательства — в разделе 7). Тестовые файлы и runner `Pil.G1` в P-8.6.1 не редактировались (`git diff` пуст).

| Проверка | Точная команда / окружение | Результат | ExitCode | Метка |
| --- | --- | --- | --- | --- |
| Проверка safety-guard runner-а при отсутствии изоляции журналов | `Pil.G1.Contracts.Tests.exe --group-prefix NoSuchGroup_` с `SOLIDPILOT_TEST_ISOLATION=1` и **удалённой** `SOLIDPILOT_DIAGNOSTICS_DIR` (`SOLIDPILOT_DB_PATH` задан во временный путь `%TEMP%`) | stderr содержит `[P8.6 GUARD FAIL]`, stdout не содержит `SUMMARY:` — runner остановился до старта любой группы | `2` | `TEST VERIFIED` |
| Полный набор `Pil.G1` (все 33 группы) | Запуск `C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\tests\Pil.G1.Contracts.Tests\bin\Release\net10.0\Pil.G1.Contracts.Tests.exe` с env до старта: `SOLIDPILOT_DIAGNOSTICS_DIR=C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-PilG1-61daf565d9d54b66a5a9c33872b32458`, `SOLIDPILOT_TEST_ISOLATION=1`, `SOLIDPILOT_DB_PATH=C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-PilG1-61daf565d9d54b66a5a9c33872b32458\isolated-db\pre-runner.db` (длительность `33.58` с) | 33 группы `Failed = 0` (включая группу 24: `Passed = 85, Failed = 0`); итог `SUMMARY: Passed = 3363, Failed = 0, Total = 3363` | `0` | `TEST VERIFIED` |
| Стабильность группы 24, повтор 1 | Тот же exe с `--group-prefix 24.` и отдельным изолированным каталогом в `%TEMP%` | Строка группы `Passed = 85, Failed = 0`, итог `SUMMARY: Passed = 90, Failed = 0, Total = 90` | `0` | `TEST VERIFIED` |
| Стабильность группы 24, повтор 2 | Аналогично, отдельный новый каталог в `%TEMP%` | `SUMMARY: Passed = 90, Failed = 0, Total = 90` | `0` | `TEST VERIFIED` |
| Стабильность группы 24, повтор 3 | Аналогично, отдельный новый каталог в `%TEMP%` | `SUMMARY: Passed = 90, Failed = 0, Total = 90` | `0` | `TEST VERIFIED` |

Пояснение к расхождению строки группы (`85`) и `SUMMARY` (`90`) в прогонах `--group-prefix 24.` (`SOURCE VERIFIED` по коду runner-а): успешный `Check` (`Program.cs:207–213`) только увеличивает общий `_passedCount` и ничего не печатает, а строка `Group result` печатает разницу `_passedCount - beforeP` на момент синхронного выхода из `groupBody()`. После этого `Main` выполняет оставшиеся вызовы вне фильтрованных `RunGroup` (в том числе финальный `RunTest` на строках `154–170`) и приводит итоговый `_passedCount` к значению в `SUMMARY`. Важно, что `Failed = 0` и в строке группы, и в итоговом `SUMMARY`, а `ExitCode = 0`. В полном прогоне без фильтра итог ровно `3363/3363` — столько же, сколько в P-8.6.

Полные выводы прогонов сохранены вне репозитория: `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-Work\pilg1-full.log` и `pilg1-g24-repeat-1..3.log`. После всех прогонов `LEFTOVER_PROCS_AFTER=0` (ни одного оставшегося процесса Host, Bridge или тестового runner-а).

---

## 7. Доказательства изоляции БД и журналов без доступа к запрещённым путям

`SOURCE VERIFIED` и `TEST VERIFIED` Ни ассистент, ни его скрипты, ни тестовый runner, ни тестовые harness-ы не обращались к production DB `%LOCALAPPDATA%\SolidPilot\solidpilot.db` и изолированной БД P-8 `%LOCALAPPDATA%\SolidPilot-P8-Isolated\solidpilot.db` — **даже для проверки их существования или метаданных**. Проверки изоляции выполнялись только по коду, env-переменным и путям внутри `%TEMP%`:

1. **Запрет `SOLIDPILOT_DB_PATH` по умолчанию:** во всех командах запуска тестов (узконаправленных harness, их дочерних процессов и `Pil.G1`) переменная `SOLIDPILOT_DB_PATH` задавалась **до старта процесса** и указывала только на абсолютный путь внутри `Path.GetTempPath()`.
2. **Проверка `Pil.G1` runner и его safety-guard до запуска (§6):**
   - Стартовый guard в `Program.cs` тестового runner-а (строки `63–115`) проверяет, что внешний `SOLIDPILOT_DIAGNOSTICS_DIR` задан, является абсолютным каноническим путём внутри `Path.GetTempPath()` и не начинается с `%LOCALAPPDATA%\SolidPilot` (только сравнение строк путей, без файловых операций на пользовательском пути). При нарушении runner возвращает `2` **до вызова первой `RunGroup`**.
   - Далее runner сам ставит `SOLIDPILOT_DB_PATH = <resolvedDiagDir>\isolated-db\guard.db` и `SOLIDPILOT_TEST_ISOLATION = "1"` и проверяет `DiagnosticLogger.CurrentLogPath` на принадлежность `resolvedDiagDir` (иначе `ExitCode = 2` до групп).
   - Строки вывода изолированного прогона `TEST VERIFIED`:
     - `[P8.6 ISOLATION OK] SOLIDPILOT_DIAGNOSTICS_DIR=C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-PilG1-61daf565d9d54b66a5a9c33872b32458`
     - `[P8.6 ISOLATION OK] Host DiagnosticLogger.CurrentLogPath=...SolidPilot-P861-PilG1-61daf565d9d54b66a5a9c33872b32458\host-diagnostics.log`
     - `[P8.6 ISOLATION OK] Bridge and AddIn use the same SOLIDPILOT_DIAGNOSTICS_DIR; SOLIDPILOT_TEST_ISOLATION=1`
     - `[P8.6 ISOLATION OK] SOLIDPILOT_DB_PATH (guard)=...SolidPilot-P861-PilG1-61daf565d9d54b66a5a9c33872b32458\isolated-db\guard.db`
   - Финальный guard-тест runner-а после всех групп тоже прошёл (входит в итог `3363` зелёных) — env и пути журналов/БД оставались внутри изолированного каталога на протяжении всего прогона.
3. **Проверка исходников тестов на запрещённые обращения (read-only Grep по каталогу `Pil.G1.Contracts.Tests`):**
   - Поиск по шаблону `solidpilot\.db|SolidPilot-P8-Isolated|CredRead|CredWrite|CredDelete|CredEnumerate|Registry\.LocalMachine|RegAsm` дал **`0` совпадений** во всех файлах `Pil.G1` (`SOURCE VERIFIED`).
   - Все 3 вхождения `Environment.SpecialFolder.LocalApplicationData` в `Pil.G1` (`Program.cs:66`, `Program.cs:2215`, `P4BridgeLifecycleTests.cs:43`) проверены чтением: они используются исключительно для конструирования строки пути и сравнения её строковыми методами `StartsWith` с `Path.GetTempPath()`, чтобы **запретить** создание тестовых папок/логов внутри пользовательского каталога SolidPilot. Файловых операций (открытия, `FileInfo`, `File.Exists`) на этом пути нет.
   - Секреты тестов Pairing хранятся в fake-бэкендах (`Pil.G1` не вызывает Win32 Credential Manager — `0` вызовов `Cred*` в исходниках тестов).
4. **Изоляция самих логгеров (`SOLIDPILOT_DIAGNOSTICS_DIR` и `SOLIDPILOT_TEST_ISOLATION=1`):**
   - Проверено `TEST VERIFIED` для Host, Bridge и AddIn: при `SOLIDPILOT_TEST_ISOLATION=1` и отсутствующем (а также пробельном `"   "`) `SOLIDPILOT_DIAGNOSTICS_DIR` все три `ResolveLogDirectory()` возвращают `null` (Host `CurrentLogPath` — `null`, AddIn `CurrentLogPath` — `null`), `Write`/`WriteRaw` выполняют no-op и **не увеличивают** `EnqueuedCount` (события вообще не попадают в очередь и не пишутся никуда).
   - Прямая проверка ветки `dir == null` при обработке пачки Host: приватный метод `WriteBatchToFile` при изолированном `dir == null` вернул `BatchWriteOutcome.DirectoryUnavailable`, и счётчик `WrittenCount` не изменился (`writtenDelta=0`, `TEST VERIFIED`).
   - Проверено, что Bridge (и через `Pil.G1`, и в реальных его процессах в узконаправленных тестах) и AddIn пишут в `bridge-diagnostics.log` / `addin-diagnostics.log` строго внутри заданного `SOLIDPILOT_DIAGNOSTICS_DIR`: файлы `bridge-diagnostics.log` и `addin-diagnostics.log` в тестах появлялись только в каталогах `%TEMP%\SolidPilot-P861-*`, а файла `addin-diagnostics.log` в `Pil.G1` нет (так как `Pil.G1` не загружает сборку AddIn).
5. **Защита пользовательского журнала:** на всех этапах запуска тестов выполнялся только контроль чтением SHA-256/размера (разрешено §5.5) — ни разу запись, очистка, переименование или ротация пользовательского файла.

---

## 8. Сравнение SHA-256 и размера пользовательского журнала до и после тестов

`TEST VERIFIED` Чтение файла `%LOCALAPPDATA%\SolidPilot\logs\host-diagnostics.log` выполнялось исключительно для проверки неизменности (разрешено §5.5).

| Контрольная точка | SHA-256 | Размер (байт) | Число файлов в `%LOCALAPPDATA%\SolidPilot\logs` | Совпадение с эталоном §5.5 |
| --- | --- | --- | --- | --- |
| Эталон из P-8.6 (задание §5.5) | `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4` | `380592` | — | Эталон |
| До начала работ (при read-only рекогносцировке) | `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4` | `380592` | `1` (`host-diagnostics.log`) | Да (`MATCH=True`) |
| Перед первым прогоном узконаправленных тестов | `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4` | `380592` | `1` | Да |
| Между Host/Bridge и AddIn узконаправленными прогонами | `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4` | `380592` | `1` | Да |
| Сразу после обоих узконаправленных наборов | `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4` | `380592` | `1` | Да |
| Перед полным прогоном `Pil.G1` | `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4` | `380592` | `1` | Да |
| После полного `Pil.G1` и повторов группы 24 (`USER_LOG_OK=True`) | `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4` | `380592` | `1` | Да |
| После дополнительных проверок ротации 2 MiB (`FINAL_USER_LOG_OK=True`) | `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4` | `380592` | `1` | Да |

Вывод: пользовательский журнал побайтово не изменён ни на один байт, в пользовательском каталоге логов не создано ни одного нового файла (`bridge-diagnostics.log` и `addin-diagnostics.log` там не появлялись).

---

## 9. Перечень непроверенных сценариев (`NOT VERIFIED`)

Все обязательные сценарии §6 для Host, Bridge и AddIn проверены исполнением и имеют статус `TEST VERIFIED`. Ниже перечислены сценарии/условия, которые остаются `NOT VERIFIED` (не исполнялись по прямым запретам постановки или за пределами разрешённого контура). Никакие из них не заменены предположением об успехе:

| № | Непроверенный сценарий / область | Почему не проверялся | Что при этом уже подтверждено |
| --- | --- | --- | --- |
| 1 | Исполнение вызова `AddInDiagnostics.FlushPending(1500)` внутри реального `AddInPipeServer.Stop(TimeSpan)` при остановке AddIn в живом `SLDWORKS.exe` | Запрещены запуск/загрузка живой AddIn, COM, live pipe и обновление установленной AddIn (§7); процесс SOLIDWORKS пользователя не трогался | `SOURCE VERIFIED` наличие и корректное место вызова в `Stop` (после остановки цикла соединений); `TEST VERIFIED` сама функция `FlushPending` (включая на STA потоке и в bounded-режиме) и сброс непустой очереди AddIn при штатном завершении процесса через `ProcessExit` (`A5`) |
| 2 | Исполнение событий жизненного цикла `addin_*` (`WriteConnectionEvent`, `WriteConnectionFinished` при реальном handshake, ServerProof, Source State Sync, Ready, Suspended) в живой AddIn | Те же запреты §7 и §4 (не менять условия регистрации AddIn `Ready` и D.1.6); это повторяет известное ограничение P-8.6, не относящееся к F-01–F-03 | Семантика этих методов не менялась — изменено только внутреннее тело `WriteRaw` (`SOURCE VERIFIED`), а `WriteRaw` исполнен и проверен `TEST VERIFIED` (`A1`–`A7`) на реальной сборке AddIn в `net48` процессе |
| 3 | Запись журнала при физическом переполнении диска (системная ошибка `ERROR_DISK_FULL` на `fs.Write` / `fs.Flush`) | Не создавалась искусственная нехватка места на диске пользователя | `SOURCE VERIFIED` перехват любых исключений блока `Directory.CreateDirectory` + `FileStream` (`Write`/`Flush`/`Dispose`) общим `catch` с возвратом `WriteError` и без изменения `_writtenCount`; `TEST VERIFIED` общий путь ошибки записи при реальном отказе ФС на открытии/создании каталога (`H2`, `B3`, `A4`) |
| 4 | Запись при внешней файловой блокировке (`FileShare.None`) целевого файла журнала сторонним процессом | Специальный сценарий удержания дескриптора файла не моделировался (именованный mutex защищает от процессов логгера, но не снимает внешний OS lock файла) | `SOURCE VERIFIED` открытие файла находится внутри общего `try/catch` файлового блока — `IOException` при захвате файла третьей стороной попадёт в `WriteError` и учтётся в `WriteFailedCount` без падения Host/Bridge/AddIn |
| 5 | Ветки завершения реального процесса Bridge с другими причинами, не встретившимися в наборе: `StartupFailure` с иным типом исключения (не `TimeoutException` — например отказ доступа к pipe), `AddInWriteFailed`, `TransportError`, `HostPipeError`/`AddInPipeError` | Проверены реальные офлайн-сценарии запуска Bridge без живой интеграции и существующий набор `Pil.G1` — в них Bridge завершался с `ConnectionTimeout` (новый, проверен `TEST VERIFIED`), `ConfigurationFailure` (новый, `TEST VERIFIED`), `GracefulShutdown` (`TEST VERIFIED`), а в `Pil.G1` — 20 `bridge_exit_reason` с причинами `Pil.G1` | `SOURCE VERIFIED` ветки `BridgeRelay.cs` не менялись по логике классификации в P-8.6.1; для нового async writer проверено, что все эти пути пишут через общий `RecordExitSummaryOnce` и выходят через `finally` с `FlushPending(1500)` (`Program.cs`) |
| 6 | Живой контур Authentication/Ready (P-9), 120 секунд пассивного наблюдения, реальный Pairing, CAD-команды / `Ping` / SOLIDWORKS API | Прямо запрещены постановкой P-8.6.1 (§7 и §10) | Не применимо — выполняются на отдельных последующих этапах после отдельного согласования и отдельного разрешённого обновления пакета/AddIn |
| 7 | Поведение логгеров при жёстком принудительном завершении процесса (`Kill` / `TerminateProcess`) с несброшенной очередью | Штатный drain невозможен при внезапной гибели процесса; в `Pil.G1` тесты краша убивают дочерние Host/Bridge, как и в P-8.6 | `SOURCE VERIFIED` это неизбежная граница любой асинхронной очереди (события, ещё находящиеся только в памяти убитого процесса, не могут быть записаны самим процессом); потеря при этом не приводит к записи повреждённых/склеенных строк у остальных процессов — подтверждено в `Pil.G1` (`non5=0`, все 470 строк Host и 170 строк Bridge от 10 и 22 PID целы) |

---

## 10. Проверка отсутствия изменений в запрещённых областях

`SOURCE VERIFIED` Проверено локальными Git-командами (`status`, `diff`, `rev-parse`, `branch`) без обращения к remote:

| Область | Проверка | Фактический результат | Статус |
| --- | --- | --- | --- |
| D.1.6, `PilBridgeSession.cs`, `Program.cs` Host, логика Pairing, T1/T2, whitelist Bridge, permissions/audit | `git diff --quiet -- src/SolidPilot.ApplicationHost/Integration/PilBridgeSession.cs src/SolidPilot.ApplicationHost/Program.cs` и `BridgeRelay.cs` (дифф только в классе `BridgeDiagnostics` — проверено чтением внесённой правки) | `PilBridgeSession.cs` и `Program.cs` Host — diff пуст; в `BridgeRelay.cs` транспортный код `RunAsync`/`TeardownAsync`/`RecordExitSummaryOnce` не менялся | `SOURCE VERIFIED` |
| Публичные `Contracts`, `Core`, `UI`, IPC envelope/MessageTypes, `AdapterId`/`AdapterInstanceId`, CLSID/ProgID | `git diff --quiet -- SolidPilot.sln src/SolidPilot.Contracts src/SolidPilot.Core src/SolidPilot.UI` | Результат пустой (`FORBIDDEN_AREAS_DIFF_EMPTY=True` вместе с остальными проверяемыми файлами) | `SOURCE VERIFIED` |
| Структура решения/проектов, `.sln` и все `.csproj`, NuGet-зависимости | `git diff --quiet -- '*.csproj' '*.sln'` | `ALL_SLN_CSPROJ_DIFF_EMPTY=True`, новых проектов не добавлено | `SOURCE VERIFIED` |
| Тесты и runner `Pil.G1` | `git diff --quiet -- integrations/solidworks/tests/Pil.G1.Contracts.Tests` | Diff пуст — safety-guard и все группы тестов неизменны | `SOURCE VERIFIED` |
| Установленная AddIn (`C:\Program Files\SolidPilot\Integration\`) | Только чтение SHA-256 двух DLL для контроля неизменности (никакого копирования, записи, `RegAsm`, реестра) | `SolidPilot.Pil.SolidWorksAddIn.dll` SHA-256 = `ae7e2f6e87364e057ab5cc80efef680986b3bfaa98310a1590a1c0344a88c710` (`INSTALLED_ADDIN_DLL_UNCHANGED=True`); `SolidPilot.Contracts.dll` SHA-256 = `b9e67c45faa17d553bd3542724f980be9b40e3ff5be75dc311345b66a77560f6` (`INSTALLED_CONTRACTS_DLL_UNCHANGED=True`) | `TEST VERIFIED` (неизменность файлов) |
| Deployment package (`artifacts\package\SolidPilot`) | Проверка всех строк собственного манифеста `bridge-publish-manifest.sha256` и SHA-256 `SolidPilot.ApplicationHost.exe` (только чтение файлов пакета) | `PACKAGE_MANIFEST_OK=7/7` и `PKG_HOST_EXE_UNCHANGED=True` (SHA-256 = `5c06cc9e31ffadb7661eed8fa1cc48e842b1856d87c43d919652dd29b723cffb`). Сборка Bridge делалась только в локальный `integrations\solidworks\bridge\bin\Release\net10.0\publish`, не в пакет | `TEST VERIFIED` (неизменность файлов) |
| Production DB и P-8 DB | Все тестовые пути БД и журналов задавались внутри `%TEMP%`; исходники `Pil.G1` проверены Grep (0 ссылок на `solidpilot.db` и `SolidPilot-P8-Isolated`) | Любой доступ (включая метаданные) к этим БД отсутствовал; проверка их хэшей/метаданных не производилась вообще | `SOURCE VERIFIED` (изоляция путей и кода) |
| Credential Manager | `Pil.G1` использует только fake-бэкенды (0 вызовов `Cred*` в коде тестов); узконаправленные тесты логгеров не вызывают CM вообще; команды ассистента не обращались к CM | CM не читался, не перечислялся, не записывался и не удалялся | `SOURCE VERIFIED` |
| Реестр Windows, COM, SOLIDWORKS, живые pipe интеграции | Ассистент не читал и не менял реестр, не вызывал COM, не запускал/не останавливал SOLIDWORKS, не подключался к живым pipe `SolidPilot.Pil.SwAddIn.v1` / `SolidPilot.ApplicationHost.bridge.v1`. Реальный Bridge в офлайн-тесте запускался только с гарантированно несуществующими тестовыми именами pipe вида `SolidPilot.P861.NonExistent.T1.<guidN>` и `T2.<guidN>` (не пересекаются с боевыми pipe) | Процесс `SLDWORKS.exe` пользователя оставался 1 живым с исходным `PID = 46428` (не перезапускался, `SLDWORKS_RUNNING=1 PID=46428`). Оставшихся тестовых процессов после всех прогонов — `0` | `TEST VERIFIED` |
| Пользовательские журналы | Контроль SHA-256 и размера (раздел 8) и числа файлов в каталоге | Неизменны, 0 новых файлов в пользовательском каталоге логов | `TEST VERIFIED` |
| Git коммиты, staged изменения, remote/GitHub | `git rev-parse HEAD`, `git branch --show-current`, `git diff --cached --stat` | `HEAD` = `b1369101096f4680d5ee6880d13310fb8f8cc8ab` (неизменен с исходного), ветка `main`, `git diff --cached --stat` пуст, коммитов/push/remote операций не выполнялось | `SOURCE VERIFIED` |
| Секреты в отчёте и логах | Проверка отсутствия значений/хэшей секретов | В отчёт не включались значения секретов, токенов, `PairingGrant` или их хэши (указанные SHA-256 файлов журналов и DLL — контрольные суммы файлов, не секретов). В журналах `secretFieldHits = 0` | `SOURCE VERIFIED` / `TEST VERIFIED` |

Полный `git status --short --untracked-files=all` до записи этого отчёта содержал ровно 4 строки:
- ` M integrations/solidworks/addin/AddInPipeServer.cs`
- ` M integrations/solidworks/bridge/BridgeRelay.cs`
- ` M integrations/solidworks/bridge/Program.cs`
- ` M src/SolidPilot.ApplicationHost/Diagnostics/DiagnosticLogger.cs`

После создания этого локального отчёта в `git status` дополнительно присутствует только один untracked файл отчёта (`?? Report_P-8.6.1 — Diagnostic Logging Reliability Hardening.md`). Все внешние тестовые harness-ы, логи сборок, выводы тестов и временные изолированные журналы находятся вне репозитория — в `%TEMP%` (`C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P861-*`) и не удалялись пользователем/автоматически (оставлены как вещественные следы проверки; пользователь может удалить их сам).

---

## 11. Финальный статус и оставшиеся ограничения

### 11.1. Проверка по критериям приёмки §8

| № | Критерий приёмки §8 | Оценка | Основание |
| --- | --- | --- | --- |
| 1 | F-01 устранён: Bridge и AddIn не выполняют синхронную файловую запись в критических путях | Выполнен (`TEST VERIFIED` + `SOURCE VERIFIED`) | `Write`/`WriteRaw` только форматируют строку в памяти и ставят `byte[]` в bounded очередь (`Monitor.TryEnter` не более 5 мс); файловые операции — только в потоке `WriterLoop`. На STA потоке 3000 вызовов при занятом файловом mutex заняли `13` мс (A2) |
| 2 | F-02 устранён: Host Flush корректно отражает фактический результат записи, ошибки и timeout | Выполнен (`TEST VERIFIED`) | `WrittenCount` увеличивается только при успешной записи (`H1`), а при ошибках — `WriteFailedCount`/`MutexFailureCount` (`H2`, `H4`, `H5`); `Flush` различает `Success`/`WriteError`/`Timeout`/`DirectoryUnavailable`/`WriterUnavailable`/`MutexUnavailable`/`EventsDropped` (`H1`–`H5`, `H10`) |
| 3 | F-03 устранён: Host никогда не пишет общий журнал без владения mutex | Выполнен (`TEST VERIFIED`) | При `null` mutex, таймауте `WaitOne` и удержании mutex файл вообще не открывается — при уже существующем файле его SHA-256 и длина побайтово не изменились (`H8`); `AbandonedMutexException` корректно передаёт владение (`H6`); 4 процесса пишут в общий файл без потерь и дублей (`H7`) |
| 4 | Все очереди имеют ограниченную ёмкость и предсказуемое поведение при переполнении | Выполнен (`TEST VERIFIED`) | Ёмкость `4096` (Host) и `2048` (Bridge/AddIn), единая политика DropNewest + bounded `TryEnter`; переполнение проверено исполнением для всех трёх (`H10`, `B2`, `A3`) с точным учётом `DroppedCount` |
| 5 | Shutdown не создаёт неограниченного ожидания | Выполнен (`TEST VERIFIED`) | Все drain ограничены фиксированным лимитом (`1500` мс), `WaitOne` mutex ограничен `1500` мс, `Wait` цикла Bridge ограничен исходными таймаутами; потоки writer — `IsBackground = true`. Проверены реальные процессы с непустой очередью и занятым mutex (`H9` — `646` мс, `A5` — `654` мс, реальный Bridge — `41` мс на `ConfigurationFailure` и `10.2` с на штатный `ConnectionTimeout` с исходным 10-с таймаутом connect) |
| 6 | Существующая семантика событий P-8.6 сохранена | Выполнен (`TEST VERIFIED` + `SOURCE VERIFIED`) | Точки вызова событий и их имена/формат не менялись; в полном `Pil.G1` количества всех 7 событий Host совпали с P-8.6, поля `LostLeg`/`EventKind`/`ReasonCode` и `exitCode` присутствуют, условия AddIn Ready не тронуты |
| 7 | Тесты прошли в изолированной среде | Выполнен (`TEST VERIFIED`) | Узконаправленные наборы: `29/29` (`ExitCode=0`) и `10/10` (`ExitCode=0`); `Pil.G1`: `3363/3363` (`ExitCode=0`) и 3/3 повторов группы 24; дополнительно ротация 2 MiB для 3 журналов |
| 8 | Production DB и P-8 DB не затронуты | Выполнен | Ни прямых, ни косвенных обращений (даже метаданных); все пути БД и логов — в `%TEMP%` (раздел 7) |
| 9 | Credential Manager не затронут | Выполнен | CM не вызывался; в коде `Pil.G1` 0 обращений `Cred*` (fake-бэкенды) |
| 10 | Пользовательский журнал не изменён | Выполнен (`TEST VERIFIED`) | SHA-256 `6a226452…b4ab4` и размер `380592` байт идентичны во всех контрольных точках до и после (раздел 8) |
| 11 | Нет изменений вне согласованной области | Выполнен (`SOURCE VERIFIED`) | Изменены ровно 4 `.cs` файла диагностики и точек drain; Contracts, `.sln`, `.csproj`, `PilBridgeSession.cs`, `Program.cs` Host и тесты неизменны |
| 12 | Нет Git commit/push и remote mutations | Выполнен (`SOURCE VERIFIED`) | `HEAD` не изменился (`b1369101…`), staged пуст, remote не запрашивался |

### 11.2. Итоговая формулировка и оставшиеся ограничения

Все 12 критериев приёмки §8 и все обязательные сценарии проверки §6 подтверждены исполнением и прошли. Тем не менее, в соответствии с требованием §8 не завышать статус при наличии связанных непроверенных живых условий, рекомендуемый кандидат-вердикт этапа (для окончательного решения пользователя) — **`PASS WITH LIMITATIONS`**.

Оставшиеся ограничения (не блокируют приёмку диагностического исправления в изолированном контуре, но важны для последующих живых шагов):
1. В живом процессе `SLDWORKS.exe` с новой AddIn не исполнялись (раздел 9): сам вызов drain в `AddInPipeServer.Stop` (при этом `FlushPending` и его ограничение по времени проверены на STA и обычном потоке) и события реального handshake AddIn с новой очередью (`addin_*` пишут через проверенный `WriteRaw`, но сквозной вызов в живой сессии AddIn `NOT VERIFIED`).
2. Некоторые редкие внешние условия ОС/оборудования (`ERROR_DISK_FULL` при записи блока, внешний `FileShare.None` лок на сам файл журнала сторонним процессом и специфические ветки ошибок моста Bridge вне проверенных в этой задаче) подтверждены только по коду защиты `try/catch` и счётчикам (`SOURCE VERIFIED`), без специального исполнения (`NOT VERIFIED`).
3. При внезапном принудительном убийстве процесса события, ещё находящиеся только в памяти очереди, физически не могут быть сброшены самим процессом — это фундаментальная граница асинхронного логирования (проверена только штатная остановка и сброс через `TerminateSession` / `Stop` / `ProcessExit` / `finally` в `Main`).
4. **Установленная AddIn и deployment package по-прежнему содержат старый код (P-8.6 или ранее, без исправлений P-8.6.1):** мы их не обновляли и не пересобирали. Для будущего живого этапа P-9 перед ним потребуются отдельное явное задание на пересборку пакета и (если нужны собственные события AddIn в журнале) отдельно согласованное синхронное обновление установленной AddIn с ручным закрытием/запуском SOLIDWORKS самим пользователем.

Постановление завершения задачи соблюдено: остановка после отчёта, пакет и установленная AddIn не обновлялись, P-9 не начинался, Git commit/push не выполнялись, публикация отчёта не производилась. Окончательное принятие P-8.6.1 остаётся за пользователем.
