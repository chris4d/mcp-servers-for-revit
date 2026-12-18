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
    public class FixSpacingElementsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        public List<int> TargetIds { get; set; } = new List<int>();
        public double MaxMoveInches { get; set; } = 1.0;
        public bool PreviewOnly { get; set; } = false;

        /// <summary>
        /// Lattice step in inches. Defaults to 1/4", the spacing the grids are drawn on, but it is
        /// a request parameter so a project can regularize onto 1/8", 1/2", 1", or any other step
        /// without a rebuild.
        /// </summary>
        public double QuantumInches { get; set; } = LatticeMath.DefaultQuantumInches;

        /// <summary>
        /// Rounding direction. <see cref="LatticeRounding.Nearest"/> reports half-quantum ties as
        /// ambiguous instead of choosing; <see cref="LatticeRounding.Lower"/>/<see cref="LatticeRounding.Upper"/>
        /// resolve them deterministically. The direction is measured along the canonical normal
        /// (<see cref="LatticeMath.CanonicalAxis"/>), so it is consistent for every parallel wall
        /// but does not correspond to a fixed world axis - a wall drawn top-to-bottom has its
        /// "upper" direction in -X.
        /// </summary>
        public LatticeRounding Rounding { get; set; } = LatticeRounding.Nearest;

        public object Result { get; private set; }

        public bool WaitForCompletion(int timeoutMilliseconds = 60000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        private struct Geo2D
        {
            public double P;
            public double Ang;
            public double Ux;
            public double Uy;
        }

        /// <summary>The grid that anchors the lattice for one element, or null when none matches.</summary>
        private struct Datum
        {
            public double PhaseFt;
            public string GridName;
        }

        private static Geo2D ComputeG2(XYZ a, XYZ b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);

            // Canonical axis: the same orientation-free normal as the detector. If the fixer and
            // the detector disagree about which way the normal points, the fixer snaps to a
            // lattice the audit never measured.
            double ux, uy;
            LatticeMath.CanonicalAxis(dx, dy, out ux, out uy);

            double pp = LatticeMath.NormalProjection(a.X, a.Y, b.X, b.Y);
            double ang = Math.Atan2(dy, dx) * OffAxisGeometryUtils.RadToDeg;
            if (ang < 0) ang += 180.0;
            return new Geo2D { P = pp, Ang = ang, Ux = ux, Uy = uy };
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

                if (document.IsReadOnlyFile || document.IsReadOnly || document.IsLinked)
                {
                    Result = new { Error = "Document is read-only or linked" };
                    return;
                }

                double gridFt = LatticeMath.InchesToFeet(QuantumInches);
                double dirTolDeg = 0.1;
                double snapEpsIn = LatticeMath.SnapToleranceInches;

                var gridRecs = new List<(int id, string name, double p, double ang)>();
                foreach (var gr in new FilteredElementCollector(document).OfClass(typeof(Grid)).WhereElementIsNotElementType().Cast<Grid>())
                {
                    if (gr.Curve is Line lx)
                    {
                        var qx = ComputeG2(lx.GetEndPoint(0), lx.GetEndPoint(1));
                        gridRecs.Add((gr.Id.GetIntValue(), gr.Name, qx.P, qx.Ang));
                    }
                }

                Datum GetDatum(double pp, double aa)
                {
                    var cand = gridRecs.Where(gm =>
                    {
                        double dd = Math.Abs(gm.ang - aa);
                        if (dd > 90.0) dd = 180.0 - dd;
                        return dd <= dirTolDeg;
                    }).ToList();
                    if (cand.Count == 0) return new Datum { PhaseFt = 0.0, GridName = null };

                    var near = cand.OrderBy(mm => Math.Abs(mm.p - pp)).First();
                    return new Datum
                    {
                        PhaseFt = LatticeMath.PhaseOf(near.p, gridFt),
                        GridName = near.name
                    };
                }

                var dims = new FilteredElementCollector(document).OfClass(typeof(Dimension)).Cast<Dimension>().ToList();
                var constrainedIds = new HashSet<int>();
                foreach (var dim in dims)
                {
                    try
                    {
                        var refs = dim.References;
                        if (refs != null)
                        {
                            for (int i = 0; i < refs.Size; i++)
                            {
                                var elem = document.GetElement(refs.get_Item(i));
                                if (elem != null) constrainedIds.Add(elem.Id.GetIntValue());
                            }
                        }
                    }
                    catch { }
                }

                var log = new List<object>();
                var skippedByReason = new Dictionary<string, int>();
                var preprocessor = new SilentFailuresPreprocessor();
                int fixedCnt = 0, okCnt = 0, skipCnt = 0, failCnt = 0, ambiguousCnt = 0;

                void Skip(int id, string reason, string category = null, string datum = null)
                {
                    skipCnt++;
                    int current;
                    skippedByReason.TryGetValue(reason, out current);
                    skippedByReason[reason] = current + 1;
                    log.Add(new { Id = id, Category = category, DatumGrid = datum, Status = reason });
                }

                foreach (int id in TargetIds)
                {
                    var el = document.GetElement(new ElementId(id));
                    if (el == null) { Skip(id, "missing"); continue; }

                    // Category gate. Without it a non-geometric element (a Phase, a dimension)
                    // fell through to "non-linear", which reads as if it were a curved wall.
                    bool isWall = el is Wall;
                    bool isBeam = el.Category != null
                                  && el.Category.Id.GetIntValue() == (int)BuiltInCategory.OST_StructuralFraming;
                    if (!isWall && !isBeam) { Skip(id, "unsupported-category", el.Category?.Name); continue; }

                    if (el.Pinned) { Skip(id, "pinned", el.Category?.Name); continue; }

                    // Wall kind is intrinsic: a curtain or stacked wall cannot move without
                    // reflowing its panels/members, whether or not it also carries a dimension.
                    // Checked before dimension-constrained so the reason names the real blocker
                    // (the detector already orders it this way).
                    if (el is Wall wall && wall.WallType != null && wall.WallType.Kind != WallKind.Basic)
                    {
                        Skip(id, "not-basic-wall", el.Category?.Name);
                        continue;
                    }

                    if (el.GroupId != ElementId.InvalidElementId) { Skip(id, "in-group", el.Category?.Name); continue; }
                    if (constrainedIds.Contains(id)) { Skip(id, "dimension-constrained", el.Category?.Name); continue; }

                    Line ln = null;
                    if (el.Location is LocationCurve lc && lc.Curve is Line ll) ln = ll;
                    if (ln == null) { Skip(id, "non-linear", el.Category?.Name); continue; }

                    XYZ p0 = ln.GetEndPoint(0), p1 = ln.GetEndPoint(1);
                    var q = ComputeG2(p0, p1);
                    var datum = GetDatum(q.P, q.Ang);
                    double dIn0 = LatticeMath.ResidualInches(q.P, datum.PhaseFt, gridFt);
                    bool tie = LatticeMath.IsHalfQuantumTie(dIn0, QuantumInches);
                    double dIn = dIn0;
                    string status = "";
                    int passes = 0;

                    if (PreviewOnly)
                    {
                        log.Add(new
                        {
                            Id = id,
                            Category = el.Category?.Name,
                            DatumGrid = datum.GridName,
                            DeltaInBefore = Math.Round(dIn0, 4),
                            Ambiguous = tie,
                            Status = "PREVIEW",
                            Preview = true
                        });
                        continue;
                    }

                    // A half-quantum residual is equidistant from two lattice lines. "Nearest" has
                    // no defensible answer, and the choice changes the spacing to every neighbour,
                    // so report it rather than silently rounding. An explicit lower/upper policy
                    // resolves it deterministically.
                    if (tie && Rounding == LatticeRounding.Nearest)
                    {
                        ambiguousCnt++;
                        log.Add(new
                        {
                            Id = id,
                            Category = el.Category?.Name,
                            DatumGrid = datum.GridName,
                            DeltaInBefore = Math.Round(dIn0, 4),
                            Status = "AMBIGUOUS",
                            Note = "Half a quantum from both lattice lines. Pass rounding 'lower'/'upper' to resolve."
                        });
                        continue;
                    }

                    for (int pass = 0; pass < 3; pass++)
                    {
                        passes = pass + 1;
                        if (Math.Abs(dIn) < snapEpsIn)
                        {
                            if (pass == 0) { okCnt++; status = "already-on-lattice"; }
                            else { fixedCnt++; status = "FIXED"; }
                            break;
                        }
                        if (Math.Abs(dIn) > MaxMoveInches) { failCnt++; status = "EXCEEDS_MAX_MOVE"; break; }

                        var ph = GetDatum(q.P, q.Ang);
                        double sn = LatticeMath.SnapAlong(q.P, ph.PhaseFt, gridFt, Rounding);
                        double moveFt = sn - q.P;
                        XYZ nv = new XYZ(-q.Uy, q.Ux, 0);
                        Line nl = Line.CreateBound(p0 + nv * moveFt, p1 + nv * moveFt);

                        bool committed = false;
                        try
                        {
                            using (Transaction tx = new Transaction(document, "SpacingLive " + id))
                            {
                                tx.Start();
                                var fo = tx.GetFailureHandlingOptions();
                                fo.SetFailuresPreprocessor(preprocessor);
                                fo.SetClearAfterRollback(true);
                                fo.SetForcedModalHandling(false);
                                tx.SetFailureHandlingOptions(fo);

                                ((LocationCurve)el.Location).Curve = nl;
                                committed = tx.Commit() == TransactionStatus.Committed;
                            }
                        }
                        catch { committed = false; }

                        if (!committed) { failCnt++; status = "FAIL_ROLLBACK"; break; }

                        if (((LocationCurve)el.Location).Curve is Line ln2)
                        {
                            p0 = ln2.GetEndPoint(0);
                            p1 = ln2.GetEndPoint(1);
                            q = ComputeG2(p0, p1);
                            datum = GetDatum(q.P, q.Ang);
                            dIn = LatticeMath.ResidualInches(q.P, datum.PhaseFt, gridFt);
                        }
                        else break;
                    }

                    if (string.IsNullOrEmpty(status)) { fixedCnt++; status = "FIXED-3pass"; }
                    log.Add(new
                    {
                        Id = id,
                        Category = el.Category?.Name,
                        DatumGrid = datum.GridName,
                        DeltaInBefore = Math.Round(dIn0, 4),
                        DeltaInAfter = Math.Round(dIn, 4),
                        Passes = passes,
                        Status = status
                    });
                }

                Result = new
                {
                    Checked = TargetIds.Count,
                    Fixed = fixedCnt,
                    AlreadyOk = okCnt,
                    Skipped = skipCnt,
                    Failed = failCnt,
                    Ambiguous = ambiguousCnt,
                    QuantumInches = QuantumInches,
                    Rounding = Rounding.ToString().ToLowerInvariant(),
                    PreviewOnly = PreviewOnly,
                    SkippedByReason = skippedByReason,
                    Log = log,
                    FailuresHandled = preprocessor.Log.Count > 0 ? preprocessor.Log : null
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

        public string GetName() => "Fix Spacing Elements";
    }
}
