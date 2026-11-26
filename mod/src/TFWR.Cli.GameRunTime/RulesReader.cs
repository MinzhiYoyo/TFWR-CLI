using System;
using System.Collections;
using System.Collections.Generic;
using TFWR.Cli.GameRunTime.Compat;
using TFWR.Cli.GameRunTime.Core;
using TFWR.Cli.GameRunTime.Core.Dto;
using TFWR.Cli.GameRunTime.Core.Items;
using TFWR.Cli.GameRunTime.Core.Rules;

namespace TFWR.Cli.GameRunTime
{
    public sealed class RulesReadResult
    {
        private RulesReadResult()
        {
        }

        public bool Ok
        {
            get { return ErrorCode == null; }
        }

        public RulesData Data { get; private set; }

        public string ErrorCode { get; private set; }

        public string ErrorMessage { get; private set; }

        public string Hint { get; private set; }

        public List<WarningInfo> Warnings { get; private set; }

        public static RulesReadResult Success(RulesData data, List<WarningInfo> warnings)
        {
            return new RulesReadResult
            {
                Data = data,
                Warnings = warnings ?? new List<WarningInfo>()
            };
        }

        public static RulesReadResult Failure(string code, string message, string hint = null)
        {
            return new RulesReadResult
            {
                ErrorCode = code,
                ErrorMessage = message,
                Hint = hint
            };
        }
    }

    /// <summary>
    /// Reads the static rule tables once per request and formats them into the
    /// neutral snapshots consumed by RulesMapper. Must run on the Unity main
    /// thread; the HTTP thread never touches ResourceManager or MainSim.
    /// </summary>
    public sealed class RulesReader
    {
        private const string FunctionSignaturePartialCode = "function_signature_partial";
        private const string FunctionSignaturePartialMessage =
            "Builtin function types, optionality and return values are not available; " +
            "params report parameter names only.";

        private readonly ReflectionFacade _facade;

        public RulesReader(ReflectionFacade facade)
        {
            if (facade == null)
            {
                throw new ArgumentNullException("facade");
            }

            _facade = facade;
        }

        public RulesReadResult Capture(object mainSim, RulesRequest request)
        {
            if (mainSim == null)
            {
                return RulesReadResult.Failure(
                    "game_not_ready",
                    "The game is not in a loaded save. /rules is only available after gameplay has started.");
            }

            var levels = _facade.GetUnlocks(mainSim);
            if (levels == null)
            {
                return RulesReadResult.Failure(
                    "unsupported",
                    "MainSim.GetUnlocks() returned nothing.",
                    "Check compat_warnings in /health.");
            }

            var unlockedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var levelById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in levels)
            {
                var key = entry.Key as string;
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                unlockedIds.Add(key);
                int level;
                if (TryReadLevel(entry.Value, out level))
                {
                    levelById[key] = level;
                }
            }

            var warnings = new List<WarningInfo>();
            var snapshot = new RulesSnapshot
            {
                Items = CaptureItems(unlockedIds, warnings),
                Entities = CaptureEntities(unlockedIds, warnings),
                Grounds = CaptureGrounds(unlockedIds, warnings),
                Unlocks = CaptureUnlocks(levelById, warnings)
            };
            snapshot.Functions = CaptureFunctions(unlockedIds, warnings);

            if (request == null || request.Includes(RulesSections.Functions))
            {
                AddWarning(
                    warnings,
                    FunctionSignaturePartialCode,
                    FunctionSignaturePartialMessage);
            }

            return RulesReadResult.Success(RulesMapper.Build(snapshot, request), warnings);
        }

        private IList<RuleItemSnapshot> CaptureItems(
            HashSet<string> unlockedIds,
            List<WarningInfo> warnings)
        {
            var result = new List<RuleItemSnapshot>();
            var source = _facade.GetAllItems();
            if (source == null)
            {
                AddWarning(
                    warnings,
                    "rules_items_unavailable",
                    "ResourceManager.GetAllItems() returned nothing.");
                return result;
            }

            var unreadable = 0;
            var dlcFallbacks = 0;
            foreach (var item in source)
            {
                if (item == null)
                {
                    unreadable++;
                    continue;
                }

                var id = _facade.GetItemStableId(item);
                if (string.IsNullOrEmpty(id))
                {
                    unreadable++;
                    continue;
                }

                var dlc = _facade.GetItemDlc(item);
                if (!dlc.HasValue)
                {
                    dlcFallbacks++;
                }

                var properties = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "description", _facade.GetItemDescription(item) },
                    { "docs", EmptyToNull(_facade.GetItemDocs(item)) },
                    { "dlc", dlc.HasValue && dlc.Value != 0 },
                    { "item_id", _facade.GetItemId(item) },
                    { "enabled", _facade.GetItemEnabled(item) },
                    { "priority", _facade.GetItemPriority(item) }
                };

