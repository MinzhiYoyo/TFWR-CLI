using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    public sealed class UnlockResult
    {
        public string Name { get; set; }

        public bool DryRun { get; set; }

        public int BeforeLevel { get; set; }

        public int AfterLevel { get; set; }

        public IDictionary<string, int> Cost { get; set; }

        public bool Affordable { get; set; }

        public int Purchased { get; set; }

        public string StoppedReason { get; set; }

        public IDictionary<string, int> InventoryBefore { get; set; }

        public IDictionary<string, int> InventoryAfter { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "name", Name },
                { "dry_run", DryRun },
                { "before_level", BeforeLevel },
                { "after_level", AfterLevel },
                { "cost", Cost == null ? null : IntegerMap(Cost) },
                { "affordable", Affordable },
                { "purchased", Purchased },
                { "stopped_reason", StoppedReason },
                { "inventory_before", IntegerMap(InventoryBefore) },
                { "inventory_after", IntegerMap(InventoryAfter) }
            };
        }

        private static Dictionary<string, object> IntegerMap(IDictionary<string, int> values)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            if (values == null)
            {
                return result;
            }

            foreach (var pair in values)
            {
                result[pair.Key] = pair.Value;
            }

            return result;
        }
    }
}
