using System;
using System.Collections.Generic;
using TFWR.Cli.GameRunTime.Core.Dto;

namespace TFWR.Cli.GameRunTime.Core.Progress
{
    /// <summary>
    /// Plain unlock values read from the game while the simulation lock is held.
    /// No Unity or game types are allowed here so the mapper stays unit-testable.
    /// Cost is null when the game could not provide a next-level cost; Affordable
    /// is null when the unlock is maxed or the inventory comparison failed.
    /// </summary>
    public sealed class UnlockSnapshot
    {
        public string Id { get; set; }

        public string Name { get; set; }

        public int Level { get; set; }

        public int MaxLevel { get; set; }

        public IDictionary<string, int> Cost { get; set; }

        public bool? Affordable { get; set; }

        public string Parent { get; set; }

        public IList<string> Requirements { get; set; }

        public string DocsId { get; set; }

        public bool Dlc { get; set; }
    }

    /// <summary>
    /// Pure progress mapping: filters DLC and locked unlocks, computes
    /// maxed/locked/upgradable, merges the parent into requirements and sorts
    /// by stable id. See documents/api.md section 6.5.
    /// </summary>
    public static class ProgressMapper
    {
        public static ProgressData Build(IEnumerable<UnlockSnapshot> unlocks, bool includeLocked)
        {
            var snapshots = new List<UnlockSnapshot>();
            if (unlocks != null)
            {
                foreach (var unlock in unlocks)
                {
                    if (unlock == null ||
                        string.IsNullOrEmpty(unlock.Id) ||
                        unlock.Dlc)
                    {
                        continue;
                    }

                    snapshots.Add(unlock);
                }
            }

            snapshots.Sort(
                (left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));

            var result = new List<UnlockProgress>(snapshots.Count);
            foreach (var snapshot in snapshots)
            {
                if (!includeLocked && snapshot.Level <= 0)
                {
                    continue;
                }

                result.Add(Map(snapshot));
            }

            return new ProgressData { Unlocks = result };
        }

        private static UnlockProgress Map(UnlockSnapshot snapshot)
        {
            var level = snapshot.Level < 0 ? 0 : snapshot.Level;
            var maxLevel = snapshot.MaxLevel < 0 ? 0 : snapshot.MaxLevel;
            var maxed = maxLevel > 0 && level >= maxLevel;
            var status = maxed
                ? UnlockStatuses.Maxed
                : (level == 0 ? UnlockStatuses.Locked : UnlockStatuses.Upgradable);

            var parent = EmptyToNull(snapshot.Parent);

            return new UnlockProgress
            {
                Id = snapshot.Id,
                Name = string.IsNullOrEmpty(snapshot.Name) ? snapshot.Id : snapshot.Name,
                Level = level,
                MaxLevel = maxLevel,
                NextCost = maxed ? null : CopyCost(snapshot.Cost),
                Affordable = maxed ? null : snapshot.Affordable,
                Status = status,
                Parent = parent,
                Requirements = BuildRequirements(parent, snapshot.Requirements),
                DocsId = EmptyToNull(snapshot.DocsId),
                Dlc = snapshot.Dlc
            };
        }

        /// <summary>
        /// Requirements always include the parent first when present. Additional
        /// requirements are stable unlock ids (no "&gt;=level" suffix), so the
        /// list stays machine-matchable.
        /// </summary>
        private static IList<string> BuildRequirements(string parent, IList<string> requirements)
        {
            var result = new List<string>();
            if (parent != null)
            {
                result.Add(parent);
            }

            if (requirements != null)
            {
                foreach (var requirement in requirements)
                {
                    if (!string.IsNullOrEmpty(requirement) &&
                        !result.Contains(requirement))
                    {
                        result.Add(requirement);
                    }
                }
            }

            return result;
        }

        private static IDictionary<string, int> CopyCost(IDictionary<string, int> cost)
        {
            if (cost == null)
            {
                return null;
            }

            var result = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var pair in cost)
            {
                if (pair.Key != null)
                {
                    result[pair.Key] = pair.Value;
                }
            }

            return result;
        }

        private static string EmptyToNull(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }
    }
}
