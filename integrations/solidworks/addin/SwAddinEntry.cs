using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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

        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            AddInRuntimeController.EnsureAssemblyResolveRegistered();
            return ConnectCore(ThisSW, Cookie);
        }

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

            _controller = new AddInRuntimeController();
            // P-4.1: production AddIn reads its OWN separate CM record via secret resolver (read-only before Pairing;
            // secrets are written only inside the approved provisioning flow after explicit user consent).
            // Candidate mode runs in bounded background loop ONLY while AddIn has no secret.
            _controller.UseSecretStore(new AddInCredentialSecretStore());
            var source = new SwCadStatusSource(ThisSW);
            bool started = _controller.StartOnCurrentStaThread(source);
            if (started) _controller.StartCandidateMode();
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
