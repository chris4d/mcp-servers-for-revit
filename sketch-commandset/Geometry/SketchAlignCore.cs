using System;
using System.Collections.Generic;

namespace SketchCommandSet.Geometry
{
    /// <summary>
    /// Unit helpers. All geometry in this file is expressed in Revit internal units
    /// (decimal feet); user-facing parameters are inches and are converted at the edge.
    /// </summary>
    public static class SketchUnits
    {
        public const double FeetPerInch = 1.0 / 12.0;
        public const double InchesPerFoot = 12.0;

        public static double InchesToFeet(double inches) { return inches * FeetPerInch; }
        public static double FeetToInches(double feet) { return feet * InchesPerFoot; }
    }

    /// <summary>
    /// Revit-free 2D point. The command set never passes <c>XYZ</c> into this core; the
    /// adapter projects world geometry onto the sketch plane and hands over plain doubles.
    /// That is what lets the same solver serve horizontal floors and sloped roof planes.
    /// </summary>
    public struct Pt2
    {
        public readonly double X;
        public readonly double Y;

        public Pt2(double x, double y) { X = x; Y = y; }

        public static Pt2 Zero { get { return new Pt2(0.0, 0.0); } }

        public static Pt2 operator +(Pt2 a, Pt2 b) { return new Pt2(a.X + b.X, a.Y + b.Y); }
        public static Pt2 operator -(Pt2 a, Pt2 b) { return new Pt2(a.X - b.X, a.Y - b.Y); }
        public static Pt2 operator *(Pt2 a, double s) { return new Pt2(a.X * s, a.Y * s); }

        public double Dot(Pt2 o) { return X * o.X + Y * o.Y; }
        public double Cross(Pt2 o) { return X * o.Y - Y * o.X; }
        public double Length { get { return Math.Sqrt(X * X + Y * Y); } }
        public double DistanceTo(Pt2 o) { return (this - o).Length; }

        /// <summary>Left-hand normal of this vector (rotated +90 degrees).</summary>
        public Pt2 LeftNormal() { return new Pt2(-Y, X); }

        /// <summary>Right-hand normal of this vector (rotated -90 degrees).</summary>
        public Pt2 RightNormal() { return new Pt2(Y, -X); }

        public Pt2 Normalized()
        {
            double l = Length;
            return l < 1e-12 ? Pt2.Zero : new Pt2(X / l, Y / l);
        }

        public override string ToString()
        {
            return "(" + Math.Round(X, 6) + ", " + Math.Round(Y, 6) + ")";
        }
    }

    /// <summary>A straight sketch segment in sketch-plane coordinates.</summary>
    public struct Seg2
    {
        public readonly Pt2 A;
        public readonly Pt2 B;

        public Seg2(Pt2 a, Pt2 b) { A = a; B = b; }

        public double Length { get { return A.DistanceTo(B); } }
        public Pt2 Dir { get { return (B - A).Normalized(); } }
        public Pt2 Mid { get { return new Pt2((A.X + B.X) * 0.5, (A.Y + B.Y) * 0.5); } }

        public Seg2 Translate(Pt2 t) { return new Seg2(A + t, B + t); }
    }

    /// <summary>
    /// A line the sketch may be aligned to, expressed in sketch-plane coordinates.
    /// <see cref="ExtentMin"/>/<see cref="ExtentMax"/> bound the source element's own
    /// footprint along <see cref="Dir"/> (parameter t measured from <see cref="Origin"/>),
    /// which is what keeps a sketch edge from snapping to a wall it merely grazes.
    /// </summary>
    public class TargetLine
    {
        public Pt2 Origin { get; set; }
        public Pt2 Dir { get; set; }
        public Pt2 Normal { get; set; }

        public double ExtentMin { get; set; }
        public double ExtentMax { get; set; }

        public int SourceId { get; set; }
        public string SourceKind { get; set; }
        public string Label { get; set; }

        /// <summary>
        /// True when this target is a wall end cap (the plane across the wall at a free end) rather
        /// than a face running along it. End caps use their own, tighter tolerance.
        /// </summary>
        public bool IsEndCap { get; set; }

