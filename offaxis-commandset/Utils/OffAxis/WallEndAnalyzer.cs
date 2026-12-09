using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RevitMCPCommandSet.Utils.OffAxis
{
    /// <summary>Which end of a wall is attached to something, and to what.</summary>
    public class WallEndAnalysis
    {
        public bool P0Connected { get; set; }
        public bool P1Connected { get; set; }
        public string P0Reason { get; set; }
        public string P1Reason { get; set; }

        public bool BothConnected { get { return P0Connected && P1Connected; } }
        public bool BothFree { get { return !P0Connected && !P1Connected; } }
    }

    /// <summary>
    /// Decides whether a wall end is attached to something else, so length quantization only ever
    /// moves an end that is free to move.
    ///
    /// Three tests, cheapest first:
    /// 1. <b>Endpoint coincidence</b> with another wall's endpoint (a corner, or a wall split in
    ///    two). This is the common case and it is exact after Revit's join cleanup.
    /// 2. <b>T-join</b>: the end sits on another wall's face, i.e. its location curve passes within
    ///    that wall's half width of the point and the point is inside that wall's span. Parallel
    ///    neighbours are excluded - a wall running alongside another wall is touching, not joined,
    ///    and its end can still slide.
    /// 3. <b>Column</b>: the end is inside a column's plan bounding box.
    ///
    /// <c>JoinGeometryUtils.GetJoinedElements</c> is deliberately not used: it reports joins
    /// anywhere along the wall rather than per end, so it cannot tell which end is free, and the
    /// geometric tests above are strictly more informative because they name the element.
    ///
    /// Walls are bucketed into a coarse uniform grid so this stays linear-ish on models with
    /// thousands of walls instead of O(n^2) per query.
    /// </summary>
    public class WallEndAnalyzer
    {
        private const double CellFt = 8.0;
        private const double ParallelRejectDeg = 15.0;
        private const int MaxCellsPerAxis = 64;

        private class SegmentEntry
        {
            public int Id;
            public XYZ P0;
            public XYZ P1;
            public double HalfWidthFt;
            public double AngleDeg;
            public double LengthFt;
            public double MinZ;
            public double MaxZ;
        }

        private class ColumnEntry
        {
            public int Id;
            public double MinX, MinY, MaxX, MaxY;
            public double MinZ, MaxZ;
        }

        private readonly double _toleranceFt;
        private readonly List<SegmentEntry> _segments = new List<SegmentEntry>();
        private readonly Dictionary<long, List<int>> _buckets = new Dictionary<long, List<int>>();
        private readonly List<ColumnEntry> _columns = new List<ColumnEntry>();

        public WallEndAnalyzer(Document document, double toleranceFt)
        {
            _toleranceFt = toleranceFt > 0.0 ? toleranceFt : 0.02;
            if (document == null) return;

            CollectWalls(document);
            CollectColumns(document);
        }

        public int WallCount { get { return _segments.Count; } }

        public int ColumnCount { get { return _columns.Count; } }

        public WallEndAnalysis Analyze(Wall wall)
        {
            var result = new WallEndAnalysis();
            if (wall == null) return result;

            var line = (wall.Location as LocationCurve)?.Curve as Line;
            if (line == null)
            {
                result.P0Reason = "no-line";
                result.P1Reason = "no-line";
                return result;
            }

            XYZ p0 = line.GetEndPoint(0);
            XYZ p1 = line.GetEndPoint(1);
            int selfId = wall.Id.GetIntValue();
            double angleDeg = LatticeMath.NormalizeAngle180(
                Math.Atan2(p1.Y - p0.Y, p1.X - p0.X) * OffAxisGeometryUtils.RadToDeg);

            string reason;
            double selfMinZ, selfMaxZ;
            GetZRange(wall, p0, p1, out selfMinZ, out selfMaxZ);

            result.P0Connected = IsConnected(selfId, p0, angleDeg, selfMinZ, selfMaxZ, out reason);
            result.P0Reason = reason;

            result.P1Connected = IsConnected(selfId, p1, angleDeg, selfMinZ, selfMaxZ, out reason);
            result.P1Reason = reason;

            return result;
        }

        /// <summary>
        /// Vertical extent of a wall. Without this the analyzer is plan-only, so a wall reads as
        /// connected to whatever sits directly above or below it - a PAVILION wall 354" above a
        /// BASEMENT wall is not restrained by it.
        /// </summary>
        private static void GetZRange(Wall wall, XYZ p0, XYZ p1, out double minZ, out double maxZ)
        {
            minZ = Math.Min(p0.Z, p1.Z);
            maxZ = Math.Max(p0.Z, p1.Z);

            try
            {
                BoundingBoxXYZ box = wall.get_BoundingBox(null);
                if (box != null && box.Min != null && box.Max != null)
                {
                    minZ = Math.Min(box.Min.Z, box.Max.Z);
                    maxZ = Math.Max(box.Min.Z, box.Max.Z);
                }
            }
            catch
            {
                // No bbox in this context; the location line's Z is the best available fallback.
            }
        }

        private bool ZOverlaps(double aMin, double aMax, double bMin, double bMax)
        {
            return aMin <= bMax + _toleranceFt && bMin <= aMax + _toleranceFt;
        }

        private bool IsConnected(int selfId, XYZ point, double selfAngleDeg, double selfMinZ, double selfMaxZ, out string reason)
        {
            reason = null;

            foreach (int index in CandidatesNear(point))
            {
                SegmentEntry other = _segments[index];
                if (other.Id == selfId) continue;
                if (!ZOverlaps(selfMinZ, selfMaxZ, other.MinZ, other.MaxZ)) continue;

                if (point.DistanceTo(other.P0) <= _toleranceFt || point.DistanceTo(other.P1) <= _toleranceFt)
                {
                    reason = "endpoint:" + other.Id;
                    return true;
                }
            }

            foreach (int index in CandidatesNear(point))
            {
                SegmentEntry other = _segments[index];
                if (other.Id == selfId) continue;
                if (!ZOverlaps(selfMinZ, selfMaxZ, other.MinZ, other.MaxZ)) continue;

                // Only a wall crossing this one can be a T-join; a parallel neighbour is touching,
                // not joined, and its face does not stop the end from sliding along it.
                if (LatticeMath.LineAngleDelta(other.AngleDeg, selfAngleDeg) <= ParallelRejectDeg) continue;

                double distance;
                double parameter;
                DistanceToSegment(point, other, out distance, out parameter);
                if (distance > other.HalfWidthFt + _toleranceFt) continue;

                double slack = other.LengthFt > 1e-9 ? _toleranceFt / other.LengthFt : 0.0;
                if (parameter < -slack || parameter > 1.0 + slack) continue;

                reason = "t-join:" + other.Id;
                return true;
            }

            foreach (ColumnEntry column in _columns)
            {
                if (!ZOverlaps(selfMinZ, selfMaxZ, column.MinZ, column.MaxZ)) continue;
                if (point.X < column.MinX - _toleranceFt || point.X > column.MaxX + _toleranceFt) continue;
                if (point.Y < column.MinY - _toleranceFt || point.Y > column.MaxY + _toleranceFt) continue;

                reason = "column:" + column.Id;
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
                try
                {
                    halfWidth = Math.Max(0.05, wall.Width * 0.5);
                }
                catch
                {
                    // Curtain and some in-place walls do not report Width; the default is fine
                    // for the T-join proximity test.
                }

                double minZ, maxZ;
                GetZRange(wall, p0, p1, out minZ, out maxZ);

                var entry = new SegmentEntry
                {
                    Id = wall.Id.GetIntValue(),
                    P0 = p0,
                    P1 = p1,
                    HalfWidthFt = halfWidth,
                    LengthFt = length,
                    MinZ = minZ,
                    MaxZ = maxZ,
                    AngleDeg = LatticeMath.NormalizeAngle180(Math.Atan2(dy, dx) * OffAxisGeometryUtils.RadToDeg)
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
                try
                {
                    box = instance.get_BoundingBox(null);
                }
                catch
                {
                    // No bbox in this view context; treat as unconstrained rather than failing.
                }

                if (box == null || box.Min == null || box.Max == null) continue;

                _columns.Add(new ColumnEntry
                {
                    Id = instance.Id.GetIntValue(),
                    MinX = Math.Min(box.Min.X, box.Max.X),
                    MaxX = Math.Max(box.Min.X, box.Max.X),
                    MinY = Math.Min(box.Min.Y, box.Max.Y),
                    MaxY = Math.Max(box.Min.Y, box.Max.Y),
                    MinZ = Math.Min(box.Min.Z, box.Max.Z),
                    MaxZ = Math.Max(box.Min.Z, box.Max.Z)
                });
            }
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
