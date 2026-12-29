using System;
using System.Threading;
using SolidWorks.Interop.sldworks;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Real read-only SW2019 status source over ISldWorks (embedded Interop 27.5.1.4, no swconst reference).
    /// On G-6 verified by compilation and signature inspection ONLY — never executed against live COM/SOLIDWORKS.
    /// All methods must be invoked on the AddIn STA dispatcher thread.
    /// </summary>
    public sealed class SwCadStatusSource : ICadStatusSource
    {
        private const int SwDocNone = 0;     // swDocNONE local const (no swconst reference per F.3)
        private const int SwDocPart = 1;     // swDocPART
        private const int SwDocAssembly = 2; // swDocASSEMBLY
        private const int SwDocDrawing = 3;  // swDocDRAWING

        private readonly ISldWorks _sw;

        public SwCadStatusSource(object swComObject)
        {
            // Pure reference cast — does not invoke any COM method.
            _sw = swComObject as ISldWorks;
            if (_sw == null)
                throw new ArgumentException("swComObject must implement SolidWorks.Interop.sldworks.ISldWorks.", nameof(swComObject));
        }

        public CadStatusSnapshot GetStatusSnapshot(CancellationToken cancellationToken, bool includeActiveDocument)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string revision = _sw.RevisionNumber();
            int processId = _sw.GetProcessID();
            bool startupCompleted = _sw.StartupProcessCompleted;
            bool commandInProgress = _sw.CommandInProgress;

            string docTitle = null;
            string docKind = null;
            bool? saveFlag = null;
            if (includeActiveDocument)
            {
                ModelDoc2 doc = _sw.IActiveDoc2;
                if (doc == null)
                {
                    docKind = "none";
                }
                else
                {
                    string title = doc.GetTitle();
                    int docType = doc.GetType();
                    bool flag = doc.GetSaveFlag();
                    docTitle = title;
                    docKind = MapDocumentKind(docType);
                    saveFlag = flag;
                }
            }

            return new CadStatusSnapshot
            {
                SwRevision = revision,
                SwProcessId = processId,
                StartupCompleted = startupCompleted,
                CommandInProgress = commandInProgress,
                ActiveDocumentTitle = docTitle,
                ActiveDocumentKind = docKind,
                ActiveDocumentSaveFlag = saveFlag
            };
        }

        public bool VerifyStateForNewSession(out string failureReason)
        {
            failureReason = null;
            try
            {
                // Read-only check that COM host object responds with a revision string.
                string rev = _sw.RevisionNumber();
                if (string.IsNullOrWhiteSpace(rev))
                {
                    failureReason = "Source returned empty revision.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                failureReason = "Source state check failed: " + ex.GetType().Name;
                return false;
            }
        }

        private static string MapDocumentKind(int docType)
        {
            switch (docType)
            {
                case SwDocNone: return "none";
                case SwDocPart: return "Part";
                case SwDocAssembly: return "Assembly";
                case SwDocDrawing: return "Drawing";
                default: return "Unknown";
            }
        }
    }
}
