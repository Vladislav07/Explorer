
Приёмка G-4 — Host/Bridge Integration Foundation

Проверенное окружение: ветка main, локальный HEAD = 67950f28b70193e9686d1220d51a8365afb9ef30 (67950f2 compact — коммит пользователя, добавивший только PROGRESS.md к коду 1a19367 G-4.2). Рабочее дерево на старте и после всех проверок чистое (git status --short пуст, tracked/cached diff = 0). Фактический код G-4 соответствует коммиту 1a19367, ключевые файлы совпадают по SHA-256 с отчётом (PilProtectedTransport.cs = 1335230d…, Program.cs хоста = 3fe2a9f0…).

1. Краткий итог

- Общая оценка G-4: каркас Host ↔ Bridge на стороне ApplicationHost и сквозная криптографическая защита Host ↔ AddIn (E2E HKDF-SHA256 с общим секретом как IKM, направленные ключи, HMAC-SHA256 handshake и рабочих кадров PilProtectedFrame, строгий replay-counter до dispatch, непрозрачный посредник без ключей) реализованы и подтверждены и исходным кодом, и независимым прогоном уже собранных Release-тестов (2508 passed, 0 failed, exit 0). Базовые 6 критериев готовности G-4 из _V1.md (строки 1006–1011) выполняются, изоляция чата/UI IPC, Fail-Closed доверия, AC-01 (независимость от UI pipe и отсутствие автоповтора) и модель L-Bridge-A работают на проверенном контуре.
- Можно ли принять этап: да — с явными условиями (ACCEPT WITH CONDITIONS), не пересматривающими обязательные требования безопасности V1. Условия касаются снятия/решения трёх существенных расхождений до перехода к следующим этапам (таймаут ожидания регистрации и семантика одной активной сессии/R-09 — до G-5; размещение общего E2E-кода для net48 — до G-6, желательно до G-5).
- Блокирующие замечания (BLOCKER): отсутствуют (0). Три замечания класса MAJOR, несколько MINOR, остальное — сознательно отложенный TECHNICAL DEBT или NOT VERIFIED в границах последующих этапов.

2. Матрица соответствия

ID: AR-01
Требование: Четырёхпроектная структура, граф ссылок, без новых NuGet
Фактическая реализация: В Solution ровно 4 проекта. Contracts — netstandard2.0, C# 7.3, 0 ссылок; Core — net10.0, 0
  ProjectReference; ApplicationHost — net10.0, только Microsoft.Data.Sqlite 10.0.16 + Contracts/Core; UI — WPF
  net48. Runner вне Solution: net10.0, C# 7.3, 3 ProjectReference, 0 PackageReference. Все .sln/.csproj совпадают по
  SHA-256
Доказательство: SolidPilot.sln, 5 файлов .csproj, obj/project.assets.json (Core — libraries: [], dependencies: {})
Статус: PASS
────────────────────────────────────────
ID: AR-02
Требование: Неизменность UI IPC v1, AI Chat, жизненного цикла Host (AC-02, AC-05)
Фактическая реализация: IpcEnvelope.cs, IpcMessageCodec.cs, IpcServer.cs, WindowsCredentialStore.cs побайтово не
  менялись (SHA-256 сверены). UI не знает о Bridge. HostShutdownRequest на Bridge pipe отклоняется, UI pipe
  параллельно отвечает на PingRequest (локально, без CM/KIMI). Contracts не содержит COM/запрещённых типов
Доказательство: SHA-256 из отчёта; IpcClientSession.cs:200–223; группа 21 тест 1 (Program.cs runner:4247–4340);
  группы 1–8
Статус: PASS
────────────────────────────────────────
ID: AR-03
Требование: Разделение ответственности Host / Bridge / AddIn; решения о доверии и разрешениях только на Host
Фактическая реализация: Доверие, consent и PilPermissionPolicy проверяются только в Host-сессии. Направление команд
  от клиента (PilGetCadStatus, PilPing, PilCancelOperation в сторону Host) отклоняется (switch только на 6
  допустимых Bridge→Host типов, остальное — отказ и закрытие). Сессия никогда не вызывает
  SaveAdapterAsync/SetAdapterStatusAsync
Доказательство: PilBridgeSession.cs:498–562,673–711,728–838; PilProtocol.cs:135–218; группы 18 (тест 10), 20, 22
  (WriteCallCount == 0)
Статус: PASS
────────────────────────────────────────
ID: AR-04
Требование: Прозрачность Bridge и отсутствие у него секретов, ключей, HMAC, SQLite, самостоятельной авторизации
Фактическая реализация: В проверенной E2E-цепочке группы 22 OpaqueBridgePipeProxy принимает в конструкторе только 2
  строки имён pipe и перекачивает byte[] кадров между двумя Named Pipes, не имея byte[]/ключа/secret store
  (проверено рефлексией и тестом подделки). Production внешнего .csproj Bridge пока нет — G-5
Доказательство: Program.cs runner:4461–4540, 4956–4994, 4498–4520; отчёт A.2
Статус: PASS
────────────────────────────────────────
ID: AR-05
Требование: Внешний процесс Bridge: FSM E.1, две физические связи T1/T2, уведомления PilLinkEvent при потере Host,
  фильтрация типов моста (B.3), ретрансляция PilCancelOperation
Фактическая реализация: Не реализованы в G-4: внешний Bridge — это режим тестового стаба внутри runner .exe, который
  только подключается к --host-pipe, читает кадры до EOF/закрытия stdin и выходит (до 15 с), к --addin-pipe не
  подключается и ничего не ретранслирует. План прямо относит это к G-5 (_V1.md:1022–1045)
Доказательство: Program.cs runner:2678–2740 (RunBridgeStubAsync); _V1.md:995,1015,1022–1045
Статус: DEFERRED
────────────────────────────────────────
ID: AR-06
Требование: L-Bridge-A: Bridge запускает/останавливает Host (не UI); старт только по явному существующему
  --bridge-exe; остановка только своего PID за ограниченное время; без --bridge-exe процесс не создаётся; OQ-V1-07
  отложен
Фактическая реализация: BridgeProcessController стартует один процесс через Interlocked только на существующий exe с
  --host-pipe/--addin-pipe. StopAsync: закрытие stdin → ожидание 5 с → Kill() только сохранённого PID → ожидание 5
  с, идемпотентно. Program.cs в finally останавливает Bridge и выходит кодом 0. UI (HostProcessManager) не менялся.
  Проверено на реальном дочернем Host
Доказательство: BridgeProcessController.cs:49–136; Program.cs:141,153–158,173–186; группа 21 тесты 1–2
  (runner:4247–4407)
Статус: PASS
────────────────────────────────────────
ID: AR-07
Требование: Отсутствие автоматического перезапуска Bridge
Фактическая реализация: Циклов, таймеров или обработчиков Exited для повторного запуска нет; Start() защищён от
  повтора и вызывается один раз в RunBridgeIntegrationSafelyAsync. Свойство RestartCount жёстко возвращает 0. Кодом
  перезапуск исключён; специального теста на гибель Bridge нет (см. F-NV-03)
Доказательство: BridgeProcessController.cs:23,28,49–82; Program.cs:181
Статус: PASS
────────────────────────────────────────
ID: AR-08
Требование: Отдельный Pipe с CurrentUserOnly, белый список и порядок PreAuth (PilHello, затем PilAuthResponse),
  PreAuth таймаут
Фактическая реализация: PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, maxNumberOfServerInstances = 1, до 3
  ограниченных повторов создания pipe без остановки чата. IsPreAuthAllowed = только PilHello/PilAuthResponse,
  handshakeStep запрещает повторный PilHello и PilAuthResponse не по порядку. Таймаут PreAuth (в тесте 1 с)
  закрывает молчащее соединение, после чего новый клиент входит
Доказательство: PilBridgeServer.cs:57–83,88; PilProtocol.cs:106–110; PilBridgeSession.cs:217–301,385–496; группа 18
  тесты 6,7,8,10,11,12 (критерий 3)
