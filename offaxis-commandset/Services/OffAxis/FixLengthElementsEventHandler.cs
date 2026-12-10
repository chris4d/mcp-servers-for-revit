using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCPCommandSet.Utils.OffAxis;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Services.OffAxis
{
    /// <summary>
    /// Quantizes wall lengths onto the along-axis lattice (Pass C) by moving only the end that is
    /// not attached to anything.
    ///
    /// Four behaviours are deliberate and worth keeping:
    /// 1. <b>Live recompute, never a cached delta.</b> After each commit the wall is re-evaluated,
    ///    because Revit's join cleanup can steal part of an endpoint move. Up to three passes.
    /// 2. <b>Undo records.</b> Every committed move emits the translation that reverses it, so a
    ///    batch can be reverted exactly instead of by eye (findings section 7).
    /// 3. <b>Coincident lines move together.</b> Walls drawn on the same line (typically the same
    ///    wall on two levels) are expanded into the run automatically when they are themselves
    ///    candidates, and held back when they are not. Moving one without the other is exactly the
    ///    regression that made the old Pass B untrustworthy.
    /// 4. <b>Verification by geometry, not by transaction status.</b> A commit that reports success
    ///    but leaves the endpoint off the lattice is reported as FAIL_NOT_APPLIED.
    /// </summary>
    public class FixLengthElementsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private const int MaxPasses = 3;

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        public HashSet<int> TargetIds { get; set; } = new HashSet<int>();
        public LengthDatumMode Datum { get; set; } = LengthDatumMode.Grid;
        public string DatumGridName { get; set; }
        public double QuantumInches { get; set; } = LatticeMath.DefaultQuantumInches;
        public LengthRounding Rounding { get; set; } = LengthRounding.Nearest;
        public LengthEndPolicy EndPolicy { get; set; } = LengthEndPolicy.Auto;
        public double MaxMoveInches { get; set; } = 1.0;
        public bool PreviewOnly { get; set; }
        public bool IgnoreDimensionConstraints { get; set; }
        public bool IncludeGrouped { get; set; }
        public bool IncludeCurtainWalls { get; set; }
        public double InsertClearanceFt { get; set; } = 1.0;
        public double ConnectionToleranceFt { get; set; } = 0.02;
        public int MaxElementsPerRun { get; set; } = 200;

        public object Result { get; private set; }

        public bool WaitForCompletion(int timeoutMilliseconds = 60000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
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

                var options = new LengthQuantizerOptions
                {
                    Datum = Datum,
                    DatumGridName = DatumGridName,
                    QuantumFt = LatticeMath.InchesToFeet(QuantumInches),
                    Rounding = Rounding,
                    EndPolicy = EndPolicy,
                    MaxMoveFt = LatticeMath.InchesToFeet(MaxMoveInches),
                    ConnectionToleranceFt = ConnectionToleranceFt,
                    InsertClearanceFt = InsertClearanceFt,
                    IgnoreDimensionConstraints = IgnoreDimensionConstraints,
                    IncludeGrouped = IncludeGrouped,
                    IncludeCurtainWalls = IncludeCurtainWalls
                };

                var quantizer = new LengthQuantizer(document, options);

                // ---- scope ---------------------------------------------------------------------
                List<Wall> allWalls = quantizer.CollectWalls().ToList();
                var wallById = new Dictionary<int, Wall>();
                foreach (Wall wall in allWalls) wallById[wall.Id.GetIntValue()] = wall;

                var lineGroups = BuildLineGroups(allWalls);

                var plans = new Dictionary<int, LengthPlan>();
                var order = new List<int>();
                int truncated = 0;
                int candidateCount = 0;

                foreach (Wall wall in allWalls)
                {
                    int id = wall.Id.GetIntValue();
                    if (TargetIds != null && TargetIds.Count > 0 && !TargetIds.Contains(id)) continue;

                    LengthPlan plan = quantizer.Evaluate(wall);
                    if (plan.IsCandidate)
                    {
                        if (candidateCount >= MaxElementsPerRun) { truncated++; continue; }
                        candidateCount++;
                    }

                    plans[id] = plan;
                    order.Add(id);
                }

                // ---- keep coincident / stacked pairs together -----------------------------------
                var touchedGroups = new List<string>();
                var autoIncluded = new List<int>();

                foreach (var group in lineGroups.Where(g => g.Value.Count > 1))
                {
                    bool anyCandidate = group.Value.Any(id => plans.ContainsKey(id) && plans[id].IsCandidate);
                    if (!anyCandidate) continue;

                    touchedGroups.Add(group.Key);

                    // Pull in partners the caller did not list, so the pair moves as one.
                    foreach (int id in group.Value)
                    {
                        if (plans.ContainsKey(id)) continue;

                        Wall partner;
                        if (!wallById.TryGetValue(id, out partner)) continue;

                        plans[id] = quantizer.Evaluate(partner);
                        order.Add(id);
                        autoIncluded.Add(id);
                    }

                    var members = group.Value
                        .Where(id => plans.ContainsKey(id))
                        .Select(id => plans[id])
                        .ToList();

                    bool allCandidates = members.Count == group.Value.Count && members.All(p => p.IsCandidate);
                    bool agree = allCandidates
                        && members.All(p => Math.Abs(p.DeltaIn - members[0].DeltaIn) <= LatticeMath.SnapToleranceInches);

                    if (allCandidates && agree) continue;

                    foreach (LengthPlan member in members.Where(p => p.IsCandidate))
                        MarkSkipped(member, "coincident-pair-conflict");
                }

                // ---- act -----------------------------------------------------------------------
                var preprocessor = new SilentFailuresPreprocessor();
                var log = new List<object>();
                var undo = new List<object>();

                int fixedCount = 0, multipass = 0, alreadyOk = 0, skipped = 0, failed = 0, previewed = 0, largeFixes = 0;

                foreach (int id in order)
                {
                    LengthPlan plan;
                    if (!plans.TryGetValue(id, out plan)) continue;

                    Wall wall;
                    if (!wallById.TryGetValue(id, out wall)) continue;

                    if (plan.Status == "ALREADY-ON-LATTICE")
                    {
                        alreadyOk++;
                        log.Add(Entry(plan, plan.LengthIn, 0.0, "ALREADY-ON-LATTICE", plan.Reason, 0, plan.LengthIn));
                        continue;
                    }

                    if (!plan.IsCandidate)
                    {
                        skipped++;
                        log.Add(Entry(plan, plan.LengthIn, 0.0, plan.Status, plan.Reason, 0, plan.LengthIn));
                        continue;
                    }

                    if (plan.LargeFix) largeFixes++;

                    if (PreviewOnly)
                    {
                        previewed++;
                        log.Add(Entry(plan, plan.LengthIn, plan.DeltaIn, "PREVIEW", null, 0, plan.LengthIn));
                        continue;
                    }

                    double lengthBefore = plan.LengthIn;
                    XYZ retainedBefore = plan.RetainedPoint;
                    int passes = 0;
                    string status = null;
                    string detail = null;
                    double appliedDelta = 0.0;

                    for (int pass = 0; pass < MaxPasses; pass++)
                    {
                        if (pass > 0)
                        {
                            plan = quantizer.Evaluate(wall);
                            if (plan.Status == "ALREADY-ON-LATTICE") break;
                            if (!plan.IsCandidate) { status = plan.Status; break; }
                        }

                        if (!Commit(document, wall, plan, preprocessor, out status, out detail)) break;

                        passes++;
                        appliedDelta += plan.DeltaIn;
                        undo.Add(new
                        {
                            ElementId = plan.Id,
                            End = plan.FreeEnd,
                            DxFt = Math.Round(plan.OldFreePoint.X - plan.NewFreePoint.X, 6),
                            DyFt = Math.Round(plan.OldFreePoint.Y - plan.NewFreePoint.Y, 6)
                        });
                    }

                    double lengthAfter = CurrentLength(wall);

                    if (passes == 0)
                    {
                        // Nothing reached the model; honour the reason the loop stopped.
                        if (status == null) status = "FAIL_NO_COMMIT";
                        if (status.StartsWith("SKIP", StringComparison.Ordinal)) skipped++;
                        else failed++;
                    }
                    else
                    {
                        // The contract is "the retained end is never touched", so verify both
                        // ends: the free end must be on the lattice AND the retained end must
                        // still be where it started.
                        double residual = CurrentFreeEndResidual(quantizer, wall, plan);
                        if (RetainedEndMoved(wall, plan.FreeEndIndex, retainedBefore))
                        {
                            failed++;
                            status = "FAIL_RETAINED_END_MOVED";
                        }
                        else if (Math.Abs(residual) <= LatticeMath.SnapToleranceInches)
                        {
                            if (passes > 1) multipass++;
                            else fixedCount++;
                            status = passes > 1 ? "FIXED-MULTIPASS" : "FIXED";
                        }
                        else
                        {
                            failed++;
                            status = "FAIL_NOT_APPLIED";
                        }
                    }

                    log.Add(Entry(plan, lengthAfter, appliedDelta, status, detail ?? plan.Reason, passes, lengthBefore));
                }

                // ---- verify coincident pairs survived ------------------------------------------
                int groupsChecked = 0, groupsPreserved = 0;
                var splitGroups = new List<object>();

                foreach (string key in touchedGroups)
                {
                    List<int> members = lineGroups[key];
                    groupsChecked++;

                    var keys = new List<string>();
                    foreach (int id in members)
                    {
                        Wall wall;
                        if (!wallById.TryGetValue(id, out wall)) continue;

                        var line = (wall.Location as LocationCurve)?.Curve as Line;
                        if (line == null) continue;
                        keys.Add(LineKey(line));
                    }

                    if (keys.Count <= 1 || keys.Distinct().Count() == 1)
                    {
                        groupsPreserved++;
                    }
                    else
                    {
                        splitGroups.Add(new { WallIds = members, BeforeKey = key, AfterKeys = keys.Distinct().ToList() });
                    }
                }

                Result = new
                {
                    Checked = order.Count,
                    Fixed = fixedCount,
                    FixedMultipass = multipass,
                    AlreadyOk = alreadyOk,
                    Skipped = skipped,
                    Failed = failed,
                    Previewed = previewed,
                    LargeFixes = largeFixes,
                    Truncated = truncated,
                    AutoIncluded = autoIncluded.Count,
                    AutoIncludedIds = autoIncluded,
                    PreviewOnly = PreviewOnly,
                    DatumMode = Datum.ToString(),
                    QuantumInches = QuantumInches,
                    MaxMoveInches = MaxMoveInches,
                    CoincidentLineGroups = groupsChecked,
                    CoincidentLineGroupsPreserved = groupsPreserved,
                    SplitCoincidentGroups = splitGroups.Count > 0 ? splitGroups : null,
                    Log = log,
                    UndoRecords = undo.Count > 0 ? undo : null,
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

        private static bool Commit(
            Document document,
            Wall wall,
            LengthPlan plan,
            SilentFailuresPreprocessor preprocessor,
            out string status,
            out string detail)
        {
            status = null;
            detail = null;

            var location = wall.Location as LocationCurve;
            var line = location == null ? null : location.Curve as Line;
            if (line == null)
            {
                status = "SKIP:not-a-line";
                return false;
            }

            XYZ p0 = line.GetEndPoint(0);
            XYZ p1 = line.GetEndPoint(1);

            XYZ newP0 = plan.FreeEndIndex == 0 ? plan.NewFreePoint : p0;
            XYZ newP1 = plan.FreeEndIndex == 0 ? p1 : plan.NewFreePoint;

            Line newLine;
            try
            {
                newLine = Line.CreateBound(newP0, newP1);
            }
            catch (Exception ex)
            {
                status = "SKIP:degenerate-curve (" + ex.Message + ")";
                return false;
            }

            try
            {
                int logMark = preprocessor.Log.Count;

                using (var transaction = new Transaction(document, "Quantize Wall Length " + plan.Id))
                {
                    transaction.Start();

                    FailureHandlingOptions handling = transaction.GetFailureHandlingOptions();
                    handling.SetFailuresPreprocessor(preprocessor);
                    handling.SetClearAfterRollback(true);
                    handling.SetForcedModalHandling(false);
                    transaction.SetFailureHandlingOptions(handling);

                    location.Curve = newLine;

                    if (transaction.Commit() != TransactionStatus.Committed)
                    {
                        // Classify instead of reporting a bare rollback: a join that Revit refuses
                        // to break is a structural impossibility, not a defect, and retrying it
                        // would waste a transaction in every batch. The Revit text is carried into
                        // the report so the operator sees which constraint fired.
                        detail = FirstErrorText(preprocessor, logMark);
                        status = ClassifyRollback(detail);
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                status = "FAIL:" + ex.Message;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Maps a rollback's Revit failure text onto a stable status. Only the join case is
        /// special-cased; everything else stays a FAIL so an unexpected rollback still reads as
        /// one rather than being silently absorbed into the skip count.
        /// </summary>
        private static string ClassifyRollback(string failureText)
        {
            if (string.IsNullOrEmpty(failureText)) return "FAIL_ROLLBACK";

            if (failureText.IndexOf("keep elements joined", StringComparison.OrdinalIgnoreCase) >= 0
                || failureText.IndexOf("cannot be joined", StringComparison.OrdinalIgnoreCase) >= 0)
                return "SKIP:join-constraint";

            return "FAIL_ROLLBACK";
        }

        /// <summary>
        /// First error-severity text the preprocessor recorded since <paramref name="fromIndex"/>.
        /// The preprocessor log holds anonymous entries, so this reads them reflectively - it only
        /// runs on the failure path.
        /// </summary>
        private static string FirstErrorText(SilentFailuresPreprocessor preprocessor, int fromIndex)
        {
            for (int i = fromIndex; i < preprocessor.Log.Count; i++)
            {
                object entry = preprocessor.Log[i];
                if (entry == null) continue;

                Type type = entry.GetType();
                object kind = type.GetProperty("Type")?.GetValue(entry);
                object text = type.GetProperty("Text")?.GetValue(entry);

                if (kind as string == "Error" && text is string && ((string)text).Length > 0)
                    return (string)text;
            }

            return null;
        }

        /// <summary>
        /// Residual of the free end after the moves, in inches, measured in the same canonical-axis
        /// frame and against the same phase the plan was built from. Reading the plan back through
        /// <see cref="LengthQuantizer.Evaluate"/> would re-derive the datum from a changed geometry.
        /// </summary>
        private static double CurrentFreeEndResidual(LengthQuantizer quantizer, Wall wall, LengthPlan plan)
        {
            var line = (wall.Location as LocationCurve)?.Curve as Line;
            if (line == null) return double.NaN;

            XYZ free = plan.FreeEndIndex == 0 ? line.GetEndPoint(0) : line.GetEndPoint(1);
            double axisAngle = LatticeMath.SnapAxisAngleDeg(plan.DirectionDeg);
            double s = GridDatumResolver.Project(free, axisAngle);

            return LatticeMath.ResidualInches(s, plan.PhaseFt, quantizer.Options.QuantumFt);
        }

        /// <summary>
        /// True when the end that was supposed to stay put has moved. A joined end can be nudged
        /// by Revit's own join maintenance, and if that happens the "length quantized, join kept"
        /// promise is not the one that was delivered, so it is reported rather than assumed.
        /// </summary>
        private static bool RetainedEndMoved(Wall wall, int freeEndIndex, XYZ retainedBefore)
        {
            if (retainedBefore == null) return false;

            var line = (wall.Location as LocationCurve)?.Curve as Line;
            if (line == null) return true;

            XYZ retained = freeEndIndex == 0 ? line.GetEndPoint(1) : line.GetEndPoint(0);
            return retained.DistanceTo(retainedBefore) > LatticeMath.InchesToFeet(0.01);
        }

        private static double CurrentLength(Wall wall)
        {
            var line = (wall.Location as LocationCurve)?.Curve as Line;
            return line == null ? 0.0 : LatticeMath.FeetToInches(line.Length);
        }

        private static object Entry(
            LengthPlan plan,
            double lengthAfterIn,
            double appliedDeltaIn,
            string status,
            string reason,
            int passes,
            double lengthBeforeIn)
        {
            return new
            {
                ElementId = plan.Id,
                Category = "Wall",
                TypeName = plan.TypeName,
                Level = plan.LevelName,
                FreeEnd = plan.FreeEnd,
                LengthBeforeIn = Math.Round(lengthBeforeIn, 4),
                LengthAfterIn = Math.Round(lengthAfterIn, 4),
                TargetLengthIn = Math.Round(plan.TargetLengthIn, 4),
                DeltaIn = Math.Round(appliedDeltaIn, 4),
                RetainedEndResidualIn = Math.Round(plan.RetainedEndResidualIn, 4),
                LengthIsCleanAfter = plan.LengthIsCleanAfter,
                LengthResidualIn = Math.Round(plan.LengthResidualIn, 4),
                LengthIsClean = plan.LengthIsClean,
                LengthMeasured = plan.LengthMeasured,
                P0ResidualIn = Math.Round(plan.P0ResidualIn, 4),
                P1ResidualIn = Math.Round(plan.P1ResidualIn, 4),
                DatumGridName = plan.DatumGridName,
                LargeFix = plan.LargeFix,
                Passes = passes,
                Status = status,
                Reason = reason
            };
        }

        /// <summary>
        /// Groups walls whose plan lines coincide (both endpoints within a thousandth of a foot,
        /// direction-agnostic). These are the stacked/copied pairs that must move together.
        /// </summary>
        private static Dictionary<string, List<int>> BuildLineGroups(List<Wall> walls)
        {
            var groups = new Dictionary<string, List<int>>();

            foreach (Wall wall in walls)
            {
                var line = (wall.Location as LocationCurve)?.Curve as Line;
                if (line == null) continue;

                string key = LineKey(line);
                List<int> members;
                if (!groups.TryGetValue(key, out members))
                {
                    members = new List<int>();
                    groups.Add(key, members);
                }
                members.Add(wall.Id.GetIntValue());
            }

            return groups;
        }

        private static void MarkSkipped(LengthPlan plan, string reason)
        {
            plan.Status = "SKIP:" + reason;
            plan.Reason = reason;
        }

        private static string LineKey(Line line)
        {
            string a = PointKey(line.GetEndPoint(0));
            string b = PointKey(line.GetEndPoint(1));
            return string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a;
        }

        private static string PointKey(XYZ point)
        {
            long x = (long)Math.Round(point.X * 1000.0);
            long y = (long)Math.Round(point.Y * 1000.0);

            var builder = new StringBuilder(24);
            builder.Append(x).Append(',').Append(y);
            return builder.ToString();
        }

        public string GetName() => "Fix Length Elements (Pass C)";
    }
}
