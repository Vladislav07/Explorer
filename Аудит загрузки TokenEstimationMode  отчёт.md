Аудит загрузки TokenEstimationMode — отчёт

Работа выполнена только чтением (плюс вызов метода KimiProviderOptions.Load() в памяти через F# Interactive из stdin — без создания файлов скриптов, без записи в БД, конфиги или репозиторий). Ни один файл проекта или настроек не изменён, создан или удалён, git status до и после идентичен, коммитов нет, GitHub/remote не использовались. Два собственных фоновых процесса проверки, созданных мной во время аудита (один — фоновый поиск бинарников на диске), остановлены; процессы и окна пользователя не трогались.

---

1. Резюме найденной причины (главное)

Причина того, что mth=KimiOfficialEstimateTokenCountApi продолжает появляться, двухуровневая и обе части проверены фактами, а не только по коду:

1. Сам Load() сейчас вообще не читает ни один из имеющихся файлов настроек:
   - Правильный путь для Load() — C:\Users\v.belov\AppData\Local\SolidPilot\kimi-settings.json. Этот файл существует (создан сегодня в 10:22:24.099 местного времени) и содержит {"TokenEstimationMode": "Local"}, но сохранён с UTF-8 BOM (первые байты файла — EF BB BF).
   - В .NET 10 вызов DataContractJsonSerializer.ReadObject(Stream) с UseSimpleDictionaryFormat = true на этом потоке падает с SerializationException: Encountered unexpected character 'ï' (0xEF — первый байт BOM читается парсером как текстовый символ 'ï' вместо пропуска маркера BOM).
   - Исключение перехватывается в catch внутри KimiProviderOptions.Load() (KimiProviderOptions.cs:75–79), печатается предупреждение только в stdout [Host] Warning: could not read non-secret settings file (SerializationException); using defaults. и TokenEstimationMode остаётся дефолтом "Auto".
   - Это воспроизведено напрямую на текущей сборке bin\Debug\net10.0\SolidPilot.ApplicationHost.dll:
     - вызов настоящего KimiProviderOptions.Load() вернул TokenEstimationMode = [Auto] и напечатал указанный Warning (SerializationException);
     - тот же JSON, переданный в тот же DataContractJsonSerializer без BOM (как string → UTF-8 bytes без BOM), успешно прочитался и вернул TokenEstimationMode = [Local];
     - файл C:\Users\v.belov\source_work\SwPilot\work\kimi-settings.json (создан раньше, в 10:14:19, без BOM, первый байт 7B = {) через тот же ReadObject(FileStream) успешно прочитался и вернул "Local" — но лежит не в том каталоге, поэтому Load() его не ищет.
2. Почему при сброшенном значении "Auto" выбирается именно Remote: в режиме Auto (ChatCommandProcessor.cs:950–960) при условии модель ∈ OfficialEstimateModels (выбранная kimi-k3.1-pro входит) и HasApiKeySafe() == true (ключ сохранён в Credential Manager) выбирается KimiTokenEstimator (MethodName = "KimiOfficialEstimateTokenCountApi"). В host-diagnostics.log для ваших чатов сегодня в 10:24 и 10:32 записаны context_budget_ok ... mth=KimiOfficialEstimateTokenCountApi без событий token_estimator_auto_fallback рядом с ними — то есть официальный endpoint реально отвечал успешно, а не происходил fallback.

Переменные окружения SOLIDPILOT_TOKEN_ESTIMATOR_MODE в реестре (User и Machine) и в процессе аудита не заданы, но env внутри вашего конкретного окна терминала/IDE проверить снаружи не удалось (см. п. 4 ниже).

---

2. Ответы на 8 проверок

2.1. Реализация KimiProviderOptions.Load() и точный алгоритм пути

Файл src/SolidPilot.ApplicationHost/Configuration/KimiProviderOptions.cs:
- Строки 45–51:
string dir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "SolidPilot");
string path = Path.Combine(dir, "kimi-settings.json");
- Итоговый путь: C:\Users\v.belov\AppData\Local\SolidPilot\kimi-settings.json.
- Проверка существования — File.Exists(path) (:53), чтение — new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) и settings.ReadObject(fs) (:57–60), где settings = new DataContractJsonSerializer(typeof(SettingsFile), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).
- Приватный DTO SettingsFile (:140–169) содержит [DataMember(Name = "TokenEstimationMode")] на строке 161–162 — JSON-ключ объявлен правильно и совпадает с вашим ключом. Проверка IL тела метода Load() в собранной SolidPilot.ApplicationHost.dll (парсингом байтов PE без выполнения) подтвердила: сборка содержит вызовы get_TokenEstimationMode/set_TokenEstimationMode при чтении JSON (IL_0166–IL_0186) и чтение env (IL_0269–IL_0288) — бинарник соответствует исходнику.
- В пути не используются ни текущий рабочий каталог (Directory.GetCurrentDirectory()), ни каталог исполняемого файла (AppDomain.CurrentDomain.BaseDirectory), ни каталог Solution.