Статус: PASS
────────────────────────────────────────
ID: AR-09
Требование: HMAC-SHA256 handshake proofs (роли, назначение, MessageType, версия, контекст, IDs, оба nonce, Base64URL
  без padding, постоянное время сравнения)
Фактическая реализация: ClientProof и ServerProof — HMAC-SHA256 32 байта Base64URL (43 символа без =), вход с
  доменом, жёстко заданной ролью (AddIn/Host), purpose, MessageType, int32 LE версией, handshakeContextId (RequestId
  PilHello), AdapterId/AdapterInstanceId/BridgeInstanceId и сырыми 32 байтами обоих nonce. Строгий канонический
  декодер Base64URL. На Host сравнение через CryptographicOperations.FixedTimeEquals по декодированным байтам. На
  не-test pipe _secretStore == null → всегда AuthFailed (проверено процессным тестом)
Доказательство: PilHandshakeService.cs:34–147,328–337,366–395; группы 17, 18 (тесты 7,8), 21 (тест 3), 22 (тесты
  1,2)
Статус: PASS
────────────────────────────────────────
ID: AR-10
Требование: HKDF-SHA256: общий секрет — IKM, два независимых направленных ключа, контекст BridgeInstanceId +
  handshakeContextId, одинаковые ключи на Host и AddIn
Фактическая реализация: Строго по RFC 5869: salt = SHA256(CN || SN) (32 байта), PRK =
  HMACSHA256(key=salt).ComputeHash(sharedSecret) (sharedSecret — именно IKM), Expand T(1) = HMAC(PRK, info || 0x01)
  до 32 байт. info содержит домен, метку "K_HostToAddIn"/"K_AddInToHost", версию протокола, AdapterId,
  AdapterInstanceId, BridgeInstanceId, handshakeContextId; непустые контексты проверяются. Host (CreateForHost) и
  AddIn (CreateForAddIn) распределяют ключи зеркально и побайтово совпадают на живой сессии
Доказательство: PilHandshakeService.cs:163–235; PilBridgeSession.cs:483–492; PilProtectedTransport.cs:220–230;
  группа 23 тесты 1–2
Статус: PASS
────────────────────────────────────────
ID: AR-11
Требование: HMAC-SHA256 всех рабочих сообщений после handshake с покрытием всех полей, включая Payload и Sequence;
  отдельная оболочка без изменения UI IPC
Фактическая реализация: PilProtectedFrame (9 полей, свой [DataContract]/DataContractJsonSerializer UTF-8 без BOM
  поверх IpcFraming) сериализуется отдельно от IpcEnvelope (последний не менялся). MAC покрывает домен, версию
  протокола и оболочки, Direction, Sequence (int64 LE), MessageType, MessageId, RequestId, OperationId (с
  null-маркером 0/1) и точные UTF-8 байты Payload. Все кадры после handshake (включая AdapterRegistration, ответы и
  PilError) идут только через эту оболочку
Доказательство: PilProtectedTransport.cs:30–59,76–185; PilBridgeSession.cs:305–345,969–1016; группа 22 тесты «1,3»,
  «5,6,10»
Статус: PASS
────────────────────────────────────────
ID: AR-12
Требование: Защита от replay: монотонные 64-битные счётчики от 1 раздельно по направлениям, проверка MAC строго до
  обновления счётчика и до dispatch, повтор/меньшее отклоняются, пропуски допускаются
Фактическая реализация: VerifyInboundFrame выполняет: структура → MAC (FixedTimeEquals, ошибка AuthFailed без
  изменения счётчика) → совпадение Direction → атомарный TryAcceptInbound под lock (> last, >=1, пропуски разрешены)
  → Accepted=true, и только после этого сессия вызывает обработчик. Счётчики отправки и приёма независимы
Доказательство: PilProtectedTransport.cs:265–313; PilBridgeSession.cs:36–93,326–345; группа 22 тесты «4», «5,6,10»,
  «7,8,9» (контрпример повторной подачи seq=3 после отклонённого плохого MAC)
Статус: PASS
────────────────────────────────────────
ID: AR-13
Требование: Согласованное строгое поведение при исчерпании 64-битного счётчика (без переполнения и обработки
  пограничного кадра как рабочей операции)
Фактическая реализация: MaxNormalSequence = long.MaxValue - 1. Входящий long.MaxValue с валидным MAC ставит
  _inboundExhausted и возвращает false без записи в _lastInboundSequence → SequenceExhausted, сеанс закрывается до
  dispatch. Исходящий при достижении лимита выбрасывает SequenceExhausted до формирования/отправки кадра;
  CommandDispatchCount не растёт, сеанс уходит в Disconnected
Доказательство: PilBridgeSession.cs:32–35,74–111,769–778,820–829; PilProtectedTransport.cs:243–248,296–302; группа
  23 тесты 3–5
Статус: PASS
────────────────────────────────────────
ID: AR-14
Требование: Проверка AdapterId, AdapterInstanceId, BridgeInstanceId (формат, согласованность между сообщениями,
  привязка к сессии), версии протокола и Capabilities
Фактическая реализация: В кодеке все обязательные GUID и заданные опциональные GUID проверяются на точный lowercase
  "D" (ToString("D") Ordinal), пустые "" отклоняются. В PilHello на G-4 сервер дополнительно требует непустой
  AdapterId и BridgeInstanceId. AdapterInstanceId сверяется в PilAuthResponse и AdapterRegistration, вместе с
  AdapterId/BridgeInstanceId — в регистрации (Ordinal), проверяются AdapterKind="solidworks", ContractVersion=1,
  Capabilities только из 2 тегов Foundation
Доказательство: PilMessageCodec.cs:174–208,273–291; PilHandshakeService.cs:280–297,356–359;
  PilBridgeSession.cs:577–605,656–666; группа 18 тесты «3,4,5», Capabilities, группа 1–10
Статус: PASS
────────────────────────────────────────
ID: AR-15
Требование: Обработка некорректных, повторных и повреждённых кадров, ошибок аутентификации и отсутствие
  секретов/nonce/HMAC в логах
Фактическая реализация: Любая ошибка фрейминга/JSON/структуры, битый MAC, replay, открытый post-auth кадр или
  неожиданный тип переводят сессию в терминальный Disconnected с LastErrorCode и закрытием Stream в finally, не
  роняя PilBridgeServer и Host. Ответы об ошибках содержат общие безопасные строки ("Authentication failed." и
  т.п.). В классах Integration/ и AdapterSecretStore.cs вызовов Console/DiagnosticLogger нет вообще (grep = 0);
  Program.cs пишет только типы исключений Bridge
Доказательство: PilBridgeSession.cs:214–383,498–562; PilHandshakeService.cs:423–433; grep по Integration/
Статус: PASS
────────────────────────────────────────
ID: AR-16
Требование: Конфиденциальность рабочего Payload
Фактическая реализация: Payload передаётся открытым JSON внутри PilProtectedFrame: HMAC даёт целостность,
  подлинность и анти-replay, но не шифрует. Отчёт A.2/A.6 и PROGRESS.md честно это фиксируют, открытый payload
  зашифрованным не называют. Шифрование в параметрах OQ-V1-03 не утверждено
Доказательство: PilProtectedTransport.cs:55,152,981 (приёмка подтверждает отсутствие шифрования); отчёт A.6
Статус: DEFERRED
────────────────────────────────────────
ID: AR-17
Требование: Тестовая модель PairingGrant: 256 бит CSPRNG, TTL 5 минут, одноразовое атомарное погашение, AdapterId,
  разделение TestOnly/UserApproved, отсутствие записи PilAdapters
Фактическая реализация: PilPairingService хранит в памяти только SHA-256 хэш токена + AdapterId + ExpiresAtUtc,
  гранты создаются только при testMode=true и pipe SolidPilot.Test.* с согласием TestOnly. Погашение атомарно под
  lock, повторное — PairingGrantInvalid, на границе 300 с — PairingGrantExpired, чужой AdapterId не погашает,
  TestOnly не выдаёт UserApproved. Репозитория в полях/конструкторе нет. На проводе PairingGrant всегда отклоняется
  (PairingGrantInvalid)
