Итоговый отчёт: исправление загрузки KimiProviderOptions и аудит конфигурации Token Budget

1. Исходное состояние Git

- Рабочий каталог / корень репозитория: C:\Users\v.belov\source_work\SwPilot\work.
- Локальная ветка: main (не менялась).
- HEAD на старте и на конце: 10ab9c82c810f728d0b134ceafd2ae7311e4a4dd (10ab9c8 SQLite Persistence Implementation Report).
- На старте текущего задания рабочее дерево уже содержало незакоммиченные изменения предыдущего этапа Token Budget (8 изменённых tracked-файлов и untracked-каталоги src/SolidPilot.ApplicationHost/Context/, src/SolidPilot.Core/Context/), а также untracked-файлы пользователя Token-Based Context Management.md и Аудит загрузки TokenEstimationMode  отчёт.md. Все они сохранены, ни один чужой/пользовательский файл не удалён и не перезаписан целиком.
- Глобальный C:\Users\v.belov\.claude\CLAUDE.md, проектный CLAUDE.md и три управляющих документа (SolidPilot — Project Context.md, SolidPilot AI Integration Specification.md, SolidPilot Technical Architecture Specification v1.md) прочитаны. SHA-256 всех четырёх управляющих документов до и после работы совпадают с эталонами и не менялись (e202079c…, 47f8a826…, a1a14708…, d1e58345…).
- Состояние настроек на старте задания: пользователь сам уже пересохранил %LOCALAPPDATA%\SolidPilot\kimi-settings.json в 10:59:52 без BOM (31 байт, {"TokenEstimationMode":"Local"}, SHA-256 188cc5c33e6eb61d27d42fd59605a3359e71b6813903d9750b8f2a770a9dc5ef) и удалил свой временный файл из work\. Мы этот файл ни разу не изменяли — его SHA-256 и mtime идентичны до и после всех тестов.

2. Причина дефекта

В прежней реализации KimiProviderOptions.Load() (KimiProviderOptions.cs, старый блок settings.ReadObject(fs)) вызов DataContractJsonSerializer.ReadObject(Stream) получал напрямую поток FileStream с UTF-8 BOM (EF BB BF). На .NET 10 в этой цепочке десериализации XmlJsonReader не пропускает маркер BOM, а читает первый байт 0xEF как символ 'ï' и бросает SerializationException (внутри XmlException: Encountered unexpected character 'ï').

Сбой попадал в общий catch (Exception ex), который не прерывал старт Host, а оставлял значение по умолчанию TokenEstimationMode = "Auto". В режиме Auto модель kimi-k3.1-pro входит в список моделей официального эндпоинта оценки, а ключ API присутствовал — поэтому выбирался KimiTokenEstimator (mth=KimiOfficialEstimateTokenCountApi) вместо ожидаемого Local. Диагностика прежнего кода выводила лишь одно предупреждение в stdout с именем типа исключения, без пути файла и без реальной причины, и не писала эту ошибку в журнал диагностики.

3. Изменённые файлы

В проекте (внутри репозитория): изменён ровно один файл:
- src/SolidPilot.ApplicationHost/Configuration/KimiProviderOptions.cs.

Никакие другие файлы проекта не редактировались в рамках этого задания (остальные M и untracked-пути в git status — прежние незакоммиченные файлы этапа Token Budget и файлы пользователя, их LastWriteTime подтверждают отсутствие правок с 25.12). Новых проектов, .csproj в репозитории и изменений SolidPilot.sln нет.

Вне репозитория (в %TEMP%\solidpilot-verify\, вне Git):
- Новый файл тестов token-tests\runner\OptionsLoadTests.cs (12 обязательных сценариев загрузчика + 3 проверки диагностики/безопасности + 4 компонентных сценария Token Budget с mock HTTP сервером).
- Точечно дополнены существовавшие внешние файлы раннера token-tests\runner\Runner.csproj (две Reference на Microsoft.Data.Sqlite.dll и SQLitePCLRaw.core.dll из выходной папки Host — нужны только JIT для разрешения типов, без изменения схемы/проектов) и Program.cs (одна строка вызова новой группы тестов).
- Новый интеграционный скрипт token-tests\LiveHostConfigDiagnosticsTests.ps1 (живой процесс Host по Named Pipes с временной БД и mock HTTP).
- Для регрессии использованы ранее созданные адаптированные копии ChatIpcMockTests.TokenBudget.ps1 и SqliteWireTests.TokenBudget.ps1 (лежат в %TEMP% рядом с оригиналами; оригиналы не менялись).

