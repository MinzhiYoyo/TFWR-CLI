using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Progress
{
    public sealed class ProgressRequest
    {
        public bool IncludeLocked { get; set; }
    }

    public sealed class ProgressRequestParseResult
    {
        private ProgressRequestParseResult()
        {
        }

        public ProgressRequest Request { get; private set; }

        public string ErrorCode { get; private set; }

        public string ErrorMessage { get; private set; }

        public string Hint { get; private set; }

        public bool IsBadRequest { get; private set; }

        public bool Ok
        {
            get { return ErrorCode == null; }
        }

        public static ProgressRequestParseResult Success(ProgressRequest request)
        {
            return new ProgressRequestParseResult { Request = request };
        }

        public static ProgressRequestParseResult BadRequest(string message, string hint = null)
        {
            return new ProgressRequestParseResult
            {
                ErrorCode = "invalid_argument",
                ErrorMessage = message,
                Hint = hint,
                IsBadRequest = true
            };
        }
    }

    /// <summary>
    /// Parses GET /progress from documents/api.md section 5.2.
    /// include_locked defaults to false; the accepted forms are true, false,
    /// 1 and 0. A bare include_locked flag (empty value) means true, matching
    /// the summary parser used by /grid.
    /// </summary>
    public static class ProgressRequestParser
    {
        public static ProgressRequestParseResult Parse(IReadOnlyDictionary<string, string> query)
        {
            var request = new ProgressRequest { IncludeLocked = false };

            string text;
            if (query == null || !query.TryGetValue("include_locked", out text))
            {
                return ProgressRequestParseResult.Success(request);
            }

            var trimmed = text == null ? string.Empty : text.Trim();
            if (trimmed.Length == 0 ||
                string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "1", StringComparison.OrdinalIgnoreCase))
            {
                request.IncludeLocked = true;
                return ProgressRequestParseResult.Success(request);
            }

            if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "0", StringComparison.OrdinalIgnoreCase))
            {
                request.IncludeLocked = false;
                return ProgressRequestParseResult.Success(request);
            }

            return ProgressRequestParseResult.BadRequest(
                "The include_locked query parameter must be true, false, 1 or 0.");
        }
    }
}
