# Report P-6.2 — Controlled SOLIDWORKS AddIn Registration

**Итоговый статус этапа:** **РЕГИСТРАЦИЯ ВЫПОЛНЕНА И ПОДТВЕРЖДЕНА READ-ONLY ПРОВЕРКАМИ РЕЕСТРА — AddIn НЕ АКТИВИРОВАН И НЕ ЗАГРУЖЕН.**
- **Важно:** это подтверждение **только установки и записей реестра** (COM CLSID + SOLIDWORKS `Addins`). Успешная загрузка AddIn в процессе SOLIDWORKS и его появление в окне `Tools → Add-Ins…` на данный момент **не проверялись и не заявляются** — появление в списке проверяется только на следующем этапе P-6.3 после перезапуска SOLIDWORKS самим пользователем (без включения Active и Start Up).

---

## 1. Исходное состояние

Задание выполнялось в **два этапа контроля** — факт истории честно сохранён:

1. **Первая предварительная проверка (до изменений):** когда задание только началось, обязательная предпроверка §3.1 показала, что процесс `SLDWORKS.exe` на тот момент **не был запущен** (был открыт только вспомогательный процесс `sldworks_fs.exe` и сторонний `SolidworksExecution.exe`; ранее в P-6.1 работавший PID `15972` уже завершился между этапами). По правилу остановки §3.1/§10 выполнение тогда было остановлено **до любых изменений**: ни копирования файлов, ни `RegAsm`, ни записи в реестр. Об этом был зафиксирован промежуточный отчёт и направлено сообщение пользователю.
2. **Запуск SOLIDWORKS самим пользователем и продолжение (финальный путь выполнения):** пользователь сам запустил SOLIDWORKS и прислал указание **«Solidworks запущен»**. После этого выполнен повторный read-only предпроверочный контроль — все предпосылки §3.1, §3.2, §3.3 и §4 стали полностью выполненными, после чего шаги регистрации были выполнены в строгих границах §4–§8.

### Результаты финальной повторной предпроверки (непосредственно перед любыми изменениями)

| Предпроверка | Фактический результат | Статус |
|---|---|---|
| §3.1 Процесс `SLDWORKS.exe` запущен | Запущен ровно **1** процесс `SLDWORKS.exe`: **PID `33540`** (создан самим пользователем при StartTime `2026-12-30T18:54:33.3576296+03:00`), путь `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\sldworks.exe`, версия файла `27.5.1.0004`, разрядность **64-битная** (`IsWow64Process = False` — процесс не под WOW64). В процессе 514 модулей, модулей `*SolidPilot*` — **0**. Нами процесс не останавливался и не перезапускался | PASS |
| §3.2 Реестр — 4 целевых ключа `/reg:64` (те же 4 запроса, что в P-6.1) | Все **4** запроса вернули `ExitCode = 1` и `stderr` `Ошибка: Не удается найти указанный раздел или параметр в реестре.` при пустом `stdout` — ключи **отсутствуют** (не ошибка доступа; ошибок доступа вообще не было). Состояние реестра **полностью совпадает с P-6.1**. Дополнительно проверен `HKCR\CLSID\{CLSID}` `/reg:32` — тоже отсутствует (`ExitCode 1`) | PASS |
| §3.3 Сборка AddIn | Существует в исходном проверенном `bin\Release\net48`, **не пересобиралась** (в этой задаче `dotnet build`/`MSBuild` вообще не вызывались). Хэши обеих DLL **побайтово совпадают** с зафиксированными в принятом отчёте P-6.0 (проверенное происхождение из сборки текущего `main`, неоднозначности версии нет — `Version=1.0.0.0`, `Culture=neutral`, `PublicKeyToken=null`). В метаданных DLL есть точный CLSID и ProgID | PASS |
| §4 Постоянный каталог до установки | `C:\Program Files\SolidPilot` и `C:\Program Files\SolidPilot\Integration` **не существовали** — чистое место, ни старой версии, ни файлов, ни перезаписи. По реестру `CodeBase` на `SolidPilot\Integration` — **0 совпадений** (поиск `/f "SolidPilot\Integration" /d /s` в CLSID дал `Поиск завершен: найдено совпадений: 0.`) — ни одна существующая регистрация на этот путь не указывала | PASS |
| Права и Git | Текущий процесс уже имел права `IsAdmin = True` (пользователь `CUBY\v.belov`), обхода UAC или запросов повышения не производилось. Ветка `main`, локальный `HEAD` = `1675249f5605fcf969438f09dfeb0b90c8452c04` (`1675249 Report P-6.1` — коммит пользователя после P-6.1). Начальный `git status` чист (0 строк). GitHub/remote Git не вызывались | PASS |

