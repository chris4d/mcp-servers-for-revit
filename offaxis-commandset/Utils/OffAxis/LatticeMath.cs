using System;

namespace RevitMCPCommandSet.Utils.OffAxis
{
    /// <summary>
    /// Rounding direction when snapping a coordinate onto the lattice.
    /// <see cref="Lower"/> always moves toward -infinity, <see cref="Upper"/> toward +infinity.
    /// The caller maps user-facing "shrink"/"grow" onto these using the sign of the distance to
    /// the retained end, because shrinking a wall can mean moving the free end either way.
    /// </summary>
    public enum LatticeRounding
    {
        Nearest = 0,
        Lower = 1,
        Upper = 2
    }

    /// <summary>
    /// Revit-free lattice arithmetic for along-axis (Pass C) length quantization.
    ///
    /// Everything here works on a single scalar coordinate <c>s</c> in Revit internal units
    /// (decimal feet). The command set projects a wall's endpoints onto the wall's canonical
    /// axis to obtain <c>s</c> and never hands <c>XYZ</c> to this class. That keeps the math
    /// unit-testable (tests/offaxis-lattice links this file directly, the same trick
    /// tests/sketch-geometry uses for its geometry core) and lets one implementation serve
    /// walls at any angle.
    ///
    /// The lattice is <c>phase + k * quantum</c>. <c>phase</c> is what makes a result
    /// "relative to the Revit grids": a phase taken from a perpendicular grid anchors the
    /// lattice to that grid, while a phase taken from the retained endpoint makes the
    /// resulting length an exact multiple of the quantum.
    /// </summary>
    public static class LatticeMath
    {
        public const double FeetPerInch = 1.0 / 12.0;
        public const double InchesPerFoot = 12.0;

        /// <summary>Default quantum: 1/4 inch, matching the Pass B spacing lattice.</summary>
        public const double DefaultQuantumInches = 0.25;

        /// <summary>
        /// Below this a coordinate counts as already on the lattice. 0.0012 in is the threshold
        /// Pass B already uses, so the two passes agree on what "on lattice" means.
        /// </summary>
        public const double SnapToleranceInches = 0.0012;

        /// <summary>
        /// A residual within this distance of quantum/2 is equidistant from two lattice lines, so
        /// "nearest" has no defensible answer. Same value as <see cref="SnapToleranceInches"/>.
        /// </summary>
        public const double HalfQuantumToleranceInches = SnapToleranceInches;

        /// <summary>
        /// Relative epsilon for "this datum is exactly on the lattice". Generous enough to
        /// absorb the modulo trap (a ratio that lands 1e-16 below an integer) and far below any
        /// real modelling tolerance.
        /// </summary>
        private const double PhaseEpsilonRatio = 1e-9;

        public static double InchesToFeet(double inches) { return inches * FeetPerInch; }

        public static double FeetToInches(double feet) { return feet * InchesPerFoot; }

        /// <summary>
        /// Lattice phase of <paramref name="datumFt"/>, normalized into [0, quantumFt).
        /// A datum already on the lattice yields 0, so an origin-anchored lattice is just a
        /// grid-anchored lattice whose datum happens to sit on a multiple.
        /// </summary>
        public static double PhaseOf(double datumFt, double quantumFt)
        {
            RequireQuantum(quantumFt);

            // Measure from the *nearest* lattice line rather than using floor(datum/quantum):
            // when that ratio lands a hair below an integer (8.333.../0.02083... = 399.9999),
            // floor drops a whole quantum and reports a phase of ~quantum instead of ~0. That
            // is a full-lattice offset, which turns every residual into +/-quantum.
            double residual = datumFt - quantumFt * Math.Round(datumFt / quantumFt);

            // Treat floating-point dust as "exactly on the lattice" so the phase is a clean 0.
            if (Math.Abs(residual) <= quantumFt * PhaseEpsilonRatio) residual = 0.0;

            double phase = residual;
            if (phase < 0.0) phase += quantumFt;
            if (phase >= quantumFt) phase -= quantumFt;
            return phase;
        }