        public TargetLine() { Dir = new Pt2(1.0, 0.0); Normal = new Pt2(0.0, 1.0); }

        public double ExtentLength { get { return Math.Max(0.0, ExtentMax - ExtentMin); } }

        public Pt2 PointAt(double t) { return Origin + Dir * t; }

        /// <summary>Signed perpendicular distance; positive on the <see cref="Normal"/> side.</summary>
        public double SignedDistanceTo(Pt2 p) { return (p - Origin).Dot(Normal); }

        public double DistanceTo(Pt2 p) { return Math.Abs(SignedDistanceTo(p)); }

        /// <summary>Parameter of the projection of <paramref name="p"/> along <see cref="Dir"/>.</summary>
        public double ParameterOf(Pt2 p) { return (p - Origin).Dot(Dir); }

        /// <summary>True when both targets describe the same plane (same side, same offset).</summary>
        public bool CoplanarWith(TargetLine other, double normalDotTolerance = 0.999, double offsetToleranceFt = 1e-4)
        {
            if (other == null) return false;
            if (Math.Abs(Normal.Dot(other.Normal)) < normalDotTolerance) return false;
            return Math.Abs(SignedDistanceTo(other.Origin)) <= offsetToleranceFt;
        }
    }

    /// <summary>Thresholds for matching and solving. All lengths in feet.</summary>
    public class AlignOptions
    {
        /// <summary>Max perpendicular distance from a sketch segment to a target line.</summary>
        public double ToleranceFt = SketchUnits.InchesToFeet(1.0);

        /// <summary>
        /// Max distance to a wall end cap. Deliberately tighter than <see cref="ToleranceFt"/>:
        /// an edge that stops a long way short of a wall end is more likely a deliberate setback
        /// than drafting slop.
        /// </summary>
        public double EndCapToleranceFt = SketchUnits.InchesToFeet(0.5);

        /// <summary>Max angular difference between the segment and the target (filter only, never rotates).</summary>
        public double MaxAngleDeg = 1.0;

        /// <summary>Absolute minimum lateral overlap required with the target's extent.</summary>
        public double MinOverlapFt = SketchUnits.InchesToFeet(6.0);

        /// <summary>Overlap required as a fraction of the shorter of segment / target extent.</summary>
        public double MinOverlapFraction = 0.25;

        /// <summary>Safety cap on vertex movement; an element exceeding it is skipped.</summary>
        public double MaxMoveFt = SketchUnits.InchesToFeet(1.0);

        /// <summary>At or below this distance a segment is treated as already aligned (no churn).</summary>
        public double AlreadyAlignedFt = SketchUnits.InchesToFeet(0.01);

        /// <summary>Two competing faces closer than this are reported as ambiguous and skipped.</summary>
        public double AmbiguityFt = SketchUnits.InchesToFeet(0.01);

        /// <summary>Shortest allowed segment after solving (1/16 in).</summary>
        public double MinSegmentLengthFt = SketchUnits.InchesToFeet(0.0625);

        public static AlignOptions FromInches(double toleranceIn, double maxAngleDeg, double minOverlapIn,
                                              double maxMoveIn, double alreadyAlignedIn, double ambiguityIn,
                                              double minSegmentLengthIn, double endCapToleranceIn = 0.5)
        {
            return new AlignOptions
            {
                ToleranceFt = SketchUnits.InchesToFeet(toleranceIn),
                EndCapToleranceFt = SketchUnits.InchesToFeet(endCapToleranceIn),
                MaxAngleDeg = maxAngleDeg,
                MinOverlapFt = SketchUnits.InchesToFeet(minOverlapIn),
                MaxMoveFt = SketchUnits.InchesToFeet(maxMoveIn),
                AlreadyAlignedFt = SketchUnits.InchesToFeet(alreadyAlignedIn),
                AmbiguityFt = SketchUnits.InchesToFeet(ambiguityIn),
                MinSegmentLengthFt = SketchUnits.InchesToFeet(minSegmentLengthIn)
            };
        }
    }

