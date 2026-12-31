# Report P-8.6.4.1 — Sync Lock Contention and Bounded Wait Correction

Дата выполнения: `2026-12-31`. Локальная рабочая копия: `C:\Users\v.belov\source_work\SwPilot\work`, ветка `main`.
Работа выполнялась исключительно локально — без GitHub/remote, без `git add`/`commit`/`push`.

Маркировка выводов:
- `SOURCE VERIFIED` — проверено чтением исходников или локального Git diff/show/status;
- `BUILD VERIFIED` — подтверждено реальной сборкой проекта и её `ExitCode` и сводкой MSBuild;
- `TEST VERIFIED` — подтверждено реальным исполнением теста с проверкой возвращённых значений, времени и счётчиков;
- `NOT VERIFIED` — не исполнялось (по запретам §8 постановки или вне разрешённой среды), не выдаётся за проверенное.

Исходная точка до изменений (`SOURCE VERIFIED`):
- ветка `main`, `HEAD = 07a30cfa78f0dc05823baf42e87018bbf3cfae20` (коммит `07a30cf P-8.6.4`);
- `git status --short --untracked-files=all` — пусто, `git diff --stat` и `git diff --cached --stat` — пусто (чистое рабочее дерево и индекс).

Краткий итог: **F-01 и F-02 (и аналогичный путь в `CloseFailedAttemptSafe`) устранены во всех трёх логгерах — ни один путь вызывающего потока `Write` не ожидает `Sync` через неограниченный `lock`. Семантика учёта попыток P-8.6.4, sticky historical failure и приоритет ошибок Host сохранены. Новые детерминированные тесты T1–T5 прошли в трёх независимых прогонах T6 (`5/5` на компонент в каждом прогоне), регрессия P-8.6.4 — `7/7` на компонент в трёх прогонах, полный `Pil.G1` — `3363/3363`, сборки — `0` ошибок / `0` предупреждений.**

---

## 1. Первопричина F-01 и F-02

`SOURCE VERIFIED` В P-8.6.4 (коммит `07a30cf`) механизм регистрации и закрытия попыток опирался на монитор `Sync` (`SortedSet<long> OpenAttempts`, счётчик `_lastRegisteredAttemptSeq`, метод `CompleteAttemptLocked`), и синхронизация доступа к ним была выполнена через обычный блокирующий `lock (Sync)`:

- **F-01 — `RegisterAttempt()`:** метод начинался с `lock (Sync) { ... }` без параметра таймаута. Поток `Write` при вызове `RegisterAttempt` ожидал освобождения монитора `Sync` неограниченное время (пока любой другой поток удерживает `Sync`). При возврате `attemptSeq` он уже считался зарегистрированной попыткой в границе последующих `Flush`. Защитная проверка `if (attemptSeq == 0)` в `Write` фактически была мёртвым кодом, потому что `lock (Sync)` не имел пути возврата `0` по таймауту.
- **F-02 — `CloseDropAttemptWithLock()`:** в `TryEnqueueRegistered` использовался ограниченный `Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds)`. При истечении этого таймаута метод вызывал `CloseDropAttemptWithLock(attemptSeq)`, который внутри снова исполнял обычный `lock (Sync)`. Таким образом установленный на `TryEnqueueRegistered` лимит времени отменялся: поток, не получивший lock за `5/10` мс, тут же уходил в неограниченное ожидание того же монитора `Sync`, уже имея зарегистрированную открытую попытку в `OpenAttempts`.

Дополнительно при предварительном анализе (§3 п.4) найден **третий такой же путь в вызывающем потоке `Write`** — `CloseFailedAttemptSafe(attemptSeq)`: вызывается из `finally` в `RunRegisteredAttempt` при любом исключении после регистрации попытки и тоже выполнял обычный `lock (Sync)` без ограничения времени. Если поток пришёл в `finally` на фоне занятого `Sync`, он снова ожидал бы `Sync` бесконечно. Исправлен одновременно тем же механизмом, поскольку входит в тот же путь `Write`.

---

## 2. Все найденные пути ожидания `Sync`

`SOURCE VERIFIED` Прослежены все вхождения `lock (Sync)`, `Monitor.TryEnter(Sync, …)`, `Monitor.Wait(Sync…)` в трёх файлах логгеров (проверено Grep по `Sync`, `RegisterAttempt`, `TryEnqueueRegistered`, `CloseDropAttemptWithLock`, `CloseFailedAttemptSafe`, `CompleteAttemptLocked`):

| Путь / метод | Где вызывается | Как получал `Sync` в P-8.6.4 | Изменение в P-8.6.4.1 |
| --- | --- | --- | --- |
| `RegisterAttempt()` | Вызывается из `Write` (Host, Bridge) и `WriteRaw` (AddIn) — поток вызывающего | `lock (Sync)` — неограниченно (F-01) | `Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds)` с `Monitor.Exit` в `finally` — bounded |
| `TryEnqueueRegistered()` | Вызывается из `RunRegisteredAttempt` после регистрации попытки | `Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds)` — уже bounded (`10`/`5` мс), `Exit` в `finally` | Механизм `TryEnter` сохранён без увеличения timeout |
| `CloseDropAttemptWithLock()` | Вызывается из `TryEnqueueRegistered` при `TryEnter` timeout (неполучение lock постановки) | `lock (Sync)` — неограниченно (F-02) | `Monitor.TryEnter` с тем же bounded timeout; при таймауте — отложенная регистрация исхода без ожидания `Sync` и без удаления попытки из `OpenAttempts` |
| `CloseFailedAttemptSafe()` | Вызывается из `finally` `RunRegisteredAttempt` при исключении в потоке `Write` | `lock (Sync)` — неограниченно (найдено дополнительно в §3) | `Monitor.TryEnter` с тем же bounded timeout; при таймауте — отложенная регистрация `Failure` без ожидания `Sync` и без удаления попытки из `OpenAttempts` |
| `CompleteAttemptLocked()` | Вызывается из `TryEnqueueRegistered` (DropNewest), из `WriterLoop` (закрытие пачки и отложенных закрытий) и внутри `Close*` после успешного `TryEnter` | Предполагает уже удерживаемый `lock(Sync)` (без собственного захвата) | Не изменён — все его вызовы выполняются строго при удерживаемом мониторе `Sync` (проверено ветками `lockTaken` / `lock` в `WriterLoop`) |
| Свойство `PendingCount` | Внешние читатели диагностики/тесты (не вызывается из пути `Write`) | `lock (Sync)` | Не относится к пути `Write` — не менялось |
| `FlushDiagnostics` / `FlushPending` | Внешние вызывающие потоки барьера `Flush` (не путь `Write`) | `lock (Sync)` на входе и `lock (Sync)` + `Monitor.Wait(Sync, ≤50 мс)` | Не менялось (в рамках постановки не требовалось — цель F-01/F-02 касается `Write` и его вызывающих потоков) |
| `WriterLoop` | Фоновый поток writer (`IsBackground = true`) | `lock (Sync)` + `Monitor.Wait(Sync)` при пустой очереди; `lock (Sync)` при закрытии пачки | Добавлена разборка отложенных закрытий `PendingAttemptCloses` и `Monitor.Wait(Sync, 100)` при пустой очереди (периодическое пробуждение ≤100 мс — вместо бесконечного сна) |