4. Реализованное исправление

Исправление локальное, в одном файле KimiProviderOptions.cs:

1. Устранение BOM на уровне чтения потока:
   - FileStream читается через new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true) — StreamReader автоматически распознаёт и потребляет UTF-8 BOM;
   - прочитанный текст перекодируется new UTF8Encoding(false).GetBytes(jsonText) — массив байт гарантированно без BOM и передаётся в прежний DataContractJsonSerializer.ReadObject(MemoryStream).
2. Сохранено без изменений:
   - DataContractJsonSerializer (с тем же UseSimpleDictionaryFormat = true для ModelContextLimits);
   - приватный DTO SettingsFile и все текущие [DataMember(Name = ...)] JSON-имена полей;
   - путь конфигурационного файла (%LOCALAPPDATA%\SolidPilot\kimi-settings.json через GetFolderPath(LocalApplicationData));
   - формат JSON и способ хранения настроек (никакого нового механизма конфигурации не введено);
   - вся существующая логика применения полей настроек и приоритет Default → JSON → Environment (Environment имеет наивысший приоритет);
   - нормализация режима в Local/Remote/Auto и сохранение всех прежних env-переопределений (SOLIDPILOT_KIMI_BASE_URL, SOLIDPILOT_KIMI_MODEL, SOLIDPILOT_TOKEN_SAFETY_RESERVE, SOLIDPILOT_KIMI_TIMEOUT_SECONDS).
3. Минимальное выделение внутреннего метода для тестов (как разрешено §6 задания):
   - публичный Load() вычисляет прежний путь файла, вызывает новый internal static LoadFromFile(string settingsFilePath, Func<string, string> environmentReader = null) и передаёт результат диагностики в существующую инфраструктуру логирования;
   - LoadFromFile принимает явный путь к файлу и явный читатель env, не пишет ничего на диск сам и возвращает KimiProviderOptions с заполненным LoadDiagnostics. Публичный существующий Load() без параметров сохранён с той же сигнатурой.
4. Обработка всех граничных случаев из §4 (проверена тестами):
   - файл отсутствует → JsonReadStatus = "FileNotFound", без ошибки/исключения, режим Auto из Default (остальные параметры дефолтные);
   - пустой файл (0 байт, только BOM или только пробельные символы) → ReadObject не вызывается, JsonReadStatus = "ReadError" с безопасной причиной "JSON file is empty or whitespace-only", без аварии, режим Default Auto;
   - некорректный JSON → ReadObject бросает исключение в try до применения полей, catch фиксирует ReadError, поля из файла не применяются (режим и прочие поля файла на дефолтах, как и прежде), но env-переопределения ниже по коду продолжают работать;
   - неизвестные дополнительные поля в JSON (включая вложенные объекты/массивы) → игнорируются сериализатором, известные поля читаются корректно;
   - пустой/пробельный TokenEstimationMode в JSON → игнорируется (string.IsNullOrWhiteSpace), источник режима остаётся Default, итог Auto (или Environment, если задан env);
   - неизвестное значение TokenEstimationMode (например "UltraCustom") → сохраняется как применённое из источника (JSON или Environment), нормализуется в Auto, а в диагностике ставится TokenEstimationModeNormalized = true с записью исходного значения.

5. Новый механизм диагностики

Новая система логирования не создавалась — использованы существующие DiagnosticLogger.Write(...) (журнал %LOCALAPPDATA%\SolidPilot\logs\host-diagnostics.log) и Console.WriteLine (stdout Host, который попадает в правый техжурнал WPF UI).

