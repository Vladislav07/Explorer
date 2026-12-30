using System;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Security;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Safe outcome of identity + secret-state bootstrap. Never contains secrets; AdapterId is non-null ONLY when confirmed
    /// persisted (or already persisted and read cleanly). CanStartCandidateMode is true ONLY when Success && SecretStatus==NotFound.
    /// </summary>
    public sealed class AddInBootstrapResult
    {
        public bool Success { get; set; }
        public bool CanStartCandidateMode { get; set; }
        public string AdapterId { get; set; }
        public CredentialItemStatus IdentityStatus { get; set; }
        public CredentialItemStatus? SecretStatus { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// P-4.1.1 Fix A + Fix B orchestration of startup identity and secret-state checks (CM-only; no pipe/SQLite/registry):
    /// 1. Read persistent AdapterId via IAdapterIdentityStore.
    /// 2. Found & valid canonical GUID -> use it.
    /// 3. Proven NotFound -> generate new GUID and SaveIdentityAsync (persist + read-back inside store), then re-read to confirm.
    /// 4. ONLY AFTER identity confirmed persisted, read AdapterSecret status for that AdapterId via AdapterSecretStatusReader.
    /// 5-7. Any identity read/save error -> Fail-Closed (no unsaved random ID used, no secret read, candidate mode forbidden).
    ///    Corrupted identity (Invalid) -> Fail-Closed and NEVER auto-replaced. Identity Unavailable -> never generate new ID.
    /// Secret table: Found -> no candidate mode; NotFound -> candidate mode allowed; Unavailable/Invalid -> Fail-Closed forbidden.
    /// </summary>
    public static class AddInIdentityBootstrap
    {
        public static async Task<AddInBootstrapResult> ResolveAsync(
            IAdapterIdentityStore identityStore,
            ISecretStore32 secretStore,
            CancellationToken cancellationToken)
        {
            if (identityStore == null)
                return IdentityFailure("StorageUnavailable", CredentialItemStatus.Unavailable, "Identity store is not configured (Fail-Closed).");

            CredentialItemReadResult first = await SafeReadIdentityAsync(identityStore, cancellationToken).ConfigureAwait(false);
            CredentialItemStatus firstStatus = first != null ? first.Status : CredentialItemStatus.Unavailable;

            if (firstStatus == CredentialItemStatus.Unavailable)
                return IdentityFailure("AdapterIdentityUnavailable", firstStatus, "Credential Manager identity read failed or is unavailable (Fail-Closed).");

            if (firstStatus == CredentialItemStatus.Invalid)
                return IdentityFailure("AdapterIdentityInvalid", firstStatus, "Persisted AdapterId record is corrupted or not canonical (Fail-Closed, no auto-replacement).");

            if (firstStatus == CredentialItemStatus.Found)
            {
                string existingId;
                if (!TryExtractCanonicalId(first, out existingId))
                    return IdentityFailure("AdapterIdentityInvalid", CredentialItemStatus.Invalid, "Identity store returned Found with non-canonical GUID (Fail-Closed).");

                // Identity already persisted -> now allowed to read AdapterSecret for this AdapterId.
                return await CheckSecretAfterConfirmedIdentityAsync(existingId, secretStore, cancellationToken).ConfigureAwait(false);
            }

            // Proven NotFound (only status provenance from store):
            string candidateId = Guid.NewGuid().ToString("D");
            bool saved;
            try { saved = await identityStore.SaveIdentityAsync(candidateId, cancellationToken).ConfigureAwait(false); }
            catch { saved = false; }

            if (!saved)
                return IdentityFailure("IdentitySaveFailed", CredentialItemStatus.Unavailable, "Failed to persist new AdapterId or verify its read-back (Fail-Closed).");

            // Explicit confirmation read after SaveIdentityAsync before any AdapterSecret read:
            CredentialItemReadResult confirm = await SafeReadIdentityAsync(identityStore, cancellationToken).ConfigureAwait(false);
            string confirmedId;
            if (confirm == null || confirm.Status != CredentialItemStatus.Found || !TryExtractCanonicalId(confirm, out confirmedId)
                || !string.Equals(confirmedId, candidateId, StringComparison.Ordinal))
            {
                return IdentityFailure("IdentitySaveVerifyFailed", confirm != null ? confirm.Status : CredentialItemStatus.Unavailable,
                    "AdapterId read-back after save did not match persisted candidate (Fail-Closed).");
            }

            return await CheckSecretAfterConfirmedIdentityAsync(confirmedId, secretStore, cancellationToken).ConfigureAwait(false);
        }

        public static AddInBootstrapResult ResolveSync(
            IAdapterIdentityStore identityStore,
            ISecretStore32 secretStore,
            CancellationToken cancellationToken)
        {
            return ResolveAsync(identityStore, secretStore, cancellationToken).GetAwaiter().GetResult();
        }

        private static async Task<AddInBootstrapResult> CheckSecretAfterConfirmedIdentityAsync(
            string confirmedAdapterId,
            ISecretStore32 secretStore,
            CancellationToken cancellationToken)
        {
            if (secretStore == null)
            {
                return new AddInBootstrapResult
                {
                    Success = false, CanStartCandidateMode = false, AdapterId = confirmedAdapterId,
                    IdentityStatus = CredentialItemStatus.Found, SecretStatus = CredentialItemStatus.Unavailable,
                    ErrorCode = "StorageUnavailable", Message = "Secret store not configured after identity confirmation (Fail-Closed)."
                };
            }

            CredentialItemReadResult sec = await AdapterSecretStatusReader.ReadAsync(secretStore, confirmedAdapterId, cancellationToken).ConfigureAwait(false);
            CredentialItemStatus s = sec != null ? sec.Status : CredentialItemStatus.Unavailable;

            switch (s)
            {
                case CredentialItemStatus.Found:
                    return new AddInBootstrapResult
                    {
                        Success = true, CanStartCandidateMode = false, AdapterId = confirmedAdapterId,
                        IdentityStatus = CredentialItemStatus.Found, SecretStatus = s, ErrorCode = null,
                        Message = "AdapterId restored and existing AdapterSecret found; candidate mode will not run."
                    };
                case CredentialItemStatus.NotFound:
                    return new AddInBootstrapResult
                    {
                        Success = true, CanStartCandidateMode = true, AdapterId = confirmedAdapterId,
                        IdentityStatus = CredentialItemStatus.Found, SecretStatus = s, ErrorCode = null,
                        Message = "AdapterId persisted; AdapterSecret proven absent (NotFound) — candidate mode permitted."
                    };
                case CredentialItemStatus.Unavailable:
                    return new AddInBootstrapResult
                    {
                        Success = false, CanStartCandidateMode = false, AdapterId = confirmedAdapterId,
                        IdentityStatus = CredentialItemStatus.Found, SecretStatus = s,
                        ErrorCode = "SecretStoreUnavailable",
                        Message = "AdapterSecret read is Unavailable (CM/backend error) — Fail-Closed, candidate mode and Pairing forbidden."
                    };
                case CredentialItemStatus.Invalid:
                default:
                    return new AddInBootstrapResult
                    {
                        Success = false, CanStartCandidateMode = false, AdapterId = confirmedAdapterId,
                        IdentityStatus = CredentialItemStatus.Found, SecretStatus = s,
                        ErrorCode = "SecretStoreInvalid",
                        Message = "AdapterSecret record exists but is invalid (e.g. wrong length) — Fail-Closed, candidate mode and Pairing forbidden."
                    };
            }
        }

        private static async Task<CredentialItemReadResult> SafeReadIdentityAsync(IAdapterIdentityStore store, CancellationToken ct)
        {
            try
            {
                CredentialItemReadResult r = await store.ReadIdentityAsync(ct).ConfigureAwait(false);
                return r ?? CredentialItemReadResult.Unavailable();
            }
            catch
            {
                return CredentialItemReadResult.Unavailable(); // catch NEVER produces NotFound
            }
        }

        private static bool TryExtractCanonicalId(CredentialItemReadResult r, out string id)
        {
            id = null;
            byte[] b = r.GetBlobCopy();
            bool ok = AdapterIdentityRecordCodec.TryDecodeCanonicalGuid(b, out id);
            if (b != null) Array.Clear(b, 0, b.Length);
            return ok && AdapterIdentityRecordCodec.IsCanonicalGuid(id);
        }

        private static AddInBootstrapResult IdentityFailure(string errorCode, CredentialItemStatus identityStatus, string message)
        {
            return new AddInBootstrapResult
            {
                Success = false,
                CanStartCandidateMode = false,
                AdapterId = null, // never expose an unverified or newly generated unsaved ID for runtime/secret use
                IdentityStatus = identityStatus,
                SecretStatus = null,
                ErrorCode = errorCode,
                Message = message
            };
        }
    }
}
