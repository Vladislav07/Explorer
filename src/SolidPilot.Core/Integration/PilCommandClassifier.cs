using System;
using System.Collections.Generic;

namespace SolidPilot.Core.Integration
{
    /// <summary>
    /// Closed Host/Core command classifier over canonical command names (C.7).
    /// Conservative: anything not explicitly registered in the classifier table is Unknown (never Read-only).
    /// Never accepts an external isMutating flag or caller-supplied classification.
    /// </summary>
    public sealed class PilCommandClassifier
    {
        public const string DiagnosticPingCommand = "Diagnostic.Ping";
        public const string DiagnosticGetCadStatusCommand = "Diagnostic.GetCadStatus";

        private readonly Dictionary<string, string> _classificationsByCommand;

        /// <summary>
        /// Creates the production closed allowlist of G-2: only Diagnostic.Ping and Diagnostic.GetCadStatus (Read-only).
        /// No Mutating command is present in this production allowlist.
        /// </summary>
        public PilCommandClassifier()
            : this(CreateProductionAllowlist())
        {
        }

        /// <summary>
        /// Creates a classifier from an explicit command table (a copy is taken; later changes to the input do not affect it).
        /// Intended for controlled composition and for tests that need an empty table or a Mutating test entry.
        /// Keys must be non-empty exact strings; values must be Read-only, Mutating or Unknown.
        /// </summary>
        public PilCommandClassifier(IDictionary<string, string> commandTable)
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
