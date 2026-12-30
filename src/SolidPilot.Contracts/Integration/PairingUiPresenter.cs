using System;
using System.Collections.Generic;
using SolidPilot.Contracts.Ipc;

namespace SolidPilot.Contracts.Integration
{
    public static class PairingUiPhases
    {
        public const string Idle = "Idle";
        public const string LoadingCandidates = "LoadingCandidates";
        public const string CandidatesShown = "CandidatesShown";
        public const string ConfirmingDecision = "ConfirmingDecision";
        public const string PairingInProgress = "PairingInProgress";
        public const string Succeeded = "Succeeded";
        public const string Failed = "Failed";
        public const string Cancelled = "Cancelled";
    }

    /// <summary>
    /// Testable UI presentation state machine for SOLIDWORKS Pairing (P-4.1).
    /// Pure C# in Contracts — depends on no WPF type, so it is unit-tested directly without referencing SolidPilot.UI.
    /// Invariants:
    /// - Discovery and showing candidates NEVER start Pairing. Pairing starts ONLY via explicit TryCreateDecisionPayload(true, ...).
    /// - PromptToken is held privately and placed ONLY into the outgoing Host IPC payload; it is never part of display text.
    /// - Any cancellation, failure, timeout or transport loss ends Fail-Closed (never leaves a confirmable stale token).
    /// </summary>
    public sealed class PairingUiPresenter
    {
        private readonly List<PairingCandidateInfo> _candidates = new List<PairingCandidateInfo>();
        private PairingCandidateInfo _selectedCandidate;
        private string _pendingRefreshRequestId;
        private string _decisionRequestId;
        private string _activePairingRequestId;
        private bool _awaitingCancelConfirmation;

        public string Phase { get; private set; } = PairingUiPhases.Idle;
        public string StatusText { get; private set; } = "Pairing не запрошен.";
        public string ErrorCode { get; private set; }
        public string LastOutcome { get; private set; }
        public string LastPairingAdapterId { get; private set; }

        public IReadOnlyList<PairingCandidateInfo> Candidates => _candidates.ToArray();
        public int CandidateCount => _candidates.Count;
        public string SelectedAdapterInstanceId => _selectedCandidate != null ? _selectedCandidate.AdapterInstanceId : null;
        public long SelectedConnectionGeneration => _selectedCandidate != null ? _selectedCandidate.ConnectionGeneration : 0;
        public string ActivePairingRequestId => _activePairingRequestId;

        public bool CanSelectCandidate => Phase == PairingUiPhases.CandidatesShown;
        public bool CanConfirm => Phase == PairingUiPhases.CandidatesShown
            && _selectedCandidate != null
            && !string.IsNullOrWhiteSpace(_selectedCandidate.PromptToken);
        public bool CanCancelPrompt => Phase == PairingUiPhases.CandidatesShown && _selectedCandidate != null;
        public bool CanCancelInFlight => (Phase == PairingUiPhases.PairingInProgress || Phase == PairingUiPhases.ConfirmingDecision)
            && !_awaitingCancelConfirmation
            && !string.IsNullOrWhiteSpace(_activePairingRequestId);

        public void BeginRefreshCandidates(string requestId)
        {
            if (string.IsNullOrWhiteSpace(requestId))
                throw new ArgumentException("Refresh requestId must be non-empty.", nameof(requestId));

            _pendingRefreshRequestId = requestId;
            _decisionRequestId = null;
            _activePairingRequestId = null;
            _selectedCandidate = null;
            _awaitingCancelConfirmation = false;
            _candidates.Clear();
            ErrorCode = null;
            LastOutcome = null;
            Phase = PairingUiPhases.LoadingCandidates;
            StatusText = "Запрос списка живых непарных AddIn кандидатов…";
        }

        public bool ApplyCandidatesResponse(string correlationRequestId, PairingCandidatesResponsePayload payload)
        {
            if (Phase != PairingUiPhases.LoadingCandidates || payload == null)
                return false;
            if (string.IsNullOrEmpty(correlationRequestId)
                || !string.Equals(correlationRequestId, _pendingRefreshRequestId, StringComparison.Ordinal))
                return false;

            _pendingRefreshRequestId = null;
            _candidates.Clear();
            if (payload.Candidates != null)
            {
                foreach (PairingCandidateInfo c in payload.Candidates)
                {
                    if (c == null || string.IsNullOrWhiteSpace(c.AdapterId) || string.IsNullOrWhiteSpace(c.AdapterInstanceId))
                        continue;
                    _candidates.Add(c);
                }
            }

            _selectedCandidate = null; // never auto-select or auto-confirm
            Phase = PairingUiPhases.CandidatesShown;
            ErrorCode = null;
            StatusText = _candidates.Count > 0
                ? "Обнаружено живых кандидатов: " + _candidates.Count + ". Выберите конкретного AddIn и явно подтвердите Pairing."
                : "Живых непарных AddIn кандидатов сейчас не обнаружено.";
            return true;
        }

        public bool SelectCandidate(string adapterInstanceId, long connectionGeneration)
        {
            if (!CanSelectCandidate || string.IsNullOrWhiteSpace(adapterInstanceId)) return false;
            foreach (PairingCandidateInfo c in _candidates)
            {
                if (string.Equals(c.AdapterInstanceId, adapterInstanceId, StringComparison.Ordinal)
                    && c.ConnectionGeneration == connectionGeneration)
                {
                    _selectedCandidate = c;
                    StatusText = "Выбран AddIn " + c.AdapterId + " (экземпляр " + c.AdapterInstanceId
                        + ", PID " + c.ClientProcessId + ", образ " + c.ImageName + "). Требуется явное подтверждение.";
                    return true;
                }
            }
            return false;
        }