Базовые read-only снимки для сравнения побочных эффектов сняты **непосредственно перед** нашими записями: полный вывод `HKLM\SOFTWARE\SolidWorks\Addins` (`/s /reg:64`, 10 исходных подключей), списки всех имён подключей `HKLM\SOFTWARE\Classes\CLSID` и `HKLM\SOFTWARE\Classes\Interface`, внешние метаданные `FileInfo` боевой БД (без её открытия) и список процессов SolidPilot/RegAsm. Эти снимки сохранены вне репозитория в `%LOCALAPPDATA%\Temp\sp-p62-logs\`.

---

## 2. Сведения о SOLIDWORKS и Windows

- **Операционная система:** Windows 64-битная (`Is64BitOperatingSystem = True`, `PROCESSOR_ARCHITECTURE` — `AMD64`); процесс выполнения команд — 64-битный (`Is64BitProcess = True`).
- **Пользователь и права:** `CUBY\v.belov`; в текущем токене процесса уже присутствовало членство администратора (`IsAdmin = True` через `WindowsPrincipal.IsInRole`). Никаких интерактивных окон UAC не открывалось и никаких обходов UAC не применялось.
- **SOLIDWORKS до регистрации (зафиксировано по §3.1):**
  - Процесс: `SLDWORKS.exe` — **1 экземпляр**.
  - **PID:** `33540` (именно этот PID остался работать и после регистрации — см. раздел 8).
  - **Путь к exe процесса:** `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\sldworks.exe`.
  - **Версия:** `27.5.1.0004` (`FileVersion` и `ProductVersion` — `27.5.1.0004`, линейка SOLIDWORKS 2019 SP5).
  - **Разрядность процесса:** **64-битная (native x64)** — подтверждено системным read-only вызовом `IsWow64Process` (`False`) и PE-заголовком файла (`Machine = 0x8664`, AMD64).
- **SOLIDWORKS после регистрации:** тот же процесс **PID `33540`** продолжает работать (повторная read-only проверка `Get-Process` после регистрации — 1 процесс, тот же PID `33540`, `0` загруженных модулей SolidPilot). Мы его не закрывали, не останавливали и не перезапускали. Windows не перезагружалась.

---

## 3. Использованные сборки и их SHA-256

Проект не пересобирался и исходники не менялись. Взята проверенная пара DLL из **одной** папки сборки (`ProjectReference` собрал их вместе) и скопирована только эта пара — никакие другие файлы не добавлялись (других runtime-зависимостей для загрузки AddIn не подтверждено: Interop-типы встроены `EmbedInteropTypes=true`, `netstandard` фасад доступен в GAC .NET 4.8, внешних NuGet DLL нет — обоснование проверено ещё в P-6.0, здесь скопированы ровно 2 файла согласно §4).

| Файл | Источник (до копирования) | SHA-256 источника | SHA-256 в целевом каталоге | Совпадение SHA-256 | Версия сборки (FullName) |
|---|---|---|---|---|---|
| `SolidPilot.Pil.SolidWorksAddIn.dll` | `C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\addin\bin\Release\net48\SolidPilot.Pil.SolidWorksAddIn.dll` | `ae7e2f6e87364e057ab5cc80efef680986b3bfaa98310a1590a1c0344a88c710` | `ae7e2f6e87364e057ab5cc80efef680986b3bfaa98310a1590a1c0344a88c710` | **Да (`True`)** — побайтово идентичны | `SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null` |
| `SolidPilot.Contracts.dll` | `C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\addin\bin\Release\net48\SolidPilot.Contracts.dll` (та же папка сборки AddIn — **не** из пакета Host) | `b9e67c45faa17d553bd3542724f980be9b40e3ff5be75dc311345b66a77560f6` | `b9e67c45faa17d553bd3542724f980be9b40e3ff5be75dc311345b66a77560f6` | **Да (`True`)** — побайтово идентичны | `SolidPilot.Contracts, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null` |

- Статус наличия и целостности обоих файлов в постоянном каталоге: **PASS** (`dst_exists = True` для обоих, размеры `89088` и `116224` байт, совпадают с исходными).
- Проверка версий скопированных сборок (`[Reflection.AssemblyName]::GetAssemblyName` по путям в `C:\Program Files\...` — только чтение метаданных, код сборки не исполнялся, `ExitCode = 0`): обе имеют `Version = 1.0.0.0`, `Culture = neutral`, `PublicKeyToken = null` — идентично исходным сборкам.

---

## 4. Фактический каталог установки

- **Фактически создан и использован каталог:** `C:\Program Files\SolidPilot\Integration` (создан с нуля через `os.makedirs(..., exist_ok=False)` — с предварительной проверкой, что путь ещё не существует; созданы новые подкаталоги `SolidPilot` и `Integration` внутри существующего `C:\Program Files`, никакие прежние файлы не перезаписывались).
- **Фактическое содержимое каталога после копирования (полный список):**
  1. `SolidPilot.Contracts.dll`
  2. `SolidPilot.Pil.SolidWorksAddIn.dll`
- Посторонних файлов в каталоге нет: ровно 2 целевых файла (`.pdb`, Interop DLL и любые другие файлы **не** копировались — других подтверждённых необходимых runtime-зависимостей не заявлялось).
- Источник `Contracts.dll` выбран правильно: из `integrations\solidworks\addin\bin\Release\net48\` (тот же build output, что и `AddIn.dll`), а не из пакета Host.

---

## 5. Выполненная команда RegAsm и результат

Перед запуском инструмент проверен: файл `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe` существует, PE `Machine = 0x8664` (64-битный исполняемый файл, `FileVersion` ранее проверен `4.8.9037.0`). 32-битный `RegAsm` не использовался, `/unregister`, `/tlb` и другие параметры **не использовались** — только `/codebase` ровно по §5.

**Точно выполненная команда (один запуск):**

```bat
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe "C:\Program Files\SolidPilot\Integration\SolidPilot.Pil.SolidWorksAddIn.dll" /codebase
```

Эквивалент вызова из §5 задания PowerShell: `& $RegAsm $Assembly /codebase` (`$RegAsm = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'`, `$Assembly = 'C:\Program Files\SolidPilot\Integration\SolidPilot.Pil.SolidWorksAddIn.dll'`). В массиве `argv` процесса переданы ровно 2 аргумента в указанном порядке: путь к сборке и `/codebase`.

