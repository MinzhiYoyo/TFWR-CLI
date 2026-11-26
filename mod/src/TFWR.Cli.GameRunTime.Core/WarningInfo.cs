using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core
{
    public sealed class WarningInfo
    {
        public WarningInfo(string code, string message, object details = null)
        {
            Code = code;
            Message = message;
            Details = details;
        }

        public string Code { get; private set; }

        public string Message { get; private set; }

        public object Details { get; private set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "code", Code },
                { "message", Message },
                { "details", Details }
            };
        }
    }
}
