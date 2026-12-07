using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCPCommandSet.Utils.OffAxis;
using RevitMCPSDK.API.Interfaces;
using SketchCommandSet.Geometry;

namespace SketchCommandSet.Services.Alignment
{
    /// <summary>One sketch segment's contribution to the report.</summary>
    public class SegmentReport
    {
        public int LineId { get; set; }
        public int? WallId { get; set; }
        public string Target { get; set; }
        public string Status { get; set; }
        public double OffsetBeforeIn { get; set; }
        public double OffsetAfterIn { get; set; }
        public double AngleDevDeg { get; set; }
        public double OverlapIn { get; set; }
        public string Side { get; set; }
        public double LengthFt { get; set; }
    }

    /// <summary>Per-host outcome.</summary>
    public class HostReport
    {
        public int ElementId { get; set; }
        public string Category { get; set; }
        public string TypeName { get; set; }
        public string Level { get; set; }
        public string Status { get; set; }
        public string Reason { get; set; }
        public int LoopsProcessed { get; set; }
        public int SegmentsConsidered { get; set; }
        public int SegmentsMatched { get; set; }
        public int SegmentsAlreadyAligned { get; set; }
        public int SegmentsWithoutTarget { get; set; }
        public int LinesUpdated { get; set; }
        public double MaxMoveIn { get; set; }
        public bool LargeFix { get; set; }
        public string Validation { get; set; }
        public List<SegmentReport> Segments { get; set; }
        public List<SegmentReport> NearMisses { get; set; }
        public List<string> Notes { get; set; }
    }

    /// <summary>
    /// Aligns straight sketch edges onto reference lines. V1's reference source is wall faces;
    /// the sketch side is adapter-driven, so new sketch-based hosts plug in without touching this
    /// class.
    /// </summary>
    public class SketchAlignmentEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private const double LargeFixThresholdInches = 0.5;
        private const double NearMissMultiplier = 3.0;
        private const double ClosureToleranceFt = 0.001;

        /// <summary>
        /// Below this distance an edge counts as already on the face, so it is reported
        /// AlreadyAligned and never moved. Raising it widens the "nothing to do" band.
        /// </summary>
        public double AlreadyAlignedInches { get; set; } = 0.01;

        /// <summary>
        /// Two opposing faces within this distance of the edge make the match ambiguous, so the
        /// edge is skipped rather than guessed. Raising it skips more thin-wall cases.
        /// </summary>
        public double AmbiguityInches { get; set; } = 0.01;

        /// <summary>
        /// Shortest sketch segment allowed after re-closure, in inches (default 1/16"). A solution
        /// that would collapse a segment below this skips the host.
        /// </summary>
        public double MinSegmentInches { get; set; } = 0.0625;

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        public HashSet<int> TargetHosts { get; set; } = new HashSet<int>();
        public HashSet<int> TargetWalls { get; set; } = new HashSet<int>();
        public HashSet<string> Categories { get; set; } = new HashSet<string>();
        public double ToleranceInches { get; set; } = 1.0;
        public double MaxAngleDeg { get; set; } = 1.0;
        public double MinOverlapInches { get; set; } = 6.0;
        public double MaxMoveInches { get; set; } = 1.0;
        public int MaxElementsPerRun { get; set; } = 50;
        public bool PreviewOnly { get; set; } = false;
        public bool IncludeNearMisses { get; set; } = true;

        /// <summary>Also target the end caps of free wall ends (default off).</summary>
        public bool IncludeWallEnds { get; set; } = false;

        /// <summary>Max distance to a wall end cap; tighter than the face tolerance.</summary>
        public double EndToleranceInches { get; set; } = 0.5;

        public object Result { get; private set; }