    public enum MatchStatus
    {
        /// <summary>No parallel target within tolerance (openings, free edges).</summary>
        NoTarget,
        /// <summary>A parallel target exists within tolerance but the lateral overlap is insufficient.</summary>
        OverlapRejected,
        /// <summary>A target is within tolerance but not parallel enough (e.g. a jog running into a face).</summary>
        AngleRejected,
        /// <summary>Two different faces are effectively equidistant; picking one would be a coin flip.</summary>
        Ambiguous,
        /// <summary>Within <see cref="AlignOptions.AlreadyAlignedFt"/> of the face; nothing to do.</summary>
        AlreadyAligned,
        /// <summary>Matched and a translation was computed.</summary>
        Matched,
        /// <summary>Segment shorter than the minimum length; ignored.</summary>
        TooShort
    }

    /// <summary>Result of matching one sketch segment against the target set.</summary>
    public class SegmentMatch
    {
        public int SegmentIndex { get; set; }
        public MatchStatus Status { get; set; }
        public int TargetIndex { get; set; } = -1;

        /// <summary>Signed perpendicular offset before the fix (feet). Positive on the target normal side.</summary>
        public double SignedOffsetFt { get; set; }
        public double DistanceFt { get; set; }
        public double AngleDevDeg { get; set; }
        public double OverlapFt { get; set; }

        /// <summary>Perpendicular translation that lands the segment on the target line (feet).</summary>
        public Pt2 Translation { get; set; }

        public bool IsMatched { get { return Status == MatchStatus.Matched; } }
        public bool HasTarget { get { return Status == MatchStatus.Matched || Status == MatchStatus.AlreadyAligned; } }
    }

    /// <summary>Result of re-closing one sketch loop around the computed translations.</summary>
    public class LoopSolveResult
    {
        public bool Ok { get; set; }
        public string Reason { get; set; }
        public Pt2[] Vertices { get; set; }
        public bool[] SegmentChanged { get; set; }
        public double MaxVertexMoveFt { get; set; }
        public double MaxSegmentMoveFt { get; set; }
        public int ChangedSegmentCount { get; set; }
    }

    /// <summary>
    /// Pure-geometry engine: match straight sketch segments to target lines, then re-close the
    /// loop by ray-ray intersection of adjacent supporting lines. No Revit types, so it is
    /// exercised directly by the TUnit suite.
    /// </summary>
    public static class SketchAlignCore
    {
        private const double ParallelEpsilon = 1e-9;

        private class Candidate
        {
            public int Index;
            public double Dist;
            public double Signed;
            public double Angle;
            public double Overlap;
        }

        /// <summary>Matches every segment of a loop. Never mutates the segments.</summary>
        public static SegmentMatch[] MatchLoop(IList<Seg2> segments, IList<TargetLine> targets, AlignOptions options)
        {
            var result = new SegmentMatch[segments.Count];
            for (int i = 0; i < segments.Count; i++)
                result[i] = MatchSegment(i, segments[i], targets, options);
            return result;
        }

