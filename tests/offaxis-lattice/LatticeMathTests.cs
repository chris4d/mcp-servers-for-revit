using RevitMCPCommandSet.Utils.OffAxis;
using TUnit.Assertions;
using TUnit.Core;

namespace RevitMCPCommandSet.Lattice.Tests
{
    /// <summary>
    /// Covers the along-axis lattice arithmetic behind length quantization: phase extraction
    /// from a datum, snapping in all three rounding directions, residual wrapping, the
    /// "is the length clean" test, and the angle helpers that decide which grid family anchors
    /// which wall. Values mirror the reference project in revit-mcp-tool-findings.md
    /// (grid 1 at X = 1524.3601 in, a 1/4 in quantum, wall residuals of 0.038/0.102 in).
    /// </summary>
    public class LatticeMathTests
    {
        private const double Eps = 1e-9;
        private const double TolIn = 1e-6;

        /// <summary>Converts inches to feet so tests read in the units the operator thinks in.</summary>
        private static double In(double inches) { return LatticeMath.InchesToFeet(inches); }

        private static double Inches(double feet) { return LatticeMath.FeetToInches(feet); }

        private const double Q = 0.25;

        // ---------------------------------------------------------------- phase

        [Test]
        public async Task PhaseOf_DatumOnLattice_IsZero()
        {
            await Assert.That(Inches(LatticeMath.PhaseOf(In(100.0), In(Q)))).IsEqualTo(0.0).Within(TolIn);
            await Assert.That(Inches(LatticeMath.PhaseOf(0.0, In(Q)))).IsEqualTo(0.0).Within(TolIn);
        }

        [Test]
        public async Task PhaseOf_GridOneDatum_MatchesMeasuredPhase()
        {
            // Grid 1 sits at X = 1524.3601 in, i.e. 0.1101 in past a 1/4 in multiple.
            double phase = LatticeMath.PhaseOf(In(1524.3601), In(Q));
            await Assert.That(Inches(phase)).IsEqualTo(0.1101).Within(1e-4);
        }

        [Test]
        public async Task PhaseOf_NegativeDatum_IsNormalizedIntoOneQuantum()
        {
            double phase = LatticeMath.PhaseOf(In(-0.06), In(Q));
            await Assert.That(Inches(phase)).IsGreaterThan(0.0);
            await Assert.That(Inches(phase)).IsLessThan(Q);
            await Assert.That(Inches(phase)).IsEqualTo(0.19).Within(1e-4);
        }

        [Test]
        public async Task PhaseOf_NonPositiveQuantum_Throws()
        {
            await Assert.That(() => LatticeMath.PhaseOf(1.0, 0.0)).Throws<ArgumentOutOfRangeException>();
            await Assert.That(() => LatticeMath.PhaseOf(1.0, -1.0)).Throws<ArgumentOutOfRangeException>();
        }

        [Test]
        public async Task SpacingPass_NonDefaultQuantum_AnchorsLatticeToTheGridDatum()
        {
            // The Pass B tools take their step from the request (`quantumInches`, default 1/4").
            // This replays their sequence - phase from the nearest grid line, then the element's
            // residual from that grid-anchored lattice - at a 1/2" step, and checks that the
            // lattice repeats every 0.5 in rather than every 0.25 in.
            double quantum = LatticeMath.InchesToFeet(0.5);
            double phase = LatticeMath.PhaseOf(In(1524.3601), quantum);

            // 0.06 in past the datum, then one whole 1/2" step later: same residual.
            await Assert.That(LatticeMath.ResidualInches(In(1524.3601 + 0.06), phase, quantum))
                .IsEqualTo(0.06).Within(1e-6);
            await Assert.That(LatticeMath.ResidualInches(In(1524.3601 + 0.56), phase, quantum))
                .IsEqualTo(0.06).Within(1e-6);

            // 0.44 in past the datum is 0.06 in short of the next lattice line.
            await Assert.That(LatticeMath.ResidualInches(In(1524.3601 + 0.44), phase, quantum))
                .IsEqualTo(-0.06).Within(1e-6);
        }

        // ---------------------------------------------------------------- snapping

