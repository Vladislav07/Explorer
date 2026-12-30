# Report P-6.1 — Read-Only SOLIDWORKS AddIn Registry Verification

## 1. Цель и границы проверки

**Цель:** независимая read-only проверка реестра Windows на рабочей машине с установленным и запущенным SOLIDWORKS 2019 для установления фактического состояния регистрации SolidPilot SOLIDWORKS AddIn (`ProgID = SolidPilot.SolidWorks.AddIn`, `CLSID = {C44D1D03-1DD1-4D2B-9C12-495F3E768E68}`, сборка `SolidPilot.Pil.SolidWorksAddIn.dll`). Сопоставление выполнено с исходниками AddIn в `main` и предыдущим отчётом `Report_P-6.0 — Read-Only SOLIDWORKS AddIn Registration Inspection.md` (присутствует в рабочей копии и закоммичен пользователем в `64e54f7 P-6.0_Report`).

**Git и репозиторий (только локальная копия):**
- Ветка: `main`.
- Исходный `HEAD` (на старте и после выполнения проверок): `64e54f7455655920f2747b86b8f1a60ebc30b1d9` (`64e54f7 P-6.0_Report`, коммит пользователя).
- Исходное `git status --short --untracked-files=all`: **пусто (0 строк — рабочее дерево чистое)**.
- Строка `Repository: https://github.com/Vladislav07/Explorer.git` из задания использовалась только как указание имени репозитория: согласно правилу абсолютной GitHub-изоляции `CLAUDE.md` §2 и запрету remote-операций доступ к GitHub/remote Git не выполнялся, URL не проверялся, fetch/pull/push/remote-команды не вызывались. Работа шла исключительно в локальной рабочей копии `C:\Users\v.belov\source_work\SwPilot\work`.

**Полученное разрешение и строгие границы:**
- Получено явное разрешение задачи **на только чтение реестра** через `reg.exe query` (с явными флагами `/reg:64` и `/reg:32`, передаваемыми отдельными аргументами) и через read-only API PowerShell Registry (`RegistryKey.OpenBaseKey(..., Registry64/Registry32)` и `OpenSubKey(path, writable: false)`).
- **Не выполнялось ни одной записи в реестр** (`New-Item`, `New-ItemProperty`, `Set-Item`, `Set-ItemProperty`, `Remove-Item` по реестру, `Remove-ItemProperty`, `reg add`, `reg delete`, `reg import` — 0 вызовов).
- **Не запускался `RegAsm.exe`** с какими-либо параметрами. Не выполнялась регистрация/перерегистрация COM, установка или создание файлов установки AddIn, installer или deployment-скрипт.
- **Не останавливался и не перезапускался SOLIDWORKS**; Windows не перезагружалась; SolidPilot AddIn не запускался и не активировался; не использовались COM-вызовы к SOLIDWORKS.
- **Не обращались к Windows Credential Manager**, Pairing, Bridge, IPC SolidPilot и production SQLite DB (боевую БД не открывали даже для чтения метаданных в этой задаче — она в проверку реестра не входит).
- Не изменялись исходники, `.csproj`, `.sln`, NuGet, конфигурации и скрипты. Не выполнялись Git `commit`, `push`, `merge`, `rebase` и любые изменения удалённого репозитория. Повышение прав (UAC/администратор) не запрашивалось и не обходилось: все read-only запросы выполнились от обычного процесса PowerShell/пользователя без единой ошибки доступа.

---

## 2. Конфигурация рабочей машины

