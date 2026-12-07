using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace BatchFasteners
{
    internal struct Vec
    {
        internal readonly double X, Y, Z;
        internal Vec(double x, double y, double z) { X = x; Y = y; Z = z; }
        internal Vec(double[] a, int i) : this(a[i], a[i + 1], a[i + 2]) { }
        public static Vec operator +(Vec a, Vec b) { return new Vec(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static Vec operator -(Vec a, Vec b) { return new Vec(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static Vec operator *(Vec a, double s) { return new Vec(a.X * s, a.Y * s, a.Z * s); }
        internal double Dot(Vec b) { return X * b.X + Y * b.Y + Z * b.Z; }
        internal Vec Cross(Vec b) { return new Vec(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X); }
        internal double Length { get { return Math.Sqrt(Dot(this)); } }
        internal Vec Unit() { return this * (1 / Length); }
        internal double ToAxis(Vec p, Vec unit) { return (this - p).Cross(unit).Length; }
        internal void Write(double[] a, int i) { a[i] = X; a[i + 1] = Y; a[i + 2] = Z; }
        internal string Millimetres() { return String.Format(CultureInfo.InvariantCulture, "{0:0.0}, {1:0.0}, {2:0.0}", X * 1000, Y * 1000, Z * 1000); }
    }

    internal sealed class Pose
    {
        internal readonly Vec X, Y, Z, Origin;
        internal Pose(Vec x, Vec y, Vec z, Vec origin) { X = x; Y = y; Z = z; Origin = origin; }
        internal Pose(double[] a) : this(new Vec(a, 0), new Vec(a, 3), new Vec(a, 6), new Vec(a, 9)) { }
        internal Vec Vector(Vec v) { return X * v.X + Y * v.Y + Z * v.Z; }
        internal Vec Point(Vec v) { return Origin + Vector(v); }
        internal Vec LocalVector(Vec v) { return new Vec(v.Dot(X), v.Dot(Y), v.Dot(Z)); }
        internal Vec LocalPoint(Vec v) { return LocalVector(v - Origin); }
        internal double[] Array()
        {
            var result = new double[16];
            X.Write(result, 0); Y.Write(result, 3); Z.Write(result, 6); Origin.Write(result, 9); result[12] = 1;
            return result;
        }
        internal Pose Move(Pose from, Pose to)
        {
            return new Pose(to.Vector(from.LocalVector(X)), to.Vector(from.LocalVector(Y)),
                to.Vector(from.LocalVector(Z)), to.Point(from.LocalPoint(Origin)));
        }
        internal static Pose Frame(Vec at, Vec axis, Vec guide)
        {
            var x = guide - axis * guide.Dot(axis);
            if (x.Length < .01)
            {
                guide = Math.Abs(axis.X) < .7 ? new Vec(1, 0, 0) : new Vec(0, 1, 0);
                x = guide - axis * guide.Dot(axis);
            }
            x = x.Unit();
            return new Pose(x, axis.Cross(x), axis, at);
        }
    }

    internal enum SurfaceKind { Cylinder, Plane, Circle }

    internal sealed class SurfaceRef
    {
        internal PartInstance Part;
        internal object Entity;
        internal SurfaceKind Kind;
        internal Vec Center, Axis, LocalCenter, LocalAxis;
        internal double Radius, Depth, Area;
        internal bool ExactEnds;
        internal bool Inner;
        internal string HoleData;
        internal bool Threaded;

        internal double SeatClearance(Vec globalPoint)
        {
            var local = Part.Pose.LocalPoint(globalPoint);
            var result = ((IFace2)Entity).GetClosestPointOn(local.X, local.Y, local.Z) as double[];
            return result == null || result.Length < 3 ? double.PositiveInfinity : (new Vec(result, 0) - local).Length;
        }

        internal static SurfaceRef Read(PartInstance part, object item, bool holeData)
        {
            var face = item as IFace2;
            var edge = item as IEdge;
            var result = new SurfaceRef { Part = part, Entity = item, HoleData = "" };
            if (face != null)
            {
                var surface = (ISurface)face.IGetSurface();
                if (surface == null) return null;
                var box = face.GetBox() as double[];
                if (box == null || box.Length < 6) return null;
                var boxMid = (new Vec(box, 0) + new Vec(box, 3)) * .5;
                result.Area = face.GetArea();
                if (surface.IsPlane())
                {
                    var values = (double[])surface.PlaneParams;
                    result.Kind = SurfaceKind.Plane;
                    result.LocalAxis = new Vec(values, 0).Unit() * (face.FaceInSurfaceSense() ? -1 : 1);
                    var planePoint = new Vec(values, 3);
                    result.LocalCenter = boxMid - result.LocalAxis * (boxMid - planePoint).Dot(result.LocalAxis);
                }
                else if (surface.IsCylinder())
                {
                    var values = (double[])surface.CylinderParams;
                    var axis = new Vec(values, 3).Unit();
                    var p = new Vec(values, 0);
                    result.Kind = SurfaceKind.Cylinder;
                    result.LocalAxis = axis;
                    result.Radius = values[6];
                    result.Inner = face.FaceInSurfaceSense();
                    var ends = new List<double>();
                    foreach (var bound in Sw.Items(face.GetEdges()).OfType<IEdge>())
                    {
                        var circle = bound.IGetCurve();
                        if (circle == null || !circle.IsCircle()) continue;
                        var data = (double[])circle.CircleParams;
                        var center = new Vec(data, 0);
                        if (Math.Abs(data[6] - result.Radius) < Sw.Tolerance && center.ToAxis(p, axis) < Sw.Tolerance)
                            ends.Add((center - p).Dot(axis));
                    }
                    result.ExactEnds = ends.Count >= 2 && ends.Max() - ends.Min() >= Sw.Tolerance;
                    if (!result.ExactEnds)
                        ends = Sw.Corners(box).Select(v => (v - p).Dot(axis)).ToList();
                    result.LocalCenter = p + axis * ((ends.Min() + ends.Max()) * .5);
                    result.Depth = ends.Max() - ends.Min();
                    if (result.Inner && holeData) ReadHole(face, result);
                }
                else return null;
            }
            else if (edge != null)
            {
                var curve = edge.IGetCurve();
                if (curve == null || !curve.IsCircle()) return null;
                var data = (double[])curve.CircleParams;
                result.Kind = SurfaceKind.Circle;
                result.LocalCenter = new Vec(data, 0);
                result.LocalAxis = new Vec(data, 3).Unit();
                result.Radius = data[6];
            }
            else return null;
            result.Center = part.Pose.Point(result.LocalCenter);
            result.Axis = part.Pose.Vector(result.LocalAxis).Unit();
            return result;
        }

        private static void ReadHole(IFace2 face, SurfaceRef result)
        {
            var data = WizardData(face);
            if (data == null) return;
            int type = data.Type;
            result.Threaded = (type >= 31 && type <= 42) || (type >= 46 && type <= 56);
            result.HoleData = type.ToString(CultureInfo.InvariantCulture);
            if (result.Threaded) result.HoleData += " " + data.FastenerSize;
        }

        internal static IWizardHoleFeatureData2 WizardData(IFace2 face)
        {
            var features = new List<IFeature> { face.GetFeature() as IFeature };
            try { features.Add(face.GetPatternSeedFeature() as IFeature); }
            catch (System.Runtime.InteropServices.COMException) { }
            foreach (var f in features.Where(f => f != null && f.GetTypeName2() == "HoleWzd"))
            {
                var data = f.GetDefinition() as IWizardHoleFeatureData2;
                if (data != null) return data;
            }
            return null;
        }
    }

    internal sealed class PartInstance
    {
        internal IComponent2 Component;
        internal string Name, Path, Configuration;
        internal Pose Pose;
        internal double[] Box;
        private List<SurfaceRef> surfaces;
        internal List<SurfaceRef> Surfaces
        {
            get
            {
                if (surfaces != null) return surfaces;
                surfaces = new List<SurfaceRef>();
                object info;
                foreach (var body in Sw.Items(Component.GetBodies3(0, out info)).OfType<IBody2>())
                foreach (var face in Sw.Items(body.GetFaces()))
                {
                    var surface = SurfaceRef.Read(this, face, true);
                    if (surface != null) surfaces.Add(surface);
                }
                return surfaces;
            }
        }

        internal static PartInstance Read(IComponent2 component)
        {
            return Read(component, component.Transform2);
        }
        internal static PartInstance Read(IComponent2 component, MathTransform transform)
        {
            return new PartInstance { Component = component, Name = component.Name2, Path = component.GetPathName(),
                Configuration = component.ReferencedConfiguration, Pose = new Pose((double[])transform.ArrayData),
                Box = component.GetBox(false, false) as double[] };
        }
        internal bool SamePart(PartInstance other)
        {
            return String.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase) && Configuration == other.Configuration;
        }
    }

    internal static class Sw
    {
        internal const double Tolerance = .00004;
        internal const double ContactTolerance = .00012;
        internal static object[] Items(object value) { return value as object[] ?? new object[0]; }
        internal static IEnumerable<Vec> Corners(double[] box)
        {
            for (int i = 0; i < 8; i++) yield return new Vec(box[(i & 1) * 3], box[((i >> 1) & 1) * 3 + 1], box[((i >> 2) & 1) * 3 + 2]);
        }
        internal static bool Parallel(Vec a, Vec b) { return Math.Abs(a.Dot(b)) > .9999; }
        internal static bool Near(double a, double b) { return Math.Abs(a - b) < Tolerance; }
        internal static bool Coaxial(SurfaceRef f, Vec at, Vec axis) { return Parallel(axis, f.Axis) && f.Center.ToAxis(at, axis) < Tolerance; }
    }
}