- Добавлен небольшой класс диагностики SettingsLoadDiagnostics (в том же файле KimiProviderOptions.cs, не сериализуется в JSON-настройки) и свойство только для чтения KimiProviderOptions.LoadDiagnostics.
- При каждом вызове публичного Load() (старта Host) записывается одна строка диагностики в DiagnosticLogger (событие settings_loaded при успешном чтении/отсутствии файла, settings_load_json_error при ошибке чтения/десериализации, category = итоговый режим) и в stdout.
- Формат записи (одно компактное поле summary):
path=<фактический путь к файлу>;json=<Ok|FileNotFound|ReadError(reason=...;defaultsApplied=True)>;modeSource=<Default|JSON|Environment>;mode=<Local|Remote|Auto>[;normalized=True(raw=<исходное>->Auto)]
- Требования §5 соблюдены:
  - путь файла, источник (Default/JSON/Environment) и итоговый режим (Local/Remote/Auto) видны всегда;
  - результат чтения JSON различает три состояния: Ok (успешно), FileNotFound (файл отсутствует), ReadError (ошибка чтения/десериализации);
  - при ошибке чтения явно указаны причина (reason=...) и факт использования значений по умолчанию (defaultsApplied=True);
  - при нормализации неизвестного значения в Auto в строке присутствуют исходный источник (modeSource=...), факт нормализации (normalized=True), исходное значение в безопасном виде и итоговое значение (mode=Auto, ->Auto).
- Защита секретов и содержимого файла: в reason выводятся только наша фиксированная строка причины и имена типов исключений (ex.GetType().Name и InnerException.GetType().Name), но не ex.Message — т.к. сообщение десериализатора при ошибке типа поля может включать само значение из JSON. Проверено тестом со строкой-сентинелом вместо числа: сентинел в summary и в записи журнала отсутствует. Содержимое файла целиком нигде не выводится. raw дополнительно очищается фильтром безопасных символов и обрезается до 24 символов, а summary ограничена 290 символами (лимит detail в DiagnosticLogger — 300). Ни API-ключи, ни значения других полей конфигурации не логируются.

6. Результаты тестирования BOM / без BOM и загрузчика (Этап 3)

Выполнялся внешний C# раннер в %TEMP% (dotnet run -c Debug, ссылки на собранные DLL проекта; новый тестовый проект не создавался). Все временные файлы создавались в уникальных папках внутри %TEMP%\solidpilot-verify\ и удалялись после прогона; изолированный environmentReader брал значения только из тестового словаря — системные/пользовательские env процесса не изменялись.

Все 12 обязательных сценариев таблицы §6 — 12/12 PASS:

┌─────┬─────────────────────┬──────────────┬───────────────────────────────────────────────────────────────────────┐
│  №  │      Сценарий       │ Фактический  │                           Проверенные поля                            │
│     │                     │  результат   │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│ 1   │ JSON UTF-8 без BOM, │ Local        │ mode=Local, src=JSON, json=Ok, norm=False                             │
│     │  Local              │              │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│ 2   │ JSON UTF-8 с BOM,   │ Local        │ mode=Local, src=JSON, json=Ok, norm=False                             │
│     │ Local               │              │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│ 3   │ JSON UTF-8 без BOM, │ Remote       │ mode=Remote, src=JSON, json=Ok                                        │
│     │  Remote             │              │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│ 4   │ JSON UTF-8 с BOM,   │ Auto         │ mode=Auto, src=JSON, json=Ok                                          │
│     │ Auto                │              │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│ 5   │ Файл отсутствует    │ Default Auto │ mode=Auto, src=Default, json=FileNotFound                             │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│     │ Пустой файл (0 байт │ Без аварии,  │                                                                       │
│ 6   │  и файл из одного   │ Default Auto │ json=ReadError(reason=...empty...;defaultsApplied=True), mode=Auto    │
│     │ BOM)                │              │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│ 7   │ Некорректный JSON   │ Без аварии,  │ json=ReadError(reason=...SerializationException/XmlException;defaults │
│     │ (с BOM)             │ Default Auto │ Applied=True)                                                         │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│ 8   │ JSON Local + ENV    │ Remote (ENV  │ src=Environment, json=Ok                                              │
│     │ Remote              │ выше JSON)   │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│ 9   │ JSON Remote + ENV   │ Local (ENV   │ src=Environment, json=Ok                                              │
│     │ Local               │ выше JSON)   │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│     │ JSON с пустым       │              │                                                                       │
│ 10  │ TokenEstimationMode │ Default Auto │ src=Default, json=Ok, mode=Auto                                       │
│     │  ("" и "   ")       │              │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│     │ JSON с неизвестным  │ Нормализация │                                                                       │
│ 11  │ режимом (+ отдельно │  в Auto с    │ modeSource=JSON;mode=Auto;normalized=True(raw=UltraCustom->Auto) и    │
│     │  неизвестное в ENV) │ полной       │ аналогично modeSource=Environment;...raw=WeirdEnv->Auto               │
│     │                     │ диагностикой │                                                                       │
├─────┼─────────────────────┼──────────────┼───────────────────────────────────────────────────────────────────────┤
│     │ JSON с              │ Корректная   │ json=Ok, mode=Local, известные поля (TokenSafetyReserveTokens) также  │
│ 12  │ дополнительными     │ обработка    │ сохранены                                                             │
│     │ неизвестными полями │              │                                                                       │
└─────┴─────────────────────┴──────────────┴───────────────────────────────────────────────────────────────────────┘

