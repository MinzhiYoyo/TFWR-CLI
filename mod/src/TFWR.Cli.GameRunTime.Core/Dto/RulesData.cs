using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    /// <summary>
    /// One rule entry from documents/api.md section 6.6. Properties
    /// stay open-ended so each category can expose its own stable fields
    /// without inventing values the game does not provide.
    /// </summary>
    public sealed class RuleItem
    {
        public string Id { get; set; }

        public string Name { get; set; }

        public string Category { get; set; }

        public IDictionary<string, object> Properties { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "name", Name },
                { "category", Category },
                { "properties", PropertiesObject(Properties) }
            };
        }

        private static Dictionary<string, object> PropertiesObject(
            IDictionary<string, object> properties)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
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
    }

    public sealed class UnlockRule
    {
        public string Id { get; set; }

        public string Name { get; set; }

        public string Parent { get; set; }

        public int MaxLevel { get; set; }

        public IList<IDictionary<string, int>> Costs { get; set; }

        public IList<string> Requirements { get; set; }

        public string DocsId { get; set; }

        public bool Dlc { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "name", Name },
                { "parent", Parent },
                { "max_level", MaxLevel },
                { "costs", CostObjects(Costs) },
                { "requirements", StringList(Requirements) },
                { "docs_id", DocsId },
                { "dlc", Dlc }
            };
        }

        private static List<object> CostObjects(IList<IDictionary<string, int>> costs)
        {
            var result = new List<object>();
            if (costs == null)
            {
                return result;
            }

            foreach (var cost in costs)
            {
                if (cost != null)
                {
                    result.Add(IntegerMap(cost));
                }
            }

            return result;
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

    public sealed class FunctionParam
    {
        public string Name { get; set; }

        public string Type { get; set; }

        public bool Optional { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "name", Name },
                { "type", Type },
                { "optional", Optional }
            };
        }
    }

    public sealed class FunctionRule
    {
        public string Name { get; set; }

        public IList<FunctionParam> Params { get; set; }

        public string Returns { get; set; }

        public string DocsId { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "name", Name },
                { "params", ParamObjects(Params) },
                { "returns", Returns },
                { "docs_id", DocsId }
            };
        }

        private static List<object> ParamObjects(IList<FunctionParam> parameters)
        {
            var result = new List<object>();
            if (parameters == null)
            {
                return result;
            }

            foreach (var parameter in parameters)
            {
                if (parameter != null)
                {
                    result.Add(parameter.ToObject());
                }
            }

            return result;
        }
    }

    /// <summary>
    /// GET /rules payload. Every section is always present; excluded sections
    /// serialize as an empty array rather than null.
    /// </summary>
    public sealed class RulesData
    {
        public IList<RuleItem> Items { get; set; }

        public IList<RuleItem> Entities { get; set; }

        public IList<RuleItem> Grounds { get; set; }

        public IList<UnlockRule> Unlocks { get; set; }

        public IList<FunctionRule> Functions { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "items", RuleObjects(Items) },
                { "entities", RuleObjects(Entities) },
                { "grounds", RuleObjects(Grounds) },
                { "unlocks", UnlockObjects(Unlocks) },
                { "functions", FunctionObjects(Functions) }
            };
        }

        private static List<object> RuleObjects(IList<RuleItem> items)
        {
            var result = new List<object>();
            if (items == null)
            {
                return result;
            }

            foreach (var item in items)
            {
                if (item != null)
                {
                    result.Add(item.ToObject());
                }
            }

            return result;
        }

        private static List<object> UnlockObjects(IList<UnlockRule> unlocks)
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

        private static List<object> FunctionObjects(IList<FunctionRule> functions)
        {
            var result = new List<object>();
            if (functions == null)
            {
                return result;
            }

            foreach (var function in functions)
            {
                if (function != null)
                {
                    result.Add(function.ToObject());
                }
            }

            return result;
        }
    }
}