Вывод по путям `Write`: после правки во всех четырёх методах пути `Write` (`RegisterAttempt`, `TryEnqueueRegistered`, `CloseDropAttemptWithLock`, `CloseFailedAttemptSafe`) не осталось ни одного `lock (Sync)` — проверено Grep (`SOURCE VERIFIED`). Все захваты монитора выполняются только через `Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds)` с последующим `Monitor.Exit(Sync)` в `finally` (при `lockTaken == true`).

Безопасная точка линеаризации регистрации попытки и границы `Flush` (§3 п.6) сохранена прежней: выдача `attemptSeq` (`++_lastRegisteredAttemptSeq`) и `OpenAttempts.Add(attemptSeq)` происходят атомарно внутри одной секции монитора `Sync` (теперь захваченного через `TryEnter`); `Flush` фиксирует `attemptBoundary = _lastRegisteredAttemptSeq` под тем же монитором `Sync`. Поток, не получивший `Sync` в регистрации за timeout, возвращает `attemptSeq == 0` — линеаризация не состоялась, попытка не попала в `OpenAttempts` и не вошла ни в одну границу `Flush`.

---

## 3. Изменённый механизм регистрации и закрытия попыток

`SOURCE VERIFIED` Существующий механизм учёта попыток P-8.6.4 (`RegisterAttempt`, `_lastRegisteredAttemptSeq`, `OpenAttempts`, `CompleteAttemptLocked`, агрегированные минимумы исходов и граница `Flush` по `_lastRegisteredAttemptSeq`) **сохранён полностью**. Кольцо результатов P-8.6.2/6.3 **не возвращалось**.

### 3.1. Регистрация попытки (F-01)

`RegisterAttempt()` теперь:
1. Выполняет `Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds)` с `lockTaken` в `try/finally` (при `lockTaken` — `Monitor.Exit(Sync)`).
2. При получении `Sync` выполняет прежнюю атомарную линеаризацию: `long attemptSeq = ++_lastRegisteredAttemptSeq; OpenAttempts.Add(attemptSeq);` и — **ключевое дополнение, найденное тестированием** — вызывает `EnsureWriterStartedLocked()` прямо здесь, внутри захваченного монитора, чтобы гарантировать существование фонового потока writer-а для **любой** зарегистрированной попытки (даже если эта попытка позже не попадёт в очередь из-за занятого `Sync` и уйдёт в отложенные закрытия). Затем возвращает положительный `attemptSeq`.
3. Если `Monitor.TryEnter` вернул `false` (таймаут `Sync`) — возвращает `0` без каких-либо изменений `_lastRegisteredAttemptSeq` и `OpenAttempts` (и никакого резервного блокирующего `lock`).
4. Любое внутреннее исключение в секции захватывается `catch { return 0; }` (при `lockTaken` lock всё равно освобождается в `finally`).

В `Write` / `WriteRaw` ветка `attemptSeq == 0` (попытка не зарегистрирована):
- не меняет `OpenAttempts` и `_lastRegisteredAttemptSeq` — поэтому попытка не имеет номера и **не становится частью границы ни одного `Flush`** (`Flush` берёт границу по `_lastRegisteredAttemptSeq`);
- учитывает потерю попытки **безопасным способом и без ожидания `Sync`**: через атомарный `Interlocked.Increment(ref _droppedCount)` (а в Host дополнительно информационное поле `LastFailureKind` через `Volatile.Write` — оно не используется `Flush` в решении);
- не создаёт ложного `Success` по попыткам в границе `Flush`: сама незарегистрированная попытка не входит в границу `Flush`, а все реально зарегистрированные попытки его границы по-прежнему обязаны быть закрытыми перед `Success`.

### 3.2. Закрытие попытки при неудачном `TryEnter` (F-02) и в `CloseFailedAttemptSafe`

`CloseDropAttemptWithLock(attemptSeq)` и `CloseFailedAttemptSafe(attemptSeq)` переведены на тот же bounded `Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds)` без резервного `lock(Sync)`:

- **Lock получен (`lockTaken == true`):** попытка закрывается немедленно штатным путём `CompleteAttemptLocked(attemptSeq, Dropped)` (для `CloseDropAttemptWithLock`) или `CompleteAttemptLocked(attemptSeq, WriteError/WriteFailure)` (для `CloseFailedAttemptSafe`) с последующим `Monitor.PulseAll(Sync)`. В `finally` выполняется `Monitor.Exit(Sync)`.
- **Lock НЕ получен за timeout (`lockTaken == false`):**
  - попытка **НЕ удаляется из `OpenAttempts`** — она продолжает числиться открытой (незавершённой). Поэтому `Flush` с границей, включающей её `attemptSeq`, продолжает считать её незавершённой и ждёт (bounded по собственному timeout), возвращая `Timeout`/`false` при истечении таймаута и никогда не `Success` (`SOURCE VERIFIED` + проверено в T2). Удаление из `OpenAttempts` произойдёт только через `CompleteAttemptLocked` в момент фактической регистрации исхода;
  - пара `(attemptSeq, outcome)` ставится в **lock-free очередь** `ConcurrentQueue<KeyValuePair<long, AttemptOutcome>> PendingAttemptCloses` через `PendingAttemptCloses.Enqueue(...)` — операция `ConcurrentQueue` работает без захвата монитора `Sync` и не ожидает его вообще (время постановки — микросекунды);
  - поток `Write` сразу выходит (никакого повторного ожидания `Sync` нет). На случай гипотетического исключения внутри `TryEnter`/обновления минимума блок заключён в `try/catch`, чей `catch` повторно ставит исход в lock-free очередь (дубль безопасен — защищён `OpenAttempts.Remove` в `CompleteAttemptLocked`).

### 3.3. Гарантированное выполнение отложенных закрытий (и почему потребовался запуск writer при регистрации)

