using System;
using System.Collections.Generic;
using TFWR.Cli.GameRunTime.Core.Dto;

namespace TFWR.Cli.GameRunTime.Core.State
{
    /// <summary>
    /// Plain snapshot of game state. The plugin fills it on the simulation
    /// thread (or the main thread while the game is paused); the mapper turns
    /// it into the public DTO without touching game objects.
    /// </summary>
    public sealed class StateSnapshot
    {
        public bool InGame { get; set; }

        public bool Simulating { get; set; }

        public bool Executing { get; set; }

        public bool Paused { get; set; }

        public bool HasError { get; set; }

        public bool ErrorConfirmed { get; set; }

        public bool LastErrorSourceAvailable { get; set; }

        public WorldData World { get; set; }

        public IList<DroneData> Drones { get; set; }

        public IDictionary<string, int> Inventory { get; set; }

        public IDictionary<string, int> Unlocks { get; set; }

        public IList<string> Keywords { get; set; }

        public double? Time { get; set; }

        public long? Tick { get; set; }

        public double? Speed { get; set; }

        public string CurrentFile { get; set; }

        public RuntimeErrorInfo LastError { get; set; }

        public string GameVersion { get; set; }

        public string PluginVersion { get; set; }

        public DateTimeOffset SnapshotAt { get; set; }
    }
}