Доказательство: PilPairingService.cs:28–209; PilHandshakeService.cs:361–364; PilPairingService группа 19
  (runner:3382–3448)
Статус: PASS
────────────────────────────────────────
ID: AR-18
Требование: Производственный Pairing с явным подтверждением пользователя и созданием/отзывом реальных записей
  PilAdapters (OQ-V1-04)
Фактическая реализация: Не реализован и не выполнялся — отложен решением OQ-V1-04 и запретами G-4. В не-TestOnly
  режиме PilBridgeSession требует HasExplicitConsent(..., UserApproved); провайдера по умолчанию нет →
  PairingRequired, Ready запрещён, записей нет (проверено отдельным тестом, хотя положительная ветка UserApproved
  тестом и не проверялась)
Доказательство: PilBridgeSession.cs:614–632; Program.cs:116–118; группа 18 тест UserApproved (runner:3875–3911);
  OQ-V1-04
Статус: DEFERRED
────────────────────────────────────────
ID: AR-19
Требование: Хранение секрета Adapter в Windows Credential Manager / реализация IAdapterSecretStore (см. также §5
  п.4)
Фактическая реализация: Подтверждено: в коде только интерфейс IAdapterSecretStore, строковый хелпер имени цели
  SolidPilot.Pil.Adapter.<AdapterId> и тестовые хранилища (internal PilTestFixtureSecretStore с публичным
  детерминированным вектором для дочерних процессов, in-memory фейки в тестах). CM-класса нет, Win32 Cred* не
  вызывается. Последствие: на любом pipe не-SolidPilot.Test.* в Program.cs передаётся bridgeSecretStore=null → ни
  один handshake не проходит (AuthFailed). Это безопасное Fail-Closed поведение, согласованное с запретом CM на G-4
Доказательство: AdapterSecretStore.cs:17–73; PilHandshakeService.cs:247–255,378–387; Program.cs:116–118; группа 19
  тест 1, группа 21 тест 3
Статус: DEFERRED
────────────────────────────────────────
ID: AR-20
Требование: Fail-Closed доверие адаптера и работа с PilAdapters / недоступной SQLite (OQ-V1-05)
Фактическая реализация: Доверие проверяется через GetAdapterAsync до Authenticated, повторно перед Ready и перед
  каждой диагностической командой. Revoked → PermissionDenied, отсутствие записи → PairingRequired,
  ошибка/повреждение SQLite или отсутствие репозитория → StorageUnavailable. Никаких in-memory фолбэков и
  восстановления Revoked → Active (сессия только читает). Во временных БД с реальным SqliteAdapterRegistryRepository
  проверены пустая таблица, Revoked и повреждённый заголовок файла БД; команда после сбоя хранилища не пишется в
  транспорт (CommandDispatchCount == 0)
Доказательство: PilBridgeSession.cs:459–470,609–612,673–711,740–756,796–810; группа 20 (runner:4015–4136), группа 18
  (runner:3875)
Статус: PASS
────────────────────────────────────────
ID: AR-21
Требование: Разрешение только ограниченной транспортной диагностики Host/IPC/версий без SQLite (OQ-V1-05) при
  отделении от команд доверенного адаптера
Фактическая реализация: Разделение зафиксировано в Core-политике (Diagnostic.Ping/GetCadStatus — строго адаптерные
  команды). На UI pipe локальный PingRequest работает без БД доверия и без CM. На плече T1 отдельный протокольный
  носитель транспортной диагностики (состояние плеча/версии без проверки PilAdapters) не реализован: и
  PingBridgeAsync (через Diagnostic.Ping политики) и GetCadStatusAsync требуют Ready и Active в репозитории.
  Конкретный носитель для T1 осознанно отложен к G-5/транспорту
Доказательство: PilPermissionPolicy.cs:65–71; PilBridgeSession.cs:791–810; PROGRESS.md:172,222; _V1.md:54,423,773
Статус: PARTIAL
────────────────────────────────────────
ID: AR-22
Требование: Политика разрешений и классификация только Host/Core: закрытый allowlist, Default Deny, Deny Overrides,
  scope, отсутствие доверия IsMutating, терминальность статусов в памяти
Фактическая реализация: PilPermissionPolicy классифицирует сама через фиксированный PilCommandClassifier
  (Diagnostic.Ping/Diagnostic.GetCadStatus), игнорирует extraProperties, проверяет Active, непустой AdapterId,
  Ready, точный scope и Deny Overrides (любой не-Allow эффект = Deny). Переходы статусов через
  PilSessionOperationRules (4 терминала неизменны, авто-повтор всегда false). Операции ведутся в памяти
  PilBridgeSession без PilOperationCoordinator.cs (по прямому указанию задания пользователя) и без таблицы
  PilOperations (по OQ-V1-02)
Доказательство: PilPermissionPolicy.cs:93–196; PilSessionOperationRules.cs:22–88; PilBridgeSession.cs:728–933;
  группы 11–14, 18
Статус: PASS
────────────────────────────────────────
ID: AR-23
Требование: Отмена операции по проводу (PilCancelOperation) и обработка на стороне приёмника (G-5 критерий 3)
Фактическая реализация: PilBridgeSession вообще не формирует исходящий PilCancelOperation: при локальном таймауте
  операции выставляется Failed/OperationTimeout (допустимо C.5:388), при отмене callerToken — Cancelled, но на
  удалённую сторону кадр отмены не отправляется. Входящий PilCancelOperation от Bridge отклоняется по направлению
  (корректно). Передача PilCancelOperation через Bridge к симулятору прямо входит в критерии G-5 (_V1.md:1037,1042),
  а не в критерии G-4
Доказательство: PilBridgeSession.cs:718–838 (отсутствие PilCancelOperation), :865–883; PilProtocol.cs:201–203;
  _V1.md:1042
Статус: DEFERRED
────────────────────────────────────────
ID: AR-24
Требование: AC-01: операции не привязаны к токену UI pipe; разрыв UI pipe не прерывает Bridge-операции; запрет
  авто-повтора при reconnect
Фактическая реализация: OperationCts операций связан только с _hostShutdownToken процесса Host и таймаутом
  (CreatePending), UI pipe никаких ссылок на Bridge-сессию не имеет. При разрыве UI pipe дочерний Host продолжает
  работать, Bridge-сессия остаётся живой (проверено на реальном процессе). При reconnect создаётся новая сессия с
  новым HostSessionId, CommandDispatchCount = 0, ни одна старая команда не повторяется, поздние ответы игнорируются
Доказательство: PilBridgeSession.cs:840–858,935–967; группа 21 тест 1 (runner:4284–4304), группа 18 тест 18
  (runner:3956–4011)
Статус: PASS
────────────────────────────────────────
ID: AR-25
Требование: Отсутствие таблицы PilOperations и персистентного аудита операций в Foundation (см. §5 п.6)
Фактическая реализация: Таблица PilOperations не создаётся: миграция v2 создаёт только PilAdapters (5 колонок, без
  лишних индексов), что явно проверяется тестами схемы. Соответствует OQ-V1-02 и F.5.2; персистентный реестр и
  реконсиляция AC-01 обязательно возвращаются до первой изменяющей команды. PilBridgeSession использует чтение из
  репозитория, схема не менялась после G-3
Доказательство: SchemaMigrator.cs:10,50–69,148–155; группа 15 (runner:2272 и далее, 42 проверки); _V1.md:742–756,975
Статус: PASS
────────────────────────────────────────
ID: AR-26
Требование: Потеря связи со стороны AddIn: прекращение приёма новых операций, попытка безопасной отмены, запрет
  дальнейших действий при невозможности отмены, неизвестный результат до синхронизации (см. §4.3)
