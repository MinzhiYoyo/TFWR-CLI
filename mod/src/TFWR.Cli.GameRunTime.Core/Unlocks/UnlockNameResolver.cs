using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Unlocks
{
    public sealed class UnlockCandidate
    {
        public UnlockCandidate()
        {
        }

        public UnlockCandidate(string name, string displayName)
        {
            Name = name;
            DisplayName = displayName;
        }

        public string Name { get; set; }

        public string DisplayName { get; set; }
    }

    public static class UnlockNameMatchStatuses
    {
        public const string Matched = "matched";
        public const string NotFound = "not_found";
        public const string Ambiguous = "ambiguous";
    }

    public sealed class UnlockNameMatchResult
    {
        private UnlockNameMatchResult()
        {
        }

        public string Status { get; private set; }

        public UnlockCandidate Candidate { get; private set; }

        public IList<string> Matches { get; private set; }

        public bool Ok
        {
            get { return string.Equals(Status, UnlockNameMatchStatuses.Matched, StringComparison.Ordinal); }
        }

        public static UnlockNameMatchResult Matched(UnlockCandidate candidate)
        {
            return new UnlockNameMatchResult
            {
                Status = UnlockNameMatchStatuses.Matched,
                Candidate = candidate,
                Matches = new List<string> { candidate.Name }
            };
        }

        public static UnlockNameMatchResult NotFound()
        {
            return new UnlockNameMatchResult
            {
                Status = UnlockNameMatchStatuses.NotFound,
                Matches = new List<string>()
            };
        }

        public static UnlockNameMatchResult Ambiguous(IList<string> matches)
        {
            return new UnlockNameMatchResult
            {
                Status = UnlockNameMatchStatuses.Ambiguous,
                Matches = matches ?? new List<string>()
            };
        }
    }

    /// <summary>
    /// Resolves a user-supplied unlock name. Canonical unlock ids win over
    /// localized display names; both comparisons are case-insensitive.
    /// </summary>
    public static class UnlockNameResolver
    {
        public static UnlockNameMatchResult Resolve(
            string requested,
            IEnumerable<UnlockCandidate> candidates)
        {
            var text = requested == null ? string.Empty : requested.Trim();
            if (text.Length == 0)
            {
                return UnlockNameMatchResult.NotFound();
            }

            var available = new List<UnlockCandidate>();
            if (candidates != null)
            {
                foreach (var candidate in candidates)
                {
                    if (candidate != null && !string.IsNullOrEmpty(candidate.Name))
                    {
                        available.Add(candidate);
                    }
                }
            }

            var idMatches = new List<UnlockCandidate>();
            foreach (var candidate in available)
            {
                if (string.Equals(candidate.Name, text, StringComparison.OrdinalIgnoreCase))
                {
                    idMatches.Add(candidate);
                }
            }

            if (idMatches.Count == 1)
            {
                return UnlockNameMatchResult.Matched(idMatches[0]);
            }

            if (idMatches.Count > 1)
            {
                return UnlockNameMatchResult.Ambiguous(Names(idMatches));
            }

            var displayMatches = new List<UnlockCandidate>();
            foreach (var candidate in available)
            {
                if (string.IsNullOrEmpty(candidate.DisplayName))
                {
                    continue;
                }

                if (string.Equals(candidate.DisplayName, text, StringComparison.OrdinalIgnoreCase))
                {
                    displayMatches.Add(candidate);
                }
            }

            if (displayMatches.Count == 1)
            {
                return UnlockNameMatchResult.Matched(displayMatches[0]);
            }

            if (displayMatches.Count > 1)
            {
                return UnlockNameMatchResult.Ambiguous(Names(displayMatches));
            }

            return UnlockNameMatchResult.NotFound();
        }

        private static IList<string> Names(IEnumerable<UnlockCandidate> candidates)
        {
            var names = new List<string>();
            foreach (var candidate in candidates)
            {
                names.Add(candidate.Name);
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }
    }
}