        public bool WaitForCompletion(int timeoutMilliseconds = 60000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        private class PendingUpdate
        {
            public ModelCurve Curve { get; set; }
            public Line NewLine { get; set; }
            public int TargetIndex { get; set; }
            public int SegmentIndex { get; set; }
        }

        public void Execute(UIApplication app)
        {
            try
            {
                Document document = app.ActiveUIDocument != null ? app.ActiveUIDocument.Document : null;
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

                AlignOptions options = AlignOptions.FromInches(
                    ToleranceInches, MaxAngleDeg, MinOverlapInches, MaxMoveInches,
                    AlreadyAlignedInches, AmbiguityInches, MinSegmentInches,
                    EndToleranceInches);

                AlignOptions relaxed = AlignOptions.FromInches(
                    ToleranceInches * NearMissMultiplier, MaxAngleDeg, MinOverlapInches, MaxMoveInches,
                    AlreadyAlignedInches, AmbiguityInches, MinSegmentInches,
                    EndToleranceInches * NearMissMultiplier);

                var preprocessor = new SilentFailuresPreprocessor();
                var dimConstrained = CollectDimensionConstrained(document);
                var wallCache = WallFaceCache.Build(document, TargetWalls, IncludeWallEnds);

                bool targeted = TargetHosts != null && TargetHosts.Count > 0;
                var allowedCategories = Categories == null || Categories.Count == 0
                    ? new HashSet<string>(SketchAdapterRegistry.CategoryNames, StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(Categories, StringComparer.OrdinalIgnoreCase);

                var unsupported = allowedCategories
                    .Where(c => !SketchAdapterRegistry.CategoryNames.Any(
                        n => string.Equals(n, c, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                var reports = new List<HostReport>();
                int processed = 0;
                int truncated = 0;
                int aligned = 0, previewed = 0, skipped = 0, failed = 0;
                int totalLinesUpdated = 0;
                int largeFixes = 0;

                foreach (Element host in CollectCandidates(document))
                {
                    if (!allowedCategories.Contains(AdapterCategory(host))) continue;
                    if (targeted && !TargetHosts.Contains(host.Id.GetIntValue())) continue;

                    if (processed >= MaxElementsPerRun) { truncated++; continue; }
                    processed++;

                    HostReport report = ProcessHost(document, host, wallCache, options, relaxed,
                                                    dimConstrained, preprocessor);
                    reports.Add(report);

                    if (report.LargeFix) largeFixes++;
                    totalLinesUpdated += report.LinesUpdated;

                    string status = report.Status ?? string.Empty;
                    if (status == "ALIGNED") aligned++;
                    else if (status == "PREVIEW") previewed++;
                    else if (status.StartsWith("SKIP", StringComparison.Ordinal)) skipped++;
                    else failed++;
                }

                Result = new
                {
                    TotalAligned = aligned,
                    TotalPreviewed = previewed,
                    TotalSkipped = skipped,
                    TotalFailed = failed,
                    TotalLinesUpdated = totalLinesUpdated,
                    LargeFixes = largeFixes,
                    PreviewOnly = PreviewOnly,
                    Targeted = targeted,
                    ToleranceInches = ToleranceInches,
                    MaxAngleDeg = MaxAngleDeg,
                    MaxMoveInches = MaxMoveInches,
                    IncludeWallEnds = IncludeWallEnds,
                    EndToleranceInches = IncludeWallEnds ? EndToleranceInches : (double?)null,
                    MaxElementsPerRun = MaxElementsPerRun,
                    Truncated = truncated,
                    UnsupportedCategories = unsupported.Count > 0 ? unsupported : null,
                    WallFacesConsidered = wallCache.Faces.Count,
                    WallsScanned = wallCache.WallsConsidered,
                    CurvedWallsSkipped = wallCache.CurvedWallsSkipped,
                    Log = reports,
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

        private static string AdapterCategory(Element element)
        {
            for (int i = 0; i < SketchAdapterRegistry.All.Count; i++)
                if (SketchAdapterRegistry.All[i].Supports(element))
                    return SketchAdapterRegistry.All[i].CategoryName;
            return null;
        }

        private static IReadOnlyList<Element> CollectCandidates(Document document)
        {
            // Deliberately broad: the adapter's Supports() is the authority, so adding a new
            // sketch-based host does not require touching candidate collection.
            var floors = new FilteredElementCollector(document).OfClass(typeof(Floor))
                .WhereElementIsNotElementType().Cast<Element>();
            var ceilings = new FilteredElementCollector(document).OfClass(typeof(Ceiling))
                .WhereElementIsNotElementType().Cast<Element>();
            var roofs = new FilteredElementCollector(document).OfClass(typeof(FootPrintRoof))
                .WhereElementIsNotElementType().Cast<Element>();

            // Materialized on purpose. Execute() commits one transaction per host, and a live
            // FilteredElementCollector iterator throws "The iterator cannot proceed due to
            // changes made to the Element table" as soon as the first commit lands. That only
            // shows up on multi-floor runs - a single target finishes iterating first.
            return floors.Concat(ceilings).Concat(roofs).ToList();
        }

        /// <summary>
        /// Built-in category id of "Automatic Sketch Dimensions" (OST_WeakDims), the subcategory
        /// Revit uses for the dimensions it generates itself to keep a sketch constrained. They
        /// are not design intent and re-solve when the geometry moves, so they must not gate a
        /// fix. Compared by id rather than the enum member so this compiles on every targeted
        /// Revit version; built-in category ids are stable.
        /// </summary>
        private const int AutomaticSketchDimensionCategoryId = -2000261;

        private static bool IsAutomaticSketchDimension(Dimension dim)
        {
            Category category = dim.Category;
            if (category == null) return false;
            try { return category.Id.GetIntValue() == AutomaticSketchDimensionCategoryId; }
            catch { return false; }
        }

        private static HashSet<int> CollectDimensionConstrained(Document document)
        {
            var ids = new HashSet<int>();
            try
            {
                foreach (Dimension dim in new FilteredElementCollector(document).OfClass(typeof(Dimension)).Cast<Dimension>())
                {
                    // Revit's own automatic sketch dimensions are generated per sketch and are
                    // unlocked by default; ignore them unless the user has explicitly locked one
                    // (a locked dimension is a real constraint regardless of who created it).
                    if (IsAutomaticSketchDimension(dim) && !dim.IsLocked) continue;

                    ReferenceArray references = dim.References;
                    if (references == null) continue;
                    for (int i = 0; i < references.Size; i++)
                    {
                        Element referenced = document.GetElement(references.get_Item(i));
                        if (referenced != null) ids.Add(referenced.Id.GetIntValue());
                    }
                }
            }
            catch { }
            return ids;
        }

        private HostReport ProcessHost(Document document, Element host, WallFaceCache wallCache,
                                       AlignOptions options, AlignOptions relaxed,
                                       HashSet<int> dimConstrained, SilentFailuresPreprocessor preprocessor)
        {
            int hostId = host.Id.GetIntValue();
            var report = new HostReport
            {
                ElementId = hostId,
                Category = AdapterCategory(host),
                TypeName = ElementInfo.SafeTypeName(document, host),
                Level = ElementInfo.SafeLevelName(document, host),
                Segments = new List<SegmentReport>(),
                NearMisses = new List<SegmentReport>(),
                Notes = new List<string>()
            };

            if (host.Pinned) { report.Status = "SKIP - pinned"; return report; }

            // Deliberately NOT skipping hosts with inserts. The off-axis fixers skip any host with
            // hosted elements or openings, but a floor opening is an independent element and a
            // floor-hosted family is face-hosted, so neither is disturbed by moving a boundary line
            // — while skipping would exclude most real floors (any floor with a stair opening).
            // The dimension-constraint check above plus transactional rollback cover the real risk.
            int inserts = HostedElementIds(host).Count;
            if (inserts > 0) report.Notes.Add(inserts + " hosted insert(s) present; not blocking");

            SketchContext context;
            ISketchHostAdapter adapter;
            if (!SketchAdapterRegistry.TryBuild(document, host, out context, out adapter))
            {
                report.Status = "SKIP - no sketch profile";
                return report;
            }

            report.Category = context.Category;
            report.TypeName = context.TypeName;
            report.Level = context.LevelName;

            // A dimension that references one of this sketch's own model curves will fight the
            // move, so skip. A dimension that merely references the floor's face (slab thickness,
            // spot elevation) does not constrain the boundary and must NOT block the fix — the
            // two cases are indistinguishable by host id, which is why this checks curve ids.
            int dimensionedCurves = CountDimensionedSketchCurves(context, dimConstrained);
            if (dimensionedCurves > 0)
            {
                report.Status = "SKIP - " + dimensionedCurves + " sketch curve(s) constrained by a dimension";
                return report;
            }

            List<TargetLine> targets = wallCache.IntersectWith(context, options.ToleranceFt);
            if (targets.Count == 0)
            {
                report.Status = "SKIP - no wall faces reach this floor";
                return report;
            }

            var pending = new List<PendingUpdate>();
            double maxMoveFt = 0.0;
            int usableLoops = 0;

            for (int li = 0; li < context.Loops.Count; li++)
            {
                SketchLoop loop = context.Loops[li];
                report.LoopsProcessed++;

                if (!loop.IsUsable)
                {
                    if (!string.IsNullOrEmpty(loop.Note)) report.Notes.Add(loop.Note);
                    continue;
                }

                usableLoops++;

                var segments = new List<Seg2>(loop.Segments.Count);
                for (int i = 0; i < loop.Segments.Count; i++)
                {
                    Line line = loop.Segments[i].Line;
                    segments.Add(new Seg2(context.To2D(line.GetEndPoint(0)),
                                          context.To2D(line.GetEndPoint(1))));
                }

                SegmentMatch[] matches = SketchAlignCore.MatchLoop(segments, targets, options);

                int loopMatched = 0;
                for (int i = 0; i < matches.Length; i++)
                {
                    report.SegmentsConsidered++;
                    if (matches[i].IsMatched) { report.SegmentsMatched++; loopMatched++; }
                    else if (matches[i].Status == MatchStatus.AlreadyAligned) report.SegmentsAlreadyAligned++;
                    else if (matches[i].Status == MatchStatus.NoTarget) report.SegmentsWithoutTarget++;
                }

                if (loopMatched == 0)
                {
                    AddSegmentReports(report.Segments, loop, segments, matches, targets, null);
                    if (IncludeNearMisses) CollectNearMisses(report, loop, segments, matches, targets, relaxed);
                    continue;
                }

                LoopSolveResult solve = SketchAlignCore.SolveLoop(segments, matches, targets, options);
                if (!solve.Ok)
                {
                    report.Notes.Add("loop " + li + " skipped: " + solve.Reason);
                    AddSegmentReports(report.Segments, loop, segments, matches, targets, null);
                    continue;
                }

                if (solve.MaxVertexMoveFt > maxMoveFt) maxMoveFt = solve.MaxVertexMoveFt;

                // A moved edge drags its neighbours' shared vertices, so every changed segment
                // must be written, not only the matched ones.
                for (int i = 0; i < segments.Count; i++)
                {
                    if (!solve.SegmentChanged[i]) continue;
                    SketchSegment carrier = loop.Segments[i];
                    if (carrier == null || carrier.Curve == null)
                    {
                        report.Notes.Add("segment " + i + " has no model curve; left unchanged");
                        continue;
                    }

                    Line newLine;
                    try
                    {
                        newLine = Line.CreateBound(context.To3D(solve.Vertices[i]),
                                                   context.To3D(solve.Vertices[(i + 1) % segments.Count]));
                    }
                    catch (Exception ex)
                    {
                        report.Notes.Add("segment " + i + " could not be rebuilt: " + ex.Message);
                        continue;
                    }

                    pending.Add(new PendingUpdate
                    {
                        Curve = carrier.Curve,
                        NewLine = newLine,
                        TargetIndex = matches[i].TargetIndex,
                        SegmentIndex = i
                    });
                }

                AddSegmentReports(report.Segments, loop, segments, matches, targets, segments);
                if (IncludeNearMisses) CollectNearMisses(report, loop, segments, matches, targets, relaxed);
            }

            report.MaxMoveIn = Math.Round(SketchUnits.FeetToInches(maxMoveFt), 4);
            report.LargeFix = report.MaxMoveIn > LargeFixThresholdInches;

            if (pending.Count == 0)
            {
                if (usableLoops == 0) report.Status = "SKIP - no usable loops";
                else if (report.SegmentsMatched > 0) report.Status = "SKIP - nothing to write";
                else report.Status = "SKIP - already aligned";
                return report;
            }

            if (PreviewOnly)
            {
                report.Status = "PREVIEW";
                report.LinesUpdated = pending.Count;
                return report;
            }

            int updated = 0;
            var errors = new List<string>();

            try
            {
                using (Transaction transaction = new Transaction(document, "Align sketch " + hostId))
                {
                    transaction.Start();
                    FailureHandlingOptions failureOptions = transaction.GetFailureHandlingOptions();
                    failureOptions.SetFailuresPreprocessor(preprocessor);
                    failureOptions.SetClearAfterRollback(true);
                    failureOptions.SetForcedModalHandling(false);
                    transaction.SetFailureHandlingOptions(failureOptions);

                    foreach (PendingUpdate update in pending)
                    {
                        try
                        {
                            var location = update.Curve.Location as LocationCurve;
                            if (location == null) continue;
                            location.Curve = update.NewLine;
                            updated++;
                        }
                        catch (Exception ex)
                        {
                            errors.Add(ex.InnerException != null ? ex.InnerException.Message : ex.Message);
                        }
                    }

                    TransactionStatus status = transaction.Commit();
                    if (status != TransactionStatus.Committed)
                    {
                        report.Status = "SKIP - constraints conflict (rolled back safely)";
                        report.LinesUpdated = 0;
                        return report;
                    }
                }
            }
            catch (Exception ex)
            {
                report.Status = "SKIP - constraints conflict (rolled back safely)";
                report.LinesUpdated = 0;
                report.Notes.Add(ex.InnerException != null ? ex.InnerException.Message : ex.Message);
                return report;
            }

            report.LinesUpdated = updated;
            if (errors.Count > 0) report.Notes.AddRange(errors);

            report.Validation = ValidateClosure(document, context.Sketch);
            MeasureAfter(document, pending, targets, context, report);

            report.Status = updated == pending.Count ? "ALIGNED" : "PARTIAL";
            return report;
        }

        /// <summary>
        /// Counts this sketch's model curves that a dimension references. Those are the curves a
        /// dimension would resist moving; face references on the host element are ignored.
        /// </summary>
        private static int CountDimensionedSketchCurves(SketchContext context, HashSet<int> dimensioned)
        {
            if (context == null || dimensioned == null || dimensioned.Count == 0) return 0;

            int count = 0;
            for (int li = 0; li < context.Loops.Count; li++)
            {
                List<SketchSegment> segments = context.Loops[li].Segments;
                for (int i = 0; i < segments.Count; i++)
                {
                    int id = segments[i].ElementId;
                    if (id > 0 && dimensioned.Contains(id)) count++;
                }
            }
            return count;
        }

        private static List<int> HostedElementIds(Element element)
        {
            var ids = new List<int>();
            var hostObject = element as HostObject;
            if (hostObject == null) return ids;

            try
            {
                ICollection<ElementId> inserts = hostObject.FindInserts(false, false, false, true);
                if (inserts == null) return ids;
                foreach (ElementId id in inserts) ids.Add(id.GetIntValue());
            }
            catch { }
            return ids;
        }

        private static void AddSegmentReports(List<SegmentReport> sink, SketchLoop loop, List<Seg2> segments,
                                              SegmentMatch[] matches, List<TargetLine> targets,
                                              List<Seg2> original)
        {
            if (sink == null) return;

            double signedArea = 0.0;
            if (original != null)
            {
                var points = new List<Pt2>(original.Count);
                for (int i = 0; i < original.Count; i++) points.Add(original[i].A);
                signedArea = SketchAlignCore.SignedArea(points);
            }

            for (int i = 0; i < matches.Length; i++)
            {
                SegmentMatch match = matches[i];
                if (match.Status == MatchStatus.NoTarget || match.Status == MatchStatus.TooShort) continue;

                TargetLine target = match.TargetIndex >= 0 && match.TargetIndex < targets.Count
                    ? targets[match.TargetIndex]
                    : null;

                var entry = new SegmentReport
                {
                    LineId = loop.Segments[i] != null ? loop.Segments[i].ElementId : -1,
                    WallId = target != null ? (int?)target.SourceId : null,
                    Target = target != null ? target.Label : null,
                    Status = SketchAlignCore.DescribeStatus(match.Status),
                    OffsetBeforeIn = Math.Round(SketchUnits.FeetToInches(match.DistanceFt), 4),
                    AngleDevDeg = Math.Round(match.AngleDevDeg, 4),
                    OverlapIn = Math.Round(SketchUnits.FeetToInches(match.OverlapFt), 2),
                    LengthFt = Math.Round(segments[i].Length, 3)
                };

                if (match.IsMatched && original != null)
                {
                    entry.Side = SketchAlignCore.TranslationMovesIntoInterior(
                        segments[i].Dir, match.Translation, signedArea) ? "gap" : "overlap";

                    // The solver lands the edge on the plane by construction.
                    entry.OffsetAfterIn = 0.0;
                }

                sink.Add(entry);
            }
        }

        private static void CollectNearMisses(HostReport report, SketchLoop loop, List<Seg2> segments,
                                              SegmentMatch[] matches, List<TargetLine> targets, AlignOptions relaxed)
        {
            SegmentMatch[] wider = SketchAlignCore.MatchLoop(segments, targets, relaxed);
            for (int i = 0; i < matches.Length; i++)
            {
                if (matches[i].Status != MatchStatus.NoTarget) continue;
                if (!wider[i].IsMatched && wider[i].Status != MatchStatus.AlreadyAligned) continue;

                TargetLine target = wider[i].TargetIndex >= 0 && wider[i].TargetIndex < targets.Count
                    ? targets[wider[i].TargetIndex]
                    : null;

                report.NearMisses.Add(new SegmentReport
                {
                    LineId = loop.Segments[i] != null ? loop.Segments[i].ElementId : -1,
                    WallId = target != null ? (int?)target.SourceId : null,
                    Target = target != null ? target.Label : null,
                    Status = "outside tolerance",
                    OffsetBeforeIn = Math.Round(SketchUnits.FeetToInches(wider[i].DistanceFt), 4),
                    AngleDevDeg = Math.Round(wider[i].AngleDevDeg, 4),
                    OverlapIn = Math.Round(SketchUnits.FeetToInches(wider[i].OverlapFt), 2),
                    LengthFt = Math.Round(segments[i].Length, 3)
                });
            }
        }

        /// <summary>Confirms the loop is still closed by measuring the stored geometry.</summary>
        private static string ValidateClosure(Document document, Sketch sketch)
        {
            if (sketch == null) return null;
            try
            {
                CurveArrArray profile = sketch.Profile;
                if (profile == null) return null;

                double worst = 0.0;
                for (int li = 0; li < profile.Size; li++)
                {
                    CurveArray loop = profile.get_Item(li);
                    if (loop.Size == 0) continue;
                    for (int i = 0; i < loop.Size; i++)
                    {
                        Curve current = loop.get_Item(i);
                        Curve next = loop.get_Item((i + 1) % loop.Size);
                        double gap = current.GetEndPoint(1).DistanceTo(next.GetEndPoint(0));
                        if (gap > worst) worst = gap;
                    }
                }

                return worst <= ClosureToleranceFt
                    ? null
                    : "CLOSURE GAP: " + Math.Round(worst, 6) + " ft";
            }
            catch (Exception ex)
            {
                return "validation skipped: " + ex.Message;
            }
        }

        /// <summary>Re-reads the committed geometry and reports the residual offset per segment.</summary>
        private static void MeasureAfter(Document document, List<PendingUpdate> pending,
                                         List<TargetLine> targets, SketchContext context, HostReport report)
        {
            var byLine = new Dictionary<int, SegmentReport>();
            for (int i = 0; i < report.Segments.Count; i++)
                byLine[report.Segments[i].LineId] = report.Segments[i];

            foreach (PendingUpdate update in pending)
            {
                if (update.TargetIndex < 0 || update.TargetIndex >= targets.Count) continue;
                try
                {
                    var location = update.Curve.Location as LocationCurve;
                    if (location == null || location.Curve == null) continue;

                    Pt2 mid = context.To2D((location.Curve.GetEndPoint(0) + location.Curve.GetEndPoint(1)) * 0.5);
                    double distance = targets[update.TargetIndex].DistanceTo(mid);
                    double inches = Math.Round(SketchUnits.FeetToInches(distance), 4);

                    SegmentReport entry;
                    int lineId = update.Curve.Id.GetIntValue();
                    if (byLine.TryGetValue(lineId, out entry)) entry.OffsetAfterIn = inches;
                }
                catch { }
            }
        }

        public string GetName()
        {
            return "Align Sketch to Walls";
        }
    }
}