2.2. Все источники TokenEstimationMode и их приоритет

Порядок в KimiProviderOptions.Load() (низший → высший приоритет):
1. Значение по умолчанию: TokenEstimationMode { get; set; } = "Auto" — :32.
2. JSON из kimi-settings.json: строки :69 — if (!string.IsNullOrWhiteSpace(sf.TokenEstimationMode)) options.TokenEstimationMode = sf.TokenEstimationMode.Trim();. Применяется только если блок try с ReadObject дошёл сюда без исключения. При любом исключении чтения/парсинга весь блок откатывается к дефолтам (catch :75–79), даже если другие поля в файле были корректными.
3. Переменная окружения SOLIDPILOT_TOKEN_ESTIMATOR_MODE: строки :89–90 — читается после JSON и перекрывает JSON (и перекрывает также сброшенный после ошибки дефолт — проверено вживую в FSI: с падающим JSON-файлом, но env Local, Load() вернул [Local]).
4. Нормализация (:108–110): приводит значение к нижнему регистру; local → "Local", remote → "Remote", всё остальное (включая любые опечатки и auto) молча становится "Auto".

2.3. Не используется ли другой каталог в зависимости от способа запуска Host

- В коде путь настроек всегда строится только через Environment.SpecialFolder.LocalApplicationData. Способ запуска (из Visual Studio, из PowerShell, кнопкой в WPF UI, из Проводника) на этот путь не влияет — он одинаков для всех процессов, запущенных под одним пользователем Windows.
- Переменная SOLIDPILOT_DB_PATH влияет только на путь БД (DatabasePaths.cs:21–30), на путь kimi-settings.json — не влияет.
- Что фактически происходило с каталогами сегодня (проверено по файловой системе):
  - C:\Users\v.belov\source_work\SwPilot\work\kimi-settings.json — существует (создан 2026-12-26 10:14:19.854, без BOM, содержит "Local"). Лежит в корне репозитория work. Код его не ищет. Файл не игнорируется .gitignore (виден в git status как untracked) — оставлен без изменений.
  - C:\Users\v.belov\AppData\Local\SolidPilot\kimi-settings.json — существует (создан 2026-12-26 10:22:24.099, с UTF-8 BOM, содержит "Local"). Путь правильный, но чтение падает на BOM.
  - C:\Users\v.belov\source_work\SwPilot\kimi-settings.json (путь из текста вашего задания) — не существует (Test-Path = False) при аудите.
  - Других копий kimi-settings* внутри work (в т.ч. в bin/obj) не найдено; других SolidPilot.ApplicationHost.exe в source_work тоже нет — только одна сборка bin\Debug\net10.0\ от 25.12.2026 19:08:29 (все .cs исходники старше этого времени, Release сборки не существует).

2.4. Как Host получает переменные окружения от UI

- src/SolidPilot.UI/Ipc/HostProcessManager.cs:283–293 вызывает Win32 CreateProcess с параметром lpEnvironment = IntPtr.Zero (:290). Это означает: дочерний процесс SolidPilot.ApplicationHost.exe получает копию текущего блока окружения процесса SolidPilot.UI.exe на момент создания Host.
- Цепочка наследования env:
  - если UI запущен из окна PowerShell (PID 4400 — открыто сегодня в 10:22:05, PID 14536 — в 10:29:00) или из Visual Studio (devenv.exe PID 27092 — запущен ещё вчера в 19:08:13), то переменные, заданные в этом родительском окне через $env:..., переходят в UI, а затем в его дочерний Host;
  - переменные, заданные в другом окне PowerShell уже после старта UI, на уже запущенный UI (и на перезапускаемый из него Host) не влияют — env процесса существует отдельно в каждом процессе и через реестр уже запущенным процессам не обновляется.
