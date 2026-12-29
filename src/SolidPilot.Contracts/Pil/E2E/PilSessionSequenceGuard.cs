using System;

namespace SolidPilot.Contracts.Pil.E2E
{
    /// <summary>
    /// Strict monotonic 64-bit sequence counter guard for the session strict-sequence model.
    /// Inbound peer sequence and local outbound sequence are tracked separately for each direction.
    /// A repeated or smaller inbound sequence is rejected atomically (never applied).
    /// Lives in SolidPilot.Contracts so Host and AddIn share the exact same anti-replay state machine.
    /// </summary>
    public sealed class PilSessionSequenceGuard
    {
        // Strict boundary: the last sequence value allowed as an ordinary working frame is (long.MaxValue - 1).
        // Boundary value long.MaxValue is NEVER dispatched (inbound) and NEVER emitted (outbound): it means exhaustion -> session refusal.
        public const long MaxNormalSequence = long.MaxValue - 1;

        private readonly object _gate = new object();
        private long _lastInboundSequence; // starts at 0; first valid sequence is 1
        private long _nextOutboundSequence; // incremented to produce next outbound sequence starting at 1
        private bool _inboundExhausted;
        private bool _outboundExhausted;

        public string Direction { get; }

        public PilSessionSequenceGuard(string direction)
        {
            Direction = direction ?? throw new ArgumentNullException(nameof(direction));
        }

        public long LastInboundSequence
        {
            get { lock (_gate) return _lastInboundSequence; }
        }

        public long LastOutboundSequence
        {
            get { lock (_gate) return _nextOutboundSequence; }
        }

        public bool IsInboundExhausted
        {
            get { lock (_gate) return _inboundExhausted; }
        }

        public bool IsOutboundExhausted
        {
            get { lock (_gate) return _outboundExhausted; }
        }

        /// <summary>
        /// Atomic check-and-update AFTER MAC verification. Repeated or smaller sequences are rejected without mutation.
        /// Boundary sequence long.MaxValue is REFUSED as an ordinary working frame: marks _inboundExhausted and returns false
        /// WITHOUT processing it as a normal value (caller must refuse/close the session without dispatch).
        /// </summary>
        public bool TryAcceptInbound(long sequence)
        {
            lock (_gate)
            {
                if (_inboundExhausted)
                    return false;

                if (sequence == long.MaxValue)
                {
                    _inboundExhausted = true;
                    return false; // boundary frame not accepted for ordinary dispatch
                }

                if (sequence <= 0 || sequence > MaxNormalSequence || sequence <= _lastInboundSequence)
                    return false;

                _lastInboundSequence = sequence;
                return true;
            }
        }

        public bool TryNextOutbound(out long sequence)
        {
            lock (_gate)
            {
                // Symmetric rule with inbound: never emit boundary long.MaxValue or overflow. Refuse before boundary.
                if (_outboundExhausted || _nextOutboundSequence >= MaxNormalSequence)
                {
                    _outboundExhausted = true;
                    sequence = 0;
                    return false;
                }

                _nextOutboundSequence++;
                sequence = _nextOutboundSequence; // max emitted is MaxNormalSequence (long.MaxValue - 1)
                return true;
            }
        }

        public long NextOutbound()
        {
            long s;
            if (!TryNextOutbound(out s))
                throw new PilIntegrationException(PilIntegrationErrorCodes.SequenceExhausted, "Outbound sequence counter exhausted.");
            return s;
        }
    }
}