Дополнительные проверки загрузчика — все PASS:
- попытка внедрить строковый сентинел в числовое поле JSON → в логе нет ни сентинела, ни значения поля, есть defaultsApplied=True, mode=Auto;
- регистронезависимость lOcAl → Local без флага неизвестного значения;
- SHA-256 реального %LOCALAPPDATA%\SolidPilot\kimi-settings.json не изменился ни после unit-тестов, ни после прогонов Host.

Проверка записи в реальный журнал диагностики и живой Host:
- Живой процесс SolidPilot.ApplicationHost.exe (Named Pipes, временная БД через SOLIDPILOT_DB_PATH в %TEMP%, mock HTTP сервер, без env SOLIDPILOT_TOKEN_ESTIMATOR_MODE) — 6/6 PASS: прочитал Local из файла пользователя (mth=LocalConservativeEstimateV1, 0 вызовов estimate-token-count); в stdout вывел path=C:\Users\v.belov\AppData\Local\SolidPilot\kimi-settings.json;json=Ok;modeSource=JSON;mode=Local; в host-diagnostics.log записал событие settings_loaded с этими полями; история сохранена в тестовой БД (Completed ×2, зависших Pending/Streaming = 0); SHA-256 файла пользователя не изменился.
- Проверка форматирования ошибки в самом DiagnosticLogger через штатный LogLoadDiagnostics на временном файле с BOM — PASS: в записи settings_load_json_error целиком присутствуют reason, defaultsApplied=True, modeSource=Default и mode=Auto (summary не обрезается лимитом 300 символов), сентинел из JSON в строке журнала отсутствует. (Этот тест записал одну штатную строку settings_load_json_error в host-diagnostics.log в %LOCALAPPDATA%\SolidPilot\logs\ — это штатный журнал диагностики, не файл настроек.)

7. Результаты Local / Remote / Auto (Этап 4) и Token Budget

Все проверки ниже выполнялись через Mock HTTP Server — никаких реальных обращений к боевому KIMI API не было. Время изменения ContextBudgetManager.cs, LocalConservativeTokenEstimator.cs, KimiTokenEstimator.cs, ModelContextLimitResolver.cs, KimiProvider.cs, SchemaMigrator.cs, ChatCommandProcessor.cs и файлов Contracts/Ipc не менялось с 25.12 — алгоритм выбора контекста, расчёт бюджета, формула Local, формат запросов KimiProvider, список моделей и правила лимитов неизменны.

Компонентные проверки через LoadFromFile с JSON (с BOM!) + ChatCommandProcessor + локальный HttpListener Mock HTTP Server (ключ только в изолированной записи Credential Manager SolidPilot.Kimi.ApiKey.Tests, удаляется в конце; основная запись пользователя не читается) — все PASS:

- Local из JSON: LoadDiagnostics: mode=Local, modeSource=JSON; чат успешно завершён (ChatCompletionCompleted, chat POST на mock = 1); метод в логе mth=LocalConservativeEstimateV1; обращений к /tokenizers/estimate-token-count 0 (estDelta=0).
- Remote из JSON: LoadDiagnostics: mode=Remote, modeSource=JSON; метод mth=KimiOfficialEstimateTokenCountApi, HTTP запросы идут на путь /tokenizers/estimate-token-count с Bearer-ключом; при ошибке оценки (маркер [mock:est-fail] → HTTP 500 от mock) результат — ChatCompletionFailed с Category = TokenEstimationFailed, строки пересчёта на Local нет, [ContextBudget] OK не появляется и HTTP POST к /chat/completions = 0 (строгое отсутствие автоматического fallback на Local).
- Auto из JSON:
  - поддерживаемая модель kimi-k3.1-pro + ключ → mth=KimiOfficialEstimateTokenCountApi, официальный endpoint вызывается, чат успешен;
  - модель kimi-custom-unsup, не входящая в список официального эндпоинта оценки (лимит задан в том же JSON ModelContextLimits) → mth=LocalConservativeEstimateV1, estimate-token-count вызовов 0, чат успешен;
  - отсутствие ключа в тестовой записи → бюджет построен с mth=LocalConservativeEstimateV1 и estimate-token-count вызовов 0 (дальше сам провайдер корректно возвращает ожидаемый MissingApiKey до HTTP chat — подтверждает отсутствие попытки вызова token-count API без ключа);
  - ошибка Remote ([mock:est-fail]) → в логе строка Remote token estimator failed; recomputing budget with LocalConservativeEstimateV1., итоговый расчёт OK только с mth=LocalConservativeEstimateV1, чат уходит и завершается успешно. Mock estimate при этом намеренно возвращал завышенные значения (5000 + 100*длина), а в итоговом контексте числа строго соответствуют формуле Local: sys=10 (ожидалось 10), usr=35 (ожидалось 35), hst=0, ovh=28, totIn=73 (10+35+28) — Remote и Local токены не смешиваются.