- Что проверено на машине напрямую:
  - В реестре HKCU:\Environment (User) и HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment (Machine) ни одной переменной SOLIDPILOT_* нет;
  - в Process окружении процесса аудита их тоже нет.
  - Прочитать локальный Process env уже открытых окон PowerShell/devenv из нашего процесса не удалось: песочница среды подменяет ответы чтения чужой памяти (ProcessParameters возвращался одинаковым адресом для разных PID, блоки окружения не читаются). Обходить песочницу среды я не пытался. Поэтому наличие/отсутствие SOLIDPILOT_TOKEN_ESTIMATOR_MODE внутри конкретного вашего окна терминала можно проверить только командой в самом этом окне ($env:SOLIDPILOT_TOKEN_ESTIMATOR_MODE).
- Однако важно: для наблюдаемого поведения эта локальная env не обязательна — при доказанно пустой env вызов настоящего Load() на вашем файле уже возвращает Auto из-за ошибки BOM.

2.5. Не существует ли второй экземпляр Host, который продолжает работать со старой конфигурацией

- На момент проверки файловой системы и процессов (10:34–10:36 местного времени) ни одного запущенного процесса SolidPilot.ApplicationHost.exe или SolidPilot.UI.exe в системе нет (проверено по Win32_Process по имени и пути/командной строке).
- В журнале host-diagnostics.log событие db_initialized пишется только один раз при старте каждого процесса Host (Program.cs:64 — единственный вызов InitializeAsync, ConversationPersistenceService.cs:44–52). По этим событиям видна фактическая хронология сегодняшних стартов Host (время в логе UTC; местное = UTC+3):
  - 07:14:33Z (10:14:33) — старт Host после создания файла в work (10:14:19), но до создания файла в AppData (10:22:24). Чат в 10:15 дал mth=KimiOfficialEstimateTokenCountApi — закономерно: файл в work не читается, в AppData файла ещё нет.
  - 07:23:08Z (10:23:08) — новый процесс Host стартовал на 44 с позже записи файла в AppData. Но этот процесс в 10:24:14 снова дал mth=KimiOfficialEstimateTokenCountApi (hst=10445 — реальный серверный подсчёт вашей истории).
  - 07:30:56Z (10:30:56) — ещё один новый процесс Host стартовал спустя 8.5 минут после записи файла в AppData. В него пошли ваши реальные сообщения (07:32:08Z user-вопрос про DraftSight, ответ AI в 07:32:27Z в C:\Users\v.belov\AppData\Local\SolidPilot\solidpilot.db — проверено чтением БД в режиме mode=ro), и этот процесс в 10:32:11 тоже выдал mth=KimiOfficialEstimateTokenCountApi.
- Вывод: на последних попытках проблема была не в том, что «остался старый неперезапущенный Host». Новые процессы Host реально стартовали после появления правильного файла, но каждый раз сбрасывались на дефолт Auto из-за SerializationException на UTF-8 BOM в этом файле. Сейчас живых Host/UI вообще не осталось.

2.6. Когда загружаются настройки и создаётся KimiTokenEstimator

- Настройки загружаются один раз при старте процесса Host в Program.Main: KimiProviderOptions options = KimiProviderOptions.Load(); (Program.cs:31) — ещё до инициализации SQLite (Program.cs:64) и до запуска Named Pipe сервера (Program.cs:90).
- Тот же объект options передаётся в KimiProvider (Program.cs:52) и в IpcServer (Program.cs:84), откуда через IpcClientSession попадает в ChatCommandProcessor._options (IpcClientSession.cs:48–53, ChatCommandProcessor.cs:47). Других вызовов KimiProviderOptions.Load() и new KimiProviderOptions() в src/ нет (проверено grep — только Program.cs:31 и внутри Load()).
- KimiTokenEstimator создаётся один раз при старте (Program.cs:83: var tokenEstimator = new KimiTokenEstimator(httpClient, options);) и переиспользуется всеми запросами этого процесса как _remoteTokenEstimator (ChatCommandProcessor.cs:37, 50). Локальный оценщик тоже один статический экземпляр на процесс (ChatCommandProcessor.cs:30).
- Горячего перечитывания kimi-settings.json не существует: пока жив один и тот же процесс Host, он держит в памяти options, сформированные при его старте.

2.7. Есть ли логирование фактически выбранного режима и пути конфигурационного файла