Фактическая реализация: Со стороны Host подтверждено на pipe: операции переходят в Interrupted, OperationCts
  отменяется, новые операции отклоняются без записи в транспорт, поздние ответы игнорируются. Со стороны AddIn
  проверка разорвана на две части: (а) в группе 22 на реальном разрыве двух pipe проверяется только, что
  SimulatedE2EClient увидел EOF (addInSawClose) — у этого класса нет состояния Suspended, HostSessionId или
  локальной активной операции; (б) флаги
  Suspended/CanAcceptOperations=false/SafeCancelAttempted/OutcomeUnknownPendingSync проверяются на отдельном
  in-memory POCO SimulatedAddInNode путём прямого ручного вызова OnHostIpcLost(), без связи с pipe, без поля
  HostSessionId и без модели ветки «безопасная отмена невозможна». Полная проводная проверка E.2 отнесена планом к
  G-5
Доказательство: PilBridgeSession.cs:935–960; Program.cs runner:2810–2843, 3823–3871, 5025–5034; _V1.md:605,1044
Статус: NOT VERIFIED
────────────────────────────────────────
ID: AR-27
Требование: Переподключение, одна активная сессия и вытеснение старой сессии новой при валидном входе (R-09),
  таймаут регистрации (E.3)
Фактическая реализация: Переподключение после закрытия старого pipe работает (новый handshake, новый HostSessionId,
  без авто-повтора). Но: (1) таймаута ожидания AdapterRegistration в Authenticated нет — после входа readToken =
  hostShutdownToken; (2) вытеснения активной старой сессии нет, живого реестра AdapterId → сессия нет, а
  последовательный цикл с maxNumberOfServerInstances = 1 не принимает второй клиент, пока первая сессия не
  завершится
Доказательство: PilBridgeSession.cs:225,294–299,607; PilBridgeServer.cs:52–154; группа 18 тест 18 (подключает c2
  только после c1.Close()); _V1.md:555,628,999,1185 против :666
Статус: PARTIAL
────────────────────────────────────────
ID: AR-28
Требование: Переносимость необходимых криптографических механизмов в AddIn .NET Framework 4.8 и отсутствие
  зависимости AddIn от ApplicationHost
Фактическая реализация: Алгоритмы (HMACSHA256, SHA256, ручной HKDF-Expand, DataContractJsonSerializer) полностью
  доступны в BCL .NET Framework 4.8 (проверено эмпирически в CLR 4.8.9310.0). Однако текущий общий код
  (PilCryptoPrimitives, PilProtectedFrameCodec, PilEndToEndEndpoint, PilSessionSequenceGuard) живёт в
  ApplicationHost (net10.0 Exe) и использует API, отсутствующие в .NET 4.8 BCL:
  CryptographicOperations.FixedTimeEquals, статический RandomNumberGenerator.GetBytes(int), System.Text.Json
  (ExtractOperationId), плюс PilSessionSequenceGuard вложен в файл сессии с зависимостями на Core-политику.
  Ссылаться на ApplicationHost AddIn net48 не может (R-02/H.3: только Contracts + BCL). Поэтому без отдельного
  решения о переносе/адаптации общего кода AddIn не собрать
Доказательство: Эмпирическая проверка типов в PowerShell 5.1 (CLR .NET 4.8.9310.0);
  PilProtectedTransport.cs:7,283,325; PilHandshakeService.cs:66,205,239; PilBridgeSession.cs:30; _V1.md:521,1180
Статус: PARTIAL

Отдельная проверка 7 ранее зафиксированных вопросов (§5 задания)

№: 1
Вопрос: «20 обязательных GUID-полей» против арифметики 14 в документации G-1
Результат проверки: В текущем файле Report_G-1 - Contracts и DTO.md формулировки про 20 GUID нет: строки 55 и 85
  прямо указывают 14 обязательных GUID с точной арифметикой 4 + 7 + 3 = 14 (и 5 опциональных GUID, 33 строки, 38
  обязательных полей всего, с поясняющей поправкой в строке 87 о старом первом раунде). Поиск git log --all -S"20
  обязательных" по локальным коммитам совпадений не дал. Фактический PilMessageCodec.ValidatePayloadSemantics
  (PilMessageCodec.cs:172–254) содержит ровно 14 обязательных и 5 опциональных GUID (пересчитано по коду). На
  реализацию и безопасность G-4 это не влияет — код работает с правильными 14 полями, а для G-4 handshake сервер
  дополнительно требует AdapterId/BridgeInstanceId непустыми.
────────────────────────────────────────
№: 2
Вопрос: DefaultCommandTimeoutSeconds = 30 — предварительное значение
Результат проверки: Подтверждено: PilProtocol.cs:19–20 содержит комментарий proposed in plan C.3; overridable by
  session configuration later, используется как настраиваемый дефолт PilBridgeSessionOptions.OperationTimeout
  (PilBridgeSession.cs:20). Нигде в отчёте G-4 или PROGRESS.md не выдаётся за окончательно согласованное решение —
  статус предварительного параметра соблюдён.
────────────────────────────────────────
№: 3
Вопрос: AdapterId при Success=true не обязателен в общем G-1 кодеке — не нарушает ли G-4
Результат проверки: Фактическую реализацию G-4 не нарушает. На пути G-4 ValidateHelloEnvelope отклоняет пустой
  AdapterId (при этом GetPayload проверяет его как канонический lowercase GUID, PilMessageCodec.cs:178), а
  VerifyAuthResponseAsync при Success=true всегда заполняет AdapterId = hello.AdapterId
  (PilHandshakeService.cs:397–403) и до отправки успеха вызывается проверка Active в репозитории. Тест группы 18
  (runner:3473) явно проверяет auth.AdapterId == aid. Условие остаётся невыполненным только в общем синтаксическом
  кодеке PilMessageCodec (как и решено на G-1) — влияет лишь на гипотетического внешнего вызывающего кодека без
  серверной проверки (отнесено к TECHNICAL DEBT, F-TD-06).
────────────────────────────────────────
№: 4
Вопрос: Отсутствие производственной CM-реализации IAdapterSecretStore — последствия и граница G-4
Результат проверки: Подтверждено полностью. Граница ответственности G-4 — предоставить интерфейс
  IAdapterSecretStore, проверку доверия/согласия и тестовые хранилища на изолированных SolidPilot.Test.* pipe без
  вызова CM (это прямо запрещалось заданием G-4 и решением OQ-V1-04, перекрывающими строку AdapterSecretStore.cs из
  плана F.2). Последствие: до этапа реального Pairing/CM ApplicationHost на штатном имени Bridge pipe
  (SolidPilot.ApplicationHost.bridge.v1) не способен аутентифицировать ни одного клиента (AuthFailed) — это
  безопасное Fail-Closed поведение, а не скрытая дыра, но означает, что реальная эксплуатационная аутентификация
  адаптера пока недоступна.
────────────────────────────────────────
№: 5
Вопрос: Pairing только тестовый / in-memory
Результат проверки: Подтверждено. Отчёт G-4 (§11.1.3, A.6, B) и PROGRESS.md честно не выдают его за
  производственный. PilPairingService физически не имеет доступа к репозиторию, а проводной PairingGrant
  отклоняется. Тестовые записи Active/Revoked создаются только в памяти фейков или во временных БД %TEMP% и являются
  проверкой механики/автомата, а не сопряжением.
────────────────────────────────────────
№: 6
Вопрос: PilOperations не создана — соответствие границе V1
Результат проверки: Полностью соответствует согласованной границе: OQ-V1-02 (РЕШЁН), F.5.2 (_V1.md:742–756),
  сокращённый G-3 (:973–980) и критерии G-4 (:1016) прямо исключают PilOperations на этом этапе. Создание
  PilOperations сейчас было бы нарушением V1. Требование остаётся в силе как жёсткое условие ввода до первой
  изменяющей CAD-команды.
────────────────────────────────────────
№: 7
Вопрос: Реальная интеграция с SOLIDWORKS/COM не проверялась
Результат проверки: Подтверждено: ни код, ни тесты не обращаются к SOLIDWORKS/Interop/COM (в src/ нет ссылок на
  SolidWorks.Interop.*, SLDWORKS.exe тестами не запускался). Во время приёмки на машине был открыт пользовательский
  SLDWORKS.exe (PID 13500) — он не использовался и не изменялся. Это ограничение доказательной базы (NOT VERIFIED
  для реальной интеграции с SW2019), а не дефект G-4: проверка живого SOLIDWORKS относится к запрещённому до трёх
  условий G-7 (_V1.md:35,1086).