- **Статус запуска:** **PASS** (код выхода 0, «Типы зарегистрированы успешно»; предупреждение `RA0000` проанализировано ниже и в разделе 10).

- **ExitCode:** `0`

**stdout:**

```text
Microsoft .NET Framework Assembly Registration Utility 4.8.9037.0
для Microsoft .NET Framework 4.8.9037.0
c Корпорация Майкрософт (Microsoft Corporation). Все права защищены.

Типы зарегистрированы успешно
```

**stderr:**

```text
RegAsm : warning RA0000 : Регистрация неподписанной сборки с использованием параметра /codebase может вызвать конфликт данной сборки с другими приложениями, которые могут быть установлены на том же компьютере. Параметр /codebase предназначен только для подписанных сборок. Присвойте сборке строгое имя и повторите регистрацию.
```

Перед переходом к записи ключа `AddIns` был выполнен read-only контроль результата `RegAsm` по ключам CLSID и ProgID (доказательство того, что предупреждение `RA0000` не помешало записи):

`C:\Windows\System32\reg.exe query "HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s /reg:64` (ExitCode `0`):

```text
HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}
    (по умолчанию)    REG_SZ    SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\Implemented Categories

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\Implemented Categories\{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\InprocServer32
    (по умолчанию)    REG_SZ    mscoree.dll
    ThreadingModel    REG_SZ    Both
    Class    REG_SZ    SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry
    Assembly    REG_SZ    SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null
    RuntimeVersion    REG_SZ    v4.0.30319
    CodeBase    REG_SZ    file:///C:/Program Files/SolidPilot/Integration/SolidPilot.Pil.SolidWorksAddIn.DLL

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\InprocServer32\1.0.0.0
    Class    REG_SZ    SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry
    Assembly    REG_SZ    SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null
    RuntimeVersion    REG_SZ    v4.0.30319
    CodeBase    REG_SZ    file:///C:/Program Files/SolidPilot/Integration/SolidPilot.Pil.SolidWorksAddIn.DLL

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\ProgId
    (по умолчанию)    REG_SZ    SolidPilot.SolidWorks.AddIn
```

`C:\Windows\System32\reg.exe query "HKCR\SolidPilot.SolidWorks.AddIn" /s /reg:64` (ExitCode `0`):

```text
HKEY_CLASSES_ROOT\SolidPilot.SolidWorks.AddIn
    (по умолчанию)    REG_SZ    SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry

HKEY_CLASSES_ROOT\SolidPilot.SolidWorks.AddIn\CLSID
    (по умолчанию)    REG_SZ    {C44D1D03-1DD1-4D2B-9C12-495F3E768E68}
```

---

## 6. Созданные записи реестра

