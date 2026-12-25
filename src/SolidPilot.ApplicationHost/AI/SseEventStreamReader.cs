using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.ApplicationHost.AI
{
    /// <summary>
    /// Incremental SSE reader over a byte stream. Splits raw bytes on '\n' so UTF-8 multi-byte characters
    /// split across TCP/network reads are never corrupted. Assembles complete SSE events separated by blank lines.
    /// </summary>
    internal sealed class SseEventStreamReader
    {
        private const int InitialBufferSize = 8192;
        private const int MaxLineBytes = 4 * 1024 * 1024;

        private readonly Stream _stream;
        private byte[] _buffer = new byte[InitialBufferSize];
        private int _start;
        private int _end;

        public SseEventStreamReader(Stream stream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        /// <summary>
        /// Reads the next complete SSE event payload (data: lines joined by '\n').
        /// Returns null only on clean EOF with no unflushed partial event data.
        /// Throws EndOfStreamException if EOF arrives with an unterminated line or incomplete event block.
        /// </summary>
        public async Task<string> ReadEventAsync(CancellationToken cancellationToken)
        {
            var dataBuilder = new StringBuilder();
            bool hasDataField = false;

            while (true)
            {
                string line = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line == null)
                {
                    if (hasDataField)
                    {
                        throw new EndOfStreamException("SSE event block was not terminated by blank line before EOF.");
                    }

                    return null;
                }

                if (line.Length == 0)
                {
                    if (hasDataField)
                    {
                        return dataBuilder.ToString();
                    }

                    dataBuilder.Clear();
                    continue;
                }

                // SSE comments (keep-alive heartbeats) start with ':'
                if (line[0] == ':')
                {
                    continue;
                }

                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    string value = line.Substring(5);
                    if (value.StartsWith(" ", StringComparison.Ordinal))
                    {
                        value = value.Substring(1);
                    }

                    if (hasDataField)
                    {
                        dataBuilder.Append('\n');
                    }

                    dataBuilder.Append(value);
                    hasDataField = true;
                }
                // Other SSE fields (event:, id:, retry:) are not used by Chat Completions and are ignored.
            }
        }

        private async Task<string> ReadLineAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                for (int i = _start; i < _end; i++)
                {
                    if (_buffer[i] == (byte)'\n')
                    {
                        int length = i - _start;
                        if (length > 0 && _buffer[_start + length - 1] == (byte)'\r')
                        {
                            length--;
                        }

                        string line = Encoding.UTF8.GetString(_buffer, _start, length);
                        _start = i + 1;
                        if (_start == _end)
                        {
                            _start = 0;
                            _end = 0;
                        }

                        return line;
                    }
                }

                // No newline in remaining bytes: compact leftover bytes to beginning of buffer.
                if (_start > 0)
                {
                    int remaining = _end - _start;
                    if (remaining > 0)
                    {
                        Buffer.BlockCopy(_buffer, _start, _buffer, 0, remaining);
                    }

                    _start = 0;
                    _end = remaining;
                }

                if (_end == _buffer.Length)
                {
                    if (_end >= MaxLineBytes)
                    {
                        throw new InvalidDataException("SSE line exceeds maximum allowed length.");
                    }

                    Array.Resize(ref _buffer, _buffer.Length * 2);
                }

                int read = await _stream.ReadAsync(_buffer, _end, _buffer.Length - _end, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    if (_end > _start)
                    {
                        // Leftover bytes with no terminating newline => truncated network frame.
                        throw new EndOfStreamException("SSE stream ended with an unterminated line.");
                    }

                    return null;
                }

                _end += read;
            }
        }
    }
}
