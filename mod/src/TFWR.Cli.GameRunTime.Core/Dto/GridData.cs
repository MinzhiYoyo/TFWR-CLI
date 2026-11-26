using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    public sealed class GridRegion
    {
        public int X { get; set; }

        public int Y { get; set; }

        public int W { get; set; }

        public int H { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "x", X },
                { "y", Y },
                { "w", W },
                { "h", H }
            };
        }
    }

    public sealed class GridCell
    {
        public int X { get; set; }

        public int Y { get; set; }

        public string Entity { get; set; }

        public string Ground { get; set; }

        public double Water { get; set; }

        public double Depth { get; set; }

        public bool? Harvestable { get; set; }

        public double? Growth { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "x", X },
                { "y", Y },
                { "entity", Entity },
                { "ground", Ground },
                { "water", Water },
                { "depth", Depth },
                { "harvestable", Harvestable },
                { "growth", Growth }
            };
        }
    }

    public sealed class GridSummary
    {
        public IDictionary<string, int> Entities { get; set; }

        public IDictionary<string, int> Grounds { get; set; }

        public int Empty { get; set; }

        public double AvgWater { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "entities", IntegerMap(Entities) },
                { "grounds", IntegerMap(Grounds) },
                { "empty", Empty },
                { "avg_water", AvgWater }
            };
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
                if (pair.Key != null)
                {
                    result[pair.Key] = pair.Value;
                }
            }

            return result;
        }
    }

    /// <summary>
    /// GET /grid payload from documents/api.md section 6.4.
    /// Cells and summary are mutually exclusive: the inactive field stays
    /// JSON null instead of becoming an empty array or object.
    /// </summary>
    public sealed class GridData
    {
        public WorldData World { get; set; }

        public int Z { get; set; }

        public GridRegion Region { get; set; }

        public IList<GridCell> Cells { get; set; }

        public GridSummary Summary { get; set; }

        public int ReturnedCells { get; set; }

        public bool Truncated { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "world", World == null ? null : World.ToObject() },
                { "z", Z },
                { "region", Region == null ? null : Region.ToObject() },
                { "cells", CellObjects(Cells) },
                { "summary", Summary == null ? null : Summary.ToObject() },
                { "returned_cells", ReturnedCells },
                { "truncated", Truncated }
            };
        }

        private static List<object> CellObjects(IList<GridCell> cells)
        {
            if (cells == null)
            {
                return null;
            }

            var result = new List<object>(cells.Count);
            foreach (var cell in cells)
            {
                if (cell != null)
                {
                    result.Add(cell.ToObject());
                }
            }

            return result;
        }
    }
}
