using System;
using System.Collections.Generic;
using System.Text;
using TFWR.Cli.GameRunTime.Core.Dto;

namespace TFWR.Cli.GameRunTime.Core.Jobs
{
    public static class JobStates
    {
        public const string Queued = "queued";
        public const string Running = "running";
        public const string Paused = "paused";
        public const string Completed = "completed";
        public const string Failed = "failed";
        public const string Stopped = "stopped";

        public static bool IsTerminal(string state)
        {
            return string.Equals(state, Completed, StringComparison.Ordinal) ||
                   string.Equals(state, Failed, StringComparison.Ordinal) ||
                   string.Equals(state, Stopped, StringComparison.Ordinal);
        }

        public static bool IsValid(string state)
        {
            return string.Equals(state, Queued, StringComparison.Ordinal) ||
                   string.Equals(state, Running, StringComparison.Ordinal) ||
                   string.Equals(state, Paused, StringComparison.Ordinal) ||
                   string.Equals(state, Completed, StringComparison.Ordinal) ||
                   string.Equals(state, Failed, StringComparison.Ordinal) ||
                   string.Equals(state, Stopped, StringComparison.Ordinal);
        }
    }

    public static class OutputLevels
    {
        public const string Print = "print";
        public const string Warning = "warning";
        public const string Error = "error";
    }

    public sealed class OutputSlice
    {
        public OutputSlice(IList<OutputLine> lines, long nextCursor, bool done, bool truncated)
        {
            Lines = lines;
            NextCursor = nextCursor;
            Done = done;
            Truncated = truncated;
        }

        public IList<OutputLine> Lines { get; private set; }

        public long NextCursor { get; private set; }

        public bool Done { get; private set; }

        public bool Truncated { get; private set; }
    }

    /// <summary>
    /// Thread-safe per-job output ring. Lines are appended from the game thread
    /// (the Logger.OnOutputChanged event) while HTTP threads read slices. The
    /// ring keeps at most 2000 lines / 2 MB, truncates each single line to 1000
    /// characters, assigns monotonic sequence numbers starting at 1, and drops
    /// the oldest lines when full (setting the truncation flag).
    /// </summary>
    public sealed class OutputRingBuffer
    {
        public const int MaxLines = 2000;
        public const int MaxBytes = 2 * 1024 * 1024;
        public const int MaxLineChars = 1000;
        public const int DefaultReadLimit = 200;

        private readonly object _sync = new object();
        private readonly LinkedList<OutputLine> _lines = new LinkedList<OutputLine>();

        private long _bytes;
        private long _lastSeq;
        private bool _truncated;

        public long LastSeq
        {
            get
            {
                lock (_sync)
                {
                    return _lastSeq;
                }
            }
        }

        public int Count
        {
            get
            {
                lock (_sync)
                {
                    return _lines.Count;
                }
            }
        }

        public long ByteCount
        {
            get
            {
                lock (_sync)
                {
                    return _bytes;
                }
            }
        }

        public bool Truncated
        {
            get
            {
                lock (_sync)
                {
                    return _truncated;
                }
            }
        }

        public OutputLine Append(DateTimeOffset timestamp, string level, string text)
        {
            string storedText;
            var lineTruncated = false;
            if (string.IsNullOrEmpty(text))
            {
                storedText = string.Empty;
            }
            else if (text.Length > MaxLineChars)
            {
                storedText = text.Substring(0, MaxLineChars);
                lineTruncated = true;
            }
            else
            {
                storedText = text;
            }

            var bytes = Encoding.UTF8.GetByteCount(storedText) + 1;

            lock (_sync)
            {
                var line = new OutputLine
                {
                    Seq = ++_lastSeq,
                    Ts = timestamp,
                    Level = string.IsNullOrEmpty(level) ? OutputLevels.Print : level,
                    Text = storedText,
                    Truncated = lineTruncated
                };

                _lines.AddLast(line);
                _bytes += bytes;

                while (_lines.Count > 0 && (_lines.Count > MaxLines || _bytes > MaxBytes))
                {
                    var removed = _lines.First.Value;
                    _lines.RemoveFirst();
                    _bytes -= Encoding.UTF8.GetByteCount(removed.Text) + 1;
                    _truncated = true;
                }

                return line;
            }
        }

        public OutputSlice Read(long since, int limit, bool done)
        {
            if (since < 0)
            {
                since = 0;
            }

            if (limit <= 0)
            {
                limit = DefaultReadLimit;
            }
            else if (limit > MaxLines)
            {
                limit = MaxLines;
            }

            lock (_sync)
            {
                var result = new List<OutputLine>();
                var nextCursor = since;
                foreach (var line in _lines)
                {
                    if (line.Seq <= since)
                    {
                        continue;
                    }

                    result.Add(Clone(line));
                    nextCursor = line.Seq;
                    if (result.Count >= limit)
                    {
                        break;
                    }
                }

                return new OutputSlice(result, nextCursor, done, _truncated);
            }
        }

        private static OutputLine Clone(OutputLine line)
        {
            return new OutputLine
            {
                Seq = line.Seq,
                Ts = line.Ts,
                Level = line.Level,
                Text = line.Text,
                Truncated = line.Truncated
            };
        }
    }
}
