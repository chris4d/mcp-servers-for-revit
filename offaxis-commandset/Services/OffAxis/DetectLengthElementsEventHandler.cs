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
    /// <summary>
    /// Read-only audit of wall lengths against the along-axis lattice (Pass C).
    ///
    /// Reports, per wall, which end is free, how far that end is from the lattice, what the length
    /// would become, and - critically - whether that resulting length is actually a clean multiple
    /// of the quantum. Those last two differ whenever the retained end is itself off the lattice,
    /// which is the whole reason this detector exists separately from the fixer.
    /// </summary>
    public class DetectLengthElementsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        public HashSet<int> TargetIds { get; set; } = new HashSet<int>();
        public LengthDatumMode Datum { get; set; } = LengthDatumMode.Grid;
        public string DatumGridName { get; set; }
        public double QuantumInches { get; set; } = LatticeMath.DefaultQuantumInches;
        public double ConnectionToleranceFt { get; set; } = 0.02;
        public bool IncludeCurtainWalls { get; set; }
        public int Limit { get; set; } = 50;

        public object Result { get; private set; }

        public bool WaitForCompletion(int timeoutMilliseconds = 30000)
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

                var options = new LengthQuantizerOptions
                {
                    Datum = Datum,
                    DatumGridName = DatumGridName,
                    QuantumFt = LatticeMath.InchesToFeet(QuantumInches),
                    ConnectionToleranceFt = ConnectionToleranceFt,
                    IncludeCurtainWalls = IncludeCurtainWalls
                };

                var quantizer = new LengthQuantizer(document, options);
                var plans = new List<LengthPlan>();
                int wallsConsidered = 0;

                foreach (Wall wall in quantizer.CollectWalls())
                {
                    int id = wall.Id.GetIntValue();
                    if (TargetIds != null && TargetIds.Count > 0 && !TargetIds.Contains(id)) continue;

                    wallsConsidered++;
                    plans.Add(quantizer.Evaluate(wall));
                }

                // Actionable walls first, then the dirtiest derived lengths: the operator reads
                // this top-down, and for a wall that cannot move the length residual is the only
                // number that means anything.
                var ordered = plans
                    .OrderByDescending(p => p.IsCandidate)
                    .ThenByDescending(p => Math.Abs(p.LengthResidualIn))
                    .ToList();

                var returned = ordered.Take(Limit).Select(Shape).ToList();
                var candidates = plans.Where(p => p.IsCandidate).ToList();

                // Only walls that reached the measurement have a length residual. Walls rejected
                // earlier (curtain/stacked, arcs, sloped, deliberately angled) keep the default
                // LengthIsClean of false, so counting them as dirty inflated the audit.
                var measured = plans.Where(p => p.LengthMeasured).ToList();
                var dirty = measured.Where(p => !p.LengthIsClean).ToList();

                Result = new
                {
                    DatumMode = Datum.ToString(),
                    QuantumInches = QuantumInches,
                    DatumReport = new
                    {
                        Mode = Datum.ToString(),
                        RequestedGrid = DatumGridName,
                        Families = quantizer.Resolver.Families
                            .Select(f => new
                            {
                                AngleDeg = Math.Round(f.AngleDeg, 4),
                                MemberCount = f.MemberCount,
                                Grids = f.Members.Select(m => m.Name).Where(n => !string.IsNullOrEmpty(n)).ToList()
                            })
                            .ToList(),
                        DatumsUsed = plans
                            .Where(p => p.DatumMode == "grid" && p.DatumGridId != 0)
                            .GroupBy(p => new { p.DatumGridId, p.DatumGridName })
                            .Select(g => new
                            {
                                Id = g.Key.DatumGridId,
                                Name = g.Key.DatumGridName,
                                Walls = g.Count(),
                                MaxPhaseSpreadIn = Math.Round(g.Max(p => p.DatumPhaseSpreadIn), 4),
                                ConflictGridIds = g.SelectMany(p => p.DatumConflictGridIds ?? new List<int>()).Distinct().ToList()
                            })
                            .ToList(),
                        SkippedNonLinearGrids = quantizer.Resolver.SkippedGrids
                    },
                    WallsConsidered = wallsConsidered,
                    Audited = plans.Count,
                    Candidates = candidates.Count,
                    AlreadyOnLattice = plans.Count(p => p.Status == "ALREADY-ON-LATTICE"),
                    Skipped = plans.Count(p => p.Status != null && p.Status.StartsWith("SKIP", StringComparison.Ordinal)),
                    BothEndsConnected = plans.Count(p => p.Reason == "both-ends-connected"),
                    OffAxis = plans.Count(p => p.Reason == "off-axis"),
                    BothEndsFree = plans.Count(p => p.BothEndsFree),
                    LengthCleanIfApplied = candidates.Count(p => p.LengthIsCleanAfter),
                    LengthStillDirtyIfApplied = candidates.Count(p => !p.LengthIsCleanAfter),
                    LargeFixes = candidates.Count(p => p.LargeFix),
                    MaxMoveIn = plans.Count > 0 ? Math.Round(plans.Max(p => Math.Abs(p.DeltaIn)), 4) : 0.0,

                    // Audit of the length itself, independent of whether the wall can move. A dirty
                    // length on a both-ends-connected wall is evidence about the walls holding its
                    // ends, so it is counted separately rather than buried in the skip total.
                    LengthsOnLattice = measured.Count(p => p.LengthIsClean),
                    LengthsOffLattice = dirty.Count,
                    LengthsNotMeasured = plans.Count - measured.Count,
                    LengthsOffLatticeCandidates = dirty.Count(p => p.IsCandidate),
                    LengthsOffLatticeBothEndsConnected = dirty.Count(p => p.Reason == "both-ends-connected"),
                    MaxLengthResidualIn = measured.Count > 0 ? Math.Round(measured.Max(p => Math.Abs(p.LengthResidualIn)), 4) : 0.0,

                    ReturnedCount = returned.Count,
                    Targets = returned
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

        private static object Shape(LengthPlan plan)
        {
            return new
            {
                ElementId = plan.Id,
                Category = "Wall",
                TypeName = plan.TypeName,
                Level = plan.LevelName,
                Status = plan.Status,
                Reason = plan.Reason,
                DirectionDeg = Math.Round(plan.DirectionDeg, 4),
                AxisDeviationDeg = Math.Round(plan.AxisDeviationDeg, 6),
                LengthIn = Math.Round(plan.LengthIn, 4),
                LengthAlongAxisIn = Math.Round(plan.LengthAlongAxisIn, 4),
                LengthResidualIn = Math.Round(plan.LengthResidualIn, 4),
                LengthIsClean = plan.LengthIsClean,
                LengthMeasured = plan.LengthMeasured,
                P0ResidualIn = Math.Round(plan.P0ResidualIn, 4),
                P1ResidualIn = Math.Round(plan.P1ResidualIn, 4),
                FreeEnd = plan.FreeEnd,
                BothEndsFree = plan.BothEndsFree,
                RetainedEndResidualIn = Math.Round(plan.RetainedEndResidualIn, 4),
                DeltaIn = Math.Round(plan.DeltaIn, 4),
                TargetLengthIn = Math.Round(plan.TargetLengthIn, 4),
                LengthIsCleanAfter = plan.LengthIsCleanAfter,
                LargeFix = plan.LargeFix,
                DatumGridName = plan.DatumGridName
            };
        }

        public string GetName() => "Detect Length Elements (Pass C)";
    }
}
