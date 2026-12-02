using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using RevitMCPCommandSet.Utils.OffAxis;
using SketchCommandSet.Geometry;

namespace SketchCommandSet.Services.Alignment
{
    /// <summary>A vertical planar wall face in world coordinates, cached once per run.</summary>
    public class WallFace
    {
        public int WallId { get; set; }
        public string WallTypeName { get; set; }
        public XYZ Point { get; set; }
        public XYZ Normal { get; set; }
        public XYZ WallDir { get; set; }
        public XYZ Start { get; set; }
        public XYZ End { get; set; }
        public double Width { get; set; }
        public BoundingBoxXYZ Bounds { get; set; }
    }

    /// <summary>
    /// Collects wall faces once, then intersects them with each sketch plane. Faces are the
    /// authoritative reference (compound structure, finish layers, location-line offsets), so
    /// nothing here assumes the location curve is the centreline.
    /// </summary>
    public class WallFaceCache
    {
        /// <summary>Verticality threshold for a face normal, in world Z.</summary>
        private const double VerticalTolerance = 1e-6;

        /// <summary>End caps run across the wall; long faces run along it.</summary>
        private const double AxisParallelTolerance = 0.999;

        /// <summary>Vertical slack when deciding whether a wall reaches the sketch plane.</summary>
        private const double PlaneZToleranceFt = 1.0;

        public List<WallFace> Faces { get; private set; } = new List<WallFace>();
        public int WallsConsidered { get; private set; }
        public int CurvedWallsSkipped { get; private set; }
        public int WallsWithoutFaces { get; private set; }

        public static WallFaceCache Build(Document document, ICollection<int> wallIds)
        {
            var cache = new WallFaceCache();

            var options = new Options
            {
                DetailLevel = ViewDetailLevel.Fine,
                ComputeReferences = false,
                IncludeNonVisibleObjects = false
            };

            var walls = new FilteredElementCollector(document)
                .OfClass(typeof(Wall))
                .WhereElementIsNotElementType()
                .Cast<Wall>();

            foreach (Wall wall in walls)
            {
                int id = wall.Id.GetIntValue();
                if (wallIds != null && wallIds.Count > 0 && !wallIds.Contains(id)) continue;

                cache.WallsConsidered++;

                WallKind kind;
                try { kind = wall.WallType.Kind; } catch { kind = WallKind.Basic; }
                if (kind == WallKind.Curtain || kind == WallKind.Stacked) continue;

                var location = wall.Location as LocationCurve;
                var axis = location != null ? location.Curve as Line : null;
                if (axis == null) { cache.CurvedWallsSkipped++; continue; }

                XYZ wallDir = Unit(axis.GetEndPoint(1) - axis.GetEndPoint(0));
                if (wallDir == null) { cache.CurvedWallsSkipped++; continue; }

                double width = 0.0;
                try { width = wall.Width; } catch { width = 0.0; }

                string typeName = ElementInfo.SafeTypeName(document, wall);
                BoundingBoxXYZ bounds = ElementInfo.SafeBounds(wall);

                GeometryElement geometry = null;
                try { geometry = wall.get_Geometry(options); } catch { geometry = null; }
                if (geometry == null) { cache.WallsWithoutFaces++; continue; }

                var seen = new HashSet<string>();
                int added = 0;

                foreach (GeometryObject obj in geometry)
                {
                    var solid = obj as Solid;
                    if (solid == null || solid.Faces.Size == 0) continue;

                    foreach (Face face in solid.Faces)
                    {
                        var planar = face as PlanarFace;
                        if (planar == null) continue;

                        XYZ normal = Unit(planar.FaceNormal);
                        if (normal == null) continue;
                        if (Math.Abs(normal.Z) > VerticalTolerance) continue;

                        XYZ faceDir = Unit(new XYZ(-normal.Y, normal.X, 0));
                        if (faceDir == null) continue;
                        if (Math.Abs(faceDir.DotProduct(wallDir)) < AxisParallelTolerance) continue;

                        // Coplanar duplicates come from multi-solid wall geometry; they are
                        // equivalent targets, so collapse them.
                        double offset = planar.Origin.DotProduct(normal);
                        string key = Math.Round(normal.X, 4) + "|" + Math.Round(normal.Y, 4)
                                   + "|" + Math.Round(offset, 4);
                        if (!seen.Add(key)) continue;

                        cache.Faces.Add(new WallFace
                        {
                            WallId = id,
                            WallTypeName = typeName,
                            Point = planar.Origin,
                            Normal = normal,
                            WallDir = wallDir,
                            Start = axis.GetEndPoint(0),
                            End = axis.GetEndPoint(1),
                            Width = width,
                            Bounds = bounds
                        });
                        added++;
                    }
                }

                if (added == 0) cache.WallsWithoutFaces++;
            }

            return cache;
        }

