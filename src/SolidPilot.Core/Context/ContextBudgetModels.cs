using System;
using System.Collections.Generic;
using SolidPilot.Core.AI;

namespace SolidPilot.Core.Context
{
    public static class ContextBudgetErrorCodes
    {
        public const string UnknownModel = "UnknownModel";
        public const string MissingContextLimit = "MissingContextLimit";
        public const string TokenEstimationFailed = "TokenEstimationFailed";
        public const string NewMessageExceedsBudget = "NewMessageExceedsBudget";
        public const string ContextBudgetExceeded = "ContextBudgetExceeded";
        public const string ContextBuildError = "ContextBuildError";
    }

    public sealed class ContextHistoryItem
    {
        public string Role { get; set; }

        public string Content { get; set; }

        public string ReasoningContent { get; set; }

        public string Status { get; set; }

        public long Sequence { get; set; }
    }

    public sealed class ContextBudgetRequest
    {
        public string Model { get; set; }

        public bool IsModelKnown { get; set; }

        public long? ModelContextLimitTokens { get; set; }

        public string LimitSource { get; set; }

        public string LimitStatus { get; set; }

        // Generation reserve for this request (must equal MaxCompletionTokens actually sent in LlmCompletionRequest).
        public int MaxCompletionTokens { get; set; }

        // Configurable safety margin, subtracted ONCE in AvailableInputTokens = ModelContextLimit - MaxCompletionTokens - SafetyReserve.
        public int SafetyReserveTokens { get; set; }

        // Explicit API format overhead used ONLY when estimator.IncludesMessageFormatOverhead == false.
        public int FormatOverheadBaseTokens { get; set; } = 16;

        public int FormatOverheadPerMessageTokens { get; set; } = 6;

        public bool PreservePairs { get; set; } = true;

        public string SystemPrompt { get; set; }

        public string NewUserMessage { get; set; }

        // Full candidate history (selector itself filters non-Completed statuses and sorts by Sequence).
        public List<ContextHistoryItem> History { get; set; } = new List<ContextHistoryItem>();
    }

    public sealed class ContextBudgetDiagnostics
    {
        public string Model { get; set; }

        public long ModelContextLimitTokens { get; set; }

        public string LimitSource { get; set; }

        public string LimitStatus { get; set; }

        public string EstimationMethod { get; set; }

        public bool IsEstimated { get; set; }

        public long SystemPromptTokens { get; set; }

        public long NewUserMessageTokens { get; set; }

        public long HistoryTokens { get; set; }

        // False when optional diagnostic history estimate failed; summary then shows hst=n/a (0 is never presented as measured).
        public bool HistoryTokensAvailable { get; set; }

        public long FormatOverheadTokens { get; set; }

        public int MaxCompletionTokensReserve { get; set; }

        public int SafetyReserveTokens { get; set; }

        public long AvailableInputTokens { get; set; }

        public long EstimatedTotalInputTokens { get; set; }

        public int IncludedHistoryMessageCount { get; set; }

        public int ExcludedHistoryMessageCount { get; set; }

        public int ExcludedByStatusCount { get; set; }

        public int ExcludedByBudgetCount { get; set; }

        public int TotalRequestMessageCount { get; set; }

        // Compact numeric/categorical summary without any prompt text or secrets.
        public string ToSummaryString()
        {
            return string.Format(
                "m={0};lim={1};lstat={2};mth={3};est={4};sys={5};usr={6};hst={7};ovh={8};genR={9};safR={10};avIn={11};totIn={12};inc={13};exc={14};exSt={15};exBg={16}",
                SafeToken(Model), ModelContextLimitTokens, SafeToken(LimitStatus),
                SafeToken(EstimationMethod), IsEstimated,
                SystemPromptTokens, NewUserMessageTokens,
                HistoryTokensAvailable ? HistoryTokens.ToString(System.Globalization.CultureInfo.InvariantCulture) : "n/a",
                FormatOverheadTokens,
                MaxCompletionTokensReserve, SafetyReserveTokens, AvailableInputTokens, EstimatedTotalInputTokens,
                IncludedHistoryMessageCount, ExcludedHistoryMessageCount, ExcludedByStatusCount, ExcludedByBudgetCount);
        }

        private static string SafeToken(string s)
        {
            if (string.IsNullOrEmpty(s)) return "-";
            return s.Replace(" ", "_").Replace("\r", "").Replace("\n", "").Replace(";", ",");
        }
    }

    public sealed class ContextBudgetResult
    {
        public bool Success { get; set; }

        public string ErrorCode { get; set; }

        public string ErrorMessage { get; set; }

        public List<LlmMessage> SelectedMessages { get; set; } = new List<LlmMessage>();

        public ContextBudgetDiagnostics Diagnostics { get; set; }
    }
}
