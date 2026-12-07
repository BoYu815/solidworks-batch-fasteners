using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;

namespace BatchFasteners
{
    internal sealed class RecommendedPart
    {
        internal LibraryVariant Variant;
        internal bool LengthKnown;
        internal string Reason;
        public override string ToString()
        {
            return Variant.Family + "  " + (LengthKnown ? Variant.DisplaySize : Variant.Size);
        }
    }

    internal sealed class HoleRecommendation
    {
        private const double Contact = Sw.ContactTolerance;
        private const double EpsilonMm = 0.06;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly Regex MetricSize = new Regex(@"^M\s*(\d+(?:[.,]\d+)?)(?:\s*[x×]\s*(\d+(?:[.,]\d+)?))?$", RegexOptions.IgnoreCase);

        internal string Hole, Reason;
        internal readonly List<RecommendedPart> Parts = new List<RecommendedPart>();
        internal LibraryLine[] Kit;
        internal double ThreadDepth, PassThrough;
        internal bool BlindThread, CanEstimateScrewLength;

        private sealed class Bore
        {
            internal SurfaceRef Face;
            internal IWizardHoleFeatureData2 Wizard;
            internal double Min, Max;
            internal bool MinSeat, MaxSeat;
            internal bool Threaded { get { return Face.Threaded; } }
        }

        private sealed class HeadSeat
        {
            internal bool Cone;
            internal double Diameter, Depth, Angle;
        }