Нет, ни пути файла, ни фактически загруженного режима TokenEstimationMode в логах не выводится — подтверждено кодом и содержимым host-diagnostics.log:
- В Load() при ошибке пишется только Console.WriteLine("[Host] Warning: could not read non-secret settings file (" + ex.GetType().Name + "); using defaults.") (KimiProviderOptions.cs:78):
  - выводится только имя типа исключения (SerializationException) — без текста причины (Encountered unexpected character 'ï'), поэтому причина из одного этого сообщения не видна;
  - не выводится путь path файла, который не удалось прочитать;
  - запись идёт только в stdout (попадает в правый техжурнал UI как [Host stdout] out: [Host] Warning: ... только если Host запущен самим UI — при старте среди десятков строк легко не заметить). В файл host-diagnostics.log (DiagnosticLogger) это предупреждение не пишется — в логе файла записей о нём нет (проверено чтением всего файла).
- При успешной загрузке логирования TokenEstimationMode тоже нет вообще.
- В расчёте бюджета логируется только фактически применённый метод (ChatCommandProcessor.cs:476–481):
  - mth=KimiOfficialEstimateTokenCountApi — сработал Remote;
  - mth=LocalConservativeEstimateV1 — сработал Local;
  - а какой режим был задан в TokenEstimationMode (Local/Remote/Auto) — по строке не видно.

2.8. Влияет ли выбор модели или состояние API-ключа на выбор Local/Remote

- В строгом Local — не влияют. При TokenEstimationMode == "Local" метод BuildTokenBudgetAsync (ChatCommandProcessor.cs:932–960) оставляет estimator = LocalEstimator и пропускает обе ветки (mode == "Remote" — false; mode != "Local" — false). Никакая модель и никакой ключ не могут переключить его на Remote.
  - (Косвенно модель влияет на допуск самого запроса: если лимит модели неизвестен, ContextBudgetManager вернёт UnknownModel или MissingContextLimit до оценки, но это будет отказ с mth=LocalConservativeEstimateV1, а не переход на Remote.)
- В строгом Remote — тоже не переключает на Local: модель проверяется на стороне сервера, ключ проверяется внутри KimiTokenEstimator; при отсутствии ключа или ошибке модели возвращается ошибка TokenEstimationFailed до запроса к чату (KimiTokenEstimator.cs:70–74, ChatCommandProcessor.cs:936–948), а не Local.
- В Auto — влияют напрямую (ChatCommandProcessor.cs:950–960):
  - Remote выбирается только если KimiTokenEstimator.IsSupportedByOfficialEndpoint(request.Model) (один из 6 точных ID: kimi-k3.1-pro, kimi-k3.1-pro-highspeed, kimi-k3, kimi-k2.7-code, kimi-k2.7-code-highspeed, kimi-k2.6, KimiTokenEstimator.cs:34–42) И HasApiKeySafe() (ключ существует в Credential Manager, :979–989).
  - Иначе сразу используется Local. Поэтому, когда в Auto вы не выбираете модель из этого списка или ключ не сохранён, вы видите mth=LocalConservativeEstimateV1 — это маскировало дефект файла настроек в части проверок.
  - Именно в состоянии Auto (дефолт, полученный из-за сбоя чтения файла) при kimi-k3.1-pro и сохранённом ключе Remote вызывается.

---

3. Обязательные пункты для отчёта

- Точный фактический путь, который использует запущенный Host для настроек:
  C:\Users\v.belov\AppData\Local\SolidPilot\kimi-settings.json (строится как GetFolderPath(LocalApplicationData) + SolidPilot\kimi-settings.json, KimiProviderOptions.cs:48–51). Ни C:\Users\v.belov\source_work\SwPilot\kimi-settings.json (его не существует), ни C:\Users\v.belov\source_work\SwPilot\work\kimi-settings.json (существует, но не в том каталоге) Host не читает. Сам путь БД при этом совпадает с профилем — проверено реальной записью ваших чатов в C:\Users\v.belov\AppData\Local\SolidPilot\solidpilot.db.
- Фактическое значение TokenEstimationMode в Host, обслуживавшем ваши последние запросы:
  "Auto" — не "Local". В памяти текущих процессов Load() вернул TokenEstimationMode = "Auto", о чём свидетельствуют записи mth=KimiOfficialEstimateTokenCountApi в журнале и прямой вызов Load() на текущем файле (вернул Auto). Сейчас ни одного процесса Host не запущено; при следующем запуске с неизменённым файлом настроек с BOM он снова получит "Auto".
