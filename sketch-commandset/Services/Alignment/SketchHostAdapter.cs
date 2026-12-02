using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevitMCPCommandSet.Utils.OffAxis;
using SketchCommandSet.Geometry;

namespace SketchCommandSet.Services.Alignment
{
    /// <summary>One straight sketch segment plus the model curve that carries it.</summary>
    public class SketchSegment
    {
        public ModelCurve Curve { get; set; }
        public Line Line { get; set; }
        public int ElementId { get; set; }
    }

    /// <summary>One closed boundary loop of a sketch profile.</summary>
    public class SketchLoop
    {
        public List<SketchSegment> Segments { get; set; } = new List<SketchSegment>();
        public int NonLineCurveCount { get; set; }
        public string Note { get; set; }

        public bool IsUsable { get { return NonLineCurveCount == 0 && Segments.Count >= 3; } }
    }

    /// <summary>
    /// A sketch-based host flattened onto its sketch plane. All alignment math runs in this
    /// 2D frame, so a horizontal floor and a sloped roof plane are handled identically.
    /// </summary>
    public class SketchContext
    {
        private Plane _plane;

        public Element Host { get; set; }
        public int HostId { get; set; }
        public string Category { get; set; }
        public string TypeName { get; set; }
        public string LevelName { get; set; }
        public Sketch Sketch { get; set; }
        public BoundingBoxXYZ Bounds { get; set; }
        public List<SketchLoop> Loops { get; set; } = new List<SketchLoop>();

        /// <summary>
        /// Setting the plane derives an orthonormal basis from its normal. Plane.XVec/YVec are
        /// avoided deliberately: the off-axis set reaches them by reflection with a fallback,
        /// which is a signal that their availability varies across Revit versions.
        /// </summary>
        public Plane Plane
        {
            get { return _plane; }
            set
            {
                _plane = value;
                BuildBasis();
            }
        }

        public XYZ Origin { get; private set; }
        public XYZ BasisX { get; private set; }
        public XYZ BasisY { get; private set; }
        public XYZ Normal { get; private set; }

        private void BuildBasis()
        {
            Origin = null;
            BasisX = null;
            BasisY = null;
            Normal = null;
            if (_plane == null) return;

            Origin = _plane.Origin;
            XYZ normal = Unit(_plane.Normal);
            if (normal == null) return;

            XYZ helper = Math.Abs(normal.Z) < 0.9 ? XYZ.BasisZ : XYZ.BasisX;
            XYZ x = Unit(helper.CrossProduct(normal));
            if (x == null) return;

            XYZ y = Unit(normal.CrossProduct(x));
            if (y == null) return;

            Normal = normal;
            BasisX = x;
            BasisY = y;
        }

        public Pt2 To2D(XYZ p)
        {
            if (BasisX == null) throw new InvalidOperationException("Sketch plane basis is not available");
            XYZ d = p - Origin;
            return new Pt2(d.DotProduct(BasisX), d.DotProduct(BasisY));
        }

        public XYZ To3D(Pt2 p)
        {
            if (BasisX == null) throw new InvalidOperationException("Sketch plane basis is not available");
            return Origin + BasisX * p.X + BasisY * p.Y;
        }

        private static XYZ Unit(XYZ v)
        {
            double length = v.GetLength();
            if (length < 1e-9) return null;
            return new XYZ(v.X / length, v.Y / length, v.Z / length);
        }
    }

    /// <summary>
    /// Adapter for one sketch-based element family. Adding support for a new sketch-based
    /// element means writing one of these and registering it; the engine does not change.
    /// </summary>
    public interface ISketchHostAdapter
    {
        string CategoryName { get; }
        bool Supports(Element element);
        bool TryBuild(Document document, Element element, out SketchContext context);
    }

    /// <summary>Floor support via <c>Floor.SketchId</c> and <c>Sketch.Profile</c>.</summary>
    public class FloorSketchAdapter : ISketchHostAdapter
    {
        private const double EndpointTolerance = 0.001;

        public string CategoryName { get { return "Floor"; } }

        public bool Supports(Element element)
        {
            return element is Floor;
        }