        internal static HoleRecommendation Read(IModelDoc2 doc, ToolboxCatalog catalog)
        {
            var selection = doc.ISelectionManager;
            var result = new HoleRecommendation { Hole = "在图形区选孔的内壁或孔口圆边", Reason = "也可以直接按标准号或零件名称选型。" };
            int count = selection.GetSelectedObjectCount2(-1);
            if (count == 0) return result;
            if (count > 2)
            {
                result.Reason = "请选一个孔。需要指定后方孔时，按 Ctrl 补选第二个孔。";
                return result;
            }
            var first = SelectedBore(selection, 1);
            var second = count == 2 ? SelectedBore(selection, 2) : null;
            if (first == null || (count == 2 && second == null))
            {
                result.Reason = "当前选择无法定位内圆柱面。请点孔的内壁或孔口圆边。";
                return result;
            }
            var axis = first.Axis;
            var origin = first.Center;
            var primary = ReadBore(first, origin, axis);
            result.Hole = first.Part.Name + "  ·  Ø" + Mm(first.Radius * 2000) + " mm";
            if (second != null && (second.Part.Name == first.Part.Name || !Sw.Coaxial(second, origin, axis)))
            {
                result.Reason = "第二个孔应与入口孔同轴，且位于另一个零件。";
                return result;
            }

            var neighbors = primary.Threaded ? new Bore[0] : second != null
                ? new[] { ReadBore(second, origin, axis) }
                : Neighbors((IAssemblyDoc)doc, primary).ToArray();
            var adjacent = neighbors.Where(b => Touches(primary, b)).ToArray();
            if (neighbors.Length > 0 && adjacent.Length == 0 && second != null)
            {
                result.Reason = "两个孔的圆柱段没有相接。请确认入口孔和后方孔。";
                return result;
            }
            var threaded = adjacent.Where(b => b.Threaded).ToArray();
            var thread = primary.Threaded ? primary : threaded.Length == 1 && adjacent.Length == 1 ? threaded[0] : null;
            var headSeat = FindHeadSeat(primary);

            if (thread != null)
            {
                result.ReadThread(catalog, primary, thread, headSeat);
                return result;
            }

            var sizes = ClearanceSizes(catalog, primary);
            var through = adjacent.Length == 1 && FitsThrough(primary, adjacent[0]) ? adjacent[0] : null;
            if (through != null) sizes = sizes.Intersect(ClearanceSizes(catalog, through)).ToArray();
            bool paired = through != null && sizes.Length == 1;
            var kind = headSeat != null ? (headSeat.Cone ? "锥形沉头孔" : "圆柱沉孔") :
                primary.MinSeat && primary.MaxSeat ? "通孔" : "圆柱孔";
            result.Hole += "  ·  " + kind;
            if (sizes.Length == 0)
            {
                result.Reason = "本机 Toolbox 间隙孔表没有可确认的规格。可手动选型。";
                return result;
            }
            result.Reason = paired ? "检测到两件同轴通孔及两端承压面，可穿装配螺母。" :
                threaded.Length > 0 ? "有多个相邻孔。请按 Ctrl 补选实际连接的后方孔。" :
                "按本机 Toolbox 间隙孔表给出公称候选。可补选后方孔确认连接方式。";
            var variants = Compatible(catalog, sizes, 0, headSeat);
            if (paired)
            {
                double thickness = (Math.Max(primary.Max, through.Max) - Math.Min(primary.Min, through.Min)) * 1000;
                var hardware = catalog.Variants.Where(v => v.Nominal == sizes[0]);
                var nut = hardware.FirstOrDefault(v => v.Family.Key == "GB6170") ?? hardware.FirstOrDefault(v => v.Family.Key == "GB41");
                var washer = hardware.FirstOrDefault(v => v.Family.Key == "GB97.1") ?? hardware.FirstOrDefault(v => v.Family.Key == "GB95");
                var bolt = variants.Where(v => v.Family.Key == "GB5781").OrderBy(v => v.Length).FirstOrDefault();
                if (headSeat == null && bolt != null && nut != null && Math.Abs(bolt.Pitch - nut.Pitch) < 0.001)
                {
                    double nutHeight = nut.Number(nut.Family.Key == "GB41" ? "THICK_M" : "Nut_Height");
                    double washerThickness = washer == null ? 0 : 2 * washer.Number("Thickness");
                    double minimum = thickness + nutHeight + washerThickness + 2 * bolt.Pitch;
                    var preferred = variants.Where(v => v.Family == bolt.Family && v.Length >= minimum).OrderBy(v => v.Length).FirstOrDefault();
                    if (preferred != null)
                    {
                        result.Parts.Add(Choice(preferred, true, "按夹紧 " + Mm(thickness) + " mm、" +
                            (washer == null ? "无垫圈、" : "两片平垫圈、") + "一颗螺母和露出 2 牙估算。"));
                        var kit = new List<LibraryLine> {
                            new LibraryLine { Variant = preferred, Quantity = 1 },
                            new LibraryLine { Variant = nut, Quantity = 1 }
                        };
                        if (washer != null) kit.Add(new LibraryLine { Variant = washer, Quantity = 2 });
                        result.Kit = kit.ToArray();
                    }
                }
                result.AddFamilies(variants);
                if (nut != null) result.Parts.Add(Choice(nut, true, "背面锁紧。"));
                if (washer != null) result.Parts.Add(Choice(washer, true, "作为可选承压垫圈。"));
            }
            else result.AddFamilies(variants);
            if (result.Parts.Count == 0) result.Reason += " 当前库没有几何尺寸相容的头型。";
            return result;
        }

        private void ReadThread(ToolboxCatalog catalog, Bore primary, Bore thread, HeadSeat headSeat)
        {
            var designation = thread.Wizard == null ? "" : thread.Wizard.FastenerSize ?? "";
            Hole += (primary == thread ? "  ·  螺纹孔 " : "  ·  后方螺纹孔 ") + designation;
            var match = MetricSize.Match(designation.Trim());
            if (!match.Success)
            {
                Reason = "当前螺纹标注未对应到本机国标公制紧固件。";
                return;
            }
            double nominal = double.Parse(match.Groups[1].Value.Replace(',', '.'), Invariant);
            double pitch = 0;
            if (match.Groups[2].Success) pitch = double.Parse(match.Groups[2].Value.Replace(',', '.'), Invariant);
            else
            {
                var pitches = catalog.ThreadPitches("M" + Mm(nominal));
                if (pitches.Length == 1) pitch = pitches[0];
            }
            if (pitch <= 0)
            {
                Reason = "螺纹螺距未确定，请按模型标注手动选型。";
                return;
            }
            if (!match.Groups[2].Success) Hole += " × " + Mm(pitch);
            if (primary != thread && primary.Face.Radius * 2000 <= nominal + EpsilonMm)
            {
                Reason = "入口实测孔径不足以让该规格螺钉穿过。";
                return;
            }
            ThreadDepth = thread.Wizard == null ? 0 : thread.Wizard.ThreadDepth * 1000;
            if (ThreadDepth > (thread.Max - thread.Min) * 1000 + EpsilonMm) ThreadDepth = 0;
            BlindThread = !(thread.MinSeat && thread.MaxSeat);
            PassThrough = primary == thread ? 0 : (primary.Max - primary.Min) * 1000;
            CanEstimateScrewLength = thread.Face.ExactEnds && ThreadDepth > 0 &&
                (primary == thread ? (primary.MinSeat || primary.MaxSeat) : primary.MinSeat && primary.MaxSeat) &&
                headSeat == null;
            Reason = "按孔向导标注选择相同公称直径和螺距。";
            if (headSeat != null) Reason += headSeat.Cone ? " 入口为锥形沉头孔。" : " 入口为圆柱沉孔。";
            if (ThreadDepth > 0) Reason += " 有效螺纹深 " + Mm(ThreadDepth) + " mm。";
            AddFamilies(Compatible(catalog, new[] { nominal }, pitch, headSeat)
                .Where(v => v.Family.Category == "螺钉"));
            if (Parts.Count == 0) Reason += " 本机库没有相符的螺距或头型。";
        }

