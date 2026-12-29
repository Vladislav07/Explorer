using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;

namespace SolidPilot.Pil.Bridge
{
    /// <summary>
    /// One physical Named Pipe client connection of Bridge (client on both T1 to Host and T2 to AddIn pipe server).
    /// Writes exact frame byte arrays under a per-pipe write gate with bounded write timeout.
    /// Never queues frames for later, never retries a failed write and never touches Payload contents.
    /// </summary>
    public sealed class PipeLink : IDisposable
    {
        private readonly string _pipeName;
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        private Stream _stream;
        private int _closed;

        public string PipeName => _pipeName;
        public bool IsOpen => Volatile.Read(ref _closed) == 0 && _stream != null;

        public PipeLink(string pipeName)
        {
            if (string.IsNullOrWhiteSpace(pipeName))
                throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
            _pipeName = pipeName;
        }

        /// <summary>
        /// Bounded retry ONLY for establishing the physical pipe channel (never for messages/operations).
        /// </summary>
        public async Task ConnectWithRetryAsync(TimeSpan totalTimeout, CancellationToken cancellationToken)
        {
            DateTime deadline = DateTime.UtcNow + totalTimeout;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    throw new TimeoutException("Named Pipe connect timed out for configured endpoint.");

                var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    TimeSpan attemptTimeout = remaining < TimeSpan.FromMilliseconds(600) ? remaining : TimeSpan.FromMilliseconds(600);
                    using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        attemptCts.CancelAfter(attemptTimeout);
                        await client.ConnectAsync(attemptCts.Token).ConfigureAwait(false);
                    }
                    _stream = client;
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is TimeoutException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
                {
                    try { client.Dispose(); } catch { }
                    TimeSpan pause = TimeSpan.FromMilliseconds(120);
                    if (pause > remaining) pause = remaining;
                    await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public async Task<byte[]> ReadFrameAsync(CancellationToken cancellationToken)
        {
            Stream s = _stream;
            if (s == null) return null;
            return await IpcFraming.ReadFrameAsync(s, cancellationToken).ConfigureAwait(false);
        }

        public async Task WriteFrameAsync(byte[] frameBytes, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (frameBytes == null || frameBytes.Length == 0)
                throw new ArgumentException("Frame bytes must be non-empty.", nameof(frameBytes));

            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Stream s = _stream;
                if (s == null) throw new ObjectDisposedException(nameof(PipeLink));
                using (var writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    writeCts.CancelAfter(timeout);
                    // Writes the original frame byte array verbatim — no decode/re-encode of forwarded frames here.
                    await IpcFraming.WriteFrameAsync(s, frameBytes, writeCts.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                _writeGate.Release();
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { if (_stream != null) _stream.Dispose(); } catch { }
        }

        public void Dispose()
        {
            Close();
            try { _writeGate.Dispose(); } catch { }
        }
    }
}
