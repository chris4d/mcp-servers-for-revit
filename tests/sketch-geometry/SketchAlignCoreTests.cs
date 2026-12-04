using SketchCommandSet.Geometry;
using TUnit.Assertions;
using TUnit.Core;

namespace SketchCommandSet.Geometry.Tests
{
    /// <summary>
    /// Covers the matching gates and the loop solver. The shapes mirror conditions measured in a
    /// real project: parallel drafting slop from 0.05in to 1.0in, a perpendicular jog that runs
    /// into a face, collinear faces split by openings, and grazing wall ends.
    /// </summary>
    public class SketchAlignCoreTests
    {
        private const double Eps = 1e-6;

        private static Pt2 P(double x, double y) { return new Pt2(x, y); }
        private static double In(double inches) { return SketchUnits.InchesToFeet(inches); }

        private static TargetLine FaceX(double y, double x0, double x1, double offsetInches)
        {
            // A wall face running along +X at height y, offset outward by the given amount.
            return new TargetLine
            {
                Origin = P(x0, y + In(offsetInches)),
                Dir = P(1, 0),
                Normal = P(0, 1),
                ExtentMin = 0,
                ExtentMax = x1 - x0,
                SourceId = 101,
                SourceKind = "Wall",
                Label = "wall 101"
            };
        }

        /// <summary>20ft x 12ft counter-clockwise rectangle with its bottom edge on y = 0.</summary>
        private static Seg2[] Rectangle()
        {
            return new[]
            {
                new Seg2(P(0, 0), P(20, 0)),
                new Seg2(P(20, 0), P(20, 12)),
                new Seg2(P(20, 12), P(0, 12)),
                new Seg2(P(0, 12), P(0, 0))
            };
        }

        private static AlignOptions Options()
        {
            return new AlignOptions();
        }

        [Test]
        public async Task ParallelOffsetWithinTolerance_IsMatchedAndClosesExactly()
        {
            Seg2[] segs = Rectangle();
            var targets = new[] { FaceX(0, 0, 20, 0.5) };
            var o = Options();

            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, targets, o);
            await Assert.That(matches[0].Status).IsEqualTo(MatchStatus.Matched);
            await Assert.That(matches[0].DistanceFt).IsEqualTo(In(0.5)).Within(In(0.001));
            await Assert.That(matches[0].Translation.X).IsEqualTo(0.0).Within(Eps);
            await Assert.That(matches[0].Translation.Y).IsEqualTo(In(0.5)).Within(Eps);

            LoopSolveResult solve = SketchAlignCore.SolveLoop(segs, matches, targets, o);
            await Assert.That(solve.Ok).IsTrue();

            // Bottom edge lands on the face; the two side edges follow it.
            await Assert.That(solve.Vertices[0].Y).IsEqualTo(In(0.5)).Within(Eps);
            await Assert.That(solve.Vertices[1].Y).IsEqualTo(In(0.5)).Within(Eps);
            await Assert.That(solve.Vertices[2].Y).IsEqualTo(12.0).Within(Eps);
            await Assert.That(solve.Vertices[3].Y).IsEqualTo(12.0).Within(Eps);
            await Assert.That(solve.Vertices[0].X).IsEqualTo(0.0).Within(Eps);
            await Assert.That(solve.Vertices[1].X).IsEqualTo(20.0).Within(Eps);

            await Assert.That(solve.SegmentChanged[0]).IsTrue();
            await Assert.That(solve.SegmentChanged[1]).IsTrue();
            await Assert.That(solve.SegmentChanged[2]).IsFalse();
            await Assert.That(solve.SegmentChanged[3]).IsTrue();
        }