        internal LibraryVariant ScrewLength(ToolboxCatalog catalog, LibraryVariant selected, double engagement)
        {
            if (!CanEstimateScrewLength || engagement <= 0 || engagement > ThreadDepth || selected.Family.Category != "螺钉") return null;
            return catalog.Variants.Where(v => v.Family == selected.Family && v.Nominal == selected.Nominal &&
                v.Length + EpsilonMm >= PassThrough + engagement && v.ThreadLength + EpsilonMm >= v.Length - PassThrough &&
                (!BlindThread || v.Length <= PassThrough + ThreadDepth - v.Pitch + EpsilonMm))
                .OrderBy(v => v.Length).FirstOrDefault();
        }

        private void AddFamilies(IEnumerable<LibraryVariant> variants)
        {
            foreach (var group in variants.GroupBy(v => new { v.Family, v.Nominal }))
            {
                var first = group.First();
                if (!Parts.Any(p => p.Variant.Family == first.Family && p.Variant.Nominal == first.Nominal))
                    Parts.Add(Choice(first, false, "请选长度。"));
            }
        }

        private static RecommendedPart Choice(LibraryVariant v, bool withLength, string reason)
        {
            return new RecommendedPart { Variant = v, LengthKnown = withLength, Reason = reason };
        }

        private static IEnumerable<LibraryVariant> Compatible(ToolboxCatalog catalog, double[] sizes, double pitch, HeadSeat seat)
        {
            var fasteners = catalog.Variants.Where(v => v.Length > 0 && sizes.Contains(v.Nominal) &&
                (pitch <= 0 || Math.Abs(v.Pitch - pitch) < 0.001));
            if (seat == null) return fasteners.Where(v => v.Family.Key != "GB70.3");
            if (seat.Cone)
                return fasteners.Where(v => v.Family.Key == "GB70.3" && Math.Abs(seat.Angle - 90) <= 0.5 &&
                    v.Number("Head_Diameter") <= seat.Diameter + EpsilonMm);
            return fasteners.Where(v => (v.Family.Key == "GB70.1" || v.Family.Key == "GB70.2" || v.Family.Key == "GB818") &&
                v.Number("Head_Diameter") <= seat.Diameter + EpsilonMm && v.Number("Head_Thickness") <= seat.Depth + EpsilonMm);
        }