### Что фактически создано (только один целевой ключ и три значения в нём)
- **Ключ:** `HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (именно `Addins` по тексту §6 и по фактическому существующему родительскому ключу машины; Windows Registry не чувствителен к регистру — ключ лежит внутри существующего `HKLM\SOFTWARE\SolidWorks\Addins` в 64-битном представлении, **не** в `WOW6432Node`).
- **Способ записи:** через `C:\Windows\System32\reg.exe add` с параметром `/reg:64` отдельным аргументом, **без `/f`** (перед записью выполнен дополнительный read-only `reg query` страж — подключа не было, `pre_add_key_guard_exit = 1`, поэтому перезаписи чужих данных невозможна).
- **Записанные значения — строго по таблице §6 задания (приоритет таблицы §6 перед старыми строками `_V1.md`):**

| Имя значения в реестре (фактическое отображение `reg query`) | Тип | Значение из задания | Фактически записано (проверено) | Статус |
|---|---|---|---|---|
| Значение по умолчанию (`(по умолчанию)` в русском выводе — параметр `/ve`) | `REG_DWORD` | `0` | `(по умолчанию) REG_DWORD 0x0` (`GetValue($null)` = `0`, `GetValueKind` = `DWord`) | PASS |
| `Title` | `REG_SZ` | `SolidPilot` | `Title REG_SZ SolidPilot` | PASS |
| `Description` | `REG_SZ` | `SolidPilot SOLIDWORKS Integration` | `Description REG_SZ SolidPilot SOLIDWORKS Integration` | PASS |

> Примечание о форме имени по умолчанию: в таблице §6 указано `(Default)`. В живой проверке машины (P-6.1 и повторная предпроверка перед записью) 9 из 10 существующих AddIn в этом ключе хранят это значение именно как **значение по умолчанию с пустым именем** (отображается `(по умолчанию)` в русской локали и `(Default)` в английской). Поэтому использован штатный параметр `reg add /ve` — в проверке тип/имя значения полностью совпадают с соседними надстройками. Содержательное имя в таблице §6 — то самое `Default` значение `0`, от него не отклонялся смысл и данные записи.

### Выполненные команды `reg.exe add` и их результат (все три `ExitCode = 0`)

**Команда (без `/f`, `/reg:64` отдельным аргументом):**

`C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /ve /t REG_DWORD /d 0 /reg:64`

- **ExitCode:** `0`

**stdout:**

```text
Операция успешно завершена.
```

**stderr:**

*(пусто)*

**Команда (без `/f`, `/reg:64` отдельным аргументом):**

`C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /v Title /t REG_SZ /d SolidPilot /reg:64`

- **ExitCode:** `0`

**stdout:**

```text
Операция успешно завершена.
```

**stderr:**

*(пусто)*

**Команда (без `/f`, `/reg:64` отдельным аргументом):**

`C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /v Description /t REG_SZ /d "SolidPilot SOLIDWORKS Integration" /reg:64`

- **ExitCode:** `0`

**stdout:**

```text
Операция успешно завершена.
```

**stderr:**

*(пусто)*

### Что НЕ создавалось и НЕ изменялось
- **`HKCU\Software\SolidWorks\AddInsStartup\{C44D1D03-...}` не создавался** — проверка `R4` подтверждает его отсутствие (`ExitCode = 1`, «Не удается найти указанный раздел...»). Ни в каком `AddInsStartup` мы ничего не писали.
- Другие ключи SOLIDWORKS и COM не создавались вручную и не редактировались. Стандартные подключи, которые сам штатный `RegAsm.exe` записал внутри **нашего же ключа CLSID** (проверены выводом `R1`):
  - `HKCR\CLSID\{C44D1D03-...}` → значение по умолчанию `SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry`;
  - подключ `Implemented Categories\{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}` (стандартная системная категория .NET COM-компонентов, записываемая `RegAsm` для managed классов — не SOLIDWORKS-специфичная и не посторонняя);
  - `InprocServer32` с подключом версии `1.0.0.0` и значениями `(по умолчанию) = mscoree.dll`, `ThreadingModel = Both`, `Class`, `Assembly`, `RuntimeVersion = v4.0.30319`, `CodeBase`;
  - `ProgId` подключ внутри нашего CLSID со значением `SolidPilot.SolidWorks.AddIn` и внешний ключ `HKCR\SolidPilot.SolidWorks.AddIn\CLSID` с нашим CLSID.
  Все перечисленное создано штатным `RegAsm.exe` строго для нашего CLSID/ProgID — сторонние `Interface` и сторонние `CLSID` ключи не появились (проверено сравнением списков подключей в разделе 8).

---

## 7. Read-only результаты проверки

После регистрации выполнены **только read-only** команды запросов (ни одна команда записи больше не вызывалась). Ниже — дословные результаты четырёх обязательных команд из §7 (с `$Clsid` раскрытым в полный GUID) и дополнительной проверки 32-битного вида:

**`reg query "HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s /reg:64`** — ExitCode `0`

- **ExitCode:** `0`

**stdout:**

```text

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}
    (по умолчанию)    REG_SZ    SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\Implemented Categories

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\Implemented Categories\{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\InprocServer32
    (по умолчанию)    REG_SZ    mscoree.dll
    ThreadingModel    REG_SZ    Both
    Class    REG_SZ    SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry
    Assembly    REG_SZ    SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null
    RuntimeVersion    REG_SZ    v4.0.30319
    CodeBase    REG_SZ    file:///C:/Program Files/SolidPilot/Integration/SolidPilot.Pil.SolidWorksAddIn.DLL

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\InprocServer32\1.0.0.0
    Class    REG_SZ    SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry
    Assembly    REG_SZ    SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null
    RuntimeVersion    REG_SZ    v4.0.30319
    CodeBase    REG_SZ    file:///C:/Program Files/SolidPilot/Integration/SolidPilot.Pil.SolidWorksAddIn.DLL

HKEY_CLASSES_ROOT\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\ProgId
    (по умолчанию)    REG_SZ    SolidPilot.SolidWorks.AddIn
```

