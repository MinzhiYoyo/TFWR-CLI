using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TFWR.Cli.GameRunTime.Compat;
using TFWR.Cli.GameRunTime.Core.Dto;
using TFWR.Cli.GameRunTime.Core.Items;
using TFWR.Cli.GameRunTime.Core.State;

namespace TFWR.Cli.GameRunTime
{
    /// <summary>
    /// Reads a single consistent StateSnapshot. Capture must run while the
    /// game's lockSimulation object is held: on the simulation thread through
    /// SimThreadDispatcher, or on the main thread only as a paused/idle
    /// fallback when the Harmony hook is unavailable.
    /// </summary>
    public sealed class GameStateReader
    {
        private readonly ReflectionFacade _facade;

        public GameStateReader(ReflectionFacade facade)
        {
            if (facade == null)
            {
                throw new ArgumentNullException("facade");
            }

            _facade = facade;
        }

        public StateSnapshot Capture(object mainSim, bool rejectExecuting)
        {
            if (mainSim == null)
            {
                return null;
            }

            var lockObject = _facade.GetSimulationLock(mainSim);
            if (lockObject == null)
            {
                return null;
            }

            // The main-thread fallback must not block on lockSimulation while a
            // long simulation step is running. Check before taking the lock;
            // CaptureLocked repeats the check for the sim-thread / racing path.
            if (rejectExecuting && _facade.IsExecuting(mainSim) && !_facade.IsPaused(mainSim))
            {
                return null;
            }

            lock (lockObject)
            {
                return CaptureLocked(mainSim, rejectExecuting);
            }
        }

        private StateSnapshot CaptureLocked(object mainSim, bool rejectExecuting)
        {
            var simulation = _facade.GetSimulation(mainSim);
            if (simulation == null)
            {
                return new StateSnapshot
                {
                    InGame = false,
                    Simulating = false,
                    LastErrorSourceAvailable = _facade.CanReadLastError,
                    SnapshotAt = DateTimeOffset.Now
                };
            }

            var simulating = _facade.IsSimulating(mainSim);
            var executing = _facade.IsExecuting(mainSim);
            var paused = _facade.IsPaused(mainSim);

            if (rejectExecuting && executing && !paused)
            {
                return null;
            }

            var snapshot = new StateSnapshot
            {
                InGame = true,
                Simulating = simulating,
                Executing = executing,
                Paused = paused,
                LastErrorSourceAvailable = _facade.CanReadLastError,
                SnapshotAt = DateTimeOffset.Now
            };

            if (simulating)
            {
                return snapshot;
            }

            snapshot.HasError = _facade.HasError(simulation);

            var world = _facade.GetWorldSize(mainSim);
            if (world.HasValue)
            {
                snapshot.World = new WorldData { X = world.Value.x, Y = world.Value.y };
            }

            snapshot.Inventory = ReadInventory(mainSim);
            snapshot.Unlocks = ReadUnlocks(mainSim);
            snapshot.Keywords = ReadKeywords(mainSim);
            snapshot.Drones = ReadDrones(simulation);
            snapshot.Time = _facade.GetCurrentTimeSeconds(mainSim);
            snapshot.Speed = _facade.GetSpeedFactor(simulation);

            var activeWindow = _facade.GetActiveCodeWindow(mainSim);
            snapshot.CurrentFile = _facade.GetCodeWindowFileName(activeWindow);
            snapshot.LastError = ReadLastError(mainSim, activeWindow);
            snapshot.ErrorConfirmed = snapshot.LastError != null;
            return snapshot;
        }

        private IDictionary<string, int> ReadInventory(object mainSim)
        {
            var values = _facade.GetInventoryValues(mainSim);
            if (values == null)
            {
                return null;
            }

            return ItemAmounts.FromValues(values, _facade.GetItemName);
        }