3. Результаты проверки безопасности

3.1. Криптография (Host ↔ AddIn)

- Кто реально участвует в аутентификации и целостности:
  - Host (PilHandshakeService + PilBridgeSession + PilEndToEndEndpoint на стороне Host) читает секрет через свой IAdapterSecretStore (на G-4 — только в тестовом контуре), вычисляет ServerProof, проверяет ClientProof, выводит ключи и проверяет/ставит HMAC каждого post-handshake кадра.
  - Конечный узел AddIn в проводных тестах E2E реально представлен SimulatedE2EClient (runner Program.cs:2970–3086): сам вычисляет ClientProof, имеет Endpoint с ключами, проверяет MAC и sequence входящих кадров и подписывает исходящие.
  - Bridge в E2E-тестах (OpaqueBridgePipeProxy) и в Program.cs серверной сессии не получает ни IAdapterSecretStore, ни производных ключей, ни PilEndToEndEndpoint и HMAC не выполняет. На проводе секрет и ключи никогда не передаются (только nonce, HMAC-продукция и защищённые кадры). Поля PilEndToEndEndpoint _sendKey/_receiveKey — private readonly byte[] без публичных геттеров (ключи достаются тестами только через приватную рефлексию).
- HKDF-SHA256: корректный RFC 5869 Extract/Expand. Секрет — IKM, nonce — в соль (SHA256(CN||SN)), а не вместо секрета. Дефект первичной версии G-4 (вывод из публичных nonce без секрета) устранён и проверен тестом смены секрета (runner:3330–3334,5106–5108). Привязка info к направлению, версии, AdapterId, AdapterInstanceId, BridgeInstanceId и handshakeContextId предотвращает перенос ключей между сессиями/экземплярами/мостами. Постоянный секрет в открытом виде по сети не передаётся.
- Handshake HMAC и взаимность: разделение по ролям Host/AddIn, назначению, MessageType, домену и контексту исключает подмену ServerProof под ClientProof. Ограничение доказательности: клиентский SimulatedE2EClient вычисляет LastServerProofVerified (runner:3002), но не прерывает handshake при false и негативного теста на неверный ServerProof нет — проверка владения секретом сервером на клиентском суррогате подтверждена только позитивным совпадением флага (F-MIN-01). Серверная генерация ServerProof при этом корректна.
- MAC рабочих кадров: канонический бинарный формат с длинами (не сериализованный JSON с переменным порядком полей) покрывает домен, обе версии, направление, Sequence, все идентификаторы сообщения/запроса/операции и точные байты Payload — изменение пробела внутри Payload ломает MAC (проверено тестом f.Payload + " ").
- Replay: порядок «MAC → Direction → Sequence → dispatch» соблюдён фактически. Счётчик не сдвигается ни при плохом MAC, ни при чужом направлении, ни при повторе/уменьшении. Разные ключи направлений отсекают отражённые кадры до проверки направления (отражённый кадр не проходит MAC приёмника — проверено тестом «4»). Пропуски разрешены (осознанный монотонный, а не непрерывный счётчик — OQ-V1-03). Граница long.MaxValue исключает переполнение и не исполняется как операция ни входящим, ни исходящим путём.
- Чего HMAC не даёт (зафиксировано явно):
  - Конфиденциальности нет — Payload открыт для чтения посредником.
  - Защиты от отбрасывания кадров/DoS посредником нет: Bridge может физически не доставить кадр; пропуск номера sequence допустим, поэтому следующие кадры продолжают приниматься, а потерянный ответ ограничивается таймаутом операции. Это свойство транспортной модели V1, а не ошибка MAC.
  - При ошибке верификации на Host сеанс полностью и немедленно закрывается (Disconnected), а не только отклоняет один кадр и продолжает слушать дальше (PilBridgeSession.cs:327–331). Для анти-replay это строгий и безопасный режим (отказ сеанса), но его следует учитывать при эксплуатации: единичная помеха/атака ретранслятора рвёт всю сессию, а повторная операция автоматически не запускается.

3.2. Pairing

- Тестовый PilPairingService реализован аккуратно: токен 32 байта CSPRNG в каноническом Base64URL, в словаре хранится SHA-256 от токена (не сам токен), TTL проверяется строго (>= ExpiresAtUtc → истёк), однократность атомарна под lock, чужой AdapterId или отказ согласия грант не сжигает. Репозитория у сервиса нет — записи PilAdapters невозможны физически.
- На проводе PairingGrant полностью заблокирован (PilHandshakeService.cs:361–364).
- Разделение четырёх функций из AC-04 (аутентификация ≠ авторизация ≠ согласие человека ≠ изоляция) в коде выдержано: ClientProof не даёт Ready сам по себе без проверки Active в репозитории и провайдера согласия; TestOnlyPairingConsentProvider жёстко привязан к имени SolidPilot.Test.* и физически не возвращает согласие для UserApproved.
- Это не производственный Pairing (OQ-V1-04): реальное согласие человека, выпуск секрета при сопряжении и его безопасная доставка в AddIn без раскрытия Bridge в модели shared ещё не спроектированы в коде и требуют отдельного будущего решения (в модели shared при передаче постоянного секрета от Host/CM в AddIn посредник-Bridge не должен его видеть — этот транспорт сопряжения нужно спроектировать отдельно при закрытии OQ-V1-04).

3.3. Bridge

- Прозрачность и отсутствие секретов: подтверждены для тестового ретранслятора и отсутствия канала утечки ключей из Host-сессии. Внешний production Bridge в G-4 отсутствует намеренно (G-5).
- Не доверяется Bridge в разрешениях: даже если ретранслятор злонамеренно изменит MessageType на команды или UI HostShutdownRequest, после handshake кадр либо не пройдёт MAC, либо (если подписан самим скомпрометированным AddIn) попадёт в switch HandleAuthenticatedMessageAsync, который пропускает только 6 допустимых входящих типов; политика разрешений выполняется только внутри Host при отправке Host-инициированных команд. Записать/отозвать доверие через сессию невозможно.
- Направления ролей Named Pipe: на стороне Host сервером pipe является PilBridgeServer (CurrentUserOnly), клиентом — Bridge. На T2 в тестовой группе 22 сервером pipe является тестовый OpaqueBridgePipeProxy (AddIn-сторона — клиент SimulatedE2EClient), тогда как целевая плановая топология B.2 (_V1.md:273) и G-5 (:1029) для T2 задаёт сервером pipe сам AddIn, а клиентом Bridge. Для чистой E2E-проверки внутри одной тестовой сети это допустимый тестовый дубль (по Named Pipe байты идентичны), но топология pipe-серверов на T2 в G-4 зеркальна относительно итоговой G-5 — учесть при G-5, чтобы не принять тестовую роль сокета за целевую.
- Вспомогательный барьер PID/пути образа: реализован через GetNamedPipeClientProcessId + QueryFullProcessImageNameW (PilBridgeServer.cs:111–122,157–194). Проверяется только если задан ExpectedClientImagePath (в Program.cs:127 — только при заданном существующем --bridge-exe). Если OpenProcess/GetNamedPipeClientProcessId не удался (clientPid <= 0 или путь null), проверка пути молча пропускается — как и заявлено, это лишь дополнительный фильтр, никогда не заменяющий ACL и HMAC. Тест несовпадения пути есть (runner:3941–3953).

3.4. IPC и изоляция каналов

