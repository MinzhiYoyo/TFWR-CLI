using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TFWR.Cli.GameRunTime.Core.Ports
{
    public sealed class PortInfo
    {
        public int Port { get; set; }

        public int Pid { get; set; }

        public int ApiVersion { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "port", Port },
                { "pid", Pid },
                { "api_version", ApiVersion },
                { "updated_at", UpdatedAt }
            };
        }
    }

    public static class PortFile
    {
        public const string FileName = "port";

        public static string DefaultDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "tfwr");
            }
        }

        public static string DefaultPath
        {
            get { return Path.Combine(DefaultDirectory, FileName); }
        }

        public static void Write(string path, PortInfo info)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("path is required", "path");
            }

            if (info == null)
            {
                throw new ArgumentNullException("info");
            }

            if (info.Port <= 0 || info.Port > 65535)
            {
                throw new ArgumentOutOfRangeException("info", "port must be between 1 and 65535");
            }

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporaryPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                var json = JsonCodec.Serialize(info.ToObject());
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(true);
                }

                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(temporaryPath, path, null);
                    }
                    catch (IOException)
                    {
                        File.Delete(path);
                        File.Move(temporaryPath, path);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Delete(path);
                        File.Move(temporaryPath, path);
                    }
                }
                else
                {
                    File.Move(temporaryPath, path);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    try
                    {
                        File.Delete(temporaryPath);
                    }
                    catch
                    {
                        // Best-effort cleanup of the temporary file.
                    }
                }
            }
        }

        public static PortInfo Read(string path)
        {
            PortInfo info;
            return TryRead(path, out info) ? info : null;
        }

        public static bool TryRead(string path, out PortInfo info)
        {
            info = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return false;
            }

            try
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                var value = JsonCodec.Parse(text) as Dictionary<string, object>;
                if (value == null)
                {
                    return false;
                }

                long port;
                long pid;
                long apiVersion;
                if (!TryGetInteger(value, "port", out port) ||
                    !TryGetInteger(value, "pid", out pid) ||
                    !TryGetInteger(value, "api_version", out apiVersion))
                {
                    return false;
                }

                var updatedText = value.ContainsKey("updated_at") ? value["updated_at"] as string : null;
                DateTimeOffset updatedAt;
                if (updatedText == null ||
                    !DateTimeOffset.TryParse(
                        updatedText,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out updatedAt))
                {
                    return false;
                }

                if (port <= 0 || port > 65535 || pid <= 0 || apiVersion < 0)
                {
                    return false;
                }

                info = new PortInfo
                {
                    Port = (int)port,
                    Pid = (int)pid,
                    ApiVersion = (int)apiVersion,
                    UpdatedAt = updatedAt
                };
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (JsonCodecException)
            {
                return false;
            }
        }

        public static bool DeleteIfOwned(string path, int pid)
        {
            var info = Read(path);
            if (info == null || info.Pid != pid)
            {
                return false;
            }

            try
            {
                File.Delete(path);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static bool TryGetInteger(Dictionary<string, object> value, string key, out long result)
        {
            result = 0;
            object raw;
            if (!value.TryGetValue(key, out raw))
            {
                return false;
            }

            if (raw is long)
            {
                result = (long)raw;
                return true;
            }

            if (raw is int)
            {
                result = (int)raw;
                return true;
            }

            if (raw is double)
            {
                var number = (double)raw;
                if (number >= long.MinValue && number <= long.MaxValue && Math.Floor(number) == number)
                {
                    result = (long)number;
                    return true;
                }
            }

            return false;
        }
    }
}
