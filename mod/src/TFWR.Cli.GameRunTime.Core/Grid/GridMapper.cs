using System;
using System.Collections.Generic;
using TFWR.Cli.GameRunTime.Core.Dto;

namespace TFWR.Cli.GameRunTime.Core.Grid
{
    /// <summary>
    /// Plain cell values read from the game while the simulation lock is held.
    /// No Unity or game types are allowed here so the mapper stays unit-testable.
    /// </summary>
    public sealed class GridSourceCell
    {
        public string Entity { get; set; }

        public string Ground { get; set; }

        public double Water { get; set; }

        public int Depth { get; set; }

        public bool? Harvestable { get; set; }

        public double? Growth { get; set; }
    }

    public interface IGridCellSource
    {
        GridSourceCell GetCell(int x, int y);
    }

    /// <summary>
    /// Snapshot of one clipped grid region. Cells are stored row-major
    /// (y rows, x columns) and only for the region the mapper will read.
    /// </summary>
    public sealed class GridSnapshot : IGridCellSource
    {
        public GridSnapshot(int worldX, int worldY, GridRegion region, GridSourceCell[] cells)
        {
            WorldX = worldX;
            WorldY = worldY;
            Region = region ?? new GridRegion();
            Cells = cells ?? new GridSourceCell[0];
        }

        public int WorldX { get; private set; }

        public int WorldY { get; private set; }

        public GridRegion Region { get; private set; }

        public GridSourceCell[] Cells { get; private set; }

        public GridSourceCell GetCell(int x, int y)
        {
            var localX = x - Region.X;
            var localY = y - Region.Y;
            if (localX < 0 || localY < 0 || localX >= Region.W || localY >= Region.H)
            {
                return null;
            }

            var index = localY * Region.W + localX;
            return index >= 0 && index < Cells.Length ? Cells[index] : null;
        }
    }

    /// <summary>
    /// Pure grid mapping: clips the requested region to the world, decides
    /// between cells and summary, truncates to max_cells and aggregates the
    /// summary. See documents/api.md section 5.5.
    /// </summary>
    public static class GridMapper
    {
        public const int LargeWorldThreshold = 64;
        public const string UnknownGround = "unknown";

        public static bool UseSummary(
            int worldX,
            int worldY,
            bool hasRegion,
            bool summaryRequested)
        {
            if (summaryRequested)
            {
                return true;
            }

            return !hasRegion &&
                   (worldX > LargeWorldThreshold || worldY > LargeWorldThreshold);
        }

        /// <summary>
        /// Clips a requested region to the world bounds. Out-of-world parts are
        /// dropped, never wrapped. A null request means the whole world.
        /// </summary>
        public static GridRegion ResolveRegion(int worldX, int worldY, GridRegion requested)
        {
            var width = worldX < 0 ? 0 : worldX;
            var height = worldY < 0 ? 0 : worldY;

            if (requested == null)
            {
                return new GridRegion { X = 0, Y = 0, W = width, H = height };
            }

            var left = Clamp((long)requested.X, 0L, width);
            var top = Clamp((long)requested.Y, 0L, height);
            var right = Clamp((long)requested.X + (long)requested.W, 0L, width);
            var bottom = Clamp((long)requested.Y + (long)requested.H, 0L, height);
            if (right < left)
            {
                right = left;
            }

            if (bottom < top)
            {
                bottom = top;
            }

            return new GridRegion
            {
                X = (int)left,
                Y = (int)top,
                W = (int)(right - left),
                H = (int)(bottom - top)
            };
        }