**stderr:**

*(пусто)*

**`reg query "HKCR\SolidPilot.SolidWorks.AddIn" /s /reg:64`** — ExitCode `0`

- **ExitCode:** `0`

**stdout:**

```text

HKEY_CLASSES_ROOT\SolidPilot.SolidWorks.AddIn
    (по умолчанию)    REG_SZ    SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry

HKEY_CLASSES_ROOT\SolidPilot.SolidWorks.AddIn\CLSID
    (по умолчанию)    REG_SZ    {C44D1D03-1DD1-4D2B-9C12-495F3E768E68}
```

**stderr:**

*(пусто)*

**`reg query "HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s /reg:64`** — ExitCode `0`

- **ExitCode:** `0`

**stdout:**

```text

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}
    (по умолчанию)    REG_DWORD    0x0
    Title    REG_SZ    SolidPilot
    Description    REG_SZ    SolidPilot SOLIDWORKS Integration
```

**stderr:**

*(пусто)*

**`reg query "HKCU\Software\SolidWorks\AddInsStartup\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s /reg:64` (подключ обязан отсутствовать)** — ExitCode `1`

- **ExitCode:** `1`

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

**Дополнительный контроль 32-битного вида: `reg query "HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s /reg:32` (наш CLSID не должен попасть в 32-битное представление)** — ExitCode `1`

- **ExitCode:** `1`

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

### Независимая перекрёстная read-only проверка через PowerShell `RegistryKey.OpenBaseKey` (без `reg.exe`)

Проверены реальные объекты реестра через `OpenSubKey(path, $false)` (открытие только на чтение) и чтение типизированных значений (`GetValue` / `GetValueKind`) — дословный вывод с `ExitCode = 0` самого PowerShell процесса:

```text
CLSID exists=True

InprocDefault=mscoree.dll

Class=SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry

Assembly=SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null

RuntimeVersion=v4.0.30319

CodeBase=file:///C:/Program Files/SolidPilot/Integration/SolidPilot.Pil.SolidWorksAddIn.DLL

ThreadingModel=Both

ProgID_CLSID={C44D1D03-1DD1-4D2B-9C12-495F3E768E68}

Title=SolidPilot

Description=SolidPilot SOLIDWORKS Integration

DefaultVal=0 Kind=DWord

AddInsStartup exists=False
```

### Оценка по 8 критериям §7 задания (двумя независимыми методами — `reg query` и PowerShell `GetValue`)

| № | Критерий §7 | Фактически подтвержденное значение | Статус |
|---|---|---|---|
| 1 | CLSID существует | `HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` существует (`R1` `ExitCode 0`; PowerShell `CLSID exists=True`) | PASS |
| 2 | `InprocServer32` указывает на корректный COM runtime host | Значение по умолчанию `InprocServer32` = **`mscoree.dll`** (штатный .NET COM host для CLR `v4.0.30319`), `ThreadingModel = Both`, `Class = SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry`, `Assembly = SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null`, `RuntimeVersion = v4.0.30319` (`R1`/`R5`, `InprocDefault=mscoree.dll`). Отдельно проверено: дополнительно создался штатный подключ версии `InprocServer32\1.0.0.0` с теми же значениями `Assembly`/`Class`/`RuntimeVersion`/`CodeBase` — стандартное поведение `RegAsm` для versioned assembly | PASS |
| 3 | `CodeBase` указывает на фактический путь к `SolidPilot.Pil.SolidWorksAddIn.dll` | `CodeBase = file:///C:/Program Files/SolidPilot/Integration/SolidPilot.Pil.SolidWorksAddIn.DLL` — указывает на наш постоянный каталог и нашу DLL. Файл по этому URI **существует на диске** (проверено `os.path.isfile` = `True`; NTFS нечувствительна к регистру расширения `.DLL`/`.dll`) | PASS |
| 4 | ProgID соответствует ожидаемому CLSID | `HKCR\SolidPilot.SolidWorks.AddIn\CLSID` (значение по умолчанию) = **`{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}`** — побуквенно совпадает с ожидаемым CLSID (`R2` `ExitCode 0`, `ProgID_CLSID={C44D1D03-...}`) | PASS |
| 5 | SOLIDWORKS AddIns key существует | `HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` существует в **64-битном** представлении (`R3` `ExitCode 0`, `HKLM\...\Addins` увеличился с 10 до 11 подключей). В 32-битном `WOW6432Node\...\Addins` ветки как не было, так и нет (`R8` `ExitCode 1`) — наша регистрация не создала 32-битных ключей | PASS |
| 6 | `Title` и `Description` корректны | `Title = SolidPilot` (`REG_SZ`), `Description = SolidPilot SOLIDWORKS Integration` (`REG_SZ`) — дословно по таблице §6 | PASS |
| 7 | Default `REG_DWORD` равен `0` | Значение по умолчанию (`(по умолчанию)`): `REG_DWORD 0x0` (`DefaultVal=0`, `Kind=DWord`) | PASS |
| 8 | `AddInsStartup` entry отсутствует | `HKCU\Software\SolidWorks\AddInsStartup\{C44D1D03-...}` отсутствует (`R4` `ExitCode = 1`, `stderr` «Не удается найти указанный раздел или параметр в реестре.»; PowerShell `AddInsStartup exists=False`) — не создано и автозапуск не включён | PASS |

