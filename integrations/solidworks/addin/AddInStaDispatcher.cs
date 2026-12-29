using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// STA dispatcher rooted on the exact thread that created it (ConnectToSW / test main STA thread).
    /// Work is posted via hidden WinForms Control.BeginInvoke so execution happens inside that STA's
    /// Windows Forms message loop. Never uses blocking Control.Invoke from callers on STA and never blocks
    /// the STA thread waiting on a Task.
    /// </summary>
    public sealed class AddInStaDispatcher : IDisposable
    {
        private readonly int _staThreadId;
        private readonly Control _control;
        private int _disposed;

        public AddInStaDispatcher()
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                throw new InvalidOperationException("AddInStaDispatcher must be created on an STA thread.");

            _staThreadId = Thread.CurrentThread.ManagedThreadId;
            _control = new Control();
            // Force window handle creation immediately on this STA thread.
            IntPtr handle = _control.Handle;
            if (handle == IntPtr.Zero)
                throw new InvalidOperationException("Failed to create hidden STA dispatcher Control handle.");
        }

        public int StaManagedThreadId => _staThreadId;
        public bool IsOnStaThread => Thread.CurrentThread.ManagedThreadId == _staThreadId;

        /// <summary>
        /// Non-blocking post to the STA message loop. The returned Task is awaited by background callers,
        /// never synchronously on the STA thread itself.
        /// </summary>
        public Task<T> InvokeAsync<T>(Func<T> work, CancellationToken cancellationToken)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

            if (Volatile.Read(ref _disposed) == 1)
            {
                tcs.TrySetException(new ObjectDisposedException(nameof(AddInStaDispatcher)));
                return tcs.Task;
            }

            Action queued = delegate
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetCanceled();
                    return;
                }
                try
                {
                    T result = work();
                    tcs.TrySetResult(result);
                }
                catch (OperationCanceledException)
                {
                    tcs.TrySetCanceled();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            };

            try
            {
                _control.BeginInvoke(queued);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }

            return tcs.Task;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            // Non-blocking disposal post: never blocks the caller or waits on a stopped message loop.
            try
            {
                if (_control != null && !_control.IsDisposed)
                {
                    try
                    {
                        _control.BeginInvoke((Action)delegate
                        {
                            try { if (!_control.IsDisposed) _control.Dispose(); } catch { }
                        });
                        return;
                    }
                    catch { }
                    try { _control.Dispose(); } catch { }
                }
            }
            catch { }
        }
    }
}