Дополнительно все 21 прежний детерминированный unit-тест Token Budget (ContextBudgetManager, формула Local, пары, статусы, резервы, лимиты моделей) прошли 21/21 на финальных DLL. Итого объединённый внешний раннер: UNIT SUMMARY: Pass=41, Fail=0 (запускался дважды, в т.ч. на финально пересобранных DLL).

8. Результаты регрессионных тестов (Этап 5)

Все наборы запускались на финальных пересобранных бинарниках последовательно (без параллельных UI-прогонов), в изолированных БД (SOLIDPILOT_DB_PATH в %TEMP%) и с SOLIDPILOT_CRED_TARGET = SolidPilot.Kimi.ApiKey.Tests.

Набор: WireTests.ps1 (IPC v1: фрейминг, 200 КБ, лимит 1 MiB, отмена, reconnect после разрывов и падения Host)
Изменялся ли скрипт?: Нет
Фактический результат: 20/20 PASS
Статус и комментарий: PASS
────────────────────────────────────────
Набор: ChatIpcMockTests.ps1 (оригинал)
Изменялся ли скрипт?: Нет
Фактический результат: 27/28 PASS (Failed=1)
Статус и комментарий: Несовместим с отменённым лимитом 24: строка ~397 Bounded context window policy ...
  message_count -le 24 — фактически токенный бюджет вместил все 121 коротких сообщения (message_count=121). Все 27
  других проверок PASS, включая стриминг, отмену, [DONE], ошибки 401/403/404/429/400/500/503, таймаут, разрыв IPC и
  перезапуск Host
────────────────────────────────────────
Набор: ChatIpcMockTests.TokenBudget.ps1 (адаптированная копия в %TEMP% вместо проверки <=24)
Изменялся ли скрипт?: Оригинал нет; отдельная копия
Фактический результат: 28/28 PASS
Статус и комментарий: PASS
────────────────────────────────────────
Набор: TokenBudgetWireTests.ps1 (12 wire-проверок Token Budget через живой Host + Named Pipes + mock HTTP)
Изменялся ли скрипт?: Нет
Фактический результат: 12/12 PASS
Статус и комментарий: PASS — включая 0 зависших Pending, коды ошибок в Messages.ErrorCategory, стриминг до [DONE] и
  отмену Cancelled
────────────────────────────────────────
Набор: SqliteWireTests.ps1 (оригинал)
Изменялся ли скрипт?: Нет
Фактический результат: 23/24 PASS (Failed=1, имя подтверждено повторным запуском)
Статус и комментарий: Несовместим с отменённым лимитом 24: пункт Context policy centralized in Host (single limit 24
  ...) ($sumLim.message_count -eq 25), фактически HTTP messages count=32 (все небольшие завершённые пары поместились
  в токенный бюджет). Все остальные 23 проверки PASS: чекпоинты, Completed/Cancelled/Failed/Interrupted,
  реконсиляция после жёсткого убийства Host, разрыв IPC → Interrupted, каскад/FK, перезапуски, блокировки БД,
  отсутствие ключа в БД
────────────────────────────────────────
Набор: SqliteWireTests.TokenBudget.ps1 (адаптированная копия)
Изменялся ли скрипт?: Оригинал нет; отдельная копия
Фактический результат: 24/24 PASS
Статус и комментарий: PASS
────────────────────────────────────────
Набор: SqliteUiTests.ps1 (без правок)
Изменялся ли скрипт?: Нет
Фактический результат: 12/12 PASS
Статус и комментарий: PASS — включая отзывчивость потока UI через SendMessageTimeout < 50 мс во время генерации,
  отмену и сохранение Cancelled в БД, переключение диалогов, восстановление после падения Host (Interrupted) и
  удаление с подтверждением