**Явное ограничение вывода (§7):** по результатам этих проверок подтверждена **только установка и регистрация в реестре** (этап 1 COM-класс и этап 2 ключ SOLIDWORKS AddIns). Успешная загрузка AddIn в процессе SOLIDWORKS, появление строки в окне `Tools → Add-Ins…` и вызов `ConnectToSW` **не утверждаются** — они проверяются только в отдельном этапе P-6.3 после перезапуска SOLIDWORKS самим пользователем.

---

## 8. Подтверждение отсутствия побочных действий и отсутствия активации AddIn

Проверено фактическими read-only сравнениями снимков «непосредственно до» и «после» наших шагов:

| Пункт проверки §8 / §2 | Фактический результат | Статус |
|---|---|---|
| **SOLIDWORKS продолжает работать с исходным PID** | Процесс `SLDWORKS.exe` — **1 экземпляр**, **PID `33540`** — ровно тот же PID, который пользователь запустил до нашей регистрации (проверено до и после). Процесс нами не останавливался, не закрывался и не перезапускался | PASS |
| **SolidPilot AddIn НЕ активировался и НЕ загружен в SOLIDWORKS** | В процессе PID `33540` после регистрации прочитан список модулей через read-only `Process.Modules`: количество модулей с именем `*SolidPilot*` = **`0`** (`sw_sp_modules_loaded = 0`). AddIn не загружен и `ConnectToSW` не вызывался. Причины незагрузки: текущий SOLIDWORKS стартовал до регистрации (его проверка реестра на старте уже позади), а параметр `Default = 0` означает отсутствие автозагрузки и мы не нажимали Active / Start Up | PASS |
| **Windows Credential Manager НЕ использовался** | Мы не вызывали ни одного API Credential Manager (`CredRead`/`CredWrite`/`CredDelete`) и не запускали код AddIn (который при активации обратился бы к CM). `RegAsm.exe` без атрибутов `[ComRegisterFunction]` (в нашей DLL их нет) исполняет только штатную регистрацию метаданных и не вызывает `ConnectToSW`/`ConnectCore`. Никакие проверки самого хранилища CM при этом не производились (даже чтение CM запрещено §2) | PASS |
| **Pairing НЕ запускался** | Никакие вызовы Pairing, provisioning или candidate-контуров не выполнялись; соответствующие процессы и код AddIn не запускались | PASS |
| **Bridge НЕ запускался** | Ни `BridgeProcessController`, ни внешний `SolidPilot.Pil.Bridge.exe`, ни `ApplicationHost.exe` нами не запускались. Число процессов с именем `SolidPilot*` в системе после всех шагов = **`0`** (`SP_PROCS=0`, до начала регистрации тоже было `0`). Сборка Bridge и `dotnet publish` не выполнялись | PASS |
| **Production SQLite DB НЕ затрагивалась** | Боевой файл SQLite не открывался. Сверены только внешние метаданные `FileInfo`: непосредственно до наших шагов — `Exists=True, Length=45056, LastWriteTimeUtc=2026-12-30T11:41:23.6327471Z`; после всех шагов — `Exists=True, Length=45056, LastWriteTimeUtc=2026-12-30T11:41:23.6327471Z` — **полное совпадение** | PASS |
| **Посторонние COM и SOLIDWORKS AddIns НЕ изменялись** | Сравнение полных списков подключей `HKLM\SOFTWARE\Classes\CLSID` до и после: добавлено **ровно 1** имя — `{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (наш CLSID), удалено **0** (`clsid_added_names` только наш, `clsid_removed_names = []`). Сравнение списков подключей `HKLM\SOFTWARE\Classes\Interface` до и после: добавлено **0**, удалено **0** (`interface_added_names = []`, `interface_removed_names = []`). В `HKLM\SOFTWARE\SolidWorks\Addins` количество подключей изменилось строго с **10 до 11**: единственный новый подключ — наш `{C44D1D03-...}`, ни одного исходного подключа не пропало (`addins_missing_subkeys = []`), значения всех 10 исходных AddIn в повторном `reg query /s` **не изменились** (`original_10_addins_values_unchanged = true`), все 10 других ключей открываются для чтения (`OTHER_ADDINS_ENUM_OK_COUNT=10`) | PASS |
| **Отсутствие записей в 32-битном реестре (WOW6432Node)** | `HKCR\CLSID\{наш CLSID}` `/reg:32` — отсутствует (`R6` `ExitCode 1`); `HKLM\SOFTWARE\SolidWorks\Addins` `/reg:32` — вся ветка в WOW6432Node по-прежнему не существует (`R8` `ExitCode 1`) | PASS |
| **Оставшихся процессов RegAsm или SolidPilot нет** | Количество процессов `RegAsm` после завершения = **`0`** (`REGASM_PROCS=0`), процессов с именем `SolidPilot*` = `0` | PASS |
| **Исходники, проекты, NuGet, конфигурация и Git не изменялись** | Ветка `main`, локальный `HEAD` без изменений = **`1675249f5605fcf969438f09dfeb0b90c8452c04`** (`1675249 Report P-6.1`). `git diff` пуст (0 изменённых tracked-файлов, ни staged, ни unstaged). В рабочей копии нет новых файлов, кроме самого этого отчёта `Report_P-6.2`. Пересборки и команд `dotnet`/`MSBuild` не было. Git `commit`/`push`/`merge`/`rebase` и любые remote/GitHub операции не выполнялись | PASS |

---

## 9. Подтверждение отсутствия обращения к Credential Manager

- Подтверждаю прямо: **в ходе P-6.2 ассистентом не выполнено ни одного обращения к Windows Credential Manager** (ни чтения существующих записей, ни создания/записи `AdapterIdentity` или `AdapterSecret`, ни удаления, ни проверки `KIMI`-ключа).
- Доказательная база этого подтверждения:
  1. Наши команды выполнялись исключительно как: read-only файловые проверки (`hashlib`/`GetAssemblyName` метаданных), копирование двух DLL в новую папку через `shutil.copy2`, один запуск системного `RegAsm.exe` с `/codebase`, три команды `reg.exe add` ровно по одному ключу HKLM и read-only запросы `reg.exe query` / `OpenSubKey(..., false)` / `FileInfo` / `Process.Modules`. Ни один из этих вызовов не использует API Credential Manager.
  2. Единственное место в коде, где запускается CM-bootstrap identity (`AddInIdentityBootstrap` из `ConnectCore`), вызывается только при загрузке AddIn (`ConnectToSW`). Факт загрузки AddIn опровергнут объективным read-only свидетельством: **в процессе SOLIDWORKS PID `33540` загружено `0` модулей SolidPilot** (`Process.Modules`), DLL в него не загружалась, и ключ `HKCU\Software\SolidWorks\AddInsStartup\{CLSID}` не создан (SOLIDWORKS не получал сигнала на старт надстройки).

---

## 10. Перечень отклонений, предупреждений и ограничений

### 10.1. Предупреждения инструментов (дословно и оценка)
1. **`RegAsm.exe` — `stderr` предупреждение `RA0000` (единственное выданное предупреждение):**
   ```text
   RegAsm : warning RA0000 : Регистрация неподписанной сборки с использованием параметра /codebase может вызвать конфликт данной сборки с другими приложениями, которые могут быть установлены на том же компьютере. Параметр /codebase предназначен только для подписанных сборок. Присвойте сборке строгое имя и повторите регистрацию.
   ```
   - **Почему выполнение продолжено после этого предупреждения (по смыслу §5):** §5 разрешает переход дальше только если предупреждения «могут повлиять на регистрацию». `RA0000` относится к **предупреждению о неподписанной сборке с `/codebase`**: он предупреждает о потенциальном конфликте разделения сборки по имени с другими приложениями при отсутствии строгого имени, но **не сообщает об ошибке или неполноте записи регистрации**. Здесь же `/codebase` прямо предписан командой §5, а сборка с `PublicKeyToken=null` (без строгого имени) — существующая сборка, которую задание запрещает пересобирать или менять без отдельного согласования. Доказательство того, что регистрация фактически прошла полностью, получено **до** перехода к шагу §6: `RegAsm` вернул `ExitCode = 0` и `Типы зарегистрированы успешно`, а немедленный read-only `reg query` показал все ключи `InprocServer32` (с `CodeBase` на целевую DLL), версию `1.0.0.0` и `ProgId`. После успешного анализа предупреждение включено в отчёт и не скрыто.
   - **Ограничение, связанное с этим предупреждением:** сборка без строгого имени при `/codebase` не подлежит проверке подписи при загрузке и потенциально уязвима к концептуальным конфликтам с одинаково названными сборками в другом пути. На машине других копий `SolidPilot.Pil.SolidWorksAddIn.dll` с иной регистрацией нет (до нас CLSID и `CodeBase` в реестре отсутствовали — 0 совпадений поиска). Менять подпись/строгое имя в рамках P-6.2 не разрешено.

### 10.2. Отклонения и особенности в ходе выполнения
- **Первая предпроверка остановилась из-за закрытого `SLDWORKS.exe`:** как подробно описано в разделе 1, до начала регистрации процесс `SLDWORKS.exe` был закрыт (условие §3.1 на тот момент не выполнялось). Изменений тогда сделано не было, остановка прошла чисто. После того как пользователь сам запустил SOLIDWORKS (`PID 33540`) и прислал указание «Solidworks запущен», предпроверка прошла и выполнена контролируемая регистрация без перезапуска процесса пользователя.
- **Коммит `HEAD` между задачами изменился пользователем** на `1675249` (коммит отчёта P-6.1) — исходники и хэши DLL с проверенного билда не менялись.
- **Внешние метаданные боевого SQLite файла** перед стартом P-6.2 уже отличались от ранних этапов (`Length = 45056` вместо `36864`, `LastWriteTimeUtc = 2026-12-30T11:41:23.6327471Z`) — они изменились до старта нашей задачи и **внутри P-6.2 не менялись вообще** (до и после наших действий значения побайтово одинаковы).
- **Косметическая деталь в строке `CodeBase`:** `RegAsm` записал URI `file:///C:/Program Files/SolidPilot/Integration/SolidPilot.Pil.SolidWorksAddIn.DLL` с расширением `.DLL` в верхнем регистре и прямыми слешами URI. Это штатный формат записи `RegAsm` на Windows; Windows/NTFS не чувствительна к регистру и `Test-Path`/проверка существования файла подтверждают, что путь указывает точно на скопированный файл.
- **Значение по умолчанию в ключе `Addins` (`Default`)**: записано через `/ve` как значение по умолчанию с пустым именем (отображается `(по умолчанию)` `REG_DWORD 0x0`), что совпадает с 9 из 10 существующих надстроек на этой машине и со смыслом значения `Default` из таблицы §6 (строка `Title` и `Description` введены строго по таблице §6: `SolidPilot` и `SolidPilot SOLIDWORKS Integration`).
- **Подключ `Implemented Categories\{62C8FE65-...}` и версионный подключ `InprocServer32\1.0.0.0`** под нашим ключом CLSID созданы самим штатным `RegAsm.exe` (не ручным `reg add`) — зафиксированы явно, никаких посторонних ключей или `Interface` они не затронули.

