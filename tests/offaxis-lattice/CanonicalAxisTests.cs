using RevitMCPCommandSet.Utils.OffAxis;
using TUnit.Assertions;
using TUnit.Core;

namespace RevitMCPCommandSet.Lattice.Tests
{
    /// <summary>
    /// Regression cover for the orientation-dependent normal that corrupted the spacing audit.
    ///
    /// The perpendicular coordinate is the line midpoint projected onto the normal (-uy, ux).
    /// Before canonicalization that normal flipped sign when the same line was drawn the other
    /// way, so a vertical grid drawn downward reported p = +X while one drawn upward reported
    /// p = -X. The reported phase then shifted by half a quantum, and on Emerald Bay that
    /// produced false "off lattice" findings of exactly 0.033 in on the Y families and 0.101 in
    /// on the X families, for walls that sat exactly on the lattice.
    ///
    /// These tests pin the invariant, not a particular sign: whatever convention the normal
    /// uses, a line and its reverse must agree, and a family of consistent grids must report no
    /// phase spread. All coordinates are passed in Revit internal units (decimal feet).
    /// </summary>
    public class CanonicalAxisTests
    {
        private const double TolIn = 1e-6;
        private const double Q = 0.25;

        private static double In(double inches) { return LatticeMath.InchesToFeet(inches); }

        private static double Inches(double feet) { return LatticeMath.FeetToInches(feet); }

        [Test]
        public async Task CanonicalAxis_VerticalLineAndItsReverse_Agree()
        {
            double ux1, uy1, ux2, uy2;
            LatticeMath.CanonicalAxis(0.0, 10.0, out ux1, out uy1);
            LatticeMath.CanonicalAxis(0.0, -10.0, out ux2, out uy2);

            await Assert.That(ux1).IsEqualTo(ux2).Within(TolIn);
            await Assert.That(uy1).IsEqualTo(uy2).Within(TolIn);
            await Assert.That(uy1).IsGreaterThan(0.0);
        }

        [Test]
        public async Task CanonicalAxis_HorizontalLineAndItsReverse_Agree()
        {
            double ux1, uy1, ux2, uy2;
            LatticeMath.CanonicalAxis(10.0, 0.0, out ux1, out uy1);
            LatticeMath.CanonicalAxis(-10.0, 0.0, out ux2, out uy2);

            await Assert.That(ux1).IsEqualTo(ux2).Within(TolIn);
            await Assert.That(uy1).IsEqualTo(uy2).Within(TolIn);
            await Assert.That(ux1).IsGreaterThan(0.0);
        }

        [Test]
        public async Task NormalProjection_VerticalGrid_IsOrientationIndependent()
        {
            // A vertical grid at X = 416.9496 in (grid 1 on Emerald Bay), drawn either way.
            double x = In(416.9496);
            double up = LatticeMath.NormalProjection(x, 0.0, x, 100.0);
            double down = LatticeMath.NormalProjection(x, 100.0, x, 0.0);

            await Assert.That(Inches(up)).IsEqualTo(Inches(down)).Within(TolIn);
        }

        [Test]
        public async Task NormalProjection_HorizontalGrid_IsOrientationIndependent()
        {
            // Grid A sits at Y = 773.6085 in on Emerald Bay.
            double y = In(773.6085);
            double right = LatticeMath.NormalProjection(0.0, y, 100.0, y);
            double left = LatticeMath.NormalProjection(100.0, y, 0.0, y);

            await Assert.That(Inches(right)).IsEqualTo(Inches(left)).Within(TolIn);
        }

        [Test]
        public async Task VerticalGrid_IsOnLatticeInEitherOrientation()
        {
            // The regression: one orientation used to land at 0.1996 in and the other at
            // 0.0504 in, a wrapped discrepancy of 0.1008 in that surfaced as
            // MaxPhaseSpreadIn = 0.1011 on the 90-degree family.
            double x = In(416.9496);
            double pUp = LatticeMath.NormalProjection(x, 0.0, x, 100.0);
            double pDown = LatticeMath.NormalProjection(x, 100.0, x, 0.0);

            double phaseUp = LatticeMath.PhaseOf(pUp, In(Q));
            double phaseDown = LatticeMath.PhaseOf(pDown, In(Q));

            await Assert.That(Inches(phaseUp)).IsEqualTo(Inches(phaseDown)).Within(TolIn);
            await Assert.That(LatticeMath.ResidualInches(pUp, phaseUp, In(Q))).IsEqualTo(0.0).Within(TolIn);
            await Assert.That(LatticeMath.ResidualInches(pDown, phaseDown, In(Q))).IsEqualTo(0.0).Within(TolIn);
        }

        [Test]
        public async Task HorizontalGrid_IsOnLatticeInEitherOrientation()
        {
            double y = In(773.6085);
            double pRight = LatticeMath.NormalProjection(0.0, y, 100.0, y);
            double pLeft = LatticeMath.NormalProjection(100.0, y, 0.0, y);

            double phaseRight = LatticeMath.PhaseOf(pRight, In(Q));
            double phaseLeft = LatticeMath.PhaseOf(pLeft, In(Q));

            await Assert.That(Inches(phaseRight)).IsEqualTo(Inches(phaseLeft)).Within(TolIn);
            await Assert.That(LatticeMath.ResidualInches(pRight, phaseRight, In(Q))).IsEqualTo(0.0).Within(TolIn);
            await Assert.That(LatticeMath.ResidualInches(pLeft, phaseLeft, In(Q))).IsEqualTo(0.0).Within(TolIn);
        }

        [Test]
        public async Task SingleFamilyOfConsistentGrids_ReportsNoSpread()
        {
            // Every vertical grid on the project, as X in inches. They must share one phase, so
            // the datum report's MaxPhaseSpreadIn must stay inside the snap tolerance. Before the
            // fix this family reported 0.1011 in of spread against grids that agree to 0.0007 in.
            double[] xs =
            {
                -53.0504, 270.9496, 416.9496, 583.9496, 949.9496,
                1130.9496, 1200.9498, 1334.9491, 1417.4491, 1571.4498
            };

            double phase0 = LatticeMath.PhaseOf(
                LatticeMath.NormalProjection(In(xs[0]), 0.0, In(xs[0]), 1.0), In(Q));

            double maxSpreadIn = 0.0;
            foreach (var x in xs)
            {
                double p = LatticeMath.NormalProjection(In(x), 0.0, In(x), 1.0);
                double d = Math.Abs(Inches(LatticeMath.PhaseDistance(
                    LatticeMath.PhaseOf(p, In(Q)), phase0, In(Q))));
                if (d > maxSpreadIn) maxSpreadIn = d;
            }

            await Assert.That(maxSpreadIn <= LatticeMath.SnapToleranceInches).IsTrue();
        }
    }
}
