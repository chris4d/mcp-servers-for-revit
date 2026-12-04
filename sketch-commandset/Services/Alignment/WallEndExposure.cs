using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using RevitMCPCommandSet.Utils.OffAxis;

namespace SketchCommandSet.Services.Alignment
{
    /// <summary>
    /// Decides whether a wall end is exposed. An end that meets another wall's endpoint (a room
    /// corner, or a wall split in two), butts into another wall's body (a T-join), or sits inside
    /// a column is buried by that neighbour, so its end cap is not a face a sketch edge can
    /// legitimately be aligned to.
    ///
    /// This mirrors RevitMCPCommandSet.Utils.OffAxis.WallEndAnalyzer (Pass C) rather than
    /// source-linking it: the two command sets are loaded side by side in Revit and must not
    /// define the same types, and Pass C's file depends on two further off-axis utilities. The
    /// three tests, their order and their tolerances are deliberately identical — keep them in
    /// step if either changes.
    ///
    /// Walls are bucketed into a coarse uniform grid so this stays linear-ish on models with
    /// thousands of walls instead of O(n^2) per query.
    /// </summary>
    internal class WallEndExposure
    {
        private const double CellFt = 8.0;
        private const double ParallelRejectDeg = 15.0;
        private const int MaxCellsPerAxis = 64;
        private const double RadToDeg = 180.0 / Math.PI;

        private class SegmentEntry
        {
            public int Id;
            public XYZ P0;
            public XYZ P1;
            public double HalfWidthFt;
            public double AngleDeg;
            public double LengthFt;
        }

        private class ColumnEntry
        {
            public int Id;
            public double MinX, MinY, MaxX, MaxY;
        }

        private readonly double _toleranceFt;
        private readonly List<SegmentEntry> _segments = new List<SegmentEntry>();
        private readonly Dictionary<long, List<int>> _buckets = new Dictionary<long, List<int>>();
        private readonly List<ColumnEntry> _columns = new List<ColumnEntry>();

        public WallEndExposure(Document document, double toleranceFt)
        {
            _toleranceFt = toleranceFt > 0.0 ? toleranceFt : 0.02;
            if (document == null) return;

            CollectWalls(document);
            CollectColumns(document);
        }

        /// <summary>True when nothing buries this end, so its end cap is a real exposed face.</summary>
        public bool IsExposed(XYZ point, int selfId, double selfAngleDeg)
        {
            return !IsConnected(point, selfId, selfAngleDeg);
        }

        private bool IsConnected(XYZ point, int selfId, double selfAngleDeg)
        {
            // 1. Endpoint coincidence: a corner, or one wall split into two.
            foreach (int index in CandidatesNear(point))
            {
                SegmentEntry other = _segments[index];
                if (other.Id == selfId) continue;
                if (point.DistanceTo(other.P0) <= _toleranceFt || point.DistanceTo(other.P1) <= _toleranceFt)
                    return true;
            }

            // 2. T-join: the end sits on another wall's face. Parallel neighbours are excluded -
            //    a wall running alongside another is touching, not joined, and it does not bury
            //    the end cap.
            foreach (int index in CandidatesNear(point))
            {
                SegmentEntry other = _segments[index];
                if (other.Id == selfId) continue;
                if (AngleDelta(other.AngleDeg, selfAngleDeg) <= ParallelRejectDeg) continue;

                double distance, parameter;
                DistanceToSegment(point, other, out distance, out parameter);
                if (distance > other.HalfWidthFt + _toleranceFt) continue;

                double slack = other.LengthFt > 1e-9 ? _toleranceFt / other.LengthFt : 0.0;
                if (parameter < -slack || parameter > 1.0 + slack) continue;
                return true;
            }

            // 3. Column: the end is inside a column's plan bounding box.
            foreach (ColumnEntry column in _columns)
            {
                if (point.X < column.MinX - _toleranceFt || point.X > column.MaxX + _toleranceFt) continue;
                if (point.Y < column.MinY - _toleranceFt || point.Y > column.MaxY + _toleranceFt) continue;
                return true;
            }

            return false;
        }

        private static void DistanceToSegment(XYZ point, SegmentEntry segment, out double distance, out double parameter)
        {
            double dx = segment.P1.X - segment.P0.X;
            double dy = segment.P1.Y - segment.P0.Y;
            double lengthSquared = dx * dx + dy * dy;

            if (lengthSquared < 1e-12)
            {
                distance = point.DistanceTo(segment.P0);
                parameter = 0.0;
                return;
            }

            parameter = ((point.X - segment.P0.X) * dx + (point.Y - segment.P0.Y) * dy) / lengthSquared;

            double clamped = parameter < 0.0 ? 0.0 : (parameter > 1.0 ? 1.0 : parameter);
            double cx = segment.P0.X + clamped * dx;
            double cy = segment.P0.Y + clamped * dy;
            double px = point.X - cx;
            double py = point.Y - cy;
            distance = Math.Sqrt(px * px + py * py);
        }