Существующий фоновый `WriterLoop` дополнен на две функции:
1. В начале каждой итерации цикла (до чтения очереди записей) проверяется `!PendingAttemptCloses.IsEmpty` — если очередь не пуста, элементы вычитываются через `TryDequeue` без lock-free ожидания и закрываются пакетом **под `lock (Sync)`** через единый `CompleteAttemptLocked(item.Key, item.Value)` с `Monitor.PulseAll(Sync)` (каждый исход регистрируется ровно один раз; минимум исхода и счётчик обновляются синхронно с удалением из `OpenAttempts`).
2. В ожидании пустой очереди записей вместо `Monitor.Wait(Sync)` используется `Monitor.Wait(Sync, WriterIdleWaitMilliseconds)` с `WriterIdleWaitMilliseconds = 100` — поток writer просыпается не реже чем раз в 100 мс (во время сна `Sync` отпускается) и проверяет `PendingAttemptCloses`, даже если постановщик отложенного закрытия не мог сделать `Monitor.Pulse` из-за занятого `Sync`.

**Обнаруженная в ходе тестирования ошибка первой редакции и её устранение (честная история итераций, `SOURCE VERIFIED` + `TEST VERIFIED`):**
В первой редакции исправления `EnsureWriterStartedLocked()` оставался только внутри `TryEnqueueRegistered` (вызывался при успешном `TryEnter`). Детерминированные тесты T2/T3/T5 в трёх подряд прогонах показали реальный дефект такой схемы: когда очередь изначально пуста и writer ни разу не стартовал, а зарегистрированная попытка встречает занятый `Sync` и уходит в отложенные закрытия, поток writer **ни разу не создавался** — отложенный элемент оставался в `PendingAttemptCloses` необработанным (`DroppedCount` оставался `0`, попытка висела в `OpenAttempts`, а `Flush` доходил до собственного 10-секундного `timeout`).
Исправление: перенос вызова `EnsureWriterStartedLocked()` внутрь `RegisterAttempt` (под тот же `lock(Sync)`), чтобы фоновый поток writer гарантированно существовал с момента первой зарегистрированной попытки. Фоновый поток остаётся `IsBackground = true` (не мешает завершению процесса) и при простое спит 100 мс без файлового I/O. После этого все отложенные закрытия исполнительно закрываются сразу после освобождения `Sync` (проверено тестами T2, T3 и T5-B, во всех трёх прогонах).

Политика очереди записей (`PendingLines` `4096`/`2048`, DropNewest), файловый I/O, именованные межпроцессные mutex (`WaitOne` и `CompleteAttemptLocked` только при владении), формат строк и sticky-минимумы не менялись.

---

## 4. Точные timeout и поведение при их истечении

`SOURCE VERIFIED` Timeout'ы **не увеличивались** — использованы существующие значения P-8.6.4 `EnqueueLockTimeoutMilliseconds` (единые для регистрации, постановки и попытки закрытия в потоке `Write`):

| Путь `Write` | Константа и значение timeout | Поведение при истечении timeout |
| --- | --- | --- |
| Регистрация попытки (`RegisterAttempt`) | `EnqueueLockTimeoutMilliseconds` = **`10` мс** в Host; **`5` мс** в Bridge и AddIn | Lock `Sync` не удерживается. Возвращается `0` (попытка не зарегистрирована, `OpenAttempts` и `_lastRegisteredAttemptSeq` не меняются). `Write` учитывает потерю без lock через атомарный `Interlocked.Increment(ref _droppedCount)` и завершается. Попытка вне любой границы `Flush` |
| Постановка в очередь (`TryEnqueueRegistered`) | Тот же `EnqueueLockTimeoutMilliseconds` = **`10` / `5` мс** | Lock постановки не удерживается (`Monitor.Exit` не вызывается, так как `lockTaken == false`). Вызывается `CloseDropAttemptWithLock(attemptSeq)` — попытка уже зарегистрирована, поэтому она обязана получить исход Drop или отложенный Drop |
| Немедленное закрытие Drop (`CloseDropAttemptWithLock`) | Тот же `EnqueueLockTimeoutMilliseconds` = **`10` / `5` мс** | Если lock получен — закрывает попытку Drop сразу (`CompleteAttemptLocked` + `PulseAll`). Если lock не получен — **не удаляет** попытку из `OpenAttempts` и ставит `(attemptSeq, Dropped)` в lock-free `PendingAttemptCloses`; поток `Write` выходит сразу (суммарное время на две попытки захвата lock — около `2 × timeout` = `~20` мс в Host и `~10` мс в Bridge/AddIn плюс работа CPU). `Flush` до регистрации Drop считает попытку незавершённой и не возвращает `Success` |
| Закрытие Failure из `finally` (`CloseFailedAttemptSafe`) | Тот же `EnqueueLockTimeoutMilliseconds` = **`10` / `5` мс** | Аналогично Drop: при lock — немедленный `Failure` (`WriteError`/`WriteFailure`); при timeout — попытка остаётся в `OpenAttempts`, а `(attemptSeq, Failure)` уходит в lock-free `PendingAttemptCloses` на разбор фоновым `WriterLoop` |
| Ожидание отложенной обработки фоновым writer | `WriterIdleWaitMilliseconds = 100` мс (период сна фонового `WriterLoop` при пустой очереди записей — новый внутренний интервал опроса lock-free очереди закрытий, не увеличивающий задержку `Write`) | Поток `Write` его не ждёт вовсе (не блокируется). Фоновый writer просыпается не реже чем через 100 мс и закрывает отложенные попытки, когда `Sync` свободен |
| Ожидание `Flush` по незакрытой попытке в границе | Прежний параметр `timeoutMilliseconds` самого вызова `Flush` / `FlushPending` (не менялся) | Если отложенная или иная попытка не закрылась за `timeoutMilliseconds` вызова `Flush` (например `Sync` удерживается бесконечно), `Flush` возвращает `Timeout` (Host) или `false` (`FlushPending`) — не `Success` (§4.3 постановки) |

---

## 5. Доказательство отсутствия неограниченного ожидания в исправленных путях

`SOURCE VERIFIED` и `TEST VERIFIED` Доказательство состоит из двух частей — структурного (по коду) и исполнительного (замеры тестов при фактически удерживаемом `Sync`):

