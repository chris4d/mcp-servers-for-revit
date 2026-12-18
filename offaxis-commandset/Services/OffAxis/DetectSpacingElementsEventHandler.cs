using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCPCommandSet.Utils.OffAxis;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Services.OffAxis
{
    public class DetectSpacingElementsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        public int Limit { get; set; } = 50;

        /// <summary>
        /// Lattice step in inches. Must match the fixer's quantum, or the detector reports offsets
        /// against a different lattice than the fixer snaps to.
        /// </summary>
        public double QuantumInches { get; set; } = LatticeMath.DefaultQuantumInches;

        public object Result { get; private set; }

        public bool WaitForCompletion(int timeoutMilliseconds = 30000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        /// <summary>One audited wall or beam, including the reason it cannot be moved (if any).</summary>
        private class AuditRow
        {
            public int Id;
            public string Category;
            public string TypeName;
            public double P;
            public double Len;
            public double Ang;
            public bool InGroup;
            /// <summary>Null when movable; otherwise the skip reason.</summary>
            public string Exclude;
        }

        private struct GeoData
        {
            public double P;
            public double Lo;
            public double Hi;
            public double Len;
            public double Ang;
            public XYZ E0;
            public XYZ E1;
        }

        private static GeoData ComputeGeo(Line ln)
        {
            var p0 = ln.GetEndPoint(0);
            var p1 = ln.GetEndPoint(1);
            double dx = p1.X - p0.X, dy = p1.Y - p0.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);

            // Canonical axis: the normal (-uy, ux) must not depend on which way the curve was
            // drawn, or p flips sign and the lattice phase shifts by half a quantum. See
            // LatticeMath.CanonicalAxis for the failure this prevents.
            double ux, uy;
            LatticeMath.CanonicalAxis(dx, dy, out ux, out uy);

            double lo = Math.Min(p0.X * ux + p0.Y * uy, p1.X * ux + p1.Y * uy);
            double hi = Math.Max(p0.X * ux + p0.Y * uy, p1.X * ux + p1.Y * uy);
            double p = LatticeMath.NormalProjection(p0.X, p0.Y, p1.X, p1.Y);
            double ang = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            if (ang < 0) ang += 180.0;
            return new GeoData { P = p, Lo = lo, Hi = hi, Len = len, Ang = ang, E0 = p0, E1 = p1 };
        }

        private static double DirDiff(double a, double b)
        {
            double d = Math.Abs(a - b);
            if (d > 90.0) d = 180.0 - d;
            return d;
        }

        private static void Bump(Dictionary<string, int> counts, string key)
        {
            int current;
            counts.TryGetValue(key, out current);
            counts[key] = current + 1;
        }

        public void Execute(UIApplication app)
        {
            try
            {
                var document = app.ActiveUIDocument?.Document;
                if (document == null)
                {
                    Result = new { Error = "No active document" };
                    return;
                }

                double gridFt = LatticeMath.InchesToFeet(QuantumInches);
                double dirTolDeg = 0.1;
                double maxMoveIn = 1.0;
                double flagMovementIn = 0.5;
                double snapTolIn = LatticeMath.SnapToleranceInches;

                // ---- grids, grouped by direction family ------------------------------
                var gridRecs = new List<(int id, string name, double p, double ang)>();
                foreach (var g in new FilteredElementCollector(document).OfClass(typeof(Grid)).WhereElementIsNotElementType().Cast<Grid>())
                {
                    if (g.Curve is Line ln)
                    {
                        var geo = ComputeGeo(ln);
                        gridRecs.Add((g.Id.GetIntValue(), g.Name, geo.P, geo.Ang));
                    }
                }

                var gBins = new List<(double ang, List<(int id, string name, double p)> gs)>();
                foreach (var r in gridRecs)
                {
                    int binIdx = gBins.FindIndex(b => DirDiff(b.ang, r.ang) <= dirTolDeg);
                    if (binIdx < 0)
                    {
                        gBins.Add((r.ang, new List<(int id, string name, double p)> { (r.id, r.name, r.p) }));
                    }
                    else
                    {
                        gBins[binIdx].gs.Add((r.id, r.name, r.p));
                    }
                }

                // Datum report: the phase the fixer will use for each direction family, and how
                // far the family's grids disagree about it. Without this the caller cannot tell a
                // grid-anchored lattice from an absolute one - they differ by the phase, and a
                // result can look correct while measuring against the wrong lattice.
                var datumPerDirection = new List<object>();
                foreach (var bin in gBins)
                {
                    double phase0 = LatticeMath.PhaseOf(bin.gs[0].p, gridFt);
                    double spreadIn = 0;
                    var conflicts = new List<string>();
                    foreach (var gm in bin.gs)
                    {
                        double d = Math.Abs(LatticeMath.PhaseDistance(
                            LatticeMath.PhaseOf(gm.p, gridFt), phase0, gridFt)) * 12.0;
                        if (d > spreadIn) spreadIn = d;
                        if (d > LatticeMath.SnapToleranceInches) conflicts.Add(gm.name);
                    }

                    // A family whose grids genuinely disagree about the phase makes every residual
                    // measured against it ambiguous by that spread. Surface it instead of averaging
                    // it into a plausible-looking number. After canonicalization this should only
                    // fire on a real datum problem, not on curve orientation.
                    datumPerDirection.Add(new
                    {
                        AngleDeg = Math.Round(bin.ang, 4),
                        PhaseIn = Math.Round(LatticeMath.FeetToInches(phase0), 4),
                        MaxPhaseSpreadIn = Math.Round(spreadIn, 4),
                        DatumConflict = spreadIn > LatticeMath.SnapToleranceInches,
                        ConflictGrids = conflicts,
                        Grids = bin.gs.Select(gm => new { Id = gm.id, Name = gm.name }).ToList()
                    });
                }

                // ---- exclusion sets ---------------------------------------------------
                var dimConstrained = new HashSet<int>();
                foreach (var dim in new FilteredElementCollector(document).OfClass(typeof(Dimension)).WhereElementIsNotElementType().Cast<Dimension>())
                {
                    try
                    {
                        var refs = dim.References;
                        if (refs != null)
                        {
                            foreach (Reference r in refs)
                            {
                                if (r.ElementId != ElementId.InvalidElementId)
                                    dimConstrained.Add(r.ElementId.GetIntValue());
                            }
                        }
                    }
                    catch { }
                }

                var hostedIds = new HashSet<int>(new FilteredElementCollector(document)
                    .OfClass(typeof(FamilyInstance)).WhereElementIsNotElementType().Cast<FamilyInstance>()
                    .Where(fi => fi.Host != null && (fi.Category?.Id.GetIntValue() == (int)BuiltInCategory.OST_Doors || fi.Category?.Id.GetIntValue() == (int)BuiltInCategory.OST_Windows))
                    .Select(fi => fi.Host.Id.GetIntValue()));

                // ---- audit: every wall and beam, movable or not -----------------------
                var audited = new List<AuditRow>();

                foreach (var w in new FilteredElementCollector(document).OfClass(typeof(Wall)).WhereElementIsNotElementType().Cast<Wall>())
                {
                    var row = new AuditRow
                    {
                        Id = w.Id.GetIntValue(),
                        Category = "Wall",
                        TypeName = w.WallType?.Name ?? "?"
                    };

                    if (!(w.Location is LocationCurve lc) || !(lc.Curve is Line ln))
                    {
                        row.Exclude = "non-linear";
                        audited.Add(row);
                        continue;
                    }

                    if (w.WallType != null && w.WallType.Kind != WallKind.Basic)
                    {
                        row.Exclude = "not-basic-wall";
                        audited.Add(row);
                        continue;
                    }

                    var geo = ComputeGeo(ln);
                    row.P = geo.P;
                    row.Len = geo.Len;
                    row.Ang = geo.Ang;
                    row.InGroup = w.GroupId != ElementId.InvalidElementId;

                    if (w.Pinned) row.Exclude = "pinned";
                    else if (dimConstrained.Contains(row.Id)) row.Exclude = "dimension-constrained";
                    else if (hostedIds.Contains(row.Id)) row.Exclude = "hosted";
                    else if (ln.Length < 0.5) row.Exclude = "too-short";
                    else
                    {
                        try
                        {
                            var joined = JoinGeometryUtils.GetJoinedElements(document, w);
                            if (joined != null && joined.Count > 0) row.Exclude = "joined";
                        }
                        catch { }
                    }

                    audited.Add(row);
                }

                foreach (var fi in new FilteredElementCollector(document).OfClass(typeof(FamilyInstance)).WhereElementIsNotElementType().Cast<FamilyInstance>())
                {
                    if (fi.Category?.Id.GetIntValue() != (int)BuiltInCategory.OST_StructuralFraming) continue;

                    var row = new AuditRow
                    {
                        Id = fi.Id.GetIntValue(),
                        Category = "Beam",
                        TypeName = fi.Symbol?.Name ?? "?"
                    };

                    if (!(fi.Location is LocationCurve lc) || !(lc.Curve is Line ln))
                    {
                        row.Exclude = "non-linear";
                        audited.Add(row);
                        continue;
                    }

                    var geo = ComputeGeo(ln);
                    row.P = geo.P;
                    row.Len = geo.Len;
                    row.Ang = geo.Ang;
                    row.InGroup = fi.GroupId != ElementId.InvalidElementId;

                    if (fi.Pinned) row.Exclude = "pinned";
                    else if (dimConstrained.Contains(row.Id)) row.Exclude = "dimension-constrained";
                    else if (ln.Length < 0.5) row.Exclude = "too-short";

                    audited.Add(row);
                }

                // ---- measure ----------------------------------------------------------
                // The lattice is anchored at the grid line, so the phase comes from the grid's
                // own coordinate. Anchoring it at the element's offset from the grid (the old
                // form) is self-referential and always yields zero.
                var excludedByReason = new Dictionary<string, int>();
                var targets = new List<object>();
                var immovable = new List<object>();

                int measured = 0, onLattice = 0, offMovable = 0, offImmovable = 0, ambiguous = 0;
                int movableAudited = 0, overMaxMove = 0;

                foreach (var row in audited)
                {
                    if (row.Exclude == "non-linear" || row.Exclude == "not-basic-wall")
                    {
                        Bump(excludedByReason, row.Exclude);
                        continue;
                    }

                    var bin = gBins.FirstOrDefault(b => DirDiff(b.ang, row.Ang) <= dirTolDeg);
                    if (bin.gs == null || bin.gs.Count == 0)
                    {
                        Bump(excludedByReason, "no-grid-family");
                        continue;
                    }

                    measured++;

                    var nearest = bin.gs.OrderBy(g => Math.Abs(g.p - row.P)).First();
                    double phase = LatticeMath.PhaseOf(nearest.p, gridFt);
                    double deltaIn = LatticeMath.ResidualInches(row.P, phase, gridFt);
                    bool tie = LatticeMath.IsHalfQuantumTie(deltaIn, QuantumInches);

                    if (row.Exclude != null)
                    {
                        // Immovable. Counted whether or not it is on the lattice, so the reason
                        // breakdown reconciles against TotalScanned.
                        Bump(excludedByReason, row.Exclude);
                        if (Math.Abs(deltaIn) <= snapTolIn) continue;

                        offImmovable++;
                        if (tie) ambiguous++;
                        if (immovable.Count < Limit)
                        {
                            immovable.Add(new
                            {
                                ElementId = row.Id,
                                Category = row.Category,
                                TypeName = row.TypeName,
                                Reason = row.Exclude,
                                OffsetIn = Math.Round(deltaIn, 4),
                                Ambiguous = tie,
                                DatumGrid = nearest.name
                            });
                        }
                        continue;
                    }

                    movableAudited++;

                    if (Math.Abs(deltaIn) <= snapTolIn)
                    {
                        onLattice++;
                        continue;
                    }

                    if (tie) ambiguous++;
                    offMovable++;

                    if (Math.Abs(deltaIn) > maxMoveIn)
                    {
                        overMaxMove++;
                        Bump(excludedByReason, "exceeds-max-move");
                        if (immovable.Count < Limit)
                        {
                            immovable.Add(new
                            {
                                ElementId = row.Id,
                                Category = row.Category,
                                TypeName = row.TypeName,
                                Reason = "exceeds-max-move",
                                OffsetIn = Math.Round(deltaIn, 4),
                                Ambiguous = tie,
                                DatumGrid = nearest.name
                            });
                        }
                        continue;
                    }

                    targets.Add(new
                    {
                        ElementId = row.Id,
                        Category = row.Category,
                        TypeName = row.TypeName,
                        LengthFt = Math.Round(row.Len, 4),
                        AngleDeg = Math.Round(row.Ang, 4),
                        OffsetIn = Math.Round(deltaIn, 4),
                        Ambiguous = tie,
                        InGroup = row.InGroup,
                        DatumGrid = nearest.name,
                        LargeFix = Math.Abs(deltaIn) > flagMovementIn
                    });
                }

                var limitedTargets = targets.Take(Limit).ToList();

                Result = new
                {
                    QuantumInches = QuantumInches,
                    GridDirectionBins = gBins.Count,
                    DatumReport = new
                    {
                        Mode = "grid",
                        Note = "Lattice is anchored at the nearest grid line in each direction family; PhaseIn is that family's offset from an absolute multiple of the quantum.",
                        PerDirection = datumPerDirection
                    },
                    Denominators = new
                    {
                        WallsScanned = audited.Count(r => r.Category == "Wall"),
                        BeamsScanned = audited.Count(r => r.Category == "Beam"),
                        Scanned = audited.Count,
                        Measured = measured,
                        ExcludedTotal = excludedByReason.Values.Sum(),
                        Note = "Scanned = walls (basic + non-basic) + structural-framing beams. detect_length_elements scans walls only, so its WallsConsidered is lower by BeamsScanned. Non-linear (arc) and non-basic (curtain/stacked) walls are counted in Scanned but excluded from Measured."
                    },
                    TotalScanned = audited.Count,
                    Measured = measured,
                    MovableAudited = movableAudited,
                    OnLattice = onLattice,
                    OffLatticeMovable = offMovable,
                    OffLatticeImmovable = offImmovable,
                    OverMaxMove = overMaxMove,
                    Ambiguous = ambiguous,
                    ExcludedByReason = excludedByReason,
                    // Kept for callers of the previous shape.
                    TotalMovableAudited = movableAudited,
                    TotalOffLatticeFound = offMovable,
                    ReturnedCount = limitedTargets.Count,
                    Targets = limitedTargets,
                    ImmovableFindings = immovable
                };
            }
            catch (Exception ex)
            {
                Result = new { Error = ex.Message, StackTrace = ex.StackTrace };
            }
            finally
            {
                _resetEvent.Set();
            }
        }

        public string GetName() => "Detect Spacing Elements (Pass B)";
    }
}
