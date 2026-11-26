using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Files
{
    /// <summary>
    /// Validation for code file names. The bridge never accepts paths: only a
    /// top-level, single-component .py file name is valid.
    /// </summary>
    public static class CodeFileName
    {
        public const string BuiltinsFileName = "__builtins__.py";

        private static readonly HashSet<string> ReservedNames = new HashSet<string>(
            new[]
            {
                "CON", "PRN", "AUX", "NUL",
                "CONIN$", "CONOUT$",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            },
            StringComparer.OrdinalIgnoreCase);

        public static bool IsBuiltins(string name)
        {
            return name != null && string.Equals(name, BuiltinsFileName, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsValidPyFileName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            if (name.Length > 255)
            {
                return false;
            }

            if (name[0] == ' ' || char.IsWhiteSpace(name[0]))
            {
                return false;
            }

            if (name[name.Length - 1] == '.' || char.IsWhiteSpace(name[name.Length - 1]))
            {
                return false;
            }

            if (name.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (c < 0x20 || c == '<' || c == '>' || c == ':' || c == '"' ||
                    c == '/' || c == '\\' || c == '|' || c == '?' || c == '*')
                {
                    return false;
                }
            }

            if (!name.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var baseName = name.Substring(0, name.Length - 3);
            if (baseName.Length == 0)
            {
                return false;
            }

            if (baseName[baseName.Length - 1] == '.' || char.IsWhiteSpace(baseName[baseName.Length - 1]))
            {
                return false;
            }

            var reservedPart = name;
            var dot = reservedPart.IndexOf('.');
            if (dot >= 0)
            {
                reservedPart = reservedPart.Substring(0, dot);
            }

            reservedPart = reservedPart.TrimEnd('.', ' ');
            return !ReservedNames.Contains(reservedPart);
        }

        public static bool IsWritablePyFileName(string name)
        {
            return IsValidPyFileName(name) && !IsBuiltins(name);
        }

        public static bool TryValidateWritable(string name, out string errorCode)
        {
            if (IsBuiltins(name))
            {
                errorCode = "builtins_readonly";
                return false;
            }

            if (!IsValidPyFileName(name))
            {
                errorCode = "invalid_file_name";
                return false;
            }

            errorCode = null;
            return true;
        }
    }
}