────────────────────────────────────────
Набор: ChatUiMockTests.ps1 (оригинал)
Изменялся ли скрипт?: Нет
Фактический результат: 16/17 PASS в обоих запусках (Failed=1)
Статус и комментарий: Единственный FAIL — пункт 11.13 ... Ping works while AI chat is streaming ... Invoke < 1 s с
  замером invoke=2011 ms (повтор 2013 ms). При этом Ping during chat ok=True, поток идёт (partial text длиннее на
  момент отмены). Подробности ниже
────────────────────────────────────────
Набор: UiTests.ps1 (оригинал)
Изменялся ли скрипт?: Нет
Фактический результат: 8/9 PASS в обоих запусках (Failed=1)
Статус и комментарий: Единственный FAIL — пункт UI stays responsive during long operation (button invocations < 1
  s...) с замерами start=2015, ping=2009, cancel=2014 (повтор 2004, 2007, 2002) при Ping succeeded during
  operation=True

Пояснение по двум UI-проверкам времени Invoke < 1 с (не выдаётся за прохождение — фактически пункты FAIL):
- Код SolidPilot.UI в этом задании не менялся вообще (SolidPilot.UI.csproj и .xaml/.cs UI не редактировались; проверка Invoke в UiTests.ps1 нажимает кнопки технической тестовой IPC-операции «Start Long Operation / Ping / Cancel», которая вообще не вызывает ни AI-чат, ни Token Budget — замер Invoke() идёт до начала работы обработчика).
- Причина подтверждена изолированной проверкой: запущенный в этой сессии минимальный WPF .exe с одной пустой кнопкой без единой строки кода SolidPilot (%TEMP%\uia-probe\MiniWpf.exe) дал на трёх вызовах UIA Invoke() 2013, 2014 и 2015 мс — ту же ~2-секундную задержку среды. Поток UI при этом не блокирован: Ping ok=True, а в SqliteUiTests проверка отзывчивости потока через Win32 SendMessageTimeout прошла в пределах < 50 мс. Для сравнения, ранее в этой же среде до появления текущих фоновых процессов/состояния десктопа на этих же бинарниках эти два набора проходили 17/17 (invoke=0–1 мс) и 9/9. Изоляция кода от этой задержки доказана; сама сессия Windows сейчас имеет системную задержку синхронного UIA Invoke.

Особые пункты внимания §8 (фактический статус по результатам выше):
- Pending / Failed / Interrupted статусы: проверены и PASS (TokenBudgetWireTests 0 зависших Pending/Streaming и запись ErrorCategory; SqliteWireTests Failed/StreamInterrupted с частичным текстом, реконсиляция Streaming/Pending → Interrupted после жёсткого падения Host с сохранением чекпоинта; SqliteUiTests Interrupted после падения Host и перезагрузки диалога).
- Отмена генерации: PASS во всех наборах (WireTests отмена длительной операции с подтверждением, 0 поздних событий; ChatIpcMockTests отмена → Cancelled, отсутствие поздних чанков и реальный разрыв HTTP потока на mock; ChatUiMockTests и SqliteUiTests кнопка «Остановить» в WPF и сохранение Cancelled с частичным текстом в SQLite).
- Streaming: PASS — потоковые дельты по порядку, завершение строго после data: [DONE], finish_reason=stop без [DONE] даёт StreamInterrupted, разбиение UTF-8 чтений, инкрементальный рендер в WPF (ChatUiMockTests пункт 11.12 PASS).
- Восстановление после reconnect: PASS — переподключение после разрыва pipe и фрейминг-ошибок и падения Host (WireTests B13/C1/C2/C3, ChatIpcMockTests 11.19/11.20 — включая сохранение ключа и успешный чат после рестарта Host, SqliteUiTests восстановление списка и истории).
- Сохранение истории: PASS — запись пользователя до завершения генерации, периодические чекпоинты текста и ReasoningContent, атомарная финализация, продолжение диалога с контекстом из БД (SqliteWireTests и LiveHostConfigDiagnosticsTests).
- Отсутствие зависших операций: PASS — нет зависших Pending/Streaming в БД после отказов бюджета и падений, нет поздних событий после терминального ответа, в конце тестов нет осиротевших процессов Host/UI и mock-серверов.

