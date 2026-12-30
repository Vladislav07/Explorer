using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Integration;
using SolidPilot.UI.Ipc;

namespace SolidPilot.UI
{
    public partial class MainWindow : Window
    {
        private readonly string _pipeName = IpcDefaults.PipeName;
        private readonly HostProcessManager _hostManager = new HostProcessManager();
        private readonly IpcClient _ipc = new IpcClient();
        private readonly PairingUiPresenter _pairingPresenter = new PairingUiPresenter();
        private bool _syncingPairingSelection;
        private readonly ObservableCollection<ChatMessageItem> _chatItems = new ObservableCollection<ChatMessageItem>();
        private readonly ObservableCollection<ConversationListItem> _conversationItems = new ObservableCollection<ConversationListItem>();
        private string _uiConversationId;
        private bool _suppressConversationSelection;
        private bool _terminalPersistenceError;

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
            ConversationsListBox.ItemsSource = _conversationItems;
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

            if (string.IsNullOrWhiteSpace(_uiConversationId))
            {
                bool created = await CreateNewConversationCoreAsync();
                if (!created) return;
            }

            string model = ChatModelComboBox.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(model)) model = "kimi-k3.1-pro";

            // Host loads bounded context from SQLite — UI sends only the new user message and ConversationId.
            string timeNow = DateTime.Now.ToString("HH:mm");
            var userItem = new ChatMessageItem
            {
                Role = "user",
                TimeDisplay = timeNow,
                HeaderText = "Вы · " + timeNow,
                HeaderColor = "#1565C0",
                BubbleBackground = "#E3F2FD",
                ContentText = userText,
                StatusKind = "Completed"
            };
            _chatItems.Add(userItem);