                result.Add(new RuleItemSnapshot
                {
                    Id = id,
                    Name = _facade.LocalizeName(id),
                    Category = null,
                    Dlc = dlc.HasValue && dlc.Value != 0,
                    Unlocked = unlockedIds.Contains(id),
                    Properties = properties
                });
            }

            AddUnreadableWarning(warnings, "items", unreadable);
            AddDlcFallbackWarning(warnings, "items", dlcFallbacks);
            return result;
        }

        private IList<RuleItemSnapshot> CaptureEntities(
            HashSet<string> unlockedIds,
            List<WarningInfo> warnings)
        {
            var result = new List<RuleItemSnapshot>();
            var source = _facade.GetAllEntities();
            if (source == null)
            {
                AddWarning(
                    warnings,
                    "rules_entities_unavailable",
                    "ResourceManager.GetAllEntitites() returned nothing.");
                return result;
            }

            var unreadable = 0;
            var dlcFallbacks = 0;
            foreach (var entity in source)
            {
                if (entity == null)
                {
                    unreadable++;
                    continue;
                }

                var id = _facade.GetEntityStableId(entity);
                if (string.IsNullOrEmpty(id))
                {
                    unreadable++;
                    continue;
                }

                var dlc = _facade.GetEntityDlc(entity);
                if (!dlc.HasValue)
                {
                    dlcFallbacks++;
                }

                var properties = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "description", _facade.GetEntityDescription(entity) },
                    { "docs", EmptyToNull(_facade.GetEntityDocs(entity)) },
                    { "dlc", dlc.HasValue && dlc.Value != 0 },
                    { "can_be_planted", _facade.GetEntityCanBePlanted(entity) },
                    { "can_be_overplanted", _facade.GetEntityCanBeOverplanted(entity) },
                    { "can_be_swapped", _facade.GetEntityCanBeSwapped(entity) },
                    { "mean_grow_time", _facade.GetEntityMeanGrowTime(entity) },
                    {
                        "grow_time_deviation_percent",
                        _facade.GetEntityGrowTimeDeviationPercent(entity)
                    },
                    { "placeable_on", StringArray(_facade.GetEntityPlaceableOn(entity)) },
                    { "drop_item", EmptyToNull(_facade.GetEntityDropItem(entity)) },
                    { "drop_amount", _facade.GetEntityDropAmount(entity) }
                };

                result.Add(new RuleItemSnapshot
                {
                    Id = id,
                    Name = _facade.LocalizeName(id),
                    Category = null,
                    Dlc = dlc.HasValue && dlc.Value != 0,
                    Unlocked = unlockedIds.Contains(id),
                    Properties = properties
                });
            }

            AddUnreadableWarning(warnings, "entities", unreadable);
            AddDlcFallbackWarning(warnings, "entities", dlcFallbacks);
            return result;
        }

        private IList<RuleItemSnapshot> CaptureGrounds(
            HashSet<string> unlockedIds,
            List<WarningInfo> warnings)
        {
            var result = new List<RuleItemSnapshot>();
            var source = _facade.GetAllGrounds();
            if (source == null)
            {
                AddWarning(
                    warnings,
                    "rules_grounds_unavailable",
                    "ResourceManager.GetAllGrounds() returned nothing.");
                return result;
            }

            var unreadable = 0;
            var dlcFallbacks = 0;
            foreach (var ground in source)
            {
                if (ground == null)
                {
                    unreadable++;
                    continue;
                }

                var id = _facade.GetGroundStableId(ground);
                if (string.IsNullOrEmpty(id))
                {
                    unreadable++;
                    continue;
                }

                var dlc = _facade.GetGroundDlc(ground);
                if (!dlc.HasValue)
                {
                    dlcFallbacks++;
                }

                var properties = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "description", _facade.GetGroundDescription(ground) },
                    { "docs", EmptyToNull(_facade.GetGroundDocs(ground)) },
                    { "dlc", dlc.HasValue && dlc.Value != 0 },
                    {
                        "allowed_to_place_manually",
                        _facade.GetGroundAllowedToPlaceManually(ground)
                    },
                    { "is_tillable", _facade.GetGroundIsTillable(ground) },
                    { "is_pushable", _facade.GetGroundIsPushable(ground) },
                    { "drop_item", EmptyToNull(_facade.GetGroundDropItem(ground)) },
                    { "drop_amount", _facade.GetGroundDropAmount(ground) },
                    { "max_hardness", _facade.GetGroundMaxHardness(ground) },
                    { "stability", _facade.GetGroundStability(ground) }
                };

                result.Add(new RuleItemSnapshot
                {
                    Id = id,
                    Name = _facade.LocalizeName(id),
                    Category = null,
                    Dlc = dlc.HasValue && dlc.Value != 0,
                    Unlocked = unlockedIds.Contains(id),
                    Properties = properties
                });
            }

            AddUnreadableWarning(warnings, "grounds", unreadable);
            AddDlcFallbackWarning(warnings, "grounds", dlcFallbacks);
            return result;
        }

        private IList<UnlockRuleSnapshot> CaptureUnlocks(
            Dictionary<string, int> levelById,
            List<WarningInfo> warnings)
        {
            var result = new List<UnlockRuleSnapshot>();
            var source = _facade.GetAllUnlocks();
            if (source == null)
            {
                AddWarning(
                    warnings,
                    "rules_unlocks_unavailable",
                    "ResourceManager.GetAllUnlocks() returned nothing.");
                return result;
            }

            var unreadable = 0;
            var dlcFallbacks = 0;
            var maxLevelFallbacks = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var unlock in source)
            {
                if (unlock == null)
                {
                    unreadable++;
                    continue;
                }

                var id = _facade.GetUnlockName(unlock);
                if (string.IsNullOrEmpty(id))
                {
                    unreadable++;
                    continue;
                }

                if (!seen.Add(id))
                {
                    continue;
                }

                var dlc = _facade.GetUnlockDlc(unlock);
                if (!dlc.HasValue)
                {
                    dlcFallbacks++;
                }

                var maxLevel = _facade.GetUnlockMaxLevel(unlock);
                if (!maxLevel.HasValue)
                {
                    maxLevelFallbacks++;
                }

                var parent = EmptyToNull(_facade.GetUnlockParent(unlock));
                var requirements = new List<string>();
                if (parent != null)
                {
                    requirements.Add(parent);
                }

                string additionalName;
                int additionalLevel;
                if (_facade.TryGetUnlockAdditionalRequirement(
                        unlock,
                        out additionalName,
                        out additionalLevel) &&
                    !string.IsNullOrEmpty(additionalName) &&
                    !requirements.Contains(additionalName))
                {
                    requirements.Add(additionalName);
                }

                int level;
                if (!levelById.TryGetValue(id, out level))
                {
                    level = 0;
                }

                result.Add(new UnlockRuleSnapshot
                {
                    Id = id,
                    Name = _facade.GetUnlockDisplayName(unlock),
                    Parent = parent,
                    MaxLevel = maxLevel.HasValue ? maxLevel.Value : 0,
                    Level = level,
                    Dlc = dlc.HasValue && dlc.Value != 0,
                    Costs = ReadCosts(unlock),
                    Requirements = requirements,
                    DocsId = EmptyToNull(_facade.GetUnlockDocs(unlock))
                });
            }

            AddUnreadableWarning(warnings, "unlocks", unreadable);
            AddDlcFallbackWarning(warnings, "unlocks", dlcFallbacks);
            if (maxLevelFallbacks > 0)
            {
                AddWarning(
                    warnings,
                    "rules_max_level_unavailable",
                    "UnlockSO.maxUnlockLevel could not be read for " + maxLevelFallbacks +
                    " unlocks; max_level defaults to 0.");
            }

            return result;
        }

        private IList<FunctionRuleSnapshot> CaptureFunctions(
            HashSet<string> unlockedIds,
            List<WarningInfo> warnings)
        {
            var result = new List<FunctionRuleSnapshot>();
            var merged = new Dictionary<string, object>(StringComparer.Ordinal);
            var functions = _facade.GetBuiltinFunctions();
            var methods = _facade.GetBuiltinMethods();
            MergeFunctions(merged, functions);
            MergeFunctions(merged, methods);

            if (functions == null && methods == null)
            {
                AddWarning(
                    warnings,
                    "rules_functions_unavailable",
                    "BuiltinFunctions.Functions and Methods returned nothing.");
                return result;
            }

            var unreadable = 0;
            foreach (var pair in merged)
            {
                if (pair.Value == null)
                {
                    unreadable++;
                    continue;
                }

                result.Add(new FunctionRuleSnapshot
                {
                    Name = pair.Key,
                    Unlocked = unlockedIds.Contains(pair.Key),
                    ParamNames = _facade.GetFunctionParamNames(pair.Value),
                    DocsId = "functions/" + pair.Key
                });
            }

            AddUnreadableWarning(warnings, "functions", unreadable);
            return result;
        }

        private static void MergeFunctions(IDictionary<string, object> target, IDictionary source)
        {
            if (source == null)
            {
                return;
            }

            foreach (DictionaryEntry entry in source)
            {
                var name = entry.Key as string;
                if (string.IsNullOrEmpty(name) || target.ContainsKey(name))
                {
                    continue;
                }

                target.Add(name, entry.Value);
            }
        }

        private IList<IDictionary<string, int>> ReadCosts(object unlock)
        {
            var costs = new List<IDictionary<string, int>>();
            var multi = _facade.GetUnlockMultiCostBlocks(unlock);
            if (multi != null)
            {
                foreach (var block in multi)
                {
                    if (block == null)
                    {
                        continue;
                    }

                    var cost = ReadCostBlock(block);
                    if (cost != null)
                    {
                        costs.Add(cost);
                    }
                }
            }

            if (costs.Count > 0)
            {
                return costs;
            }

            var single = _facade.GetUnlockBaseCostBlock(unlock);
            if (single != null)
            {
                var cost = ReadCostBlock(single);
                if (cost != null)
                {
                    costs.Add(cost);
                }
            }

            return costs;
        }

        private IDictionary<string, int> ReadCostBlock(object block)
        {
            var values = _facade.GetItemBlockValues(block);
            if (values == null)
            {
                return null;
            }

            var cost = ItemAmounts.FromValues(values, _facade.GetItemName);
            return cost.Count == 0 ? null : cost;
        }

        private static List<object> StringArray(IEnumerable values)
        {
            var result = new List<object>();
            if (values == null)
            {
                return result;
            }

            foreach (var value in values)
            {
                var text = value as string;
                if (!string.IsNullOrEmpty(text))
                {
                    result.Add(text);
                }
            }

            return result;
        }

        private static bool TryReadLevel(object value, out int level)
        {
            level = 0;
            if (value is int)
            {
                level = (int)value;
                return true;
            }

            if (value == null)
            {
                return false;
            }

            try
            {
                level = Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void AddUnreadableWarning(
            List<WarningInfo> warnings,
            string section,
            int count)
        {
            if (count <= 0)
            {
                return;
            }

            AddWarning(
                warnings,
                "rules_" + section + "_unreadable",
                count + " " + section + " entries could not be read and were skipped.");
        }

        private static void AddDlcFallbackWarning(
            List<WarningInfo> warnings,
            string section,
            int count)
        {
            if (count <= 0)
            {
                return;
            }

            AddWarning(
                warnings,
                "rules_dlc_unavailable",
                "The dlc flag could not be read for " + count + " " + section +
                " entries; they are treated as base-game content.");
        }

        private static void AddWarning(List<WarningInfo> warnings, string code, string message)
        {
            foreach (var warning in warnings)
            {
                if (string.Equals(warning.Code, code, StringComparison.Ordinal) &&
                    string.Equals(warning.Message, message, StringComparison.Ordinal))
                {
                    return;
                }
            }

            warnings.Add(new WarningInfo(code, message));
        }

        private static string EmptyToNull(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }
    }
}
