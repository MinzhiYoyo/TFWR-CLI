using System;
using System.Collections.Generic;
using TFWR.Cli.GameRunTime.Core.Dto;

namespace TFWR.Cli.GameRunTime.Core.State
{
    public static class ExecutionStates
    {
        public const string Idle = "idle";
        public const string Running = "running";
        public const string Paused = "paused";
        public const string Simulating = "simulating";
        public const string Error = "error";
    }

    public sealed class StateResult
    {
        public StateResult(StateData data, List<WarningInfo> warnings)
        {
            Data = data;
            Warnings = warnings;
        }

        public StateData Data { get; private set; }

        public List<WarningInfo> Warnings { get; private set; }
    }

    /// <summary>
    /// Maps a plain snapshot to StateData and enforces the empty-value table
    /// from documents/api.md section 5.4. This type is pure so the
    /// menu, simulating and missing-value rules are covered by unit tests.
    /// </summary>
    public static class StateMapper
    {
        public static StateResult Build(StateSnapshot snapshot)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException("snapshot");
            }

            var warnings = new List<WarningInfo>();
            var data = new StateData
            {
                InGame = snapshot.InGame,
                Simulating = snapshot.Simulating,
                Execution = MapExecution(
                    snapshot.InGame,
                    snapshot.Simulating,
                    snapshot.Executing,
                    snapshot.Paused,
                    snapshot.HasError,
                    snapshot.ErrorConfirmed),
                GameVersion = snapshot.GameVersion,
                PluginVersion = snapshot.PluginVersion,
                SnapshotAt = snapshot.SnapshotAt
            };

            if (string.IsNullOrEmpty(snapshot.GameVersion))
            {
                AddWarning(
                    warnings,
                    "game_version_unavailable",
                    "Application.version was empty; game_version is null.");
            }

            if (!snapshot.InGame || snapshot.Simulating)
            {
                ApplyEmptyValues(data);
                return new StateResult(data, warnings);
            }

            if (snapshot.World == null)
            {
                AddWarning(warnings, "world_unavailable", "The world size could not be read.");
            }
            else
            {
                data.World = snapshot.World;
            }

            data.Drones = CopyDrones(snapshot.Drones);
            if (snapshot.Drones == null)
            {
                AddWarning(warnings, "drones_unavailable", "The drone list could not be read; drones is empty.");
            }

            data.Inventory = CopyIntegerMap(snapshot.Inventory);
            if (snapshot.Inventory == null)
            {
                AddWarning(warnings, "inventory_unavailable", "The inventory could not be read; inventory is empty.");
            }

            data.Unlocks = CopyIntegerMap(snapshot.Unlocks);
            if (snapshot.Unlocks == null)
            {
                AddWarning(warnings, "unlocks_unavailable", "The unlock map could not be read; unlocks is empty.");
            }

            data.Keywords = CopySortedStrings(snapshot.Keywords);
            if (snapshot.Keywords == null)
            {
                AddWarning(warnings, "keywords_unavailable", "Unlocked keywords could not be read; keywords is empty.");
            }

            data.Time = snapshot.Time;
            if (!IsFinite(snapshot.Time))
            {
                data.Time = null;
                AddWarning(warnings, "time_unavailable", "The current simulation time could not be read.");
            }

            data.Tick = snapshot.Tick;
            if (!snapshot.Tick.HasValue)
            {
                AddWarning(warnings, "tick_unavailable", "This game build exposes no tick counter; tick is null.");
            }

            if (IsPositiveFinite(snapshot.Speed))
            {
                data.Speed = snapshot.Speed.Value;
            }
            else
            {
                data.Speed = 1.0;
                AddWarning(
                    warnings,
                    "speed_unavailable",
                    "The simulation speed could not be read; speed defaults to 1.0.");
            }

            data.CurrentFile = snapshot.CurrentFile;
            data.LastError = snapshot.LastError;
            if (snapshot.LastError == null && !snapshot.LastErrorSourceAvailable)
            {
                AddWarning(warnings, "last_error_unavailable", "The last runtime error source could not be read.");
            }

            return new StateResult(data, warnings);
        }

        public static string MapExecution(
            bool inGame,
            bool simulating,
            bool executing,
            bool paused,
            bool hasError,
            bool errorConfirmed)
        {
            if (simulating)
            {
                return ExecutionStates.Simulating;
            }

            if (!inGame)
            {
                return ExecutionStates.Idle;
            }

            if (executing)
            {
                return paused ? ExecutionStates.Paused : ExecutionStates.Running;
            }

            if (hasError && errorConfirmed)
            {
                return ExecutionStates.Error;
            }

            return ExecutionStates.Idle;
        }

        private static void ApplyEmptyValues(StateData data)
        {
            data.World = null;
            data.Drones = new List<DroneData>();
            data.Inventory = new Dictionary<string, int>(StringComparer.Ordinal);
            data.Unlocks = new Dictionary<string, int>(StringComparer.Ordinal);
            data.Keywords = new List<string>();
            data.Time = null;
            data.Tick = null;
            data.Speed = 1.0;
            data.CurrentFile = null;
            data.LastError = null;
        }

        private static IList<DroneData> CopyDrones(IList<DroneData> drones)
        {
            var result = new List<DroneData>();
            if (drones == null)
            {
                return result;
            }

            foreach (var drone in drones)
            {
                if (drone != null)
                {
                    result.Add(drone);
                }
            }

            return result;
        }

        private static IDictionary<string, int> CopyIntegerMap(IDictionary<string, int> values)
        {
            var result = new SortedDictionary<string, int>(StringComparer.Ordinal);
            if (values == null)
            {
                return result;
            }

            foreach (var pair in values)
            {
                if (pair.Key != null)
                {
                    result[pair.Key] = pair.Value;
                }
            }

            return result;
        }

        private static IList<string> CopySortedStrings(IList<string> values)
        {
            var result = new List<string>();
            if (values == null)
            {
                return result;
            }

            foreach (var value in values)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    result.Add(value);
                }
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        private static bool IsFinite(double? value)
        {
            return value.HasValue &&
                   !double.IsNaN(value.Value) &&
                   !double.IsInfinity(value.Value);
        }

        private static bool IsPositiveFinite(double? value)
        {
            return IsFinite(value) && value.Value > 0.0;
        }

        private static void AddWarning(List<WarningInfo> warnings, string code, string message)
        {
            foreach (var warning in warnings)
            {
                if (string.Equals(warning.Code, code, StringComparison.Ordinal))
                {
                    return;
                }
            }

            warnings.Add(new WarningInfo(code, message));
        }
    }
}