        private static HeadSeat FindHeadSeat(Bore bore)
        {
            if (bore.Threaded) return null;
            int type = bore.Wizard == null ? -1 : bore.Wizard.Type;
            if (type == 3 || type == 8 || type == 24 || type == 29 || type == 30 || (type >= 43 && type <= 45))
                return new HeadSeat { Cone = true, Diameter = bore.Wizard.CounterSinkDiameter * 1000,
                    Angle = bore.Wizard.CounterSinkAngle * 180 / Math.PI };
            if (type == 2 || type == 7 || (type >= 10 && type <= 21))
                return new HeadSeat { Diameter = bore.Wizard.CounterBoreDiameter * 1000, Depth = bore.Wizard.CounterBoreDepth * 1000 };
            var wall = bore.Face;
            var neighbors = Edges((IFace2)wall.Entity).SelectMany(e => Sw.Items(e.GetTwoAdjacentFaces2())).OfType<IFace2>().Distinct().ToArray();
            foreach (var face in neighbors.Where(f => f.IGetSurface().IsCone()))
            {
                var lips = Edges(face).Select(e => SurfaceRef.Read(wall.Part, e, false)).Where(e => e != null &&
                    Sw.Coaxial(e, wall.Center, wall.Axis)).OrderBy(e => e.Radius).ToArray();
                if (lips.Length < 2) continue;
                var outer = lips.Last();
                double flare = outer.Radius - wall.Radius;
                double depth = Math.Abs((outer.Center - lips[0].Center).Dot(wall.Axis));
                if (flare < Math.Max(.00055, wall.Radius * .15) || depth < Sw.Tolerance) continue;
                if (!Sw.Items(((IEdge)outer.Entity).GetTwoAdjacentFaces2()).OfType<IFace2>().Any(f => f.IGetSurface().IsPlane())) continue;
                return new HeadSeat { Cone = true, Diameter = outer.Radius * 2000, Angle = 2 * Math.Atan(flare / depth) * 180 / Math.PI };
            }
            foreach (var step in AdjacentBores(wall.Part, Edges((IFace2)wall.Entity), wall, false, true))
            {
                var recess = ReadBore(step, wall.Center, wall.Axis);
                if (step.ExactEnds && (recess.MinSeat || recess.MaxSeat))
                    return new HeadSeat { Diameter = step.Radius * 2000, Depth = step.Depth * 1000 };
            }
            return null;
        }

        private static double[] ClearanceSizes(ToolboxCatalog catalog, Bore bore)
        {
            var measured = catalog.ClearanceNominals(bore.Face.Radius * 2000);
            if (bore.Wizard == null || bore.Threaded) return measured;
            var match = MetricSize.Match((bore.Wizard.FastenerSize ?? "").Trim());
            if (!match.Success) return measured;
            var nominal = double.Parse(match.Groups[1].Value.Replace(',', '.'), Invariant);
            return nominal + EpsilonMm < bore.Face.Radius * 2000 ? new[] { nominal } : measured;
        }

        private static bool Touches(Bore a, Bore b)
        {
            return Math.Abs(a.Max - b.Min) < Contact || Math.Abs(a.Min - b.Max) < Contact;
        }

        private static bool FitsThrough(Bore a, Bore b)
        {
            return !b.Threaded && a.Face.ExactEnds && b.Face.ExactEnds && a.MinSeat && a.MaxSeat && b.MinSeat && b.MaxSeat;
        }

        private static IEnumerable<Bore> Neighbors(IAssemblyDoc doc, Bore primary)
        {
            var origin = primary.Face.Center;
            var axis = primary.Face.Axis;
            foreach (var component in Sw.Items(doc.GetComponents(false)).OfType<IComponent2>())
            {
                if (component.Name2 == primary.Face.Part.Name || component.IsSuppressed() ||
                    component.IsHidden(false) || !(component.GetModelDoc2() is IPartDoc)) continue;
                var box = component.GetBox(false, false) as double[];
                if (box == null || box.Length < 6 || !NearEnd(box, origin, axis, primary.Min) && !NearEnd(box, origin, axis, primary.Max))
                    continue;
                var transform = component.GetTotalTransform(false);
                if (transform == null) continue;
                var part = PartInstance.Read(component, transform);
                foreach (var face in part.Surfaces.Where(f => f.Kind == SurfaceKind.Cylinder && f.Inner && f.ExactEnds && Sw.Coaxial(f, origin, axis)))
                    yield return ReadBore(face, origin, axis);
            }
        }

        private static bool NearEnd(double[] box, Vec origin, Vec axis, double end)
        {
            var location = origin + axis * end;
            return location.X >= box[0] - Contact && location.X <= box[3] + Contact &&
                location.Y >= box[1] - Contact && location.Y <= box[4] + Contact &&
                location.Z >= box[2] - Contact && location.Z <= box[5] + Contact;
        }

