using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    public sealed class WorldData
    {
        public int X { get; set; }

        public int Y { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "x", X },
                { "y", Y }
            };
        }
    }

    public sealed class DroneData
    {
        public string Id { get; set; }

        public int X { get; set; }

        public int Y { get; set; }

        public int Z { get; set; }

        public string Hat { get; set; }

        public string State { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "x", X },
                { "y", Y },
                { "z", Z },
                { "hat", Hat },
                { "state", State }
            };
        }
    }

    public sealed class RuntimeErrorInfo
    {
        public string Message { get; set; }

        public int? Line { get; set; }

        public int? Column { get; set; }

        public string Stack { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "message", Message },
                { "line", Line },
                { "column", Column },
                { "stack", Stack }
            };
        }
    }

    public sealed class StateData
    {
        public bool InGame { get; set; }

        public bool Simulating { get; set; }

        public string Execution { get; set; }

        public WorldData World { get; set; }

        public IList<DroneData> Drones { get; set; }

        public IDictionary<string, int> Inventory { get; set; }

        public IDictionary<string, int> Unlocks { get; set; }

        public IList<string> Keywords { get; set; }

        public double? Time { get; set; }

        public long? Tick { get; set; }

        public double Speed { get; set; }

        public string CurrentFile { get; set; }

        public RuntimeErrorInfo LastError { get; set; }

        public string GameVersion { get; set; }

        public string PluginVersion { get; set; }

        public DateTimeOffset SnapshotAt { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "in_game", InGame },
                { "simulating", Simulating },
                { "execution", Execution },
                { "world", World == null ? null : World.ToObject() },
                { "drones", DroneObjects(Drones) },
                { "inventory", IntegerMap(Inventory) },
                { "unlocks", IntegerMap(Unlocks) },
                { "keywords", StringList(Keywords) },
                { "time", Time },
                { "tick", Tick },
                { "speed", Speed },
                { "current_file", CurrentFile },
                { "last_error", LastError == null ? null : LastError.ToObject() },
                { "game_version", GameVersion },
                { "plugin_version", PluginVersion },
                { "snapshot_at", SnapshotAt }
            };
        }

        private static List<object> DroneObjects(IList<DroneData> drones)
        {
            var result = new List<object>();
            if (drones == null)
            {
                return result;
            }

            foreach (var drone in drones)
            {
                if (drone != null)
                {
                    result.Add(drone.ToObject());
                }
            }

            return result;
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
}
