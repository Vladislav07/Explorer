using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil.Provisioning;
using SolidPilot.Contracts.Security;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// AddIn-side client of the separate local Windows Named Pipe provisioning protocol (P-1).
    /// Connects directly to Host's local provisioning pipe — NEVER to Bridge, T1 or T2, and NEVER via PilAuthResponse.
    /// On completion (after Host confirms Persist Active + PairingGrant consumed) stores secret in AddIn store and
    /// updates session secret; AddIn reaches Ready ONLY afterwards via existing D.1.6 E2E handshake over T1/T2.
    /// </summary>
    public sealed class AddInProvisioningClient
    {
        private readonly string _provisioningPipeName;
        private readonly AddInSessionState _session;
        private readonly ISecretStore32 _secretStore;
        private readonly TimeSpan _timeout;

        public AddInProvisioningClient(string provisioningPipeName, AddInSessionState session, ISecretStore32 secretStore, TimeSpan? timeout = null)
        {
            PilProvisioningPipeNames.ValidatePipeNameForProvisioning(provisioningPipeName);
            _provisioningPipeName = provisioningPipeName;
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
            _timeout = timeout.HasValue && timeout.Value > TimeSpan.Zero ? timeout.Value : TimeSpan.FromSeconds(30);
        }

        public async Task<ProvisioningClientResult> ProvisionAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            string sessionId = Guid.NewGuid().ToString("D");
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                linkedCts.CancelAfter(_timeout);
                NamedPipeClientStream client = null;
                try
                {
                    client = new NamedPipeClientStream(".", _provisioningPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await client.ConnectAsync(linkedCts.Token).ConfigureAwait(false);

                    return await RunOverConnectedStreamAsync(
                        client, _session.AdapterId, _session.AdapterInstanceId, sessionId, _session, _secretStore, linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return new ProvisioningClientResult { Success = false, ErrorCode = "OperationTimeout", Message = "Provisioning pipe connect/exchange timed out.", SessionId = sessionId };
                }
                catch (Exception ex)
                {
                    return new ProvisioningClientResult { Success = false, ErrorCode = "StorageUnavailable", Message = "Provisioning failed (" + ex.GetType().Name + ").", SessionId = sessionId };
                }
                finally
                {
                    if (client != null) { try { client.Dispose(); } catch { } }
                }
            }
        }

        /// <summary>
        /// Shared execution of provisioning on an already open local stream (used by ProvisionAsync and by the
        /// approved candidate connection — single provisioning client implementation, no duplicated secret logic).
        /// </summary>
        public static Task<ProvisioningClientResult> RunOverConnectedStreamAsync(
            Stream stream,
            string adapterId,
            string adapterInstanceId,
            string sessionId,
            AddInSessionState session,
            ISecretStore32 secretStore,
            CancellationToken cancellationToken)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (secretStore == null) throw new ArgumentNullException(nameof(secretStore));

            return ProvisioningClientCore.RunOverStreamAsync(
                stream,
                adapterId,
                adapterInstanceId,
                sessionId,
                (id, secret, ct) => SecretStoreSync.SaveAndVerifyAsync(secretStore, id, secret, ct),
                async (id, ct) =>
                {
                    try { return await secretStore.DeleteSecretAsync(id, ct).ConfigureAwait(false); }
                    catch { return false; }
                },
                secret =>
                {
                    session.SetProvisionedSecret(secret);
                    return Task.CompletedTask;
                },
                cancellationToken);
        }
    }
}
