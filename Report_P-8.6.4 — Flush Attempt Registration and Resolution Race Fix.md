# Report P-8.6.4 — Flush Attempt Registration and Resolution Race Fix

Дата выполнения: `2026-12-31`. Локальная рабочая копия: `C:\Users\v.belov\source_work\SwPilot\work`, ветка `main`.
Работа велась только с локальной копией — без обращений к GitHub/remote, без коммитов, без `git add`/`push`.

Маркировка выводов:
- `SOURCE VERIFIED` — проверено чтением исходного кода или локального Git diff/status;
- `BUILD VERIFIED` — подтверждено реальной сборкой проекта и её `ExitCode` и сводкой MSBuild;
- `TEST VERIFIED` — подтверждено реальным исполнением теста с проверкой фактических результатов вызовов, счётчиков и содержимого файлов;
- `NOT VERIFIED` — не исполнялось (по запретам §8 постановки или вне разрешённой среды), не выдаётся за проверенное.

Исходная точка (`SOURCE VERIFIED`, проверено локальными Git-командами до начала работ):
- ветка `main`, `HEAD = bf375d1052b6d630b0c83a903a8dd138a718b248` (коммит `bf375d1 P-8.6.3`, предыдущие — `2fc5f3c P-8.6.2`, `ba43560 P-8.6.1`);
- `git status --short --untracked-files=all` — пустой (0 изменённых и 0 untracked файлов), `git diff --stat` и `git diff --cached --stat` — пустые. Рабочее дерево в начале было чистым.

Итог: **дефект гонки «регистрация попытки до её результата» устранён во всех трёх компонентах (Host, Bridge, AddIn). Все попытки в границе `Flush` обязаны получить ровно один окончательный исход до возврата `Success`/`true` (при невозможности за таймаут — неуспешный результат `Timeout`/`false`). Исключения после регистрации попытки закрывают её исходом `Failure` ровно один раз без двойного учёта. Sticky historical failure semantics, приоритет категорий ошибок Host, форматы, очереди DropNewest и публичные API сохранены.** Результаты: focused-тесты T1–T7 зелёные во всех трёх прогонах T8 (`7/7` на компонент в каждом прогоне), полный `Pil.G1` — `3363/3363` (`ExitCode = 0`), сборки — `0` ошибок / `0` предупреждений.

---

## 1. Первопричина дефекта P-8.6.3

`SOURCE VERIFIED` В P-8.6.3 (коммит `bf375d1`) поток выполнения `Write` (в Bridge/AddIn — `Write`/`WriteRaw` → `EnqueueLine`) был устроен так:

1. `long attemptSeq = Interlocked.Increment(ref _writeAttempts);` — выдача `attemptSeq` выполнялась атомарно, но **до захвата общего `lock (Sync)` и до выбора пути попытки** (постановка в очередь или `DropNewest`).
2. Далее поток форматировал строку в байты и вызывал `Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds)`.
3. При переполнении очереди (DropNewest) или неполучении lock за `5/10` мс вызывался `RecordDrop(attemptSeq)` (который обновлял `_minDropAttemptSeq`), а при постановке в очередь попытка завершалась позже writer-ом.
4. `Flush` на входе под `lock(Sync)` захватывал `attemptBoundary = _writeAttempts` (текущее значение общего счётчика), ждал водяного знака завершения очереди (`_lastCompletedEnqSeq >= enqBoundary`) и проверял минимумы ошибок и `_minDropAttemptSeq`.

Почему это порождало ложный `Success`:
- Общий счётчик `_writeAttempts` учитывал попытки уже в момент инкремента — когда они ещё **ни не поставлены в очередь, ни не получили исхода Drop** («попытка в полёте»).
- Если поток `Write`, получивший `attemptSeq = 101`, приостанавливается между шагом 1 и регистрацией `Drop` (не держа `lock(Sync)`), то `Flush` заходит в `lock(Sync)` и берёт `attemptBoundary = 101` — попытка формально попадает в его границу.
- Очередь при этом уже может быть пуста или её поставленные события быстро обрабатываются writer-ом (`_lastCompletedEnqSeq >= enqBoundary`), а минимум `_minDropAttemptSeq` ещё не обновлён (потому что поток `Write` ещё не дошёл до `RecordDrop`).
- `Flush` проверяет минимумы — не находит там `101` — и **возвращает `Success`**. Затем приостановленный `Write` возобновляется и регистрирует `Drop(101)` — попытка в границе оказалась потерянной при уже возвращённом `Success`.

Второй сопутствующий дефект P-8.6.3: если после `Interlocked.Increment(ref _writeAttempts)` внутри блока форматирования/постановки возникало исключение (например в `string.Format` или `Encoding.GetBytes`), внешний `catch` просто проглатывал его без вызова `RecordDrop` и без какой-либо регистрации исхода — попытка навсегда оставалась без зарегистрированного исхода, а её номер уже стоял в границе `Flush`.

---

## 2. Выбранный механизм регистрации и завершения попыток

`SOURCE VERIFIED` Во всех трёх компонентах реализован единый механизм **«регистрация в множестве открытых попыток + единая точка закрытия попытки ровно один раз»**:

| Элемент | Реализация | Роль |
| --- | --- | --- |
| `SortedSet<long> OpenAttempts` (под `lock(Sync)`) | Множество `attemptSeq` **только зарегистрированных, но ещё не получивших исход** попыток | Сама наличие попытки в этом множестве является незавершённым обязательством: пока `attemptSeq` здесь, ни один `Flush` с границей `>= attemptSeq` не может вернуть `Success` |
| `_lastRegisteredAttemptSeq` (`long`, только под `lock(Sync)`) | Счётчик выданных номеров попыток — растёт на `+1` только при регистрации под `lock(Sync)` | Даёт плотную последовательность `1, 2, 3…` и единую верхнюю границу `Flush` (`attemptBoundary`), захватываемую под тем же lock |
| Единый метод закрытия `CompleteAttemptLocked(long attemptSeq, AttemptOutcome outcome)` | Вызывается **только под `lock(Sync)`**; начинается с проверки-и-удаления `OpenAttempts.Remove(attemptSeq)` — если вернул `false`, выходит немедленно без изменения счётчиков/минимумов; иначе обновляет ровно один минимум и один счётчик этого исхода и увеличивает `_completedCount` на 1 | Единственная точка изменения агрегированных минимумов и счётчиков исходов. Гарантирует «ровно один исход» и защищает от любого повторного закрытия (от `finally`, от повторного вызова, от writer-а) |
| Агрегированные минимумы исходов по `attemptSeq` (как в P-8.6.3, но по единой шкале) | `long.MaxValue` при отсутствии. В Host: `_minWriteErrorAttemptSeq`, `_minDirUnavailableAttemptSeq`, `_minMutexFailureAttemptSeq`, `_minDropAttemptSeq`. В Bridge/AddIn: `_minWriteFailureAttemptSeq` (объединяет ошибки ФС/каталога пачки для `bool`-результата `FlushPending`), `_minMutexFailureAttemptSeq`, `_minDropAttemptSeq` | O(1) память истории ошибок: минимум только уменьшается или ставится один раз, никогда не очищается и не потребляется. Никаких колец, никаких массивов исходов на всю историю, никаких списков закрытых попыток |
| Пути завершения попытки | (1) DropNewest / истечение `TryEnter` lock постановки → `CompleteAttemptLocked(..., Dropped)` под `lock(Sync)` + `PulseAll`; (2) writer пачки → после записи файла под `lock(Sync)` вызывает `CompleteAttemptLocked(item.AttemptSeq, outcome)` для каждого элемента пачки + `PulseAll`; (3) `catch/finally` попытки при исключении после регистрации → `CloseFailedAttemptSafe(attemptSeq)` под `lock(Sync)` с исходом `WriteError`/`WriteFailure` + `PulseAll` | Все три пути сходятся в один защищённый метод — какой бы путь ни сработал первым, остальные получат `false` из `OpenAttempts.Remove` и ничего не изменят |

