using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TFWR.Cli.GameRunTime.Core.Jobs
{
    /// <summary>
    /// Fallback reader for Logger's output.txt. Reads only complete lines by
    /// byte offset so a partially written line is left for the next poll; a
    /// truncated/recreated file resets the offset.
    /// </summary>
    public sealed class OutputFileTailer
    {
        private readonly object _sync = new object();
        private long _offset;

        public long Offset
        {
            get
            {
                lock (_sync)
                {
                    return _offset;
                }
            }
        }

        public void Reset()
        {
            lock (_sync)
            {
                _offset = 0;
            }
        }

        public IList<string> ReadNewLines(string path)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(path))
            {
                return lines;
            }

            lock (_sync)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        _offset = 0;
                        return lines;
                    }

                    using (var stream = new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (stream.Length < _offset)
                        {
                            _offset = 0;
                        }

                        if (stream.Length == _offset)
                        {
                            return lines;
                        }

                        stream.Seek(_offset, SeekOrigin.Begin);
                        var buffer = new byte[8192];
                        var pending = new List<byte>();
                        var consumed = 0;

                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            for (var i = 0; i < read; i++)
                            {
                                var value = buffer[i];
                                consumed++;
                                if (value == (byte)'\n')
                                {
                                    lines.Add(DecodeLine(pending));
                                    pending.Clear();
                                }
                                else
                                {
                                    pending.Add(value);
                                }
                            }
                        }

                        _offset += consumed - pending.Count;
                    }
                }
                catch (IOException)
                {
                    // The game may be writing; retry on the next tick.
                }
                catch (UnauthorizedAccessException)
                {
                    // Same as above: leave the offset untouched.
                }

                return lines;
            }
        }

        private static string DecodeLine(List<byte> bytes)
        {
            var count = bytes.Count;
            if (count > 0 && bytes[count - 1] == (byte)'\r')
            {
                count--;
            }

            if (count == 0)
            {
                return string.Empty;
            }

            var data = new byte[count];
            bytes.CopyTo(0, data, 0, count);
            return Encoding.UTF8.GetString(data);
        }
    }
}
