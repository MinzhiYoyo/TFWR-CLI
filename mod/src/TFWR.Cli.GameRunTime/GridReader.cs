using System;
using System.Collections.Generic;
using TFWR.Cli.GameRunTime.Compat;
using TFWR.Cli.GameRunTime.Core;
using TFWR.Cli.GameRunTime.Core.Dto;
using TFWR.Cli.GameRunTime.Core.Grid;

namespace TFWR.Cli.GameRunTime
{
    public sealed class GridReadResult
    {
        private GridReadResult()
        {
        }

        public bool Ok
        {
            get { return ErrorCode == null; }
        }

        public GridData Data { get; private set; }

        public string ErrorCode { get; private set; }

        public string ErrorMessage { get; private set; }

        public string Hint { get; private set; }

        public List<WarningInfo> Warnings { get; private set; }

        public static GridReadResult Success(GridData data, List<WarningInfo> warnings)
        {
            return new GridReadResult
            {
                Data = data,
                Warnings = warnings ?? new List<WarningInfo>()
            };
        }

        public static GridReadResult Failure(string code, string message, string hint = null)
        {
            return new GridReadResult
            {
                ErrorCode = code,
                ErrorMessage = message,
                Hint = hint
            };
        }
    }

    /// <summary>
    /// Captures GET /grid data from the same simulation moment. Capture must run
    /// while the game's lockSimulation object is held: on the simulation thread
    /// through SimThreadDispatcher, or on the main thread as a paused/idle
    /// fallback. The HTTP thread never touches Farm or GridManager.
    /// </summary>
    public sealed class GridReader
    {
        private readonly ReflectionFacade _facade;

        public GridReader(ReflectionFacade facade)
        {
            if (facade == null)
            {
                throw new ArgumentNullException("facade");
            }

            _facade = facade;
        }

        /// <summary>
        /// Returns null when the main-thread fallback must not block on the
        /// simulation lock because code is executing (the caller maps that to
        /// bridge_timeout, matching /state).
        /// </summary>
        public GridReadResult Capture(object mainSim, GridRequest request, bool rejectExecuting)
        {
            if (mainSim == null)
            {
                return GridReadResult.Failure(
                    "game_not_ready",
                    "The game is not in a loaded save. /grid is only available after gameplay has started.");
            }

            var lockObject = _facade.GetSimulationLock(mainSim);
            if (lockObject == null)
            {
                return GridReadResult.Failure(
                    "game_not_ready",
                    "The simulation is not ready yet.");
            }

            if (rejectExecuting && _facade.IsExecuting(mainSim) && !_facade.IsPaused(mainSim))
            {
                return null;
            }

            lock (lockObject)
            {
                return CaptureLocked(mainSim, request, rejectExecuting);
            }
        }