1. **Структурное доказательство (по исходному коду и Grep):**
   - В путях `Write` (`Write`/`WriteRaw` → `RegisterAttempt` → `RunRegisteredAttempt` → `TryEnqueueRegistered` → `CloseDropAttemptWithLock`, а при исключении — `CloseFailedAttemptSafe`) отсутствует ни одного выражения `lock (Sync)` — проверено Grep по трём файлам: все оставшиеся `lock (Sync)` находятся исключительно в свойстве `PendingCount` (не вызывается из `Write`), внутри `Flush`/`FlushPending` (не путь `Write`) и внутри `WriterLoop` (фоновый поток writer, `IsBackground = true`).
   - Все четыре вспомогательных метода пути `Write` используют один шаблон: `bool lockTaken = false; try { lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds); if (!lockTaken) { …не блокирующий выход или lock-free Enqueue…; return …; } …короткая работа в памяти… } finally { if (lockTaken) Monitor.Exit(Sync); }`.
   - Внутри захваченного `lock(Sync)` не выполняется ни одного файлового действия (`Directory.CreateDirectory`, `FileStream`, `fs.Flush()` находятся в `WriteBatchToFile`, вызываемом только из `WriterLoop` вне `lock(Sync)`), ни ожидания mutex файла (`_writeMutex.WaitOne` — тоже только в `WriteBatchToFile`), ни ожидания writer (`Monitor.Wait` присутствует только в `WriterLoop` на 100 мс с отпусканием lock и в `Flush` на ≤50 мс с отпусканием lock — не в потоках `Write`).
   - Резервного блокирующего `lock` в `CloseDropAttemptWithLock` и `CloseFailedAttemptSafe` нет: при неполучении lock за timeout единственное дальнейшее действие — `PendingAttemptCloses.Enqueue(...)` на lock-free `ConcurrentQueue`, не требующее монитора `Sync` и не способное ждать его.

2. **Исполнительное доказательство (детерминированные тесты с удержанием `Sync` дольше timeout, три прогона):**
   - В T1 поток-тест держал монитор `Sync` (`Monitor.Enter` в `SyncOwner` с ожиданием явного сигнала освобождения) **не отпуская его до полного завершения потока `Write`**. Поток `Write` завершился за **`23` / `20` / `10` мс** в Run 1, **`22` / `8` / `7` мс** в Run 2, **`20` / `10` / `11` мс** в Run 3 (для Host / Bridge / AddIn соответственно — близко к timeout `10`/`5` мс плюс планировщик потоков) **при условии, что `Sync` всё ещё удерживался тестовым гейтом** (`owner.IsHolding == true` проверено в момент возврата `Write`).
   - В T2 и T5-B поток `Write` реально проходил две последовательные попытки захвата `Sync` подряд (в `TryEnqueueRegistered` и затем в `CloseDropAttemptWithLock` либо в `CloseFailedAttemptSafe`) при непрерывно удерживаемом `Sync` гейтом. Во всех трёх прогонах поток `Write` завершился до освобождения `Sync` за **`38` / `24` / `21` мс** (T2 Run 1), **`37` / `26` / `28` мс** (T2 Run 2), **`26` / `27` / `19` мс** (T2 Run 3) — суммарно два ограниченных `TryEnter` timeout плюс накладные расходы, и порядок на два порядка ниже бесконечного ожидания.

---

## 6. Результаты T1–T6 отдельно по Host, Bridge и AddIn

### 6.1. Как устроены детерминированные тесты (контролируемая синхронизация, не случайные задержки)

Тесты размещены в новых внешних harness-проектах **только в `%TEMP%`** (не в репозитории и не в `.sln`, 0 `ProjectReference`/`PackageReference`, собраны offline с `ExitCode=0`, 0 предупреждений, 0 ошибок):
- Host и Bridge: `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P8641-Work\Harness\HostBridge\P8641HB.csproj` (`net10.0`, сборка `P8641HostBridgeTests`) — загружает реальные пересобранные DLL Host и Bridge через `Assembly.LoadFrom`. Каждый сценарий T1–T5 исполняется в **отдельном дочернем процессе** со своим изолированным каталогом журналов в `%TEMP%`.
- AddIn: `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P8641-Work\Harness\AddIn\P8641AI.csproj` (`net48`, сборка `P8641AddInTests`) — сгенерирован из тех же методов сценариев T1–T5 с адаптером вызова реального `AddInDiagnostics` (реальная сборка AddIn из локального `bin\Release\net48` через `Assembly.LoadFrom`).

Методы воспроизведения contention (контролируемые сигналы, а не случайный `Sleep` для попадания в гонку):
- **`SyncOwner`** — поток держателя монитора `Sync` с сигналами `ManualResetEventSlim`: `acquired` выставляется сразу после `Monitor.Enter(Sync)`; поток держит lock до явного сигнала `_release.Set()`. Тест начинает шаги строго после получения сигнала `acquired` и проверяет `owner.IsHolding` (поток-гейт всё ещё держит `Sync`!) в момент проверки, что поток `Write` уже завершился.
- **`GateEncoding`** (подкласс `UTF8Encoding`, подменяется в приватное поле `Utf8NoBom` только в тестовом процессе через рефлексию): реальный `Write` проходит `RegisterAttempt` и останавливается на `GetBytes` с выставлением сигнала `entered` и ожиданием явного сигнала `gate` (`_gate.Set()`). Таким образом тест **точно знает**, что попытка уже зарегистрирована, но ещё не дошла до `TryEnqueueRegistered` — поток освобождается сигналом только тогда, когда `SyncOwner` уже захватил `Sync` (подтверждено сигналом `acquired`).
- В T5 используется вариант `GateEncoding` (`throwAfterGate = true`), который после сигнала `gate` **бросает исключение** — с точным воспроизведением момента броска в момент удержания `Sync`.
- Измерение времени выполняется через `Stopwatch` вокруг детерминированного ожидания завершения потока `Join(...)`/`ManualResetEventSlim.Wait(...)`, а для завершения отложенных закрытий после освобождения `Sync` — через `SpinWait.SpinUntil` на чтении атомарного счётчика `Interlocked` (`DroppedCount`/`WriteFailedCount`) — без произвольных пауз ожидания результата.

Перед запуском исходники обоих harness проверены Grep: `0` ссылок на `solidpilot.db`, `SolidPilot-P8-Isolated`, `LocalApplicationData`, `Sqlite`, `Cred*` или `Registry` в коде (только строка комментария о запретах в каждом файле).

### 6.2. Фактические результаты сценариев T1–T5 (на примере финального Run 1; идентичны по PASS/FAIL во всех трёх прогонах)