        /// <summary>
        /// Projects the cached faces onto the sketch plane as target lines. A face contributes at
        /// most one line: the intersection of its plane with the sketch plane.
        /// </summary>
        public List<TargetLine> IntersectWith(SketchContext context, double toleranceFt)
        {
            var targets = new List<TargetLine>();
            if (context == null || context.Plane == null) return targets;

            XYZ sketchNormal = context.Normal;
            if (sketchNormal == null) return targets;

            double sketchOffset = sketchNormal.DotProduct(context.Origin);

            for (int i = 0; i < Faces.Count; i++)
            {
                WallFace face = Faces[i];

                if (!BoundsOverlap(face.Bounds, context.Bounds, toleranceFt)) continue;
                if (!ReachesHost(face.Bounds, context.Bounds)) continue;

                double k = face.Normal.DotProduct(sketchNormal);
                double denominator = 1.0 - k * k;
                if (Math.Abs(denominator) < 1e-9) continue;

                // Closest point to the world origin on the intersection of the two planes.
                double f = face.Normal.DotProduct(face.Point);
                double b = (sketchOffset - f * k) / denominator;
                double a = f - b * k;
                XYZ point = face.Normal * a + sketchNormal * b;

                XYZ direction = Unit(face.Normal.CrossProduct(sketchNormal));
                if (direction == null) continue;

                Pt2 origin2 = context.To2D(point);
                Pt2? dirCandidate = Unit2(context.To2D(point + direction) - origin2);
                if (!dirCandidate.HasValue) continue;
                Pt2 dir2 = dirCandidate.Value;

                // The face runs past the location curve at joined corners; allow half a width.
                double half = face.Width * 0.5;
                XYZ from = face.Start - face.WallDir * half;
                XYZ to = face.End + face.WallDir * half;

                double t1 = (context.To2D(from) - origin2).Dot(dir2);
                double t2 = (context.To2D(to) - origin2).Dot(dir2);

                targets.Add(new TargetLine
                {
                    Origin = origin2,
                    Dir = dir2,
                    Normal = dir2.LeftNormal(),
                    ExtentMin = Math.Min(t1, t2),
                    ExtentMax = Math.Max(t1, t2),
                    SourceId = face.WallId,
                    SourceKind = "Wall",
                    Label = face.WallTypeName == null
                        ? "wall " + face.WallId
                        : "wall " + face.WallId + " (" + face.WallTypeName + ")"
                });
            }

            return targets;
        }

        private static bool BoundsOverlap(BoundingBoxXYZ a, BoundingBoxXYZ b, double margin)
        {
            if (a == null || b == null) return true;
            return a.Min.X - margin <= b.Max.X && a.Max.X + margin >= b.Min.X
                && a.Min.Y - margin <= b.Max.Y && a.Max.Y + margin >= b.Min.Y;
        }

        /// <summary>
        /// False when the wall's height range does not reach the host's. This deliberately uses the
        /// host's own bounding box, not the sketch plane: a floor's sketch plane can sit far from
        /// the slab it generates (observed at Z=0 for a slab at Z=63ft), and testing the sketch
        /// plane Z rejected every wall for such floors.
        /// </summary>
        private static bool ReachesHost(BoundingBoxXYZ wallBounds, BoundingBoxXYZ hostBounds)
        {
            if (wallBounds == null || hostBounds == null) return true;
            return wallBounds.Min.Z <= hostBounds.Max.Z + PlaneZToleranceFt
                && wallBounds.Max.Z >= hostBounds.Min.Z - PlaneZToleranceFt;
        }

        private static XYZ Unit(XYZ v)
        {
            double length = v.GetLength();
            if (length < 1e-9) return null;
            return new XYZ(v.X / length, v.Y / length, v.Z / length);
        }

        private static Pt2? Unit2(Pt2 v)
        {
            double length = v.Length;
            if (length < 1e-9) return null;
            return new Pt2(v.X / length, v.Y / length);
        }
    }
}