### 10.3. Ограничения проверки (что НЕ проверено и не утверждается)
- **Появление строки `SolidPilot` в окне `Tools → Add-Ins…` сейчас:** **НЕ проверено** и **не заявляется как проверенное**. Текущий открытый процесс SOLIDWORKS (PID `33540`) запущен **до** регистрации; мы не обращались к его интерфейсу и не перезапускали его (по прямым запретам §2 и §8). Мы доказали наличие правильного ключа `HKLM\SOFTWARE\SolidWorks\Addins\{CLSID}` в 64-битном реестре — этого достаточно для построения списка при следующем чтении SOLIDWORKS, но визуальное появление строки проверит только пользователь в следующем этапе P-6.3.
- **Работоспособность `ConnectToSW`, загрузки CLR/сборок и сборки `Contracts.dll` внутри процесса SOLIDWORKS:** **не проверялась** — AddIn вообще не загружался (0 модулей SolidPilot в процессе SW). Регистрация в реестре не доказывает успешную активацию в COM/CLR внутри SW2019.
- **Работоспособность последующего Pairing / CM / Bridge / IPC:** не проверялась и не выполнялась — это совершенно отдельный этап со своим согласованием.

---

### Точка остановки и инструкция для следующего этапа P-6.3 (выполняется ТОЛЬКО самим пользователем позже)