| Тест | Host — фактический результат | Bridge — фактический результат | AddIn — фактический результат |
| --- | --- | --- | --- |
| **T1** Удержание `Sync` при регистрации (F-01) | **PASS (`TEST VERIFIED`)** — `Sync` удерживался гейтом дольше timeout. Поток `Write` вернулся за **`23` мс** (timeout `10` мс) **до освобождения `Sync`** (`IsHolding == true` в момент проверки). Попытка не получила номер (`LastRegSeq` не изменился — не входит ни в одну границу `Flush`), потеря учтена lock-free в `DroppedCount` (`+1` атомарно), открытых попыток нет (`OpenAttempts=0` после release). Последующий `Flush` = **`Success`** (корректный результат для отсутствующих ошибок зарегистрированных попыток) | **PASS (`TEST VERIFIED`)** — `Write` вернулся за **`20` мс** при timeout `5` мс до освобождения `Sync`; `LastRegSeq` не изменился, `DroppedCount +1`, последующий `FlushPending` = **`True`** | **PASS (`TEST VERIFIED`)** — `Write` вернулся за **`10` мс** при timeout `5` мс до освобождения `Sync`; `LastRegSeq` не изменился, `DroppedCount +1`, последующий `FlushPending` = **`True`** |
| **T2** Удержание `Sync` при постановке в очередь и в `CloseDropAttemptWithLock` (F-02) | **PASS (`TEST VERIFIED`)** — Попытка зарегистрирована и приостановлена до постановки; `Sync` захвачен гейтом. После пробуждения `Write` истекли **оба** `TryEnter` (и в `TryEnqueueRegistered`, и в `CloseDropAttemptWithLock`) — поток `Write` завершился за **`38` мс** **без ожидания освобождения `Sync`** (`IsHolding == true`). Попытка **не удалена без результата** (`DroppedCount = 0`), не потеряна — ровно `1` элемент в lock-free `PendingAttemptCloses`, содержащий её `attemptSeq` (`DeferredCount=1, Contains(seq)=true`). Параллельный `Flush` при незакрытой попытке не возвращал `Success`, а после освобождения `Sync` и регистрации Drop вернул **`EventsDropped`** | **PASS (`TEST VERIFIED`)** — `Write` завершился за **`24` мс** при удерживаемом `Sync` (не ждал `CloseDropAttemptWithLock` бесконечно); попытка в `OpenAttempts` и в `PendingAttemptCloses` (`Dropped=0` — исход ещё не присвоен без результата); после release `FlushPending` = **`False`** (не `Success`/`true`) | **PASS (`TEST VERIFIED`)** — `Write` завершился за **`21` мс** при удерживаемом `Sync`; попытка сохранена в отложенной очереди с `Dropped=0`; после release `FlushPending` = **`False`** |
| **T3** Освобождение `Sync` после timeout | **PASS (`TEST VERIFIED`)** — Отложенная попытка закрылась после освобождения `Sync` **ровно один раз** (`DroppedCount=1`, `Written=0` — не записана как успешная; `OpenAttempts=0`, `PendingAttemptCloses` пуст). **Два последующих `Flush` #1 и #2** вернули **`EventsDropped`** (видят результат отложенной попытки, а не `Success`) | **PASS (`TEST VERIFIED`)** — `DroppedCount=1` ровно один раз (`SpinWait` на атомарном счётчике — не таймер), `Written=0`, `OpenAttempts=0`, очередь закрытий пуста; последующие `FlushPending` #1 и #2 вернули **`False`** | **PASS (`TEST VERIFIED`)** — `DroppedCount=1`, `OpenAttempts=0`, очередь закрытий пуста; последующие `FlushPending` #1 и #2 вернули **`False`** |
| **T4** Параллельные Flush при удержании `Sync` и завершении попыток | **PASS (`TEST VERIFIED`)** — Использованы два независимых физических барьера: монитор `Sync` (`SyncOwner`) и межпроцессный mutex файла лога. Сначала отпущен `Sync` при ещё удерживаемом mutex файла: короткий `Flush(250)` вернул ровно **`Timeout`** при фактическом `Written=0` в момент его возврата (не `Success`). Два параллельных длинных `Flush` (один стартовал до гейта `Sync`, второй — **во время** удержания `Sync`) оставались в ожидании и после освобождения mutex файла оба вернули **`Success`** (`Success/Success`) — каждый получил корректный результат своей границы | **PASS (`TEST VERIFIED`)** — Короткий `FlushPending` вернул **`False`** при `Written=0` (пока запись ещё не разрешена mutex файла — до завершения записи не вернул `true`); оба длинных `FlushPending` (включая стартовавший во время удержания `Sync`) вернули **`True`** (`True/True`) | **PASS (`TEST VERIFIED`)** — Короткий `FlushPending` вернул **`False`** при `Written=0`; оба длинных `FlushPending` вернули **`True`** (`True/True`) |
| **T5** Исключения при регистрации, постановке в очередь и закрытии попытки | **PASS (`TEST VERIFIED`)** — Три части проверены: **(A)** 3 исключения кодирования при свободном `Sync` на реальном `Write` -> ровно `+3` `WriteFailedCount`, `DroppedCount` без изменений, `OpenAttempts=0` (потерянных/дважды закрытых нет). **(B)** Исключение в `GetBytes` брошено **при занятом `Sync` гейтом** -> `CloseFailedAttemptSafe` истёк по `TryEnter` timeout без удаления попытки без исхода (`PendingAttemptCloses` содержит её, `WriteFailed` ещё прежний), поток `Write` завершился за миллисекунды до release; после release фоновый writer зарегистрировал `Failure` **ровно один раз** (`WriteFailed` ровно `+1`, `DroppedCount` неизменен, `OpenAttempts=0`, очередь закрытий пуста). **(C)** Одна попытка закрыта дважды двумя разными путями подряд (`CloseDrop` + `CloseFailed`): учтена **один раз** (`Dropped +1`, `WriteFailed +0`, `OpenAttempts=0`). Итоговый `Flush` — неуспешный (не `Success`) | **PASS (`TEST VERIFIED`)** — (A) 3 `Failure` ровно один раз; (B) исключение при занятом `Sync` отложено без потери и закрыто после release ровно `+1` `Failure` без `Dropped`; (C) Drop+Failure на одной попытке учтено ровно один раз (`Drop +1`, `WriteFailed +0`) | **PASS (`TEST VERIFIED`)** — (A), (B), (C) аналогично и зелёные: ни потерянных, ни дважды закрытых попыток |

### 6.3. T6 — три независимых прогона T1–T5 по каждому компоненту (`TEST VERIFIED`)