        /// <summary>
        /// Signed distance between two phases, wrapped into (-quantum/2, +quantum/2].
        /// This is also the signed residual of a coordinate from its nearest lattice line, so
        /// one function answers "how far off the lattice is this, and in which direction".
        /// </summary>
        public static double PhaseDistance(double phaseAFt, double phaseBFt, double quantumFt)
        {
            RequireQuantum(quantumFt);

            double d = phaseAFt - phaseBFt;
            // AwayFromZero, matching SnapAlong. With the default (banker's) rounding the two
            // disagreed at exact half-quantum residuals: the reported residual pointed one way
            // and the applied move went the other, so "DeltaInBefore" could describe a movement
            // in the opposite direction to the one committed.
            d -= quantumFt * Math.Round(d / quantumFt, MidpointRounding.AwayFromZero);
            return d;
        }

        /// <summary>
        /// Nearest (or Lower/Upper) lattice value to <paramref name="sFt"/>.
        /// Snapping is idempotent: snapping an on-lattice value returns it unchanged.
        /// </summary>
        public static double SnapAlong(double sFt, double phaseFt, double quantumFt, LatticeRounding rounding)
        {
            RequireQuantum(quantumFt);

            double k = (sFt - phaseFt) / quantumFt;
            double snapped;
            switch (rounding)
            {
                case LatticeRounding.Lower:
                    snapped = Math.Floor(k);
                    break;
                case LatticeRounding.Upper:
                    snapped = Math.Ceiling(k);
                    break;
                default:
                    snapped = Math.Round(k, MidpointRounding.AwayFromZero);
                    break;
            }

            return phaseFt + snapped * quantumFt;
        }

        /// <summary>Signed movement, in inches, required to put <paramref name="sFt"/> on the lattice.</summary>
        public static double DeltaInches(double sFt, double phaseFt, double quantumFt, LatticeRounding rounding)
        {
            return FeetToInches(SnapAlong(sFt, phaseFt, quantumFt, rounding) - sFt);
        }

        /// <summary>
        /// Signed residual of <paramref name="sFt"/> from the nearest lattice line, in inches.
        /// Positive means the coordinate sits above the lattice and must come down to snap.
        /// </summary>
        public static double ResidualInches(double sFt, double phaseFt, double quantumFt)
        {
            return FeetToInches(PhaseDistance(sFt, phaseFt, quantumFt));
        }

        /// <summary>True when <paramref name="sFt"/> is within <paramref name="toleranceInches"/> of the lattice.</summary>
        public static bool IsOnLattice(double sFt, double phaseFt, double quantumFt, double toleranceInches)
        {
            return Math.Abs(ResidualInches(sFt, phaseFt, quantumFt)) <= toleranceInches;
        }

        /// <summary>
        /// True when the coordinate sits at the midpoint between two lattice lines, i.e. exactly
        /// quantum/2 from both. "Nearest" cannot choose between them, and the choice changes the
        /// pairwise spacing to every neighbouring element, so callers should report the tie
        /// instead of silently rounding.
        /// </summary>
        public static bool IsHalfQuantumTie(double residualInches, double quantumInches, double toleranceInches = HalfQuantumToleranceInches)
        {
            RequireQuantum(quantumInches);
            return Math.Abs(Math.Abs(residualInches) - quantumInches * 0.5) <= toleranceInches;
        }

        /// <summary>
        /// True when <paramref name="lengthFt"/> is an exact multiple of the quantum within
        /// tolerance. This is the test that separates "the endpoint is on the lattice" from
        /// "the length is a clean number" - they differ whenever the retained end is itself
        /// off the lattice.
        /// </summary>
        public static bool IsMultipleOf(double lengthFt, double quantumFt, double toleranceFt)
        {
            RequireQuantum(quantumFt);

            double k = lengthFt / quantumFt;
            return Math.Abs(lengthFt - quantumFt * Math.Round(k)) <= toleranceFt;
        }

        /// <summary>Normalizes an angle in degrees into [0, 180), the line-direction range.</summary>
        public static double NormalizeAngle180(double deg)
        {
            if (double.IsNaN(deg) || double.IsInfinity(deg)) return 0.0;

            double a = deg % 180.0;
            if (a < 0.0) a += 180.0;
            if (a >= 180.0) a -= 180.0;
            return a;
        }