9. Результат сборки

Выполнена сборка Visual Studio MSBuild (C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe, Debug, /t:Rebuild):

┌─────────────────────────────────────────────────────────────────────────┬─────────────┬────────────────┬────────┐
│                               Цель сборки                               │    Код      │ Предупреждений │ Ошибок │
│                                                                         │  возврата   │                │        │
├─────────────────────────────────────────────────────────────────────────┼─────────────┼────────────────┼────────┤
│ src/SolidPilot.Contracts/SolidPilot.Contracts.csproj (netstandard2.0)   │ 0           │ 0              │ 0      │
├─────────────────────────────────────────────────────────────────────────┼─────────────┼────────────────┼────────┤
│ src/SolidPilot.Core/SolidPilot.Core.csproj (net10.0)                    │ 0           │ 0              │ 0      │
├─────────────────────────────────────────────────────────────────────────┼─────────────┼────────────────┼────────┤
│ src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj        │ 0           │ 0              │ 0      │
│ (net10.0)                                                               │             │                │        │
├─────────────────────────────────────────────────────────────────────────┼─────────────┼────────────────┼────────┤
│ src/SolidPilot.UI/SolidPilot.UI.csproj (net48)                          │ 0           │ 0              │ 0      │
├─────────────────────────────────────────────────────────────────────────┼─────────────┼────────────────┼────────┤
│ SolidPilot.sln целиком                                                  │ 0           │ 0              │ 0      │
└─────────────────────────────────────────────────────────────────────────┴─────────────┴────────────────┴────────┘

Проекты, их целевые платформы, .csproj в репозитории и состав SolidPilot.sln не менялись; новые NuGet-зависимости не добавлялись.

Обязательные сведения о выполненных проверках:
- Тесты, которые действительно запускались:
  - внешний C# раннер на .NET 10 (Core unit + 12 сценариев загрузчика + дополнительные проверки безопасности диагностики + компонентные проверки ChatCommandProcessor Local/Remote/Auto) — два полных прогона, итог 41/41;
  - интеграционный скрипт живого процесса Host LiveHostConfigDiagnosticsTests.ps1 (Named Pipes + временная БД + mock HTTP) — 6/6;
  - проверка записи ошибки через штатный DiagnosticLogger — PASS;
  - WireTests.ps1, ChatIpcMockTests.ps1, ChatIpcMockTests.TokenBudget.ps1, TokenBudgetWireTests.ps1, SqliteWireTests.ps1, SqliteWireTests.TokenBudget.ps1, SqliteUiTests.ps1 — по одному прогону (в SqliteWireTests.ps1 и WireTests несовместимый с токен-бюджетом пункт SqliteWireTests дополнительно перепроверен в третьем заходе для подтверждения имени пункта);
  - ChatUiMockTests.ps1 и UiTests.ps1 — по два прогона (оба раза одинаковый единственный FAIL на тайминге UIA Invoke ~2 с);
  - вспомогательный MiniWpf.exe без кода SolidPilot для диагностики задержки UIA Invoke — PASS доказательства задержки среды.