- UI pipe остаётся на неизменном IpcServer/IpcClientSession; PIL использует собственную проверку PilMessageCodec.ValidateEnvelope и IsKnown — UI типы (HostShutdownRequest, ChatCompletionRequest, SetApiKeyRequest) отклоняются как UnknownMessageType с закрытием соединения.
- IpcFraming обеспечивает 4-байтный LE префикс и лимит MaxMessageBytes (1 MiB); ошибка фрейминга закрывает сессию (поток не рассинхронизируется).
- После PilAuthResult открытые PIL-конверты больше не принимаются — только PilProtectedFrame с Version=1 и корректным MAC; подмена открытым конвертом закрывает сеанс (UnprotectedPostAuthFrame).
- Записи сериализуются _writeGate с таймаутом записи; чтение разблокируется закрытием Stream в finally/TerminateSession.

3.5. Обработка отказов

- Потеря Host IPC / плеча T1 (Host жива): активные нетерминальные операции в памяти переходят в Interrupted через PilSessionOperationRules, их CTS отменяются, поздний ответ уже не сможет перезаписать статус (TryRemove + терминальность). Новые операции на завершённой сессии возвращают Rejected без обращения к транспорту.
- Недоступность SQLite: Fail-Closed без единого обхода на всех этапах (Authenticated, Ready, команда). При сбое инициализации БД на старте Program.cs обнуляет persistenceService, но оставляет connManager не-null и создаёт SqliteAdapterRegistryRepository (Program.cs:91–97,119): при отсутствии таблицы/повреждённой БД запрос упадёт с исключением SQLite, которое ловится в CheckAdapterTrustAllowedAsync → StorageUnavailable (проверено повреждением заголовка файла БД в группе 20). Доверие не подтверждается.
- Таймаут операции и отмена вызывающим: локальный таймаут даёт Failed с OperationTimeout (разрешено C.5), отмена callerToken — Cancelled. Несмотря на отмену, удалённой стороне PilCancelOperation не отправляется (отложено на G-5).
- Изоляция чата и штатное завершение: фоновая задача Bridge полностью изолирована перехватом ошибок (RunBridgeIntegrationSafelyAsync), Host корректно останавливает дочерний процесс Bridge в finally и выходит с кодом 0 (подтверждено процессными тестами за ≤ 10 с).

4. Проверка тестирования

4.1. Независимо воспроизведённые мной результаты