            var aiItem = new ChatMessageItem
            {
                Role = "assistant",
                TimeDisplay = timeNow,
                HeaderText = "KIMI.AI — генерация... · " + timeNow,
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
            _terminalPersistenceError = false;
            InputTextBox.Text = string.Empty;

            GenerationStatusText.Text = "Генерация ответа (модель " + model + ")...";
            GenerationProgressBar.Visibility = Visibility.Visible;
            UpdateButtons();

            try
            {
                var requestPayload = new ChatCompletionRequestPayload
                {
                    Messages = new List<ChatMessageDto>(),
                    Model = model,
                    Stream = StreamModeCheckBox.IsChecked == true,
                    SystemPrompt = "Ты — инженерный ассистент SolidPilot. Отвечай точно, понятно и по делу.",
                    PersistToHistory = true,
                    UserMessage = userText
                };

                Log("→ ChatCompletionRequest (model=" + model + ", stream=" + requestPayload.Stream + ", persist=SQLite, сообщение пользователя в Host)");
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

        private async void NewChatButton_Click(object sender, RoutedEventArgs e)
        {
            await CreateNewConversationSafeAsync();
        }

        // ---------------- Persistent conversations sidebar management ----------------

        private string SelectedModelForNewConversation()
        {
            return (ChatModelComboBox.SelectedItem as string) ?? "kimi-k3.1-pro";
        }

        private async void NewConversationButton_Click(object sender, RoutedEventArgs e)
        {
            await CreateNewConversationSafeAsync();
        }

        private async Task CreateNewConversationSafeAsync()
        {
            try
            {
                await CreateNewConversationCoreAsync();
            }
            catch (Exception ex)
            {
                ShowChatError("Не удалось создать диалог в истории Host: " + ex.Message);
            }
            finally
            {
                UpdateButtons();
            }
        }

        private async Task<bool> CreateNewConversationCoreAsync()
        {
            if (_activeChatRequestId != null)
            {
                GenerationStatusText.Text = "Сначала дождитесь завершения или остановите текущую генерацию.";
                return false;
            }

            await EnsureHostAndConnectionAsync();
            string newId = Guid.NewGuid().ToString("D").ToLowerInvariant();
            string model = SelectedModelForNewConversation();

            ConversationHistoryPayload page = await _ipc.CreateConversationAsync(newId, model, CancellationToken.None);
            await RefreshConversationsListItemsOnlyAsync();

            _uiConversationId = page.Conversation.ConversationId;
            _suppressConversationSelection = true;
            try
            {
                SelectConversationInListById(_uiConversationId);
            }
            finally
            {
                _suppressConversationSelection = false;
            }

            ApplyHistoryPageToChatItems(page, clearExisting: true);
            RenameTitleTextBox.Text = page.Conversation.Title;
            HideChatError();
            GenerationStatusText.Text = "Создан новый диалог в истории Host (SQLite).";
            Log("Создан персистентный диалог " + ShortId(_uiConversationId) + ".");
            UpdateButtons();
            return true;
        }

        private async Task LoadConversationsAndOpenInitialAsync()
        {
            var list = await _ipc.ListConversationsAsync(CancellationToken.None);
            _suppressConversationSelection = true;
            try
            {
                _conversationItems.Clear();
                foreach (var c in list.Conversations) _conversationItems.Add(MapConversationItem(c));
            }
            finally
            {
                _suppressConversationSelection = false;
            }

            bool currentStillExists = !string.IsNullOrWhiteSpace(_uiConversationId) && ContainsConversationId(_uiConversationId);
            if (currentStillExists && _activeChatRequestId == null)
            {
                await OpenConversationByIdAsync(_uiConversationId);
                return;
            }

            if (list.Conversations.Count > 0)
            {
                string targetId = list.Conversations[0].ConversationId;
                await OpenConversationByIdAsync(targetId);
            }
            else
            {
                await CreateNewConversationCoreAsync();
            }
        }

        private async Task SafeRefreshConversationsSidebarAsync()
        {
            try
            {
                if (_closing || !_ipc.IsConnected) return;
                await RefreshConversationsListItemsOnlyAsync();
            }
            catch (Exception ex)
            {
                Log("Не удалось обновить список диалогов: " + ex.Message);
            }
        }

        private async Task RefreshConversationsListItemsOnlyAsync()
        {
            var list = await _ipc.ListConversationsAsync(CancellationToken.None);
            _suppressConversationSelection = true;
            try
            {
                var existingById = new Dictionary<string, ConversationListItem>(StringComparer.Ordinal);
                foreach (var item in _conversationItems) existingById[item.ConversationId] = item;

                for (int i = _conversationItems.Count - 1; i >= 0; i--)
                {
                    bool found = false;
                    foreach (var c in list.Conversations)
                    {
                        if (c.ConversationId == _conversationItems[i].ConversationId) { found = true; break; }
                    }
                    if (!found) _conversationItems.RemoveAt(i);
                }

                int targetIndex = 0;
                foreach (var c in list.Conversations)
                {
                    ConversationListItem item;
                    if (!existingById.TryGetValue(c.ConversationId, out item) || !_conversationItems.Contains(item))
                    {
                        item = MapConversationItem(c);
                        _conversationItems.Insert(Math.Min(targetIndex, _conversationItems.Count), item);
                    }
                    else
                    {
                        item.Title = c.Title;
                        item.Subtitle = BuildConversationSubtitle(c);
                    }

                    int currentIdx = _conversationItems.IndexOf(item);
                    if (currentIdx != targetIndex && currentIdx >= 0)
                    {
                        _conversationItems.Move(currentIdx, targetIndex);
                    }

                    targetIndex++;
                }

                SelectConversationInListById(_uiConversationId);
            }
            finally
            {
                _suppressConversationSelection = false;
            }
        }

        private async Task OpenConversationByIdAsync(string conversationId)
        {
            var page = await _ipc.GetConversationAsync(conversationId, 50, CancellationToken.None);
            _uiConversationId = page.Conversation.ConversationId;
            ApplyHistoryPageToChatItems(page, clearExisting: true);
            RenameTitleTextBox.Text = page.Conversation.Title;

            if (!string.IsNullOrEmpty(page.Conversation.LastModel) && ChatModelComboBox.Items.Contains(page.Conversation.LastModel))
            {
                ChatModelComboBox.SelectedItem = page.Conversation.LastModel;
            }

            _suppressConversationSelection = true;
            try
            {
                SelectConversationInListById(_uiConversationId);
            }
            finally
            {
                _suppressConversationSelection = false;
            }

            HideChatError();
            GenerationStatusText.Text = "Открыт диалог «" + page.Conversation.Title + "»: сообщений " +
                page.Messages.Count + " из " + page.TotalMessages + (page.HasMore ? " (показаны последние)" : string.Empty);
            Log("Открыт диалог из SQLite Host " + ShortId(_uiConversationId) + " (сообщений " + page.Messages.Count + ").");
        }

        private async void ConversationsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressConversationSelection || _closing) return;
            var selected = ConversationsListBox.SelectedItem as ConversationListItem;
            if (selected == null) return;
            if (selected.ConversationId == _uiConversationId) return;

            if (_activeChatRequestId != null)
            {
                GenerationStatusText.Text = "Переключение диалога заблокировано во время генерации — дождитесь ответа или нажмите «Остановить».";
                _suppressConversationSelection = true;
                try
                {
                    SelectConversationInListById(_uiConversationId);
                }
                finally
                {
                    _suppressConversationSelection = false;
                }
                return;
            }

            try
            {
                await OpenConversationByIdAsync(selected.ConversationId);
            }
            catch (Exception ex)
            {
                ShowChatError("Не удалось открыть диалог: " + ex.Message);
            }
        }