        private static SurfaceRef SelectedBore(ISelectionMgr selection, int index)
        {
            var component = selection.GetSelectedObjectsComponent4(index, -1) as IComponent2;
            if (component == null || !(component.GetModelDoc2() is IPartDoc)) return null;
            var transform = component.GetTotalTransform(false);
            if (transform == null) return null;
            var part = PartInstance.Read(component, transform);
            var entity = selection.GetSelectedObject6(index, -1);
            var face = entity as IFace2;
            var edge = entity as IEdge;
            var selected = SurfaceRef.Read(part, entity, true);
            if (selected != null && selected.Kind == SurfaceKind.Cylinder && selected.Inner)
            {
                var step = AdjacentBores(part, Edges(face), selected, true).FirstOrDefault();
                return step ?? selected;
            }
            if (edge == null || selected == null || selected.Kind != SurfaceKind.Circle) return null;
            var adjacent = Sw.Items(edge.GetTwoAdjacentFaces2()).OfType<IFace2>().ToArray();
            var direct = AdjacentBores(part, new[] { edge }, selected, false).FirstOrDefault();
            if (direct != null)
                return AdjacentBores(part, Edges((IFace2)direct.Entity), direct, true).FirstOrDefault() ?? direct;
            return AdjacentBores(part, adjacent.Where(f => f.IGetSurface().IsCone()).SelectMany(Edges), selected, true).FirstOrDefault();
        }

        private static IEnumerable<SurfaceRef> AdjacentBores(PartInstance part, IEnumerable<IEdge> edges, SurfaceRef axis, bool smaller, bool larger = false)
        {
            var neighbors = edges.SelectMany(e => Sw.Items(e.GetTwoAdjacentFaces2())).OfType<IFace2>().Distinct().ToArray();
            var bridge = smaller || larger ? neighbors.Where(f => f.IGetSurface().IsPlane()).SelectMany(Edges)
                .SelectMany(e => Sw.Items(e.GetTwoAdjacentFaces2())).OfType<IFace2>() : Enumerable.Empty<IFace2>();
            return neighbors.Concat(bridge).Distinct().Where(f => f.IGetSurface().IsCylinder())
                .Select(f => SurfaceRef.Read(part, f, true))
                .Where(f => f != null && f.Inner && Sw.Coaxial(f, axis.Center, axis.Axis) &&
                    (smaller ? f.Radius < axis.Radius - Sw.Tolerance :
                        larger ? f.Radius > axis.Radius + Math.Max(.00055, axis.Radius * .15) : Sw.Near(f.Radius, axis.Radius)))
                .OrderBy(f => f.Radius);
        }

        private static IEnumerable<IEdge> Edges(IFace2 face) { return Sw.Items(face.GetEdges()).OfType<IEdge>(); }

        private static Bore ReadBore(SurfaceRef face, Vec origin, Vec axis)
        {
            double mid = (face.Center - origin).Dot(axis);
            var bore = new Bore { Face = face, Min = mid - face.Depth / 2, Max = mid + face.Depth / 2,
                Wizard = SurfaceRef.WizardData((IFace2)face.Entity) };
            foreach (var edge in Edges((IFace2)face.Entity))
            {
                var lip = SurfaceRef.Read(face.Part, edge, false);
                if (lip == null || !Sw.Coaxial(lip, face.Center, face.Axis) || !Sw.Near(lip.Radius, face.Radius)) continue;
                var level = (lip.Center - origin).Dot(axis);
                var planes = Sw.Items(edge.GetTwoAdjacentFaces2()).OfType<IFace2>().Where(f => f.IGetSurface().IsPlane());
                foreach (var plane in planes)
                {
                    var seat = SurfaceRef.Read(face.Part, plane, false);
                    if (seat == null) continue;
                    // A blind bottom faces back into the bore. An entrance faces away from it.
                    bore.MinSeat |= Math.Abs(level - bore.Min) < Contact && seat.Axis.Dot(axis) < -.999;
                    bore.MaxSeat |= Math.Abs(level - bore.Max) < Contact && seat.Axis.Dot(axis) > .999;
                }
            }
            return bore;
        }

        private static string Mm(double mm) { return mm.ToString("0.###", Invariant); }
    }
}