        public bool TryBuild(Document document, Element element, out SketchContext context)
        {
            context = null;
            var floor = element as Floor;
            if (floor == null) return false;

            ElementId sketchId = floor.SketchId;
            if (sketchId == null || sketchId == ElementId.InvalidElementId) return false;

            var sketch = document.GetElement(sketchId) as Sketch;
            if (sketch == null) return false;

            Plane plane = null;
            if (sketch.SketchPlane != null)
            {
                try { plane = sketch.SketchPlane.GetPlane(); } catch { plane = null; }
            }
            if (plane == null) plane = HorizontalPlaneAt(document, floor);
            if (plane == null) return false;

            context = new SketchContext
            {
                Host = floor,
                HostId = floor.Id.GetIntValue(),
                Category = CategoryName,
                TypeName = ElementInfo.SafeTypeName(document, floor),
                LevelName = ElementInfo.SafeLevelName(document, floor),
                Plane = plane,
                Sketch = sketch,
                Bounds = ElementInfo.SafeBounds(floor)
            };

            // Model curves are the editable carriers; the profile curves are the geometry.
            var modelCurves = new List<ModelCurve>();
            try
            {
                foreach (ElementId id in sketch.GetAllElements())
                {
                    var mc = document.GetElement(id) as ModelCurve;
                    if (mc != null) modelCurves.Add(mc);
                }
            }
            catch { }

            CurveArrArray profile = sketch.Profile;
            if (profile == null) return context.Loops.Count > 0;

            for (int li = 0; li < profile.Size; li++)
            {
                CurveArray loop = profile.get_Item(li);
                var entry = new SketchLoop();

                for (int ci = 0; ci < loop.Size; ci++)
                {
                    Curve curve = loop.get_Item(ci);
                    var line = curve as Line;
                    if (line == null)
                    {
                        entry.NonLineCurveCount++;
                        continue;
                    }

                    ModelCurve carrier = FindCarrier(modelCurves, line);
                    entry.Segments.Add(new SketchSegment
                    {
                        Curve = carrier,
                        Line = line,
                        ElementId = carrier != null ? carrier.Id.GetIntValue() : -1
                    });
                }

                if (entry.NonLineCurveCount > 0)
                    entry.Note = entry.NonLineCurveCount + " non-line curve(s); loop skipped";

                context.Loops.Add(entry);
            }

            return true;
        }

        private static ModelCurve FindCarrier(List<ModelCurve> curves, Line line)
        {
            XYZ a0 = line.GetEndPoint(0);
            XYZ a1 = line.GetEndPoint(1);

            for (int i = 0; i < curves.Count; i++)
            {
                var candidate = curves[i].GeometryCurve as Line;
                if (candidate == null) continue;

                XYZ b0 = candidate.GetEndPoint(0);
                XYZ b1 = candidate.GetEndPoint(1);

                bool forward = b0.DistanceTo(a0) < EndpointTolerance && b1.DistanceTo(a1) < EndpointTolerance;
                bool reverse = b0.DistanceTo(a1) < EndpointTolerance && b1.DistanceTo(a0) < EndpointTolerance;
                if (forward || reverse) return curves[i];
            }
            return null;
        }

        private static Plane HorizontalPlaneAt(Document document, Floor floor)
        {
            BoundingBoxXYZ bb = ElementInfo.SafeBounds(floor);
            if (bb != null)
                return Plane.CreateByOriginAndBasis(new XYZ(0, 0, bb.Min.Z), XYZ.BasisX, XYZ.BasisY);

            var level = document.GetElement(floor.LevelId) as Level;
            if (level != null)
                return Plane.CreateByOriginAndBasis(new XYZ(0, 0, level.Elevation), XYZ.BasisX, XYZ.BasisY);

            return null;
        }

    }

    /// <summary>Version-neutral element metadata lookups, shared by adapters and reporting.</summary>
    internal static class ElementInfo
    {
        internal static BoundingBoxXYZ SafeBounds(Element element)
        {
            try { return element.get_BoundingBox(null); } catch { return null; }
        }

        internal static string SafeTypeName(Document document, Element element)
        {
            try
            {
                Element type = document.GetElement(element.GetTypeId());
                return type != null ? type.Name : null;
            }
            catch { return null; }
        }

        internal static string SafeLevelName(Document document, Element element)
        {
            try
            {
                var level = document.GetElement(element.LevelId) as Level;
                return level != null ? level.Name : null;
            }
            catch { return null; }
        }
    }

    /// <summary>Resolves the adapter for an element. New sketch-based hosts register here.</summary>
    public static class SketchAdapterRegistry
    {
        private static readonly List<ISketchHostAdapter> Adapters = new List<ISketchHostAdapter>
        {
            new FloorSketchAdapter()
        };

        public static IList<ISketchHostAdapter> All { get { return Adapters; } }

        public static IEnumerable<string> CategoryNames
        {
            get { return Adapters.Select(a => a.CategoryName); }
        }

        public static bool TryBuild(Document document, Element element, out SketchContext context, out ISketchHostAdapter adapter)
        {
            context = null;
            adapter = null;
            if (element == null) return false;

            for (int i = 0; i < Adapters.Count; i++)
            {
                if (!Adapters[i].Supports(element)) continue;
                if (!Adapters[i].TryBuild(document, element, out context)) return false;
                adapter = Adapters[i];
                return true;
            }
            return false;
        }
    }
}
