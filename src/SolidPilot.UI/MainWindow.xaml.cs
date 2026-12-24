using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using SolidPilot.Contracts.Ipc;
using SolidPilot.UI.Ipc;

namespace SolidPilot.UI
{
    public partial class MainWindow : Window
    {
        private readonly string _pipeName = IpcDefaults.PipeName;
        private readonly HostProcessManager _hostManager = new HostProcessManager();
        private readonly IpcClient _ipc = new IpcClient();

        private string _activeOperationId;
        private bool _busyLifecycle;
        private bool _closing;
        private bool _cleanupCompleted;

        public MainWindow()
        {
            InitializeComponent();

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
            Log("Технический UI запущен. Целевая платформа UI: .NET Framework 4.8.");
        }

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
                }
                catch (IpcProtocolException ex)
                {
                    Log("Ошибка разбора события от Host: " + ex.Message);
                }
            }));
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

                _ipc.Disconnect();
                HostStatusText.Text = "Остановлен";
                IpcStatusText.Text = "Отключено";
                if (_activeOperationId != null)
                {
                    OperationStateText.Text = "Host завершился до окончания операции";
                    _activeOperationId = null;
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