        [Test]
        public async Task SnapAlong_Nearest_PicksClosestLatticeLine()
        {
            // 0.06 in above the lattice rounds back down; 0.14 in rounds up to the next line.
            // DeltaInches already returns inches.
            await Assert.That(LatticeMath.DeltaInches(In(0.06), 0.0, In(Q), LatticeRounding.Nearest))
                .IsEqualTo(-0.06).Within(1e-6);
            await Assert.That(LatticeMath.DeltaInches(In(0.14), 0.0, In(Q), LatticeRounding.Nearest))
                .IsEqualTo(0.11).Within(1e-6);
        }

        [Test]
        public async Task SnapAlong_IsIdempotent()
        {
            double s = In(1524.3601) + In(0.102);
            double phase = LatticeMath.PhaseOf(In(1524.3601), In(Q));

            double once = LatticeMath.SnapAlong(s, phase, In(Q), LatticeRounding.Nearest);
            double twice = LatticeMath.SnapAlong(once, phase, In(Q), LatticeRounding.Nearest);

            await Assert.That(Inches(twice)).IsEqualTo(Inches(once)).Within(Eps);
            await Assert.That(Math.Abs(LatticeMath.ResidualInches(once, phase, In(Q)))).IsLessThan(TolIn);
        }

        [Test]
        public async Task SnapAlong_LowerAndUpper_AreDirectional()
        {
            await Assert.That(LatticeMath.DeltaInches(In(0.06), 0.0, In(Q), LatticeRounding.Lower))
                .IsEqualTo(-0.06).Within(1e-6);
            await Assert.That(LatticeMath.DeltaInches(In(0.06), 0.0, In(Q), LatticeRounding.Upper))
                .IsEqualTo(0.19).Within(1e-6);

            await Assert.That(LatticeMath.DeltaInches(In(-0.06), 0.0, In(Q), LatticeRounding.Lower))
                .IsEqualTo(-0.19).Within(1e-6);
            await Assert.That(LatticeMath.DeltaInches(In(-0.06), 0.0, In(Q), LatticeRounding.Upper))
                .IsEqualTo(0.06).Within(1e-6);
        }

        [Test]
        public async Task DeltaInches_SignMatchesResidualDirection()
        {
            // Sitting above the lattice: delta is negative. Below: positive.
            await Assert.That(LatticeMath.DeltaInches(In(0.06), 0.0, In(Q), LatticeRounding.Nearest)).IsLessThan(0.0);
            await Assert.That(LatticeMath.DeltaInches(In(-0.06), 0.0, In(Q), LatticeRounding.Nearest)).IsGreaterThan(0.0);
        }

        [Test]
        public async Task ResidualInches_IsWrappedToHalfQuantum()
        {
            double phase = In(0.05);
            // 0.24 in is 0.06 in below the *next* lattice line, not 0.19 in above this one.
            double residual = LatticeMath.ResidualInches(In(0.24), phase, In(Q));
            await Assert.That(residual).IsEqualTo(-0.06).Within(1e-6);
        }

        [Test]
        public async Task IsOnLattice_UsesTheSharedSnapTolerance()
        {
            double phase = In(0.1101);
            double tolerance = LatticeMath.SnapToleranceInches;

            await Assert.That(LatticeMath.IsOnLattice(phase + In(0.0005), phase, In(Q), tolerance)).IsTrue();
            await Assert.That(LatticeMath.IsOnLattice(phase + In(0.05), phase, In(Q), tolerance)).IsFalse();
        }

        // ---------------------------------------------------------------- ties

        [Test]
        public async Task HalfQuantumTie_ResidualAndDeltaAgreeInDirection()
        {
            // Exactly half a quantum above the lattice: "nearest" is a tie, but whichever way it
            // resolves, the reported residual must carry the opposite sign to the movement.
            // With banker's rounding the two disagreed at even half-multiples, so a fixer could
            // report "0.125 above" and then move the wall further up.
            foreach (double multiple in new[] { 0.5, 1.5, 2.5, 3.5, -0.5, -1.5, -2.5 })
            {
                double s = In(Q * multiple);
                double residual = LatticeMath.ResidualInches(s, 0.0, In(Q));
                double delta = LatticeMath.DeltaInches(s, 0.0, In(Q), LatticeRounding.Nearest);

                await Assert.That(Math.Abs(residual)).IsEqualTo(Q / 2).Within(1e-9);
                await Assert.That(delta).IsEqualTo(-residual).Within(1e-9);
            }
        }