        public static GridData Build(
            int worldX,
            int worldY,
            GridRegion requestedRegion,
            int maxCells,
            bool summaryRequested,
            IGridCellSource source)
        {
            if (source == null)
            {
                throw new ArgumentNullException("source");
            }

            if (maxCells < 1)
            {
                maxCells = 1;
            }
            else if (maxCells > GridRequest.HardMaxCells)
            {
                maxCells = GridRequest.HardMaxCells;
            }

            var hasRegion = requestedRegion != null;
            var region = ResolveRegion(worldX, worldY, requestedRegion);
            var summary = UseSummary(
                worldX < 0 ? 0 : worldX,
                worldY < 0 ? 0 : worldY,
                hasRegion,
                summaryRequested);

            var data = new GridData
            {
                World = new WorldData
                {
                    X = worldX < 0 ? 0 : worldX,
                    Y = worldY < 0 ? 0 : worldY
                },
                Z = 0,
                Region = region,
                ReturnedCells = 0,
                Truncated = false
            };

            if (summary)
            {
                data.Summary = BuildSummary(region, source);
                return data;
            }

            var total = (long)region.W * region.H;
            var take = (int)Math.Min(total, maxCells);
            var cells = new List<GridCell>(take);
            for (var y = region.Y; y < region.Y + region.H && cells.Count < take; y++)
            {
                for (var x = region.X; x < region.X + region.W && cells.Count < take; x++)
                {
                    cells.Add(MapCell(x, y, ReadCell(source, x, y)));
                }
            }

            data.Cells = cells;
            data.ReturnedCells = cells.Count;
            data.Truncated = total > cells.Count;
            return data;
        }

        private static GridSummary BuildSummary(GridRegion region, IGridCellSource source)
        {
            var entities = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var grounds = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var empty = 0;
            var waterSum = 0.0;
            var count = 0;

            for (var y = region.Y; y < region.Y + region.H; y++)
            {
                for (var x = region.X; x < region.X + region.W; x++)
                {
                    var cell = ReadCell(source, x, y);
                    var entity = EntityId(cell);
                    var ground = GroundId(cell);
                    if (entity == null)
                    {
                        empty++;
                    }
                    else
                    {
                        Increment(entities, entity);
                    }

                    Increment(grounds, ground);
                    waterSum += SanitizeWater(cell.Water);
                    count++;
                }
            }

            return new GridSummary
            {
                Entities = entities,
                Grounds = grounds,
                Empty = empty,
                AvgWater = count == 0 ? 0.0 : waterSum / count
            };
        }

        private static GridCell MapCell(int x, int y, GridSourceCell source)
        {
            var entity = EntityId(source);
            var growth = entity == null ? null : Growth(source.Growth);
            return new GridCell
            {
                X = x,
                Y = y,
                Entity = entity,
                Ground = GroundId(source),
                Water = SanitizeWater(source.Water),
                Depth = source.Depth,
                Harvestable = entity == null ? null : source.Harvestable,
                Growth = growth
            };
        }

        private static GridSourceCell ReadCell(IGridCellSource source, int x, int y)
        {
            return source.GetCell(x, y) ?? new GridSourceCell { Ground = UnknownGround };
        }

        private static string EntityId(GridSourceCell cell)
        {
            return string.IsNullOrEmpty(cell.Entity) ? null : cell.Entity;
        }

        private static string GroundId(GridSourceCell cell)
        {
            return string.IsNullOrEmpty(cell.Ground) ? UnknownGround : cell.Ground;
        }

        private static double SanitizeWater(double water)
        {
            return double.IsNaN(water) || double.IsInfinity(water) ? 0.0 : water;
        }

        private static double? Growth(double? growth)
        {
            if (!growth.HasValue)
            {
                return null;
            }

            var value = growth.Value;
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return null;
            }

            if (value < 0.0)
            {
                return 0.0;
            }

            if (value > 1.0)
            {
                return 1.0;
            }

            return value;
        }

        private static void Increment(IDictionary<string, int> counts, string key)
        {
            int value;
            counts[key] = counts.TryGetValue(key, out value) ? value + 1 : 1;
        }

        private static long Clamp(long value, long minimum, long maximum)
        {
            if (value < minimum)
            {
                return minimum;
            }

            return value > maximum ? maximum : value;
        }
    }
}
