using System;
using System.Collections.Generic;

namespace SolidPilot.Core.Integration
{
    /// <summary>
    /// Closed Host/Core classifier of CAD-Adapter commands over canonical command names (C.7).
    /// Classifies only CAD-Adapter commands; Host/IPC transport diagnostics do not belong to this allowlist.
    /// Conservative: anything not in the table is Unknown (never Read-only).
    /// The production table is fixed (only Diagnostic.Ping and Diagnostic.GetCadStatus) and cannot be
    /// extended through public constructors or public registration APIs. This class is sealed and non-virtual.
    /// </summary>
    public sealed class PilCommandClassifier
    {
        public const string DiagnosticPingCommand = "Diagnostic.Ping";
        public const string DiagnosticGetCadStatusCommand = "Diagnostic.GetCadStatus";

        private readonly Dictionary<string, string> _classificationsByCommand;

        /// <summary>
        /// Public constructor: always creates the fixed production allowlist of G-2
        /// (Diagnostic.Ping and Diagnostic.GetCadStatus as Read-only). No custom table accepted publicly.
        /// </summary>
        public PilCommandClassifier()
            : this(CreateProductionAllowlist())
        {
        }

        /// <summary>
        /// Private table constructor (defensive copy and validation). Never exposed as public API,
        /// so callers cannot inject custom Read-only commands into a production instance.
        /// </summary>
        private PilCommandClassifier(IDictionary<string, string> commandTable)
        {
            if (commandTable == null)
            {
                throw new ArgumentNullException(nameof(commandTable));
            }

            _classificationsByCommand = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> entry in commandTable)
            {
                if (string.IsNullOrWhiteSpace(entry.Key))
                {
                    throw new ArgumentException("Command key in classifier table must not be null, empty or whitespace.", nameof(commandTable));
                }

                if (!PilCommandClassifications.IsKnown(entry.Value))
                {
                    throw new ArgumentException("Unknown classification value for command " + entry.Key + ": " + (entry.Value ?? "<null>"), nameof(commandTable));
                }

                _classificationsByCommand.Add(entry.Key, entry.Value);
            }
        }

        /// <summary>
        /// Controlled internal-only factory for test scenarios (empty table or test Mutating command).
        /// Not public API: production callers have no access to it.
        /// </summary>
        internal static PilCommandClassifier CreateTestInstance(IDictionary<string, string> commandTable)
        {
            return new PilCommandClassifier(commandTable);
        }

        /// <summary>
        /// Classifies by exact ordinal (case-sensitive, untrimmed) match against the closed table.
        /// Returns Unknown for null, empty, whitespace-only, differently cased or trailing-space names.
        /// </summary>
        public string Classify(string commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName))
            {
                return PilCommandClassifications.Unknown;
            }

            string classification;
            if (_classificationsByCommand.TryGetValue(commandName, out classification))
            {
                return classification;
            }

            return PilCommandClassifications.Unknown;
        }

        private static IDictionary<string, string> CreateProductionAllowlist()
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { DiagnosticPingCommand, PilCommandClassifications.ReadOnly },
                { DiagnosticGetCadStatusCommand, PilCommandClassifications.ReadOnly }
            };
            return map;
        }
    }
}