- Запуск: существующий собранный бинарник integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe запущен напрямую без dotnet build (чтобы не писать файлы в obj//bin/ по запрету §3 задания). Результат:
  - SUMMARY: Passed = 2508, Failed = 0, Total = 2508, код возврата 0.
  - По группам: 1–16 = 100, 33, 91, 50, 320, 250, 34, 53, 667, 76, 37, 87, 191, 62, 42, 29 (итого 2122); 17 = 45; 18 = 102; 19 = 23; 20 = 11; 21 = 25; 22 = 142; 23 = 36. Побитово совпадает с разбивкой раздела B.Финал отчёта и PROGRESS.md п. 6.
  - Skipped = 0 — механизма пропуска тестов в runner физически нет (RunTest увеличивает только _passedCount или _failedCount, Total = _passedCount + _failedCount).
- Подтверждение соответствия исполняемых файлов исходникам без пересборки:
  - Бинарники Pil.G1.Contracts.Tests.exe и SolidPilot.ApplicationHost.exe в bin/Release/net10.0 имеют mtime 2026-12-28 20:28:42–20:28:45, что позже времени последнего изменения исходников G-4.2 (20:17) и позже коммита 1a19367 (20:22:28); коммит 67950f2 добавил только PROGRESS.md.
  - SHA-256 исходников PilProtectedTransport.cs, Program.cs, PilProtocol.cs, SchemaMigrator.cs, IpcEnvelope.cs, IpcMessageCodec.cs, WindowsCredentialStore.cs, IpcServer.cs совпадают с эталонами отчёта, git status и git diff пусты.
  - Сами команды dotnet build (и заявленное в отчёте «0 ошибок, 0 предупреждений» от свежей сборки) в рамках этой приёмки повторно не выполнялись из-за прямого запрета создавать новые файлы (§3). Ранее зафиксированные свежие сборки 0/0 в PROGRESS.md §6 и мой запуск готовых Release-бинарников подтверждают работоспособность собранного Release-контура; факт отсутствия предупреждений компилятора без пересборки независимо не перепроверен (честная пометка, не влияет на тестовый исход).
- Подтверждение безопасности прогона (проверено мной независимо от встроенных проверок runner):
  - Изоляция в коде runner установлена до запуска: Main выставляет SOLIDPILOT_DB_PATH на GUID-файл в %TEMP% до любых групп (runner:51–61); все G3TempDb и дочерние Host создаются в новых папках с чистым GUID "N" именем прямо в Path.GetTempPath() с проверкой принадлежности %TEMP%, отсутствия вхождения в

  Thought for 3s

%LOCALAPPDATA%\SolidPilot, выставлением SOLIDPILOT_DB_PATH на проверенный путь и удалением только после SqliteConnection.ClearAllPools() (runner:2130–2204); дочерние Host получают SOLIDPILOT_DB_PATH в собственном ProcessStartInfo.Environment (runner:4167); все pipe — случайные SolidPilot.Test.UI.<guid>, SolidPilot.Test.Bridge.<guid>, SolidPilot.Test.AddIn.<guid> (и одна проверка имени SolidPilot.NonTest.G4.<guid>, не равного штатному имени Bridge pipe). Перед запуском отдельно проверено отсутствие запущенных процессов runner/Host.
- Фактически после прогона: независимая сверка метаданных пользовательской БД %LOCALAPPDATA%\SolidPilot\solidpilot.db (без открытия файла — только Length и LastWriteTimeUtc) показала неизменность (Length=36864, LastWriteTimeUtc=2026-12-26T11:08:07.2462756Z до и после); контрольный тест runner на неизменность этой БД тоже прошёл. Оставшихся процессов Pil.G1.Contracts.Tests и SolidPilot.ApplicationHost — 0. Пользовательский SLDWORKS.exe (PID 13500) остался нетронутым. Временные GUID-папки моего прогона в %TEMP% удалены (единственная найденная 32-hex GUID-папка в %TEMP% датирована 12:06 — за 8 часов до моего прогона, мною не создавалась и не удалялась). git status после прогона полностью чист.

4.2. Что реально покрыто тестами и границы доказательной базы

- Классы тестов:
  - Unit-тесты (без процессов/pipe/SQLite): группы 1–14 (контракты, кодек, направления, Core policy/классификатор/правила) и большая часть групп 17 и 19 (криптопримитивы, счётчики, TTL и одноразовость грантов через инжектируемые часы).
  - Локальные integration-тесты (in-process PilBridgeServer на реальных Named Pipes + InMemoryAdapterSecretStore/InMemoryAdapterRegistry либо настоящий SqliteAdapterRegistryRepository на временных БД): группы 18 и 20, а также клиентская половина группы 22.
  - Процессные integration-тесты (реальный дочерний ApplicationHost.exe с отдельным окружением и временной БД, UI pipe клиент, дочерний процесс Bridge-стаб): группа 21 (3 сценария, 25 проверок).
  - E2E по двум Named Pipes с непрозрачным посредником (в пределах одного тестового процесса, с in-process PilBridgeServer и тестовым SimulatedE2EClient): группа 22 (8 RunTest-сценариев, 142 проверки) и группа 23 (5 сценариев, 36 проверок, в т.ч. живые сессии на границе счётчика).
  - Живых SOLIDWORKS/COM-тестов нет и не заявляется (отчёт A.6 и PROGRESS.md прямо ограничивают выводы каркасом на симулированном узле).
- Сильные стороны тестов:
  - Все 6 критериев готовности G-4 из _V1.md реально проверены, включая трудные для подделки случаи: параллельная работа UI PingRequest при активной Ready Bridge-сессии и переживание Bridge-сессией разрыва/переподключения UI pipe на отдельном дочернем процессе (AC-01); отклонение HostShutdownRequest на Bridge pipe без остановки Host; отказ публичного тестового вектора на pipe не-SolidPilot.Test.* на реальном дочернем Host; Fail-Closed с настоящим повреждённым SQLite-файлом; контрпример доказательства «MAC до счётчика» (повторная подача валидного кадра с тем же номером после отклонённого кадра с битым MAC).
  - Граница SequenceExhausted проверена и на unit-уровне, и на живой сессии Host с валидно подписанным кадром Sequence = long.MaxValue и реальным исходящим лимитом. Использование рефлексии SetPrivateField для подвода 64-битного счётчика к границе — корректный способ тестировать предел без 2^63 итераций (подменяется только стартовое внутреннее состояние счётчика, не проверяемый MAC/код).
- Ограничения доказательной базы (не приравнивать к проверке на SOLIDWORKS или production-готовности):
  a. Общий production-код на обоих концах: и Host, и тестовый AddIn (SimulatedE2EClient) используют один и тот же класс PilEndToEndEndpoint и PilCryptoPrimitives из ApplicationHost (runner:3024,3060). Это доказывает совместимость ключей и направлений внутри одной реализации, но не проверяет независимую клиентскую реализацию и не исполнялось под CLR .NET Framework 4.8 (runner — net10.0).
  b. Смешанная роль клиента в группах 18 и 20/21: вне группы 22 скриптовый pipe-клиент T1 сам вычисляет ClientProof по тестовому секрету/публичному вектору (т.е. совмещает транспортный порт Bridge и криптографическую роль AddIn). Сквозное разделение «непрозрачный Bridge ↔ конечный AddIn на двух pipe» доказано только для in-process сервера Host в группах 22–23 — в дочернем процессе ApplicationHost.exe группы 21 внешний процесс Bridge между двумя плечами не работал (в G-4 это допускалось _V1.md:995, полная схема — G-5).
  c. Жизненный цикл и аварии процессов: BridgeProcessController проверен на старте ровно одного PID и штатной остановке при UI HostShutdownRequest. Тестовый Bridge-стаб (RunBridgeStubAsync) не имеет T2, автоматически завершается через 15 с и не передаёт PilLinkEvent. Тестов на внезапное падение/убийство дочернего Bridge (проверка, что Host его не перезапускает и UI чата продолжает работать — RestartCount тестами вообще не вызывается) и на аварийное убийство Host под реальным Job Object UI (KILL_ON_JOB_CLOSE, проверка отсутствия осиротевшего Bridge) в наборе нет. В группе 21 Host стартовал runner'ом напрямую вне Job Object UI (runner:4160–4171), хотя под штатным UI контейнер Job наследуется дочерним Bridge по механике Windows.
  d. Поведение AddIn на потере связи доказано на отсоединённом POCO с ручным вызовом метода, а не реакцией тестового узла AddIn на реальный разрыв pipe (AR-26), причём ветка «безопасная отмена невозможна → дальнейших действий нет до сверки» в модели вообще не написана.
  e. Мелкие пробелы негативных тестов: нет негативного теста на неверный ServerProof с отказом клиента (F-MIN-01); нет теста второго подключения при ещё живой первой сессии (R-09); нет теста истечения времени ожидания AdapterRegistration после успешного ClientProof (такого таймаута нет в коде — F-MAJ-01). Положительная ветка реального UserApproved-провайдера сознательно не реализована (OQ-V1-04).
  f. Диагностическое свойство LastDispatchedMessageType: в PilBridgeSession.cs:501 оно присваивается на входе в HandleAuthenticatedMessageAsync — до валидации внутреннего DTO и проверки состояния. Поэтому оно корректно доказывает «не дошло до обработчика» для отказов MAC/sequence/пограничного счётчика (они отсекаются раньше, в RunAsync:326–332), но для кадра с валидным MAC и битым внутренним JSON значение свойства уже изменится до выхода по ошибке DTO. Безопасность это не нарушает (сессия всё равно закрывается), но трактовать свойство как «внутренний DTO успешно валидирован» нельзя.
  g. Модификации проверяемых секретов: группы 18/20/21 в основном используют публичный детерминированный вектор PilTestSecretFixture; группа 22 по умолчанию использует свежий случайный 32-байтный CSPRNG секрет (runner:4567), что является корректной проверкой реальной криптостойкости канала.

5. Замечания

Категории: BLOCKER — 0, MAJOR — 3, MINOR — 4, TECHNICAL DEBT — 6, NOT VERIFIED — 4. Ссылки на номера строк даны по фактическому коду HEAD.

ID: F-MAJ-01
Компонент / документ: PilBridgeSession (ApplicationHost/Integration/PilBridgeSession.cs)
Фактическое состояние: После успешного ClientProof состояние становится Authenticated и ждёт AdapterRegistration без
  таймаута; readToken берётся от hostShutdownToken, а не от таймаута. Registering выставляется лишь синхронно внутри
  обработки уже пришедшего кадра регистрации
Требование: _V1.md E.3 (:628 «таймаут регистрации … → Disconnected»), C.5 (:386–389 таймауты ожидания handshake и
  команд против зависаний)
Доказательство: PilBridgeSession.cs:225 (readToken = SessionState == PreAuth ? preAuthCts.Token :
  hostShutdownToken), :297, :607; тест таймаута есть только для PreAuth до Authenticated (runner:3778–3821)
Влияние на безопасность / работоспособность: Безопасность/доверие не обходится (Ready без регистрации не выдаётся).
  Но зависший или умышленно замолчавший после входа клиент бессрочно занимает единственный слот последовательного
  PilBridgeServer (maxNumberOfServerInstances = 1, PilBridgeServer.cs:57–60,142): новый Bridge не подключится до
  перезапуска Host или внешнего разрыва старой сессии
Классификация: MAJOR
────────────────────────────────────────
ID: F-MAJ-02
Компонент / документ: PilBridgeServer / Program.cs / модель сессий Host
Фактическое состояние: Нет вытеснения старой сессии новой при валидном повторном входе с новым AdapterInstanceId,
  нет живого реестра активных соединений по AdapterId (с ReferenceEquals-удалением) и не используется код
  AdapterAlreadyConnected. Вместо этого жёсткий последовательный цикл одного pipe instance: новый клиент физически
  не подключается, пока старый session.RunAsync не завершится
Требование: R-09 (_V1.md:1155,1185 «вытесняет старую сессию»), D.2 п.5 (:555), E.3 (:623,630), входное условие G-4
  (:999). При этом F.2 (:666 и A.6) явно задаёт maxNumberOfServerInstances = 1 и последовательный цикл — внутреннее
  противоречие текста плана
Доказательство: PilBridgeServer.cs:52–154 (один await session.RunAsync в цикле, только свойство LastSession);
  Program.cs:130–140 (словаря сессий нет); тест 18 (runner:3965–3983) подключает c2 только после c1.Close()
Влияние на безопасность / работоспособность: Безопасность не нарушена: двух параллельных активных сессий в V1
  никогда не возникает. Но если старый Bridge ещё жив, а его процесс перезапустили/второй валидный Bridge пытается
  войти — старый Bridge сам не вытесняется и новый вход блокируется до закрытия старого соединения. Требуется явное
  решение: реализовать R-09 либо согласованно закрепить строго серийную модель до G-5
Классификация: MAJOR
────────────────────────────────────────
ID: F-MAJ-03
Компонент / документ: Общий E2E-код: PilCryptoPrimitives (PilHandshakeService.cs), PilProtectedTransport.cs,
  PilSessionSequenceGuard (PilBridgeSession.cs)
Фактическое состояние: Переиспользуемый обеими сторонами код живёт в ApplicationHost (net10.0 Exe с SQLite и
  Host-кодом) и не соберётся под net48 без правок: использует CryptographicOperations.FixedTimeEquals (строки
  PilProtectedTransport.cs:283, PilHandshakeService.cs:205,239,392), статический RandomNumberGenerator.GetBytes(int)
  (PilHandshakeService.cs:66, AdapterSecretStore.cs:71) и System.Text.Json JsonDocument
  (PilProtectedTransport.cs:7,325). PilSessionSequenceGuard физически находится внутри PilBridgeSession.cs.
  Эмпирическая проверка в .NET Framework 4.8.9310.0 (PowerShell 5.1, CLR 4.0.30319.42000): CryptographicOperations
  отсутствует в mscorlib/System.Core/фасаде netstandard.dll, статических перегрузок RNG.GetBytes нет,
  System.Text.Json в BCL нет; при этом HMACSHA256, SHA256 и DataContractJsonSerializer (в
  System.Runtime.Serialization.dll) есть
Требование: CLAUDE.md §3 (AddIn .NET 4.8), H.2 п.1 / H.3 п.1 R-02 / G-5 критерий 1 (_V1.md:1166,1180,1040: AddIn и
  Bridge ссылаются только на Contracts + BCL, без ссылок на ApplicationHost/Core и без новых NuGet), AC-02 (DLL
  Bridge/AddIn не грузятся в Host и наоборот), _V1.md:521 (сравнение HMAC простым циклом C#, т.к.
  CryptographicOperations нет в netstandard2.0)
Доказательство: Перечисленные файлы и строки; результат проверки типов в реальном CLR 4.8 на этой машине (все три
  типа/API — отсутствуют; HMACSHA256/SHA256/DataContractJsonSerializer — True); F.6.5 (_V1.md:879–880)
Влияние на безопасность / работоспособность: На G-4 runtime влияния нет (G-4 живёт внутри Host по F.2 и тесты
  проходят). Последствие для будущего: AddIn net48 не может сослаться на эту реализацию; без выноса общих
  примитивов/оболочки в BCL-only слой (совместимый с netstandard2.0/C# 7.3, либо согласованная схема общего
  исходного кода без новых проектов Solution) и замены трёх netcore-only API придётся переписывать клиент E2E
  отдельно, с риском рассинхрона протокола. Обязательно решить до G-6 (AddIn net48), лучше до G-5
Классификация: MAJOR
────────────────────────────────────────
ID: F-MIN-01
Компонент / документ: Тестовый клиент AddIn SimulatedE2EClient (runner Program.cs)
Фактическое состояние: При handshake вычисляется булев флаг LastServerProofVerified =
  string.Equals(challenge.ServerProof, expectedServerProof), но значение флага не проверяется: клиент в любом случае
  отправляет PilAuthResponse и при Success=true выводит ключи. Отрицательного теста «неверный ServerProof → клиент
  отказывается» нет (флаг проверяется только на == true в happy path)
Требование: Взаимная проверка владения секретом (ServerProof в OQ-V1-03/отчёте A.2–A.3.2), сравнение в постоянное
  время для чувствительных проверок
Доказательство: Program.cs runner:3002 (string.Equals по строкам, не FixedTimeEquals), :3004–3025 (нет ветки if
  (!LastServerProofVerified)), :4687 (единственная проверка флага)
Влияние на безопасность / работоспособность: На production-код Host не влияет: PilHandshakeService выдаёт корректный
  ServerProof и защищён на входе. На проводных тестах E2E честность «AddIn проверил ServerProof» подтверждена только
  позитивно, а защита будущего клиента от фальшивого сервера кодом этого суррогата не отрабатывается. Рекомендуется
  закрыть в тестовом узле G-5 (плюс негативный тест)
Классификация: MINOR
────────────────────────────────────────
ID: F-MIN-02
Компонент / документ: Тестовые двойники AddIn и формулировки отчёта §7 (Report_G-4…)
Фактическое состояние: Отчёт §7 (строки 130–132) подаёт поведение SimulatedAddInNode как часть последовательности
  обработки потери канала, но фактически в тесте (runner:3864–3871) объект создаётся заново локально и ему вручную
  вызывается OnHostIpcLost() после уже завершённого pipe-сценария. В модели нет сброса HostSessionId (само поле
  отсутствует) и нет ветки «безопасная отмена невозможна» (флаг SafeCancelAttempted выставляется всегда после
  первого BeginSimulatedOperation)
Требование: E.2 (_V1.md:613–619 сброс HostSessionId, правило невозможности безопасной отмены), §4.3 задания приёмки;
  с другой стороны _V1.md:1015,1044 относит полный проводной цикл AddIn к G-5
Доказательство: Program.cs runner:2810–2843, 3863–3871, 5025–5034; отчёт G-4 строки 127–133
Влияние на безопасность / работоспособность: Не влияет на код Host и критерии G-4, но создаёт ложное впечатление,
  что переход в Suspended уже проверен на проводном сигнале потери Host. Учитывается как ограничение доказательной
  базы и недостающая проверка на G-5
Классификация: MINOR
────────────────────────────────────────
ID: F-MIN-03
Компонент / документ: PilMessageCodec (Contracts/Pil)
Фактическое состояние: Create генерирует MessageId как Guid.NewGuid().ToString("N") (без дефисов), а
  ValidateEnvelope для MessageId и RequestId проверяет только IsNullOrWhiteSpace — любые строки принимаются. При
  этом C.2 плана говорит о хранении идентификаторов в каноническом lowercase "D" GUID; PilProtectedFrame.MessageId
  при этом генерируется в "D"
Требование: _V1.md C.2 (:336 — канонический "D" GUID с проверкой Guid.TryParse при приёме), C.4 (:374–375). Наследие
  G-1, контракты G-1 на G-4 менять запрещалось
Доказательство: PilMessageCodec.cs:71,93–96,103–106; сравнить с PilProtectedTransport.cs:256 (ToString("D"))
Влияние на безопасность / работоспособность: На аутентификацию, MAC и сопоставление ответов не влияет (поля
  непустые, входят в HMAC, сопоставление идёт точным строковым Ordinal совпадением по словарю ожидающих). Локальное
  расхождение формата/строгости валидации с формулировкой C.2
Классификация: MINOR
────────────────────────────────────────
ID: F-MIN-04
Компонент / документ: Документы _V1.md и слоёный текст отчёта G-4
Фактическое состояние: В _V1.md на диске остались строки «G-4 не разрешён», «параметры OQ-V1-03 не определены»,
  «правка Program.cs запрещена» (:34,39,1000–1001,1013,1032,1130,1198–1201,1223–1225). В отчёте G-4 разделы A.3.1 и
  A.3.4 п.4 содержат старый список info HKDF (без BridgeInstanceId/handshakeContextId) и старое правило
  «long.MaxValue принимается последним», которые позже явно заменены разделом B.Финал (:584 прямо пишет «заменяет
  список полей в ранних описаниях»). Баннер в начале отчёта ссылается только на «Дополнение A» как действующее, не
  упоминая B/B.Финал
Требование: OQ-V1-06 (синхронизация управляющих документов — отдельной задачей позже, _V1.md:1210–1212); точность
  навигации по отчёту
Доказательство: Перечисленные строки _V1.md и Report_G-4 (строки 3–5, 343–350, 394 против 582–601)
Влияние на безопасность / работоспособность: Код правильный, решения пользователя в промптах и коммитах реальны, но
  читатель, остановившийся на «Дополнении A», увидит устаревшую криптоспецификацию. Нужна отдельная
  санкционированная синхронизация документов (сам ассистент их не менял по OQ-V1-06)
Классификация: MINOR
────────────────────────────────────────
ID: F-TD-01
Компонент / документ: AdapterSecretStore.cs, Program.cs
Фактическое состояние: Нет CM-реализации IAdapterSecretStore; в тестах дочерних процессов используется публичный
  детерминированный вектор PilTestSecretFixture (SHA256(домен + AdapterId)). На всех не-SolidPilot.Test.* именах
  pipe хранилище null и вход невозможен
Требование: OQ-V1-01 (хранение секретов Adapter в CM — мера V1) + OQ-V1-04 и прямые запреты CM в задании G-4,
  которые откладывают ввод CM на реальный Pairing
Доказательство: AdapterSecretStore.cs:45–73, PilHandshakeService.cs:247–255, Program.cs:116–118, группа 21 тест 3
Влияние на безопасность / работоспособность: Осознанно отложено решением пользователя. На G-4 безопасно (боевой вход
  закрыт Fail-Closed); вводить CM без реального Pairing/согласия сейчас не нужно и запрещено
Классификация: TECHNICAL DEBT