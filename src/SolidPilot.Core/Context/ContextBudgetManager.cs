using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Core.AI;
using SolidPilot.Core.Conversations;

namespace SolidPilot.Core.Context
{
    /// <summary>
    /// Deterministic token-budget context selector (provider-agnostic, SQLite-agnostic, no side effects).
    ///
    /// Budget accounting (single-count rule, no double reserve or double format overhead):
    ///   AvailableInputTokens = ModelContextLimitTokens - MaxCompletionTokens - SafetyReserveTokens
    ///   EstimatedTotalInputTokens = estimator(candidateMessageList)
    ///                             + (estimator.IncludesMessageFormatOverhead ? 0 : BaseFormat + PerMessageFormat * count)
    /// A candidate fits iff EstimatedTotalInputTokens <= AvailableInputTokens.
    ///
    /// Selection: new user message is mandatory last; system prompt is mandatory first;
    /// eligible history is ONLY Status == Completed user/assistant; turn units are atomic
    /// ([user] or [user, assistant] — user/assistant pairs never split); units are taken newest-first
    /// and stopped at the first unit that does not fit -> contiguous chronological tail of whole turns.
    /// </summary>
    public sealed class ContextBudgetManager
    {
        public async Task<ContextBudgetResult> BuildContextAsync(
            ContextBudgetRequest request,
            ITokenEstimator estimator,
            CancellationToken cancellationToken)
        {
            var diag = new ContextBudgetDiagnostics
            {
                Model = request?.Model,
                ModelContextLimitTokens = request?.ModelContextLimitTokens ?? 0L,
                LimitSource = request?.LimitSource,
                LimitStatus = request?.LimitStatus,
                EstimationMethod = estimator?.MethodName ?? "None",
                IsEstimated = estimator == null || estimator.IsEstimated,
                MaxCompletionTokensReserve = request?.MaxCompletionTokens ?? 0,
                SafetyReserveTokens = request?.SafetyReserveTokens ?? 0
            };

            if (request == null || estimator == null)
            {
                return Fail(diag, ContextBudgetErrorCodes.ContextBuildError, "Не заданы параметры бюджета или оценщик токенов.");
            }

            try
            {
                // 1. Model known and model-specific context limit checks (before any token counting or API call).
                if (!request.IsModelKnown || string.IsNullOrWhiteSpace(request.Model))
                {
                    return Fail(diag, ContextBudgetErrorCodes.UnknownModel,
                        "Модель '" + (request.Model ?? string.Empty) + "' неизвестна: лимит контекста для неё не может быть назначен по другой модели. Проверьте модель через список моделей аккаунта.");
                }

                if (!request.ModelContextLimitTokens.HasValue || request.ModelContextLimitTokens.Value <= 0)
                {
                    return Fail(diag, ContextBudgetErrorCodes.MissingContextLimit,
                        "Нет достоверной информации о лимите контекста для модели '" + request.Model + "' (context_length не получен из /models и не задан в конфигурации модели). Запрос не отправлен.");
                }

                if (request.MaxCompletionTokens <= 0 || request.SafetyReserveTokens < 0)
                {
                    return Fail(diag, ContextBudgetErrorCodes.ContextBuildError,
                        "Некорректные параметры бюджета: резерв генерации должен быть > 0, резерв безопасности >= 0.");
                }

                long availableInput = request.ModelContextLimitTokens.Value - (long)request.MaxCompletionTokens - (long)request.SafetyReserveTokens;
                diag.AvailableInputTokens = availableInput;

                if (availableInput <= 0)
                {
                    return Fail(diag, ContextBudgetErrorCodes.ContextBudgetExceeded,
                        "Резерв на генерацию (" + request.MaxCompletionTokens + ") и резерв безопасности (" + request.SafetyReserveTokens +
                        ") исчерпывают лимит контекста модели (" + request.ModelContextLimitTokens.Value + "). Доступно для входа: " + availableInput);
                }

                if (string.IsNullOrWhiteSpace(request.NewUserMessage))
                {
                    return Fail(diag, ContextBudgetErrorCodes.NewMessageExceedsBudget, "Новое сообщение пользователя пустое — запрос не может быть сформирован.");
                }

                // 2. Filter eligible history statuses/roles (never Pending/Streaming/Cancelled/Failed/Interrupted) and sort chronologically.
                var allHistory = request.History ?? new List<ContextHistoryItem>();
                var eligible = new List<ContextHistoryItem>();
                foreach (ContextHistoryItem h in allHistory)
                {
                    if (h == null) continue;
                    bool completedStatus = string.Equals(h.Status, ConversationMessageStatuses.Completed, StringComparison.Ordinal);
                    bool validRole = string.Equals(h.Role, LlmRoles.User, StringComparison.Ordinal) ||
                                    string.Equals(h.Role, LlmRoles.Assistant, StringComparison.Ordinal);
                    if (completedStatus && validRole) eligible.Add(h);
                }

                eligible.Sort((a, b) =>
                {
                    // Deterministic order: Sequence ASC; ties broken by user-before-assistant role order (pair safety),
                    // then ordinal Content and ReasoningContent. Never depends on input list order or List.Sort instability.
                    int cmp = a.Sequence.CompareTo(b.Sequence);
                    if (cmp != 0) return cmp;
                    int ra = RoleOrderForSequenceTieBreak(a.Role);
                    int rb = RoleOrderForSequenceTieBreak(b.Role);
                    cmp = ra.CompareTo(rb);
                    if (cmp != 0) return cmp;
                    cmp = string.Compare(a.Content ?? string.Empty, b.Content ?? string.Empty, StringComparison.Ordinal);
                    if (cmp != 0) return cmp;
                    return string.Compare(a.ReasoningContent ?? string.Empty, b.ReasoningContent ?? string.Empty, StringComparison.Ordinal);
                });
                diag.ExcludedByStatusCount = CountOriginalNonEmpty(allHistory) - eligible.Count;

                LlmMessage systemMsg = string.IsNullOrWhiteSpace(request.SystemPrompt)
                    ? null
                    : new LlmMessage { Role = LlmRoles.System, Content = request.SystemPrompt };
                var newUserMsg = new LlmMessage { Role = LlmRoles.User, Content = request.NewUserMessage };

                // Diagnostic part estimates (payload text tokens).
                diag.SystemPromptTokens = systemMsg != null ? await SafeEstimateAsync(estimator, request.Model, new List<LlmMessage> { systemMsg }, cancellationToken).ConfigureAwait(false) : 0L;
                diag.NewUserMessageTokens = await SafeEstimateAsync(estimator, request.Model, new List<LlmMessage> { newUserMsg }, cancellationToken).ConfigureAwait(false);

                // 3. Mandatory block (system + new user message) must fit within AvailableInputTokens on its own.
                var mandatoryList = BuildMessageList(systemMsg, new List<List<LlmMessage>>(), newUserMsg);
                long mandatoryTotal = await MeasureTotalAsync(estimator, request, mandatoryList, cancellationToken).ConfigureAwait(false);
                if (mandatoryTotal > availableInput)
                {
                    diag.EstimatedTotalInputTokens = mandatoryTotal;
                    diag.FormatOverheadTokens = FormatOverhead(request, estimator, mandatoryList.Count);
                    diag.ExcludedHistoryMessageCount = eligible.Count;
                    diag.ExcludedByBudgetCount = eligible.Count;
                    diag.TotalRequestMessageCount = mandatoryList.Count;

                    return Fail(diag, ContextBudgetErrorCodes.NewMessageExceedsBudget,
                        "Новое сообщение пользователя вместе с системным промптом не помещается в бюджет: оценка обязательного входа " + mandatoryTotal +
                        " токенов > доступного входного бюджета " + availableInput + " токенов (лимит модели " + request.ModelContextLimitTokens.Value +
                        ", резерв генерации " + request.MaxCompletionTokens + ", резерв безопасности " + request.SafetyReserveTokens + "). Запрос к API не отправлен.");
                }

                // 4. Build atomic history units from chronological eligible messages.
                List<List<LlmMessage>> units = BuildTurnUnits(eligible, request.PreservePairs);

                // 5. Greedy newest-first selection of whole units -> contiguous chronological tail (stop at first non-fitting unit).
                var selectedUnits = new List<List<LlmMessage>>();
                List<LlmMessage> lastFittingMessages = mandatoryList;
                long lastFittingEstimate = mandatoryTotal;

                for (int u = units.Count - 1; u >= 0; u--)
                {
                    var candidateUnits = new List<List<LlmMessage>>(selectedUnits.Count + 1) { units[u] };
                    candidateUnits.AddRange(selectedUnits);

                    List<LlmMessage> candidateMessages = BuildMessageList(systemMsg, candidateUnits, newUserMsg);
                    long candidateEstimate = await MeasureTotalAsync(estimator, request, candidateMessages, cancellationToken).ConfigureAwait(false);

                    if (candidateEstimate <= availableInput)
                    {
                        selectedUnits = candidateUnits;
                        lastFittingMessages = candidateMessages;
                        lastFittingEstimate = candidateEstimate;
                    }
                    else
                    {
                        // Boundary rule: older turns belong to an earlier contiguous boundary — stop without cutting any message in half.
                        break;
                    }
                }

                var finalHistory = new List<LlmMessage>();
                foreach (var unit in selectedUnits) finalHistory.AddRange(unit);

                diag.EstimatedTotalInputTokens = lastFittingEstimate;
                diag.FormatOverheadTokens = FormatOverhead(request, estimator, lastFittingMessages.Count);
                if (finalHistory.Count == 0)
                {
                    // Exact zero is factual when selected history is empty (no measurement needed).
                    diag.HistoryTokens = 0;
                    diag.HistoryTokensAvailable = true;
                }
                else
                {
                    // Optional diagnostic estimate: its failure must not turn a valid selection into TokenEstimationFailed
                    // or trigger Auto fallback. Never mix Local value into Remote diagnostics: mark value unavailable (hst=n/a).
                    try
                    {
                        diag.HistoryTokens = await SafeEstimateAsync(estimator, request.Model, finalHistory, cancellationToken).ConfigureAwait(false);
                        diag.HistoryTokensAvailable = true;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        diag.HistoryTokens = 0;
                        diag.HistoryTokensAvailable = false;
                    }
                }
                diag.IncludedHistoryMessageCount = finalHistory.Count;
                diag.ExcludedByBudgetCount = eligible.Count - finalHistory.Count;
                diag.ExcludedHistoryMessageCount = diag.ExcludedByStatusCount + diag.ExcludedByBudgetCount;
                diag.TotalRequestMessageCount = lastFittingMessages.Count;

                // Final safety invariant: never return context above budget.
                if (lastFittingEstimate > availableInput)
                {
                    return Fail(diag, ContextBudgetErrorCodes.ContextBudgetExceeded,
                        "Итоговый оценочный контекст (" + lastFittingEstimate + ") превысил допустимый бюджет (" + availableInput + "). Запрос к API не отправлен.");
                }

                return new ContextBudgetResult
                {
                    Success = true,
                    SelectedMessages = lastFittingMessages,
                    Diagnostics = diag
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                string detail = ex is LlmProviderException lex ? lex.Message : ex.GetType().Name;
                if (detail.Length > 260) detail = detail.Substring(0, 260);
                return Fail(diag, ContextBudgetErrorCodes.TokenEstimationFailed,
                    "Не удалось оценить количество токенов запроса: " + detail + " Запрос к KIMI API не отправлен.");
            }
        }

        private static List<List<LlmMessage>> BuildTurnUnits(List<ContextHistoryItem> chronological, bool preservePairs)
        {
            var units = new List<List<LlmMessage>>();
            List<LlmMessage> current = null;

            foreach (ContextHistoryItem h in chronological)
            {
                var msg = new LlmMessage
                {
                    Role = h.Role,
                    Content = h.Content ?? string.Empty,
                    ReasoningContent = h.Role == LlmRoles.Assistant ? h.ReasoningContent : null
                };

                if (!preservePairs)
                {
                    units.Add(new List<LlmMessage> { msg });
                    continue;
                }

                if (h.Role == LlmRoles.User)
                {
                    // User always opens a new turn unit; consecutive user messages stay separate turns (never merged).
                    current = new List<LlmMessage> { msg };
                    units.Add(current);
                }
                else
                {
                    // Assistant joins only an immediately preceding user in this unit; orphan assistant is skipped
                    // without creating a standalone unit and without disturbing following units.
                    if (current != null && current[current.Count - 1].Role == LlmRoles.User)
                    {
                        current.Add(msg);
                    }
                }
            }

            return units;
        }

        private static int RoleOrderForSequenceTieBreak(string role)
        {
            if (string.Equals(role, LlmRoles.User, StringComparison.Ordinal)) return 0;
            if (string.Equals(role, LlmRoles.Assistant, StringComparison.Ordinal)) return 1;
            return 2;
        }

        private static List<LlmMessage> BuildMessageList(LlmMessage systemMsg, List<List<LlmMessage>> units, LlmMessage newUserMsg)
        {
            var list = new List<LlmMessage>();
            if (systemMsg != null) list.Add(systemMsg);
            foreach (var unit in units) list.AddRange(unit);
            list.Add(newUserMsg);
            return list;
        }

        private static long FormatOverhead(ContextBudgetRequest request, ITokenEstimator estimator, int messageCount)
        {
            if (estimator.IncludesMessageFormatOverhead) return 0L;
            return (long)Math.Max(0, request.FormatOverheadBaseTokens) + (long)Math.Max(0, request.FormatOverheadPerMessageTokens) * messageCount;
        }

        private static async Task<long> MeasureTotalAsync(
            ITokenEstimator estimator,
            ContextBudgetRequest request,
            List<LlmMessage> messages,
            CancellationToken ct)
        {
            long raw = await SafeEstimateAsync(estimator, request.Model, messages, ct).ConfigureAwait(false);
            long total = raw + FormatOverhead(request, estimator, messages.Count);
            if (raw < 0 || total < 0) throw new InvalidOperationException("Estimator returned negative token count.");
            return total;
        }

        private static async Task<long> SafeEstimateAsync(ITokenEstimator estimator, string model, List<LlmMessage> messages, CancellationToken ct)
        {
            long value = await estimator.EstimateTokensAsync(model, messages, ct).ConfigureAwait(false);
            if (value < 0) throw new InvalidOperationException("Estimator returned negative token count.");
            return value;
        }

        private static int CountOriginalNonEmpty(List<ContextHistoryItem> list)
        {
            int n = 0;
            foreach (var h in list) { if (h != null) n++; }
            return n;
        }

        private static ContextBudgetResult Fail(ContextBudgetDiagnostics diag, string code, string message)
        {
            return new ContextBudgetResult
            {
                Success = false,
                ErrorCode = code,
                ErrorMessage = message,
                SelectedMessages = new List<LlmMessage>(),
                Diagnostics = diag
            };
        }
    }
}
