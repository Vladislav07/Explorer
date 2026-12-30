using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using SolidPilot.Contracts.Security;
using SolidWorks.Interop.swpublished;

[assembly: System.Runtime.InteropServices.ComVisible(false)]

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Minimal COM AddIn entry point for SOLIDWORKS (ISwAddin from SolidWorks.Interop.swpublished).
    /// No business logic here: delegates to AddInRuntimeController through NoInlining methods after registering
    /// AssemblyResolve for SolidPilot.Contracts.dll (F.3 / F.6.5).
    /// Contains NO [ComRegisterFunction]/[ComUnregisterFunction] — no code that could write registry keys is included on G-6.
    /// CLSID is the concrete value explicitly approved by the user (read-only uniqueness verified before implementation).
    /// </summary>
    [ComVisible(true)]
    [Guid("C44D1D03-1DD1-4D2B-9C12-495F3E768E68")]
    [ProgId("SolidPilot.SolidWorks.AddIn")]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class SwAddinEntry : ISwAddin
    {
        private AddInRuntimeController _controller;
        private string _lastIdentityBootstrapErrorCode;

        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            AddInRuntimeController.EnsureAssemblyResolveRegistered();
            return ConnectCore(ThisSW, Cookie);
        }

        public string LastIdentityBootstrapErrorCode { get { return _lastIdentityBootstrapErrorCode; } }

        public bool DisconnectFromSW()
        {
            AddInRuntimeController.EnsureAssemblyResolveRegistered();
            return DisconnectCore();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool ConnectCore(object ThisSW, int cookie)
        {
            if (ThisSW == null) return false;
            if (_controller != null)
            {
                try { _controller.Stop(); } catch { }
            }

            // P-4.1.1 Fix A/B: persistent AdapterId bootstrap BEFORE controller/session creation (CM-only, no pipe/SQLite/registry).
            // Shared WindowsCredentialBackend instance, but three DISTINCT CM records: identity (fixed), AddIn secret, (Host secret on Host).
            // On any Unavailable/Invalid identity or Unavailable/Invalid secret read: Fail-Closed -> ConnectCore returns false,
            // no candidate mode and no Pairing; corrupted identity is NEVER auto-replaced.
            var backend = new WindowsCredentialBackend();
            var identityStore = new AddInCredentialIdentityStore(backend);
            var secretStore = new AddInCredentialSecretStore(backend);
            AddInBootstrapResult bootstrap;
            try { bootstrap = AddInIdentityBootstrap.ResolveSync(identityStore, secretStore, CancellationToken.None); }
            catch { bootstrap = null; }

            if (bootstrap == null || !bootstrap.Success || string.IsNullOrEmpty(bootstrap.AdapterId))
            {
                _lastIdentityBootstrapErrorCode = bootstrap != null ? bootstrap.ErrorCode : "AdapterIdentityBootstrapFailed";
                return false;
            }
            _lastIdentityBootstrapErrorCode = null;

            _controller = new AddInRuntimeController(null, bootstrap.AdapterId, null);
            _controller.UseSecretStore(secretStore);
            var source = new SwCadStatusSource(ThisSW);
            bool started = _controller.StartOnCurrentStaThread(source);
            // Candidate mode runs ONLY when identity is confirmed and AdapterSecret is proven NotFound.
            // When secret is Found (after restart), existing secret is read by session secret resolver on D.1.6 handshake.
            if (started && bootstrap.CanStartCandidateMode) _controller.StartCandidateMode();
            return started;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool DisconnectCore()
        {
            AddInRuntimeController c = _controller;
            _controller = null;
            if (c != null)
            {
                try { c.Stop(); } catch { }
            }
            return true;
        }
    }
}
