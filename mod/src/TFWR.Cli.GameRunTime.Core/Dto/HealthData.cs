using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    public static class CapabilitiesData
    {
        public static Dictionary<string, object> Create(
            bool state,
            bool files,
            bool run = false,
            bool unlock = false,
            bool grid = false,
            bool progress = false,
            bool rules = false,
            bool pause = false,
            bool step = false,
            bool speed = false,
            bool screenshot = false,
            bool validate = false,
            bool gameTimeout = true)
        {
            return new Dictionary<string, object>
            {
                { "state", state },
                { "grid", grid },
                { "progress", progress },
                { "rules", rules },
                { "unlock", unlock },
                { "files", files },
                { "run", run },
                { "pause", pause },
                { "step", step },
                { "speed", speed },
                { "simulate", false },
                { "screenshot", screenshot },
                { "validate", validate },
                { "job_stop_reason", true },
                { "game_timeout", gameTimeout },
                { "docs_virtual", false }
            };
        }
    }

    public sealed class HealthData
    {
        public bool InGame { get; set; }

        public int ApiVersion { get; set; }

        public string PluginVersion { get; set; }

        public string GameBuild { get; set; }

        public string GameVersion { get; set; }

        public int Port { get; set; }

        public string SaveDir { get; set; }

        public string DocsDir { get; set; }

        public string Language { get; set; }

        public IDictionary<string, object> Capabilities { get; set; }

        public IList<WarningInfo> CompatWarnings { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "in_game", InGame },
                { "api_version", ApiVersion },
                { "plugin_version", PluginVersion },
                { "game_build", GameBuild },
                { "game_version", GameVersion },
                { "port", Port },
                { "save_dir", SaveDir },
                { "docs_dir", DocsDir },
                { "language", Language },
                { "capabilities", Capabilities ?? CapabilitiesData.Create(false, false) },
                { "compat_warnings", WarningList(CompatWarnings) }
            };
        }

        private static List<object> WarningList(IList<WarningInfo> warnings)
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
