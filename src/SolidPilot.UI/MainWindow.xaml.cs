using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SolidPilot.Contracts.Ipc;
using SolidPilot.UI.Ipc;

namespace SolidPilot.UI
{
    public partial class MainWindow : Window
    {
        private const int MaxUiHistoryMessages = 20;

        private readonly string _pipeName = IpcDefaults.PipeName;
        private readonly HostProcessManager _hostManager = new HostProcessManager();
        private readonly IpcClient _ipc = new IpcClient();
        private readonly ObservableCollection<ChatMessageItem> _chatItems = new ObservableCollection<ChatMessageItem>();
        private string _uiConversationId = Guid.NewGuid().ToString("N");

        private string _activeOperationId;
        private bool _busyLifecycle;

        private string _activeChatRequestId;
        private ChatMessageItem _streamingChatItem;
        private int _streamingChunkCount;
        private bool _chatCancelPending;

        private bool _closing;
        private bool _cleanupCompleted;

        public MainWindow()
        {
            InitializeComponent();

            MessagesListBox.ItemsSource = _chatItems;
            ChatModelComboBox.Items.Add("kimi-k3.1-pro");
            ChatModelComboBox.SelectedIndex = 0;

            _hostManager.OutputLineReceived += line =>
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    Log("[Host stdout] " + line);
                }
            };
            _hostManager.Exited += OnHostProcessExited;

            _ipc.MessageReceived += OnIpcMessageReceived;
            _ipc.Disconnected += OnIpcDisconnected;

