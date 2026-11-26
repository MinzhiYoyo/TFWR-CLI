using System;
using System.Collections.Generic;
using System.Globalization;
using TFWR.Cli.GameRunTime.Core.Dto;

namespace TFWR.Cli.GameRunTime.Core.Grid
{
    public sealed class GridRequest
    {
        public const int DefaultMaxCells = 4096;
        public const int HardMaxCells = 16384;

        public GridRegion Region { get; set; }

        public bool HasRegion
        {
            get { return Region != null; }
        }

        public bool Summary { get; set; }

        public int MaxCells { get; set; }

        public int Z { get; set; }
    }

    public sealed class GridRequestParseResult
    {
        private GridRequestParseResult()
        {
        }

        public GridRequest Request { get; private set; }

        public string ErrorCode { get; private set; }

        public string ErrorMessage { get; private set; }

        public string Hint { get; private set; }

        public bool IsBadRequest { get; private set; }

        public bool Ok
        {
            get { return ErrorCode == null; }
        }

        public static GridRequestParseResult Success(GridRequest request)
        {
            return new GridRequestParseResult { Request = request };
        }

        public static GridRequestParseResult BadRequest(string message, string hint = null)
        {
            return new GridRequestParseResult
            {
                ErrorCode = "invalid_argument",
                ErrorMessage = message,
                Hint = hint,
                IsBadRequest = true
            };
        }

        public static GridRequestParseResult Unsupported(string message, string hint = null)
        {
            return new GridRequestParseResult
            {
                ErrorCode = "unsupported",
                ErrorMessage = message,
                Hint = hint
            };
        }
    }

    /// <summary>
    /// Parses GET /grid query parameters from documents/api.md
    /// section 5.2. The parser knows nothing about the game world size; the
    /// mapper clips the requested region. Region syntax is either
    /// region=x,y,w,h or the individual x, y, w and h keys, not both.
    /// </summary>
    public static class GridRequestParser
    {
        public static GridRequestParseResult Parse(IReadOnlyDictionary<string, string> query)
        {
            var request = new GridRequest
            {
                Summary = false,
                MaxCells = GridRequest.DefaultMaxCells,
                Z = 0
            };

            string text;

            var hasAxisRegion = HasAny(query, "x", "y", "w", "h");
            var hasRegionText = TryGet(query, "region", out text);
            if (hasRegionText && hasAxisRegion)
            {
                return GridRequestParseResult.BadRequest(
                    "Use either region=x,y,w,h or the x, y, w and h query parameters, not both.");
            }

            if (hasRegionText)
            {
                GridRegion region;
                var regionError = ParseRegion(text, "region", out region);
                if (regionError != null)
                {
                    return GridRequestParseResult.BadRequest(regionError);
                }

                request.Region = region;
            }
            else if (hasAxisRegion)
            {
                GridRegion region;
                var axisError = ParseAxisRegion(query, out region);
                if (axisError != null)
                {
                    return GridRequestParseResult.BadRequest(axisError);
                }

                request.Region = region;
            }

            if (TryGet(query, "summary", out text))
            {
                bool summary;
                if (!TryParseBoolean(text, out summary))
                {
                    return GridRequestParseResult.BadRequest(
                        "The summary query parameter must be true, false, 1 or 0.");
                }

                request.Summary = summary;
            }

            if (TryGet(query, "max_cells", out text))
            {
                int maxCells;
                if (!TryParseInt(text, out maxCells))
                {
                    return GridRequestParseResult.BadRequest(
                        "The max_cells query parameter must be a positive integer.");
                }

                if (maxCells <= 0)
                {
                    return GridRequestParseResult.BadRequest(
                        "The max_cells query parameter must be a positive integer.");
                }

                request.MaxCells = maxCells > GridRequest.HardMaxCells
                    ? GridRequest.HardMaxCells
                    : maxCells;
            }

            if (TryGet(query, "z", out text))
            {
                int z;
                if (!TryParseInt(text, out z))
                {
                    return GridRequestParseResult.BadRequest(
                        "The z query parameter must be an integer.");
                }

                request.Z = z;
                if (z != 0)
                {
                    return GridRequestParseResult.Unsupported(
                        "Only the surface grid (z=0) is available; z=" +
                        z.ToString(CultureInfo.InvariantCulture) + " is not supported.",
                        "Underground grid data requires the mining DLC and is outside the v1 surface contract.");
                }
            }

            return GridRequestParseResult.Success(request);
        }

        private static string ParseAxisRegion(
            IReadOnlyDictionary<string, string> query,
            out GridRegion region)
        {
            region = null;

            int x;
            int y;
            int w;
            int h;
            if (!TryReadRequiredInt(query, "x", out x) ||
                !TryReadRequiredInt(query, "y", out y) ||
                !TryReadRequiredInt(query, "w", out w) ||
                !TryReadRequiredInt(query, "h", out h))
            {
                return "The x, y, w and h query parameters must all be integers.";
            }

            if (w <= 0 || h <= 0)
            {
                return "The w and h query parameters must be greater than zero.";
            }

            region = new GridRegion { X = x, Y = y, W = w, H = h };
            return null;
        }

        private static string ParseRegion(string text, string name, out GridRegion region)
        {
            region = null;
            if (text == null)
            {
                return "The " + name + " query parameter must be x,y,w,h.";
            }

            var parts = text.Split(',');
            if (parts.Length != 4)
            {
                return "The " + name + " query parameter must be x,y,w,h.";
            }

            var values = new int[4];
            for (var i = 0; i < parts.Length; i++)
            {
                if (!TryParseInt(parts[i], out values[i]))
                {
                    return "The " + name + " query parameter must be x,y,w,h with integer values.";
                }
            }

            if (values[2] <= 0 || values[3] <= 0)
            {
                return "The " + name + " width and height must be greater than zero.";
            }

            region = new GridRegion
            {
                X = values[0],
                Y = values[1],
                W = values[2],
                H = values[3]
            };
            return null;
        }

        private static bool TryReadRequiredInt(
            IReadOnlyDictionary<string, string> query,
            string name,
            out int value)
        {
            value = 0;
            string text;
            return TryGet(query, name, out text) && TryParseInt(text, out value);
        }

        private static bool HasAny(IReadOnlyDictionary<string, string> query, params string[] names)
        {
            if (query == null)
            {
                return false;
            }

            foreach (var name in names)
            {
                if (query.ContainsKey(name))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryGet(
            IReadOnlyDictionary<string, string> query,
            string name,
            out string value)
        {
            value = null;
            return query != null && query.TryGetValue(name, out value);
        }

        private static bool TryParseInt(string text, out int value)
        {
            value = 0;
            if (text == null)
            {
                return false;
            }

            return int.TryParse(
                text.Trim(),
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out value);
        }

        private static bool TryParseBoolean(string text, out bool value)
        {
            value = false;
            if (text == null)
            {
                return false;
            }

            var trimmed = text.Trim();
            if (trimmed.Length == 0)
            {
                value = true;
                return true;
            }

            if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "1", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }

            if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "0", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }

            return false;
        }
    }
}