        [Test]
        public async Task IsHalfQuantumTie_DetectsTheMidpointBand()
        {
            await Assert.That(LatticeMath.IsHalfQuantumTie(0.125, Q)).IsTrue();
            await Assert.That(LatticeMath.IsHalfQuantumTie(-0.125, Q)).IsTrue();
            await Assert.That(LatticeMath.IsHalfQuantumTie(0.124, Q)).IsTrue();  // inside tolerance
            await Assert.That(LatticeMath.IsHalfQuantumTie(0.10, Q)).IsFalse();
            await Assert.That(LatticeMath.IsHalfQuantumTie(0.0, Q)).IsFalse();
        }

        [Test]
        public async Task GridAnchoredResidual_IsMeasuredFromTheDatum_NotFromTheElementItself()
        {
            // Pass B measures a wall against a lattice anchored at the grid line. Anchoring the
            // phase at the element's own offset (PhaseOf(offset)) is self-referential: the
            // residual is identically zero, which is how detect_spacing_elements could report
            // "0 off-lattice" while auditing hundreds of walls.
            double q = In(Q);
            double gridP = In(1524.3601);
            double phase = LatticeMath.PhaseOf(gridP, q);
            double wallP = gridP + In(0.035);

            await Assert.That(LatticeMath.ResidualInches(wallP, phase, q)).IsEqualTo(0.035).Within(1e-6);

            double selfReferential = LatticeMath.ResidualInches(In(0.035), LatticeMath.PhaseOf(In(0.035), q), q);
            await Assert.That(selfReferential).IsEqualTo(0.0).Within(1e-9);
        }

        // ---------------------------------------------------------------- clean length

        [Test]
        public async Task IsMultipleOf_SeparatesCleanFromDirtyLengths()
        {
            await Assert.That(LatticeMath.IsMultipleOf(In(150.25), In(Q), In(0.0012))).IsTrue();
            await Assert.That(LatticeMath.IsMultipleOf(In(150.1875), In(Q), In(0.0012))).IsFalse();
        }

        [Test]
        public async Task IsMultipleOf_WorksAcrossCommonQuantums()
        {
            foreach (double quantum in new[] { 0.0625, 0.125, 0.25, 0.5, 1.0 })
            {
                await Assert.That(LatticeMath.IsMultipleOf(In(150.0), In(quantum), In(0.0012))).IsTrue();
                await Assert.That(LatticeMath.IsMultipleOf(In(150.0 + quantum * 0.5), In(quantum), In(0.0012))).IsFalse();
            }
        }

        [Test]
        public async Task FixedEndDatum_MakesLengthAnExactMultiple_EvenWhenRetainedEndIsDirty()
        {
            // Retained end 0.0646 in off the grid lattice; free end 150.1875 in away.
            double fixedS = In(1524.3601) + In(0.0646);
            double freeS = fixedS + In(150.1875);

            double target = LatticeMath.SnapAlong(freeS, fixedS, In(Q), LatticeRounding.Nearest);
            await Assert.That(LatticeMath.IsMultipleOf(target - fixedS, In(Q), In(0.0012))).IsTrue();

            // The same pair under the grid datum would land the endpoint on the grid lattice
            // and leave the length dirty - which is exactly why the detector reports both.
            double gridPhase = LatticeMath.PhaseOf(In(1524.3601), In(Q));
            double gridTarget = LatticeMath.SnapAlong(freeS, gridPhase, In(Q), LatticeRounding.Nearest);
            await Assert.That(LatticeMath.IsOnLattice(gridTarget, gridPhase, In(Q), LatticeMath.SnapToleranceInches)).IsTrue();
            await Assert.That(LatticeMath.IsMultipleOf(gridTarget - fixedS, In(Q), In(0.0012))).IsFalse();
        }

        // ---------------------------------------------------------------- angles