            Closing += MainWindow_Closing;
            UpdateButtons();
            Log("UI чата запущен (.NET Framework 4.8). API-ключ хранится только в Windows Credential Manager, доступ осуществляется через Host.");
        }

        // ---------------- Existing technical IPC v1 verification handlers (preserved) ----------------

        private async void StartHostButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _busyLifecycle = true;
                UpdateButtons();
                await EnsureHostAndConnectionAsync();
            }
            catch (Exception ex)
            {
                Log("ОШИБКА запуска Host/IPC: " + ex.Message);
                RefreshConnectionLabels();
            }
            finally
            {
                _busyLifecycle = false;
                UpdateButtons();
            }
        }

        private async void PingButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await EnsureHostAndConnectionAsync();
                Log("→ Отправка PingRequest...");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                PingResponsePayload response = await _ipc.PingAsync("Hello from SolidPilot.UI", CancellationToken.None);
                Log("Ping успешен за " + sw.ElapsedMilliseconds + " мс. Host время: " + response.HostTimestampUtc);
            }
            catch (Exception ex)
            {
                Log("ОШИБКА Ping: " + ex.Message);
            }
            finally
            {
                UpdateButtons();
            }
        }

        private async void StartLongOperationButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await EnsureHostAndConnectionAsync();
                string requestId = Guid.NewGuid().ToString("N");
                _activeOperationId = requestId;
                OperationProgressBar.Value = 0;
                OperationStateText.Text = "Длительная операция запускается...";

                await _ipc.StartOperationAsync(10, 600, requestId, CancellationToken.None);
                Log("Длительная операция принята Host (RequestId=" + ShortId(requestId) + "). UI остаётся отзывчивым.");
            }
            catch (Exception ex)
            {
                _activeOperationId = null;
                OperationStateText.Text = "Ошибка запуска операции";
                Log("ОШИБКА запуска длительной операции: " + ex.Message);
            }
            finally
            {
                UpdateButtons();
            }
        }

        private async void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeOperationId == null)
            {
                return;
            }

            try
            {
                string target = _activeOperationId;
                await _ipc.CancelOperationAsync(target, CancellationToken.None);
                Log("→ Отправлена команда CancelRequest для операции " + ShortId(target) + " (ожидается подтверждение).");
            }
            catch (Exception ex)
            {
                Log("ОШИБКА отправки отмены: " + ex.Message);
            }
            finally
            {
                UpdateButtons();
            }
        }

        private async void ShutdownHostButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _busyLifecycle = true;
                UpdateButtons();
                await ShutdownOwnedHostAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log("ОШИБКА завершения Host: " + ex.Message);
            }
            finally
            {
                _busyLifecycle = false;
                RefreshConnectionLabels();
                UpdateButtons();
            }
        }

        // ---------------- AI Chat & Provider configuration handlers ----------------

        private async void SaveApiKeyButton_Click(object sender, RoutedEventArgs e)
        {
            HideChatError();
            string key = ApiKeyPasswordBox.Password;
            // Clear PasswordBox immediately so UI does not keep key in a visible control.
            ApiKeyPasswordBox.Password = string.Empty;

            try
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    ApiKeyStatusText.Text = "Ключ не введён — введите ключ KIMI API Open Platform.";
                    return;
                }

                await EnsureHostAndConnectionAsync();
                ApiKeyStatusResponsePayload result = await _ipc.SetApiKeyAsync(key, CancellationToken.None);
                ApiKeyStatusText.Text = result.Message;
                Log("← SetApiKey: Status=" + result.Status + ", HasKey=" + result.HasKey + " (секрет не выводится и не передаётся обратно).");
                if (result.Status == ApiKeyStatuses.SaveError)
                {
                    ShowChatError(result.Message);
                }
            }
            catch (Exception ex)
            {
                ApiKeyStatusText.Text = "Ошибка сохранения ключа: " + ex.Message;
                ShowChatError(ex.Message);
            }
            finally
            {
                key = null;
                UpdateButtons();
            }
        }

        private async void DeleteApiKeyButton_Click(object sender, RoutedEventArgs e)
        {
            HideChatError();
            ApiKeyPasswordBox.Password = string.Empty;
            try
            {
                await EnsureHostAndConnectionAsync();
                ApiKeyStatusResponsePayload result = await _ipc.DeleteApiKeyAsync(CancellationToken.None);
                ApiKeyStatusText.Text = result.Message;
                Log("← DeleteApiKey: Status=" + result.Status + ", HasKey=" + result.HasKey);
            }
            catch (Exception ex)
            {
                ShowChatError("Ошибка удаления ключа: " + ex.Message);
            }
            finally
            {
                UpdateButtons();
            }
        }

        private async void ValidateApiButton_Click(object sender, RoutedEventArgs e)
        {
            HideChatError();
            try
            {
                ValidateApiButton.IsEnabled = false;
                await EnsureHostAndConnectionAsync();

                string model = ChatModelComboBox.SelectedItem as string;
                if (string.IsNullOrWhiteSpace(model)) model = ChatModelComboBox.Text;

                GenerationStatusText.Text = "Проверка подключения к KIMI.AI (GET /models)...";
                ProviderStatusPayload status = await _ipc.ValidateProviderAsync(model, CancellationToken.None);

                ApiBaseUrlText.Text = "Endpoint: " + status.BaseUrl;
                ApplyProviderStatusToUi(status);

                Log("← ProviderStatus: Success=" + status.Success + ", Category=" + status.Category + ", моделей=" + (status.AvailableModels?.Count ?? 0));
            }
            catch (Exception ex)
            {
                ApiConnectionStatusText.Text = "Ошибка проверки API: " + ex.Message;
                ShowChatError("Проверка API не выполнена: " + ex.Message);
                GenerationStatusText.Text = "Проверка подключения завершилась ошибкой";
            }
            finally
            {
                ValidateApiButton.IsEnabled = true;
                UpdateButtons();
            }
        }

        private void ApplyProviderStatusToUi(ProviderStatusPayload status)
        {
            ChatModelComboBox.Items.Clear();
            if (status.AvailableModels != null)
            {
                foreach (string m in status.AvailableModels)
                {
                    if (!string.IsNullOrWhiteSpace(m)) ChatModelComboBox.Items.Add(m);
                }
            }

            string selectModel = null;
            if (!string.IsNullOrWhiteSpace(status.Model))
            {
                foreach (object item in ChatModelComboBox.Items)
                {
                    if (string.Equals((string)item, status.Model, StringComparison.Ordinal))
                    {
                        selectModel = (string)item;
                        break;
                    }
                }
            }

            if (selectModel == null && status.AvailableModels != null && status.AvailableModels.Count > 0)
            {
                // Prefer kimi-k3.1-pro if present among account-confirmed models, else first available model.
                foreach (string m in status.AvailableModels)
                {
                    if (string.Equals(m, "kimi-k3.1-pro", StringComparison.Ordinal)) selectModel = m;
                }

                if (selectModel == null) selectModel = status.AvailableModels[0];
            }

            if (selectModel != null)
            {
                ChatModelComboBox.SelectedItem = selectModel;
            }

            if (status.Success)
            {
                ApiConnectionStatusText.Text = status.Message + (status.RequestedModelAvailable ? " Выбранная модель подтверждена для аккаунта." : " Примечание: выбранная модель не в списке аккаунта.");
                GenerationStatusText.Text = "API доступен. Выберите модель и отправьте сообщение.";
                ApiConnectionStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2E, 0x7D, 0x32));
            }
            else
            {
                ApiConnectionStatusText.Text = status.Message;
                GenerationStatusText.Text = "API недоступен или ключ не прошёл проверку (" + status.Category + ")";
                ApiConnectionStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC6, 0x28, 0x28));
                ShowChatError(status.Message);
            }
        }

        private async Task RefreshApiKeyStatusAsync()
        {
            try
            {
                ApiKeyStatusResponsePayload status = await _ipc.GetApiKeyStatusAsync(CancellationToken.None);
                ApiKeyStatusText.Text = status.Message;
                if (!string.IsNullOrEmpty(status.BaseUrl))
                {
                    ApiBaseUrlText.Text = "Endpoint: " + status.BaseUrl;
                }

                if (ChatModelComboBox.Items.Count == 0 && !string.IsNullOrEmpty(status.DefaultModel))
                {
                    ChatModelComboBox.Items.Add(status.DefaultModel);
                    ChatModelComboBox.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                ApiKeyStatusText.Text = "Не удалось получить статус ключа: " + ex.Message;
            }
        }

        private async void SendMessageButton_Click(object sender, RoutedEventArgs e)
        {
            await SendCurrentInputAsync();
        }

        private async Task SendCurrentInputAsync()
        {
            HideChatError();
            if (_activeChatRequestId != null)
            {
                return;
            }

            string userText = (InputTextBox.Text ?? string.Empty).Trim();
            if (userText.Length == 0)
            {
                return;
            }

            try
            {
                await EnsureHostAndConnectionAsync();
            }
            catch (Exception ex)
            {
                ShowChatError("Application Host недоступен: " + ex.Message);
                return;
            }

            string model = ChatModelComboBox.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(model)) model = "kimi-k3.1-pro";

            // Build bounded history from completed non-error turns of the current in-memory session.
            var context = new List<ChatMessageDto>();
            int nonEmptyTurns = 0;
            for (int i = _chatItems.Count - 1; i >= 0 && nonEmptyTurns < MaxUiHistoryMessages; i--)
            {
                ChatMessageItem item = _chatItems[i];
                if (item == null || string.IsNullOrWhiteSpace(item.ContentText)) continue;
                if (item.StatusKind != "Complete" && !(item.StatusKind == "Cancelled" && item.ContentText.Length > 0)) continue;
                string role = item.Role == "user" ? "user" : (item.Role == "assistant" ? "assistant" : null);
                if (role == null) continue;

                context.Insert(0, new ChatMessageDto
                {
                    Role = role,
                    Content = item.ContentText,
                    ReasoningContent = role == "assistant" ? item.ReasoningContent : null
                });
                nonEmptyTurns++;
            }

            context.Add(new ChatMessageDto { Role = "user", Content = userText });

            var userItem = new ChatMessageItem
            {
                Role = "user",
                HeaderText = "Вы",
                HeaderColor = "#1565C0",
                BubbleBackground = "#E3F2FD",
                ContentText = userText,
                StatusKind = "Complete"
            };
            _chatItems.Add(userItem);

            var aiItem = new ChatMessageItem
            {
                Role = "assistant",
                HeaderText = "KIMI.AI — генерация...",
                HeaderColor = "#2E7D32",
                BubbleBackground = "#FFFFFF",
                ContentText = string.Empty,
                StatusKind = "Streaming"
            };
            _chatItems.Add(aiItem);
            MessagesListBox.ScrollIntoView(aiItem);

            string requestId = Guid.NewGuid().ToString("N");
            _activeChatRequestId = requestId;
            _streamingChatItem = aiItem;
            _streamingChunkCount = 0;
            _chatCancelPending = false;
            InputTextBox.Text = string.Empty;

            GenerationStatusText.Text = "Генерация ответа (модель " + model + ")...";
            GenerationProgressBar.Visibility = Visibility.Visible;
            UpdateButtons();

            try
            {
                var requestPayload = new ChatCompletionRequestPayload
                {
                    Messages = context,
                    Model = model,
                    Stream = StreamModeCheckBox.IsChecked == true,
                    SystemPrompt = "Ты — инженерный ассистент SolidPilot. Отвечай точно, понятно и по делу."
                };

                Log("→ ChatCompletionRequest (model=" + model + ", stream=" + requestPayload.Stream + ", сообщений в контексте=" + context.Count + ")");
                await _ipc.SendChatCompletionAsync(requestPayload, requestId, _uiConversationId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                aiItem.StatusKind = "Failed";
                aiItem.HeaderText = "KIMI.AI — ошибка отправки";
                aiItem.HeaderColor = "#C62828";
                ShowChatError("Не удалось отправить запрос: " + ex.Message);
                GenerationStatusText.Text = "Ошибка отправки запроса";
                GenerationProgressBar.Visibility = Visibility.Collapsed;
                ClearActiveChatState();
                UpdateButtons();
            }
        }

        private async void CancelGenerationButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeChatRequestId == null)
            {
                return;
            }

            try
            {
                string target = _activeChatRequestId;
                _chatCancelPending = true;
                CancelGenerationButton.IsEnabled = false;
                GenerationStatusText.Text = "Отправлена команда отмены генерации...";
                await _ipc.CancelOperationAsync(target, CancellationToken.None);
                Log("→ CancelRequest для генерации " + ShortId(target) + " отправлен.");
            }
            catch (Exception ex)
            {
                ShowChatError("Ошибка отправки отмены генерации: " + ex.Message);
            }
            finally
            {
                UpdateButtons();
            }
        }

        private void NewChatButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeChatRequestId != null)
            {
                return;
            }

            _chatItems.Clear();
            _uiConversationId = Guid.NewGuid().ToString("N");
            HideChatError();
            GenerationStatusText.Text = "Новый диалог в памяти (прежняя история очищена; SQLite пока не подключён).";
        }

        private void ChatModelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Selection is read when sending or validating provider connection.
        }

        private async void InputTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            // Enter sends (Shift+Enter inserts newline).
            if (e.Key == Key.Return && Keyboard.Modifiers != ModifierKeys.Shift)
            {
                e.Handled = true;
                await SendCurrentInputAsync();
            }
        }

        private void CopyMessageMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem menuItem && menuItem.DataContext is ChatMessageItem item && !string.IsNullOrEmpty(item.ContentText))
            {
                try
                {
                    Clipboard.SetText(item.ContentText);
                    Log("Текст сообщения скопирован в буфер обмена (" + item.ContentText.Length + " символов).");
                }
                catch (Exception ex)
                {
                    ShowChatError("Не удалось скопировать текст в буфер обмена: " + ex.Message);
                }
            }
        }

        // ---------------- Host lifecycle & IPC event plumbing ----------------

        private async Task EnsureHostAndConnectionAsync()
        {
            if (!_hostManager.IsRunning)
            {
                Log("Запуск отдельного процесса SolidPilot.ApplicationHost...");
                await _hostManager.StartHostAsync(TimeSpan.FromSeconds(15), _pipeName, CancellationToken.None);
                Log("Процесс Host запущен (PID " + _hostManager.ProcessId + "), Pipe Server готов к подключению.");
            }
            else
            {
                Log("Собственный процесс Host уже запущен (PID " + _hostManager.ProcessId + ").");
            }

            HostStatusText.Text = "Запущен (PID " + _hostManager.ProcessId + ")";

            if (!_ipc.IsConnected)
            {
                Log("Подключение к Named Pipe " + _pipeName + "...");
                await _ipc.ConnectAsync(_pipeName, TimeSpan.FromSeconds(10), CancellationToken.None);
                IpcStatusText.Text = "Подключено";
                Log("IPC подключение установлено.");
                await RefreshApiKeyStatusAsync();
            }
        }

        private async Task ShutdownOwnedHostAsync(CancellationToken outerToken)
        {
            if (_hostManager.IsRunning)
            {
                if (_ipc.IsConnected)
                {
                    try
                    {
                        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(outerToken))
                        {
                            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                            await _ipc.ShutdownHostAsync(timeoutCts.Token);
                            Log("← HostShutdownResponse получен.");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("Предупреждение при отправке Shutdown: " + ex.Message);
                    }
                }

                _ipc.Disconnect();
                IpcStatusText.Text = "Отключено";

                bool exited = await Task.Run(() => _hostManager.WaitForExit(8000), outerToken);
                if (!exited)
                {
                    Log("Host не завершился за 8 с — принудительная остановка только собственного процесса Host.");
                    _hostManager.KillOwnedProcess();
                    await Task.Run(() => _hostManager.WaitForExit(3000));
                }

                Log("Процесс Host завершён (ExitCode=" + _hostManager.TryGetExitCode() + ").");
            }
            else
            {
                _ipc.Disconnect();
                IpcStatusText.Text = "Отключено";
                Log("Host уже не запущен.");
            }

            _activeOperationId = null;
            if (_activeChatRequestId != null)
            {
                MarkActiveChatInterrupted("Host остановлен — генерация прервана");
            }

            HostStatusText.Text = "Остановлен";
            OperationStateText.Text = "Длительная операция не запущена";
            OperationProgressBar.Value = 0;
        }

        private void OnIpcMessageReceived(IpcEnvelope envelope)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Log("← " + IpcMessageCodec.FormatEnvelopeLog(envelope));

                try
                {
                    if (envelope.MessageType == IpcMessageTypes.OperationProgress)
                    {
                        var p = IpcMessageCodec.GetPayload<OperationProgressPayload>(envelope);
                        if (envelope.RequestId == _activeOperationId)
                        {
                            OperationProgressBar.Value = p.TotalSteps > 0 ? (p.CurrentStep * 100.0 / p.TotalSteps) : 0;
                            OperationStateText.Text = string.Format("Выполняется: шаг {0} из {1}", p.CurrentStep, p.TotalSteps);
                        }
                    }
                    else if (envelope.MessageType == IpcMessageTypes.OperationCompleted)
                    {
                        var p = IpcMessageCodec.GetPayload<OperationCompletedPayload>(envelope);
                        if (envelope.RequestId == _activeOperationId)
                        {
                            _activeOperationId = null;
                            if (p.Outcome == OperationOutcomes.Succeeded)
                            {
                                OperationProgressBar.Value = 100;
                                OperationStateText.Text = "Операция завершена успешно (" + p.CompletedSteps + " шагов)";
                            }
                            else
                            {
                                OperationStateText.Text = "Операция отменена — подтверждение получено от Host (шаг " + p.CompletedSteps + ")";
                            }

                            Log("Результат операции " + ShortId(envelope.RequestId) + ": " + p.Outcome + " (" + p.CompletedSteps + " шагов).");
                            UpdateButtons();
                        }
                    }
                    else if (envelope.MessageType == IpcMessageTypes.OperationFailed)
                    {
                        var p = IpcMessageCodec.GetPayload<OperationFailedPayload>(envelope);
                        Log("Host вернул ошибку [" + p.ErrorCode + "]: " + p.Message);
                        if (envelope.RequestId == _activeOperationId)
                        {
                            _activeOperationId = null;
                            OperationStateText.Text = "Операция завершилась с ошибкой (" + p.ErrorCode + ")";
                            UpdateButtons();
                        }
                    }
                    else if (envelope.MessageType == IpcMessageTypes.ChatStreamChunk)
                    {
                        HandleChatStreamChunk(envelope);
                    }
                    else if (envelope.MessageType == IpcMessageTypes.ChatCompletionCompleted)
                    {
                        HandleChatCompleted(envelope);
                    }
                    else if (envelope.MessageType == IpcMessageTypes.ChatCompletionFailed)
                    {
                        HandleChatFailed(envelope);
                    }
                }
                catch (IpcProtocolException ex)
                {
                    Log("Ошибка разбора события от Host: " + ex.Message);
                }
            }));
        }

        private void HandleChatStreamChunk(IpcEnvelope envelope)
        {
            var p = IpcMessageCodec.GetPayload<ChatStreamChunkPayload>(envelope);

            // Ignore late chunks from cancelled/finished requests or other conversation sessions.
            if (envelope.RequestId != _activeChatRequestId ||
                _streamingChatItem == null ||
                envelope.ConversationId != _uiConversationId)
            {
                return;
            }

            _streamingChatItem.ContentText = (_streamingChatItem.ContentText ?? string.Empty) + (p.ContentDelta ?? string.Empty);
            _streamingChunkCount++;
            GenerationStatusText.Text = "Генерация ответа... получено фрагментов: " + _streamingChunkCount;
            if (p.Sequence <= 1)
            {
                Log("← Первый фрагмент потокового ответа (модель " + (p.Model ?? "?") + ")");
            }

            MessagesListBox.ScrollIntoView(_streamingChatItem);
        }

        private void HandleChatCompleted(IpcEnvelope envelope)
        {
            var p = IpcMessageCodec.GetPayload<ChatCompletionCompletedPayload>(envelope);
            if (envelope.RequestId != _activeChatRequestId)
            {
                return;
            }

            if (_streamingChatItem != null)
            {
                if (!string.IsNullOrEmpty(p.FullContent)) _streamingChatItem.ContentText = p.FullContent;
                _streamingChatItem.ReasoningContent = p.ReasoningContent;

                if (p.Outcome == ChatOutcomes.Cancelled)
                {
                    _streamingChatItem.StatusKind = "Cancelled";
                    _streamingChatItem.HeaderText = "KIMI.AI — генерация отменена";
                    _streamingChatItem.HeaderColor = "#EF6C00";
                    GenerationStatusText.Text = "Генерация отменена (фрагментов до отмены: " + _streamingChunkCount + ")";
                }
                else
                {
                    _streamingChatItem.StatusKind = "Complete";
                    _streamingChatItem.HeaderText = "KIMI.AI";
                    GenerationStatusText.Text = "Готово (" + (p.FinishReason ?? "stop") + ")" +
                        (p.TotalTokens.HasValue
                            ? ", токены prompt/completion/total = " + p.PromptTokens + "/" + p.CompletionTokens + "/" + p.TotalTokens
                            : string.Empty);
                }
            }

            Log("← Ответ завершён: Outcome=" + p.Outcome + ", символов=" + (p.FullContent != null ? p.FullContent.Length : 0) +
                (p.TotalTokens.HasValue ? ", totalTokens=" + p.TotalTokens.Value : ""));
            GenerationProgressBar.Visibility = Visibility.Collapsed;
            ClearActiveChatState();
            UpdateButtons();
        }

        private void HandleChatFailed(IpcEnvelope envelope)
        {
            var p = IpcMessageCodec.GetPayload<ChatCompletionFailedPayload>(envelope);

            Log("← ChatCompletionFailed [" + p.Category + ", HTTP=" + (p.HttpStatusCode.HasValue ? p.HttpStatusCode.Value.ToString() : "-") + "]: " + p.Message);

            // Show protocol/general errors or errors for the active chat request in the error banner.
            if (envelope.RequestId == _activeChatRequestId || envelope.RequestId == Guid.Empty.ToString())
            {
                ShowChatError(p.Message + (p.HttpStatusCode.HasValue ? " (HTTP " + p.HttpStatusCode.Value + ")" : string.Empty) + " [" + p.Category + "]");
            }

            if (envelope.RequestId == _activeChatRequestId)
            {
                if (_streamingChatItem != null)
                {
                    if (!string.IsNullOrEmpty(p.PartialContent)) _streamingChatItem.ContentText = p.PartialContent;
                    _streamingChatItem.StatusKind = "Failed";
                    bool interrupted = p.Category == LlmErrorCategoryNames.StreamInterrupted;
                    _streamingChatItem.HeaderText = interrupted
                        ? "KIMI.AI — поток прерван (показана полученная часть)" + (string.IsNullOrEmpty(p.PartialContent) ? " — данных не получено" : string.Empty)
                        : "KIMI.AI — ошибка (" + p.Category + ")";
                    _streamingChatItem.HeaderColor = "#C62828";
                    _streamingChatItem.BubbleBackground = "#FFF8E1";
                }

                GenerationStatusText.Text = "Генерация не завершена: " + p.Category;
                GenerationProgressBar.Visibility = Visibility.Collapsed;
                ClearActiveChatState();
                UpdateButtons();
            }
        }

        private static class LlmErrorCategoryNames
        {
            public const string StreamInterrupted = "StreamInterrupted";
        }

        private void MarkActiveChatInterrupted(string statusText)
        {
            if (_streamingChatItem != null)
            {
                _streamingChatItem.StatusKind = "Failed";
                _streamingChatItem.HeaderText = "KIMI.AI — генерация прервана (потеряно соединение)";
                _streamingChatItem.HeaderColor = "#C62828";
                _streamingChatItem.BubbleBackground = "#FFF8E1";
            }

            GenerationStatusText.Text = statusText;
            GenerationProgressBar.Visibility = Visibility.Collapsed;
            ShowChatError("Активная генерация прервана: потеряно соединение с Application Host. Перезапустите Host и повторите сообщение.");
            ClearActiveChatState();
            UpdateButtons();
        }

        private void ClearActiveChatState()
        {
            _activeChatRequestId = null;
            _streamingChatItem = null;
            _chatCancelPending = false;
        }

        private void ShowChatError(string message)
        {
            ChatErrorTextBlock.Text = message;
            ChatErrorTextBlock.Visibility = Visibility.Visible;
        }

        private void HideChatError()
        {
            ChatErrorTextBlock.Text = string.Empty;
            ChatErrorTextBlock.Visibility = Visibility.Collapsed;
        }

        private void OnIpcDisconnected(string reason)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closing)
                {
                    return;
                }

                Log("IPC-соединение разорвано: " + reason);
                IpcStatusText.Text = "Отключено";
                if (_activeOperationId != null)
                {
                    OperationStateText.Text = "Соединение потеряно во время операции";
                    _activeOperationId = null;
                }

                if (_activeChatRequestId != null)
                {
                    MarkActiveChatInterrupted("IPC потерян — генерация прервана");
                }

                UpdateButtons();
            }));
        }

        private void OnHostProcessExited(int? exitCode)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Log("Процесс Host завершился (код возврата: " + (exitCode.HasValue ? exitCode.Value.ToString() : "неизвестен") + ").");
                if (_closing)
                {
                    return;
                }

                bool chatWasActive = _activeChatRequestId != null;
                _ipc.Disconnect();
                HostStatusText.Text = "Остановлен";
                IpcStatusText.Text = "Отключено";
                if (_activeOperationId != null)
                {
                    OperationStateText.Text = "Host завершился до окончания операции";
                    _activeOperationId = null;
                }

                if (chatWasActive && _activeChatRequestId != null)
                {
                    MarkActiveChatInterrupted("Host завершился — генерация прервана");
                }

                UpdateButtons();
            }));
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_cleanupCompleted)
            {
                return;
            }

            e.Cancel = true;
            _closing = true;
            IsEnabled = false;
            _ = PerformCloseCleanupAsync();
        }

        private async Task PerformCloseCleanupAsync()
        {
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                {
                    await ShutdownOwnedHostAsync(cts.Token);
                }
            }
            catch (Exception ex)
            {
                Log("Ошибка при закрытии UI: " + ex.Message);
                if (_hostManager.IsRunning)
                {
                    _hostManager.KillOwnedProcess();
                }
            }
            finally
            {
                _ipc.Dispose();
                _hostManager.Dispose();
                _cleanupCompleted = true;
                await Dispatcher.InvokeAsync(new Action(Close));
            }
        }

        private void UpdateButtons()
        {
            if (_closing)
            {
                return;
            }

            bool hostRunning = _hostManager.IsRunning;
            StartHostButton.IsEnabled = !_busyLifecycle;
            PingButton.IsEnabled = !_busyLifecycle;
            StartLongOperationButton.IsEnabled = !_busyLifecycle && _activeOperationId == null;
            CancelButton.IsEnabled = !_busyLifecycle && _activeOperationId != null && _ipc.IsConnected;
            ShutdownHostButton.IsEnabled = !_busyLifecycle && hostRunning;

            bool chatIdle = _activeChatRequestId == null;
            SendMessageButton.IsEnabled = chatIdle && !_busyLifecycle;
            CancelGenerationButton.IsEnabled = !chatIdle && !_chatCancelPending;
            NewChatButton.IsEnabled = chatIdle;
            SaveApiKeyButton.IsEnabled = !_busyLifecycle;
            DeleteApiKeyButton.IsEnabled = !_busyLifecycle;
        }

        private void RefreshConnectionLabels()
        {
            HostStatusText.Text = _hostManager.IsRunning ? "Запущен (PID " + _hostManager.ProcessId + ")" : "Остановлен";
            IpcStatusText.Text = _ipc.IsConnected ? "Подключено" : "Отключено";
        }

        private void Log(string message)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return;
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                LogTextBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + message + Environment.NewLine);
                if (LogTextBox.Text.Length > 200000)
                {
                    LogTextBox.Text = LogTextBox.Text.Substring(LogTextBox.Text.Length - 150000);
                }

                LogTextBox.ScrollToEnd();
            }));
        }

        private static string ShortId(string id)
        {
            return string.IsNullOrEmpty(id) || id.Length <= 8 ? id : id.Substring(0, 8);
        }
    }
}
