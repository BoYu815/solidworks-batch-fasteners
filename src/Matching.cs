using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace BatchFasteners
{
    internal sealed class MateLink
    {
        internal string Name, AName, BName;
        internal int Type, Alignment;
        internal bool Locked, Valid;
        internal SurfaceRef A, B;
        internal IFeature Feature;
    }

    internal sealed class AssemblyScan
    {
        internal readonly IModelDoc2 Document;
        internal readonly IAssemblyDoc Assembly;
        internal readonly Dictionary<string, PartInstance> Parts;
        internal readonly List<MateLink> Mates;
        internal IEnumerable<SurfaceRef> Bores { get { return Parts.Values.SelectMany(p => p.Surfaces).Where(f => f.Kind == SurfaceKind.Cylinder && f.Inner); } }

        internal AssemblyScan(IModelDoc2 doc)
        {
            Document = doc;
            Assembly = (IAssemblyDoc)doc;
            Parts = Sw.Items(Assembly.GetComponents(true)).OfType<IComponent2>()
                .Where(c => !c.IsSuppressed() && c.GetModelDoc2() is IPartDoc && c.Transform2 != null)
                .Select(PartInstance.Read).ToDictionary(p => p.Name);
            Mates = ReadMates().ToList();
        }

        private IEnumerable<MateLink> ReadMates()
        {
            for (var group = Document.FirstFeature() as IFeature; group != null; group = group.GetNextFeature() as IFeature)
            {
                if (group.GetTypeName2() != "MateGroup") continue;
                for (var feature = group.GetFirstSubFeature() as IFeature; feature != null; feature = feature.GetNextSubFeature() as IFeature)
                {
                    var mate = feature.GetSpecificFeature2() as IMate2;
                    if (mate == null || feature.IsSuppressed()) continue;
                    var count = mate.GetMateEntityCount();
                    if (count == 0) continue;
                    var first = (IMateEntity2)mate.MateEntity(0);
                    var second = count > 1 ? (IMateEntity2)mate.MateEntity(1) : null;
                    var row = new MateLink { Feature = feature, Name = feature.Name, Type = mate.Type, Alignment = mate.Alignment,
                        AName = first.ReferenceComponent == null ? "" : first.ReferenceComponent.Name2,
                        BName = second == null || second.ReferenceComponent == null ? "" : second.ReferenceComponent.Name2 };
                    if (count == 2 && (mate.Type == 0 || mate.Type == 1))
                    {
                        PartInstance a, b;
                        if (Parts.TryGetValue(row.AName, out a)) row.A = SurfaceRef.Read(a, first.Reference, false);
                        if (Parts.TryGetValue(row.BName, out b)) row.B = SurfaceRef.Read(b, second.Reference, false);
                        bool warning;
                        row.Valid = row.A != null && row.B != null && feature.GetErrorCode2(out warning) == 0 && !warning;
                        if (row.Valid && mate.Type == 1)
                        {
                            var definition = feature.GetDefinition() as IConcentricMateFeatureData;
                            row.Locked = definition != null && definition.LockRotation;
                        }
                    }
                    yield return row;
                }
            }
        }
    }

    internal sealed class Sample
    {
        internal string Title;
        internal PartInstance[] Members;
        internal MateLink[] Mates;
        internal SurfaceRef Anchor;
        internal SurfaceRef[] Supports;
        internal Pose Frame;
        internal Dictionary<string, SurfaceRef> AxisWitness;

        internal static Sample Capture(AssemblyScan scan, string title, IEnumerable<string> names)
        {
            var selected = new HashSet<string>(names);
            if (selected.Count == 0) throw new InvalidOperationException("先在模型或设计树中选中一套已经配好的零件。");
            var missing = selected.Where(s => !scan.Parts.ContainsKey(s)).ToArray();
            if (missing.Length > 0) throw new InvalidOperationException("样例需要是已解析的顶层零件：" + String.Join("、", missing));
            var parts = selected.Select(n => scan.Parts[n]).OrderBy(n => n.Name).ToArray();
            if (parts.Any(p => p.Component.IsVirtual || !File.Exists(p.Path)))
                throw new InvalidOperationException("请先将样例保存为外部零件文件。");
            var links = scan.Mates.Where(m => selected.Contains(m.AName) || selected.Contains(m.BName)).ToArray();
            var unsupported = links.Where(m => !m.Valid || (m.Type == 0 && (m.A.Kind != SurfaceKind.Plane || m.B.Kind != SurfaceKind.Plane)) ||
                (m.Type == 1 && (m.A.Kind == SurfaceKind.Plane || m.B.Kind == SurfaceKind.Plane))).Select(m => m.Name).ToArray();
            if (unsupported.Length > 0) throw new InvalidOperationException("样例含未支持或报错的配合：" + String.Join("、", unsupported));
            var axes = links.Where(m => m.Type == 1).SelectMany(m => new[] { m.A, m.B }).ToArray();
            if (axes.Length == 0 || !links.Any(m => m.Type == 0))
                throw new InvalidOperationException("样例需要同心配合和端面重合配合。");
            Vec center = axes[0].Center, axis = axes[0].Axis;
            if (axes.Any(f => !Sw.Coaxial(f, center, axis)) || links.Where(m => m.Type == 0).Any(m => !Sw.Parallel(m.A.Axis, axis) || !Sw.Parallel(m.B.Axis, axis)))
                throw new InvalidOperationException("一组样例须属于同一个轴线和端面安装位置。");

            var known = axes.Where(f => selected.Contains(f.Part.Name)).GroupBy(f => f.Part.Name)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.Depth).First());
            foreach (var p in parts)
            {
                if (known.ContainsKey(p.Name)) continue;
                var witness = p.Surfaces.Where(f => f.Kind == SurfaceKind.Cylinder && Sw.Coaxial(f, center, axis)).OrderByDescending(f => f.Depth).FirstOrDefault();
                if (witness == null) throw new InvalidOperationException("无法在样例轴线上定位 " + p.Name);
                known.Add(p.Name, witness);
            }
            var coaxial = scan.Bores.Where(f => Sw.Coaxial(f, center, axis) && !parts.Any(p => p.SamePart(f.Part))).ToArray();
            var coaxialShafts = axes.Select(f => f.Part).Distinct().Where(p => !selected.Contains(p.Name))
                .SelectMany(p => p.Surfaces).Where(f => f.Kind == SurfaceKind.Cylinder && !f.Inner && Sw.Coaxial(f, center, axis)).ToArray();
            var stack = known.Values.Concat(coaxialShafts).ToArray();
            double min = stack.Min(f => (f.Center - center).Dot(axis) - f.Depth * .5);
            double max = stack.Max(f => (f.Center - center).Dot(axis) + f.Depth * .5);
            var supports = coaxial.Where(f => !LooksLikeHardware(f) && Overlaps(f, center, axis, min, max)).ToArray();
            if (supports.Length == 0) throw new InvalidOperationException("沿样例轴线未找到可用于复制的安装孔。");
            var anchor = supports.OrderByDescending(f => axes.Any(a => a.Part.Name == f.Part.Name && Sw.Near(a.Radius, f.Radius)))
                .ThenBy(f => Math.Abs((f.Center - center).Dot(axis))).First();
            var frame = Pose.Frame(anchor.Center, axis, anchor.Part.Pose.X);
            foreach (var other in links.SelectMany(m => new[] { m.A, m.B }).Select(f => f.Part).Distinct())
            {
                if (selected.Contains(other.Name) || supports.Any(f => f.Part.Name == other.Name)) continue;
                var witness = other.Surfaces.Where(f => f.Kind == SurfaceKind.Cylinder && Sw.Coaxial(f, center, axis)).OrderByDescending(f => f.Depth).FirstOrDefault();
                if (witness == null) throw new InvalidOperationException("无法重定位样例外部的零件 " + other.Name);
                known.Add(other.Name, witness);
            }
            return new Sample { Title = title, Members = parts, Mates = links, Anchor = anchor, Supports = supports, Frame = frame, AxisWitness = known };
        }

        internal static bool LooksLikeHardware(SurfaceRef bore)
        {
            if (!String.IsNullOrEmpty(bore.HoleData)) return false;
            var part = bore.Part;
            if (part.Surfaces.Any(f => f.Kind == SurfaceKind.Cylinder && f.Inner && !Sw.Coaxial(f, bore.Center, bore.Axis))) return false;
            return part.Box != null && Sw.Corners(part.Box).Max(v => v.ToAxis(bore.Center, bore.Axis)) < bore.Radius * 3.6;
        }

        private static bool Overlaps(SurfaceRef f, Vec center, Vec axis, double min, double max)
        {
            var z = (f.Center - center).Dot(axis);
            return z + f.Depth * .5 >= min - Sw.ContactTolerance && z - f.Depth * .5 <= max + Sw.ContactTolerance;
        }
    }

    internal sealed class PlacementTarget
    {
        internal Sample Sample;
        internal Pose Frame;
        internal SurfaceRef Anchor;
        internal Dictionary<string, PartInstance> Existing = new Dictionary<string, PartInstance>();
        internal Dictionary<SurfaceRef, SurfaceRef> References = new Dictionary<SurfaceRef, SurfaceRef>();
        internal string Problem;
        internal bool Complete { get { return Sample.Members.All(p => Existing.ContainsKey(p.Name)); } }
        internal bool CanApply { get { return !Complete && String.IsNullOrEmpty(Problem); } }
        internal string Site { get { return Anchor.Part.Name + "  (" + Frame.Origin.Millimetres() + " mm)"; } }
        internal string Key { get { return Sample.Title + "|" + Site; } }
        internal bool SameSite(PlacementTarget other)
        {
            return Sw.Parallel(Frame.Z, other.Frame.Z) && Frame.Origin.ToAxis(other.Frame.Origin, other.Frame.Z) < Sw.Tolerance &&
                Math.Abs((Frame.Origin - other.Frame.Origin).Dot(Frame.Z)) <= (Anchor.Depth + other.Anchor.Depth) * .5 + Sw.Tolerance;
        }
        internal Vec MovePoint(Vec p) { return Frame.Point(Sample.Frame.LocalPoint(p)); }
        internal Vec MoveAxis(Vec v) { return Frame.Vector(Sample.Frame.LocalVector(v)); }
    }

    internal static class Matcher
    {
        internal static List<PlacementTarget> Preview(AssemblyScan scan, Sample sample)
        {
            var bores = scan.Bores.ToArray();
            var proposal = new List<PlacementTarget>();
            foreach (var anchor in bores.Where(b => SameBore(sample.Anchor, b)))
            {
                if ((anchor.Center - sample.Anchor.Center).Length < Sw.Tolerance) continue;
                var relative = anchor.Part.Pose.Vector(sample.Anchor.Part.Pose.LocalVector(sample.Frame.Z));
                var sign = relative.Dot(anchor.Axis) >= 0 ? 1 : -1;
                foreach (int direction in new[] { sign, -sign })
                {
                    var axis = anchor.Axis * direction;
                    var guide = Sw.Parallel(axis, sample.Frame.Z) ? sample.Frame.X : anchor.Part.Pose.X;
                    var target = new PlacementTarget { Sample = sample, Anchor = anchor, Frame = Pose.Frame(anchor.Center, axis, guide) };
                    if (!MatchSupports(target, bores, false) || !MapReferences(scan, target)) continue;
                    proposal.Add(target);
                    break;
                }
            }
            var result = new List<PlacementTarget>();
            foreach (var target in proposal.OrderBy(t => t.Site))
                if (!result.Any(t => (t.Frame.Origin - target.Frame.Origin).Length < Sw.Tolerance)) result.Add(target);
            return result;
        }

        internal static PlacementTarget Manual(AssemblyScan scan, Sample sample, SurfaceRef picked)
        {
            var bores = scan.Bores.ToArray();
            var anchors = bores.Where(b => b.Part.Name == picked.Part.Name && Sw.Coaxial(b, picked.Center, picked.Axis) &&
                Sw.Near(b.Radius, picked.Radius) && SameBoreShape(sample.Anchor, b)).ToArray();
            foreach (var anchor in anchors)
            {
                if ((anchor.Center - sample.Anchor.Center).Length < Sw.Tolerance) continue;
                foreach (var axis in new[] { anchor.Axis, anchor.Axis * -1 })
                {
                    var guide = Sw.Parallel(axis, sample.Frame.Z) ? sample.Frame.X : anchor.Part.Pose.X;
                    var target = new PlacementTarget { Sample = sample, Anchor = anchor, Frame = Pose.Frame(anchor.Center, axis, guide) };
                    if (MatchSupports(target, bores, true) && MapReferences(scan, target)) return target;
                }
            }
            return null;
        }

        private static bool SameBore(SurfaceRef a, SurfaceRef b)
        {
            return a.Part.SamePart(b.Part) && SameBoreShape(a, b);
        }

        private static bool SameBoreShape(SurfaceRef a, SurfaceRef b)
        {
            return a.Threaded == b.Threaded && Sw.Near(a.Radius, b.Radius) && Sw.Near(a.Depth, b.Depth) &&
                (String.IsNullOrEmpty(a.HoleData) || String.IsNullOrEmpty(b.HoleData) || a.HoleData == b.HoleData);
        }

        private static bool MatchSupports(PlacementTarget t, SurfaceRef[] bores, bool manual)
        {
            foreach (var source in t.Sample.Supports)
            {
                var expected = t.MovePoint(source.Center);
                var possible = bores.Where(b => (manual ? SameBoreShape(source, b) && !Sample.LooksLikeHardware(b) : SameBore(source, b)) && Sw.Coaxial(b, t.Frame.Origin, t.Frame.Z) &&
                    (b.Center - expected).Length < Sw.Tolerance).ToArray();
                if (possible.Length == 0) return false;
                var names = possible.Select(b => b.Part.Name).Distinct().ToArray();
                if (names.Length > 1) return false;
                PartInstance existing;
                if (t.Existing.TryGetValue(source.Part.Name, out existing) && existing.Name != names[0]) return false;
                t.Existing[source.Part.Name] = possible[0].Part;
                t.References[source] = possible[0];
            }
            return true;
        }

        private static bool MapReferences(AssemblyScan scan, PlacementTarget t)
        {
            var wanted = t.Sample.Members.Select(p => p.Name).ToArray();
            var used = new HashSet<string>(t.Existing.Values.Select(p => p.Name));
            foreach (var entry in t.Sample.AxisWitness)
            {
                var source = entry.Value;
                if (t.Existing.ContainsKey(entry.Key)) continue;
                var expected = t.MovePoint(source.Center);
                var matches = scan.Parts.Values.Where(p => p.SamePart(source.Part) && !used.Contains(p.Name))
                    .Where(p => p.Surfaces.Any(f => f.Kind == SurfaceKind.Cylinder && Sw.Near(f.Radius, source.Radius) && Sw.Coaxial(f, t.Frame.Origin, t.Frame.Z) &&
                        (source.Kind == SurfaceKind.Circle ? Math.Abs((expected - f.Center).Dot(t.Frame.Z)) <= f.Depth * .5 + Sw.ContactTolerance :
                        (expected - f.Center).Length < Sw.ContactTolerance && Sw.Near(f.Depth, source.Depth)))).ToArray();
                if (matches.Length == 1)
                {
                    t.Existing.Add(entry.Key, matches[0]);
                    used.Add(matches[0].Name);
                }
                else if (matches.Length > 1) t.Problem = "有多个已装零件重叠，无法确定配合对象";
                else if (!wanted.Contains(entry.Key)) t.Problem = "缺少样例依赖的零件「" + Path.GetFileNameWithoutExtension(source.Part.Path) + "」";
            }
            foreach (var source in t.Sample.Mates.SelectMany(m => new[] { m.A, m.B }))
            {
                PartInstance targetPart;
                if (!t.Existing.TryGetValue(source.Part.Name, out targetPart)) continue;
                var matched = t.Sample.Supports.Any(f => f.Part.Name == source.Part.Name) ? MatchFace(source, targetPart, t) : Corresponding(source, targetPart);
                if (matched == null)
                {
                    if (t.Sample.Supports.Any(f => f.Part.Name == source.Part.Name)) return false;
                    t.Problem = "已装零件的配合面无法唯一定位";
                }
                else t.References[source] = matched;
            }
            if (!t.Complete && HasOtherFastener(scan, t)) t.Problem = "目标轴线上已有不匹配的紧固件";
            return true;
        }

        private static bool HasOtherFastener(AssemblyScan scan, PlacementTarget target)
        {
            var present = new HashSet<string>(target.Existing.Values.Select(p => p.Name));
            foreach (var mate in scan.Mates.Where(m => m.Valid && m.Type == 1))
            {
                if (!Sw.Coaxial(mate.A, target.Frame.Origin, target.Frame.Z) || !Sw.Coaxial(mate.B, target.Frame.Origin, target.Frame.Z)) continue;
                foreach (var pair in new[] { new[] { mate.A, mate.B }, new[] { mate.B, mate.A } })
                {
                    var support = target.References.Values.Any(f => f.Part.Name == pair[0].Part.Name && f.Kind == SurfaceKind.Cylinder && f.Inner &&
                        Sw.Near(f.Radius, pair[0].Radius));
                    if (support && !present.Contains(pair[1].Part.Name) &&
                        (pair[1].Kind == SurfaceKind.Cylinder && !pair[1].Inner ||
                        pair[1].Part.Surfaces.Any(f => f.Inner && f.Kind == SurfaceKind.Cylinder && Sw.Coaxial(f, target.Frame.Origin, target.Frame.Z) && Sample.LooksLikeHardware(f))))
                        return true;
                }
            }
            return false;
        }

        internal static SurfaceRef Corresponding(SurfaceRef source, PartInstance part)
        {
            var candidates = source.Kind == SurfaceKind.Circle ? Circles(part) : part.Surfaces;
            return candidates.Where(f => f.Kind == source.Kind && Sw.Near(f.Radius, source.Radius) &&
                (f.LocalCenter - source.LocalCenter).Length < Sw.Tolerance && Sw.Parallel(f.LocalAxis, source.LocalAxis) &&
                Sw.Near(f.Depth, source.Depth)).OrderBy(f => Math.Abs(f.Area - source.Area)).FirstOrDefault();
        }

        private static IEnumerable<SurfaceRef> Circles(PartInstance part)
        {
            foreach (var face in part.Surfaces.Select(f => f.Entity).OfType<IFace2>())
            foreach (var edge in Sw.Items(face.GetEdges()))
            {
                var circle = SurfaceRef.Read(part, edge, false);
                if (circle != null && circle.Kind == SurfaceKind.Circle) yield return circle;
            }
        }

        private static SurfaceRef MatchFace(SurfaceRef from, PartInstance part, PlacementTarget target)
        {
            var predicted = target.MovePoint(from.Center);
            var direction = target.MoveAxis(from.Axis);
            if (from.Kind == SurfaceKind.Plane)
            {
                var start = target.Sample.Frame;
                var seatPoint = start.Origin + start.Z * ((from.Center - start.Origin).Dot(from.Axis) / start.Z.Dot(from.Axis));
                var point = target.MovePoint(seatPoint);
                var clearance = from.SeatClearance(seatPoint);
                if (clearance > Math.Max(target.Sample.Anchor.Radius * 3, .004)) return null;
                return part.Surfaces.Where(f => f.Kind == SurfaceKind.Plane && f.Axis.Dot(direction) > .9999 &&
                    Math.Abs((point - f.Center).Dot(f.Axis)) < Sw.Tolerance)
                    .Select(f => new { Face = f, Distance = f.SeatClearance(point) })
                    .Where(a => Math.Abs(a.Distance - clearance) < Sw.ContactTolerance)
                    .OrderBy(a => a.Distance).ThenBy(a => (a.Face.Center - predicted).Length).Select(a => a.Face).FirstOrDefault();
            }
            var candidates = from.Kind == SurfaceKind.Circle ? Circles(part) : part.Surfaces;
            return candidates.FirstOrDefault(f => f.Kind == from.Kind && f.Inner == from.Inner && Sw.Near(f.Radius, from.Radius) &&
                Sw.Near(f.Depth, from.Depth) && Sw.Parallel(f.Axis, direction) && (f.Center - predicted).Length < Sw.Tolerance);
        }
    }
}