        /// <summary>
        /// Canonical unit direction for a line: the +X half-plane, or +Y when vertical.
        ///
        /// The perpendicular coordinate used by the spacing audit is the midpoint projected onto
        /// the line normal (-uy, ux). That normal flips sign when the same line is drawn the other
        /// way, so a grid drawn downward reports p = +X while one drawn upward reports p = -X.
        /// The reported angle was already normalized, but p was not, so a family's grids appeared
        /// to disagree about their phase by half a quantum (0.033 in for the Y families, 0.101 in
        /// for the X families on Emerald Bay) and every residual measured against a flipped grid
        /// was wrong by that amount.
        ///
        /// Canonicalizing here makes the normal independent of curve orientation, so p, the phase
        /// report and every residual derived from them are orientation-free.
        /// </summary>
        public static void CanonicalAxis(double dx, double dy, out double ux, out double uy)
        {
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len <= 0.0 || double.IsNaN(len) || double.IsInfinity(len))
            {
                ux = 1.0;
                uy = 0.0;
                return;
            }

            ux = dx / len;
            uy = dy / len;

            if (ux < 0.0 || (Math.Abs(ux) <= 1e-12 && uy < 0.0))
            {
                ux = -ux;
                uy = -uy;
            }
        }

        /// <summary>
        /// Perpendicular coordinate of the midpoint of (a,b) relative to the canonical axis.
        /// Orientation-free by construction; this is the value the spacing lattice is measured on.
        /// </summary>
        public static double NormalProjection(double ax, double ay, double bx, double by)
        {
            double ux, uy;
            CanonicalAxis(bx - ax, by - ay, out ux, out uy);
            return (ax + bx) / 2.0 * (-uy) + (ay + by) / 2.0 * ux;
        }

        /// <summary>
        /// Smallest difference between two line directions, modulo 180, in [0, 90].
        /// 0 means parallel, 90 means perpendicular.
        /// </summary>
        public static double LineAngleDelta(double aDeg, double bDeg)
        {
            double d = Math.Abs(NormalizeAngle180(aDeg) - NormalizeAngle180(bDeg));
            if (d > 90.0) d = 180.0 - d;
            return d;
        }

        public static bool IsParallel(double aDeg, double bDeg, double toleranceDeg)
        {
            return LineAngleDelta(aDeg, bDeg) <= toleranceDeg;
        }

        public static bool IsPerpendicular(double aDeg, double bDeg, double toleranceDeg)
        {
            return Math.Abs(LineAngleDelta(aDeg, bDeg) - 90.0) <= toleranceDeg;
        }

        /// <summary>
        /// Snaps a line direction to its canonical axis: the nearest multiple of 45 degrees,
        /// normalized into [0, 180). Parallel walls therefore share one axis representative
        /// regardless of which way their curve happens to run, which is what keeps a lattice
        /// from mirroring itself between a wall at 0 degrees and one at 180 degrees.
        /// </summary>
        public static double SnapAxisAngleDeg(double deg)
        {
            double a = Math.Round(NormalizeAngle180(deg) / 45.0, MidpointRounding.AwayFromZero) * 45.0;
            if (a >= 180.0) a -= 180.0;
            if (a < 0.0) a += 180.0;
            return a;
        }

        /// <summary>
        /// Angular distance of a line direction from its canonical axis, in degrees.
        /// Folded through <see cref="LineAngleDelta"/> so a wall at 179.9 degrees reports 0.1
        /// rather than 179.9.
        /// </summary>
        public static double AxisDeviationDeg(double deg)
        {
            return LineAngleDelta(deg, SnapAxisAngleDeg(deg));
        }

        private static void RequireQuantum(double quantumFt)
        {
            if (double.IsNaN(quantumFt) || double.IsInfinity(quantumFt) || quantumFt <= 0.0)
                throw new ArgumentOutOfRangeException("quantumFt", "Lattice quantum must be a positive, finite length.");
        }
    }
}