        public bool TryCreateDecisionPayload(
            bool approved,
            out string requestId,
            out PairingDecisionRequestPayload payload)
        {
            requestId = null;
            payload = null;

            if (Phase != PairingUiPhases.CandidatesShown || _selectedCandidate == null)
                return false;
            if (string.IsNullOrWhiteSpace(_selectedCandidate.PromptToken))
                return false;

            string promptToken = _selectedCandidate.PromptToken;
            requestId = Guid.NewGuid().ToString("N");
            payload = new PairingDecisionRequestPayload
            {
                PromptToken = promptToken,
                Approved = approved
            };

            _decisionRequestId = requestId;
            _activePairingRequestId = requestId;
            _awaitingCancelConfirmation = !approved;
            Phase = PairingUiPhases.ConfirmingDecision;
            LastOutcome = null;
            ErrorCode = null;
            // Clear the prompt token from displayable candidate snapshot immediately so it cannot be reused or shown twice.
            _selectedCandidate = null;
            StatusText = approved
                ? "Отправлено подтверждение Pairing конкретного кандидата; Host проверяет идентичность…"
                : "Отправлен отказ/отмена подтверждения Pairing на Host…";
            return true;
        }

        public bool ApplyPairingStatus(string correlationRequestId, PairingStatusPayload status)
        {
            if (status == null || string.IsNullOrEmpty(correlationRequestId)) return false;
            bool matches = string.Equals(correlationRequestId, _activePairingRequestId, StringComparison.Ordinal)
                || string.Equals(correlationRequestId, _decisionRequestId, StringComparison.Ordinal);
            if (!matches) return false;

            LastOutcome = status.Outcome;
            string adapterPart = string.IsNullOrWhiteSpace(status.AdapterId) ? string.Empty : " (AdapterId " + status.AdapterId + ")";

            switch (status.Outcome)
            {
                case PairingUiOutcomes.Started:
                    if (Phase != PairingUiPhases.ConfirmingDecision || _awaitingCancelConfirmation) return false;
                    Phase = PairingUiPhases.PairingInProgress;
                    ErrorCode = null;
                    StatusText = "Pairing выполняется на Host для выбранного AddIn" + adapterPart + " (provisioning в локальном канале)…";
                    return true;

                case PairingUiOutcomes.Succeeded:
                    if (!status.Success) return ApplyFailedStatus(status, adapterPart);
                    if (Phase != PairingUiPhases.ConfirmingDecision && Phase != PairingUiPhases.PairingInProgress) return false;
                    Phase = PairingUiPhases.Succeeded;
                    ErrorCode = null;
                    LastPairingAdapterId = status.AdapterId;
                    ClearActiveTracking();
                    StatusText = "Pairing успешно завершён" + adapterPart
                        + ". Секрет сохранён в локальных хранилищах; рабочий статус Ready AddIn подтверждается отдельно через D.1.6 E2E handshake.";
                    return true;

                case PairingUiOutcomes.Cancelled:
                    Phase = PairingUiPhases.Cancelled;
                    ErrorCode = status.ErrorCode ?? "PairingConsentDenied";
                    ClearActiveTracking();
                    StatusText = "Pairing отменён или отклонён (Fail-Closed)" + adapterPart + ".";
                    return true;

                case PairingUiOutcomes.Failed:
                default:
                    return ApplyFailedStatus(status, adapterPart);
            }
        }

        public bool ApplyOperationFailure(string correlationRequestId, string errorCode, string message)
        {
            bool refreshMatch = !string.IsNullOrEmpty(correlationRequestId)
                && string.Equals(correlationRequestId, _pendingRefreshRequestId, StringComparison.Ordinal);
            bool decisionMatch = !string.IsNullOrEmpty(correlationRequestId)
                && (string.Equals(correlationRequestId, _activePairingRequestId, StringComparison.Ordinal)
                    || string.Equals(correlationRequestId, _decisionRequestId, StringComparison.Ordinal));
            if (!refreshMatch && !decisionMatch) return false;

            Phase = PairingUiPhases.Failed;
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "OperationFailed" : errorCode;
            ClearActiveTracking();
            _pendingRefreshRequestId = null;
            StatusText = "Операция Pairing завершилась ошибкой [" + ErrorCode + "]: " + (message ?? "");
            return true;
        }

        public void ApplyTransportFailure(string message)
        {
            Phase = PairingUiPhases.Failed;
            ErrorCode = "PairingTransportClosed";
            ClearActiveTracking();
            _pendingRefreshRequestId = null;
            StatusText = "Pairing прерван из-за потери IPC-соединения с Host (Fail-Closed). " + (message ?? "");
        }

        private bool ApplyFailedStatus(PairingStatusPayload status, string adapterPart)
        {
            Phase = PairingUiPhases.Failed;
            ErrorCode = string.IsNullOrWhiteSpace(status.ErrorCode) ? "PairingFailed" : status.ErrorCode;
            ClearActiveTracking();
            StatusText = "Pairing не выполнен (Fail-Closed)" + adapterPart + " [" + ErrorCode + "]: " + (status.Message ?? "");
            return true;
        }

        private void ClearActiveTracking()
        {
            _selectedCandidate = null;
            _decisionRequestId = null;
            _activePairingRequestId = null;
            _awaitingCancelConfirmation = false;
            _candidates.Clear();
        }
    }
}