        private IDictionary<string, int> ReadUnlocks(object mainSim)
        {
            var unlocks = _facade.GetUnlocks(mainSim);
            if (unlocks == null)
            {
                return null;
            }

            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (DictionaryEntry entry in unlocks)
            {
                var key = entry.Key as string;
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                int level;
                if (entry.Value is int)
                {
                    level = (int)entry.Value;
                }
                else
                {
                    try
                    {
                        level = Convert.ToInt32(entry.Value, CultureInfo.InvariantCulture);
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                }

                result[key] = level;
            }

            return result;
        }

        private IList<string> ReadKeywords(object mainSim)
        {
            var keywords = _facade.GetUnlockedKeywords(mainSim);
            if (keywords == null)
            {
                return null;
            }

            var result = new List<string>();
            foreach (var value in keywords)
            {
                var keyword = value as string;
                if (!string.IsNullOrEmpty(keyword))
                {
                    result.Add(keyword);
                }
            }

            return result;
        }

        private IList<DroneData> ReadDrones(object simulation)
        {
            var farm = _facade.GetFarm(simulation);
            var drones = _facade.GetDrones(farm);
            if (drones == null)
            {
                return null;
            }

            var result = new List<DroneData>();
            foreach (var drone in drones)
            {
                if (drone == null)
                {
                    continue;
                }

                int x;
                int y;
                int z;
                if (!_facade.GetDronePosition(drone, out x, out y, out z))
                {
                    continue;
                }

                var id = _facade.GetDroneId(drone);
                result.Add(new DroneData
                {
                    Id = id.HasValue
                        ? id.Value.ToString(CultureInfo.InvariantCulture)
                        : result.Count.ToString(CultureInfo.InvariantCulture),
                    X = x,
                    Y = y,
                    Z = z,
                    Hat = _facade.GetDroneHatName(drone),
                    State = _facade.GetDroneState(drone)
                });
            }

            return result;
        }

        private RuntimeErrorInfo ReadLastError(object mainSim, object activeWindow)
        {
            if (activeWindow != null)
            {
                var message = _facade.GetCodeWindowErrorString(activeWindow);
                if (!string.IsNullOrEmpty(message))
                {
                    return new RuntimeErrorInfo
                    {
                        Message = _facade.CleanErrorText(message.Trim()),
                        Line = null,
                        Column = null,
                        Stack = null
                    };
                }
            }

            var output = _facade.GetLoggerOutput(mainSim);
            if (string.IsNullOrEmpty(output))
            {
                return null;
            }

            return ParseLastLoggerError(output);
        }

        /// <summary>
        /// Error for a finished (paused) job. CodeWindow.errorString carries
        /// the message set by SetErrorMessage; Logger.output carries the stack
        /// written by Logger.LogError. Both sources are merged here.
        /// </summary>
        public RuntimeErrorInfo ReadJobError(object mainSim, object activeWindow)
        {
            RuntimeErrorInfo loggerError = null;
            var output = _facade.GetLoggerOutput(mainSim);
            if (!string.IsNullOrEmpty(output))
            {
                loggerError = ParseLastLoggerError(output);
            }

            var message = activeWindow == null
                ? null
                : _facade.GetCodeWindowErrorString(activeWindow);
            if (!string.IsNullOrEmpty(message))
            {
                return new RuntimeErrorInfo
                {
                    Message = _facade.CleanErrorText(message.Trim()),
                    Line = null,
                    Column = null,
                    Stack = loggerError == null ? null : loggerError.Stack
                };
            }

            return loggerError;
        }

        public RuntimeErrorInfo ParseLastLoggerError(string output)
        {
            var lines = output.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i];
                const string prefix = "Error: ";
                if (!line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var message = line.Substring(prefix.Length).Trim();
                if (message.Length == 0)
                {
                    continue;
                }

                var stack = new StringBuilder();
                for (var j = i + 1; j < lines.Length; j++)
                {
                    var next = lines[j];
                    if (next.Length > 0 && next.Trim('-').Length == 0)
                    {
                        break;
                    }

                    if (j == i + 1 && next.StartsWith("In: ", StringComparison.Ordinal))
                    {
                        next = next.Substring("In: ".Length);
                    }

                    if (stack.Length > 0)
                    {
                        stack.Append('\n');
                    }

                    stack.Append(next);
                }

                return new RuntimeErrorInfo
                {
                    Message = _facade.CleanErrorText(message),
                    Line = null,
                    Column = null,
                    Stack = stack.Length == 0 ? null : _facade.CleanErrorText(stack.ToString().Trim())
                };
            }

            return null;
        }
    }
}
