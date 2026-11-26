using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    public static class UnlockStatuses
    {
        public const string Maxed = "maxed";
        public const string Locked = "locked";
        public const string Upgradable = "upgradable";
    }

    /// <summary>
    /// One tech-tree unlock from documents/api.md section 6.5.
    /// next_cost is null when the unlock is maxed or the cost could not be
    /// read; affordable is null only when maxed (or when the inventory
    /// comparison failed).
    /// </summary>
    public sealed class UnlockProgress
    {
        public string Id { get; set; }

        public string Name { get; set; }

        public int Level { get; set; }

        public int MaxLevel { get; set; }

        public IDictionary<string, int> NextCost { get; set; }

        public bool? Affordable { get; set; }

        public string Status { get; set; }

        public string Parent { get; set; }

        public IList<string> Requirements { get; set; }

        public string DocsId { get; set; }

        public bool Dlc { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "name", Name },
                { "level", Level },
                { "max_level", MaxLevel },
                { "next_cost", NextCost == null ? null : IntegerMap(NextCost) },
                { "affordable", Affordable },
                { "status", Status },
                { "parent", Parent },
                { "requirements", StringList(Requirements) },
                { "docs_id", DocsId },
                { "dlc", Dlc }
            };
        }

        private static Dictionary<string, object> IntegerMap(IDictionary<string, int> values)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in values)
            {
                if (pair.Key != null)
                {
                    result[pair.Key] = pair.Value;
                }
            }

            return result;
        }

        private static List<object> StringList(IList<string> values)
        {
            var result = new List<object>();
            if (values == null)
            {
                return result;
            }

            foreach (var value in values)
            {
                if (value != null)
                {
                    result.Add(value);
                }
            }

            return result;
        }
    }

    public sealed class ProgressData
    {
        public IList<UnlockProgress> Unlocks { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "unlocks", UnlockObjects(Unlocks) }
            };
        }

        private static List<object> UnlockObjects(IList<UnlockProgress> unlocks)
        {
            var result = new List<object>();
            if (unlocks == null)
            {
                return result;
            }

            foreach (var unlock in unlocks)
            {
                if (unlock != null)
                {
                    result.Add(unlock.ToObject());
                }
            }

            return result;
        }
    }
}