        [Test]
        public async Task OffsetBeyondTolerance_IsNoTarget()
        {
            Seg2[] segs = Rectangle();
            var targets = new[] { FaceX(0, 0, 20, 1.5) };

            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, targets, Options());
            await Assert.That(matches[0].Status).IsEqualTo(MatchStatus.NoTarget);
        }

        [Test]
        public async Task PerpendicularNearTouch_IsAngleRejected()
        {
            // Measured in the live model: a segment running 0.126in from a wall face while
            // running perpendicular to it. Distance alone would corrupt it.
            var segs = new[] { new Seg2(P(0, 0), P(20, 0)) };
            var targets = new[]
            {
                new TargetLine
                {
                    Origin = P(10 + In(0.126), 0),
                    Dir = P(0, 1),
                    Normal = P(1, 0),
                    ExtentMin = 0,
                    ExtentMax = 12,
                    SourceId = 7,
                    SourceKind = "Wall"
                }
            };

            SegmentMatch m = SketchAlignCore.MatchSegment(0, segs[0], targets, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.AngleRejected);
            await Assert.That(m.IsMatched).IsFalse();
        }

        [Test]
        public async Task AlreadyCoincident_IsAlreadyAlignedAndMakesNoChanges()
        {
            Seg2[] segs = Rectangle();
            var targets = new[] { FaceX(0, 0, 20, 0.0) };
            var o = Options();

            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, targets, o);
            await Assert.That(matches[0].Status).IsEqualTo(MatchStatus.AlreadyAligned);
            await Assert.That(matches[0].Translation.Length).IsEqualTo(0.0).Within(Eps);

            LoopSolveResult solve = SketchAlignCore.SolveLoop(segs, matches, targets, o);
            await Assert.That(solve.Ok).IsTrue();
            await Assert.That(solve.ChangedSegmentCount).IsEqualTo(0);
            await Assert.That(solve.MaxVertexMoveFt).IsEqualTo(0.0).Within(Eps);
        }

        [Test]
        public async Task CollinearNeighboursOnSameFace_ProjectTheSharedVertex()
        {
            // A wall face split by an opening: two collinear sketch segments land on one plane.
            var segs = new[]
            {
                new Seg2(P(0, 0), P(10, 0)),
                new Seg2(P(10, 0), P(20, 0)),
                new Seg2(P(20, 0), P(20, 12)),
                new Seg2(P(20, 12), P(0, 12)),
                new Seg2(P(0, 12), P(0, 0))
            };
            var targets = new[] { FaceX(0, 0, 20, 0.5) };
            var o = Options();

            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, targets, o);
            await Assert.That(matches[0].Status).IsEqualTo(MatchStatus.Matched);
            await Assert.That(matches[1].Status).IsEqualTo(MatchStatus.Matched);

            LoopSolveResult solve = SketchAlignCore.SolveLoop(segs, matches, targets, o);
            await Assert.That(solve.Ok).IsTrue();

            // The shared vertex rides onto the plane; it must not fall back to a midpoint.
            await Assert.That(solve.Vertices[1].X).IsEqualTo(10.0).Within(Eps);
            await Assert.That(solve.Vertices[1].Y).IsEqualTo(In(0.5)).Within(Eps);
        }

        [Test]
        public async Task UnmatchedNeighbour_ExtendsWithoutRotating()
        {
            Seg2[] segs = Rectangle();
            var targets = new[] { FaceX(0, 0, 20, 0.5) };
            var o = Options();

            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, targets, o);
            LoopSolveResult solve = SketchAlignCore.SolveLoop(segs, matches, targets, o);
            await Assert.That(solve.Ok).IsTrue();

            var side = new Seg2(solve.Vertices[1], solve.Vertices[2]);
            await Assert.That(side.Dir.X).IsEqualTo(0.0).Within(Eps);
            await Assert.That(side.Dir.Y).IsEqualTo(1.0).Within(Eps);
            await Assert.That(side.Length).IsEqualTo(12.0 - In(0.5)).Within(In(0.001));
        }

        [Test]
        public async Task SegmentGrazingWallEnd_IsOverlapRejected()
        {
            // Wall occupies x = 18..28; the 20ft segment only overlaps 2ft of it.
            var seg = new Seg2(P(0, 0), P(20, 0));
            var targets = new[]
            {
                new TargetLine
                {
                    Origin = P(18, In(0.5)),
                    Dir = P(1, 0),
                    Normal = P(0, 1),
                    ExtentMin = 0,
                    ExtentMax = 10,
                    SourceId = 55,
                    SourceKind = "Wall"
                }
            };

            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, targets, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.OverlapRejected);
        }

        [Test]
        public async Task EquidistantOpposingFaces_IsAmbiguous()
        {
            var seg = new Seg2(P(0, 0), P(20, 0));
            var targets = new[]
            {
                new TargetLine { Origin = P(0, In(0.5)), Dir = P(1, 0), Normal = P(0, 1), ExtentMin = 0, ExtentMax = 20, SourceId = 1, SourceKind = "Wall" },
                new TargetLine { Origin = P(0, -In(0.5)), Dir = P(1, 0), Normal = P(0, -1), ExtentMin = 0, ExtentMax = 20, SourceId = 2, SourceKind = "Wall" }
            };

            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, targets, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.Ambiguous);
            await Assert.That(m.IsMatched).IsFalse();
        }

        [Test]
        public async Task DuplicateCoplanarFaces_AreNotAmbiguous()
        {
            // Multi-solid wall geometry can yield two faces on the same plane and side.
            var seg = new Seg2(P(0, 0), P(20, 0));
            var targets = new[]
            {
                new TargetLine { Origin = P(0, In(0.5)), Dir = P(1, 0), Normal = P(0, 1), ExtentMin = 0, ExtentMax = 20, SourceId = 1, SourceKind = "Wall" },
                new TargetLine { Origin = P(0, In(0.5)), Dir = P(1, 0), Normal = P(0, 1), ExtentMin = 0, ExtentMax = 20, SourceId = 2, SourceKind = "Wall" }
            };

            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, targets, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.Matched);
        }

        [Test]
        public async Task ShallowAngleNeighbour_ExceedingMoveCap_IsRejected()
        {
            // Neighbour is 1.25in away (outside tolerance) but only 0.17deg off parallel, so
            // closing the corner would swing the vertex many feet.
            var segs = new[]
            {
                new Seg2(P(0, 0), P(100, 0)),
                new Seg2(P(100, 0), P(100, In(3.5))),
                new Seg2(P(100, In(3.5)), P(0, 0))
            };
            var targets = new[] { FaceX(0, 0, 100, 0.5) };
            var o = Options();

            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, targets, o);
            await Assert.That(matches[0].Status).IsEqualTo(MatchStatus.Matched);
            await Assert.That(matches[2].Status).IsEqualTo(MatchStatus.NoTarget);

            LoopSolveResult solve = SketchAlignCore.SolveLoop(segs, matches, targets, o);
            await Assert.That(solve.Ok).IsFalse();
            await Assert.That(solve.Reason != null).IsTrue();
            await Assert.That(solve.Reason.IndexOf("maxMoveInches", System.StringComparison.Ordinal) >= 0).IsTrue();
        }

        [Test]
        public async Task SelfIntersectingLoop_IsRejected()
        {
            var segs = new[]
            {
                new Seg2(P(0, 0), P(20, 0)),
                new Seg2(P(20, 0), P(0, 12)),
                new Seg2(P(0, 12), P(20, 12)),
                new Seg2(P(20, 12), P(0, 0))
            };
            var targets = new TargetLine[0];

            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, targets, Options());
            LoopSolveResult solve = SketchAlignCore.SolveLoop(segs, matches, targets, Options());

            await Assert.That(solve.Ok).IsFalse();
            await Assert.That(solve.Reason.IndexOf("self-intersects", System.StringComparison.Ordinal) >= 0).IsTrue();
        }

        [Test]
        public async Task CollinearReversal_IsRejected()
        {
            var segs = new[]
            {
                new Seg2(P(0, 0), P(10, 0)),
                new Seg2(P(10, 0), P(5, 0)),
                new Seg2(P(5, 0), P(0, 12)),
                new Seg2(P(0, 12), P(0, 0))
            };
            var targets = new TargetLine[0];

            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, targets, Options());
            LoopSolveResult solve = SketchAlignCore.SolveLoop(segs, matches, targets, Options());

            await Assert.That(solve.Ok).IsFalse();
            await Assert.That(solve.Reason.IndexOf("collinear reversal", System.StringComparison.Ordinal) >= 0).IsTrue();
        }

        [Test]
        public async Task TooShortSegment_IsIgnored()
        {
            // 0.012in, below the 1/16in minimum.
            var seg = new Seg2(P(0, 0), P(0.001, 0));
            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, new[] { FaceX(0, 0, 20, 0.1) }, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.TooShort);
        }

        [Test]
        public async Task NoTargets_AllSegmentsUnmatched()
        {
            Seg2[] segs = Rectangle();
            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, new TargetLine[0], Options());
            for (int i = 0; i < matches.Length; i++)
                await Assert.That(matches[i].Status).IsEqualTo(MatchStatus.NoTarget);
        }

        [Test]
        public async Task RotatedFrame_ProducesEquivalentTranslation()
        {
            // The core works in sketch-plane coordinates, so rotating the whole problem must
            // rotate the answer. This is what lets a sloped roof plane reuse the same solver.
            const double deg = 37.0;
            double rad = deg * System.Math.PI / 180.0;
            double c = System.Math.Cos(rad), s = System.Math.Sin(rad);

            System.Func<Pt2, Pt2> rot = p => P(p.X * c - p.Y * s, p.X * s + p.Y * c);
            System.Func<Pt2, Pt2> rotInv = p => P(p.X * c + p.Y * s, -p.X * s + p.Y * c);

            var segs = new[]
            {
                new Seg2(rot(P(0, 0)), rot(P(20, 0))),
                new Seg2(rot(P(20, 0)), rot(P(20, 12))),
                new Seg2(rot(P(20, 12)), rot(P(0, 12))),
                new Seg2(rot(P(0, 12)), rot(P(0, 0)))
            };
            var face = FaceX(0, 0, 20, 0.5);
            var targets = new[]
            {
                new TargetLine
                {
                    Origin = rot(face.Origin),
                    Dir = rot(face.Dir),
                    Normal = rot(face.Normal),
                    ExtentMin = 0,
                    ExtentMax = 20,
                    SourceId = 101,
                    SourceKind = "Wall"
                }
            };

            var o = Options();
            SegmentMatch[] matches = SketchAlignCore.MatchLoop(segs, targets, o);
            await Assert.That(matches[0].Status).IsEqualTo(MatchStatus.Matched);

            LoopSolveResult solve = SketchAlignCore.SolveLoop(segs, matches, targets, o);
            await Assert.That(solve.Ok).IsTrue();

            // Rotate the translation back into the original frame; it must be the vertical 0.5in.
            Pt2 back = rotInv(matches[0].Translation);
            await Assert.That(System.Math.Abs(back.X)).IsLessThan(In(0.001));
            await Assert.That(back.Y).IsEqualTo(In(0.5)).Within(In(0.001));

            double moved = solve.Vertices[0].DistanceTo(segs[0].A);
            await Assert.That(moved).IsEqualTo(In(0.5)).Within(In(0.001));
        }

        [Test]
        public async Task SignedAreaAndInteriorSide_ReportGapVersusOverlap()
        {
            Seg2[] ccw = Rectangle();
            var pts = new[] { ccw[0].A, ccw[1].A, ccw[2].A, ccw[3].A };
            double area = SketchAlignCore.SignedArea(pts);
            await Assert.That(area > 0).IsTrue();

            // Moving the bottom edge up is moving toward the interior: the sketch was short.
            await Assert.That(SketchAlignCore.TranslationMovesIntoInterior(P(1, 0), P(0, In(0.5)), area)).IsTrue();
            // Moving it down is moving away from the interior: the sketch overlapped the face.
            await Assert.That(SketchAlignCore.TranslationMovesIntoInterior(P(1, 0), P(0, -In(0.5)), area)).IsFalse();

            var cw = new[] { pts[0], pts[3], pts[2], pts[1] };
            double cwArea = SketchAlignCore.SignedArea(cw);
            await Assert.That(cwArea < 0).IsTrue();
            await Assert.That(SketchAlignCore.TranslationMovesIntoInterior(P(1, 0), P(0, In(0.5)), cwArea)).IsFalse();
        }

        [Test]
        public async Task SegmentsIntersect_DetectsCrossingAndRejectsParallel()
        {
            await Assert.That(SketchAlignCore.SegmentsIntersect(P(0, 0), P(10, 0), P(5, -5), P(5, 5))).IsTrue();
            await Assert.That(SketchAlignCore.SegmentsIntersect(P(0, 0), P(10, 0), P(0, 1), P(10, 1))).IsFalse();
        }

        [Test]
        public async Task AlreadyAlignedBetweenTwoFaces_IsNotReportedAmbiguous()
        {
            // Seen live: an edge 0.001in from two opposing faces of a thin wall. There is nothing
            // to move, so it must not be reported as an ambiguous decision.
            var seg = new Seg2(P(0, 0), P(20, 0));
            var targets = new[]
            {
                new TargetLine { Origin = P(0, In(0.005)), Dir = P(1, 0), Normal = P(0, 1), ExtentMin = 0, ExtentMax = 20, SourceId = 1, SourceKind = "Wall" },
                new TargetLine { Origin = P(0, -In(0.005)), Dir = P(1, 0), Normal = P(0, -1), ExtentMin = 0, ExtentMax = 20, SourceId = 2, SourceKind = "Wall" }
            };

            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, targets, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.AlreadyAligned);
        }

        [Test]
        public async Task AngleRejected_ReportsTheOffendingAngle()
        {
            var seg = new Seg2(P(0, 0), P(20, 0));
            var targets = new[]
            {
                new TargetLine { Origin = P(10 + In(0.126), 0), Dir = P(0, 1), Normal = P(1, 0), ExtentMin = 0, ExtentMax = 12, SourceId = 7, SourceKind = "Wall" }
            };

            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, targets, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.AngleRejected);
            await Assert.That(m.AngleDevDeg).IsEqualTo(90.0).Within(0.001);
            await Assert.That(m.DistanceFt).IsEqualTo(In(0.126)).Within(In(0.001));
        }

        [Test]
        public async Task OverlapRejected_ReportsTheRejectedDistance()
        {
            var seg = new Seg2(P(0, 0), P(20, 0));
            var targets = new[]
            {
                new TargetLine { Origin = P(18, In(0.5)), Dir = P(1, 0), Normal = P(0, 1), ExtentMin = 0, ExtentMax = 10, SourceId = 55, SourceKind = "Wall" }
            };

            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, targets, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.OverlapRejected);
            await Assert.That(m.DistanceFt).IsEqualTo(In(0.5)).Within(In(0.001));
            await Assert.That(m.AngleDevDeg).IsEqualTo(0.0).Within(0.001);
            await Assert.That(m.OverlapFt).IsEqualTo(2.0).Within(0.01);
        }

        [Test]
        public async Task EndCap_WithinItsTighterTolerance_IsMatched()
        {
            var seg = new Seg2(P(0, 0), P(0, 12));          // runs across the wall
            var targets = new[]
            {
                new TargetLine
                {
                    Origin = P(In(0.25), 0), Dir = P(0, 1), Normal = P(1, 0),
                    ExtentMin = 0, ExtentMax = 12, SourceId = 77, SourceKind = "WallEnd", IsEndCap = true
                }
            };

            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, targets, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.Matched);
            await Assert.That(m.DistanceFt).IsEqualTo(In(0.25)).Within(In(0.001));
        }

        [Test]
        public async Task EndCap_BeyondItsTighterTolerance_IsNotMatched()
        {
            // 0.75in is inside the 1in face tolerance but outside the 0.5in end-cap tolerance.
            var seg = new Seg2(P(0, 0), P(0, 12));
            var targets = new[]
            {
                new TargetLine
                {
                    Origin = P(In(0.75), 0), Dir = P(0, 1), Normal = P(1, 0),
                    ExtentMin = 0, ExtentMax = 12, SourceId = 77, SourceKind = "WallEnd", IsEndCap = true
                }
            };

            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, targets, Options());
            await Assert.That(m.Status).IsEqualTo(MatchStatus.NoTarget);

            // The same geometry as a side face is matched, which is the whole point of the split.
            targets[0].IsEndCap = false;
            SegmentMatch asFace = SketchAlignCore.MatchSegment(0, seg, targets, Options());
            await Assert.That(asFace.Status).IsEqualTo(MatchStatus.Matched);
        }

        [Test]
        public async Task EndCap_ToleranceIsConfigurable()
        {
            var seg = new Seg2(P(0, 0), P(0, 12));
            var targets = new[]
            {
                new TargetLine
                {
                    Origin = P(In(0.75), 0), Dir = P(0, 1), Normal = P(1, 0),
                    ExtentMin = 0, ExtentMax = 12, SourceId = 77, SourceKind = "WallEnd", IsEndCap = true
                }
            };

            AlignOptions o = AlignOptions.FromInches(1.0, 1.0, 6.0, 1.0, 0.01, 0.01, 0.0625, endCapToleranceIn: 1.0);
            SegmentMatch m = SketchAlignCore.MatchSegment(0, seg, targets, o);
            await Assert.That(m.Status).IsEqualTo(MatchStatus.Matched);
        }
    }
}