На этом **P-6.2 полностью остановлен**. P-6.3, активация AddIn, CM bootstrap, Bridge и Pairing **не выполняются** и не начинаются без отдельного согласования пользователя.

Когда вы будете готовы перейти к проверке списка Add-Ins (этап P-6.3 в его визуальной/ручной части — самостоятельно вами), порядок строго такой:

1. **Сохраните все открытые документы в SOLIDWORKS** штатным образом (для исключения потери несохранённых изменений).
2. **Сами закройте SOLIDWORKS** через меню `File → Exit` (штатно, не через `taskkill`) и дождитесь полного завершения процесса `SLDWORKS.exe` (PID `33540` должен исчезнуть из списка процессов).
3. **Сами запустите SOLIDWORKS 2019 заново** обычным способом (под своей обычной учётной записью, не «От имени администратора»).
4. Откройте меню **Tools → Add-Ins…** (в русской локали «Инструменты → Надстройки…») и проверьте наличие строки **`SolidPilot`** (именно значение `Title` из таблицы §6; описание в диалоге — `SolidPilot SOLIDWORKS Integration`).
5. **КРИТИЧЕСКАЯ ГРАНИЦА — НЕ нажимайте и НЕ включайте флажки `Active` и `Start Up`** (оба столбца оставьте снятыми для SolidPilot). Нажмите «Отмена»/«Cancel» или просто закройте окно диалога без изменения флажков, чтобы AddIn **остался неактивным** и не запустил `ConnectToSW`/CM bootstrap.
6. Результат (видна ли строка `SolidPilot` и что оба флажка выключены) передайте пользователю/в следующее задание вместе с отдельным решением — переход к каким-либо действиям включения или Pairing только по отдельному согласованию.