- Источник этого фактического значения:
  Значение по умолчанию в коде (TokenEstimationMode { get; set; } = "Auto", KimiProviderOptions.cs:32). Оно применилось, потому что попытка чтения JSON из файла C:\Users\v.belov\AppData\Local\SolidPilot\kimi-settings.json прервалась исключением SerializationException на строке settings.ReadObject(fs) (KimiProviderOptions.cs:60) и перехвачена в catch (:75–79), не дойдя до присваивания JSON-значения (:69). Источник — не JSON-значение, а дефолт после сбоя чтения JSON (при доказанном отсутствии env-переопределения).
- Причина, по которой выбирается Remote:
  a. Файл настроек в правильном каталоге содержит UTF-8 BOM (EF BB BF, проверено сырыми байтами). Вызов DataContractJsonSerializer.ReadObject(Stream) в .NET 10 падает на первом байте BOM с внутренней ошибкой Encountered unexpected character 'ï'. Без BOM тот же JSON успешно даёт Local (проверено и на содержимом файла без BOM, и на втором вашем файле work\kimi-settings.json — он без BOM и парсится в Local, но не лежит в искомом каталоге).
  b. После catch остаётся режим Auto.
  c. В Auto выбранная модель kimi-k3.1-pro входит в список 6 моделей официального эндпоинта и ключ API присутствует в Windows Credential Manager — поэтому BuildTokenBudgetAsync выбирает KimiTokenEstimator (ChatCommandProcessor.cs:953–958), что и печатается как mth=KimiOfficialEstimateTokenCountApi.
     Первопричина — BOM в JSON-файле настроек при чтении потока DataContractJsonSerializer + молчаливый fallback в catch на дефолт Auto, а дополнительно — существующий дубль-файл в каталоге work, который создаёт ложное впечатление о месте конфигурации. Правки исходного кода по заданию не предлагаются и не вносились.

---

4. Точная последовательность действий для включения Local (выполняется вами вручную)

Ниже шаги для пользователя — я сам файлы и переменные окружения не менял.

Способ А (рекомендуемый, без изменения окружения и без перезапуска UI): исправить кодировку правильного файла и перезапустить только Host