Выполнены три последовательных независимых прогона (файлы логов `fix-run1-{Host,Bridge,AddIn}.log`, `fix-run2-*.log`, `fix-run3-*.log` в `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P8641-Work\`):

| Прогон T6 | Host (PASS / FAIL) | Bridge (PASS / FAIL) | AddIn (PASS / FAIL) | ExitCode (Host / Bridge / AddIn) | Общее время прогона | Пользовательский журнал |
| --- | --- | --- | --- | --- | --- | --- |
| Run 1 | `5` / `0` (`Passed=5, Failed=0`) | `5` / `0` (`Passed=5, Failed=0`) | `5` / `0` (`Passed=5, Failed=0`) | `0` / `0` / `0` | `2951` мс | SHA-256 неизменен (`UserLogOK=True`) |
| Run 2 | `5` / `0` | `5` / `0` | `5` / `0` | `0` / `0` / `0` | `2759` мс | SHA-256 неизменен (`UserLogOK=True`) |
| Run 3 | `5` / `0` | `5` / `0` | `5` / `0` | `0` / `0` / `0` | `2727` мс | SHA-256 неизменен (`UserLogOK=True`) |

Итого за три прогона T6: по Host — `15` PASS / `0` FAIL, по Bridge — `15` PASS / `0` FAIL, по AddIn — `15` PASS / `0` FAIL.

---

## 7. Результаты регрессионных тестов P-8.6.4

`TEST VERIFIED` Выполнены проверки из набора P-8.6.4 — использованы сохранённые бинарники тестовых harness P-8.6.4 (`C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P864-Work\Harness\...`, сборки `P864HostBridgeTests` и `P864AddInTests`), которые загружают через рефлексию **новые пересобранные сборки P-8.6.4.1** из каталогов сборки репозитория (`bin\Release\net10.0`, локальный `publish` Bridge и `bin\Release\net48` AddIn). Сами файлы harness P-8.6.4 не изменялись.

Уточнение соответствия номерам T1–T8 из §6 постановки: набор P-8.6.4 содержит 7 групп тестов `T1`–`T7` (каждая из которых включает проверки длительной работы `>32768` попыток, сценариев DropNewest, параллельных `Flush`, sticky historical failure semantics и отсутствия двойного учёта — T1 Drop до завершения Flush, T2 Drop после границы, T3 параллельные `Write`/`Flush`, T4 исключение и двойной учёт, T5 параллельные Flush, T6 повторные Flush/sticky, T7 длительная работа `>32768` и DropNewest), а `T8` в постановке P-8.6.4 («три последовательных независимых прогона») проверяется повторением самого набора трижды. Поэтому мы выполнили **три последовательных независимых прогона всего набора P-8.6.4** — этим одновременно исполнены и сценарии `T1`–`T7`, и критерий повторяемости `T8`:

| Прогон регрессии P-8.6.4 | Host (PASS/FAIL, группы T1–T7) | Bridge (PASS/FAIL) | AddIn (PASS/FAIL) | ExitCode (Host / Bridge / AddIn) |
| --- | --- | --- | --- | --- |
| Регрессия Run 1 | `7` / `0` (`Passed=7, Failed=0`) | `7` / `0` | `7` / `0` | `0` / `0` / `0` |
| Регрессия Run 2 | `7` / `0` | `7` / `0` | `7` / `0` | `0` / `0` / `0` |
| Регрессия Run 3 | `7` / `0` | `7` / `0` | `7` / `0` | `0` / `0` / `0` |

Итого за три прогона регрессии: `63` сценарных групповых прогона PASS / `0` FAIL (`7×3` на каждый компонент — с учётом трёх повторов каждая внутренняя проверка исполнена по 9 раз: `21` групповой прогон на компонент). Регрессия P-8.6.4 полностью зелёная — семантика учёта попыток P-8.6.4 сохранена, возврата к реализации P-8.6.3 или фиксированному кольцу нет.

---

## 8. Результаты `Pil.G1` и сборок

### 8.1. Сборки затронутых проектов (`BUILD VERIFIED`)

Выполнены последовательно в `Release` по прямым путям `.csproj` (логи — `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P8641-Work\build-*.log`):

| Команда (от корня репозитория) | ExitCode | Ошибок | Предупреждений |
| --- | --- | --- | --- |
| `dotnet build src\SolidPilot.ApplicationHost\SolidPilot.ApplicationHost.csproj -c Release` | `0` | `0` (`Ошибок: 0`) | `0` (`Предупреждений: 0`) |
| `dotnet publish integrations\solidworks\bridge\SolidPilot.Pil.Bridge.csproj -c Release -o C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\bridge\bin\Release\net10.0\publish` (только локальный `bin` для `Pil.G1`, не пакет) | `0` | `0` | `0` (дополнительно проверено `dotnet build` Bridge) |
| `dotnet build integrations\solidworks\bridge\SolidPilot.Pil.Bridge.csproj -c Release` (явная сводка MSBuild) | `0` | `0` (`Ошибок: 0`) | `0` (`Предупреждений: 0`) |
| `dotnet build integrations\solidworks\addin\SolidPilot.Pil.SolidWorksAddIn.csproj -c Release` (только локальный `bin`) | `0` | `0` (`Ошибок: 0`) | `0` (`Предупреждений: 0`) |
| `dotnet build integrations\solidworks\tests\Pil.G1.Contracts.Tests\Pil.G1.Contracts.Tests.csproj -c Release` | `0` | `0` (`Ошибок: 0`) | `0` (`Предупреждений: 0`) |

Свежесть скомпилированных сборок после финальной правки `RegisterAttempt`: исходники изменены в `12:44:40.434Z`–`.435Z`, собранные DLL имеют время изменения `12:44:55.081Z` (`SolidPilot.ApplicationHost.dll`), `12:44:55.512Z` (`SolidPilot.Pil.Bridge.dll` в `publish`) и `12:44:55.872Z` (`SolidPilot.Pil.SolidWorksAddIn.dll`) — все сборки использовались в тестах после финальных правок исходников (`BUILD VERIFIED`).

### 8.2. Полный `Pil.G1` (`TEST VERIFIED`)

- Файлы тестового проекта `Pil.G1` не менялись (`git diff` пуст), стартовый safety-guard runner-а прошёл (`[P8.6 ISOLATION OK]` с изолированными путями в `%TEMP%`).
- Исполняемый файл: `C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\tests\Pil.G1.Contracts.Tests\bin\Release\net10.0\Pil.G1.Contracts.Tests.exe` (без аргументов — все 33 группы).
- Окружение до старта процесса:
  - `SOLIDPILOT_DIAGNOSTICS_DIR=C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P8641-PilG1-fb3b40e650a345898b99a03d73e45876`
  - `SOLIDPILOT_TEST_ISOLATION=1`
  - `SOLIDPILOT_DB_PATH=C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P8641-PilG1-fb3b40e650a345898b99a03d73e45876\isolated-db\pre-runner.db`
- Результат: все 33 группы зелёные (`NONZERO_GROUPS=0`), итоговая строка **`SUMMARY: Passed = 3363, Failed = 0, Total = 3363`**, **`ExitCode = 0`**, время `33710` мс. Полный вывод — `pilg1-full-p8641.log` в `%TEMP%\SolidPilot-P8641-Work\`.
- Изолированные журналы этого прогона проверены: `host-diagnostics.log` — `470` строк от `10` различных PID (`non5=0`, `nonUtc=0`), `bridge-diagnostics.log` — `170` строк от `22` различных PID (`non5=0`, `nonUtc=0`) — формат записей и многопроцессная доставка строк сохранены, периодическое 100-мс пробуждение writer не вызвало ни одной записи лишних строк или ошибок.
- Остаточных процессов после всех тестов — `0` (`LEFTOVER_PROCS=0`).

---

## 9. Фактическое состояние Git и расхождение с отчётом P-8.6.4

`SOURCE VERIFIED` Локальные read-only команды Git (`branch`, `rev-parse`, `status`, `diff`, `log`, `show`) — без remote и без Git write-операций.

### 9.1. Фактическое состояние Git в этой задаче (P-8.6.4.1)

- Локальная ветка: `main`.
- `HEAD` до начала работы и после завершения (один и тот же): **`07a30cfa78f0dc05823baf42e87018bbf3cfae20`** (коммит `07a30cf P-8.6.4`; предыдущий `bf375d1 P-8.6.3`, далее `2fc5f3c P-8.6.2`).
- Состав коммита `HEAD` (`git show --stat HEAD`): 4 файла — `src/SolidPilot.ApplicationHost/Diagnostics/DiagnosticLogger.cs`, `integrations/solidworks/bridge/BridgeRelay.cs`, `integrations/solidworks/addin/AddInPipeServer.cs` и отчёт `Report_P-8.6.4 — Flush Attempt Registration and Resolution Race Fix.md`. То есть коммит `07a30cf` уже содержит код P-8.6.4 и сам отчёт P-8.6.4.
- Состояние рабочего дерева и индекса:
  - до изменений — полностью чистое (`git status` пуст, `git diff` и `git diff --cached` пусты);
  - после изменений — изменены ровно **3 файла `.cs` логгеров** (unstaged, unstaged diff `3 files changed, 274 insertions(+), 26 deletions(-)`), staged изменений нет (`git diff --cached` пуст); дополнительно создан новый untracked локальный отчёт `Report_P-8.6.4.1 — Sync Lock Contention and Bounded Wait Correction.md` (единственный новый untracked элемент в репозитории).
- Никаких коммитов, `git add`, `merge`, `rebase`, `push` и remote-операций ассистент не выполнял.

### 9.2. В чём заключается расхождение с формулировками отчёта P-8.6.4

Отчёт P-8.6.4 фиксировал **момент времени до коммита пользователя** (конец нашего предыдущего этапа), а не текущее состояние после синхронизации пользователем:
- В разделах 9 и 10 отчёта P-8.6.4 было написано: «`git rev-parse HEAD` до и после — `bf375d1052b6d630b0c83a903a8dd138a718b248` (`P-8.6.3`), три изменённых `.cs` файла имеют статус `M` unstaged, отчёт P-8.6.4 — `??` untracked».
- Сейчас фактический `HEAD` — **`07a30cfa78f0dc05823baf42e87018bbf3cfae20`** (`P-8.6.4`), а те три файла и отчёт P-8.6.4 уже закоммичены пользователем (поэтому на старте этой задачи дерево было чистым, а файлы логгеров не значились как `M`).

Это не расхождение в коде и не след нашей правки Git: содержимое трёх файлов логгеров в исходном `HEAD` `07a30cf` идентично тому, что мы записывали и тестировали в P-8.6.4 (проверено тем, что до наших правок `git status` и `git diff` были пусты на этом `HEAD`). Отличие только в том, что между этапами P-8.6.4 и P-8.6.4.1 пользователь сам создал коммит P-8.6.4. Наши изменения P-8.6.4.1 лежат теперь поверх этого коммита как 3 незакоммиченных изменённых файла `.cs` и 1 новый локальный отчёт.

---

## 10. Остаточные риски и непроверенные сценарии

### 10.1. Остаточные риски

1. **Периодическое фоновое пробуждение writer раз в 100 мс:** `WriterLoop` теперь просыпается каждые ≤100 мс на короткую проверку под `lock(Sync)` (при пустой очереди и пустой очереди закрытий сразу засыпает обратно). Это минимальная активность фонового потока без файлового I/O (~10 коротких захватов lock в секунду), но она постоянна, пока жив процесс после первого обращения к логгеру. Не влияет на критические потоки PIL/STA (lock удерживается микросекунды).
2. **Время жизни отложенного закрытия:** между помещением отложенной попытки в lock-free `PendingAttemptCloses` и её фактическим закрытием проходит ограниченный интервал (обычно десятки миллисекунд; при долгом внешнем удержании `Sync` — столько, сколько `Sync` занят, плюс до ~100 мс периода опроса writer). В течение этого интервала попытка обоснованно считается открытой, и `Flush`, охватывающий её `attemptSeq`, ждёт её до своего собственного `timeoutMilliseconds` (при таймауте возвращает `Timeout`/`false`, не `Success`). Размер `PendingAttemptCloses` ограничен числом попыток, одновременно не получивших lock за период до разбора writer-ом (несколько элементов в норме; проверено `PendingAttemptCloses` пуст после каждого сценария).
3. **Незарегистрированные попытки при таймауте регистрации влияют только на `DroppedCount`, а не на sticky-минимум `Flush`:** по требованию §4.1 попытка, не получившая `Sync` в регистрации за timeout, не получает `attemptSeq` и **не входит в границу `Flush`**. Её потеря учитывается атомарным счётчиком `DroppedCount` (и информационным `LastFailureKind` в Host), но последующий `Flush` на пустой/чистой очереди вернёт `Success`/`True` — это **не ложный `Success`**, а корректный результат для всех зарегистрированных попыток его границы (явно проверено в T1 и согласовано определением границы в §4.1 постановки). Если потребуется, чтобы даже незарегистрированные попытки давали неуспех последующего широкого `Flush`, это была бы смена согласованной семантики границы — она здесь намеренно не делалась.
4. **Захват `lock(Sync)` на входе в `Flush`:** сам `Flush` по-прежнему использует `lock(Sync)` на входе для чтения `attemptBoundary` (секция — одно чтение поля `long`, микросекунды) и `Monitor.Wait` (перезахват монитора на выходе из сна — стандартное поведение .NET). Если внешний тестовый поток удерживает `Sync` долго, `Flush` ждёт входа в этот `lock` до освобождения `Sync` (поведение `Flush` вне предмета F-01/F-02 — постановка ограничивала ожидание для вызывающего `Write`; для `Write` путей бесконечного ожидания больше нет).

### 10.2. Непроверенные сценарии (`NOT VERIFIED` — фактически не запускались)

| № | Неисполненный сценарий | Почему не исполнялся | Что проверено вместо этого |
| --- | --- | --- | --- |
| 1 | Вызов исправленных путей `Write` при реальном удержании `Sync` внутри живого процесса `SLDWORKS.exe` с загруженной AddIn (живой STA поток или pipe-поток при параллельной активности SOLIDWORKS) | Запрещены SOLIDWORKS, COM и живой контур интеграции (§8 постановки) | `TEST VERIFIED` тот же класс `AddInDiagnostics` на реальной сборке AddIn `net48` во внешних дочерних процессах с контролируемым `Monitor(Sync)` гейтом и инъекцией ошибок — 3 прогона × 5 сценариев зелёные, и полная регрессия P-8.6.4 зелёная |
| 2 | Удержание `Sync` на длительное время (секунды и минуты) одновременно с сотнями параллельных потоков `Write` и десятками потоков `Flush` | В тестах одновременно стартовали десятки потоков и удержание `Sync` длительностью до сотен миллисекунд — этого достаточно для детерминированного истечения `TryEnter` timeout при каждой проверке, но экстремальный стресс не моделировался | `SOURCE VERIFIED` отсутствие любых неограниченных lock в путях `Write`; `TEST VERIFIED` десятки параллельных вызовов и полный `Pil.G1` (`3363` проверок) |
| 3 | Поведение логгера при принудительном `Thread.Abort` потока `Write` внутри секции `try` до `finally` (только `net48` при выгрузке AppDomain) | Вне штатной модели AddIn SOLIDWORKS и вне разрешённых тестов | Реальные `try/finally` и `CompleteAttemptLocked` проверены T5 (обычные и отложенные Failure, двойное закрытие); блокирующее ожидание `Sync` в `finally` теперь ограничено `TryEnter` |
| 4 | P-9, живой Pairing/Authentication/Ready с реальной AddIn и 120-секундное пассивное наблюдение | Прямо запрещены постановкой (§8); также пакет и установленная AddIn не обновлялись и содержат прежний код | Не выполнялось — только по отдельному решению пользователя |

---

## 11. Подтверждение соблюдения всех ограничений

`SOURCE VERIFIED` и `TEST VERIFIED` Проверено локальными командами и анализом кода:

| Ограничение | Фактическое подтверждение | Результат |
| --- | --- | --- |
| Изменены только разрешённые файлы логгеров | `git status --short` показывает ровно `M` для `src/SolidPilot.ApplicationHost/Diagnostics/DiagnosticLogger.cs`, `integrations/solidworks/bridge/BridgeRelay.cs`, `integrations/solidworks/addin/AddInPipeServer.cs`, плюс новый untracked локальный отчёт `Report_P-8.6.4.1 — Sync Lock Contention and Bounded Wait Correction.md` | Соблюдено |
| `Contracts`, публичные PIL-контракты, D.1.6, IPC, Pairing, Authentication, Ready, тесты `Pil.G1`/`Pil.G6` не менялись | `git diff --quiet` по `src/SolidPilot.Contracts`, `src/SolidPilot.Core`, `src/SolidPilot.UI`, `PilBridgeSession.cs`, `Program.cs` Host/Bridge и каталогу `integrations/solidworks/tests` вернул `True` (`FORBIDDEN_TRACKED_UNCHANGED=True`); `git diff --quiet` по `*.csproj` и `*.sln` вернул `True` (`SLN_CSPROJ_UNCHANGED=True`) | Соблюдено |
| Без новых публичных API | Публичные классы, методы, сигнатуры и enum `FlushDiagnosticsResult` неизменны; добавлены только `private` поля, константа и методы внутри приватных классов логгеров и `using System.Collections.Concurrent;` (BCL, 0 NuGet) | Соблюдено |
| Имена событий, форматы логов, переменные окружения, DropNewest, sticky-семантика, приоритет ошибок Host, 3 отдельных логгера сохранены | Проверено чтением diff (блоки `Sanitize`, форматирования строк, `ResolveLogDirectory`, константы `MaxQueueCapacity` и `DropNewest` не менялись; порядок проверки минимумов в `Flush` неизменен) и исполнением: `Pil.G1` 3363/3363, изолированные логи `non5=0`, `nonUtc=0`, все счётчики PID писателей прежние, регрессия P-8.6.4 зелёная | Соблюдено |
| Не обращаться к production DB / P-8 DB (включая метаданные), CM secrets | Ни одного обращения — ни ассистентом, ни harness (проверены Grep до запуска), ни `Pil.G1` (guard изоляции путей в `%TEMP%` отработал `P8.6 ISOLATION OK`). Секреты и их хэши не читались и не выводились | Соблюдено |
| Пользовательские production logs не использовать и не менять | Все тестовые журналы только в `SOLIDPILOT_DIAGNOSTICS_DIR` в `%TEMP%` с `SOLIDPILOT_TEST_ISOLATION=1`. Пользовательский `host-diagnostics.log` неизменен: SHA-256 `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4`, размер `380592` байт, в каталоге 1 файл (`USER_LOG_CONFIRM` совпадает с `PRE_USER_LOG`) | Соблюдено |
| Не запускать SOLIDWORKS/COM, не обращаться к Registry | Не запускались и не вызывались; реестр не читался и не менялся. Процесс SOLIDWORKS пользователя остаётся живым с прежним PID `46428` (`SLDWORKS_UNTOUCHED=1 PID=46428`) | Соблюдено |
| Не обновлять установленный AddIn и deployment package | Только контроль чтением: SHA-256 DLL в `C:\Program Files\SolidPilot\Integration\` неизменны (`INSTALLED_ADDIN_UNCHANGED=True`); пакет `artifacts\package\SolidPilot` совпадает с манифестом `7/7` (`PACKAGE_MANIFEST_OK=7/7`) | Соблюдено |
| Не запускать `Pil.G6`, P-9, Pairing/Authentication/Ready runtime | Не запускались и не начинались | Соблюдено |
| Git: никаких `commit`, `push`, `merge`, `rebase` или remote mutations; отчёт не публикуется | `HEAD` остался `07a30cfa78f0dc05823baf42e87018bbf3cfae20`, ветка `main`, индекс пуст. Использовались только read-only локальные Git-команды. Отчёт записан только локально в рабочую копию | Соблюдено |
| Остаточных процессов после тестов нет | `LEFTOVER_PROCS=0` | Подтверждено |

Все критерии завершения раздела «Критерии завершения» постановки проверены: устранено неограниченное ожидание `Sync` в путях `Write`, зарегистрированная попытка не теряется при таймауте и получает ровно один исход, `Flush` не возвращает ложного `Success`, двойного закрытия нет, семантика P-8.6.4 сохранена, детерминированные тесты и регрессия проходят в трёх прогонах во всех трёх компонентах, сборки и `Pil.G1` зелёные, ограничения соблюдены.

После выполнения останавливаюсь. P-9 не начинаю.