        private IEnumerable<int> CandidatesNear(XYZ point)
        {
            int cx = CellIndex(point.X);
            int cy = CellIndex(point.Y);

            for (int ix = cx - 1; ix <= cx + 1; ix++)
            {
                for (int iy = cy - 1; iy <= cy + 1; iy++)
                {
                    List<int> bucket;
                    if (!_buckets.TryGetValue(CellKey(ix, iy), out bucket)) continue;
                    for (int i = 0; i < bucket.Count; i++) yield return bucket[i];
                }
            }
        }

        private void CollectWalls(Document document)
        {
            var collector = new FilteredElementCollector(document)
                .OfClass(typeof(Wall))
                .WhereElementIsNotElementType();

            foreach (Element element in collector)
            {
                var wall = element as Wall;
                if (wall == null) continue;

                var line = (wall.Location as LocationCurve)?.Curve as Line;
                if (line == null) continue;

                XYZ p0 = line.GetEndPoint(0);
                XYZ p1 = line.GetEndPoint(1);
                double dx = p1.X - p0.X;
                double dy = p1.Y - p0.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-9) continue;

                double halfWidth = 0.25;
                try { halfWidth = Math.Max(0.05, wall.Width * 0.5); }
                catch { /* curtain and some in-place walls do not report Width */ }

                var entry = new SegmentEntry
                {
                    Id = wall.Id.GetIntValue(),
                    P0 = p0,
                    P1 = p1,
                    HalfWidthFt = halfWidth,
                    LengthFt = length,
                    AngleDeg = NormalizeAngle180(Math.Atan2(dy, dx) * RadToDeg)
                };

                int index = _segments.Count;
                _segments.Add(entry);
                Register(index, entry, halfWidth);
            }
        }

        private void Register(int index, SegmentEntry segment, double halfWidth)
        {
            double pad = halfWidth + _toleranceFt;

            int minX = CellIndex(Math.Min(segment.P0.X, segment.P1.X) - pad);
            int maxX = CellIndex(Math.Max(segment.P0.X, segment.P1.X) + pad);
            int minY = CellIndex(Math.Min(segment.P0.Y, segment.P1.Y) - pad);
            int maxY = CellIndex(Math.Max(segment.P0.Y, segment.P1.Y) + pad);

            if (maxX - minX > MaxCellsPerAxis) maxX = minX + MaxCellsPerAxis;
            if (maxY - minY > MaxCellsPerAxis) maxY = minY + MaxCellsPerAxis;

            for (int ix = minX; ix <= maxX; ix++)
            {
                for (int iy = minY; iy <= maxY; iy++)
                {
                    long key = CellKey(ix, iy);
                    List<int> bucket;
                    if (!_buckets.TryGetValue(key, out bucket))
                    {
                        bucket = new List<int>();
                        _buckets.Add(key, bucket);
                    }
                    bucket.Add(index);
                }
            }
        }

        private void CollectColumns(Document document)
        {
            var collector = new FilteredElementCollector(document)
                .OfClass(typeof(FamilyInstance))
                .WhereElementIsNotElementType();

            foreach (Element element in collector)
            {
                var instance = element as FamilyInstance;
                if (instance == null || instance.Category == null) continue;

                int categoryId = instance.Category.Id.GetIntValue();
                if (categoryId != (int)BuiltInCategory.OST_Columns
                    && categoryId != (int)BuiltInCategory.OST_StructuralColumns) continue;

                BoundingBoxXYZ box = null;
                try { box = instance.get_BoundingBox(null); }
                catch { /* no bbox in this view context */ }
                if (box == null || box.Min == null || box.Max == null) continue;

                _columns.Add(new ColumnEntry
                {
                    Id = instance.Id.GetIntValue(),
                    MinX = Math.Min(box.Min.X, box.Max.X),
                    MaxX = Math.Max(box.Min.X, box.Max.X),
                    MinY = Math.Min(box.Min.Y, box.Max.Y),
                    MaxY = Math.Max(box.Min.Y, box.Max.Y)
                });
            }
        }

        private static double NormalizeAngle180(double deg)
        {
            double a = deg % 360.0;
            if (a < 0.0) a += 360.0;
            return a > 180.0 ? a - 360.0 : a;
        }

        private static double AngleDelta(double aDeg, double bDeg)
        {
            double delta = Math.Abs(NormalizeAngle180(aDeg) - NormalizeAngle180(bDeg));
            return delta > 180.0 ? 360.0 - delta : delta;
        }

        private static int CellIndex(double value)
        {
            return (int)Math.Floor(value / CellFt);
        }

        private static long CellKey(int ix, int iy)
        {
            return ((long)(ix + 500000) << 32) | (uint)(iy + 500000);
        }
    }
}
