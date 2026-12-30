using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.Contracts.Pil.Provisioning
{
    /// <summary>
    /// Safe result of a provisioning exchange — never contains secret bytes or grant token strings.
    /// </summary>
    public sealed class ProvisioningClientResult
    {
        public bool Success { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
        public string SessionId { get; set; }
    }

    /// <summary>
    /// Shared client-side provisioning protocol engine over an already connected local Named Pipe Stream.
    /// Used by production AddIn (AddInProvisioningClient on net48) and by Host-side isolated protocol tests.
    /// Grant and secret travel ONLY inside this dedicated provisioning stream — never via PilAuthResponse or T1/T2.
    /// Activation (placing secret into AddIn session state) runs ONLY after Host sends Complete("Paired").
    /// </summary>
    public static class ProvisioningClientCore
    {
        public static async Task<ProvisioningClientResult> RunOverStreamAsync(
            Stream stream,
            string adapterId,
            string adapterInstanceId,
            string sessionId,
            Func<string, byte[], CancellationToken, Task<bool>> saveAndVerifySecretAsync,
            Func<string, CancellationToken, Task<bool>> cleanupSecretAsync,
            Func<byte[], Task> activateSecretAsync,
            CancellationToken cancellationToken)
        {
            if (stream == null) return Fail("InvalidPayload", "Stream is null.", sessionId);
            if (saveAndVerifySecretAsync == null || cleanupSecretAsync == null || activateSecretAsync == null)
                return Fail("StorageUnavailable", "Provisioning callbacks are not configured.", sessionId);

            try
            {
                PilProvisioningPipeNames.RequireCanonicalGuid(sessionId, "SessionId");

                await PilProvisioningCodec.WriteAsync(stream, new PilProvisioningEnvelope
                {
                    Version = PilProvisioningCodec.ProtocolVersion,
                    MessageKind = PilProvisioningMessageKinds.ClientHello,
                    SessionId = sessionId,
                    AdapterId = adapterId,
                    AdapterInstanceId = adapterInstanceId
                }, cancellationToken).ConfigureAwait(false);

                PilProvisioningEnvelope ch = await PilProvisioningCodec.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                if (ch == null) return Fail("PairingTransportClosed", "EOF before ServerChallenge.", sessionId);
                if (!string.Equals(ch.MessageKind, PilProvisioningMessageKinds.ServerChallenge, StringComparison.Ordinal))
                    return Fail("InvalidPayload", "Expected ServerChallenge.", sessionId);
                if (!IdsMatch(ch, sessionId, adapterId, adapterInstanceId))
                    return Fail("AdapterInstanceMismatch", "ServerChallenge identifiers do not match request.", sessionId);

                await PilProvisioningCodec.WriteAsync(stream, new PilProvisioningEnvelope
                {
                    Version = PilProvisioningCodec.ProtocolVersion,
                    MessageKind = PilProvisioningMessageKinds.ClientGrant,
                    SessionId = sessionId,
                    AdapterId = adapterId,
                    AdapterInstanceId = adapterInstanceId,
                    GrantToken = ch.GrantToken,
                    ServerNonce = ch.ServerNonce
                }, cancellationToken).ConfigureAwait(false);

                PilProvisioningEnvelope del = await PilProvisioningCodec.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                if (del == null) return Fail("PairingTransportClosed", "EOF while waiting for secret delivery.", sessionId);
                if (string.Equals(del.MessageKind, PilProvisioningMessageKinds.Abort, StringComparison.Ordinal))
                    return Fail(string.IsNullOrWhiteSpace(del.Status) ? "PairingRequired" : del.Status, "Server aborted before secret delivery.", sessionId);
                if (!string.Equals(del.MessageKind, PilProvisioningMessageKinds.DeliverSecret, StringComparison.Ordinal))
                    return Fail("InvalidPayload", "Expected DeliverSecret.", sessionId);
                if (!IdsMatch(del, sessionId, adapterId, adapterInstanceId))
                    return Fail("AdapterInstanceMismatch", "DeliverSecret identifiers do not match session.", sessionId);

                byte[] secret = null;
                try
                {
                    secret = PilCryptoPrimitives.DecodeBase64UrlCanonical(del.SecretB64Url);
                }
                catch
                {
                    secret = null;
                }
                if (secret == null || secret.Length != 32)
                    return Fail("InvalidPayload", "Delivered secret is not 32 bytes.", sessionId);

                bool saved;
                try
                {
                    saved = await saveAndVerifySecretAsync(adapterId, (byte[])secret.Clone(), cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    saved = false;
                }

                if (!saved)
                {
                    await BestEffortCleanupAsync(cleanupSecretAsync, adapterId, cancellationToken).ConfigureAwait(false);
                    try
                    {
                        await PilProvisioningCodec.WriteAsync(stream, new PilProvisioningEnvelope
                        {
                            Version = PilProvisioningCodec.ProtocolVersion,
                            MessageKind = PilProvisioningMessageKinds.ClientSecretAck,
                            SessionId = sessionId,
                            AdapterId = adapterId,
                            AdapterInstanceId = adapterInstanceId,
                            Saved = false
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    catch { }
                    Array.Clear(secret, 0, secret.Length);
                    return Fail("StorageUnavailable", "Secret store save/read-back failed (Fail-Closed).", sessionId);
                }

                string hashB64 = PilProvisioningCodec.ComputeSha256B64Url(secret);
                await PilProvisioningCodec.WriteAsync(stream, new PilProvisioningEnvelope
                {
                    Version = PilProvisioningCodec.ProtocolVersion,
                    MessageKind = PilProvisioningMessageKinds.ClientSecretAck,
                    SessionId = sessionId,
                    AdapterId = adapterId,
                    AdapterInstanceId = adapterInstanceId,
                    Saved = true,
                    SecretSha256B64Url = hashB64
                }, cancellationToken).ConfigureAwait(false);

                PilProvisioningEnvelope fin = await PilProvisioningCodec.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                if (fin == null)
                {
                    await BestEffortCleanupAsync(cleanupSecretAsync, adapterId, cancellationToken).ConfigureAwait(false);
                    Array.Clear(secret, 0, secret.Length);
                    return Fail("PairingNotCompleted", "EOF before Complete(Paired).", sessionId);
                }

                if (string.Equals(fin.MessageKind, PilProvisioningMessageKinds.Abort, StringComparison.Ordinal))
                {
                    await BestEffortCleanupAsync(cleanupSecretAsync, adapterId, cancellationToken).ConfigureAwait(false);
                    Array.Clear(secret, 0, secret.Length);
                    return Fail(string.IsNullOrWhiteSpace(fin.Status) ? "PairingRequired" : fin.Status, "Server aborted pairing after delivery; local copy cleanup attempted.", sessionId);
                }

                if (!string.Equals(fin.MessageKind, PilProvisioningMessageKinds.Complete, StringComparison.Ordinal)
                    || !string.Equals(fin.Status, PilProvisioningMessageKinds.StatusPaired, StringComparison.Ordinal)
                    || !IdsMatch(fin, sessionId, adapterId, adapterInstanceId))
                {
                    await BestEffortCleanupAsync(cleanupSecretAsync, adapterId, cancellationToken).ConfigureAwait(false);
                    Array.Clear(secret, 0, secret.Length);
                    return Fail("PairingNotCompleted", "Unexpected final provisioning frame.", sessionId);
                }

                // Only now is the secret made active in the AddIn session (still NOT Ready until D.1.6 handshake succeeds).
                await activateSecretAsync((byte[])secret.Clone()).ConfigureAwait(false);
                Array.Clear(secret, 0, secret.Length);

                return new ProvisioningClientResult
                {
                    Success = true,
                    SessionId = sessionId,
                    ErrorCode = null,
                    Message = "Provisioning completed locally; E2E handshake over D.1.6 is still required for Ready."
                };
            }
            catch (OperationCanceledException)
            {
                return Fail("OperationTimeout", "Provisioning exchange timed out or was cancelled.", sessionId);
            }
            catch (Exception ex)
            {
                // Only type names — never exception messages that could conceivably echo a token/secret.
                return Fail("StorageUnavailable", "Provisioning exchange failed (" + ex.GetType().Name + ").", sessionId);
            }
        }

        private static bool IdsMatch(PilProvisioningEnvelope env, string sessionId, string adapterId, string adapterInstanceId)
        {
            return string.Equals(env.SessionId, sessionId, StringComparison.Ordinal)
                && string.Equals(env.AdapterId, adapterId, StringComparison.Ordinal)
                && string.Equals(env.AdapterInstanceId, adapterInstanceId, StringComparison.Ordinal);
        }

        private static async Task BestEffortCleanupAsync(Func<string, CancellationToken, Task<bool>> cleanup, string adapterId, CancellationToken ct)
        {
            try { await cleanup(adapterId, ct).ConfigureAwait(false); } catch { }
        }

        private static ProvisioningClientResult Fail(string code, string message, string sessionId)
        {
            return new ProvisioningClientResult
            {
                Success = false,
                ErrorCode = code,
                Message = message,
                SessionId = sessionId
            };
        }
    }
}