        private async void RenameConversationButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_uiConversationId))
                {
                    ShowChatError("Сначала выберите диалог для переименования.");
                    return;
                }

                string title = RenameTitleTextBox.Text ?? string.Empty;
                RenameConversationResponsePayload res = await _ipc.RenameConversationAsync(_uiConversationId, title, CancellationToken.None);
                RenameTitleTextBox.Text = res.Conversation.Title;
                foreach (var item in _conversationItems)
                {
                    if (item.ConversationId == res.Conversation.ConversationId) item.Title = res.Conversation.Title;
                }

                HideChatError();
                GenerationStatusText.Text = "Заголовок диалога обновлён: «" + res.Conversation.Title + "»";
                Log("Диалог " + ShortId(_uiConversationId) + " переименован.");
            }
            catch (Exception ex)
            {
                ShowChatError("Ошибка переименования: " + ex.Message);
            }
        }

        private async void DeleteConversationButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_uiConversationId))
                {
                    ShowChatError("Нет выбранного диалога для удаления.");
                    return;
                }

                if (_activeChatRequestId != null)
                {
                    GenerationStatusText.Text = "Сначала остановите генерацию перед удалением диалога.";
                    ShowChatError("Удаление диалога во время активной генерации запрещено. Нажмите «Остановить».");
                    return;
                }

                string targetId = _uiConversationId;
                MessageBoxResult confirm = MessageBox.Show(
                    this,
                    "Удалить выбранный диалог вместе со всей его историей из локальной базы SQLite?\nЭто действие нельзя отменить.",
                    "Подтверждение удаления диалога",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (confirm != MessageBoxResult.Yes)
                {
                    GenerationStatusText.Text = "Удаление диалога отменено пользователем.";
                    return;
                }

                await _ipc.DeleteConversationAsync(targetId, CancellationToken.None);
                Log("Диалог " + ShortId(targetId) + " удалён из SQLite через Host.");

                var list = await _ipc.ListConversationsAsync(CancellationToken.None);
                if (list.Conversations.Count > 0)
                {
                    await RefreshConversationsListItemsOnlyAsync();
                    await OpenConversationByIdAsync(list.Conversations[0].ConversationId);
                }
                else
                {
                    await CreateNewConversationCoreAsync();
                }
            }
            catch (Exception ex)
            {
                ShowChatError("Ошибка удаления диалога: " + ex.Message);
            }
        }

        private void ApplyHistoryPageToChatItems(ConversationHistoryPayload page, bool clearExisting)
        {
            if (clearExisting) _chatItems.Clear();
            foreach (var m in page.Messages)
            {
                _chatItems.Add(MapStoredMessage(m));
            }

            MessagesListBox.Items.Refresh();
        }

        private static ChatMessageItem MapStoredMessage(ConversationMessageDto m)
        {
            string time = FormatLocalTime(m.CreatedUtc);
            string label;
            string color;
            string bg = "#FFFFFF";
            string statusKind = m.Status;

            if (m.Role == "user")
            {
                label = "Вы";
                color = "#1565C0";
                bg = "#E3F2FD";
            }
            else
            {
                switch (m.Status)
                {
                    case "Completed":
                        label = "KIMI.AI";
                        color = "#2E7D32";
                        break;
                    case "Cancelled":
                        label = "KIMI.AI — генерация отменена";
                        color = "#EF6C00";
                        break;
                    case "Interrupted":
                        label = "KIMI.AI — поток прерван (частичный ответ)";
                        color = "#D84315";
                        bg = "#FFF8E1";
                        break;
                    case "Failed":
                        if (string.Equals(m.ErrorCategory, "StreamInterrupted", StringComparison.Ordinal))
                        {
                            // Match HandleChatFailed presentation for StreamInterrupted while keeping DB status Failed.
                            label = "KIMI.AI — поток прерван (показана полученная часть)" + (string.IsNullOrEmpty(m.Content) ? " — данных не получено" : string.Empty);
                            color = "#C62828";
                            bg = "#FFF8E1";
                            statusKind = "Interrupted";
                        }
                        else
                        {
                            label = "KIMI.AI — ошибка (" + (m.ErrorCategory ?? "Failed") + ")";
                            color = "#C62828";
                            bg = "#FFF8E1";
                        }
                        break;
                    default:
                        label = "KIMI.AI — генерация...";
                        color = "#2E7D32";
                        break;
                }
            }

            return new ChatMessageItem
            {
                Role = m.Role,
                TimeDisplay = time,
                HeaderText = label + " · " + time,
                HeaderColor = color,
                BubbleBackground = bg,
                ContentText = m.Content ?? string.Empty,
                ReasoningContent = m.ReasoningContent,
                StatusKind = statusKind
            };
        }

        private static ConversationListItem MapConversationItem(ConversationSummaryDto c)
        {
            return new ConversationListItem
            {
                ConversationId = c.ConversationId,
                Title = c.Title,
                Subtitle = BuildConversationSubtitle(c)
            };
        }

        private static string BuildConversationSubtitle(ConversationSummaryDto c)
        {
            string dt = FormatShortDate(c.UpdatedUtc);
            string model = string.IsNullOrEmpty(c.LastModel) ? string.Empty : " · " + c.LastModel;
            return dt + " · сообщ.: " + c.MessageCount + model;
        }

        private static string FormatLocalTime(string utcIso)
        {
            if (DateTimeOffset.TryParse(utcIso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
            {
                return dto.ToLocalTime().ToString("HH:mm");
            }

            return string.Empty;
        }

        private static string FormatShortDate(string utcIso)
        {
            if (DateTimeOffset.TryParse(utcIso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
            {
                return dto.ToLocalTime().ToString("dd.MM HH:mm");
            }

            return string.Empty;
        }

        private bool ContainsConversationId(string id)
        {
            foreach (var item in _conversationItems)
            {
                if (item.ConversationId == id) return true;
            }
            return false;
        }

        private void SelectConversationInListById(string id)
        {
            foreach (var item in _conversationItems)
            {
                if (item.ConversationId == id)
                {
                    ConversationsListBox.SelectedItem = item;
                    return;
                }
            }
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
                try
                {
                    await LoadConversationsAndOpenInitialAsync();
                }
                catch (Exception ex)
                {
                    Log("Ошибка загрузки списка диалогов из Host: " + ex.Message);
                    ShowChatError("Не удалось загрузить историю диалогов: " + ex.Message);
                }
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
                        if (_pairingPresenter.ApplyOperationFailure(envelope.RequestId, p.ErrorCode, p.Message))
                        {
                            SyncPairingControls();
                        }
                        if (envelope.RequestId == _activeOperationId)
                        {
                            _activeOperationId = null;
                            OperationStateText.Text = "Операция завершилась с ошибкой (" + p.ErrorCode + ")";
                            UpdateButtons();
                        }
                    }
                    else if (envelope.MessageType == IpcMessageTypes.PairingStatus)
                    {
                        var ps = IpcMessageCodec.GetPayload<PairingStatusPayload>(envelope);
                        if (_pairingPresenter.ApplyPairingStatus(envelope.RequestId, ps))
                        {
                            SyncPairingControls();
                            Log("Pairing: " + ps.Outcome + (string.IsNullOrWhiteSpace(ps.ErrorCode) ? "" : " [" + ps.ErrorCode + "]") + ". " + (ps.Message ?? ""));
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
                    else if (envelope.MessageType == IpcMessageTypes.PersistenceWarning)
                    {
                        var pw = IpcMessageCodec.GetPayload<PersistenceWarningPayload>(envelope);
                        Log("← Предупреждение персистентности [" + (pw.ErrorCategory ?? "") + "]: " + pw.Message);
                        if (pw.ErrorCategory == null || pw.ErrorCategory.IndexOf("Checkpoint", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            _terminalPersistenceError = true;
                        }
                        ShowChatError("Хранение истории: " + pw.Message);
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
                _ = SafeRefreshConversationsSidebarAsync();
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

                string doneTime = DateTime.Now.ToString("HH:mm");
                _streamingChatItem.TimeDisplay = doneTime;
                if (p.Outcome == ChatOutcomes.Cancelled)
                {
                    _streamingChatItem.StatusKind = "Cancelled";
                    _streamingChatItem.HeaderText = "KIMI.AI — генерация отменена · " + doneTime;
                    _streamingChatItem.HeaderColor = "#EF6C00";
                    GenerationStatusText.Text = "Генерация отменена (фрагментов до отмены: " + _streamingChunkCount + ")";
                }
                else
                {
                    _streamingChatItem.StatusKind = "Completed";
                    _streamingChatItem.HeaderText = "KIMI.AI · " + doneTime;
                    GenerationStatusText.Text = "Готово (" + (p.FinishReason ?? "stop") + ")" +
                        (p.TotalTokens.HasValue
                            ? ", токены prompt/completion/total = " + p.PromptTokens + "/" + p.CompletionTokens + "/" + p.TotalTokens
                            : string.Empty);
                }
            }

            if (p.Outcome == ChatOutcomes.Completed && !_terminalPersistenceError) HideChatError();
            _terminalPersistenceError = false;
            Log("← Ответ завершён: Outcome=" + p.Outcome + ", символов=" + (p.FullContent != null ? p.FullContent.Length : 0) +
                (p.TotalTokens.HasValue ? ", totalTokens=" + p.TotalTokens.Value : ""));
            GenerationProgressBar.Visibility = Visibility.Collapsed;
            ClearActiveChatState();
            UpdateButtons();
            _ = SafeRefreshConversationsSidebarAsync();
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
                    bool interrupted = p.Category == LlmErrorCategoryNames.StreamInterrupted;
                    _streamingChatItem.StatusKind = interrupted ? "Interrupted" : "Failed";
                    string failTime = DateTime.Now.ToString("HH:mm");
                    _streamingChatItem.TimeDisplay = failTime;
                    _streamingChatItem.HeaderText = interrupted
                        ? "KIMI.AI — поток прерван (показана полученная часть)" + (string.IsNullOrEmpty(p.PartialContent) ? " — данных не получено" : string.Empty) + " · " + failTime
                        : "KIMI.AI — ошибка (" + p.Category + ") · " + failTime;
                    _streamingChatItem.HeaderColor = "#C62828";
                    _streamingChatItem.BubbleBackground = "#FFF8E1";
                }

                GenerationStatusText.Text = "Генерация не завершена: " + p.Category;
                GenerationProgressBar.Visibility = Visibility.Collapsed;
                ClearActiveChatState();
                UpdateButtons();
                _ = SafeRefreshConversationsSidebarAsync();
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
                _streamingChatItem.StatusKind = "Interrupted";
                _streamingChatItem.HeaderText = "KIMI.AI — генерация прервана (потеряно соединение) · " + DateTime.Now.ToString("HH:mm");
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

        // ---------------- P-4.1 SOLIDWORKS Pairing UI handlers (never display or handle AdapterSecret/PairingGrant) ----------------

        private async void FindPairingCandidatesButton_Click(object sender, RoutedEventArgs e)
        {
            string refreshRequestId = Guid.NewGuid().ToString("N");
            try
            {
                await EnsureHostAndConnectionAsync();
                _pairingPresenter.BeginRefreshCandidates(refreshRequestId);
                SyncPairingControls();

                PairingCandidatesResponsePayload response = await _ipc.GetPairingCandidatesAsync(refreshRequestId, CancellationToken.None);
                if (_pairingPresenter.ApplyCandidatesResponse(refreshRequestId, response))
                    SyncPairingControls();
            }
            catch (Exception ex)
            {
                Log("Ошибка обнаружения кандидатов Pairing: " + ex.Message);
                _pairingPresenter.ApplyOperationFailure(refreshRequestId, "PairingDiscoveryError", ex.Message);
                SyncPairingControls();
            }
        }

        private void PairingCandidatesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingPairingSelection) return;
            var item = PairingCandidatesListBox.SelectedItem as PairingCandidateInfo;
            if (item != null && _pairingPresenter.SelectCandidate(item.AdapterInstanceId, item.ConnectionGeneration))
            {
                ConfirmPairingButton.IsEnabled = _pairingPresenter.CanConfirm;
                CancelPairingPromptButton.IsEnabled = _pairingPresenter.CanCancelPrompt;
                PairingStatusText.Text = _pairingPresenter.StatusText;
            }
        }

        private async void ConfirmPairingButton_Click(object sender, RoutedEventArgs e)
        {
            string requestId = null;
            try
            {
                PairingDecisionRequestPayload payload;
                // ONLY explicit user button click reaches here with approved: true (never auto-confirmed on discovery).
                if (!_pairingPresenter.TryCreateDecisionPayload(true, out requestId, out payload)) return;
                SyncPairingControls();
                await EnsureHostAndConnectionAsync();
                await _ipc.SendPairingDecisionAsync(payload, requestId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log("Ошибка отправки решения Pairing: " + ex.Message);
                if (!string.IsNullOrEmpty(requestId))
                    _pairingPresenter.ApplyOperationFailure(requestId, "PairingIpcError", ex.Message);
                SyncPairingControls();
            }
        }

        private async void CancelPairingPromptButton_Click(object sender, RoutedEventArgs e)
        {
            string requestId = null;
            try
            {
                PairingDecisionRequestPayload payload;
                if (!_pairingPresenter.TryCreateDecisionPayload(false, out requestId, out payload)) return;
                SyncPairingControls();
                await EnsureHostAndConnectionAsync();
                await _ipc.SendPairingDecisionAsync(payload, requestId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log("Ошибка отправки отмены Pairing: " + ex.Message);
                if (!string.IsNullOrEmpty(requestId))
                    _pairingPresenter.ApplyOperationFailure(requestId, "PairingIpcError", ex.Message);
                SyncPairingControls();
            }
        }

        private async void CancelActivePairingButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string target = _pairingPresenter.ActivePairingRequestId;
                if (string.IsNullOrWhiteSpace(target)) return;
                await EnsureHostAndConnectionAsync();
                await _ipc.CancelPairingAsync(target, CancellationToken.None);
                Log("Запрошена отмена активного Pairing на Host (CancelRequest).");
            }
            catch (Exception ex)
            {
                Log("Ошибка отмены активного Pairing: " + ex.Message);
            }
        }

        private void SyncPairingControls()
        {
            _syncingPairingSelection = true;
            try
            {
                PairingCandidatesListBox.ItemsSource = _pairingPresenter.Candidates;
                if (!string.IsNullOrEmpty(_pairingPresenter.SelectedAdapterInstanceId))
                {
                    foreach (object obj in PairingCandidatesListBox.Items)
                    {
                        var c = obj as PairingCandidateInfo;
                        if (c != null && string.Equals(c.AdapterInstanceId, _pairingPresenter.SelectedAdapterInstanceId, StringComparison.Ordinal)
                            && c.ConnectionGeneration == _pairingPresenter.SelectedConnectionGeneration)
                        {
                            PairingCandidatesListBox.SelectedItem = c;
                            break;
                        }
                    }
                }
            }
            finally
            {
                _syncingPairingSelection = false;
            }

            ConfirmPairingButton.IsEnabled = _pairingPresenter.CanConfirm;
            CancelPairingPromptButton.IsEnabled = _pairingPresenter.CanCancelPrompt;
            CancelActivePairingButton.IsEnabled = _pairingPresenter.CanCancelInFlight;
            FindPairingCandidatesButton.IsEnabled = _pairingPresenter.Phase != PairingUiPhases.PairingInProgress
                && _pairingPresenter.Phase != PairingUiPhases.LoadingCandidates
                && _pairingPresenter.Phase != PairingUiPhases.ConfirmingDecision;
            PairingStatusText.Text = _pairingPresenter.StatusText;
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
                _pairingPresenter.ApplyTransportFailure(reason);
                SyncPairingControls();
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
            NewConversationButton.IsEnabled = chatIdle;
            DeleteConversationButton.IsEnabled = chatIdle;
            RenameConversationButton.IsEnabled = !_busyLifecycle;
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
