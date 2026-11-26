using System;
using System.Collections.Generic;
using TFWR.Cli.GameRunTime.Core.Dto;

namespace TFWR.Cli.GameRunTime.Core.Rules
{
    /// <summary>
    /// Plain item values read from ResourceManager.GetAllItems(). Category is
    /// null because the game does not expose an item category on ItemSO.
    /// </summary>
    public sealed class RuleItemSnapshot
    {
        public string Id { get; set; }

        public string Name { get; set; }

        public string Category { get; set; }

        public bool Dlc { get; set; }

        public bool Unlocked { get; set; }

        public IDictionary<string, object> Properties { get; set; }
    }

    /// <summary>
    /// Plain unlock values read from ResourceManager.GetAllUnlocks(). Costs is
    /// the static rules cost list (multiUnlockCost when present, otherwise the
    /// single unlockCost). Level comes from MainSim.GetUnlocks().
    /// </summary>
    public sealed class UnlockRuleSnapshot
    {
        public string Id { get; set; }

        public string Name { get; set; }

        public string Parent { get; set; }

        public int MaxLevel { get; set; }

        public int Level { get; set; }

        public bool Dlc { get; set; }

        public IList<IDictionary<string, int>> Costs { get; set; }

        public IList<string> Requirements { get; set; }

        public string DocsId { get; set; }
    }

    public sealed class FunctionRuleSnapshot
    {
        public string Name { get; set; }

        public bool Unlocked { get; set; }

        public IList<string> ParamNames { get; set; }

        public string DocsId { get; set; }
    }

    public sealed class RulesSnapshot
    {
        public IList<RuleItemSnapshot> Items { get; set; }

        public IList<RuleItemSnapshot> Entities { get; set; }

        public IList<RuleItemSnapshot> Grounds { get; set; }

        public IList<UnlockRuleSnapshot> Unlocks { get; set; }

        public IList<FunctionRuleSnapshot> Functions { get; set; }
    }

    /// <summary>
    /// Pure rules mapping: applies section, include_locked and include_dlc,
    /// then sorts every section by stable id. See
    /// documents/api.md section 6.6.
    /// </summary>
    public static class RulesMapper
    {
        public static RulesData Build(RulesSnapshot snapshot, RulesRequest request)
        {
            var section = request ?? new RulesRequest
            {
                Section = RulesSections.All,
                IncludeLocked = false,
                IncludeDlc = false
            };
            var source = snapshot ?? new RulesSnapshot();

            return new RulesData
            {
                Items = MapItems(
                    source.Items,
                    section.Includes(RulesSections.Items),
                    section.IncludeLocked,
                    section.IncludeDlc),
                Entities = MapItems(
                    source.Entities,
                    section.Includes(RulesSections.Entities),
                    section.IncludeLocked,
                    section.IncludeDlc),
                Grounds = MapItems(
                    source.Grounds,
                    section.Includes(RulesSections.Grounds),
                    section.IncludeLocked,
                    section.IncludeDlc),
                Unlocks = MapUnlocks(
                    source.Unlocks,
                    section.Includes(RulesSections.Unlocks),
                    section.IncludeLocked,
                    section.IncludeDlc),
                Functions = MapFunctions(
                    source.Functions,
                    section.Includes(RulesSections.Functions),
                    section.IncludeLocked)
            };
        }

        private static IList<RuleItem> MapItems(
            IList<RuleItemSnapshot> source,
            bool included,
            bool includeLocked,
            bool includeDlc)
        {
            var result = new List<RuleItem>();
            if (!included || source == null)
            {
                return result;
            }

            var filtered = new List<RuleItemSnapshot>();
            foreach (var item in source)
            {
                if (item == null || string.IsNullOrEmpty(item.Id))
                {
                    continue;
                }

                if (!includeDlc && item.Dlc)
                {
                    continue;
                }

                if (!includeLocked && !item.Unlocked)
                {
                    continue;
                }

                filtered.Add(item);
            }

            filtered.Sort((left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));

            foreach (var item in filtered)
            {
                result.Add(new RuleItem
                {
                    Id = item.Id,
                    Name = string.IsNullOrEmpty(item.Name) ? item.Id : item.Name,
                    Category = EmptyToNull(item.Category),
                    Properties = CopyProperties(item.Properties)
                });
            }

            return result;
        }

