using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitMCPCommandSet.Utils.OffAxis
{
    /// <summary>
    /// One grid line reduced to what a lattice needs: a direction, a point on it, and a name.
    /// Multi-segment and non-linear grids are not usable as datums and are counted as skipped
    /// by <see cref="GridDatumResolver"/> rather than silently ignored.
    /// </summary>
    public class GridMember
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public XYZ Origin { get; set; }
        public XYZ Direction { get; set; }
        public double AngleDeg { get; set; }
    }

    /// <summary>Grids sharing a direction within tolerance: one lattice family.</summary>
    public class GridFamily
    {
        public double AngleDeg { get; set; }
        public List<GridMember> Members { get; set; } = new List<GridMember>();
        public int MemberCount { get { return Members.Count; } }
    }

    /// <summary>
    /// Outcome of resolving the along-axis lattice datum for one wall.
    ///
    /// <see cref="PhaseFt"/> is the lattice phase in the *canonical axis* frame (see
    /// <see cref="GridDatumResolver.Project"/>), which is what makes it comparable across every
    /// wall in the family. <see cref="PhaseSpreadIn"/> and <see cref="ConflictGridIds"/> expose a
    /// grid family that is not internally consistent - the condition that let the old Pass B
    /// report "on lattice" while the model as a whole was not.
    /// </summary>
    public class GridDatumResult
    {
        public bool Resolved { get; set; }
        public string Reason { get; set; }

        public double AxisAngleDeg { get; set; }
        public int DatumGridId { get; set; }
        public string DatumGridName { get; set; }
        public double PhaseFt { get; set; }

        public double FamilyAngleDeg { get; set; }
        public int MemberCount { get; set; }
        public double PhaseSpreadIn { get; set; }
        public List<int> ConflictGridIds { get; set; } = new List<int>();
    }

    /// <summary>
    /// Resolves which grid anchors the along-axis (Pass C) lattice for a wall.
    ///
    /// Pass B needs the grid family <em>parallel</em> to a wall (a line of constant perpendicular
    /// offset). Pass C needs the family <em>perpendicular</em> to it: the grids the wall runs
    /// between, which are the lines of constant position along the wall. In an orthogonal model
    /// that means grid 1 anchors every X-running wall and grid A every Y-running wall.
    ///
    /// Two deliberate rules, both from revit-mcp-tool-findings.md:
    /// 1. The coordinate frame is the wall's <em>canonical</em> axis (nearest 45 degree
    ///    representative), never the wall's own curve direction. A wall drawn 0-to-180 and one
    ///    drawn 180-to-0 therefore share one lattice instead of mirroring it.
    /// 2. No silent per-wall fallback. If no perpendicular grid family exists the result is
    ///    unresolved with a reason, and the caller skips the wall. Deriving a phase from each
    ///    wall's own neighbours is exactly the defect that made Pass B untrustworthy.
    /// </summary>
    public class GridDatumResolver
    {
        private const double PerpendicularToleranceDeg = 0.1;
        private const double StandardNameToleranceDeg = 0.01;

        private readonly List<GridMember> _members = new List<GridMember>();

        public GridDatumResolver(Document document, double angleToleranceDeg = PerpendicularToleranceDeg)
        {
            AngleToleranceDeg = angleToleranceDeg;

            if (document == null) return;

            var collector = new FilteredElementCollector(document)
                .OfClass(typeof(Grid))
                .WhereElementIsNotElementType();

            foreach (Element element in collector)
            {
                var grid = element as Grid;
                if (grid == null) continue;

                try
                {
                    var line = grid.Curve as Line;
                    if (line == null) { SkippedGrids++; continue; }

                    XYZ p0 = line.GetEndPoint(0);
                    XYZ p1 = line.GetEndPoint(1);
                    double dx = p1.X - p0.X;
                    double dy = p1.Y - p0.Y;
                    double length = Math.Sqrt(dx * dx + dy * dy);
                    if (length < 1e-9) { SkippedGrids++; continue; }

                    _members.Add(new GridMember
                    {
                        Id = grid.Id.GetIntValue(),
                        Name = grid.Name,
                        Origin = p0,
                        Direction = new XYZ(dx / length, dy / length, 0.0),
                        AngleDeg = LatticeMath.NormalizeAngle180(Math.Atan2(dy, dx) * OffAxisGeometryUtils.RadToDeg)
                    });
                }
                catch
                {
                    // Grid.Curve can throw for multi-segment grids; they are not usable as a
                    // single-line datum, so count and move on.
                    SkippedGrids++;
                }
            }

            Families = BuildFamilies();
        }

        public double AngleToleranceDeg { get; private set; }

        public int SkippedGrids { get; private set; }

        public IReadOnlyList<GridFamily> Families { get; private set; }

        /// <summary>Projection of a point onto the canonical axis, in feet.</summary>
        public static double Project(XYZ point, double axisAngleDeg)
        {
            double ax, ay;
            AxisComponents(axisAngleDeg, out ax, out ay);
            return point.X * ax + point.Y * ay;
        }

        /// <summary>Unit vector of the canonical axis, in the XY plane.</summary>
        public static XYZ AxisVector(double axisAngleDeg)
        {
            double ax, ay;
            AxisComponents(axisAngleDeg, out ax, out ay);
            return new XYZ(ax, ay, 0.0);
        }

        /// <summary>
        /// Resolves the lattice phase for <paramref name="wall"/>. <paramref name="datumGridName"/>
        /// forces a specific grid; otherwise the SMS standard datum for the axis is preferred
        /// (grid 1 for X-running walls, grid A for Y-running walls), falling back to the grid
        /// nearest the wall midpoint.
        /// </summary>
        public GridDatumResult ResolveAlong(Line wall, string datumGridName, double quantumFt)
        {
            var result = new GridDatumResult();

            XYZ p0 = wall.GetEndPoint(0);
            XYZ p1 = wall.GetEndPoint(1);
            double wallAngle = LatticeMath.NormalizeAngle180(
                Math.Atan2(p1.Y - p0.Y, p1.X - p0.X) * OffAxisGeometryUtils.RadToDeg);

            double axisAngle = LatticeMath.SnapAxisAngleDeg(wallAngle);
            result.AxisAngleDeg = axisAngle;

            var candidates = _members
                .Where(m => LatticeMath.IsPerpendicular(m.AngleDeg, axisAngle, AngleToleranceDeg))
                .ToList();

            if (candidates.Count == 0)
            {
                result.Reason = "no-perpendicular-grid";
                return result;
            }

            GridMember datum = null;

            if (!string.IsNullOrWhiteSpace(datumGridName))
            {
                string wanted = datumGridName.Trim();
                datum = candidates.FirstOrDefault(m => string.Equals((m.Name ?? string.Empty).Trim(), wanted, StringComparison.OrdinalIgnoreCase));
                if (datum == null)
                {
                    result.Reason = "datum-grid-not-perpendicular";
                    return result;
                }
            }
            else
            {
                string standard = StandardDatumName(axisAngle);
                if (standard != null)
                {
                    datum = candidates.FirstOrDefault(m => string.Equals((m.Name ?? string.Empty).Trim(), standard, StringComparison.OrdinalIgnoreCase));
                }

                if (datum == null)
                {
                    XYZ midpoint = wall.Evaluate(0.5, true);
                    double midAxis = Project(midpoint, axisAngle);
                    datum = candidates
                        .OrderBy(m => Math.Abs(AxisCoordinateOf(m, p0, p1, axisAngle) - midAxis))
                        .ThenBy(m => m.Id)
                        .First();
                }
            }

            double datumCoordinate = AxisCoordinateOf(datum, p0, p1, axisAngle);
            double phase = LatticeMath.PhaseOf(datumCoordinate, quantumFt);

            double spreadFt = 0.0;
            var conflicts = new List<int>();
            double conflictThresholdFt = LatticeMath.InchesToFeet(LatticeMath.SnapToleranceInches);

            foreach (GridMember member in candidates)
            {
                double coordinate = AxisCoordinateOf(member, p0, p1, axisAngle);
                double memberPhase = LatticeMath.PhaseOf(coordinate, quantumFt);
                double distance = Math.Abs(LatticeMath.PhaseDistance(memberPhase, phase, quantumFt));
                if (distance > spreadFt) spreadFt = distance;
                if (distance > conflictThresholdFt) conflicts.Add(member.Id);
            }

            result.Resolved = true;
            result.AxisAngleDeg = axisAngle;
            result.DatumGridId = datum.Id;
            result.DatumGridName = datum.Name;
            result.PhaseFt = phase;
            result.FamilyAngleDeg = datum.AngleDeg;
            result.MemberCount = candidates.Count;
            result.PhaseSpreadIn = LatticeMath.FeetToInches(spreadFt);
            result.ConflictGridIds = conflicts;
            return result;
        }

        /// <summary>
        /// Position of a grid measured on the wall's canonical axis. The grid line is
        /// intersected with the wall's infinite supporting line first, so the value is exact for
        /// this wall even when the grid is a few hundredths of a degree off perpendicular; a
        /// naive projection of the grid's start point would smear by the grid's length.
        /// </summary>
        private static double AxisCoordinateOf(GridMember member, XYZ wallP0, XYZ wallP1, double axisAngleDeg)
        {
            XYZ wallDirection = wallP1 - wallP0;
            XYZ hit = OffAxisGeometryUtils.IntersectRays2D(wallP0, wallDirection, member.Origin, member.Direction);
            return Project(hit ?? member.Origin, axisAngleDeg);
        }

        /// <summary>
        /// SMS standard datum per axis: grid 1 for walls running along X (so the perpendicular
        /// family is the vertical grids), grid A for walls running along Y.
        /// </summary>
        private static string StandardDatumName(double axisAngleDeg)
        {
            if (LatticeMath.LineAngleDelta(axisAngleDeg, 0.0) <= StandardNameToleranceDeg) return "1";
            if (LatticeMath.LineAngleDelta(axisAngleDeg, 90.0) <= StandardNameToleranceDeg) return "A";
            return null;
        }

        private List<GridFamily> BuildFamilies()
        {
            var families = new List<GridFamily>();

            foreach (GridMember member in _members)
            {
                GridFamily family = families.FirstOrDefault(f => LatticeMath.LineAngleDelta(f.AngleDeg, member.AngleDeg) <= AngleToleranceDeg);
                if (family == null)
                {
                    family = new GridFamily { AngleDeg = member.AngleDeg };
                    families.Add(family);
                }
                family.Members.Add(member);
            }

            return families;
        }

        private static void AxisComponents(double axisAngleDeg, out double ax, out double ay)
        {
            double rad = axisAngleDeg * OffAxisGeometryUtils.DegToRad;
            ax = Math.Cos(rad);
            ay = Math.Sin(rad);

            // Snap the trig dust so axis-aligned walls project exactly onto X or Y.
            if (Math.Abs(ax) < 1e-12) ax = 0.0;
            if (Math.Abs(ay) < 1e-12) ay = 0.0;
        }
    }
}
