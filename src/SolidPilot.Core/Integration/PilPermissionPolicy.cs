using System;
using System.Collections.Generic;

namespace SolidPilot.Core.Integration
{
    public static class PilPermissionScopes
    {
        public const string Session = "session";
        public const string ActiveDocument = "active-document";

        public static bool IsKnown(string scope)
        {
            return string.Equals(scope, Session, StringComparison.Ordinal)
                || string.Equals(scope, ActiveDocument, StringComparison.Ordinal);
        }
    }

    public static class PilPermissionEffects
    {
        public const string Allow = "Allow";
        public const string Deny = "Deny";
    }

    public static class PilPermissionReasonCodes
    {
        public const string Allowed = "Allowed";
        public const string UnknownCommand = "UnknownCommand";
        public const string MutatingCommandDenied = "MutatingCommandDenied";
        public const string AdapterNotRegistered = "AdapterNotRegistered";
        public const string AdapterIdInvalid = "AdapterIdInvalid";
        public const string AdapterRevoked = "AdapterRevoked";
        public const string AdapterNotActive = "AdapterNotActive";
        public const string SessionNotReady = "SessionNotReady";
        public const string ScopeMismatch = "ScopeMismatch";
        public const string DenyOverrides = "DenyOverrides";
        public const string DefaultDeny = "DefaultDeny";
    }

    /// <summary>
    /// Minimal permission rule: exact command name, Allow/Deny effect and exact scope (session or active-document).
    /// </summary>
    public sealed class PilPermissionRule
    {
        public string Command { get; set; }

        public string Effect { get; set; }

        public string Scope { get; set; }
    }

    /// <summary>
    /// Decision of PilPermissionPolicy: Allow/Deny plus machine-readable reason code and Host-side classification.
    /// </summary>
    public sealed class PilPermissionDecision
    {
        public bool Allowed { get; set; }

        public string Effect { get; set; }

        public string ReasonCode { get; set; }

        public string Classification { get; set; }
    }

    /// <summary>
    /// Minimal G-2.1 permission policy for CAD-Adapter commands: Default Deny, Deny Overrides, scope check,
    /// AdapterId/registration checks, Revoked rejection and Ready session requirement.
    /// Host/IPC transport diagnostics (Host process, IPC connectivity, pipe link state, versions) are NOT
    /// Adapter commands and are outside this policy; Diagnostic.Ping and Diagnostic.GetCadStatus here are
    /// strictly Adapter commands and always require full Adapter registration/trust checks.
    /// Public policy always uses the fixed production classifier (no alternative classifier in public API).
    /// </summary>
    public sealed class PilPermissionPolicy
    {
        private readonly PilCommandClassifier _classifier;

        public PilPermissionPolicy()
            : this(new PilCommandClassifier())
        {
        }

        // Internal constructor used only to test policy branches (Mutating / Unknown / empty allowlist) in isolation.
        internal PilPermissionPolicy(PilCommandClassifier classifier)
        {
            _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        }

        /// <summary>
        /// Evaluates whether an Adapter command is allowed for the given adapter/session/scope under the supplied rules.
        /// extraProperties is accepted ONLY so tests/callers can pass arbitrary client metadata (e.g. IsMutating=false,
        /// TransportDiagnostic=true, SqliteUnavailable=true) and verify it has zero influence: never read by this method.
        /// </summary>
        public PilPermissionDecision Evaluate(
            string command,
            PilAdapterRecord adapterRecord,
            string sessionState,
            string scope,
            IEnumerable<PilPermissionRule> rules,
            IDictionary<string, object> extraProperties = null)
        {
            // Command classification comes solely from the Host/Core classifier instance.
            string classification = _classifier.Classify(command);

            if (string.Equals(classification, PilCommandClassifications.Mutating, StringComparison.Ordinal))
            {
                return Deny(PilPermissionReasonCodes.MutatingCommandDenied, classification);
            }

            if (!string.Equals(classification, PilCommandClassifications.ReadOnly, StringComparison.Ordinal))
            {
                // Unknown (and any unexpected classification value) is conservatively denied.
                return Deny(PilPermissionReasonCodes.UnknownCommand, classification);
            }

            if (adapterRecord == null)
            {
                return Deny(PilPermissionReasonCodes.AdapterNotRegistered, classification);
            }

            if (string.IsNullOrWhiteSpace(adapterRecord.AdapterId))
            {
                // Structural identity check only (no GUID-format restriction on AdapterId here).
                return Deny(PilPermissionReasonCodes.AdapterIdInvalid, classification);
            }

            if (string.Equals(adapterRecord.Status, PilAdapterStatuses.Revoked, StringComparison.Ordinal))
            {
                return Deny(PilPermissionReasonCodes.AdapterRevoked, classification);
            }

            if (!string.Equals(adapterRecord.Status, PilAdapterStatuses.Active, StringComparison.Ordinal))
            {
                // Only explicit Active trust status is accepted; unknown/null statuses are denied.
                return Deny(PilPermissionReasonCodes.AdapterNotActive, classification);
            }

            if (!string.Equals(sessionState, PilSessionStates.Ready, StringComparison.Ordinal))
            {
                return Deny(PilPermissionReasonCodes.SessionNotReady, classification);
            }

            if (!PilPermissionScopes.IsKnown(scope))
            {
                return Deny(PilPermissionReasonCodes.ScopeMismatch, classification);
            }

            bool hasApplicableAllow = false;
            bool hasApplicableDeny = false;

            if (rules != null)
            {
                foreach (PilPermissionRule rule in rules)
                {
                    if (rule == null)
                    {
                        continue;
                    }

                    bool commandMatches = string.Equals(rule.Command, command, StringComparison.Ordinal);
                    bool scopeMatches = string.Equals(rule.Scope, scope, StringComparison.Ordinal);
                    if (!commandMatches || !scopeMatches)
                    {
                        continue;
                    }

                    if (string.Equals(rule.Effect, PilPermissionEffects.Allow, StringComparison.Ordinal))
                    {
                        hasApplicableAllow = true;
                    }
                    else
                    {
                        // Explicit Deny OR any malformed/unknown effect on an applicable rule counts as Deny (Deny Overrides).
                        hasApplicableDeny = true;
                    }
                }
            }

            if (hasApplicableDeny)
            {
                return Deny(PilPermissionReasonCodes.DenyOverrides, classification);
            }

            if (hasApplicableAllow)
            {
                return new PilPermissionDecision
                {
                    Allowed = true,
                    Effect = PilPermissionEffects.Allow,
                    ReasonCode = PilPermissionReasonCodes.Allowed,
                    Classification = classification
                };
            }

            // Default Deny: no applicable Allow rule (including empty or null rule set).
            return Deny(PilPermissionReasonCodes.DefaultDeny, classification);
        }

        private static PilPermissionDecision Deny(string reasonCode, string classification)
        {
            return new PilPermissionDecision
            {
                Allowed = false,
                Effect = PilPermissionEffects.Deny,
                ReasonCode = reasonCode,
                Classification = classification
            };
        }
    }
}
