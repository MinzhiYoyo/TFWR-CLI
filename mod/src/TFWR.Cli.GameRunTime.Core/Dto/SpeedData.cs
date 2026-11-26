using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    /// <summary>
    /// POST /speed response from documents/api.md section 6.9.
    /// </summary>
    public sealed class SpeedData
    {
        public double Value { get; set; }

        public double PreviousValue { get; set; }

        public double MaxValue { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "value", Value },
                { "previous_value", PreviousValue },
                { "max_value", MaxValue }
            };
        }
    }
}