1. Оставьте/приведите файл строго в нужном месте:
   - Целевой файл: C:\Users\v.belov\AppData\Local\SolidPilot\kimi-settings.json.
   - Нужное содержимое (TokenEstimationMode уже правильное в нём):
{
  "TokenEstimationMode": "Local"
}
   - Обязательно сохранить его как UTF-8 без BOM — чтобы первым байтом файла был { (0x7B), а не EF BB BF. В Блокноте Windows 10 вариант «UTF-8» обычно добавляет BOM (именно поэтому сейчас BOM в файле и появился): используйте VS Code (в правом нижнем углу выбрать кодировку «UTF-8», не «UTF-8 with BOM»), Notepad++ («Кодировки» → «UTF-8 без BOM») или выполните в своём PowerShell сохранение с явным запретом BOM (команда выполняет перезапись этого файла):
$p = Join-Path $env:LOCALAPPDATA 'SolidPilot\kimi-settings.json'
[IO.File]::WriteAllText($p, '{"TokenEstimationMode":"Local"}', (New-Object System.Text.UTF8Encoding($false)))
# проверка, что первый байт '{' (123), а не 239 (0xEF):
[IO.File]::ReadAllBytes($p)[0]   # должно вывести 123
2. Проверить, что переменная окружения в среде запуска не переопределит режим:
   - Если запускаете UI из окна PowerShell — в этом же окне выполните:
     $env:SOLIDPILOT_TOKEN_ESTIMATOR_MODE (если выведет Auto или Remote, выполните Remove-Item Env:SOLIDPILOT_TOKEN_ESTIMATOR_MODE).
   - Если запускаете UI из Visual Studio — в devenv локальные Process-переменные проще перекрыть проверкой по п. 3 (или закрыть и заново открыть Visual Studio из ярлыка Проводника, если вы задавали там $env: через скрипты/обёртки).
3. Перезапустить Host из окна SolidPilot UI (полный перезапуск UI не обязателен при изменении JSON-файла):
   - В верхнем ряду окна UI нажмите «Shutdown Host» и дождитесь, что в техжурнале появилась строка о завершении Host (Процесс Host завершён (ExitCode=...) или Host: Остановлен). Это гарантирует, что старый процесс Host точно завершился и не остался висеть со старой конфигурацией.
   - Затем нажмите «Start Host» — запустится новый процесс Host с новым PID в строке Host: Запущен (PID …); он вызовет KimiProviderOptions.Load() заново и прочитает JSON без BOM (PersistToHistory и история диалогов в SQLite от перезапуска не теряются).
   - Проверка в правом техжурнале:
     - сразу после Start Host не должно быть строки [Host stdout] out: [Host] Warning: could not read non-secret settings file (SerializationException); using defaults.;
     - отправьте короткое тестовое сообщение в чат (с сохранённым ключом и моделью kimi-k3.1-pro результат для Local всё равно должен быть локальным) — в строке [ContextBudget] OK ... поле метода обязано стать mth=LocalConservativeEstimateV1. Это будет прямым доказательством, что включён Local.
   - (Примечание: тест проверки п. 8 — в Local модель и наличие ключа на метод оценки не влияют, поэтому результат гарантированно LocalConservativeEstimateV1.)

Способ Б (быстрый, обходит файл полностью через env — требуется полный перезапуск UI из терминала, если Host порождается UI)

1. Откройте новое окно PowerShell.
2. Выполните в нём:
$env:SOLIDPILOT_TOKEN_ESTIMATOR_MODE = 'Local'
& 'C:\Users\v.belov\source_work\SwPilot\work\src\SolidPilot.UI\bin\Debug\SolidPilot.UI.exe'
   (Путь к вашему exe UI сверьте при необходимости — HostProcessManager сам найдёт bin\Debug\net10.0\SolidPilot.ApplicationHost.exe относительно дерева Solution.)
3. В этой схеме UI наследует Local от окна PowerShell, а дочерний Host наследует env уже от UI (HostProcessManager.cs:290) — Load() ставит TokenEstimationMode = "Local" даже при том, что файл с BOM выдаст предупреждение в stdout (проверено вживую: при env Local метод Load() возвращает [Local]). После отправки сообщения в техжурнале появится mth=LocalConservativeEstimateV1.
4. Когда проверка завершена, закройте UI и выполните в том окне Remove-Item Env:SOLIDPILOT_TOKEN_ESTIMATOR_MODE, чтобы переменная не оставалась в терминале.

Что делать с дублирующими файлами (на ваше решение — я ничего не удалял)

- Файл C:\Users\v.belov\source_work\SwPilot\work\kimi-settings.json в корне репозитория ничего не делает для Host, виден Git как untracked (не игнорируется .gitignore) и может случайно попасть в будущий коммит. Лучше убрать его из work после завершения проверки, чтобы не путать расположение конфигурации. Указанного в задании пути C:\Users\v.belov\source_work\SwPilot\kimi-settings.json на диске нет — создавать его там не нужно.

---

5. Требуется ли полный перезапуск UI или достаточно перезапуска Host?

Однозначно по коду:

- Если изменяется только содержимое/кодировка файла kimi-settings.json → достаточно перезапуска самого процесса Host (штатно — кнопками «Shutdown Host» и «Start Host» в окне UI, MainWindow.xaml:25, 29, или закрытием и повторным открытием диалога/Host через UI). Причина: KimiProviderOptions.Load() вызывается новым процессом Host при его старте (Program.cs:31) и читает файл с диска заново; процесс UI здесь ни при чём. Важно проконтролировать, что старый Host реально завершился и стартовал новый PID (строка Host: Запущен (PID …) в шапке UI должна показать новый PID; в host-diagnostics.log должно добавиться новое событие db_initialized с новым временем). Если просто отправить новое сообщение в чат или нажать «Проверить API и загрузить модели» без перезапуска Host — настройки не перечитаются: ни RunValidateProviderAsync, ни RunChatAsync Load() не вызывают.
- Если изменяется переменная окружения SOLIDPILOT_TOKEN_ESTIMATOR_MODE → одного перезапуска Host кнопкой в уже открытом UI недостаточно, если новая env задана в другом окне терминала. Причина: HostProcessManager запускает Host с унаследованным окружением текущего процесса UI (lpEnvironment = IntPtr.Zero, HostProcessManager.cs:290), а не окружением соседнего окна PowerShell. Поэтому для env нужен полный перезапуск процесса UI (закрыть старый UI — он завершит и своего Host через Job Object — и запустить UI заново из того самого окна терминала, где задана $env:SOLIDPILOT_TOKEN_ESTIMATOR_MODE). Исключение — если Host запускается вручную напрямую как отдельный процесс из того окна, где задана env (не кнопкой UI): тогда достаточно перезапустить только сам Host с этой env.

Все состояния Git и файлов после аудита сохранены в первозданном виде.