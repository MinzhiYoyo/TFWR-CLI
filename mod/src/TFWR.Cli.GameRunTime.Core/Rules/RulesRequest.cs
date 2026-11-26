using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Rules
{
    public static class RulesSections
    {
        public const string All = "all";
        public const string Items = "items";
        public const string Entities = "entities";
        public const string Grounds = "grounds";
        public const string Unlocks = "unlocks";
        public const string Functions = "functions";
    }

    public sealed class RulesRequest
    {
        public string Section { get; set; }

        public bool IncludeLocked { get; set; }

        public bool IncludeDlc { get; set; }

        public bool Includes(string section)
        {
            return string.Equals(Section, RulesSections.All, StringComparison.Ordinal) ||
                   string.Equals(Section, section, StringComparison.Ordinal);
        }
    }

    public sealed class RulesRequestParseResult
    {
        private RulesRequestParseResult()
        {
        }

        public RulesRequest Request { get; private set; }

        public string ErrorCode { get; private set; }

        public string ErrorMessage { get; private set; }

        public string Hint { get; private set; }

        public bool IsBadRequest { get; private set; }

        public bool Ok
        {
            get { return ErrorCode == null; }
        }

        public static RulesRequestParseResult Success(RulesRequest request)
        {
            return new RulesRequestParseResult { Request = request };
        }

        public static RulesRequestParseResult BadRequest(string message, string hint = null)
        {
            return new RulesRequestParseResult
            {
                ErrorCode = "invalid_argument",
                ErrorMessage = message,
                Hint = hint,
                IsBadRequest = true
            };
        }
    }

    /// <summary>
    /// Parses GET /rules from documents/api.md section 5.2.
    /// section defaults to all; include_locked and include_dlc default to
    /// false. Booleans accept true, false, 1 and 0; a bare flag means true,
    /// matching the /grid and /progress parsers.
    /// </summary>
    public static class RulesRequestParser
    {
        public static RulesRequestParseResult Parse(IReadOnlyDictionary<string, string> query)
        {
            var request = new RulesRequest
            {
                Section = RulesSections.All,
                IncludeLocked = false,
                IncludeDlc = false
            };

            string text;
            if (query != null && query.TryGetValue("section", out text))
            {
                var section = NormalizeSection(text);
                if (section == null)
                {
                    return RulesRequestParseResult.BadRequest(
                        "The section query parameter must be one of items, entities, grounds, unlocks, functions or all.");
                }

                request.Section = section;
            }

            if (query != null && query.TryGetValue("include_locked", out text))
            {
                bool includeLocked;
                if (!TryParseBoolean(text, out includeLocked))
                {
                    return RulesRequestParseResult.BadRequest(
                        "The include_locked query parameter must be true, false, 1 or 0.");
                }

                request.IncludeLocked = includeLocked;
            }

            if (query != null && query.TryGetValue("include_dlc", out text))
            {
                bool includeDlc;
                if (!TryParseBoolean(text, out includeDlc))
                {
                    return RulesRequestParseResult.BadRequest(
                        "The include_dlc query parameter must be true, false, 1 or 0.");
                }

                request.IncludeDlc = includeDlc;
            }

            return RulesRequestParseResult.Success(request);
        }

        private static string NormalizeSection(string text)
        {
            if (text == null)
            {
                return null;
            }

            var trimmed = text.Trim();
            if (string.Equals(trimmed, RulesSections.All, StringComparison.OrdinalIgnoreCase))
            {
                return RulesSections.All;
            }

            if (string.Equals(trimmed, RulesSections.Items, StringComparison.OrdinalIgnoreCase))
            {
                return RulesSections.Items;
            }

            if (string.Equals(trimmed, RulesSections.Entities, StringComparison.OrdinalIgnoreCase))
            {
                return RulesSections.Entities;
            }

            if (string.Equals(trimmed, RulesSections.Grounds, StringComparison.OrdinalIgnoreCase))
            {
                return RulesSections.Grounds;
            }

            if (string.Equals(trimmed, RulesSections.Unlocks, StringComparison.OrdinalIgnoreCase))
            {
                return RulesSections.Unlocks;
            }

            if (string.Equals(trimmed, RulesSections.Functions, StringComparison.OrdinalIgnoreCase))
            {
                return RulesSections.Functions;
            }

            return null;
        }

        private static bool TryParseBoolean(string text, out bool value)
        {
            value = false;
            if (text == null)
            {
                return false;
            }

            var trimmed = text.Trim();
            if (trimmed.Length == 0 ||
                string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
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