        /// <summary>
        /// Matches one segment to the nearest parallel target line within tolerance, subject to
        /// angular and lateral-overlap gates. Ambiguity between two materially different faces
        /// is reported rather than guessed.
        /// </summary>
        public static SegmentMatch MatchSegment(int index, Seg2 seg, IList<TargetLine> targets, AlignOptions o)
        {
            var m = new SegmentMatch { SegmentIndex = index, Status = MatchStatus.NoTarget };

            double len = seg.Length;
            if (len < o.MinSegmentLengthFt) { m.Status = MatchStatus.TooShort; return m; }
            if (targets == null || targets.Count == 0) return m;

            Pt2 dir = seg.Dir;
            Pt2 mid = seg.Mid;

            Candidate bestAngleRejected = null;
            Candidate bestOverlapRejected = null;
            var candidates = new List<Candidate>();

            for (int i = 0; i < targets.Count; i++)
            {
                TargetLine t = targets[i];
                if (t == null) continue;

                double dot = Math.Abs(dir.Dot(t.Dir));
                if (dot > 1.0) dot = 1.0;
                double angleDeg = Math.Acos(dot) * 180.0 / Math.PI;
                double signed = t.SignedDistanceTo(mid);
                double dist = Math.Abs(signed);

                if (angleDeg > o.MaxAngleDeg)
                {
                    // Keep the closest-to-parallel reject so the report can say by how much.
                    if (bestAngleRejected == null || angleDeg < bestAngleRejected.Angle)
                        bestAngleRejected = new Candidate
                        {
                            Index = i, Dist = dist, Signed = signed, Angle = angleDeg, Overlap = 0.0
                        };
                    continue;
                }

                // End caps carry their own, tighter tolerance: an edge that stops well short of a
                // wall end is more likely a deliberate setback than drafting slop.
                double tolerance = t.IsEndCap ? o.EndCapToleranceFt : o.ToleranceFt;
                if (dist > tolerance) continue;

                double sa = t.ParameterOf(seg.A);
                double sb = t.ParameterOf(seg.B);
                double lo = Math.Min(sa, sb);
                double hi = Math.Max(sa, sb);
                double overlap = Math.Min(hi, t.ExtentMax) - Math.Max(lo, t.ExtentMin);

                double needed = Math.Max(o.MinOverlapFt, o.MinOverlapFraction * Math.Min(len, t.ExtentLength));
                if (overlap < needed)
                {
                    if (bestOverlapRejected == null || dist < bestOverlapRejected.Dist)
                        bestOverlapRejected = new Candidate
                        {
                            Index = i, Dist = dist, Signed = signed, Angle = angleDeg, Overlap = overlap
                        };
                    continue;
                }

                candidates.Add(new Candidate
                {
                    Index = i,
                    Dist = dist,
                    Signed = signed,
                    Angle = angleDeg,
                    Overlap = overlap
                });
            }

            if (candidates.Count == 0)
            {
                // Prefer the overlap reject: a parallel face in range is the more actionable story.
                Candidate rejected = bestOverlapRejected ?? bestAngleRejected;
                if (rejected != null)
                {
                    m.Status = bestOverlapRejected != null ? MatchStatus.OverlapRejected : MatchStatus.AngleRejected;
                    m.TargetIndex = rejected.Index;
                    m.DistanceFt = rejected.Dist;
                    m.SignedOffsetFt = rejected.Signed;
                    m.AngleDevDeg = rejected.Angle;
                    m.OverlapFt = rejected.Overlap;
                    return m;
                }
                return m;
            }

            candidates.Sort(delegate (Candidate a, Candidate b) { return a.Dist.CompareTo(b.Dist); });
            Candidate best = candidates[0];
            TargetLine bestTarget = targets[best.Index];

            m.TargetIndex = best.Index;
            m.DistanceFt = best.Dist;
            m.SignedOffsetFt = best.Signed;
            m.AngleDevDeg = best.Angle;
            m.OverlapFt = best.Overlap;

            // An edge already sitting on the plane needs no decision, even when two faces of a
            // thin wall are both within a hair of it — there is nothing to move either way.
            if (best.Dist <= o.AlreadyAlignedFt)
            {
                m.Status = MatchStatus.AlreadyAligned;
                return m;
            }

            // Only a materially different face counts as ambiguous; duplicate coplanar faces
            // from multi-solid wall geometry are equivalent targets.
            for (int i = 1; i < candidates.Count; i++)
            {
                Candidate c = candidates[i];
                if (c.Dist - best.Dist > o.AmbiguityFt) break;
                TargetLine other = targets[c.Index];
                if (other.Normal.Dot(bestTarget.Normal) < 0.99)
                {
                    m.Status = MatchStatus.Ambiguous;
                    return m;
                }
            }

            m.Status = MatchStatus.Matched;
            m.Translation = bestTarget.Normal * (-best.Signed);
            return m;
        }

