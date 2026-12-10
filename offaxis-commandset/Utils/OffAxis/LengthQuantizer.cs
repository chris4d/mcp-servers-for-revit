using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitMCPCommandSet.Utils.OffAxis
{
    /// <summary>Where the along-axis lattice gets its phase from.</summary>
    public enum LengthDatumMode
    {
        /// <summary>Phase from the perpendicular grid family (grid 1 for X, grid A for Y).</summary>
        Grid = 0,

        /// <summary>Phase 0: multiples of the quantum from the internal origin.</summary>
        Origin = 1,

        /// <summary>Phase from the retained end, so the resulting length is an exact multiple.</summary>
        FixedEnd = 2
    }

    /// <summary>Which end may be moved.</summary>
    public enum LengthEndPolicy
    {
        Auto = 0,
        P0 = 1,
        P1 = 2
    }

    /// <summary>Which way to round when the free end is not already on the lattice.</summary>
    public enum LengthRounding
    {
        Nearest = 0,
        Shrink = 1,
        Grow = 2
    }

    /// <summary>Everything that governs one quantization decision. Lengths in feet.</summary>
    public class LengthQuantizerOptions
    {
        public LengthDatumMode Datum { get; set; }
        public string DatumGridName { get; set; }
        public double QuantumFt { get; set; }
        public LengthRounding Rounding { get; set; }
        public LengthEndPolicy EndPolicy { get; set; }
        public double MaxMoveFt { get; set; }
        public double ConnectionToleranceFt { get; set; }
        public double InsertClearanceFt { get; set; }
        public bool IgnoreDimensionConstraints { get; set; }
        public bool IncludeGrouped { get; set; }
        public bool IncludeCurtainWalls { get; set; }
        public double AxisToleranceDeg { get; set; }
        public double MinWallLengthFt { get; set; }
        public double LargeFixFt { get; set; }

        public LengthQuantizerOptions()
        {
            Datum = LengthDatumMode.Grid;
            QuantumFt = LatticeMath.InchesToFeet(LatticeMath.DefaultQuantumInches);
            Rounding = LengthRounding.Nearest;
            EndPolicy = LengthEndPolicy.Auto;
            MaxMoveFt = LatticeMath.InchesToFeet(1.0);
            ConnectionToleranceFt = 0.02;
            InsertClearanceFt = 1.0;
            AxisToleranceDeg = 0.1;
            MinWallLengthFt = 0.5;
            LargeFixFt = LatticeMath.InchesToFeet(0.5);
        }
    }

    /// <summary>
    /// One wall's quantization decision: the measured state, the proposed move, and either a
    /// status of CANDIDATE / ALREADY-ON-LATTICE or SKIP with a reason. Produced by
    /// <see cref="LengthQuantizer"/> for both the detector and the fixer, so the report and the
    /// mutation can never disagree about what was decided.
    /// </summary>
    public class LengthPlan
    {
        public int Id { get; set; }
        public string TypeName { get; set; }
        public string LevelName { get; set; }

        public string Status { get; set; }
        public string Reason { get; set; }

        public double LengthIn { get; set; }
        public double LengthAlongAxisIn { get; set; }
        public double TargetLengthIn { get; set; }
        public double DirectionDeg { get; set; }
        public double AxisDeviationDeg { get; set; }

        public string FreeEnd { get; set; }
        public int FreeEndIndex { get; set; }
        public bool BothEndsFree { get; set; }

        public double DeltaIn { get; set; }
        public double RetainedEndResidualIn { get; set; }
        public bool LengthIsCleanAfter { get; set; }
        public bool LargeFix { get; set; }

        /// <summary>
        /// Signed distance of the wall's own length from a multiple of the quantum, in inches.
        /// Datum-free and free-end-free, so it is reported for every wall the audit reaches -
        /// including the ones that cannot move. For a wall spanning between two others this is a
        /// measurement of the *neighbours'* spacing, which is why it is the useful number there.
        /// </summary>
        public double LengthResidualIn { get; set; }

        /// <summary>Whether the length is already a multiple of the quantum.</summary>
        public bool LengthIsClean { get; set; }

        /// <summary>
        /// Whether the along-axis measurement actually ran. Walls rejected before it (curtain and
        /// stacked walls, arcs, sloped, deliberately angled) have no length residual at all, so the
        /// audit must not count their default <see cref="LengthIsClean"/> of false as dirty.
        /// </summary>
        public bool LengthMeasured { get; set; }

        /// <summary>Residual of the p0 end against the datum lattice, in inches.</summary>
        public double P0ResidualIn { get; set; }

        /// <summary>Residual of the p1 end against the datum lattice, in inches.</summary>
        public double P1ResidualIn { get; set; }

        public string DatumMode { get; set; }
        public int DatumGridId { get; set; }
        public string DatumGridName { get; set; }

        /// <summary>Resolved lattice phase in the canonical-axis frame, in feet.</summary>
        public double PhaseFt { get; set; }

        /// <summary>Phase spread across the datum grid family, in inches (grid mode only).</summary>
        public double DatumPhaseSpreadIn { get; set; }

        /// <summary>Number of grids in the datum family (grid mode only).</summary>
        public int DatumMemberCount { get; set; }

        /// <summary>Grids in the family whose phase disagrees with the chosen datum.</summary>
        public List<int> DatumConflictGridIds { get; set; }

        /// <summary>World-space replacement point for the free end (feet).</summary>
        public XYZ NewFreePoint { get; set; }

        /// <summary>World-space free end before the move (feet), for the undo record.</summary>
        public XYZ OldFreePoint { get; set; }

        public XYZ RetainedPoint { get; set; }

        public bool IsCandidate { get { return Status == "CANDIDATE"; } }
    }

    /// <summary>
    /// Turns a wall plus the project's grids into a <see cref="LengthPlan"/>.
    ///
    /// The gate order is deliberate: structural impossibilities first, then the free end, then the
    /// datum, then the arithmetic, and only last the policy skips (pinned, grouped, dimensioned,
    /// insert clearance, movement cap). That way a wall that is merely *policy* skipped still
    /// reports the delta it would have needed, which is what makes the detector usable for
    /// auditing instead of just filtering.
    /// </summary>
    public class LengthQuantizer
    {
        private readonly Document _document;
        private readonly LengthQuantizerOptions _options;
        private readonly GridDatumResolver _resolver;
        private readonly WallEndAnalyzer _endAnalyzer;
        private readonly HashSet<int> _dimensionConstrained;
        private readonly Dictionary<int, int> _childToParent;
        private readonly Dictionary<int, List<XYZ>> _insertsByHost;

        public LengthQuantizer(Document document, LengthQuantizerOptions options)
        {
            _document = document;
            _options = options ?? new LengthQuantizerOptions();
            _resolver = new GridDatumResolver(document);
            _endAnalyzer = new WallEndAnalyzer(document, _options.ConnectionToleranceFt);
            _dimensionConstrained = CollectDimensionConstrained(document);
            _childToParent = CollectChildWalls(document);
            _insertsByHost = CollectHostedInserts(document);
        }

        public LengthQuantizerOptions Options { get { return _options; } }

        public GridDatumResolver Resolver { get { return _resolver; } }

        public WallEndAnalyzer EndAnalyzer { get { return _endAnalyzer; } }

        /// <summary>Every wall in the document that could be quantized, before per-wall gates.</summary>
        public IEnumerable<Wall> CollectWalls()
        {
            if (_document == null) return Enumerable.Empty<Wall>();

            return new FilteredElementCollector(_document)
                .OfClass(typeof(Wall))
                .WhereElementIsNotElementType()
                .Cast<Wall>();
        }

        public LengthPlan Evaluate(Wall wall)
        {
            var plan = new LengthPlan { Id = wall.Id.GetIntValue() };

            try
            {
                plan.TypeName = wall.WallType != null ? wall.WallType.Name : "?";
                plan.LevelName = LevelName(wall);
            }
            catch
            {
                plan.TypeName = plan.TypeName ?? "?";
            }

            var line = (wall.Location as LocationCurve)?.Curve as Line;
            if (line == null)
                return Skip(plan, "not-a-line");

            plan.DirectionDeg = LatticeMath.NormalizeAngle180(
                Math.Atan2(line.GetEndPoint(1).Y - line.GetEndPoint(0).Y,
                           line.GetEndPoint(1).X - line.GetEndPoint(0).X) * OffAxisGeometryUtils.RadToDeg);

            plan.AxisDeviationDeg = LatticeMath.AxisDeviationDeg(plan.DirectionDeg);
            plan.LengthIn = LatticeMath.FeetToInches(line.Length);

            // ---- structural impossibilities ------------------------------------------------
            // Only the top-most wall in a nesting tree is audited: a wall used as a curtain
            // panel, or a stacked-wall member, moves with its parent rather than independently.
            int parentId;
            if (_childToParent.TryGetValue(plan.Id, out parentId))
                return Skip(plan, "child-of-parent:" + parentId);

            string kindFailure;
            if (!IsQuantizableWall(wall, out kindFailure))
                return Skip(plan, kindFailure);

            XYZ p0 = line.GetEndPoint(0);
            XYZ p1 = line.GetEndPoint(1);

            if (Math.Abs(p1.Z - p0.Z) > 1e-6)
                return Skip(plan, "non-planar");

            if (line.Length < _options.MinWallLengthFt)
                return Skip(plan, "too-short");

            if (plan.AxisDeviationDeg > _options.AxisToleranceDeg)
                return Skip(plan, "off-axis");

            // ---- along-axis measurements (independent of which end may move) ----------------
            // The length residual needs neither a datum nor a free end: it is the length's own
            // distance from a multiple of the quantum. Reporting it for walls that cannot move is
            // what makes the audit a spacing diagnostic - a derived length that is off-lattice
            // points at the wall holding the end, not at this one.
            double axisAngle = LatticeMath.SnapAxisAngleDeg(plan.DirectionDeg);
            XYZ axis = GridDatumResolver.AxisVector(axisAngle);
            double sP0 = GridDatumResolver.Project(p0, axisAngle);
            double sP1 = GridDatumResolver.Project(p1, axisAngle);

            // Use the wall's own length, not sP1 - sP0: the projection is signed by the drawing
            // direction, so the same geometry drawn right-to-left reported the opposite sign.
            // A length residual is a property of the length, not of which end was picked first.
            plan.LengthResidualIn = LatticeMath.FeetToInches(
                LatticeMath.PhaseDistance(line.Length, 0.0, _options.QuantumFt));
            plan.LengthIsClean = Math.Abs(plan.LengthResidualIn) <= LatticeMath.SnapToleranceInches;
            plan.LengthIsCleanAfter = plan.LengthIsClean;
            plan.LengthMeasured = true;

            // ---- datum ---------------------------------------------------------------------
            // Resolved before the free-end gate so endpoint residuals are reportable even for a
            // wall that cannot move. FixedEnd anchors at the retained end, so it resolves below.
            double phase = 0.0;
            bool phaseKnown = false;
            string datumFailure = null;

            switch (_options.Datum)
            {
                case LengthDatumMode.Origin:
                    phase = 0.0;
                    phaseKnown = true;
                    plan.DatumMode = "origin";
                    break;

                case LengthDatumMode.FixedEnd:
                    plan.DatumMode = "fixedEnd";
                    break;

                default:
                    GridDatumResult datum = _resolver.ResolveAlong(line, _options.DatumGridName, _options.QuantumFt);
                    plan.DatumMode = "grid";
                    if (datum.Resolved)
                    {
                        phase = datum.PhaseFt;
                        phaseKnown = true;
                        plan.DatumGridId = datum.DatumGridId;
                        plan.DatumGridName = datum.DatumGridName;
                        plan.DatumPhaseSpreadIn = datum.PhaseSpreadIn;
                        plan.DatumMemberCount = datum.MemberCount;
                        plan.DatumConflictGridIds = datum.ConflictGridIds;
                    }
                    else
                    {
                        datumFailure = datum.Reason ?? "no-datum";
                    }
                    break;
            }

            if (phaseKnown) FillEndpointResiduals(plan, sP0, sP1, phase);

            // ---- which end may move --------------------------------------------------------
            WallEndAnalysis ends = _endAnalyzer.Analyze(wall);
            int freeIndex;
            if (!SelectFreeEnd(plan, ends, out freeIndex))
            {
                // SelectFreeEnd has recorded the geometric reason. A structural blocker is more
                // specific and more actionable, so report that instead - otherwise a wall that is
                // both dimensioned and connected only ever surfaces as connected. "not-a-line" is
                // a different class of failure and must not be masked.
                if (plan.Reason != "not-a-line")
                {
                    LengthPlan blocked = StructurallyBlocked(plan, wall);
                    if (blocked != null) return blocked;
                }

                return plan;
            }

            plan.FreeEndIndex = freeIndex;
            plan.OldFreePoint = freeIndex == 0 ? p0 : p1;
            plan.RetainedPoint = freeIndex == 0 ? p1 : p0;

            double sFree = freeIndex == 0 ? sP0 : sP1;
            double sRetained = freeIndex == 0 ? sP1 : sP0;

            if (!phaseKnown)
            {
                if (_options.Datum != LengthDatumMode.FixedEnd)
                    return Skip(plan, datumFailure ?? "no-datum");

                phase = sRetained;
                phaseKnown = true;
                FillEndpointResiduals(plan, sP0, sP1, phase);
            }

            // ---- arithmetic ----------------------------------------------------------------
            plan.PhaseFt = phase;
            LatticeRounding rounding = ResolveRounding(
                _options.Rounding,
                sFree - sRetained,
                LatticeMath.ResidualInches(sFree, phase, _options.QuantumFt),
                LatticeMath.FeetToInches(_options.QuantumFt));
            double sTarget = LatticeMath.SnapAlong(sFree, phase, _options.QuantumFt, rounding);
            double deltaFt = sTarget - sFree;

            plan.DeltaIn = LatticeMath.FeetToInches(deltaFt);
            plan.RetainedEndResidualIn = LatticeMath.ResidualInches(sRetained, phase, _options.QuantumFt);

            double targetAlongAxis = Math.Abs(sRetained - sTarget);
            plan.LengthAlongAxisIn = LatticeMath.FeetToInches(Math.Abs(sRetained - sFree));
            plan.TargetLengthIn = LatticeMath.FeetToInches(targetAlongAxis);
            plan.LengthIsCleanAfter = LatticeMath.IsMultipleOf(
                targetAlongAxis, _options.QuantumFt, LatticeMath.InchesToFeet(LatticeMath.SnapToleranceInches));

            plan.LargeFix = Math.Abs(plan.DeltaIn) > LatticeMath.FeetToInches(_options.LargeFixFt);
            plan.NewFreePoint = plan.OldFreePoint + axis * deltaFt;

            // ---- policy skips (delta is still reported) ------------------------------------
            if (Math.Abs(plan.DeltaIn) <= LatticeMath.SnapToleranceInches)
                return Status(plan, "ALREADY-ON-LATTICE", "already-on-lattice");

            LengthPlan structural = StructurallyBlocked(plan, wall);
            if (structural != null) return structural;

            if (HasInsertNearMovingEnd(plan))
                return Skip(plan, "inserts-near-moving-end");

            if (Math.Abs(deltaFt) > _options.MaxMoveFt)
                return Skip(plan, "exceeds-max-move");

            if (plan.TargetLengthIn < Math.Max(
                    LatticeMath.FeetToInches(_options.MinWallLengthFt), 2.0 * WallThicknessInches(wall)))
                return Skip(plan, "below-min-length");

            return Status(plan, "CANDIDATE", null);
        }

        /// <summary>
        /// Picks the end to move. Returns false (having set the plan's status) when neither end may
        /// move. <see cref="LengthEndPolicy.Auto"/> prefers the single free end; when both ends are
        /// free it moves p1 and flags it, because a free-standing wall has no anchor to preserve.
        /// </summary>
        private bool SelectFreeEnd(LengthPlan plan, WallEndAnalysis ends, out int freeIndex)
        {
            freeIndex = -1;

            if (ends.P0Reason == "no-line" || ends.P1Reason == "no-line")
            {
                Skip(plan, "not-a-line");
                return false;
            }

            switch (_options.EndPolicy)
            {
                case LengthEndPolicy.P0:
                    if (ends.P0Connected) { Skip(plan, "p0-connected"); return false; }
                    freeIndex = 0;
                    break;

                case LengthEndPolicy.P1:
                    if (ends.P1Connected) { Skip(plan, "p1-connected"); return false; }
                    freeIndex = 1;
                    break;

                default:
                    if (ends.BothConnected) { Skip(plan, "both-ends-connected"); return false; }
                    if (ends.BothFree) { plan.BothEndsFree = true; freeIndex = 1; }
                    else freeIndex = ends.P0Connected ? 1 : 0;
                    break;
            }

            plan.FreeEnd = freeIndex == 0 ? "p0" : "p1";
            return true;
        }

        /// <summary>
        /// Shrink/grow are relative to the retained end, so they resolve to Lower or Upper
        /// depending on which side the free end sits.
        /// </summary>
        private static LatticeRounding ResolveRounding(
            LengthRounding rounding, double signedDistance, double freeResidualInches, double quantumInches)
        {
            if (rounding == LengthRounding.Nearest)
            {
                // A residual of exactly half a quantum is equidistant from two lattice lines.
                // Default to growing (rounding up) so the choice is deterministic and errs toward
                // the larger dimension, rather than depending on which way the wall was drawn.
                if (LatticeMath.IsHalfQuantumTie(freeResidualInches, quantumInches))
                    rounding = LengthRounding.Grow;
                else
                    return LatticeRounding.Nearest;
            }

            bool freeIsAbove = signedDistance >= 0.0;
            if (rounding == LengthRounding.Shrink)
                return freeIsAbove ? LatticeRounding.Lower : LatticeRounding.Upper;

            return freeIsAbove ? LatticeRounding.Upper : LatticeRounding.Lower;
        }

        private bool HasInsertNearMovingEnd(LengthPlan plan)
        {
            List<XYZ> inserts;
            if (!_insertsByHost.TryGetValue(plan.Id, out inserts) || inserts == null) return false;

            foreach (XYZ location in inserts)
            {
                if (plan.OldFreePoint == null || location == null) continue;
                if (location.DistanceTo(plan.OldFreePoint) < _options.InsertClearanceFt) return true;
            }
            return false;
        }

        /// <summary>
        /// Records how far each end sits from the datum lattice. Reported for every wall that has a
        /// datum, including those that cannot move: it is what tells an operator *which* end - and
        /// therefore which neighbouring wall - is carrying the error.
        /// </summary>
        private void FillEndpointResiduals(LengthPlan plan, double sP0, double sP1, double phase)
        {
            plan.P0ResidualIn = LatticeMath.ResidualInches(sP0, phase, _options.QuantumFt);
            plan.P1ResidualIn = LatticeMath.ResidualInches(sP1, phase, _options.QuantumFt);
        }

        /// <summary>
        /// Structural blockers that do not depend on which end may move. Checked on both the
        /// free-end and the no-free-end paths so a wall blocked for two reasons reports the
        /// actionable one (a pin, a group, a dimension) rather than only the geometric one.
        /// Returns null when nothing structural blocks the wall.
        /// </summary>
        private LengthPlan StructurallyBlocked(LengthPlan plan, Wall wall)
        {
            if (wall.Pinned)
                return Skip(plan, "pinned");

            if (!_options.IncludeGrouped && IsInModelGroup(wall))
                return Skip(plan, "in-group");

            if (!_options.IgnoreDimensionConstraints && _dimensionConstrained.Contains(plan.Id))
                return Skip(plan, "dimension-constrained");

            return null;
        }

        private static LengthPlan Skip(LengthPlan plan, string reason)
        {
            return Status(plan, "SKIP:" + reason, reason);
        }

        private static LengthPlan Status(LengthPlan plan, string status, string reason)
        {
            plan.Status = status;
            plan.Reason = reason;
            return plan;
        }

        /// <summary>
        /// Which walls the audit may measure. Basic walls always; curtain walls only when the
        /// request opts in, and then only single-panel units (no internal curtain grid lines),
        /// because moving a gridded curtain wall reflows its panels and mullions. Stacked walls
        /// are never measured - their members are the real geometry.
        /// </summary>
        private bool IsQuantizableWall(Wall wall, out string reason)
        {
            reason = null;

            WallKind kind;
            try
            {
                if (wall.WallType == null)
                {
                    reason = "not-basic-wall";
                    return false;
                }

                kind = wall.WallType.Kind;
            }
            catch
            {
                reason = "not-basic-wall";
                return false;
            }

            if (kind == WallKind.Basic) return true;

            if (kind == WallKind.Curtain && _options.IncludeCurtainWalls)
            {
                if (IsSinglePanelCurtainWall(wall)) return true;
                reason = "curtain-grid";
                return false;
            }

            reason = "not-basic-wall";
            return false;
        }

        private static bool IsSinglePanelCurtainWall(Wall wall)
        {
            try
            {
                CurtainGrid grid = wall.CurtainGrid;
                if (grid == null) return false;
                if (grid.GetUGridLineIds().Count > 0) return false;
                if (grid.GetVGridLineIds().Count > 0) return false;
                return grid.GetPanelIds().Count <= 1;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Walls that are children of another wall: a wall used as a curtain panel, a stacked-wall
        /// member, or anything whose HOST_ID points at a wall. Maps child to parent so a skip can
        /// name the parent. Only the top-most wall in the tree is audited.
        /// </summary>
        private static Dictionary<int, int> CollectChildWalls(Document document)
        {
            var children = new Dictionary<int, int>();
            if (document == null) return children;

            List<Wall> walls = new FilteredElementCollector(document)
                .OfClass(typeof(Wall))
                .WhereElementIsNotElementType()
                .Cast<Wall>()
                .ToList();

            foreach (Wall wall in walls)
            {
                int parentId = wall.Id.GetIntValue();

                try
                {
                    CurtainGrid grid = wall.CurtainGrid;
                    if (grid != null)
                    {
                        foreach (ElementId panelId in grid.GetPanelIds())
                        {
                            var panelWall = document.GetElement(panelId) as Wall;
                            if (panelWall == null) continue;
                            int childId = panelWall.Id.GetIntValue();
                            if (childId != parentId && !children.ContainsKey(childId))
                                children[childId] = parentId;
                        }
                    }
                }
                catch
                {
                    // Not a curtain wall, or the grid cannot be read.
                }

                try
                {
                    if (wall.WallType != null && wall.WallType.Kind == WallKind.Stacked)
                    {
                        var accessor = wall.GetType().GetMethod("GetStackedWallMemberIds");
                        var ids = accessor != null ? accessor.Invoke(wall, null) as System.Collections.IEnumerable : null;
                        if (ids != null)
                        {
                            foreach (object item in ids)
                            {
                                var memberId = item as ElementId;
                                if (memberId == null) continue;
                                int childId = memberId.GetIntValue();
                                if (childId != parentId && !children.ContainsKey(childId))
                                    children[childId] = parentId;
                            }
                        }
                    }
                }
                catch
                {
                    // Stacked member access is version-dependent; the gate simply does nothing.
                }
            }

            foreach (Wall wall in walls)
            {
                try
                {
                    Parameter host = wall.get_Parameter(BuiltInParameter.HOST_ID_PARAM);
                    if (host == null || host.AsElementId() == ElementId.InvalidElementId) continue;
                    var parent = document.GetElement(host.AsElementId()) as Wall;
                    if (parent == null) continue;
                    int childId = wall.Id.GetIntValue();
                    int parentId = parent.Id.GetIntValue();
                    if (childId != parentId && !children.ContainsKey(childId))
                        children[childId] = parentId;
                }
                catch
                {
                }
            }

            return children;
        }

        private static double WallThicknessInches(Wall wall)
        {
            try
            {
                return LatticeMath.FeetToInches(wall.Width);
            }
            catch
            {
                return 0.0;
            }
        }

        private bool IsInModelGroup(Wall wall)
        {
            ElementId groupId = wall.GroupId;
            if (groupId == null || groupId == ElementId.InvalidElementId) return false;

            try
            {
                return _document.GetElement(groupId) is Group;
            }
            catch
            {
                return false;
            }
        }

        private static string LevelName(Wall wall)
        {
            try
            {
                if (wall.LevelId != null && wall.LevelId != ElementId.InvalidElementId)
                {
                    var level = wall.Document.GetElement(wall.LevelId) as Level;
                    if (level != null) return level.Name;
                }
            }
            catch
            {
                // Level is reporting-only.
            }
            return null;
        }

        private static HashSet<int> CollectDimensionConstrained(Document document)
        {
            var constrained = new HashSet<int>();
            if (document == null) return constrained;

            foreach (Dimension dimension in new FilteredElementCollector(document)
                .OfClass(typeof(Dimension))
                .WhereElementIsNotElementType()
                .Cast<Dimension>())
            {
                try
                {
                    ReferenceArray references = dimension.References;
                    if (references == null) continue;

                    for (int i = 0; i < references.Size; i++)
                    {
                        ElementId id = references.get_Item(i).ElementId;
                        if (id != null && id != ElementId.InvalidElementId) constrained.Add(id.GetIntValue());
                    }
                }
                catch
                {
                    // A dimension whose references cannot be read constrains nothing we can see.
                }
            }

            return constrained;
        }

        private static Dictionary<int, List<XYZ>> CollectHostedInserts(Document document)
        {
            var inserts = new Dictionary<int, List<XYZ>>();
            if (document == null) return inserts;

            foreach (FamilyInstance instance in new FilteredElementCollector(document)
                .OfClass(typeof(FamilyInstance))
                .WhereElementIsNotElementType()
                .Cast<FamilyInstance>())
            {
                if (instance.Category == null) continue;

                int categoryId = instance.Category.Id.GetIntValue();
                if (categoryId != (int)BuiltInCategory.OST_Doors
                    && categoryId != (int)BuiltInCategory.OST_Windows) continue;

                Element host = instance.Host;
                if (host == null) continue;

                var point = instance.Location as LocationPoint;
                if (point == null) continue;

                int hostId = host.Id.GetIntValue();
                List<XYZ> list;
                if (!inserts.TryGetValue(hostId, out list))
                {
                    list = new List<XYZ>();
                    inserts.Add(hostId, list);
                }
                list.Add(point.Point);
            }

            return inserts;
        }
    }
}