Дополнительные свойства механизма:
- В `OpenAttempts` попытка остаётся на всём протяжении своего ожидания в очереди и обработки пачки writer-ом — `Flush` ждёт не «водяной знак чужих пачек», а **непосредственно отсутствие открытых попыток своей границы** в `OpenAttempts` (точное условие завершения, §3.2 постановки). Каждая конкретная попытка в границе ждёт именно своего результата, а не приблизительного числа завершённых элементов.
- Память `OpenAttempts` — только **текущие незакрытые** попытки. Размер множества ограничен суммой ёмкости очереди (`4096`/`2048`) и числом потоков `Write`, одновременно находящихся в коротком окне между регистрацией и постановкой/Drop. Когда очередь пуста и потоки записи завершились, `OpenAttempts.Count == 0` (узлы дерева удалены и доступны сборщику мусора). Незавершённые записи не накапливаются со временем и не зависят от числа событий за жизнь процесса (`TEST VERIFIED` в T1, T3, T4, T7 — `OpenAttempts == 0` после каждого сценария).
- Публичный `SortedSet<long>.Min` (или обращение к минимальному ключу) проверяется под `lock(Sync)` — условие `OpenAttempts.Count > 0 && OpenAttempts.Min <= attemptBoundary` — это константная/очень быстрая проверка (поиск минимума в сбалансированном дереве), выполняемая под lock без файловых операций.

---

## 3. Точная точка линеаризации Write и Flush

`SOURCE VERIFIED` Общий механизм синхронизации для точки регистрации попытки и границы `Flush` — **один и тот же монитор `lock (Sync)`** в каждом из трёх классов.

### 3.1. Точка линеаризации регистрации попытки `Write` / `WriteRaw`

Во всех трёх классах приватный метод `RegisterAttempt()` исполняет:
```csharp
lock (Sync)
{
    long attemptSeq = ++_lastRegisteredAttemptSeq;
    OpenAttempts.Add(attemptSeq);
    return attemptSeq;
}
```
Этот момент — единая точка линеаризации: попытка становится частью учёта логгера **атомарно с выдачей последовательного номера и внесением в `OpenAttempts`**.

Что важно относительно P-8.6.3:
- В P-8.6.3 номер `attemptSeq` выдавался через `Interlocked.Increment` **вне** `lock(Sync)` — поэтому `Flush`, входя в `lock(Sync)`, видел номер уже выданной, но ещё не обработанной попытки.
- В P-8.6.4 выдача `attemptSeq` происходит **внутри `lock(Sync)`** — той же самой критической секции, которую `Flush` берёт для захвата `attemptBoundary`. Следовательно, в момент фиксации границы `Flush` ни одна зарегистрированная попытка не может находиться «вне `OpenAttempts`»: любая попытка, чей `attemptSeq` уже учтён в `_lastRegisteredAttemptSeq` (то есть `<= attemptBoundary`), гарантированно **либо уже закрыта с зарегистрированным исходом и удалена из `OpenAttempts`, либо присутствует в `OpenAttempts` как открытая**.
- Попытки, которые ещё не вошли в `lock(Sync)` регистрации (вызывающий поток только начал вызывать `Write` и ещё не дошёл до `RegisterAttempt`), получат `attemptSeq` **строго больше** `attemptBoundary` — они зарегистрированы после границы и не влияют на результат этого `Flush` (§3.1 «Попытки, зарегистрированные после границы, не должны влиять на результат данного Flush» — проверено тестом T2).

### 3.2. Порядок шагов внутри зарегистрированной попытки

После выхода из `lock(Sync)` регистрации попытка вызывает `RunRegisteredAttempt(attemptSeq, ...)`:
1. Внутри её `try` выполняется форматирование строки (тот же `string.Format`, санитизация и формат полей, что и прежде) и получение байт `Utf8NoBom.GetBytes(line)` — вынесенные **внутрь `try/finally` уже после регистрации**;
2. Затем `TryEnqueueRegistered(bytes, attemptSeq)` под `Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds)` либо ставит `PendingLine(bytes, attemptSeq)` в bounded очередь (`EnqueueCount++`), либо закрывает попытку исходом `Dropped` (`CompleteAttemptLocked` под `lock(Sync)` + `PulseAll`);
3. Если попытка поставлена в очередь, она продолжает находиться в `OpenAttempts` до обработки пачки writer-ом — writer закрывает её тем же `CompleteAttemptLocked`.

Таким образом, в окне между `lock(Sync)` регистрации и `TryEnqueueRegistered` поток `Write` действительно может быть приостановлен планировщиком с открытой попыткой в `OpenAttempts` (реальное interleaving, описанное в постановке) — и именно это окно проверяется детерминированно тестом T1.

### 3.3. Точка линеаризации `Flush`

`Flush` в первой же строке под `lock (Sync)` читает `attemptBoundary = _lastRegisteredAttemptSeq` — под тем же монитором, где регистрируются попытки. Следовательно, момент фиксации границы `Flush` и момент регистрации попыток полностью упорядочены единой очередью захвата `lock(Sync)`.

---

## 4. Как исключается ложный Success

`SOURCE VERIFIED` Цикл `Flush`/`FlushPending` построен так, что возврат `Success` (в Host `FlushDiagnosticsResult.Success`) или `true` (в `FlushPending` Bridge/AddIn) возможен только из одной точки — внутри `lock(Sync)` при выполнении **всех** условий:

1. **В границе нет открытых (незавершённых) попыток:** проверяется предикат `!HasUnresolvedAttemptInBoundaryLocked(attemptBoundary)` = `!(OpenAttempts.Count > 0 && OpenAttempts.Min <= attemptBoundary)`. Поскольку `OpenAttempts.Min` — минимальный номер среди всех открытых попыток, если `Min > attemptBoundary` (или множество пусто), ни одна зарегистрированная попытка с `attemptSeq <= attemptBoundary` не осталась без исхода.
2. **Проверка и оценка выполняются атомарно под одним `lock(Sync)`:** непосредственно перед оценкой минимумов `Flush` не отпускает `lock(Sync)` между проверкой `OpenAttempts` и чтением минимумов ошибок/потерь (`EvaluateBoundaryLocked` / условие в `FlushPending`). Поэтому между проверкой отсутствия открытых попыток и вычислением результата ни новая ошибка/потеря в границе, ни регистрация попытки в границе не могут вклиниться.
3. **Минимумы ошибок в границе отсутствуют:** ни один минимум неуспешного исхода не `<= attemptBoundary` (в Host с учётом приоритета категорий P-8.6.3: `WriteError` → `DirectoryUnavailable` → `MutexUnavailable` → `EventsDropped`; в Bridge/AddIn `true` только когда все три минимума `> attemptBoundary`). Поскольку каждая закрытая попытка обновляет свой минимум под тем же `lock(Sync)` и в том же вызове удаляется из `OpenAttempts`, каждая попытка с `attemptSeq <= attemptBoundary`, не оставшаяся в `OpenAttempts`, уже учтена в минимумах.
4. **Таймаут и остановка writer дают неуспешный результат, а не `Success`:**
   - если `timeoutMilliseconds` истёк, выполняется одна последняя проверка `OpenAttempts` под `lock(Sync)` без сна; если открытые попытки в границе всё ещё есть — возвращается **`Timeout`** в Host или **`false`** в `FlushPending` (никакого `Success`);
   - если поток writer был запущен, но завершился/недоступен (`_writerStarted && (wt == null || !wt.IsAlive)`) при наличии незакрытых попыток в границе — возвращается **`WriterUnavailable`** в Host или **`false`** в `FlushPending` (не дожидаясь полного таймаута);
   - любые неожиданные внутренние исключения в самом `Flush` перехватываются внешним `catch` и приводят к возврату `WriteError` (Host) или `false` (`FlushPending`) — fail-safe против ложного `Success`.

Проверка в T1 исполнением подтвердила: пока попытка зарегистрирована, но не имеет исхода, два параллельных `Flush(15000)` ждали и ничего не вернули за `150` мс (остались живыми), а короткий `Flush(120)` вернул `Timeout` (Host) / `False` (`FlushPending`) — **не `Success`**.

---

## 5. Как учитываются исключения после регистрации попытки

`SOURCE VERIFIED` Структура защиты от исключений встроена непосредственно в путь попытки:

- Попытка регистрируется в `RegisterAttempt` (`attemptSeq` в `OpenAttempts`).
- Дальше выполняется `RunRegisteredAttempt(attemptSeq, ...)`, у которого тело обёрнуто в `try { ... } catch { } finally { if (!outcomeHandled) CloseFailedAttemptSafe(attemptSeq); }`:
  - внутри `try` находятся **и форматирование строки (`string.Format`, `Sanitize`), и кодирование UTF-8 (`Utf8NoBom.GetBytes`), и попытка постановки/отбрасывания** (`TryEnqueueRegistered`);
  - локальный флаг `outcomeHandled` выставляется в `true` только после успешного возвращения из `TryEnqueueRegistered` — то есть когда попытка **либо поставлена в очередь (её дальнейшее закрытие принял на себя writer), либо уже синхронно закрыта исходом `Dropped`**;
  - если в любой точке внутри `try` до этого выставления возникло **любое исключение** (ошибка форматирования строки, сбой кодировщика `GetBytes`, сбой выделения буфера, ошибка в `Monitor.TryEnter` или `Enqueue`), внутренний `catch` передаёт управление в `finally` с `outcomeHandled == false`, и `finally` вызывает `CloseFailedAttemptSafe(attemptSeq)` — метод, который под `lock(Sync)` закрывает попытку исходом **`WriteError` (Host) / `WriteFailure` (`WriteFailure` в Bridge/AddIn)** через единый `CompleteAttemptLocked` и будит ожидающие `Flush` через `PulseAll`.
- Даже если исключение возникнет настолько необычно, что попытка уже успела закрыться одним из других путей до выхода в `finally` (например поток writer мгновенно обработал пачку, или Drop уже закрыл попытку, а `Monitor.Pulse` столкнулся с редкой ошибкой), `CompleteAttemptLocked` проверяет `OpenAttempts.Remove(attemptSeq)` и **не закроет её второй раз** — счётчик `WriteFailedCount` и минимум `WriteError` не будут задвоены. (В коде `CompleteAttemptLocked` для исхода ошибки записи пачки и `CloseFailedAttemptSafe` используется та же категория ошибки записи — поэтому и минимум, и счётчик соответствуют исходу `Failure`.)
- Внешний `try/catch` вокруг тела `Write`/`WriteRaw` сохранён для соблюдения правила «логгер никогда не роняет вызывающий поток»: наружу исключение не пробрасывается, но к моменту выхода из внешнего `catch` внутренний `finally` попытки **уже выполнен** — попытка не остаётся неучтённой.

Проверено детерминированным тестом T4: реальный вызов `Write` с подменённым через рефлексию кодировщиком, который бросает исключение в `GetBytes` после регистрации попытки, — 5 из 5 вызовов завершились без выброса наружу, каждая получила ровно один исход `Failure` (`WriteFailedCount` вырос ровно на `5`, `DroppedCount` — на `0`), `OpenAttempts` пуст, последующий `Flush` вернул неуспех `WriteError`/`False`, а последующие 30 успешных записей не изменили счётчик ошибок (`WriteFailedCount` остался ровно `5` — отсутствие двойного учёта между `finally` и writer-ом).

---

## 6. Как обеспечивается отсутствие двойного учёта

`SOURCE VERIFIED` Отсутствие двойного учёта гарантировано структурой данных и единственной точкой мутации, а не дисциплиной вызывающего кода:

1. **Маркер «попытка закрыта» — само её членство в `OpenAttempts`:** пока попытка не закрыта, её `attemptSeq` присутствует в `OpenAttempts` (под `lock(Sync)`). Множество не содержит дублей по определению.
2. **Единый метод закрытия с проверкой-и-удалением:** `CompleteAttemptLocked` выполняет `if (!OpenAttempts.Remove(attemptSeq)) return false;` под `lock(Sync)`. Удаление элемента из `SortedSet` — атомарная под lock операция проверки присутствия и изъятия:
   - первый вызов, закрывающий попытку, удаляет её из множества и получает `true` -> только он обновляет минимум соответствующего исхода и увеличивает счётчик исхода ровно на `1` и `_completedCount` на `1`;
   - любой второй/третий вызов с тем же `attemptSeq` (от writer-а после того, как `finally` закрыл её раньше, или наоборот, или повторная обработка) получает `false` и **не выполняет ни одной ветки `switch` с инкрементом счётчиков или минимумов**.