        /// <summary>
        /// Rebuilds a closed loop after the matched segments were translated. Each vertex is the
        /// intersection of the two adjacent supporting lines, so the result closes exactly.
        /// Translation only: directions are never rotated.
        /// </summary>
        public static LoopSolveResult SolveLoop(IList<Seg2> segments, IList<SegmentMatch> matches,
                                                IList<TargetLine> targets, AlignOptions o)
        {
            var result = new LoopSolveResult();
            int n = segments == null ? 0 : segments.Count;
            if (n < 3) { result.Reason = "loop has fewer than 3 segments"; return result; }

            var original = new Pt2[n];
            var rayOrigin = new Pt2[n];
            var rayDir = new Pt2[n];

            for (int i = 0; i < n; i++)
            {
                original[i] = segments[i].A;
                SegmentMatch m = matches[i];
                Pt2 translation = (m != null && m.IsMatched) ? m.Translation : Pt2.Zero;
                rayOrigin[i] = segments[i].A + translation;
                rayDir[i] = segments[i].Dir;
            }

            var vertices = new Pt2[n];

            for (int i = 0; i < n; i++)
            {
                int prev = (i - 1 + n) % n;

                Pt2? hit = IntersectRays(rayOrigin[prev], rayDir[prev], rayOrigin[i], rayDir[i]);
                if (hit.HasValue) { vertices[i] = hit.Value; continue; }

                // Adjacent supporting lines are parallel. Two collinear segments are normal when a
                // wall face is split by an opening; a 180-degree reversal is not.
                if (rayDir[prev].Dot(rayDir[i]) < 0.0)
                {
                    result.Reason = "collinear reversal at vertex " + i;
                    return result;
                }

                SegmentMatch mp = matches[prev];
                SegmentMatch mc = matches[i];
                TargetLine tp = (mp != null && mp.HasTarget) ? targets[mp.TargetIndex] : null;
                TargetLine tc = (mc != null && mc.HasTarget) ? targets[mc.TargetIndex] : null;

                if (tp != null && tc != null && tp.CoplanarWith(tc))
                {
                    // Both neighbours landed on the same plane: the shared vertex rides along.
                    double signed = tp.SignedDistanceTo(original[i]);
                    vertices[i] = original[i] - tp.Normal * signed;
                }
                else if (tp == null && tc == null)
                {
                    vertices[i] = original[i];
                }
                else
                {
                    result.Reason = "collinear neighbours resolved inconsistently at vertex " + i;
                    return result;
                }
            }

            var changed = new bool[n];
            double maxVertexMove = 0.0;

            for (int i = 0; i < n; i++)
            {
                double d = vertices[i].DistanceTo(original[i]);
                if (d > maxVertexMove) maxVertexMove = d;
            }

            for (int i = 0; i < n; i++)
            {
                var solved = new Seg2(vertices[i], vertices[(i + 1) % n]);

                if (solved.Length < o.MinSegmentLengthFt)
                {
                    result.Reason = "segment " + i + " collapses below the minimum length";
                    return result;
                }

                if (solved.Dir.Dot(segments[i].Dir) <= 0.0)
                {
                    result.Reason = "segment " + i + " reverses direction";
                    return result;
                }

                changed[i] = vertices[i].DistanceTo(segments[i].A) > 1e-9
                          || vertices[(i + 1) % n].DistanceTo(segments[i].B) > 1e-9;
            }

            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    if (j == i + 1) continue;
                    if (i == 0 && j == n - 1) continue;

                    if (SegmentsIntersect(vertices[i], vertices[(i + 1) % n],
                                          vertices[j], vertices[(j + 1) % n]))
                    {
                        result.Reason = "solved loop self-intersects at segments " + i + "/" + j;
                        return result;
                    }
                }
            }

            if (maxVertexMove > o.MaxMoveFt)
            {
                result.Reason = "vertex movement "
                    + Math.Round(SketchUnits.FeetToInches(maxVertexMove), 4)
                    + " in exceeds maxMoveInches";
                return result;
            }

            int changedCount = 0;
            double maxSegmentMove = 0.0;
            for (int i = 0; i < n; i++)
            {
                if (changed[i]) changedCount++;
                SegmentMatch m = matches[i];
                if (m != null && m.IsMatched)
                {
                    double mag = m.Translation.Length;
                    if (mag > maxSegmentMove) maxSegmentMove = mag;
                }
            }

