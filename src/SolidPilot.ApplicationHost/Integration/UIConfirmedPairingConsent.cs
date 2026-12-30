using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.Diagnostics;

namespace SolidPilot.ApplicationHost.Integration
{
    /// <summary>
    /// Real IUserPairingConsent for UI-initiated Pairing (P-4.1, §3.4). Replaces userConsent=null in ApplicationHost.
    /// Returns true ONLY when a live one-time pending ticket exists that was explicitly registered after:
    /// - UI user explicit Approved=true decision on a shown candidate;
    /// - atomic one-time consumption of a valid, non-expired PromptToken bound to (AdapterId, AdapterInstanceId, PID, ConnectionGeneration).
    /// Ticket is removed atomically on first ConfirmPairingAsync call and re-checked against live candidate generation.
    /// Null provider (if coordinator is constructed with null) still fails closed in PilProvisioningCoordinator.
    /// </summary>
    public sealed class UIConfirmedPairingConsent : IUserPairingConsent
    {
        private sealed class PendingTicket
        {
            public string CandidateKey;
            public long ConnectionGeneration;
            public string AdapterId;
            public string AdapterInstanceId;
            public DateTimeOffset ExpiresAtUtc;
        }

        private readonly object _gate = new object();
        private readonly Dictionary<string, PendingTicket> _pendingByCandidateKey = new Dictionary<string, PendingTicket>(StringComparer.Ordinal);
        private readonly Func<DateTimeOffset> _clock;
        private Func<string, long, bool> _candidateGenerationValidator;

        public UIConfirmedPairingConsent(Func<DateTimeOffset> clock = null)
        {
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        public void SetCandidateGenerationValidator(Func<string, long, bool> validator)
        {
            _candidateGenerationValidator = validator;
        }

        public void RegisterConfirmedPrompt(
            string candidateKey,
            long connectionGeneration,
            string adapterId,
            string adapterInstanceId,
            DateTimeOffset expiresAtUtc)
        {
            if (string.IsNullOrWhiteSpace(candidateKey) || string.IsNullOrWhiteSpace(adapterId)
                || string.IsNullOrWhiteSpace(adapterInstanceId) || expiresAtUtc <= _clock())
            {
                return;
            }

            lock (_gate)
            {
                _pendingByCandidateKey[candidateKey] = new PendingTicket
                {
                    CandidateKey = candidateKey,
                    ConnectionGeneration = connectionGeneration,
                    AdapterId = adapterId,
                    AdapterInstanceId = adapterInstanceId,
                    ExpiresAtUtc = expiresAtUtc
                };
            }
        }

        public void RevokePending(string candidateKey, long? connectionGeneration = null)
        {
            if (string.IsNullOrEmpty(candidateKey)) return;
            lock (_gate)
            {
                PendingTicket existing;
                if (_pendingByCandidateKey.TryGetValue(candidateKey, out existing))
                {
                    if (!connectionGeneration.HasValue || existing.ConnectionGeneration == connectionGeneration.Value)
                        _pendingByCandidateKey.Remove(candidateKey);
                }
            }
        }

        public int PendingTicketCount
        {
            get
            {
                lock (_gate)
                {
                    SweepExpiredUnsafe();
                    return _pendingByCandidateKey.Count;
                }
            }
        }

        public Task<bool> ConfirmPairingAsync(string adapterId, string adapterInstanceId, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested
                || string.IsNullOrWhiteSpace(adapterId) || string.IsNullOrWhiteSpace(adapterInstanceId))
            {
                return Task.FromResult(false);
            }

            PendingTicket chosen = null;
            lock (_gate)
            {
                SweepExpiredUnsafe();
                foreach (KeyValuePair<string, PendingTicket> kv in _pendingByCandidateKey)
                {
                    if (string.Equals(kv.Value.AdapterId, adapterId, StringComparison.Ordinal)
                        && string.Equals(kv.Value.AdapterInstanceId, adapterInstanceId, StringComparison.Ordinal))
                    {
                        chosen = kv.Value;
                        _pendingByCandidateKey.Remove(kv.Key); // atomic one-time consumption
                        break;
                    }
                }
            }

            if (chosen == null) return Task.FromResult(false);
            if (_clock() >= chosen.ExpiresAtUtc) return Task.FromResult(false);

            Func<string, long, bool> validator = _candidateGenerationValidator;
            if (validator == null) return Task.FromResult(false);

            bool liveGeneration;
            try { liveGeneration = validator(chosen.CandidateKey, chosen.ConnectionGeneration); }
            catch { liveGeneration = false; }

            if (!liveGeneration)
            {
                try { DiagnosticLogger.Write("pairing_consent_rejected", "Pairing", null, "GenerationOrLivenessFailed"); } catch { }
            }
            return Task.FromResult(liveGeneration);
        }

        private void SweepExpiredUnsafe()
        {
            DateTimeOffset now = _clock();
            var expired = new List<string>();
            foreach (KeyValuePair<string, PendingTicket> kv in _pendingByCandidateKey)
                if (now >= kv.Value.ExpiresAtUtc) expired.Add(kv.Key);
            foreach (string k in expired) _pendingByCandidateKey.Remove(k);
        }
    }
}