3. **Счётчики больше не обновляются напрямую в `WriterLoop` пачками:** в отличие от P-8.6.3 (где `WriterLoop` делал `Interlocked.Add(ref _writtenCount, batch.Count)` отдельно от минимумов), теперь `WriterLoop` **вообще не трогает счётчики и минимумы напрямую** — он вызывает `CompleteAttemptLocked` для каждого элемента пачки. Все счётчики (`_writtenCount`, `_writeFailedCount`, `_mutexFailureCount`, `_droppedCount`) и все минимумы исходов изменяются **только внутри `CompleteAttemptLocked`** после успешного `OpenAttempts.Remove`.
   (Исключение — `DroppedCount` при невходе в `lock` регистрации: в текущей реализации `RegisterAttempt()` использует обычный `lock(Sync)` без `TryEnter` и всегда возвращает положительный `attemptSeq`, поэтому защитная ветка `attemptSeq == 0` в `Write` недостижима на практике и не выполняется — см. описание в разделе 9.)
4. **Независимость конкурентных `Flush`:** `Flush` сам не вызывает `CompleteAttemptLocked` и никогда не удаляет элементы из `OpenAttempts` и не меняет минимумы — поэтому конкурентный `Flush` не может «съесть» исход или счётчик, предназначенный другому `Flush`.

---

## 7. Результаты T1–T8 отдельно по Host, Bridge и AddIn

### 7.1. Где и как исполнялись тесты