        private GridReadResult CaptureLocked(object mainSim, GridRequest request, bool rejectExecuting)
        {
            var simulation = _facade.GetSimulation(mainSim);
            if (simulation == null)
            {
                return GridReadResult.Failure(
                    "game_not_ready",
                    "The game is not in a loaded save. /grid is only available after gameplay has started.");
            }

            if (_facade.IsSimulating(mainSim))
            {
                return GridReadResult.Failure(
                    "game_not_ready",
                    "The game is simulating. The farm grid is only readable during normal gameplay.",
                    "Stop the simulation and retry.");
            }

            if (rejectExecuting && _facade.IsExecuting(mainSim) && !_facade.IsPaused(mainSim))
            {
                return null;
            }

            var farm = _facade.GetFarm(simulation);
            if (farm == null)
            {
                return GridReadResult.Failure(
                    "game_not_ready",
                    "The farm is not loaded yet.");
            }

            var grid = _facade.GetGridManager(farm);
            if (grid == null)
            {
                return GridReadResult.Failure(
                    "game_not_ready",
                    "The farm grid is not loaded yet.");
            }

            var world = _facade.GetGridWorldSize(grid);
            if (!world.HasValue)
            {
                return Unsupported("GridManager.WorldSize could not be read.");
            }

            var worldX = world.Value.x;
            var worldY = world.Value.y;
            if (worldX <= 0 || worldY <= 0)
            {
                return Unsupported(
                    "GridManager.WorldSize is invalid (" + worldX + "x" + worldY + ").");
            }

            var cells = _facade.GetGridCells(grid);
            if (cells == null)
            {
                return Unsupported("GridManager.cells could not be read.");
            }

            var worldCells = (long)worldX * worldY;
            if (cells.Length < worldCells)
            {
                return Unsupported(
                    "GridManager.cells is incomplete (" + cells.Length + " of " + worldCells + " cells).");
            }

            var requestedRegion = request == null ? null : request.Region;
            var maxCells = request == null ? GridRequest.DefaultMaxCells : request.MaxCells;
            if (maxCells < 1)
            {
                maxCells = 1;
            }
            else if (maxCells > GridRequest.HardMaxCells)
            {
                maxCells = GridRequest.HardMaxCells;
            }

            var summary = GridMapper.UseSummary(
                worldX,
                worldY,
                requestedRegion != null,
                request != null && request.Summary);
            var region = GridMapper.ResolveRegion(worldX, worldY, requestedRegion);
            var regionCells = (long)region.W * region.H;
            var readCount = summary ? regionCells : Math.Min(regionCells, maxCells);
            if (readCount > int.MaxValue)
            {
                return Unsupported("The requested grid region is too large to read.");
            }

            var snapshotCells = new GridSourceCell[(int)readCount];
            var groundFallbacks = 0;
            var entityNameFallbacks = 0;
            var waterFallbacks = 0;
            var depthFallbacks = 0;

            var index = 0;
            for (var y = region.Y; y < region.Y + region.H; y++)
            {
                for (var x = region.X; x < region.X + region.W; x++)
                {
                    if (index >= snapshotCells.Length)
                    {
                        break;
                    }

                    var gameCell = _facade.GetGridCell(cells, y * worldX + x);
                    if (gameCell == null)
                    {
                        return Unsupported(
                            "GridManager.cells has no value at " + x + "," + y + ".");
                    }

                    var entity = _facade.GetGridCellEntity(gameCell);
                    string entityId = null;
                    bool? harvestable = null;
                    double? growth = null;
                    if (entity != null)
                    {
                        entityId = _facade.GetEntityName(entity);
                        if (string.IsNullOrEmpty(entityId))
                        {
                            entityNameFallbacks++;
                        }

                        harvestable = _facade.GetEntityHarvestable(entity);
                        growth = _facade.GetEntityGrowth(entity);
                    }

                    var water = _facade.GetGridCellWater(gameCell);
                    if (!water.HasValue)
                    {
                        waterFallbacks++;
                    }

                    var depth = _facade.GetGridCellDepth(gameCell);
                    if (!depth.HasValue)
                    {
                        depthFallbacks++;
                    }

                    var ground = _facade.GetGridGroundName(grid, x, y);
                    if (string.IsNullOrEmpty(ground))
                    {
                        ground = GridMapper.UnknownGround;
                        groundFallbacks++;
                    }

                    snapshotCells[index++] = new GridSourceCell
                    {
                        Entity = entityId,
                        Ground = ground,
                        Water = water.HasValue ? water.Value : 0.0,
                        Depth = depth.HasValue ? depth.Value : 0,
                        Harvestable = harvestable,
                        Growth = growth
                    };
                }
            }

            var snapshot = new GridSnapshot(worldX, worldY, region, snapshotCells);
            var data = GridMapper.Build(
                worldX,
                worldY,
                requestedRegion,
                maxCells,
                request != null && request.Summary,
                snapshot);

            var warnings = new List<WarningInfo>();
            if (groundFallbacks > 0)
            {
                warnings.Add(new WarningInfo(
                    "grid_ground_unavailable",
                    "The ground data could not be read for " + groundFallbacks +
                    " cells; those cells report ground \"unknown\".",
                    new Dictionary<string, object> { { "cells", groundFallbacks } }));
            }

            if (entityNameFallbacks > 0)
            {
                warnings.Add(new WarningInfo(
                    "grid_entity_name_unavailable",
                    "Entity.objectSO.objectName could not be read for " + entityNameFallbacks +
                    " cells; those cells report entity null.",
                    new Dictionary<string, object> { { "cells", entityNameFallbacks } }));
            }

            if (waterFallbacks > 0)
            {
                warnings.Add(new WarningInfo(
                    "grid_water_unavailable",
                    "Cell.waterVolume could not be read for " + waterFallbacks +
                    " cells; water defaults to 0.0 for those cells.",
                    new Dictionary<string, object> { { "cells", waterFallbacks } }));
            }

            if (depthFallbacks > 0)
            {
                warnings.Add(new WarningInfo(
                    "grid_depth_unavailable",
                    "Cell.depth could not be read for " + depthFallbacks +
                    " cells; depth defaults to 0 for those cells.",
                    new Dictionary<string, object> { { "cells", depthFallbacks } }));
            }

            return GridReadResult.Success(data, warnings);
        }

        private static GridReadResult Unsupported(string message)
        {
            return GridReadResult.Failure(
                "unsupported",
                message,
                "Check compat_warnings in /health.");
        }
    }
}
