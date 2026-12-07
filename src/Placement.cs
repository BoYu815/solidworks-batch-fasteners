using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace BatchFasteners
{
    internal sealed class BatchResult
    {
        internal readonly List<string> Good = new List<string>();
        internal readonly List<string> Skipped = new List<string>();
        internal readonly List<string> Failed = new List<string>();
        internal readonly List<string> Created = new List<string>();
        internal readonly List<string> AddedMates = new List<string>();
    }

    internal static class Placement
    {
        internal static BatchResult Apply(IModelDoc2 doc, IEnumerable<PlacementTarget> candidates)
        {
            CheckEditable(doc);
            var asm = (IAssemblyDoc)doc;
            var result = new BatchResult();
            var accepted = new List<PlacementTarget>();
            foreach (var target in candidates)
            {
                if (!target.CanApply) result.Skipped.Add(target.Site + "  " + (target.Problem ?? "已装齐"));
                else if (accepted.Any(t => t.SameSite(target))) result.Skipped.Add(target.Site + "  已为该孔位指定样例");
                else accepted.Add(target);
            }
            if (accepted.Count == 0) return result;
            var stable = accepted.ToDictionary(target => target, target => target.References.ToDictionary(entry => entry.Key,
                entry => doc.Extension.GetPersistReference3(entry.Value.Entity) as byte[]));
            doc.ClearSelection2(true);
            doc.Extension.StartRecordingUndoObject();
            try
            {
                foreach (var target in accepted)
                {
                    var before = Components(asm);
                    var priorMates = MateFeatures(doc).ToDictionary(f => f.Name);
                    var poses = before.Values.Where(c => c.Transform2 != null && !c.IsSuppressed())
                        .ToDictionary(c => c.Name2, c => new Pose((double[])c.Transform2.ArrayData));
                    try
                    {
                        ApplySite(doc, asm, target, stable[target]);
                        var current = Components(asm);
                        if (poses.Any(p => !current.ContainsKey(p.Key) || Moved(p.Value, new Pose((double[])current[p.Key].Transform2.ArrayData))))
                            throw new InvalidOperationException("求解移动了已有零件，已撤回该孔位");
                        result.Created.AddRange(current.Keys.Except(before.Keys));
                        result.AddedMates.AddRange(MateFeatures(doc).Select(f => f.Name).Except(priorMates.Keys));
                        result.Good.Add(target.Site);
                    }
                    catch (Exception error)
                    {
                        try
                        {
                            Remove(doc, MateFeatures(doc).Select(f => f.Name).Except(priorMates.Keys).ToArray(), Components(asm).Keys.Except(before.Keys).ToArray());
                            var after = Components(asm);
                            foreach (var entry in poses)
                                if (after.ContainsKey(entry.Key) && Moved(entry.Value, new Pose((double[])after[entry.Key].Transform2.ArrayData)))
                                    throw new InvalidOperationException("原有零件位置未随回滚恢复。");
                        }
                        catch (Exception rollback)
                        {
                            throw new InvalidOperationException("该孔位回滚失败，批次已停止。请在 SOLIDWORKS 撤销本批。" + rollback.Message, error);
                        }
                        result.Failed.Add(target.Site + "  " + error.Message);
                    }
                }
            }
            finally
            {
                doc.ClearSelection2(true);
                doc.Extension.FinishRecordingUndoObject("批量紧固件");
                doc.GraphicsRedraw2();
            }
            return result;
        }

        private static void ApplySite(IModelDoc2 doc, IAssemblyDoc asm, PlacementTarget target, Dictionary<SurfaceRef, byte[]> stable)
        {
            var members = target.Sample.Members.Where(p => !target.Existing.ContainsKey(p.Name)).ToArray();
            var expected = members.Select(p => p.Pose.Move(target.Sample.Frame, target.Frame)).ToArray();
            var copied = Sw.Items(asm.AddComponents3(members.Select(p => p.Path).ToArray(),
                expected.SelectMany(t => t.Array()).ToArray(), members.Select(p => "").ToArray())).OfType<IComponent2>().ToArray();
            if (copied.Length != members.Length) throw new InvalidOperationException("加载零件失败，检查样例文件是否可用。");
            var instances = new Dictionary<string, PartInstance>();
            for (int i = 0; i < copied.Length; i++)
            {
                var c = copied[i];
                var source = members[i];
                if (!String.Equals(c.GetPathName(), source.Path, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("SOLIDWORKS 替换了样例文件引用。");
                if (c.ReferencedConfiguration != source.Configuration) c.ReferencedConfiguration = source.Configuration;
                if (c.ReferencedConfiguration != source.Configuration || c.IsFixed())
                    throw new InvalidOperationException("无法复制样例配置或组件被固定。");
                if (Moved(expected[i], new Pose((double[])c.Transform2.ArrayData)))
                    throw new InvalidOperationException("SOLIDWORKS 改变了新零件的初始位姿。");
                instances.Add(source.Name, PartInstance.Read(c));
            }
            var mapped = new Dictionary<SurfaceRef, object>();
            var links = target.Sample.Mates.Where(m => instances.ContainsKey(m.AName) || instances.ContainsKey(m.BName)).ToArray();
            foreach (var reference in links.SelectMany(m => new[] { m.A, m.B }))
            {
                if (mapped.ContainsKey(reference)) continue;
                SurfaceRef existingFace;
                if (target.References.TryGetValue(reference, out existingFace))
                {
                    int state;
                    var id = stable[reference];
                    var entity = id == null || id.Length == 0 ? null : doc.Extension.GetObjectByPersistReference3(id, out state);
                    if (!(entity is IEntity))
                    {
                        var current = asm.GetComponentByName(existingFace.Part.Name) as IComponent2;
                        var match = current == null ? null : Matcher.Corresponding(existingFace, PartInstance.Read(current));
                        if (match == null) throw new InvalidOperationException("重建后无法恢复孔面或承压面 " + existingFace.Part.Name);
                        entity = match.Entity;
                    }
                    mapped.Add(reference, entity);
                    continue;
                }
                PartInstance instance;
                if (!instances.TryGetValue(reference.Part.Name, out instance)) throw new InvalidOperationException("目标缺少配合对象 " + reference.Part.Name);
                var face = Matcher.Corresponding(reference, instance);
                if (face == null) throw new InvalidOperationException("无法在复制的配置中找到配合面 " + reference.Part.Name);
                mapped.Add(reference, face.Entity);
            }
            foreach (var link in links.OrderByDescending(m => m.Type))
                AddMate(doc, asm, link, mapped[link.A], mapped[link.B]);
            if (!doc.ForceRebuild3(false)) throw new InvalidOperationException("装配体重建失败。");
            for (int i = 0; i < copied.Length; i++)
                if (Moved(expected[i], new Pose((double[])copied[i].Transform2.ArrayData)))
                    throw new InvalidOperationException("求解位置与样例不一致。");
        }

        private static void AddMate(IModelDoc2 doc, IAssemblyDoc asm, MateLink source, object a, object b)
        {
            doc.ClearSelection2(true);
            var data = doc.ISelectionManager.CreateSelectData();
            data.Mark = 1;
            if (!((IEntity)a).Select4(false, data) || !((IEntity)b).Select4(true, data))
                throw new InvalidOperationException("无法选取配合面「" + source.Name + "」");
            int status;
            int alignment = source.Type == 0 && source.Alignment >= 0 && source.Alignment <= 1 ? source.Alignment : 2;
            var mate = asm.AddMate5(source.Type, alignment, false, 0, 0, 0, 1, 1, 0, 0, 0, false, source.Locked, 0, out status);
            var feature = mate as IFeature;
            bool warning;
            if (status != 1 || feature == null || feature.GetErrorCode2(out warning) != 0 || warning)
                throw new InvalidOperationException("配合「" + source.Name + "」求解失败，返回 " + status);
        }

        internal static bool Moved(Pose a, Pose b)
        {
            return (a.Origin - b.Origin).Length > Sw.ContactTolerance || (a.X - b.X).Length > .002 || (a.Y - b.Y).Length > .002;
        }

        internal static Dictionary<string, IComponent2> Components(IAssemblyDoc asm)
        {
            return Sw.Items(asm.GetComponents(true)).OfType<IComponent2>().ToDictionary(c => c.Name2);
        }

        internal static IEnumerable<IFeature> MateFeatures(IModelDoc2 doc)
        {
            for (var f = doc.FirstFeature() as IFeature; f != null; f = f.GetNextFeature() as IFeature)
                if (f.GetTypeName2() == "MateGroup")
                    for (var sub = f.GetFirstSubFeature() as IFeature; sub != null; sub = sub.GetNextSubFeature() as IFeature)
                        if (sub.GetSpecificFeature2() is IMate2) yield return sub;
        }

        internal static void Remove(IModelDoc2 doc, string[] mates, string[] parts)
        {
            if (mates.Length + parts.Length == 0) return;
            doc.ClearSelection2(true);
            var selection = doc.ISelectionManager.CreateSelectData();
            foreach (var feature in MateFeatures(doc).Where(f => mates.Contains(f.Name)))
                if (!feature.Select2(true, 0)) throw new InvalidOperationException("无法选中待撤回配合。");
            if (doc.ISelectionManager.GetSelectedObjectCount2(-1) > 0 && !doc.Extension.DeleteSelection2(2))
                throw new InvalidOperationException("无法撤回已创建的配合。");
            doc.ClearSelection2(true);
            var asm = (IAssemblyDoc)doc;
            foreach (var component in Components(asm).Values.Where(c => parts.Contains(c.Name2)))
                if (!component.Select4(true, selection, false)) throw new InvalidOperationException("无法选中待撤回零件。");
            if (doc.ISelectionManager.GetSelectedObjectCount2(-1) > 0 && !doc.Extension.DeleteSelection2(2))
                throw new InvalidOperationException("无法撤回已插入的零件。");
            doc.ClearSelection2(true);
            if (Components(asm).Keys.Intersect(parts).Any() || MateFeatures(doc).Select(f => f.Name).Intersect(mates).Any())
                throw new InvalidOperationException("部分新增零件或配合仍存在。");
            doc.ForceRebuild3(false);
        }

        internal static void CheckEditable(IModelDoc2 doc)
        {
            if (doc == null || doc.GetType() != 2) throw new InvalidOperationException("请打开一个 SOLIDWORKS 装配体。");
            if (doc.IsOpenedReadOnly()) throw new InvalidOperationException("当前装配体以只读方式打开。");
            var edit = ((IAssemblyDoc)doc).GetEditTargetComponent();
            if (edit != null && Components((IAssemblyDoc)doc).ContainsKey(edit.Name2))
                throw new InvalidOperationException("请退出零件编辑，返回装配体。");
        }
    }
}
