using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Http
{
    public static class Envelope
    {
        public static string Ok(
            object data,
            IEnumerable<WarningInfo> warnings = null,
            IDictionary<string, object> meta = null)
        {
            return JsonCodec.Serialize(new Dictionary<string, object>
            {
                { "ok", true },
                { "data", data },
                { "error", null },
                { "warnings", WarningObjects(warnings) },
                { "meta", meta ?? new Dictionary<string, object>() }
            });
        }

        public static string Fail(
            string code,
            string message,
            string hint = null,
            object details = null,
            IEnumerable<WarningInfo> warnings = null,
            IDictionary<string, object> meta = null)
        {
            return JsonCodec.Serialize(new Dictionary<string, object>
            {
                { "ok", false },
                { "data", null },
                {
                    "error", new Dictionary<string, object>
                    {
                        { "code", code },
                        { "message", message },
                        { "hint", hint },
                        { "details", details }
                    }
                },
                { "warnings", WarningObjects(warnings) },
                { "meta", meta ?? new Dictionary<string, object>() }
            });
        }

        public static List<object> WarningObjects(IEnumerable<WarningInfo> warnings)
        {
            var result = new List<object>();
            if (warnings == null)
            {
                return result;
            }

            foreach (var warning in warnings)
            {
                if (warning != null)
                {
                    result.Add(warning.ToObject());
                }
            }

            return result;
        }
    }
}
