using System;
using System.Collections.Generic;
using System.Globalization;

namespace TFWR.Cli.GameRunTime.Core.Items
{
    /// <summary>
    /// Converts ItemBlock.items (double[]) into the stable item id -> integer
    /// map used by /state and /unlock. The rounding and filtering rules match
    /// GameStateReader.ReadInventory.
    /// </summary>
    public static class ItemAmounts
    {
        public static Dictionary<string, int> FromValues(
            double[] values,
            Func<int, string> itemName)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            if (values == null)
            {
                return result;
            }

            for (var i = 0; i < values.Length; i++)
            {
                var value = values[i];
                if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0)
                {
                    continue;
                }

                var rounded = Math.Round(value, MidpointRounding.AwayFromZero);
                if (rounded <= 0.0)
                {
                    continue;
                }

                if (rounded > int.MaxValue)
                {
                    rounded = int.MaxValue;
                }

                var name = itemName == null ? null : itemName(i);
                var key = string.IsNullOrEmpty(name)
                    ? i.ToString(CultureInfo.InvariantCulture)
                    : name;
                result[key] = (int)rounded;
            }

            return result;
        }
    }
}