        private static IList<UnlockRule> MapUnlocks(
            IList<UnlockRuleSnapshot> source,
            bool included,
            bool includeLocked,
            bool includeDlc)
        {
            var result = new List<UnlockRule>();
            if (!included || source == null)
            {
                return result;
            }

            var filtered = new List<UnlockRuleSnapshot>();
            foreach (var unlock in source)
            {
                if (unlock == null || string.IsNullOrEmpty(unlock.Id))
                {
                    continue;
                }

                if (!includeDlc && unlock.Dlc)
                {
                    continue;
                }

                if (!includeLocked && unlock.Level <= 0)
                {
                    continue;
                }

                filtered.Add(unlock);
            }

            filtered.Sort((left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));

            foreach (var unlock in filtered)
            {
                result.Add(new UnlockRule
                {
                    Id = unlock.Id,
                    Name = string.IsNullOrEmpty(unlock.Name) ? unlock.Id : unlock.Name,
                    Parent = EmptyToNull(unlock.Parent),
                    MaxLevel = unlock.MaxLevel < 0 ? 0 : unlock.MaxLevel,
                    Costs = CopyCosts(unlock.Costs),
                    Requirements = BuildRequirements(unlock.Parent, unlock.Requirements),
                    DocsId = EmptyToNull(unlock.DocsId),
                    Dlc = unlock.Dlc
                });
            }

            return result;
        }

        private static IList<FunctionRule> MapFunctions(
            IList<FunctionRuleSnapshot> source,
            bool included,
            bool includeLocked)
        {
            var result = new List<FunctionRule>();
            if (!included || source == null)
            {
                return result;
            }

            var filtered = new List<FunctionRuleSnapshot>();
            foreach (var function in source)
            {
                if (function == null || string.IsNullOrEmpty(function.Name))
                {
                    continue;
                }

                if (!includeLocked && !function.Unlocked)
                {
                    continue;
                }

                filtered.Add(function);
            }

            filtered.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.Ordinal));

            foreach (var function in filtered)
            {
                result.Add(new FunctionRule
                {
                    Name = function.Name,
                    Params = BuildParams(function.ParamNames),
                    Returns = null,
                    DocsId = string.IsNullOrEmpty(function.DocsId)
                        ? "functions/" + function.Name
                        : function.DocsId
                });
            }

            return result;
        }

        private static IList<FunctionParam> BuildParams(IList<string> names)
        {
            var result = new List<FunctionParam>();
            if (names == null)
            {
                return result;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (string.IsNullOrEmpty(name) || !seen.Add(name))
                {
                    continue;
                }

                result.Add(new FunctionParam
                {
                    Name = name,
                    Type = null,
                    Optional = false
                });
            }

            return result;
        }

        /// <summary>
        /// Requirements always include the parent first, followed by additional
        /// stable unlock ids; duplicates are removed.
        /// </summary>
        private static IList<string> BuildRequirements(string parent, IList<string> requirements)
        {
            var result = new List<string>();
            var normalizedParent = EmptyToNull(parent);
            if (normalizedParent != null)
            {
                result.Add(normalizedParent);
            }

            if (requirements != null)
            {
                foreach (var requirement in requirements)
                {
                    if (!string.IsNullOrEmpty(requirement) && !result.Contains(requirement))
                    {
                        result.Add(requirement);
                    }
                }
            }

            return result;
        }

        private static IList<IDictionary<string, int>> CopyCosts(
            IList<IDictionary<string, int>> costs)
        {
            var result = new List<IDictionary<string, int>>();
            if (costs == null)
            {
                return result;
            }

            foreach (var cost in costs)
            {
                if (cost == null || cost.Count == 0)
                {
                    continue;
                }

                var copy = new SortedDictionary<string, int>(StringComparer.Ordinal);
                foreach (var pair in cost)
                {
                    if (pair.Key != null)
                    {
                        copy[pair.Key] = pair.Value;
                    }
                }

                if (copy.Count > 0)
                {
                    result.Add(copy);
                }
            }

            return result;
        }

        private static IDictionary<string, object> CopyProperties(
            IDictionary<string, object> properties)
        {
            var result = new SortedDictionary<string, object>(StringComparer.Ordinal);
            if (properties == null)
            {
                return result;
            }

            foreach (var pair in properties)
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