- Тесты, которые не запускались: реальные интеграционные тесты против боевого KIMI Cloud (api.moonshot.ai) — не запускались (прямой запрет без отдельного разрешения). Проверки нового тестового проекта в tests/ или нового тестового решения — не выполнялись, так как новые проекты в Solution запрещены.
- Проверки через Mock Server: все новые компонентные проверки Local/Remote/Auto (HttpListener в процессе теста), все интеграционные проверки живого Host (LiveHostConfigDiagnosticsTests.ps1 и TokenBudgetWireTests.ps1 на mock_token_server.py) и регрессионные ChatIpcMockTests, ChatUiMockTests, SqliteWireTests, SqliteUiTests (на существующих Python mock HTTP/SSE серверах по адресу http://127.0.0.1:<port>/v1). Во всех этих прогонах BaseUrl перенаправлялся на локальный mock.
- Выполнялись ли реальные обращения к KIMI API: нет, в этом задании не выполнялось ни одного реального обращения к KIMI API из тестов (во время ранее выполненного аудита до начала этого задания мы лишь читали старые строки существующего host-diagnostics.log от ваших ручных запусков — мы их не инициировали). API-ключи нигде не печатались; основная запись SolidPilot.Kimi.ApiKey пользователя (которую он сохранил сам) не читалась и не изменялась, а тестовая запись SolidPilot.Kimi.ApiKey.Tests после тестов удалена (в cmdkey /list присутствует только SolidPilot.Kimi.ApiKey пользователя, записи .Tests нет).

10. Оставшиеся ограничения и известные проблемы

1. Настройки по-прежнему применяются только на старте Host. Это штатное прежнее поведение, которое задание запрещало менять: изменение kimi-settings.json требует перезапуска процесса Host (Shutdown Host → Start Host в UI или перезапуск UI). Горячее перечитывание не вводилось.
2. Поведение при частично битых типах полей в JSON сохранено прежним. Если синтаксис JSON верен, но одно из полей имеет несовместимый тип (например строка вместо целого числа в TokenSafetyReserveTokens), ReadObject не возвращает объект SettingsFile и откатывается весь блок JSON-полей на дефолты (defaultsApplied=True), после чего env-переопределения применяются как обычно. Частичного применения «только исправных полей» не вводилось — это соответствует требованию сохранить существующую логику обработки и ожиданиям таблицы §6 для ошибок JSON.
3. Источник при пустом TokenEstimationMode в валидном JSON отображается как Default (при json=Ok), поскольку пустое значение не применяется и итоговое Auto фактически берётся из значения по умолчанию — соответствует сценарию №10.
4. Пользовательские настройки не менялись нами. Файл %LOCALAPPDATA%\SolidPilot\kimi-settings.json сейчас содержит {"TokenEstimationMode":"Local"} (без BOM, как вы его сохранили в 10:59). После перезапуска Host ваше приложение загрузит именно Local (в логах будет modeSource=JSON;mode=Local, mth=LocalConservativeEstimateV1) — если потребуется вернуть Auto, измените значение этого файла и перезапустите Host. Файл с BOM с этого исправления также будет корректно прочитан как JSON.
5. Известная особенность среды в текущей сессии Windows: синхронный UIA Invoke() занимает ~2 с (2013–2015 мс) даже на пустом WPF-приложении без SolidPilot. Это вызывает единственный FAIL по порогу < 1 с в каждом из двух UI-скриптов (UiTests.ps1, ChatUiMockTests.ps1), несмотря на отсутствие блокировки потока UI (Ping ok=True, Win32 SendMessageTimeout быстрый) и неизменность кода UI. Обычно перезапуск Visual Studio / новой пользовательской сессии снимает эту задержку UIA (ранее в этой сессии до текущего состояния десктопа эти наборы давали 9/9 и 17/17); мы не перезапускали и не закрывали ваши окна Visual Studio и PowerShell.
6. Не исправлялись (вне области задания) старые тестовые скрипты с лимитом 24: оригиналы ChatIpcMockTests.ps1 и SqliteWireTests.ps1 оставлены нетронутыми по правилам сохранения; их несовместимость с отменённым фиксированным лимитом 24 описана выше. Коммит не создавался.

11. Итоговый git status

- Ветка: main, HEAD не изменился (10ab9c8, новых коммитов нет), staged-изменений нет, GitHub/remote не использовались, fetch/pull/push не выполнялись.
- SHA-256 четырёх управляющих документов неизменны и совпадают с эталоном.
- Итоговый список путей git status совпадает по составу с исходным на старте задания (ни одного нового файла в репозитории и ни одного удалённого файла; в рабочем дереве изменён только KimiProviderOptions.cs относительно состояния на старте задания):

 M src/SolidPilot.ApplicationHost/Chat/ChatCommandProcessor.cs
 M src/SolidPilot.ApplicationHost/Configuration/KimiProviderOptions.cs
 M src/SolidPilot.ApplicationHost/Ipc/IpcClientSession.cs
 M src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs
 M src/SolidPilot.ApplicationHost/Persistence/ConversationPersistenceService.cs
 M src/SolidPilot.ApplicationHost/Persistence/SqliteMessageRepository.cs
 M src/SolidPilot.ApplicationHost/Program.cs
 M src/SolidPilot.Core/Conversations/IMessageRepository.cs
?? "Token-Based Context Management.md"
?? src/SolidPilot.ApplicationHost/Context/
?? src/SolidPilot.Core/Context/
?? "Аудит загрузки TokenEstimationMode  отчёт.md"

Работа остановлена. Ожидаю вашей проверки.
