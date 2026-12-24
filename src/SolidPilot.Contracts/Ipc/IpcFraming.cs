using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.Contracts.Ipc
{
    /// <summary>
    /// Length-prefix framing over a byte stream:
    /// [4 bytes little-endian unsigned length][UTF-8 JSON payload].
    /// Handles partial reads/writes and validates length before allocating the body buffer.
    /// </summary>
    public static class IpcFraming
    {
        public const int HeaderSize = 4;

        public static async Task WriteFrameAsync(Stream stream, byte[] payload, CancellationToken cancellationToken)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            if (payload == null || payload.Length == 0)
            {
                throw new ArgumentException("Frame payload must be non-empty.", nameof(payload));
            }

            if (payload.Length > IpcDefaults.MaxMessageBytes)
            {
                throw new IpcProtocolException(
                    IpcErrorCodes.FrameTooLarge,
                    "Frame length " + payload.Length + " exceeds maximum " + IpcDefaults.MaxMessageBytes + ".");
            }

            int length = payload.Length;
            byte[] frame = new byte[HeaderSize + payload.Length];
            frame[0] = (byte)(length & 0xFF);
            frame[1] = (byte)((length >> 8) & 0xFF);
            frame[2] = (byte)((length >> 16) & 0xFF);
            frame[3] = (byte)((length >> 24) & 0xFF);
            Buffer.BlockCopy(payload, 0, frame, HeaderSize, payload.Length);

            await stream.WriteAsync(frame, 0, frame.Length, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads one complete frame. Returns null only on clean EOF before the first header byte.
        /// Throws IOException on truncated frame, IpcProtocolException on invalid/oversized length.
        /// </summary>
        public static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            byte[] header = new byte[HeaderSize];
            int headerBytesRead = await ReadExactOrEofAsync(stream, header, 0, HeaderSize, cancellationToken).ConfigureAwait(false);
            if (headerBytesRead == 0)
            {
                return null;
            }

            if (headerBytesRead < HeaderSize)
            {
                throw new IOException("Connection closed in the middle of a frame header.");
            }

            long length = (long)header[0]
                | ((long)header[1] << 8)
                | ((long)header[2] << 16)
                | ((long)header[3] << 24);

            if (length <= 0)
            {
                throw new IpcProtocolException(IpcErrorCodes.InvalidFrameLength, "Frame length must be positive, got " + length + ".");
            }

            if (length > IpcDefaults.MaxMessageBytes)
            {
                throw new IpcProtocolException(
                    IpcErrorCodes.FrameTooLarge,
                    "Frame length " + length + " exceeds maximum " + IpcDefaults.MaxMessageBytes + ".");
            }

            byte[] body = new byte[(int)length];
            int bodyBytesRead = await ReadExactOrEofAsync(stream, body, 0, body.Length, cancellationToken).ConfigureAwait(false);
            if (bodyBytesRead < body.Length)
            {
                throw new IOException("Connection closed before full frame body was received (" + bodyBytesRead + "/" + body.Length + ").");
            }

            return body;
        }

        private static async Task<int> ReadExactOrEofAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            int totalRead = 0;
            while (totalRead < count)
            {
                int read = await stream.ReadAsync(buffer, offset + totalRead, count - totalRead, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return totalRead;
                }

                totalRead += read;
            }

            return totalRead;
        }
    }
}