Тесты размещены во внешних изолированных harness-проектах строго **вне репозитория в `%TEMP%`** (без `ProjectReference`/`PackageReference`, не добавлены в `.sln`, `.csproj` репозитория не менялись):
- Host и Bridge: `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P864-Work\Harness\HostBridge\P864HB.csproj` (`net10.0`, C# `7.3`, сборка `P864HostBridgeTests`). Загружает реальные пересобранные DLL Host и Bridge (`Assembly.LoadFrom`) и вызывает публичные методы логгеров через рефлексию. Каждый тест T1–T7 запускается в **отдельном дочернем процессе** со своим новым изолированным каталогом журналов в `%TEMP%`.
- AddIn: `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P864-Work\Harness\AddIn\P864AI.csproj` (`net48`, C# `7.3`, сборка `P864AddInTests`). Сгенерирован из того же шаблона сценариев T1–T7 (методы сценариев идентичны до одного символа), заменён только адаптер вызова `AddInDiagnostics` и запуск дочернего процесса под `net48`. Загружает реальную пересобранную `SolidPilot.Pil.SolidWorksAddIn.dll` из локального `bin\Release\net48` и вызывает `WriteRaw`/`FlushPending` через рефлексию (тестируемые методы используют только BCL — COM/Interop/SOLIDWORKS не вызываются).

Как достигаются детерминированные (не случайные по таймингам планировщика) interleavings в T1 и T4:
- Во всех трёх классах логгеров приватное поле кодировщика `Utf8NoBom` сделано не-`readonly` (приватное поле — публичные API не меняются, логика в штатном режиме прежняя).
- Тест через рефлексию временно устанавливает в это поле подкласс `UTF8Encoding` и вызывает **настоящий публичный `Write`/`WriteRaw`** в отдельном потоке:
  - в T1 `BlockingOnceEncoding.GetBytes` ставит сигнал `ManualResetEventSlim` `entered` при первом вызове и **блокируется в ожидании `releaseGate`** (с защитным ограничением ожидания 15 с, чтобы тест никогда не завис навсегда). Поскольку `GetBytes` вызывается уже после `RegisterAttempt` (попытка уже в `OpenAttempts`) и до `TryEnqueueRegistered`, поток реально приостанавливается на нужной точке гонки до постановки/Drop. Тест ждёт сигнал `entered` — точное знание момента приостановки, без угадывания `Sleep` перед нужным шагом.
  - в T4 `ThrowingEncoding.GetBytes` бросает `InvalidOperationException` — реальный `RunRegisteredAttempt` перехватывает его, исполняет свой реальный `finally` и закрывает попытку `Failure`. После этого поле кодировщика восстанавливается в `finally` теста.

Перед запуском тестов исходники обоих harness были проверены Grep (§7 п.6 постановки): `0` обращений к `solidpilot.db`, `SolidPilot-P8-Isolated`, `LocalApplicationData`, `Sqlite`, `Cred*` или `Registry` в коде (единственные совпадения — две строки комментариев о запретах). Оба harness собраны offline с `ExitCode = 0`, **0 предупреждений, 0 ошибок** (`BUILD VERIFIED`).

### 7.2. Результаты сценариев T1–T7 (идентичны во всех трёх прогонах T8 — ниже данные Run 1)

Команды запуска групп (с изолированным окружением из раздела 10):
- Host: `P864HostBridgeTests.exe run Host` — `ExitCode = 0`, итог `GROUP_SUMMARY: Component=Host Passed=7 Failed=0 Total=7`.
- Bridge: `P864HostBridgeTests.exe run Bridge` — `ExitCode = 0`, итог `GROUP_SUMMARY: Component=Bridge Passed=7 Failed=0 Total=7`.
- AddIn: `P864AddInTests.exe run` — `ExitCode = 0`, итог `GROUP_SUMMARY: Component=AddIn Passed=7 Failed=0 Total=7`.

| Тест | Host (`DiagnosticLogger` + `FlushDiagnostics`) | Bridge (`BridgeDiagnostics` + `FlushPending`) | AddIn (`AddInDiagnostics` + `FlushPending`) |
| --- | --- | --- | --- |
| **T1** Drop до завершения Flush (детерминированная приостановка `Write` между регистрацией попытки и Drop) | **PASS (`TEST VERIFIED`)** — Очередь заполнена до ёмкости `4096` без единого Drop (`Dropped=0`). Попытка реального `Write` приостановлена в `GetBytes` уже после регистрации (`OpenAttempts > 0`, она ещё не в очереди и не отброшена). Запущены 2 параллельных `Flush(15000)` — через `150` мс **оба остаются живыми в ожидании и не вернули никакого результата** (ложного `Success` до исхода попытки нет). Короткий `Flush(120)` вернул ровно **`Timeout`** (не `Success` при истечении таймаута). После пробуждения `Write` очередь полна -> попытка завершилась ровно одним Drop (`DroppedCount` стало ровно `1`). После отпускания mutex файла writer слил очередь, и **оба `Flush` вернули `EventsDropped`**, `OpenAttempts=0` (wallMs=372) | **PASS (`TEST VERIFIED`)** — Тот же interleaving на очереди `2048`: 2 параллельных `FlushPending` остались ждать и ничего не вернули за `150` мс, короткий `FlushPending(120)` вернул `False` (не `true`). После регистрации Drop (`DroppedCount` стал ровно `1`) и слива очереди оба `FlushPending` вернули **`False`** (не `true`), `OpenAttempts=0` (wallMs=343) | **PASS (`TEST VERIFIED`)** — Тот же interleaving на `AddInDiagnostics`: 2 параллельных `FlushPending` не вернулись за `150` мс при открытой попытке, короткий `FlushPending` вернул `False`. После Drop попытки (`DroppedCount=1`) оба `FlushPending` вернули **`False`**, `OpenAttempts=0` (wallMs=342) |
| **T2** Drop после границы Flush | **PASS (`TEST VERIFIED`)** — Стартовал `Flush` на первых 50 попытках (его `attemptBoundary` зафиксирована, поток жив и ждёт в `Monitor.Wait`), после чего зарегистрированы новые попытки и в них произошли Drops (`DroppedCount > 0` уже до освобождения mutex записи). Ранний `Flush` после записи своих 50 событий вернул **`Success`** (поздние Drops на него не повлияли), а `Flush` с границей, покрывающей Drops, вернул неуспех (`wallMs=180`) | **PASS (`TEST VERIFIED`)** — Ранний `FlushPending` вернул **`True`** несмотря на Drops новых попыток, зарегистрированные во время его ожидания после его границы; поздний `FlushPending` вернул неуспешный результат (`wallMs=151`) | **PASS (`TEST VERIFIED`)** — Ранний `FlushPending` вернул **`True`**, поздний с границей после Drops — неуспешный результат (`wallMs=151`) |
| **T3** Успешная постановка в очередь (параллельные `Write` и `Flush`) | **PASS (`TEST VERIFIED`)** — 4 параллельных потока писали по 150 событий (`600` суммарно, без потерь), одновременно работали 6 потоков `Flush` со смещённым стартом -> **все 6 `Flush` вернули `Success`**. Финальный `Flush` = `Success`, `EnqueuedCount=600`, `WrittenCount=600`, `DroppedCount=0`, `PendingCount=0`, `OpenAttempts=0`, в файле ровно `600` строк (`wallMs=92`) | **PASS (`TEST VERIFIED`)** — Все 6 параллельных `FlushPending` вернули `True`; итог `Enqueued=Written=600`, `Dropped=0`, `Pending=0`, `OpenAttempts=0`, в файле 600 строк (`wallMs=74`) | **PASS (`TEST VERIFIED`)** — Все 6 параллельных `FlushPending` вернули `True`; `Written=600`, `OpenAttempts=0`, в файле 600 строк (`wallMs=65`) |
| **T4** Исключение после регистрации попытки (инъекция в `GetBytes` на реальном `Write`) | **PASS (`TEST VERIFIED`)** — 20 чистых событий записаны (`Flush=Success`). Затем 5 реальных вызовов `Write` с кодировщиком, бросающим исключение в `GetBytes`: `WriteFailedCount` вырос **ровно на `5`**, `DroppedCount` не изменился (`+0`), `WrittenCount` остался `20` (ни одна не учтена ни дважды, ни как Drop+Failure, ни как Written), `OpenAttempts=0`. Последующий `Flush` вернул **`WriteError`** (не `Success`). После 30 новых чистых событий `WriteFailedCount` остался ровно `5` (`Written=50`) — никакого повторного учёта writer-ом (`wallMs=56`) | **PASS (`TEST VERIFIED`)** — `WriteFailedDelta=5` ровно, `DroppedDelta=0`, `Written` остался `20`, `OpenAttempts=0`, `FlushPending` вернул `False`; после 30 новых записей `WriteFailedCount` остался `5`, `Written=50` (`wallMs=55`) | **PASS (`TEST VERIFIED`)** — `WriteFailedDelta=5`, `DroppedDelta=0`, `OpenAttempts=0`, `FlushPending=False`; после 30 новых записей счётчик ошибок не изменился (`5`), `Written=50` (`wallMs=43`) |
| **T5** Параллельные Flush с пересекающимися и различающимися границами | **PASS (`TEST VERIFIED`)** — Пересекающиеся границы на успехе (границы после 120 и после 200 событий, 3 потока `Flush` одновременно в ожидании): вернули `(Success, Success, Success)`. Пересекающиеся границы на общей ошибке записи (4 потока `Flush` одновременно в ожидании на пути-блокере): **все 4 вернули `WriteError`** — ни один не скрыл ошибку от другого (`wallMs=288`) | **PASS (`TEST VERIFIED`)** — Границы на успехе: `(True, True, True)`; 4 параллельных `FlushPending` на общей ошибке: **все 4 вернули `False`** (`wallMs=288`) | **PASS (`TEST VERIFIED`)** — Границы на успехе: `(True, True, True)`; 4 параллельных `FlushPending` на общей ошибке: **все `False`** (`wallMs=273`) |
| **T6** Повторный Flush и sticky historical failure semantics | **PASS (`TEST VERIFIED`)** — После 30 успешных записей 5 последовательных повторных `Flush` все вернули `Success`. После зарегистрированной ошибки записи первый `Flush` вернул `WriteError`, и все **4 последовательных и 3 параллельных** повторных `Flush` вернули тот же `WriteError` — историческая ошибка не потребляется и не становится `Success` (`wallMs=53`) | **PASS (`TEST VERIFIED`)** — Повторы после успешных все `True`; после ошибки первый `False` и все 4 последовательных + 3 параллельных повтора — `False` (`wallMs=53`) | **PASS (`TEST VERIFIED`)** — Повторы после успешных все `True`; после ошибки первый `False` и все повторы `False` (`wallMs=47`) |
| **T7** Длительная работа (проверки P-8.6.3 сохранены и повторены) | **PASS (`TEST VERIFIED`)** — (7a) 2 волны по 45 000 успешных записей (`90 000` суммарно на процесс — почти в 3 раза больше `32 768`): `Flush` = `Success`, `WrittenCount=90 000`, `Dropped=0`, `OpenAttempts=0`, точная последняя строка файла с тегом последнего события проверена. (7b) Волна DropNewest дала **`85 903`** потерь (> `32 768`): `Flush` вернул `EventsDropped` и **5 повторных `Flush`** дали тот же `EventsDropped`; `OpenAttempts=0` и очередь пуста в конце — отсутствие зависимости от буфера истории и отсутствие накопления записей об исходах (`wallMs=1113`) | **PASS (`TEST VERIFIED`)** — (7a) 2×45 000 успешных записей -> `FlushPending=True`, `Written=90 000`, `OpenAttempts=0`; (7b) DropNewest **`87 951`** потерь (> `32 768`) -> `FlushPending=False` и 5 повторов все `False`, `OpenAttempts=0` в конце (`wallMs=1127`) | **PASS (`TEST VERIFIED`)** — (7a) 90 000 успешных записей -> `FlushPending=True`, `Written=90 000`, `OpenAttempts=0`; (7b) DropNewest **`87 951`** потерь -> `FlushPending=False` и 5 повторов все `False`, `OpenAttempts=0` (`wallMs=1174`) |

### 7.3. T8 — три последовательных независимых прогона (`TEST VERIFIED`)

После финальной сборки обоих harness (только правка текстовой подписи `Ok` в T7, чтобы в описании Bridge/AddIn явно читалось «cleanFlushResult verified» вместо слова `Success` при проверенном значении `True`; код логгеров между этими прогонами **не менялся**) выполнены **три последовательных независимых полных прогона** всех T1–T7 по каждому компоненту, с новыми изолированными каталогами `%TEMP%` на каждый прогон.

Результаты каждого прогона по каждому компоненту отдельно:

| Прогон T8 | Компонент Host (PASS / FAIL) | Компонент Bridge (PASS / FAIL) | Компонент AddIn (PASS / FAIL) | ExitCode (Host / Bridge / AddIn) | Общее время прогона | Пользовательский журнал |
| --- | --- | --- | --- | --- | --- | --- |
| Run 1 (`final-run1-*.log`) | `7` / `0` (`Passed=7, Failed=0, Total=7`) | `7` / `0` (`Passed=7, Failed=0, Total=7`) | `7` / `0` (`Passed=7, Failed=0, Total=7`) | `0` / `0` / `0` | `6678` мс | SHA-256 совпадает (`UserLogOK=True`) |
| Run 2 (`final-run2-*.log`) | `7` / `0` | `7` / `0` | `7` / `0` | `0` / `0` / `0` | `6420` мс | SHA-256 совпадает (`UserLogOK=True`) |
| Run 3 (`final-run3-*.log`) | `7` / `0` | `7` / `0` | `7` / `0` | `0` / `0` / `0` | `6445` мс | SHA-256 совпадает (`UserLogOK=True`) |

Итого за три прогона: по Host — `21` сценарий PASS / `0` FAIL; по Bridge — `21` PASS / `0` FAIL; по AddIn — `21` PASS / `0` FAIL. Все три прогона идентичны по результатам каждого сценария T1–T7.

Прозрачная история работы над тестами: до этих трёх финальных прогонов выполнялся один предварительный прогон на идентичной сборке логгеров — он тоже дал `7/7` на каждом компоненте с первого запуска без единой правки логики логгеров. Единственное, что делалось между предварительным и тремя финальными прогонами, — замена слова `Success` на `cleanFlushResult verified` в тексте информационного сообщения `Ok(...)` сценария T7 в файлах harness, чтобы строка описания не путалась с enum-строкой `Success` у Bridge/AddIn. Логика проверок и production-код при этом не менялись.

---

## 8. Результаты `Pil.G1` и сборок

### 8.1. Сборки проектов (`BUILD VERIFIED`)

Все сборки выполнены последовательно в `Release` по прямым путям `.csproj` (логи в `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P864-Work\build-*.log`):

| Команда (от корня репозитория) | ExitCode | Ошибок | Предупреждений | Свежесть собранной DLL относительно исходника |
| --- | --- | --- | --- | --- |
| `dotnet build src\SolidPilot.ApplicationHost\SolidPilot.ApplicationHost.csproj -c Release` | `0` | `0` (`Ошибок: 0`) | `0` (`Предупреждений: 0`) | `SolidPilot.ApplicationHost.dll` `11:50:31.926Z` > исходника `11:49:27.663Z` |
| `dotnet publish integrations\solidworks\bridge\SolidPilot.Pil.Bridge.csproj -c Release -o C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\bridge\bin\Release\net10.0\publish` (локальный `bin` для тестов `Pil.G1`, не пакет) | `0` | `0` | `0` (дополнительно проверен `dotnet build` Bridge — см. следующую строку) | `SolidPilot.Pil.Bridge.dll` в `publish` `11:50:32.561Z` > исходника `11:50:00.212Z` |
| `dotnet build integrations\solidworks\bridge\SolidPilot.Pil.Bridge.csproj -c Release` (явная сводка MSBuild) | `0` | `0` (`Ошибок: 0`) | `0` (`Предупреждений: 0`) | Подтверждает отсутствие предупреждений компиляции Bridge |
| `dotnet build integrations\solidworks\addin\SolidPilot.Pil.SolidWorksAddIn.csproj -c Release` (только локальный `bin`) | `0` | `0` (`Ошибок: 0`) | `0` (`Предупреждений: 0`) | `SolidPilot.Pil.SolidWorksAddIn.dll` `11:50:33.146Z` > исходника `11:50:16.546Z` |
| `dotnet build integrations\solidworks\tests\Pil.G1.Contracts.Tests\Pil.G1.Contracts.Tests.csproj -c Release` | `0` | `0` (`Ошибок: 0`) | `0` (`Предупреждений: 0`) | Собран с итоговой сборкой Host |

### 8.2. Полный `Pil.G1` (`TEST VERIFIED`)

Запущен после прохождения focused-тестов T1–T8 и проверки изоляции runner-а (файлы тестов `Pil.G1` не менялись — `git diff` пуст; стартовый safety-guard runner-а прошёл и напечатал `[P8.6 ISOLATION OK]` с путями в `%TEMP%`).

- Исполняемый файл: `C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\tests\Pil.G1.Contracts.Tests\bin\Release\net10.0\Pil.G1.Contracts.Tests.exe` (без аргументов — все 33 группы).
- Окружение до старта процесса:
  - `SOLIDPILOT_DIAGNOSTICS_DIR=C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P864-PilG1-0a2837e4bad64a649377ec726de12c69`
  - `SOLIDPILOT_TEST_ISOLATION=1`
  - `SOLIDPILOT_DB_PATH=C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P864-PilG1-0a2837e4bad64a649377ec726de12c69\isolated-db\pre-runner.db`
- Перед запуском `PROCS_BEFORE_PILG1=0` (никаких живых процессов Host/Bridge/тестов).
- Результат: все 33 группы без единого FAIL (`NONZERO_GROUPS=0` — 0 строк `Group result` с ненулевым `Failed`), итоговая строка **`SUMMARY: Passed = 3363, Failed = 0, Total = 3363`**, **`ExitCode = 0`**, время `33926` мс (~33,9 с).
- Полный вывод сохранён в `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P864-Work\pilg1-full-p864.log`.
- Изолированные журналы прогона проверены: `host-diagnostics.log` — `470` строк от `10` разных PID писателей, `non5=0`, `nonUtc=0` (формат и метки времени прежние); `bridge-diagnostics.log` — `170` строк от `22` разных PID процессов Bridge, `non5=0`, `nonUtc=0` — многопроцессная запись и доставка строк в журналы работают как прежде.
- После всех тестов `LEFTOVER_PROCS=0` (ни одного оставшегося процесса Host, Bridge или тестов).

---

## 9. Изменённые файлы и краткое описание изменений

`SOURCE VERIFIED` Изменены **только три указанных в постановке исходных файла** логгеров. Тестовые материалы (внешние harness) созданы только в `%TEMP%` вне репозитория. Дополнительно создан локальный отчёт P-8.6.4 (§9 постановки).

| Файл | Статус Git | Краткое описание изменений |
| --- | --- | --- |
| `src/SolidPilot.ApplicationHost/Diagnostics/DiagnosticLogger.cs` | `M` (modified, unstaged) | Добавлены `SortedSet<long> OpenAttempts` (только открытые попытки) и `_lastRegisteredAttemptSeq`; регистрация попытки `RegisterAttempt` перенесена внутрь `lock(Sync)`. Поток `Write` после регистрации выполняет `RunRegisteredAttempt` с `try/finally` для гарантированного закрытия `Failure` при исключении. Все счётчики/минимумы исходов меняются только в едином `CompleteAttemptLocked` (через `OpenAttempts.Remove` — защита от двойного учёта). `FlushDiagnostics` ждёт исчезновения открытых попыток `<= attemptBoundary` под `lock(Sync)` и оценивает sticky минимумы под тем же lock (приоритет ошибок P-8.6.3 сохранён). Поле `Utf8NoBom` сделано не-`readonly` для изолированной рефлексивной инъекции ошибок в тестах |
| `integrations/solidworks/bridge/BridgeRelay.cs` (только класс `BridgeDiagnostics`) | `M` (modified, unstaged) | Аналогичный механизм `OpenAttempts`/`_lastRegisteredAttemptSeq`/`CompleteAttemptLocked` для `BridgeDiagnostics`: регистрация и граница `FlushPending` под одним `lock(Sync)`, единый метод закрытия попытки для DropNewest/writer/`finally`, `FlushPending` ждёт отсутствия открытых попыток в границе и возвращает `false` на таймауте при незавершённых попытках. Все вызовы `Write` в `BridgeRelay`, формат строк и точки `Program.cs` Bridge неизменны |
| `integrations/solidworks/addin/AddInPipeServer.cs` (только класс `AddInDiagnostics`) | `M` (modified, unstaged) | Идентичный механизм `OpenAttempts`/`CompleteAttemptLocked` для `AddInDiagnostics` (`net48`, C# `7.3`). Семантика `Ready`, pipe-сервер, метод `Stop` (с прежним drain `FlushPending(1500)`) и формат строк AddIn не менялись |
| `Report_P-8.6.4 — Flush Attempt Registration and Resolution Race Fix.md` | `??` (новый untracked локальный отчёт) | Этот отчёт — единственный новый файл в рабочей копии |

`git diff --stat` изменённых файлов кода: `3 files changed, 511 insertions(+), 291 deletions(-)`.

Проверка публичного API и контрактов (`SOURCE VERIFIED`):
- Публичные сигнатуры `DiagnosticLogger.Write`, `FlushDiagnostics(int)`, `CurrentLogPath`, `ResolveLogDirectory`, свойства счётчиков и enum `FlushDiagnosticsResult` (имена и числовые коды) **не изменены**; публичные типы `BridgeDiagnostics`/`AddInDiagnostics` — `internal` внутри своих сборок, их сигнатуры `Write`/`FlushPending`/`WriteConnectionEvent`/`WriteConnectionFinished` не изменены.
- `Contracts` и публичные PIL-контракты не затронуты: `git diff --quiet` по `src/SolidPilot.Contracts` пуст, по `.sln` и всем `.csproj` пуст (`FORBIDDEN_TRACKED_UNCHANGED=True`, `SLN_CSPROJ_UNCHANGED=True`).
- Изменение `readonly` на не-`readonly` касается только `private static UTF8Encoding Utf8NoBom` внутри классов логгеров — не является публичным или внутренним (`internal`) API.

---

## 10. Подтверждение соблюдения всех ограничений

`SOURCE VERIFIED` и `TEST VERIFIED` Все ограничения §5 и §8 постановки соблюдены:

| Ограничение | Фактическая проверка | Результат |
| --- | --- | --- |
| Production DB (`%LOCALAPPDATA%\SolidPilot\solidpilot.db`) и метаданные не тронуты | Ни ассистент, ни скрипты, ни harness не обращались к этому файлу вообще. В исходниках harness Grep подтвердил `0` ссылок на БД/Sqlite/`LocalApplicationData`; `SOLIDPILOT_DB_PATH` передавалась только внутрь папок `%TEMP%` (сами файлы БД логгером не используются и не создаются). В `Pil.G1` проверены `P8.6 ISOLATION OK` строки `SOLIDPILOT_DB_PATH` внутри изолированного каталога в `%TEMP%` | Соблюдено |
| P-8 DB (`C:\Users\v.belov\AppData\Local\SolidPilot-P8-Isolated\solidpilot.db`) не тронута | Ни одного обращения (включая проверку существования/метаданных); пути изоляции `Pil.G1` все в `%TEMP%` (`SolidPilot-P864-PilG1-…`) | Соблюдено |
| Credential Manager secrets не читались/не изменялись | Вызовов CM не было ни в командах ассистента, ни в тестовых harness (Grep подтвердил `0` `Cred*`), в `Pil.G1` секреты тестов — fake-бэкенды | Соблюдено |
| Пользовательские production logs не использовались для тестов и не изменялись | Все журналы тестов писались только в `SOLIDPILOT_DIAGNOSTICS_DIR` внутри `%TEMP%` с `SOLIDPILOT_TEST_ISOLATION=1`. Пользовательский `host-diagnostics.log` побайтово неизменен на всех точках: SHA-256 `6a2264521617fb3ed2b9aa1839cd159bb3dc3d97c3e6d9a40f760dfb2c6b4ab4`, размер `380592` байт (до, после всех трёх прогонов T8 и после полного `Pil.G1` — `FINAL_USER_LOG_OK=True` и `USER_LOG_CONFIRM` совпадают) | Соблюдено (`TEST VERIFIED` неизменность файла) |
| SOLIDWORKS / COM не запускались | SOLIDWORKS не запускался и не останавливался, COM не вызывался. Живой процесс `SLDWORKS.exe` пользователя оставался неизменным — `SLDWORKS_UNTOUCHED=1 PID=46428` | Соблюдено |
| Windows Registry не использовался | Ни чтения, ни записи реестра (Grep harness на `Registry` пуст в коде) | Соблюдено |
| Установленный AddIn и deployment package не обновлялись | Только контроль чтением хэшей: DLL установленной AddIn и `Contracts.dll` в `C:\Program Files\SolidPilot\Integration\` имеют прежние SHA-256 (`INSTALLED_ADDIN_UNCHANGED=True`); пакет `artifacts\package\SolidPilot` проходит манифест `PACKAGE_MANIFEST_OK=7/7` | Соблюдено (`TEST VERIFIED` неизменности файлов) |
| `Pil.G6`, P-9, Pairing/Authentication/Ready runtime не запускались | `Pil.G6` не запускался, P-9 и Pairing/Authentication/Ready runtime-сценарии не выполнялись | Соблюдено |
| Сохранена sticky historical failure semantics, категории и приоритет ошибок Host, форматы, события, env-изоляция, отдельные файлы, DropNewest, writer | Проверено по коду и исполнением: порядок проверки категорий в `EvaluateBoundaryLocked` точно тот же, что в P-8.6.3 (`WriteError` → `DirectoryUnavailable` → `MutexUnavailable` → `EventsDropped`); минимумы никогда не очищаются и не потребляются; 3 файла журналов и все `snake_case` имена событий прежние (`Pil.G1` 3363/3363, изолированные логи `non5=0`, 10 PID Host и 22 PID Bridge); bounded очередь `4096`/`2048` и DropNewest прежние; фоновый writer и bounded shutdown drain (`ProcessExit`, `Program.cs` Bridge `finally`, `AddInPipeServer.Stop`, `PilBridgeSession.TerminateSession`) неизменны | Соблюдено (`SOURCE VERIFIED` и `TEST VERIFIED`) |
| Блокировка не удерживается во время файлового I/O, `Flush` файла, ожидания writer или длительной обработки | Все `Directory.CreateDirectory`/`FileStream`/`Flush`/`WaitOne` mutex файла находятся в `WriteBatchToFile`, вызываемом из `WriterLoop` **вне** `lock(Sync)`. Все секции `lock(Sync)` содержат только операции `Queue`/`SortedSet`, инкременты и `Monitor.Wait`/`Pulse` (`Monitor.Wait` освобождает lock на время ожидания) | Соблюдено (`SOURCE VERIFIED`) |
| Отсутствие неограниченного накопления записей об исходах попыток | `OpenAttempts` содержит только **открытые** попытки и полностью пустеет после их завершения (проверено `OpenAttempts == 0` после потоков 90 000 событий и волн переполнения в T7); история хранится в фиксированном числе `long` минимумов (5–6 скалярных полей на весь процесс) | Соблюдено (`SOURCE VERIFIED` и `TEST VERIFIED`) |
| Git: никаких `commit`, `push`, `merge`, `rebase`, remote-мутаций и обращений к GitHub | `git rev-parse HEAD` до и после — `bf375d1052b6d630b0c83a903a8dd138a718b248` (неизменен), ветка `main`, `git diff --cached --stat` пуст. Локальных коммитов не создавалось. Все команды Git — только read-only (`status`, `diff`, `rev-parse`, `log`) | Соблюдено |
| Отчёт не публикуется | Отчёт записан только как локальный файл в рабочей копии | Соблюдено |

---

## 11. Остаточные риски и непроверенные сценарии

### 11.1. Остаточные риски

1. **Очень редкая выгрузка AppDomain / принудительный `ThreadAbortException` в окне из двух инструкций между `RegisterAttempt` и `RunRegisteredAttempt` (только `net48` AddIn):** в текущем `WriteRaw` вызов `RunRegisteredAttempt(attemptSeq, ...)` идёт сразу после `RegisterAttempt()` внутри одного внешнего `try`. Если поток `net48` будет искусственно прерван через `Thread.Abort` (при выгрузке AppDomain, которой у обычной AddIn SOLIDWORKS нет в штатной работе) строго внутри этой пары инструкций вызова до входа в тело `RunRegisteredAttempt`, его внутренний `finally` ещё не начал работать, и попытка могла бы остаться в `OpenAttempts`. Даже в этом гипотетическом случае логгер защищён от главного дефекта: `FlushPending` остаётся ограниченным по времени и вернёт `false` (неуспех) по истечении `timeout`, **никогда ложное `true`**. В штатном режиме без принудительного `Thread.Abort` инвариант закрытия `finally` работает на 100% зарегистрированных попыток (проверено T4). Публичный API и семантику мы ради гипотетического внешнего `Thread.Abort` не меняли.
2. **Занятость короткого монитора `lock(Sync)`:** регистрация попытки (`RegisterAttempt`) использует стандартный `lock (Sync)` без собственного миллисекундного таймаута (секция состоит из инкремента и `SortedSet.Add` — микросекунды, без файлового I/O, без ожидания mutex файла и без сна). При отсутствии зависания одного из потоков внутри секции ожидание этого lock — микросекунды. Сам `Flush` после захвата `lock(Sync)` и фиксации границы ожидает незакрытые попытки исключительно через `Monitor.Wait` с ограниченным `timeout` — даже если какой-то вызывающий поток навсегда зависнет в `Write` между регистрацией и закрытием попытки (пример искусственной вечной паузы), `Flush` корректно вернёт `Timeout`/`false` за `timeoutMilliseconds` (проверено в T1 на `120` мс) и не вернёт ложный `Success`.
3. **Объём `OpenAttempts` при зависшем потоке записи:** если внешний поток вызвал `Write` и навсегда завис между регистрацией попытки и входом в `TryEnqueueRegistered` (практически исключено — между ними нет внешних вызовов и ожиданий, только переход в метод `RunRegisteredAttempt`), его одна запись `attemptSeq` останется в `OpenAttempts` до конца жизни процесса и будет удерживать `Flush` (возвращающий `Timeout`/`false`) до своей границы. Это прямое следствие строгого требования «не возвращать `Success`, пока попытка в границе не получила исход» — для зависшей попытки безопаснее честный `Timeout`, чем ложный `Success`.

### 11.2. Непроверенные сценарии (`NOT VERIFIED` — фактически не запускались и не заявляются как `PASS`)

| № | Сценарий | Почему не исполнялся | Что проверено вместо этого |
| --- | --- | --- | --- |
| 1 | Вызов `FlushPending` в потоках реальной загруженной AddIn внутри процесса `SLDWORKS.exe` при реальной выгрузке/переактивации AddIn или вызове `AddInPipeServer.Stop` в живом SOLIDWORKS | Прямой запрет §8 постановки (SOLIDWORKS, COM, обновление установленного AddIn, живые сценарии) | `TEST VERIFIED` тот же реальный метод `AddInDiagnostics.FlushPending` на реальной `net48` сборке AddIn с инъекцией пауз/ошибок и параллельными вызовами во всех трёх прогонах; `SOURCE VERIFIED` сохранение прежнего drain-вызова в `AddInPipeServer.Stop` |
| 2 | Принудительный `ThreadAbortException` внутри минимального окна между двумя соседними вызовами методов в `WriteRaw` (`net48`) | Специальный прерыватель потоков с хирургической точностью инструкции не вводился; в .NET Core (`net10` Host/Bridge) `Thread.Abort` вообще не поддерживается | Риск описан в п.1 выше с сохранением безопасного исхода `Timeout`/`false` (не ложного `Success`); все исключения внутри рабочего тела попытки проверены T4 `TEST VERIFIED` |
| 3 | Реальное физическое переполнение накопителя (`ERROR_DISK_FULL`) на `fs.Write`/`fs.Flush` при параллельных `Flush` | Физический отказ диска не моделировался | Реальная ошибка ФС при создании пути каталога (`IOException` на пути-файле блокере) проверена в T5 и T6 на сотнях параллельных и повторных вызовов (`TEST VERIFIED`); путь исхода ошибки записи в `CompleteAttemptLocked` общий (`SOURCE VERIFIED`) |
| 4 | Запуск P-9, живого Authentication/Ready с реальной AddIn, Pairing и 120-секундного пассивного наблюдения | Запрещены постановкой §8 и требуют отдельного решения пользователя (а также отдельного разрешённого обновления пакета/AddIn, которые сейчас содержат прежний код) | Не выполнялось — следующий шаг только по отдельному решению пользователя |

---

После выполнения задачи останавливаюсь. P-9 не начинаю, никаких дополнительных изменений без отдельного согласования не выполняю. Отчёт оставлен только локально, коммитов и push нет.