Проверено read-only средствами (BCL .NET без реестра для разрядности ОС/процесса, read-only системный вызов `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `IsWow64Process` + `CloseHandle`, PE-заголовок и `FileVersionInfo` исполняемого файла):

- **ОС Windows — разрядность:** 64-битная (`[Environment]::Is64BitOperatingSystem = True`, переменная `PROCESSOR_ARCHITECTURE = AMD64`).
- **Процесс выполнения проверок PowerShell:** 64-битный (`[Environment]::Is64BitProcess = True`), путь `C:\Windows\System32\reg.exe` существует. Дополнительно все команды `reg.exe` вызывались с **явными** аргументами `/reg:64` или `/reg:32` — поэтому результат не зависел от разрядности родительского процесса и не смешивал представления. Повторная перекрёстная проверка выполнялась через `Microsoft.Win32.RegistryView.Registry64` и `RegistryView.Registry32` с явным указанием hive (`LocalMachine`/`CurrentUser`).
- **Запущенный процесс SOLIDWORKS:**
  - Единственный запущенный процесс `SLDWORKS.exe`: **PID `15972`**, StartTime **`2026-12-30T16:43:59`** (процесс уже был запущен до старта P-6.1; мы его не трогали).
  - Путь к исполняемому файлу процесса (из `Get-Process -Name SLDWORKS` в P-6.0 для этого PID): `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\sldworks.exe` (файл `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe`).
  - **Разрядность процесса — 64-битная (native x64):** `IsWow64Process(hProcess, &val)` для PID 15972 вернул успех и `val = False` (`is_wow64_process: false` → процесс не работает под WOW64, т.е. является 64-битным). Дополнительно PE-заголовок файла: `Machine = 0x8664` (`AMD64`). Вывод о разрядности сделан только после независимого подтверждения x64 — без каких-либо предположений о 32-битной регистрации.
  - **Версия SOLIDWORKS без COM API:** `FileVersion = 27.5.1.0004`, `ProductVersion = 27.5.1.0004` (SOLIDWORKS 2019 SP5 линейка 27.5.1). Время последней записи файла `SLDWORKS.exe` на диске — `2020-09-17T21:28:58 UTC`, что старше времени запуска процесса (`2026-12-30T16:43:59`) — файл с этой версией и был запущен (версия файла соответствует работающему процессу, обновления файла после старта не было).
  - `SLDWORKS.exe` PE header прочитан напрямую как байты файла, никаких обращений к COM API SOLIDWORKS не выполнялось.

---

## 3. Все проверенные пути реестра

Ниже сводный реестр всех проверенных путей с явным указанием представления (`Registry64` или `Registry32`). Коды `Q01`–`Q19` соответствуют точным командам и дословному выводу в разделе 4.

| Представление | Hive и путь | ID команды | Статус результата |
|---|---|---|---|
| `Registry64` (`/reg:64`) | `HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (`/s`) | Q01 | Ключ отсутствует (exit 1, сообщение «не найден») |
| `Registry64` (`/reg:64`) | `HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\InprocServer32` | Q02 | Подраздел отсутствует (exit 1, «не найден») |
| `Registry32` (`/reg:32`) | `HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (`/s`) | Q03 | Ключ отсутствует в 32-битном представлении (exit 1, «не найден») |
| `Registry64` (`/reg:64`) | `HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (`/s`) | Q04 | В машинном (HKLM) 64-битном представлении отсутствует (exit 1) |
| `Registry32` (`/reg:32`) | `HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (`/s`) | Q05 | В машинном (HKLM) 32-битном представлении отсутствует (exit 1) |
| `Registry64` (`/reg:64`) | `HKCU\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (`/s`) | Q06 | В пользовательском (HKCU) представлении отсутствует (exit 1) — проверено отдельно от `HKCR`, чтобы исключить скрытую per-user регистрацию |
| `Registry64` (`/reg:64`) | `HKCR\SolidPilot.SolidWorks.AddIn` (`/s`) | Q07 | ProgID отсутствует в 64 (exit 1) |
| `Registry32` (`/reg:32`) | `HKCR\SolidPilot.SolidWorks.AddIn` (`/s`) | Q08 | ProgID отсутствует в 32 (exit 1) |
| `Registry64` (`/reg:64`) | `HKLM\SOFTWARE\Classes\SolidPilot.SolidWorks.AddIn` (`/s`) | Q09 | Машинный ключ ProgID отсутствует (exit 1) |
| `Registry64` (`/reg:64`) | `HKLM\SOFTWARE\SolidWorks\Addins` (`/s`) | Q10 | Родительский ключ существует: 10 подключей AddIn, нашего CLSID среди них нет (exit 0) |
| `Registry64` (`/reg:64`) | `HKCU\Software\SolidWorks\AddInsStartup` (`/s`) | Q11 | Родительский ключ существует: 25 подключей, нашего CLSID среди них нет (exit 0) |
| `Registry32` (`/reg:32`) | `HKLM\SOFTWARE\SolidWorks\Addins` (`/s`) | Q12 | В 32-битном представлении `HKLM\SOFTWARE\WOW6432Node\SolidWorks\Addins` **не существует** (exit 1, «не найден») — явный контраст с 64-битной веткой Q10 |
| `Registry32` (`/reg:32`) | `HKCU\Software\SolidWorks\AddInsStartup` (`/s`) | Q13 | `stdout` побайтово совпадает с `/reg:64` (ветка `HKCU\Software` не разделена WOW64 — 25 тех же подключей, нашего CLSID нет; exit 0) |
| `Registry64` (`/reg:64`) | `HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (точечный) | Q14 | Отсутствует (exit 1, «не найден») |
| `Registry32` (`/reg:32`) | `HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (точечный) | Q15 | Отсутствует (exit 1, «не найден») |
| `Registry64` (`/reg:64`) | `HKCU\Software\SolidWorks\AddInsStartup\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (точечный) | Q16 | Отсутствует (exit 1, «не найден») |
| `Registry32` (`/reg:32`) | `HKCU\Software\SolidWorks\AddInsStartup\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (точечный) | Q17 | Отсутствует (exit 1, «не найден») |
| `Registry64` (`/reg:64`) | Обратный поиск `HKCR\CLSID` `/f "SolidPilot.SolidWorks.AddIn"` `/s` | Q18 | 0 совпадений (`Поиск завершен: найдено совпадений: 0.`, exit 1, `stderr` пуст) |
| `Registry32` (`/reg:32`) | Обратный поиск `HKCR\CLSID` `/f "SolidPilot.SolidWorks.AddIn"` `/s` | Q19 | 0 совпадений в 32-битном представлении (тот же формат вывода, exit 1, `stderr` пуст) |

Дополнительная независимая read-only перекрёстная проверка PowerShell API (другой механизм чтения, не `reg.exe`):
- Вызовы `[Microsoft.Win32.RegistryKey]::OpenBaseKey(hive, view)` с `RegistryView.Registry64`/`Registry32` и `OpenSubKey(path, $false)` (второй параметр `writable = false` — открытие строго на чтение) для 8 путей: `HKLM` 64 и 32 `Classes\CLSID\{наш CLSID}`, `HKCU` 64 и 32 `Classes\CLSID\{наш CLSID}`, `HKLM` 64 и 32 `SolidWorks\Addins\{наш CLSID}`, `HKCU` 64 и 32 `Software\SolidWorks\AddInsStartup\{наш CLSID}`.
- Все **8 из 8** вернули: **`ABSENT (OpenSubKey returned null, no exception)`** — то есть путь достоверно не существует и при этом **не было исключения `SecurityException`/`UnauthorizedAccessException`** (проверка метода возврата null без ошибки отличает реальное отсутствие от недостаточности прав). Полный дословный вывод перекрёстной проверки приведён в конце раздела 4. (Промежуточная первая попытка кроссчека, в которой часть путей собиралась выражением `... + $cls` внутри массива `@(...)` с приоритетом запятой над `+`, отброшена и повторена с заранее вычисленными переменными путей — в отчёте учитывается только корректный прогон с 8 полными путями.)

---

## 4. Фактические результаты команд

Ниже каждая команда приведена **дословно** вместе с точной командной строкой (все аргументы переданы отдельно), её фактическим `ExitCode`, содержимым `stdout` и содержимым `stderr` (пустые потоки помечены явно). Вывод `reg.exe` декодирован в `cp866` (OEM русской консоли Windows). Полные сырые результаты также сохранены вне репозитория в `%LOCALAPPDATA%\Temp\sp-p61-logs\reg-results.json`.

#### Q01_CLSID_HKCR_64_s — HKCR CLSID ключ (`/s`) (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s "/reg:64"

```



**ExitCode:** `1` | **Время выполнения:** 0.011 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q02_CLSID_Inproc_64 — HKCR InprocServer32 (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\InprocServer32" "/reg:64"

```



**ExitCode:** `1` | **Время выполнения:** 0.006 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q03_CLSID_HKCR_32_s — HKCR CLSID ключ (`/s`) (`/reg:32`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s "/reg:32"

```



**ExitCode:** `1` | **Время выполнения:** 0.005 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q04_CLSID_HKLM_64_s — HKLM Classes CLSID (`/s`) (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s "/reg:64"

```



**ExitCode:** `1` | **Время выполнения:** 0.006 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q05_CLSID_HKLM_32_s — HKLM Classes CLSID (`/s`) (`/reg:32`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s "/reg:32"

```



**ExitCode:** `1` | **Время выполнения:** 0.005 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q06_CLSID_HKCU_64_s — HKCU Classes CLSID (`/s`) (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCU\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s "/reg:64"

```



**ExitCode:** `1` | **Время выполнения:** 0.006 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q07_ProgID_HKCR_64_s — HKCR ProgID (`/s`) (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCR\SolidPilot.SolidWorks.AddIn" /s "/reg:64"

```



**ExitCode:** `1` | **Время выполнения:** 0.005 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q08_ProgID_HKCR_32_s — HKCR ProgID (`/s`) (`/reg:32`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCR\SolidPilot.SolidWorks.AddIn" /s "/reg:32"

```



**ExitCode:** `1` | **Время выполнения:** 0.006 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q09_ProgID_HKLM_64_s — HKLM Classes ProgID (`/s`) (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\Classes\SolidPilot.SolidWorks.AddIn" /s "/reg:64"

```



**ExitCode:** `1` | **Время выполнения:** 0.005 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q10_SW_AddIns_HKLM_64_s — HKLM SolidWorks Addins (`/s`) (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\SolidWorks\Addins" /s "/reg:64"

```



**ExitCode:** `0` | **Время выполнения:** 0.01 с

**stdout:**

```text

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{1A49690A-CC1F-4C81-9B96-303C52F14AC3}
    (по умолчанию)    REG_DWORD    0x0
    Description    REG_SZ    SOLIDWORKS Composer
    Title    REG_SZ    SOLIDWORKS Composer

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{3dfb4fad-a719-3534-8491-2de6c8f2478a}
    (по умолчанию)    REG_DWORD    0x0
    Description    REG_SZ    Lookup SolidWorks Objects 0.0.4
    Title    REG_SZ    SolidWorks Lookup

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{5E5C75C4-8B5D-4F5B-9B32-201900000001}
    (по умолчанию)    REG_DWORD    0x0
    Title    REG_SZ    WPF Task Pane Template
    Description    REG_SZ    SOLIDWORKS 2019 C# Add-In with WPF Task Pane

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{64C4DE0F-9B6F-47F1-81D3-6AE8BBF69163}
    (по умолчанию)    REG_DWORD    0x1
    Description    REG_SZ    Create Mate with Property Manager Page
    Title    REG_SZ    MatePMPage

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{6f0b9a32-3b1e-4d4b-9b8e-3f8d5a6c21a7}
    (по умолчанию)    REG_DWORD    0x0
    Description    REG_SZ    Плагин для автоматической настройки сварной конструкции.
    Title    REG_SZ    Создание вырезов в сварной детали(C#)

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{898f63ef-5658-48fe-946e-d83ec7dc63b8}
    Description    REG_SZ    SOLIDWORKS XML Paper Specification Driver
    Title    REG_SZ    SOLIDWORKS XPS Driver
    (Default)    REG_DWORD    0x0

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{b7c8d9e0-f1a2-43b4-8c5d-6e7f8a9b0c1d}
    (по умолчанию)    REG_DWORD    0x0
    Description    REG_SZ    Плагин для автоматической параметрической прокладки трасс по кабельному журналу.
    Title    REG_SZ    Умная Трассировка Кабелей (C#)

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{DD2533E5-1513-40D8-82B4-927790D0A895}
    (по умолчанию)    REG_DWORD    0x1
    Title    REG_SZ    SOLIDWORKS PDM
    Description    REG_SZ    SOLIDWORKS PDM

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{F8CC2A20-775C-4BA7-8D23-AB89CE791178}
    (по умолчанию)    REG_DWORD    0x0
    Description    REG_SZ    
    Title    REG_SZ    

HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{FE9F7C70-AB0E-4419-A098-7C188FA49508}
    (по умолчанию)    REG_DWORD    0x0
    Description    REG_SZ    Presentation Manager for MBD
    Title    REG_SZ    Presentation Manager
```

**stderr:**

*(пусто)*

---

#### Q11_SW_Startup_HKCU_64_s — HKCU AddInsStartup (`/s`) (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCU\Software\SolidWorks\AddInsStartup" /s "/reg:64"

```



**ExitCode:** `0` | **Время выполнения:** 0.009 с

**stdout:**

```text

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{0DA821E8-9C5C-42BD-B319-39FFF5AB6DC8}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{10F220C1-792D-421E-AADF-BC7FE4773DDA}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{1A49690A-CC1F-4C81-9B96-303C52F14AC3}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{3066B103-3FFA-476A-A715-FD03CAFA44BD}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{37BD84CD-16E5-4754-BF57-6FCA177A4735}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{3dfb4fad-a719-3534-8491-2de6c8f2478a}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{52488605-8CCE-4863-8E92-D30C4A20EBC3}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{5E5C75C4-8B5D-4F5B-9B32-201900000001}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{5EFF7CB0-33BD-448A-9825-D7D1E8187CF7}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{64C4DE0F-9B6F-47F1-81D3-6AE8BBF69163}
    (по умолчанию)    REG_DWORD    0x1

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{6639C761-2692-4D45-BA36-17D74F015195}
    (по умолчанию)    REG_DWORD    0x1

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{6BF2BC5B-36F8-46A9-8E3D-740EBB545A33}
    (по умолчанию)    REG_SZ    

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{6f0b9a32-3b1e-4d4b-9b8e-3f8d5a6c21a7}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{7411E8AB-4761-43DA-B4DE-9E4E9F06F10F}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{7F6DB05F-5D61-4636-8A83-27E550D55DD3}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{8480D40F-24CC-4B5B-861E-0DF0B1EE2E86}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{B634B9FE-FF4D-40A1-A4AB-030252714001}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{b7c8d9e0-f1a2-43b4-8c5d-6e7f8a9b0c1d}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{C60348DF-AF6C-41B0-BBCE-AA60D4099A09}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{C73F4C6C-FC5B-493D-9CEA-41E9F343B4F7}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{CCAC6208-0E19-6455-2015-2019CEB541FA}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{DD2533E5-1513-40D8-82B4-927790D0A895}
    (по умолчанию)    REG_DWORD    0x1

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{E6F234E7-399D-4C89-A185-DF6D569E9B4B}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{E72D1C49-EBEE-46DF-82C9-9A22C5C86B13}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{F8CC2A20-775C-4BA7-8D23-AB89CE791178}
    (по умолчанию)    REG_DWORD    0x0
```

**stderr:**

*(пусто)*

---

#### Q12_SW_AddIns_HKLM_32_s — HKLM SolidWorks Addins (`/s`) (`/reg:32`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\SolidWorks\Addins" /s "/reg:32"

```



**ExitCode:** `1` | **Время выполнения:** 0.006 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q13_SW_Startup_HKCU_32_s — HKCU AddInsStartup (`/s`) (`/reg:32`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCU\Software\SolidWorks\AddInsStartup" /s "/reg:32"

```



**ExitCode:** `0` | **Время выполнения:** 0.01 с

**stdout:**

```text

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{0DA821E8-9C5C-42BD-B319-39FFF5AB6DC8}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{10F220C1-792D-421E-AADF-BC7FE4773DDA}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{1A49690A-CC1F-4C81-9B96-303C52F14AC3}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{3066B103-3FFA-476A-A715-FD03CAFA44BD}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{37BD84CD-16E5-4754-BF57-6FCA177A4735}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{3dfb4fad-a719-3534-8491-2de6c8f2478a}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{52488605-8CCE-4863-8E92-D30C4A20EBC3}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{5E5C75C4-8B5D-4F5B-9B32-201900000001}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{5EFF7CB0-33BD-448A-9825-D7D1E8187CF7}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{64C4DE0F-9B6F-47F1-81D3-6AE8BBF69163}
    (по умолчанию)    REG_DWORD    0x1

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{6639C761-2692-4D45-BA36-17D74F015195}
    (по умолчанию)    REG_DWORD    0x1

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{6BF2BC5B-36F8-46A9-8E3D-740EBB545A33}
    (по умолчанию)    REG_SZ    

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{6f0b9a32-3b1e-4d4b-9b8e-3f8d5a6c21a7}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{7411E8AB-4761-43DA-B4DE-9E4E9F06F10F}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{7F6DB05F-5D61-4636-8A83-27E550D55DD3}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{8480D40F-24CC-4B5B-861E-0DF0B1EE2E86}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{B634B9FE-FF4D-40A1-A4AB-030252714001}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{b7c8d9e0-f1a2-43b4-8c5d-6e7f8a9b0c1d}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{C60348DF-AF6C-41B0-BBCE-AA60D4099A09}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{C73F4C6C-FC5B-493D-9CEA-41E9F343B4F7}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{CCAC6208-0E19-6455-2015-2019CEB541FA}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{DD2533E5-1513-40D8-82B4-927790D0A895}
    (по умолчанию)    REG_DWORD    0x1

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{E6F234E7-399D-4C89-A185-DF6D569E9B4B}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{E72D1C49-EBEE-46DF-82C9-9A22C5C86B13}
    (по умолчанию)    REG_DWORD    0x0

HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{F8CC2A20-775C-4BA7-8D23-AB89CE791178}
    (по умолчанию)    REG_DWORD    0x0
```

**stderr:**

*(пусто)*

---

#### Q14_SW_AddIns_OurSub_64 — HKLM Addins/{CLSID} нашего AddIn (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" "/reg:64"

```



**ExitCode:** `1` | **Время выполнения:** 0.005 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q15_SW_AddIns_OurSub_32 — HKLM Addins/{CLSID} нашего AddIn (`/reg:32`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" "/reg:32"

```



**ExitCode:** `1` | **Время выполнения:** 0.005 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q16_SW_Startup_OurSub_64 — HKCU AddInsStartup/{CLSID} нашего AddIn (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCU\Software\SolidWorks\AddInsStartup\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" "/reg:64"

```



**ExitCode:** `1` | **Время выполнения:** 0.006 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q17_SW_Startup_OurSub_32 — HKCU AddInsStartup/{CLSID} нашего AddIn (`/reg:32`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCU\Software\SolidWorks\AddInsStartup\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" "/reg:32"

```



**ExitCode:** `1` | **Время выполнения:** 0.005 с

**stdout:**

*(пусто)*

**stderr:**

```text
Ошибка: Не удается найти указанный раздел или параметр в реестре.
```

---

#### Q18_Reverse_HKCR_CLSID_find_64 — Обратный поиск `/f` по ProgID в HKCR CLSID (`/reg:64`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCR\CLSID" /f SolidPilot.SolidWorks.AddIn /s "/reg:64"

```



**ExitCode:** `1` | **Время выполнения:** 2.007 с

**stdout:**

```text

Поиск завершен: найдено совпадений: 0.
```

**stderr:**

*(пусто)*

---

#### Q19_Reverse_HKCR_CLSID_find_32 — Обратный поиск `/f` по ProgID в HKCR CLSID (`/reg:32`)



**Команда (argv переданы отдельно, `/reg` отдельным аргументом):**



```bat

C:\Windows\System32\reg.exe query "HKCR\CLSID" /f SolidPilot.SolidWorks.AddIn /s "/reg:32"

```



**ExitCode:** `1` | **Время выполнения:** 1.57 с

**stdout:**

```text

Поиск завершен: найдено совпадений: 0.
```

**stderr:**

*(пусто)*

### 4.1. Перекрёстная проверка PowerShell Registry API (read-only `OpenBaseKey` + `OpenSubKey(..., false)`)

Каждая строка ниже — результат проверки 8 путей в явно выбранном `RegistryView` (`$base.OpenSubKey($path, $false)`):

```text
HKLM Registry64 SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68} -> ABSENT (OpenSubKey returned null, no exception)
HKLM Registry32 SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68} -> ABSENT (OpenSubKey returned null, no exception)
HKCU Registry64 SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68} -> ABSENT (OpenSubKey returned null, no exception)
HKCU Registry32 SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68} -> ABSENT (OpenSubKey returned null, no exception)
HKLM Registry64 Software\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68} -> ABSENT (OpenSubKey returned null, no exception)
HKLM Registry32 Software\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68} -> ABSENT (OpenSubKey returned null, no exception)
HKCU Registry64 Software\SolidWorks\AddInsStartup\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68} -> ABSENT (OpenSubKey returned null, no exception)
HKCU Registry32 Software\SolidWorks\AddInsStartup\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68} -> ABSENT (OpenSubKey returned null, no exception)
```

---

## 5. ExitCode и ошибки доступа

### 5.1. Как различаются «ключ не найден», «0 совпадений при поиске» и «ошибка доступа»
- Все `reg.exe query` выполнялись через `subprocess` с отдельными буферами `stdout` и `stderr` (без смешивания `2>&1`) и фиксацией кода возврата `returncode`/`ExitCode`.
- **`ExitCode = 1` с текстом в `stderr` `Ошибка: Не удается найти указанный раздел или параметр в реестре.` и пустым `stdout`** (команды Q01–Q09, Q12, Q14–Q17) означает строго **отсутствие указанного ключа или параметра**. Сообщение **не** является сообщением об ошибке доступа: при ошибке доступа `reg.exe` возвращает в `stderr` сообщение об отказе в доступе (`Отказано в доступе.`), которого здесь нет ни в одной команде. Дополнительно отсутствие этих ключей подтверждено вызовом PowerShell `OpenSubKey(path, false)`, который вернул `null` **без исключения доступа**.
- **`ExitCode = 0` и пустой `stderr`** (Q10, Q11, Q13) означает успешное чтение существующего родительского ключа и перечисление его значений и подключей.
- **`ExitCode = 1` при пустом `stderr` и `stdout` `Поиск завершен: найдено совпадений: 0.`** (Q18, Q19 — команды обратного поиска `/f`): у `reg query` с ключом `/f` код возврата `1` означает **«совпадений не найдено»** (это подтверждается дословной строкой `найдено совпадений: 0` в `stdout` и пустым `stderr`). Это не отсутствие проверки и не ошибка доступа — поиск по всему дереву `HKCR\CLSID` реально выполнялся (время выполнения Q18 = 2,007 с, Q19 = 1,57 с).
- **Ошибки доступа:** за все 19 вызовов `reg.exe` и все read-only вызовы `OpenBaseKey`/`OpenSubKey` **не зафиксировано ни одной ошибки доступа (`Access Denied` / `UnauthorizedAccessException`)**. Повышение прав не потребовалось. Случаи «данные недоступны из-за запрета» в этом этапе отсутствуют, поэтому статус `NOT VERIFIED` в матрице не используется по причине запрета (см. §6).

### 5.2. Таблица всех ExitCode и потоков по командам

| ID команды | Что проверялось | View | ExitCode | stdout (содержимое) | stderr (дословно) | Классификация результата |
|---|---|---|---|---|---|---|
| Q01_CLSID_HKCR_64_s | HKCR CLSID ключ (`/s`) | `/reg:64` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q02_CLSID_Inproc_64 | HKCR InprocServer32 | `/reg:64` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q03_CLSID_HKCR_32_s | HKCR CLSID ключ (`/s`) | `/reg:32` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q04_CLSID_HKLM_64_s | HKLM Classes CLSID (`/s`) | `/reg:64` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q05_CLSID_HKLM_32_s | HKLM Classes CLSID (`/s`) | `/reg:32` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q06_CLSID_HKCU_64_s | HKCU Classes CLSID (`/s`) | `/reg:64` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q07_ProgID_HKCR_64_s | HKCR ProgID (`/s`) | `/reg:64` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q08_ProgID_HKCR_32_s | HKCR ProgID (`/s`) | `/reg:32` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q09_ProgID_HKLM_64_s | HKLM Classes ProgID (`/s`) | `/reg:64` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q10_SW_AddIns_HKLM_64_s | HKLM SolidWorks Addins (`/s`) | `/reg:64` | `0` | 51 строк перечисления | `пусто` | Успешное чтение ключа |
| Q11_SW_Startup_HKCU_64_s | HKCU AddInsStartup (`/s`) | `/reg:64` | `0` | 76 строк перечисления | `пусто` | Успешное чтение ключа |
| Q12_SW_AddIns_HKLM_32_s | HKLM SolidWorks Addins (`/s`) | `/reg:32` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q13_SW_Startup_HKCU_32_s | HKCU AddInsStartup (`/s`) | `/reg:32` | `0` | 76 строк перечисления | `пусто` | Успешное чтение ключа |
| Q14_SW_AddIns_OurSub_64 | HKLM Addins/{CLSID} нашего AddIn | `/reg:64` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q15_SW_AddIns_OurSub_32 | HKLM Addins/{CLSID} нашего AddIn | `/reg:32` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q16_SW_Startup_OurSub_64 | HKCU AddInsStartup/{CLSID} нашего AddIn | `/reg:64` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q17_SW_Startup_OurSub_32 | HKCU AddInsStartup/{CLSID} нашего AddIn | `/reg:32` | `1` | пусто | `Ошибка: Не удается найти указанный раздел или параметр в реестре.` | Ключ/параметр не найден (НЕ ошибка доступа) |
| Q18_Reverse_HKCR_CLSID_find_64 | Обратный поиск `/f` по ProgID в HKCR CLSID | `/reg:64` | `1` | `Поиск завершен: найдено совпадений: 0.` | `пусто` | Поиск выполнен: 0 совпадений |
| Q19_Reverse_HKCR_CLSID_find_32 | Обратный поиск `/f` по ProgID в HKCR CLSID | `/reg:32` | `1` | `Поиск завершен: найдено совпадений: 0.` | `пусто` | Поиск выполнен: 0 совпадений |

---

## 6. Матрица PASS / FAIL / NOT VERIFIED

Статусы по §6 задания:
- `PASS` — проверка выполнена, результат соответствует ожиданию (или ожидаемому критерию данной проверки — например «отдельно зафиксирован startup-флаг» или «определена разрядность»).
- `FAIL` — обнаружено подтверждённое несоответствие ожидаемому значению из столбца «Ожидаемое значение» (здесь — AddIn **не зарегистрирован**, хотя колонка ожидания для проверки регистрации гласит «CLSID существует» / «присутствует»).
- `NOT VERIFIED` — данные недоступны или проверка не завершена. По правилу §6 `FAIL` **не используется** для ситуаций, когда доступ к реестру запрещён (доступ к реестру был разрешён и ошибок доступа не было; `NOT VERIFIED` по запрету не потребовался).

Первые 8 строк — ровно по примеру и названиям проверок из §6 задания; строки 9–12 — дополнительные уточняющие проверки разделения представлений, обратного поиска и чужого шаблонного ключа.

| # | Проверка | Ожидаемое значение | Фактическое значение | Статус |
|---|---|---|---|---|
| 1 | COM CLSID registration | CLSID существует | Не существует: `HKCR\CLSID\{...}` в `/reg:64` (Q01) и `/reg:32` (Q03), а также отдельно `HKLM` 64/32 (Q04, Q05) и `HKCU` 64 (Q06) — все `ExitCode 1`, `stderr` «Не удается найти указанный раздел...». Перекрёстно `OpenSubKey` = `null` без исключения во всех 4 представлениях (PS #1–4) | FAIL |
| 2 | InprocServer32 | Корректная запись | Подраздел `InprocServer32` отсутствует (`Q02`: `ExitCode 1`, `stderr` «Не удается найти...», `stdout` пуст). Значения по умолчанию (`mscoree.dll`), `ThreadingModel`, `Assembly`/`Class`/`RuntimeVersion`/`CodeBase` отсутствуют вместе с ключом CLSID | FAIL |
| 3 | ProgID | Соответствует CLSID | ProgID `SolidPilot.SolidWorks.AddIn` отсутствует в `HKCR` `/reg:64` (Q07) и `/reg:32` (Q08) и в `HKLM` (Q09) — `ExitCode 1`. Соответствующего значения CLSID в реестре нет | FAIL |
| 4 | SOLIDWORKS AddIns | CLSID присутствует | В `HKLM\SOFTWARE\SolidWorks\Addins` (`/reg:64`, существует — 10 подключей, Q10) нашего `{C44D1D03-...}` нет (точечный Q14 `ExitCode 1`, PS #5 `ABSENT`). В 32-битном представлении `/reg:32` нет даже родительской ветки `WOW6432Node\...\Addins` (Q12 `ExitCode 1`, PS #6 `ABSENT` по точечному Q15) | FAIL |
| 5 | AddInsStartup | Отдельно зафиксирован startup-флаг | Startup-флаг **отдельно зафиксирован как отсутствующий**: в `HKCU\Software\SolidWorks\AddInsStartup` (родитель существует — 25 других подключей, Q11) нашего подключа нет (`Q16`/`Q17` `ExitCode 1`, PS #7/#8 `ABSENT`), поэтому записи startup-флага (`(по умолчанию)` `DWORD`) для нашего CLSID не существует. Формат флага у других AddIn зафиксирован: значение по умолчанию `REG_DWORD` `0x1` (включено) или `0x0` (выключено) | PASS |
| 6 | Registry view | Установлена применимая разрядность | Применимая для работающего x64 SOLIDWORKS разрядность — **64-битная (`Registry64` / `/reg:64`)**. Во всех командах `reg.exe` `/reg:64` и `/reg:32` переданы отдельными аргументами, в PowerShell — явные `RegistryView.Registry64`/`Registry32`. Представления не смешаны: контраст `Q10` (10 ключей в 64) против `Q12` (ветка отсутствует в 32) и идентичность `Q11 == Q13` для `HKCU\Software\AddInsStartup` документируют раздельное чтение | PASS |
| 7 | SOLIDWORKS process | Определена разрядность процесса | Процесс `SLDWORKS.exe` PID `15972` — **64-битный (native x64)**: `IsWow64Process = False` (процесс не под WOW64), PE `Machine = 0x8664` (AMD64), путь `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe`, версия `27.5.1.0004`. ОС — 64-битная | PASS |
| 8 | Source identity | CLSID/ProgID совпадают с исходниками | В исходниках `main` (`HEAD = 64e54f7`): `CLSID = C44D1D03-1DD1-4D2B-9C12-495F3E768E68`, `ProgID = SolidPilot.SolidWorks.AddIn` — совпадают с исходными данными P-6.1 и с проверяемыми путями реестра; `ComVisible(true)`, `ISwAddin`, `net48`, `AssemblyName = SolidPilot.Pil.SolidWorksAddIn`, embedded Interop SW2019 (`EmbedInteropTypes=true`) | PASS |
| 9 | Разделение HKLM/HKCU внутри `HKCR` (исключение скрытой per-user COM-регистрации) | Проверены отдельно машинный и пользовательский классы CLSID, не полагаясь только на объединённый `HKCR` | Явные запросы `HKLM\SOFTWARE\Classes\CLSID` (`Q04`/`Q05`) и `HKCU\SOFTWARE\Classes\CLSID` (`Q06`) и `OpenSubKey` (`HKCU` 64/32 — PS #3/#4) подтвердили отсутствие и в HKLM, и в HKCU — в объединённом `HKCR` скрытой записи из HKCU нет | PASS |
| 10 | Обратный поиск COM по ProgID (`/f`) | Все совпадения по строке `SolidPilot.SolidWorks.AddIn` в `HKCR\CLSID` перечислены и оценены отдельно | Выполнен точный запрос Q18 (`/reg:64`): `stdout` `Поиск завершен: найдено совпадений: 0.`, `stderr` пуст; и Q19 (`/reg:32`) — тоже 0. Совпадений нет, поэтому никакие посторонние ключи не принимались за правильные | PASS |
| 11 | Отличие чужого шаблонного GUID `5E5C75C4` от SolidPilot | Не принять чужой существующий ключ за SolidPilot | В `HKLM\SOFTWARE\SolidWorks\Addins` присутствует `{5E5C75C4-8B5D-4F5B-9B32-201900000001}`, но у него `Title = WPF Task Pane Template`, `Description = SOLIDWORKS 2019 C# Add-In with WPF Task Pane` — чужой шаблонный AddIn (не наш CLSID `C44D1D03-...` и не `Title = SolidPilot`). За наш AddIn не принимается | PASS |
| 12 | Корректное различие «отсутствие» vs «ошибка доступа» | Ни одно отсутствие не выведено из ошибки доступа | Во всех 19 командах `stderr` содержит только пусто или строго «Не удается найти указанный раздел или параметр в реестре.»; ни одного «Отказано в доступе» нет. Все 8 перекрёстных `OpenSubKey` вернули `null` без исключений | PASS |

**Автоматический пересчёт строк матрицы раздела 6:** всего строк — **12**; **PASS = 8**, **FAIL = 4**, **NOT VERIFIED = 0**. Все `FAIL` в строках 1–4 означают подтверждённое **отсутствие регистрации** (несоответствие ожидаемому в матрице наличию ключа), а **не** сбой или запрет доступа к реестру.

---

## 7. Сопоставление с исходниками AddIn

Исходники на ветке `main` (`HEAD = 64e54f7455655920f2747b86b8f1a60ebc30b1d9`) прочитаны напрямую и не изменялись:

| Параметр | Фактическое значение в исходниках | Ссылка (файл:строка) | Сопоставление с заданием P-6.1 и с проверенными путями реестра |
|---|---|---|---|
| CLSID | `C44D1D03-1DD1-4D2B-9C12-495F3E768E68` (`[Guid(...)]`) | `SwAddinEntry.cs:19` | Точное совпадение с исходными данными задачи `{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` и со всеми проверенными ветками `...\CLSID\...`. Ожидаемая запись CLSID на машине должна использовать именно этот GUID в фигурных скобках — сейчас такого ключа в реестре нет |
| ProgID | `SolidPilot.SolidWorks.AddIn` (`[ProgId(...)]`) | `SwAddinEntry.cs:20` | Точное совпадение с исходными данными задачи и с проверенным ключом `HKCR\SolidPilot.SolidWorks.AddIn`. На машине отсутствует |
| COM visibility | На сборке `[assembly: ComVisible(false)]` (`:7` и `<ComVisible>false</ComVisible>` в `.csproj:7`), на классе `[ComVisible(true)]` (`:18`), `[ClassInterface(ClassInterfaceType.None)]` (`:21`) | `SwAddinEntry.cs:7,18,21`; `.csproj:7` | Соответствует модели экспорта ровно одного COM-класса `SwAddinEntry` — после корректного `RegAsm` экспортируется именно он |
| Интерфейс `ISwAddin` и точка входа | `public sealed class SwAddinEntry : ISwAddin`; методы `public bool ConnectToSW(object ThisSW, int Cookie)` и `public bool DisconnectFromSW()` | `SwAddinEntry.cs:22,27–39` | Интерфейс и сигнатуры соответствуют `ISwAddin` SOLIDWORKS 2019; никакого кода регистрации в них нет |
| Целевая платформа | `<TargetFramework>net48</TargetFramework>` | `SolidPilot.Pil.SolidWorksAddIn.csproj:3` | Соответствует CLR `v4.0.30319` и SOLIDWORKS 2019 |
| Имя сборки и namespace | `<AssemblyName>SolidPilot.Pil.SolidWorksAddIn</AssemblyName>`, `<RootNamespace>SolidPilot.Pil.SolidWorksAddIn</RootNamespace>`; пространство имён класса `SolidPilot.Pil.SolidWorksAddIn` | `.csproj:8–9`; `SwAddinEntry.cs:9,22` | Имя класса для будущей записи `InprocServer32\Class` будет `SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry`, имя сборки `SolidPilot.Pil.SolidWorksAddIn.dll` совпадает с заданием |
| Зависимости и SOLIDWORKS Interop | `<ProjectReference>` только на `SolidPilot.Contracts.csproj`; Interop `SolidWorks.Interop.sldworks` и `SolidWorks.Interop.swpublished` с `<EmbedInteropTypes>true</EmbedInteropTypes>` и `<Private>false</Private>` (без `swconst`); папка Interop по умолчанию `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\redist` (путь `27.5.1.4` на диске — версия сборки Interop из P-6.0/прежних проверок) | `.csproj:13–25` | Соответствует: внешние DLL Interop рядом с AddIn не требуются (типы встроены), зависимости — BCL .NET 4.8 и `SolidPilot.Contracts.dll` |
| Отсутствие автоматической регистрации в коде | Строка `:15` прямо фиксирует отсутствие `[ComRegisterFunction]`/`[ComUnregisterFunction]`; в коде нет операций с реестром | `SwAddinEntry.cs:15` | Объясняет, почему даже будущий запуск `RegAsm` без внешнего шага записи в `AddIns` не добавит ключ SOLIDWORKS |
| Bootstrap при возможной будущей активации (`AddInIdentityBootstrap`) | При отсутствии постоянного `AdapterId` (`NotFound`) генерируется новый GUID и **сохраняется в `IAdapterIdentityStore` (Windows Credential Manager)** до проверки секрета (`AddInIdentityBootstrap.cs:62–69`); при ошибке сохранения или чтения — Fail-Closed возврат ошибки | `AddInIdentityBootstrap.cs:35–80` (прочитано вместе с вызовом `ResolveSync` в `SwAddinEntry.cs:54–65`) | Подтверждает важный факт для рекомендаций P-6.2: реальная активация `ConnectToSW` тронет Credential Manager (создаст `AdapterIdentity` запись при первом запуске), тогда как регистрация реестром (P-6.2) сама по себе код AddIn не запускает и CM не касается |

---

## 8. Обоснованный вывод о причине отсутствия SolidPilot в SOLIDWORKS Add-Ins

Все выводы ниже строятся **строго в пределах фактически полученных доказательств** (результаты `reg.exe query` с точными ExitCode/stderr + независимый `OpenSubKey` возврат `null` без ошибки доступа).

### Три независимых уровня регистрации — фактическое состояние для SolidPilot на машине

| Уровень | Что проверяет уровень | Фактическое состояние (прямо доказано) | Доказательства |
|---|---|---|---|
| **1. COM registration** — Windows знает, как загрузить COM-класс по CLSID | Наличие ключа CLSID, подраздела `InprocServer32` со значением `mscoree.dll`/`CodeBase`/`Assembly`/`Class`, а также связанного `ProgID` | **Отсутствует полностью.** Ключа `{C44D1D03-...}` нет ни в `HKCR\CLSID`, ни явно в `HKLM\...\Classes\CLSID`, ни в `HKCU\...\Classes\CLSID` — ни в 64, ни в 32 бит; `InprocServer32` отсутствует; `ProgID` `SolidPilot.SolidWorks.AddIn` отсутствует; обратный поиск по ProgID по всему дереву `HKCR\CLSID` в 64 и 32 бит дал **0 совпадений** | Q01–Q09 (exit 1 «не найден»), PS #1–4 (`ABSENT`, без ошибки доступа), Q18/Q19 (`найдено совпадений: 0.`) |
| **2. SOLIDWORKS AddIns registration** — SOLIDWORKS знает о существовании AddIn и может показать его в списке `Tools → Add-Ins…` | Наличие подключа с нашим CLSID в `HKLM\SOFTWARE\SolidWorks\Addins` (64-битное представление, применимое к x64 SW2019) со значениями `Title`/`Description` | **Отсутствует.** Родительский ключ `HKLM\SOFTWARE\SolidWorks\Addins` существует и содержит **10** чужих/системных подключей, но нашего `{C44D1D03-...}` среди них нет. В 32-битном представлении `WOW6432Node\SolidWorks\Addins` вообще не существует. Поэтому значений `Title` и `Description` для SolidPilot в этом ключе нет | Q10 (exit 0, 10 подключей, нашего GUID нет в списке), Q14 (exit 1 «не найден»), Q12 (exit 1 для 32-битной ветки), PS #5 (`ABSENT`) |
| **3. AddInsStartup** — настройка автоматической загрузки AddIn (чекбокс «Start Up») | Наличие пользовательской записи startup-флага в `HKCU\Software\SolidWorks\AddInsStartup\{CLSID}` | **Запись отсутствует (startup-флаг не задан).** Родительский ключ `HKCU\Software\SolidWorks\AddInsStartup` существует и содержит **25** подключей, но нашего CLSID среди них нет. Это означает только то, что пользовательская настройка автозапуска для SolidPilot в реестре не записана | Q11 (25 подключей без нашего CLSID), Q16/Q17 (exit 1 «не найден»), PS #7/#8 (`ABSENT`) |

**Что из трёх уровней отсутствует или некорректно:**
- **Уровни 1 и 2 отсутствуют полностью и одновременно**, а уровень 3 дополнительно не задан. Это не «частичная регистрация» и не «перепутано 32-битное с 64-битным» — проверены оба разрядных представления и оба hive (HKLM и HKCU) для COM-класса. На машине **нет ни COM-регистрации нашего класса, ни записи AddIn для списка SOLIDWORKS** для CLSID `{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` и ProgID `SolidPilot.SolidWorks.AddIn`.
- **Для полного отсутствия строки в `Tools → Add-Ins…` достаточно отсутствия уровня 2** (ключа `HKLM\SOFTWARE\SolidWorks\Addins\{CLSID}` с `Title`): этот ключ — условие видимости в Add-In Manager (подтверждено официальной документацией `Distribute SOLIDWORKS Add-in` в P-6.0). Поскольку его точно нет, отсутствие строки SolidPilot в окне `Tools → Add-Ins…` объясняется доказанными фактами **без всяких предположений**.
- **Отсутствие уровня 1 (COM CLSID) не определяет показ в списке само по себе, но исключает последующую загрузку:** даже если бы кто-то внёс только ключ `HKLM\...\Addins` (уровень 2), строка могла бы появиться в списке, но при включении SOLIDWORKS не нашёл бы класс по CLSID в COM (`CoCreateInstance` провалился бы). Сейчас же отсутствуют **оба** необходимых для рабочей надстройки уровня (1 и 2).
- **Уровень 3 (`AddInsStartup`) ни при чём в полном отсутствии строки** — см. отдельный ответ ниже.

### Может ли `Default = 0` в ключе SOLIDWORKS `AddInsStartup` объяснять отсутствие строки AddIn в интерфейсе?
**Нет — ни по смыслу параметра, ни по данным этой самой машины.** Более того, у SolidPilot записи в `AddInsStartup` нет вообще (не `Default = 0`, а отсутствующий подключ):

1. `AddInsStartup` (`HKCU\Software\SolidWorks\AddInsStartup`) — это **отдельный параметр автоматической загрузки при старте** (чекбокс «Start Up» / «Загружать при запуске»), а не параметр видимости в списке доступных надстроек. Значение `0x0` (`Default = 0` / `(по умолчанию) = 0x0`) означает «не загружать автоматически при запуске SOLIDWORKS», а `0x1` — «загружать автоматически при запуске». Оно влияет на автоматическую загрузку, **не** на то, будет ли строка показана в окне `Tools → Add-Ins…` как доступная для ручного включения.
2. **Прямое доказательство на этой же машине из вывода Q10 и Q11:** в `AddInsStartup` (Q11) значение `(по умолчанию) = 0x0` записано, например, у `{1A49690A-CC1F-4C81-9B96-303C52F14AC3}`, `{3dfb4fad-a719-3534-8491-2de6c8f2478a}`, `{5E5C75C4-...}`, `{b7c8d9e0-...}` и других — и все эти GUID **присутствуют** в `HKLM\SOFTWARE\SolidWorks\Addins` (Q10) с ненулевым `Title` (например `SOLIDWORKS Composer`, `SolidWorks Lookup`, `WPF Task Pane Template`). Таким образом, штатно установленные AddIn с флагом автозапуска `0` существуют в списке `Addins` — `0` в startup-флаге их из списка не убирает.
3. Дополнительно видно, что множества ключей разных уровней вообще не совпадают: в `HKCU\Software\SolidWorks\AddInsStartup` **25** подключей, тогда как в `HKLM\SOFTWARE\SolidWorks\Addins` — **10**. Это подтверждает на практике: наличие или отсутствие записи в `AddInsStartup` **нельзя** использовать как доказательство отсутствия (или наличия) регистрации AddIn в SOLIDWORKS — отсутствие регистрации SolidPilot здесь установлено не по `AddInsStartup`, а независимо и прямо по уровню 1 (`HKCR/HKLM/HKCU CLSID` + `InprocServer32`) и уровню 2 (`HKLM\...\Addins`).

---

## 9. Рекомендации для следующего этапа P-6.2

**Ни одна команда ниже в P-6.1 не выполнялась. Все рекомендации являются предварительным планом и НЕ предполагают, что регистрация уже выполнена.** После P-6.1 реестр остаётся в исходном незарегистрированном состоянии SolidPilot.

### Хорошие исходные условия, подтверждённые в P-6.1 (упрощают P-6.2)
- **CLSID полностью свободен:** никаких частичных ключей, конфликтующих `InprocServer32` или чужих записей в `HKLM`/`HKCU` для `{C44D1D03-...}` сейчас нет — чистая первичная регистрация без необходимости что-либо предварительно удалять или сбрасывать в реестре.
- **Представление и разрядность проверены:** нужен только 64-битный путь (`Registry64` / 64-битный `RegAsm.exe` из `Framework64` / 64-битный `reg.exe` с `/reg:64` или `C:\Windows\System32\reg.exe`); 32-битная ветка `WOW6432Node\...\Addins` на машине отсутствует и не должна создаваться.
- **Точный формат значения по умолчанию (`Default`) снят с живой машины (`PASS`):** у **9 из 10** существующих ключей `HKLM\SOFTWARE\SolidWorks\Addins` значение автозапуска хранится как **значение по умолчанию с пустым именем** (в русском `reg.exe` отображается `(по умолчанию)`) типа **`REG_DWORD`**, а не как отдельное именованное значение `(Default)` (исключение — один `{898f63ef-...}` с явным именем `(Default)`). Поэтому в `reg.exe` для создания штатного значения автозапуска правильный параметр — **`/ve`** (`reg add <путь> /ve /t REG_DWORD /d 0`), который создаёт значение по умолчанию (`(по умолчанию)`), совпадающее с 9 из 10 ключами машины. Вопрос `/ve` vs `/v "(Default)"`, открытый в P-6.0, закрыт фактическими данными машины в пользу `/ve` (для совпадения с основной схемой системных AddIn). Аналогичный формат `(по умолчанию)` `REG_DWORD` (`0x0`/`0x1`) подтверждён и у всех startup-записей в `AddInsStartup`.

### Предварительная последовательность P-6.2 (только после отдельного разрешения пользователя на регистрацию, запись в реестр и UAC)
Краткая проверяемая последовательность (подробности рисков загрузки кода/CM — в отчёте P-6.0; повторять здесь команды запуска AddIn или Pairing **не нужно**):

1. **Подготовка постоянного каталога файлов AddIn (права: администратор UAC для `Program Files` или согласованный путь):**
   - Скопировать пару DLL из **одной папки** `integrations\solidworks\addin\bin\Release\net48\` (`SolidPilot.Pil.SolidWorksAddIn.dll` и `SolidPilot.Contracts.dll`) в новый постоянный каталог (например `C:\Program Files\SolidPilot\Integration\`), не смешивая с `Contracts.dll` из пакета Host. Проверить SHA-256 скопированных файлов против исходных. Не класть `SolidWorks.Interop.*.dll` (embedded).
2. **Регистрация COM-класса уровня 1 (права: администратор UAC):**
   - Только 64-битный RegAsm:
     `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe /codebase "C:\Program Files\SolidPilot\Integration\SolidPilot.Pil.SolidWorksAddIn.dll"`
   - Без `/tlb`, без `regsvr32`. Проверить код возврата `0` и read-only `C:\Windows\System32\reg.exe query "HKCR\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s /reg:64` (должны появиться `InprocServer32` → `mscoree.dll`, `Class`, `Assembly`, `RuntimeVersion = v4.0.30319`, `CodeBase` на нашу папку и `ProgID`), а также `reg query "HKCR\SolidPilot.SolidWorks.AddIn" /s /reg:64`.
3. **Запись уровня 2 — ключ SOLIDWORKS AddIns (права: администратор UAC):**
   - Записать только наш конкретный подключ в 64-битную ветку, используя проверенную на машине форму значения по умолчанию `/ve` (сначала `reg query` подтверждение, что подключа ещё нет — чтобы не перезаписать чужой):
     ```
     C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SOLIDWORKS\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /v "Title" /t REG_SZ /d "SolidPilot Integration" /reg:64
     C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SOLIDWORKS\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /v "Description" /t REG_SZ /d "SolidPilot local integration foundation (SOLIDWORKS 2019)" /reg:64
     C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SOLIDWORKS\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /ve /t REG_DWORD /d 0 /reg:64
     ```
     Флаг `/reg:64` здесь явно передан отдельным аргументом (для `reg.exe add` поддерживается тот же `/reg:64` переключатель — проверить синтаксис версии `reg.exe` в шаге проверки при старте P-6.2; в 64-битном `cmd`/`powershell.exe` `C:\Windows\System32\reg.exe` и так пишет в 64-битное представление). После записи обязательная проверка `C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\SOLIDWORKS\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /reg:64` — должны видны `(по умолчанию) REG_DWORD 0x0`, `Title` и `Description` (ровно как в выводе Q10 для других AddIn).
4. **Уровень 3 (`AddInsStartup`) — рекомендация не писать вручную в HKCU на шаге регистрации:**
   - Не создавать вручную подключ в `HKCU\Software\SolidWorks\AddInsStartup` при установке: по умолчанию `Default = 0` в HKLM уже задаёт «не грузить при старте», а SOLIDWORKS сам создаст/обновит свою per-user запись, когда пользователь решит включить надстройку в Add-In Manager. (Если пользователь отдельно решит задать startup-флаг явно до запуска SW — проверенный машинный формат теперь известен: значение по умолчанию `(по умолчанию)` `REG_DWORD` = `0` или `1`, то есть `/ve /t REG_DWORD /d 0` в `HKCU\Software\SolidWorks\AddInsStartup\{C44D1D03-...}` — но это опциональное действие, не условие появления строки в списке!)
5. **Перезапуск SOLIDWORKS — только самим пользователем после сохранения документов** (без `taskkill`, без перезагрузки Windows). Затем проверка `Tools → Add-Ins…`: для проверки именно появления строки рекомендуется сначала оставить флажок активации **выключенным** (`Default = 0` и флажок выключен) — при этом `ConnectToSW` и запись `AdapterIdentity` в CM вообще не выполняются, а строка в списке проверяется безопасно. Фактическое включение AddIn (с вызовом `ConnectToSW` и первой записью `AdapterIdentity` GUID в CM) — только по следующему отдельному разрешению пользователя.

### Безопасный откат для P-6.2 (предложение, не выполнять сейчас)
При ошибке или по решению пользователя (от администратора, при закрытом SW): удалить только точечный ключ `HKLM\SOFTWARE\SolidWorks\Addins\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` (`reg delete ...` ровно на наш подключ, без маски) и выполнить `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe /unregister "C:\Program Files\SolidPilot\Integration\SolidPilot.Pil.SolidWorksAddIn.dll"`, затем проверить `reg query` отсутствия ключей. Записи CM при откате реестра автоматически не удалять.

### Условия остановки этой задачи
После подготовки этого отчёта работа останавливается. Переход к P-6.2 (регистрация, установка, перезапуск SOLIDWORKS, изменение реестра) выполняется **только после отдельного согласования пользователя**.