            result.Ok = true;
            result.Vertices = vertices;
            result.SegmentChanged = changed;
            result.MaxVertexMoveFt = maxVertexMove;
            result.MaxSegmentMoveFt = maxSegmentMove;
            result.ChangedSegmentCount = changedCount;
            return result;
        }

        /// <summary>2D ray-ray intersection. Returns null when the directions are parallel.</summary>
        public static Pt2? IntersectRays(Pt2 p1, Pt2 d1, Pt2 p2, Pt2 d2)
        {
            double cross = d1.Cross(d2);
            if (Math.Abs(cross) < ParallelEpsilon) return null;

            double dx = p2.X - p1.X;
            double dy = p2.Y - p1.Y;
            double t = (dx * d2.Y - dy * d2.X) / cross;
            return new Pt2(p1.X + t * d1.X, p1.Y + t * d1.Y);
        }

        /// <summary>True when two segments cross or overlap collinearly.</summary>
        public static bool SegmentsIntersect(Pt2 a1, Pt2 a2, Pt2 b1, Pt2 b2, double eps = 1e-9)
        {
            double d1 = (a2 - a1).Cross(b1 - a1);
            double d2 = (a2 - a1).Cross(b2 - a1);
            double d3 = (b2 - b1).Cross(a1 - b1);
            double d4 = (b2 - b1).Cross(a2 - b1);

            bool straddleA = (d1 > eps && d2 < -eps) || (d1 < -eps && d2 > eps);
            bool straddleB = (d3 > eps && d4 < -eps) || (d3 < -eps && d4 > eps);
            if (straddleA && straddleB) return true;

            if (Math.Abs(d1) <= eps && OnSegment(a1, a2, b1, eps)) return true;
            if (Math.Abs(d2) <= eps && OnSegment(a1, a2, b2, eps)) return true;
            if (Math.Abs(d3) <= eps && OnSegment(b1, b2, a1, eps)) return true;
            if (Math.Abs(d4) <= eps && OnSegment(b1, b2, a2, eps)) return true;

            return false;
        }

        private static bool OnSegment(Pt2 p, Pt2 q, Pt2 r, double eps)
        {
            return r.X >= Math.Min(p.X, q.X) - eps && r.X <= Math.Max(p.X, q.X) + eps
                && r.Y >= Math.Min(p.Y, q.Y) - eps && r.Y <= Math.Max(p.Y, q.Y) + eps;
        }

        /// <summary>Signed area of a closed polygon. Positive means counter-clockwise.</summary>
        public static double SignedArea(IList<Pt2> loop)
        {
            double area = 0.0;
            int n = loop.Count;
            for (int i = 0; i < n; i++) area += loop[i].Cross(loop[(i + 1) % n]);
            return 0.5 * area;
        }

        /// <summary>
        /// True when a translation moves a segment toward the loop's interior. Lets the report say
        /// whether the sketch was short of the face (gap) or overlapping it.
        /// </summary>
        public static bool TranslationMovesIntoInterior(Pt2 segmentDir, Pt2 translation, double signedArea)
        {
            Pt2 interiorNormal = signedArea >= 0.0 ? segmentDir.LeftNormal() : segmentDir.RightNormal();
            return translation.Dot(interiorNormal) > 0.0;
        }

        /// <summary>Human-readable reason for a non-matched status.</summary>
        public static string DescribeStatus(MatchStatus status)
        {
            switch (status)
            {
                case MatchStatus.NoTarget: return "no parallel wall face within tolerance";
                case MatchStatus.OverlapRejected: return "parallel face in range but no lateral overlap";
                case MatchStatus.AngleRejected: return "nearest face not parallel enough";
                case MatchStatus.Ambiguous: return "equidistant between two faces";
                case MatchStatus.AlreadyAligned: return "already aligned";
                case MatchStatus.Matched: return "matched";
                case MatchStatus.TooShort: return "segment too short";
                default: return status.ToString();
            }
        }
    }
}