        [Test]
        public async Task LineAngleDelta_FoldsIntoZeroToNinety()
        {
            await Assert.That(LatticeMath.LineAngleDelta(0.0, 0.0)).IsEqualTo(0.0).Within(Eps);
            await Assert.That(LatticeMath.LineAngleDelta(0.0, 90.0)).IsEqualTo(90.0).Within(Eps);
            await Assert.That(LatticeMath.LineAngleDelta(0.0, 179.98)).IsEqualTo(0.02).Within(1e-9);
            await Assert.That(LatticeMath.LineAngleDelta(135.0, 45.0)).IsEqualTo(90.0).Within(Eps);
        }

        [Test]
        public async Task IsPerpendicular_HandlesTheDiagonalFamilies()
        {
            await Assert.That(LatticeMath.IsPerpendicular(45.0, 135.0, 0.1)).IsTrue();
            await Assert.That(LatticeMath.IsPerpendicular(0.0, 90.0, 0.1)).IsTrue();
            await Assert.That(LatticeMath.IsPerpendicular(0.0, 89.95, 0.1)).IsTrue();
            await Assert.That(LatticeMath.IsPerpendicular(0.0, 45.0, 0.1)).IsFalse();
            await Assert.That(LatticeMath.IsPerpendicular(0.0, 0.0, 0.1)).IsFalse();
        }

        [Test]
        public async Task SnapAxisAngleDeg_GivesOneRepresentativePerParallelFamily()
        {
            await Assert.That(LatticeMath.SnapAxisAngleDeg(0.0)).IsEqualTo(0.0).Within(Eps);
            await Assert.That(LatticeMath.SnapAxisAngleDeg(180.0)).IsEqualTo(0.0).Within(Eps);
            await Assert.That(LatticeMath.SnapAxisAngleDeg(90.0)).IsEqualTo(90.0).Within(Eps);
            await Assert.That(LatticeMath.SnapAxisAngleDeg(270.0)).IsEqualTo(90.0).Within(Eps);
            await Assert.That(LatticeMath.SnapAxisAngleDeg(135.0)).IsEqualTo(135.0).Within(Eps);
            await Assert.That(LatticeMath.SnapAxisAngleDeg(315.0)).IsEqualTo(135.0).Within(Eps);
            await Assert.That(LatticeMath.SnapAxisAngleDeg(44.9)).IsEqualTo(45.0).Within(Eps);
            await Assert.That(LatticeMath.SnapAxisAngleDeg(179.9)).IsEqualTo(0.0).Within(Eps);
        }

        [Test]
        public async Task AxisDeviationDeg_MeasuresTheGapToTheCanonicalAxis()
        {
            await Assert.That(LatticeMath.AxisDeviationDeg(0.04)).IsEqualTo(0.04).Within(1e-9);
            await Assert.That(LatticeMath.AxisDeviationDeg(179.96)).IsEqualTo(0.04).Within(1e-9);
            await Assert.That(LatticeMath.AxisDeviationDeg(45.05)).IsEqualTo(0.05).Within(1e-9);
            // Deliberately angled content (the 11.68 degree splay pair) must report far outside
            // the 0.1 degree gate rather than being rounded onto the axis.
            await Assert.That(LatticeMath.AxisDeviationDeg(11.68)).IsGreaterThan(10.0);
        }

        // ---------------------------------------------------------------- precision

        [Test]
        public async Task LargeCoordinates_KeepSnappingAccurate()
        {
            // Far-from-origin models: 1e6 ft is ~190 miles, well inside double precision but
            // enough that a naive modulo implementation would lose the phase.
            double s = 1000000.0 + In(0.07);
            double phase = LatticeMath.PhaseOf(1000000.0, In(Q));

            double delta = LatticeMath.DeltaInches(s, phase, In(Q), LatticeRounding.Nearest);
            await Assert.That(Math.Abs(delta)).IsLessThan(0.13);
            await Assert.That(Math.Abs(LatticeMath.ResidualInches(
                LatticeMath.SnapAlong(s, phase, In(Q), LatticeRounding.Nearest), phase, In(Q)))).IsLessThan(TolIn);
        }
    }
}
