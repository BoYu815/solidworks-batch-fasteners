using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SolidWorks.Interop.sldworks;

namespace BatchFasteners
{
    internal sealed class LibraryLine
    {
        internal LibraryVariant Variant;
        internal int Quantity;
    }

    internal static class LibraryInsertion
    {
        internal static string CacheDirectory
        {
            get { return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "BatchFasteners", "GB-Toolbox", "v2"); }
        }

        internal static IComponent2[] Insert(ISldWorks app, IModelDoc2 doc, IEnumerable<LibraryLine> selection, string cache)
        {
            Placement.CheckEditable(doc);
            if (!Object.Equals(app.ActiveDoc, doc)) throw new InvalidOperationException("请返回要插入零件的装配体。");
            var items = selection.SelectMany(line => Enumerable.Repeat(line.Variant, line.Quantity)).ToArray();
            if (items.Length == 0) throw new InvalidOperationException("请先把所需规格加入清单。");
            var files = new Dictionary<string, string>();
            foreach (var item in items)
                if (!files.ContainsKey(item.Identity)) files.Add(item.Identity, Generate(app, doc, item, cache));

            var assembly = (IAssemblyDoc)doc;
            var before = Placement.Components(assembly);
            var bounds = before.Values.Where(c => !c.IsSuppressed()).Select(c => c.GetBox(false, false) as double[])
                .Where(box => box != null && box.Length >= 6).ToArray();
            var maxX = bounds.Length == 0 ? 0 : bounds.Max(box => box[3]);
            var middleY = bounds.Length == 0 ? 0 : (bounds.Max(box => box[4]) + bounds.Min(box => box[1])) / 2;
            var middleZ = bounds.Length == 0 ? 0 : (bounds.Max(box => box[5]) + bounds.Min(box => box[2])) / 2;
            var poses = new List<double>();
            int across = Math.Min(items.Length, 5);
            double space = Math.Max(.048, items.Max(item => item.Dimensions().Values.Max()) / 1000 + .018);
            for (int i = 0; i < items.Length; i++)
            {
                var pose = Pose.Frame(new Vec(maxX + space + i / across * space, middleY + (i % across - (across - 1) / 2.0) * space, middleZ),
                    new Vec(0, 0, 1), new Vec(1, 0, 0));
                poses.AddRange(pose.Array());
            }

            try
            {
                doc.ClearSelection2(true);
                var inserted = Sw.Items(assembly.AddComponents3(items.Select(item => files[item.Identity]).ToArray(), poses.ToArray(),
                    items.Select(item => "").ToArray())).OfType<IComponent2>().ToArray();
                if (inserted.Length != items.Length) throw new InvalidOperationException("SOLIDWORKS 未插入全部标准件。");
                for (int i = 0; i < inserted.Length; i++)
                {
                    var component = inserted[i];
                    var item = items[i];
                    if (!String.Equals(component.GetPathName(), files[item.Identity], StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("SOLIDWORKS 使用了其他同名零件文件。");
                    if (component.ReferencedConfiguration != item.Configuration) component.ReferencedConfiguration = item.Configuration;
                    if (component.ReferencedConfiguration != item.Configuration)
                        throw new InvalidOperationException("无法设置 " + item.DisplaySize + " 的配置。");
                }
                if (!doc.EditRebuild3()) throw new InvalidOperationException("插入后重建失败。");
                var selectionData = doc.ISelectionManager.CreateSelectData();
                foreach (var component in inserted) component.Select4(true, selectionData, false);
                doc.GraphicsRedraw2();
                return inserted;
            }
            catch
            {
                var added = Placement.Components(assembly).Keys.Except(before.Keys).ToArray();
                Placement.Remove(doc, new string[0], added);
                throw;
            }
        }

        internal static string Generate(ISldWorks app, IModelDoc2 assembly, LibraryVariant variant, string cache)
        {
            Directory.CreateDirectory(cache);
            var dimensions = variant.Dimensions();
            var template = new FileInfo(variant.Template);
            string source = template.FullName + "|" + template.Length + "|" + template.LastWriteTimeUtc.Ticks + "|" +
                variant.Pitch.ToString("R", CultureInfo.InvariantCulture) + "|" +
                String.Join("|", dimensions.OrderBy(d => d.Key).Select(d => d.Key + "=" + d.Value.ToString("R", CultureInfo.InvariantCulture)));
            string signature;
            using (var sha = SHA256.Create())
                signature = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(source)), 0, 6).Replace("-", "");
            string target = Path.Combine(cache, variant.Identity + "-" + signature + ".SLDPRT");
            if (File.Exists(target)) return target;
            string draft = Path.Combine(cache, "BatchBuild_" + Guid.NewGuid().ToString("N") + ".SLDPRT");
            IModelDoc2 part = null;
            int error = 0, warning = 0;
            File.Copy(variant.Template, draft, false);
            try
            {
                File.SetAttributes(draft, FileAttributes.Normal);
                part = (IModelDoc2)app.OpenDoc6(draft, 1, 1, "PreviewCfg", ref error, ref warning);
                if (part == null || !String.Equals(part.GetPathName(), draft, StringComparison.OrdinalIgnoreCase))
                {
                    part = null;
                    throw new InvalidOperationException("无法打开 Toolbox 模板副本，返回 " + error);
                }
                app.ActivateDoc3(part.GetTitle(), false, 2, ref error);
                if (!Object.Equals(app.ActiveDoc, part)) throw new InvalidOperationException("无法激活 Toolbox 模板副本。");
                part.Extension.ToolboxPartType = 0;
                var active = part.ConfigurationManager.ActiveConfiguration;
                if (active.Name != "PreviewCfg" && ((string[])part.GetConfigurationNames()).Contains("PreviewCfg") && !part.ShowConfiguration2("PreviewCfg"))
                    throw new InvalidOperationException("无法打开 Toolbox 模板的预览配置。");

                foreach (var dimension in dimensions)
                {
                    var value = part.Parameter(dimension.Key) as IDimension;
                    if (value == null) throw new InvalidOperationException("模板缺少尺寸「" + dimension.Key + "」。");
                    int state = value.SetSystemValue3(dimension.Value / 1000, 1, null);
                    if (state != 0 && Math.Abs(value.SystemValue - dimension.Value / 1000) > 1e-7)
                        throw new InvalidOperationException("无法设置模板尺寸「" + dimension.Key + "」。");
                }
                foreach (var name in new[] { "Cut-Revolve10", "LPattern10" })
                {
                    var feature = ((IPartDoc)part).FeatureByName(name) as IFeature;
                    if (feature != null && !feature.IsSuppressed() && !feature.SetSuppression2(0, 1, null))
                        throw new InvalidOperationException("无法生成简化螺纹形状。");
                }
                if (!part.ForceRebuild3(false) || Sw.Items(((IPartDoc)part).GetBodies2(0, false)).Length != 1)
                    throw new InvalidOperationException("该规格生成实体失败。");
                foreach (var dimension in dimensions)
                {
                    var value = (IDimension)part.Parameter(dimension.Key);
                    if (Math.Abs(value.SystemValue - dimension.Value / 1000) > 1e-7)
                        throw new InvalidOperationException("实体重建后尺寸与 Toolbox 规格不一致：「" + dimension.Key + "」。");
                }

                part.ConfigurationManager.ActiveConfiguration.Name = variant.Configuration;
                foreach (string configuration in (string[])part.GetConfigurationNames())
                    if (configuration != variant.Configuration) part.DeleteConfiguration2(configuration);
                var props = part.Extension.CustomPropertyManager[""];
                props.Add3("Description", 30, variant.Family.Name, 2);
                props.Add3("Standard", 30, variant.Family.Standard, 2);
                props.Add3("Size", 30, variant.DisplaySize, 2);
                if (variant.Pitch > 0) props.Add3("Pitch (mm)", 30, variant.Pitch.ToString("0.###", CultureInfo.InvariantCulture), 2);
                if (!part.Save3(1, ref error, ref warning) || error != 0)
                    throw new InvalidOperationException("保存标准件副本失败，返回 " + error);
                app.CloseDoc(part.GetTitle());
                part = null;
                try { File.Move(draft, target); }
                catch (IOException) { if (!File.Exists(target)) throw; }
                return target;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(variant.Family.Name + " " + variant.DisplaySize + "：" + ex.Message, ex);
            }
            finally
            {
                if (part != null) app.CloseDoc(part.GetTitle());
                app.ActivateDoc3(assembly.GetTitle(), false, 2, ref error);
                if (File.Exists(draft)) File.Delete(draft);
            }
        }
    }
}
